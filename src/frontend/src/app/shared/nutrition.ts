import { Component, input } from '@angular/core';

/** Allowlisted nutrients (same codes as the server validator): label, allowed units and display order. */
export interface NutrientInfo { code: string; label: string; units: string[]; core: boolean; }

const grams = ['g'];
const gramsOrMg = ['g', 'mg'];

export const NUTRIENTS: readonly NutrientInfo[] = [
  { code: 'energy_kj', label: 'Energia (kJ)', units: ['kJ'], core: true },
  { code: 'energy_kcal', label: 'Energia (kcal)', units: ['kcal'], core: true },
  { code: 'fat', label: 'Grassi', units: grams, core: true },
  { code: 'saturated_fat', label: 'di cui acidi grassi saturi', units: grams, core: true },
  { code: 'monounsaturated_fat', label: 'di cui monoinsaturi', units: grams, core: false },
  { code: 'polyunsaturated_fat', label: 'di cui polinsaturi', units: grams, core: false },
  { code: 'trans_fat', label: 'di cui grassi trans', units: grams, core: false },
  { code: 'carbohydrate', label: 'Carboidrati', units: grams, core: true },
  { code: 'sugars', label: 'di cui zuccheri', units: grams, core: true },
  { code: 'polyols', label: 'di cui polioli', units: grams, core: false },
  { code: 'starch', label: 'di cui amido', units: grams, core: false },
  { code: 'fibre', label: 'Fibre', units: grams, core: true },
  { code: 'protein', label: 'Proteine', units: grams, core: true },
  { code: 'salt', label: 'Sale', units: grams, core: true },
  { code: 'sodium', label: 'Sodio', units: gramsOrMg, core: false },
  { code: 'vitamin_a', label: 'Vitamina A', units: ['ug', 'mg'], core: false },
  { code: 'vitamin_d', label: 'Vitamina D', units: ['ug'], core: false },
  { code: 'vitamin_e', label: 'Vitamina E', units: ['mg'], core: false },
  { code: 'vitamin_k', label: 'Vitamina K', units: ['ug'], core: false },
  { code: 'vitamin_c', label: 'Vitamina C', units: gramsOrMg, core: false },
  { code: 'thiamin', label: 'Tiamina', units: ['mg'], core: false },
  { code: 'riboflavin', label: 'Riboflavina', units: ['mg'], core: false },
  { code: 'niacin', label: 'Niacina', units: ['mg'], core: false },
  { code: 'vitamin_b6', label: 'Vitamina B6', units: ['mg'], core: false },
  { code: 'folate', label: 'Acido folico', units: ['ug'], core: false },
  { code: 'vitamin_b12', label: 'Vitamina B12', units: ['ug'], core: false },
  { code: 'biotin', label: 'Biotina', units: ['ug'], core: false },
  { code: 'pantothenic_acid', label: 'Acido pantotenico', units: ['mg'], core: false },
  { code: 'potassium', label: 'Potassio', units: gramsOrMg, core: false },
  { code: 'calcium', label: 'Calcio', units: gramsOrMg, core: false },
  { code: 'phosphorus', label: 'Fosforo', units: gramsOrMg, core: false },
  { code: 'magnesium', label: 'Magnesio', units: gramsOrMg, core: false },
  { code: 'chloride', label: 'Cloruro', units: gramsOrMg, core: false },
  { code: 'iron', label: 'Ferro', units: ['mg'], core: false },
  { code: 'zinc', label: 'Zinco', units: ['mg'], core: false },
  { code: 'copper', label: 'Rame', units: ['mg'], core: false },
  { code: 'manganese', label: 'Manganese', units: ['mg'], core: false },
  { code: 'fluoride', label: 'Fluoruro', units: ['mg'], core: false },
  { code: 'selenium', label: 'Selenio', units: ['ug'], core: false },
  { code: 'iodine', label: 'Iodio', units: ['ug'], core: false },
  { code: 'chromium', label: 'Cromo', units: ['ug'], core: false },
  { code: 'molybdenum', label: 'Molibdeno', units: ['ug'], core: false },
];

const order = new Map(NUTRIENTS.map((nutrient, index) => [nutrient.code, index]));
const labels = new Map(NUTRIENTS.map(nutrient => [nutrient.code, nutrient.label]));

export const nutrientLabel = (code: string): string => labels.get(code) ?? code;
export const nutrientOrder = (code: string): number => order.get(code) ?? 999;

export const QUALIFIERS: readonly { code: string; label: string }[] = [
  { code: 'Exact', label: 'Valore' },
  { code: 'LessThan', label: 'meno di' },
  { code: 'Trace', label: 'tracce' },
  { code: 'Unknown', label: 'non indicato' },
];

export const unitLabel = (unit: string): string => unit === 'ug' ? 'µg' : unit;

