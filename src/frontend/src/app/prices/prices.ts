import { Component, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { PageHeader } from '../shared/ui/page-header';
import { Market } from './market';
import { PersonalPrices } from './personal-prices';

export type PriceScope = 'personali' | 'mercato';

/** Pagina «Prezzi»: due ambiti espliciti e mai mescolati. Il predefinito è «I miei prezzi»; `?ambito=mercato` apre il mercato. */
@Component({
  imports: [RouterLink, PageHeader, PersonalPrices, Market],
  templateUrl: './prices.html',
  styleUrl: './prices.css',
})
export class Prices {
  private readonly route = inject(ActivatedRoute);
  protected readonly scope = toSignal(this.route.queryParamMap.pipe(
    map((params): PriceScope => params.get('ambito') === 'mercato' ? 'mercato' : 'personali')), { requireSync: true });
  protected readonly personal = computed(() => this.scope() === 'personali');
}
