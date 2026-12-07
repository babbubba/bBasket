import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, model, output, signal, viewChild } from '@angular/core';
import type { ElementRef } from '@angular/core';
import type { ExtractionFragment, ExtractionView, ReceiptImageView } from '../api/generated/types.gen';
import { ApiClient } from '../shared/api-client';
import { explain } from './receipt-problems';
import { bounds, displayBox, project, readNormalizedBox, readNormalizedImage, toNormalizedQuad } from './review-geometry';
import type { Box, NormalizedImage, Point } from './review-geometry';

/** Image shown in the pane: the normalized page (contract C, default when available) or the original as photographed. */
export type ImageView = 'normalized' | 'original';

export interface LineEvidence {
  lineIdentityId: string;
  lineVersionId: string;
  fragmentIds: string[];
}

/**
 * How well the box is known. Detected (the model located the line itself) and Refined (snapped to the printed ink) are
 * precise; Estimated (an even share of a region) and anything missing or unknown (checkpoints written before the field
 * existed, values this client does not know) are shown and handled as an approximate position.
 */
type BoxQuality = 'Detected' | 'Refined' | 'Estimated';
function readBoxQuality(evidence: unknown): BoxQuality {
  // boxQuality is not in the generated client of every build: read it tolerantly, never trust an unknown value as precise.
  const value = (evidence as { boxQuality?: unknown } | null)?.boxQuality;
  return value === 'Detected' || value === 'Refined' ? value : 'Estimated';
}

/**
 * Printed fragments that belong to a line only as visual evidence (annotations under an article, discounts and quantity details
 * linked by a deterministic rule, contract B): they light up together with the line, in both directions, and never change amounts.
 */
export type RelatedFragments = ReadonlyMap<string, readonly string[]>;

interface Mark {
  key: string;
  fragment: ExtractionFragment;
  box: Box;
  quality: BoxQuality;
  /** True only for Detected and Refined boxes: the only ones that justify a precise zoom and centering. */
  exact: boolean;
  segmentOnly?: boolean;
  /** Corners on the normalized image of a box known only in the original: drawn as a polygon, `box` is its bounding box. */
  quad?: Point[];
  /** Lines that cite the fragment directly, then lines that only relate to it (annotation, discount, quantity detail). */
  lines: string[];
  direct: string[];
}

