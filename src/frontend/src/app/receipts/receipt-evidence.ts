import { Component, computed, DestroyRef, effect, inject, input, output, signal, viewChild } from '@angular/core';
import type { ElementRef } from '@angular/core';
import type { AiBoundingBox, ExtractionFragment, ExtractionView, ReceiptImageView } from '../api/generated/types.gen';
import { explain, ReceiptClient } from './receipt-client';

export interface LineEvidence {
  lineIdentityId: string;
  lineVersionId: string;
  fragmentIds: string[];
}

interface Box { x: number; y: number; width: number; height: number; }
interface Mark {
  key: string;
  fragment: ExtractionFragment;
  box: Box;
  exact: boolean;
  segmentOnly?: boolean;
  lines: string[];
}

function displayBox(box: AiBoundingBox, orientation: number): Box {
  const { x, y, width, height } = box;
  const left = Number(x);
  const top = Number(y);
  const right = left + Number(width);
  const bottom = top + Number(height);
  switch (orientation) {
    case 2: return { x: 1 - right, y: top, width: Number(width), height: Number(height) };
    case 3: return { x: 1 - right, y: 1 - bottom, width: Number(width), height: Number(height) };
    case 4: return { x: left, y: 1 - bottom, width: Number(width), height: Number(height) };
    case 5: return { x: top, y: left, width: Number(height), height: Number(width) };
    case 6: return { x: 1 - bottom, y: left, width: Number(height), height: Number(width) };
    case 7: return { x: 1 - bottom, y: 1 - right, width: Number(height), height: Number(width) };
    case 8: return { x: top, y: 1 - right, width: Number(height), height: Number(width) };
    default: return { x: left, y: top, width: Number(width), height: Number(height) };
  }
}

@Component({
  selector: 'receipt-evidence',
  templateUrl: './receipt-evidence.html',
  styleUrl: './receipts.css',
})
export class ReceiptEvidence {
  private readonly client = inject(ReceiptClient);
  private readonly destroy = inject(DestroyRef);
  private readonly viewport = viewChild<ElementRef<HTMLElement>>('viewport');
  private readonly picture = viewChild<ElementRef<HTMLImageElement>>('picture');
  private target?: Mark;
  readonly images = input.required<ReceiptImageView[]>();
  readonly extraction = input<ExtractionView | null>(null);
  readonly sources = input<LineEvidence[]>([]);
  readonly selection = input<{ id: string } | null>(null);
  readonly select = output<string>();
  protected readonly page = signal(0);
  protected readonly zoom = signal(100);
  protected readonly original = signal('');
  protected readonly message = signal('');
  protected readonly visibleMarks = computed(() => this.extraction()?.fragments
    .filter(fragment => fragment.pageIndex !== null && Number(fragment.pageIndex) === this.page())
    .flatMap(fragment => this.marksFor(fragment)).filter(mark => !mark.segmentOnly) ?? []);

  constructor() {
    effect(onCleanup => {
      const item = this.images().find(value => Number(value.pageIndex) === this.page());
      const pending = new AbortController();
      let url = '';
      onCleanup(() => {
        pending.abort();
        if (url) URL.revokeObjectURL(url);
      });
      this.original.set('');
      this.message.set(item ? 'Apertura immagine…' : '');
      if (!item) return;
      void this.client.blob(item.href, pending.signal).then(blob => {
        if (pending.signal.aborted) return;
        url = URL.createObjectURL(blob);
        this.original.set(url);
        this.message.set('');
      }).catch(error => {
        if (!pending.signal.aborted) this.message.set(explain(error));
      });
    });

    effect(() => {
      const selected = this.selection();
      if (!selected) return;
      const fragments = this.fragmentsFor(selected.id);
      const marks = fragments.flatMap(fragment => this.marksFor(fragment));
      const target = this.target?.lines.includes(selected.id) ? this.target : marks.find(mark => mark.exact) ?? marks[0];
      this.target = target;
      const page = target?.fragment.pageIndex ?? fragments.find(fragment => fragment.pageIndex !== null)?.pageIndex;
      if (page !== undefined && page !== null) this.page.set(Number(page));
      if (target) this.zoom.set(target.segmentOnly ? 100 : target.exact ? 170 : 120);
      this.center();
    });
  }

  protected fragmentsFor(id: string): ExtractionFragment[] {
    const fragmentIds = new Set(this.sources().find(source => source.lineIdentityId === id)?.fragmentIds);
    return this.extraction()?.fragments.filter(fragment => fragmentIds.has(fragment.id)) ?? [];
  }

  protected marksFor(fragment: ExtractionFragment): Mark[] {
    const extraction = this.extraction();
    if (!extraction || fragment.pageIndex === null) return [];
    const lines = this.sources().filter(source => source.fragmentIds.includes(fragment.id)).map(source => source.lineIdentityId);
    const matches = extraction.review.evidence.filter(item => item.fragmentId === fragment.id && item.originalBox
      && Number(item.pageIndex) === Number(fragment.pageIndex));
    const localized = new Map<string, Mark>();
    for (const item of matches) {
      if (!item.originalBox) continue;
      const geometry = extraction.review.segments.find(segment => Number(segment.geometry.pageIndex) === Number(item.pageIndex)
        && Number(segment.geometry.segmentIndex) === Number(item.segmentIndex))?.geometry;
      const box = displayBox(item.originalBox, Number(geometry?.encodedOrigin ?? 1));
      const key = `${fragment.id}:${box.x}:${box.y}:${box.width}:${box.height}`;
      const exact = item.readStatus === 'Exact';
      if (!localized.get(key)?.exact) localized.set(key, { key, fragment, box, exact, lines });
    }
    if (localized.size) return [...localized.values()];
    const geometry = extraction.review.segments.find(segment => Number(segment.geometry.pageIndex) === Number(fragment.pageIndex)
      && Number(segment.geometry.segmentIndex) === Number(fragment.segmentIndex))?.geometry;
    if (!geometry || fragment.segmentIndex === null || Number(geometry.pageHeight) <= 0) return [];
    const box = { x: .5, y: (Number(geometry.top) + Number(geometry.height) / 2) / Number(geometry.pageHeight),
      width: 0, height: 0 };
    return [{ key: `${fragment.id}:segment`, fragment, box, exact: false, lines, segmentOnly: true }];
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
    this.zoom.set(mark.exact ? 170 : 120);
    this.center();
    const candidate = mark.lines.find(id => id !== this.selection()?.id) ?? mark.lines[0];
    if (candidate) this.select.emit(candidate);
  }

  protected center(): void {
    window.requestAnimationFrame(() => {
      if (this.destroy.destroyed || !this.target || Number(this.target.fragment.pageIndex) !== this.page()) return;
      const viewport = this.viewport()?.nativeElement;
      const image = this.picture()?.nativeElement;
      if (!viewport || !image?.complete) return;
      const { box } = this.target;
      viewport.scrollTo({
        left: (box.x + box.width / 2) * image.clientWidth - viewport.clientWidth / 2,
        top: (box.y + box.height / 2) * image.clientHeight - viewport.clientHeight / 2,
      });
    });
  }
}
