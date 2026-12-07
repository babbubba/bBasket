import { Directive, ElementRef, inject, input, model, signal } from '@angular/core';
import { clampRatio, ratioBounds } from './review-preferences';

/**
 * Separatore verticale ridimensionabile fra il pannello originale e la revisione (pattern ARIA «window splitter»): si trascina
 * col puntatore (pointer capture) o si sposta con le frecce (±2 %, Maiusc ±10 %), Home/Fine vanno agli estremi, il doppio clic
 * ripristina la larghezza iniziale. Il valore è la percentuale dell'elemento padre occupata dal pannello che precede.
 * Nome accessibile e `aria-controls` li dà il template.
 */
@Directive({
  selector: '[reviewSplitter]',
  host: {
    role: 'separator',
    tabindex: '0',
    'aria-orientation': 'vertical',
    '[attr.aria-valuenow]': 'value()',
    '[attr.aria-valuemin]': 'min',
    '[attr.aria-valuemax]': 'max',
    '[attr.aria-valuetext]': 'value() + " per cento"',
    '[class.dragging]': 'dragging()',
    '(pointerdown)': 'start($event)',
    '(pointermove)': 'move($event)',
    '(pointerup)': 'stop($event)',
    '(pointercancel)': 'stop($event)',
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
  protected readonly dragging = signal(false);

  protected start(event: PointerEvent): void {
    if (event.button !== 0) return;
    event.preventDefault();
    this.host.nativeElement.setPointerCapture(event.pointerId);
    this.host.nativeElement.focus({ preventScroll: true });
    this.dragging.set(true);
  }

  protected move(event: PointerEvent): void {
    if (!this.dragging() || !this.host.nativeElement.hasPointerCapture(event.pointerId)) return;
    const box = this.host.nativeElement.parentElement?.getBoundingClientRect();
    if (!box?.width) return;
    this.value.set(clampRatio((event.clientX - box.left) / box.width * 100));
  }

  protected stop(event: PointerEvent): void {
    if (this.host.nativeElement.hasPointerCapture(event.pointerId)) this.host.nativeElement.releasePointerCapture(event.pointerId);
    this.dragging.set(false);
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