@Component({
  selector: 'receipt-evidence',
  templateUrl: './receipt-evidence.html',
  styleUrl: './receipts.css',
  host: { '[class.fill]': 'fill()' },
})
export class ReceiptEvidence {
  private readonly client = inject(ApiClient);
  private readonly destroy = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly viewport = viewChild<ElementRef<HTMLElement>>('viewport');
  private readonly picture = viewChild<ElementRef<HTMLImageElement>>('picture');
  private target?: Mark;
  readonly images = input.required<ReceiptImageView[]>();
  readonly extraction = input<ExtractionView | null>(null);
  readonly sources = input<LineEvidence[]>([]);
  readonly related = input<RelatedFragments>(new Map());
  readonly selection = input<{ id: string } | null>(null);
  /** Line under the pointer in the item list: lit like the selected one. */
  readonly hover = input<string | null>(null);
  /** Boxes shown at all («Riquadri»): off hides every mark, the image stays. */
  readonly marks = model(true);
  /** Riempie l'altezza del contenitore (pannello laterale della revisione): la foto scorre da sola nello spazio rimasto. */
  readonly fill = input(false);
  /** Preferred image: normalized by default; the original when chosen, or always when no valid normalized page exists. */
  readonly imageView = model<ImageView>('normalized');
  /** Line chosen by clicking its box on the image (not `select`: a native DOM event name). */
  readonly lineSelect = output<string>();
  protected readonly page = signal(0);
  protected readonly zoom = signal(100);
  protected readonly original = signal('');
  protected readonly message = signal('');
  /** Normalized pages whose image could not be loaded in this view: they fall back to the original. */
  private readonly failed = signal<ReadonlySet<string>>(new Set());
  /** Valid normalized image of each page (null when absent, of an unknown version or with inconsistent matrices). */
  private readonly normalizedPages = computed(() => new Map(this.images()
    .map(image => [Number(image.pageIndex), readNormalizedImage(image)] as const)));
  protected readonly normalizedAvailable = computed(() => !!this.normalizedPages().get(this.page()));
  protected readonly normalizedFailed = computed(() => {
    const normalized = this.normalizedPages().get(this.page());
    return !!normalized && this.failed().has(normalized.href);
  });
  /** Space actually drawn on the current page. */
  protected readonly space = computed<ImageView>(() => this.geometryFor(this.page()) ? 'normalized' : 'original');
  /** Line whose box is under the pointer on the image. */
  protected readonly pointer = signal<string | null>(null);
  /** Lines owning each fragment: the ones citing it directly first, then the ones that only relate to it. */
  private readonly owners = computed(() => {
    const result = new Map<string, { direct: string[]; lines: string[] }>();
    const add = (fragmentId: string, lineId: string, direct: boolean) => {
      const entry = result.get(fragmentId) ?? { direct: [], lines: [] };
      if (direct && !entry.direct.includes(lineId)) entry.direct.push(lineId);
      if (!entry.lines.includes(lineId)) entry.lines.push(lineId);
      result.set(fragmentId, entry);
    };
    for (const source of this.sources()) for (const id of source.fragmentIds) add(id, source.lineIdentityId, true);
    for (const [lineId, fragmentIds] of this.related()) for (const id of fragmentIds) add(id, lineId, false);
    for (const entry of result.values()) entry.lines.sort((a, b) => Number(entry.direct.includes(b)) - Number(entry.direct.includes(a)));
    return result;
  });
  /** Only fragments cited by some line (directly or as related evidence) are drawn: the rest of the paper stays clean. */
  protected readonly visibleMarks = computed(() => this.extraction()?.fragments
    .filter(fragment => fragment.pageIndex !== null && Number(fragment.pageIndex) === this.page() && this.owners().has(fragment.id))
    .flatMap(fragment => this.marksFor(fragment)).filter(mark => !mark.segmentOnly) ?? []);
  /** Lines whose boxes get the full highlight: the selected one and the one under the pointer (list or image). */
  protected readonly lit = computed(() => new Set([this.selection()?.id, this.hover(), this.pointer()]
    .filter((id): id is string => !!id)));

  constructor() {
    effect(onCleanup => {
      const item = this.images().find(value => Number(value.pageIndex) === this.page());
      const normalized = item ? this.geometryFor(Number(item.pageIndex)) : null;
      const pending = new AbortController();
      let url = '';
      onCleanup(() => {
        pending.abort();
        if (url) URL.revokeObjectURL(url);
      });
      this.original.set('');
      this.message.set(item ? 'Apertura immagine…' : '');
      if (!item) return;
      void this.client.blob(normalized?.href ?? item.href, pending.signal).then(blob => {
        if (pending.signal.aborted) return;
        url = URL.createObjectURL(blob);
        this.original.set(url);
        this.message.set('');
      }).catch(error => {
        if (pending.signal.aborted) return;
        // The normalized page is a convenience: when it cannot be read the original is shown instead, never an empty pane.
        if (normalized) this.failed.update(failed => new Set(failed).add(normalized.href));
        else this.message.set(explain(error));
      });
    });

    effect(() => {
      const selected = this.selection();
      if (!selected) return;
      const fragments = this.fragmentsFor(selected.id);
      const marks = fragments.flatMap(fragment => this.marksFor(fragment));
      // The kept target is recomputed: after a switch between normalized and original its box is in the other space.
      const kept = this.target?.lines.includes(selected.id) ? this.target : undefined;
      const refreshed = kept && this.marksFor(kept.fragment);
      const target = kept ? refreshed?.find(mark => mark.exact === kept.exact) ?? refreshed?.[0]
        : marks.find(mark => mark.exact) ?? marks[0];
      this.target = target;
      const page = target?.fragment.pageIndex ?? fragments.find(fragment => fragment.pageIndex !== null)?.pageIndex;
      if (page !== undefined && page !== null) this.page.set(Number(page));
      if (target) this.zoom.set(target.exact ? 170 : 100);
      this.center();
    });
  }