const number = new Intl.NumberFormat('it-IT', { maximumFractionDigits: 6 });
export const formatNumber = (value: number | string): string => number.format(Number(value));

/** A printed value, never inventing a zero: a missing number reads «non indicato». */
export function formatValue(value: { value: number | string | null; bound: number | string | null; unit: string; qualifier: string }): string {
  const unit = unitLabel(value.unit);
  switch (value.qualifier) {
    case 'Trace': return 'tracce';
    case 'LessThan': return value.bound !== null && value.bound !== undefined ? `< ${formatNumber(value.bound)} ${unit}` : 'non indicato';
    case 'Exact': return value.value !== null && value.value !== undefined ? `${formatNumber(value.value)} ${unit}` : 'non indicato';
    default: return 'non indicato';
  }
}

export interface BasisLike {
  kind: string;
  baseQuantity: number | string | null;
  baseUnit: string | null;
  label: string | null;
  values: readonly { nutrient: string; value: number | string | null; bound: number | string | null; unit: string;
    qualifier: string; originalText: string | null }[];
}

export function basisTitle(basis: Pick<BasisLike, 'kind' | 'baseQuantity' | 'baseUnit' | 'label'>): string {
  const name = basis.kind === 'Per100g' ? 'Per 100 g' : basis.kind === 'Per100gDrained' ? 'Per 100 g di prodotto sgocciolato'
    : basis.kind === 'Per100ml' ? 'Per 100 ml'
    : basis.baseQuantity !== null && basis.baseQuantity !== undefined
      ? `Per porzione da ${formatNumber(basis.baseQuantity)} ${basis.baseUnit ?? ''}`.trim() : 'Per porzione (porzione non dichiarata)';
  return basis.kind === 'Portion' && basis.label ? `${name} · ${basis.label}` : name;
}

export const warningTexts: Record<string, string> = {
  exceeds_parent: 'supera il valore da cui deriva (per esempio zuccheri oltre i carboidrati): controlla di aver letto bene l’etichetta.',
  macros_exceed_basis: 'la somma di grassi, carboidrati, proteine e fibre supera la quantità della colonna: controlla i valori.',
};

/** The server names a column `Per100g`, `Per100gDrained`, `Per100ml`, `Portion 30 g` or `Portion <label>`. */
function warningBasis(basis: string): string {
  if (basis === 'Per100g') return 'Per 100 g';
  if (basis === 'Per100gDrained') return 'Per 100 g di prodotto sgocciolato';
  if (basis === 'Per100ml') return 'Per 100 ml';
  return basis.startsWith('Portion') ? `Per porzione${basis.slice(7)}` : basis;
}

export function describeWarning(warning: { code: string; basis: string; nutrient: string }): string {
  const text = warningTexts[warning.code] ?? 'valore da controllare.';
  const subject = warning.nutrient === 'basis' ? '' : `${nutrientLabel(warning.nutrient)} `;
  return `${warningBasis(warning.basis)}: ${subject}${text}`;
}

/** Read-only nutrition tables, one per column (basis). Shared by catalog, owner page and curator review. */
@Component({
  selector: 'nutrition-table',
  template: `
    @for (basis of bases(); track $index) {
      <table class="nut-table">
        <caption>{{ title(basis) }}</caption>
        <thead><tr><th scope="col">Nutriente</th><th scope="col">Valore</th></tr></thead>
        <tbody>
          @for (row of sorted(basis); track row.nutrient) {
            <tr><th scope="row">{{ label(row.nutrient) }}</th><td>{{ format(row) }}</td></tr>
          } @empty { <tr><td colspan="2" class="muted">Nessun valore.</td></tr> }
        </tbody>
      </table>
    } @empty { <p class="muted">Nessuna colonna.</p> }
  `,
  styles: `
    :host { display: grid; gap: 1rem; grid-template-columns: repeat(auto-fit, minmax(14rem, 1fr)); }
    .nut-table { width: 100%; border-collapse: collapse; font-variant-numeric: tabular-nums; }
    caption { text-align: start; font-weight: 600; padding-bottom: .35rem; }
    th, td { padding: .35rem .4rem; border-top: 1px solid var(--line); text-align: start; font-weight: 400; }
    thead th { font-size: .85rem; color: var(--muted); }
    tbody th { overflow-wrap: anywhere; }
    td { text-align: end; white-space: nowrap; }
    .muted { color: var(--muted); }
  `,
})
export class NutritionTable {
  readonly bases = input<readonly BasisLike[]>([]);
  protected readonly title = basisTitle;
  protected readonly label = nutrientLabel;
  protected readonly format = formatValue;
  protected sorted(basis: BasisLike) {
    return [...basis.values].sort((a, b) => nutrientOrder(a.nutrient) - nutrientOrder(b.nutrient));
  }
}
