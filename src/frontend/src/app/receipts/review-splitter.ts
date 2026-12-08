import { computed, Directive, ElementRef, inject, input, model, signal } from '@angular/core';
import { clampRatio, ratioBounds } from './review-preferences';

/**
 * Separatore verticale ridimensionabile fra il pannello originale e la revisione (pattern ARIA «window splitter»): si trascina
 * col puntatore (pointer capture) o si sposta con le frecce (±2 %, Maiusc ±10 %), Home/Fine vanno agli estremi, il doppio clic
 * ripristina la larghezza iniziale. Il valore è la percentuale dell'elemento padre occupata dal pannello che precede.
 * Durante il trascinamento la larghezza si applica direttamente alla variabile CSS `--image-width` del padre; il valore (e quindi
 * la preferenza salvata) cambia una volta sola, al rilascio. Nome accessibile e `aria-controls` li dà il template.
 */
@Directive({
  selector: '[reviewSplitter]',
  host: {
    role: 'separator',
    tabindex: '0',
    'aria-orientation': 'vertical',
    '[attr.aria-valuenow]': 'shown()',
    '[attr.aria-valuemin]': 'min',
    '[attr.aria-valuemax]': 'max',
    '[attr.aria-valuetext]': 'shown() + " per cento"',
    '[class.dragging]': 'preview() !== null',
    '(pointerdown)': 'start($event)',
    '(pointermove)': 'move($event)',
    '(pointerup)': 'stop($event)',
    '(pointercancel)': 'stop($event)',
    '(lostpointercapture)': 'finish()',
    '(keydown)': 'key($event)',
    '(dblclick)': 'value.set(initial)',
  },
})
export class ReviewSplitter {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly value = model<number>(ratioBounds.initial);
  /** Passo delle frecce, in punti percentuali. */
  readonly step = input(2);
  protected readonly min = ratioBounds.min;
  protected readonly max = ratioBounds.max;
  protected readonly initial = ratioBounds.initial;
  /** Larghezza durante il trascinamento (null fuori dal trascinamento). */
  protected readonly preview = signal<number | null>(null);
  protected readonly shown = computed(() => this.preview() ?? this.value());

  protected start(event: PointerEvent): void {
    if (event.button !== 0) return;
    event.preventDefault();
    this.host.nativeElement.setPointerCapture(event.pointerId);
    this.host.nativeElement.focus({ preventScroll: true });
    this.preview.set(this.value());
  }

  protected move(event: PointerEvent): void {
    if (this.preview() === null || !this.host.nativeElement.hasPointerCapture(event.pointerId)) return;
    const parent = this.host.nativeElement.parentElement;
    const box = parent?.getBoundingClientRect();
    if (!parent || !box?.width) return;
    const next = clampRatio((event.clientX - box.left) / box.width * 100);
    this.preview.set(next);
    parent.style.setProperty('--image-width', `${next}%`);
  }

  protected stop(event: PointerEvent): void {
    if (this.host.nativeElement.hasPointerCapture(event.pointerId)) this.host.nativeElement.releasePointerCapture(event.pointerId);
    this.finish();
  }

  /** Fine del trascinamento (rilascio, annullamento o cattura persa): il valore si scrive una volta. */
  protected finish(): void {
    const next = this.preview();
    if (next === null) return;
    this.preview.set(null);
    this.value.set(next);
  }

  protected key(event: KeyboardEvent): void {
    const step = event.shiftKey ? 10 : this.step();
    const next = event.key === 'ArrowLeft' ? this.value() - step : event.key === 'ArrowRight' ? this.value() + step
      : event.key === 'Home' ? this.min : event.key === 'End' ? this.max : null;
    if (next === null) return;
    event.preventDefault();
    this.value.set(clampRatio(next));
  }
}