  protected fragmentsFor(id: string): ExtractionFragment[] {
    const fragmentIds = new Set(this.sources().find(source => source.lineIdentityId === id)?.fragmentIds);
    return this.extraction()?.fragments.filter(fragment => fragmentIds.has(fragment.id)) ?? [];
  }

  /** The mark is lit because of `line`, but the fragment is only related to it (discount, note): drawn lighter. */
  protected linkedOnly(mark: Mark, lit: ReadonlySet<string>): boolean {
    return !mark.direct.some(id => lit.has(id));
  }

  protected isLit(mark: Mark, lit: ReadonlySet<string>): boolean { return mark.lines.some(id => lit.has(id)); }

  protected marksFor(fragment: ExtractionFragment): Mark[] {
    const extraction = this.extraction();
    if (!extraction || fragment.pageIndex === null) return [];
    const owner = this.owners().get(fragment.id);
    const lines = owner?.lines ?? [];
    const direct = owner?.direct ?? [];
    const normalized = this.geometryFor(Number(fragment.pageIndex));
    const matches = extraction.review.evidence.filter(item => item.fragmentId === fragment.id
      && Number(item.pageIndex) === Number(fragment.pageIndex));
    const localized = new Map<string, Mark>();
    for (const item of matches) {
      const placed = this.place(item, normalized);
      if (!placed) continue;
      const { box, quad } = placed;
      const key = `${normalized ? 'n' : 'o'}:${fragment.id}:${box.x}:${box.y}:${box.width}:${box.height}`;
      const quality = readBoxQuality(item);
      const exact = quality !== 'Estimated';
      if (!localized.get(key)?.exact) localized.set(key, { key, fragment, box, quad, quality, exact, lines, direct });
    }
    if (localized.size) return [...localized.values()];
    const geometry = extraction.review.segments.find(segment => Number(segment.geometry.pageIndex) === Number(fragment.pageIndex)
      && Number(segment.geometry.segmentIndex) === Number(fragment.segmentIndex))?.geometry;
    if (!geometry || fragment.segmentIndex === null || Number(geometry.pageHeight) <= 0) return [];
    const point = { x: .5, y: (Number(geometry.top) + Number(geometry.height) / 2) / Number(geometry.pageHeight) };
    const shown = normalized ? project(normalized.fromDerivative, point) : point;
    if (!shown) return [];
    return [{ key: `${normalized ? 'n' : 'o'}:${fragment.id}:segment`, fragment, box: { ...shown, width: 0, height: 0 },
      quality: 'Estimated', exact: false, lines, direct, segmentOnly: true }];
  }

  /** The image did not decode: a normalized page falls back to the original (same as a failed download). */
  protected imageFailed(): void {
    const normalized = this.geometryFor(this.page());
    if (normalized) this.failed.update(failed => new Set(failed).add(normalized.href));
    else this.message.set('Immagine non leggibile.');
  }

  /** Valid normalized image of a page when the normalized view is chosen and its image did not fail to load. */
  private geometryFor(page: number): NormalizedImage | null {
    if (this.imageView() !== 'normalized') return null;
    const normalized = this.normalizedPages().get(page);
    return normalized && !this.failed().has(normalized.href) ? normalized : null;
  }

  /**
   * Box of an evidence in the space shown. On the original: `originalBox` as displayed, as before. On the normalized page:
   * the exact `normalizedBox` of the same geometry version, otherwise the four corners of the displayed `originalBox` carried
   * through `fromDerivative` (a quadrilateral). A derivative box is never drawn on the normalized page untransformed.
   */
  private place(item: ExtractionView['review']['evidence'][number], normalized: NormalizedImage | null): { box: Box; quad?: Point[] } | null {
    if (normalized) {
      const exact = readNormalizedBox(item, normalized.geometryVersion);
      if (exact) return { box: exact };
    }
    if (!item.originalBox) return null;
    const extraction = this.extraction();
    const geometry = extraction?.review.segments.find(segment => Number(segment.geometry.pageIndex) === Number(item.pageIndex)
      && Number(segment.geometry.segmentIndex) === Number(item.segmentIndex))?.geometry;
    const box = displayBox(item.originalBox, Number(geometry?.encodedOrigin ?? 1));
    if (!normalized) return { box };
    const quad = toNormalizedQuad(box, normalized.fromDerivative);
    return quad ? { box: bounds(quad), quad } : null;
  }

  /** SVG polygon points of a quadrilateral, in the 0..1 view box of the image layer. */
  protected points(quad: readonly Point[]): string {
    return quad.map(point => `${point.x},${point.y}`).join(' ');
  }

  protected positionLabel(marks: Mark[]): string {
    if (marks[0]?.segmentOnly) return 'Localizzabile solo per sezione';
    if (!marks.length) return 'Posizione sconosciuta';
    return marks.some(mark => mark.exact) ? 'Posizione rilevata' : 'Posizione stimata';
  }

  protected setPage(page: number): void {
    this.target = undefined;
    this.page.set(page);
  }

  protected switchZoom(delta: number): void {
    this.zoom.update(value => Math.min(300, Math.max(100, value + delta)));
    this.center();
  }

  protected focusMark(mark: Mark): void {
    this.target = mark;
    // An estimated position is not zoomed onto: the owner keeps the page overview and only gets the area in view.
    this.zoom.set(mark.exact ? 170 : 100);
    this.center();
    // A fragment cited by two lines alternates between them; a related fragment (note, discount) selects its article.
    const candidate = mark.direct.find(id => id !== this.selection()?.id) ?? mark.direct[0] ?? mark.lines[0];
    if (candidate) this.lineSelect.emit(candidate);
  }

  protected center(): void {
    // After the render that applies a new zoom or page: an animation frame alone may run before a zoneless change detection.
    afterNextRender({ read: () => this.scrollToTarget() }, { injector: this.injector });
  }

  private scrollToTarget(attempt = 0): void {
    if (this.destroy.destroyed || !this.target || Number(this.target.fragment.pageIndex) !== this.page()) return;
    const viewport = this.viewport()?.nativeElement;
    const image = this.picture()?.nativeElement;
    if (!viewport || !image?.complete || !image.naturalWidth) return;
    // Size the zoom will give, not the one laid out now: a new zoom can reach the layout a frame later.
    const width = viewport.clientWidth * this.zoom() / 100;
    const height = width * image.naturalHeight / image.naturalWidth;
    if (Math.abs(image.clientWidth - width) > 1 && attempt < 6) {
      window.requestAnimationFrame(() => this.scrollToTarget(attempt + 1));
      return;
    }
    const { box, exact } = this.target;
    const centerY = (box.y + box.height / 2) * height;
    if (!exact) {
      // Approximate position: bring the area into view without pretending to point at the line (no centering, no horizontal move).
      const margin = viewport.clientHeight / 4;
      if (centerY < viewport.scrollTop + margin || centerY > viewport.scrollTop + viewport.clientHeight - margin) {
        viewport.scrollTo({ top: centerY - viewport.clientHeight / 2 });
      }
      return;
    }
    // A line wider than the viewport is shown from its start (the description), not from its middle.
    const left = box.width * width > viewport.clientWidth ? box.x * width - 8 : (box.x + box.width / 2) * width - viewport.clientWidth / 2;
    viewport.scrollTo({ left, top: centerY - viewport.clientHeight / 2 });
  }
}
