/**
 * Image geometry for the review (contract C, `geometry-v1`, GEO-UX-CONTRACTS §4.1). Every box is in unit coordinates.
 *
 * - "Derivative" space is the original as displayed, EXIF orientation applied: `displayBox` takes an `originalBox` there.
 * - "Normalized" space is the perspective-corrected page. The 3×3 matrices are row-major and map unit points as
 *   (x, y, w) = M·(u, v, 1), point (x/w, y/w): `toDerivative` normalized → derivative, `fromDerivative` the inverse.
 *
 * Fields that the generated client of a given build may not have yet are read tolerantly: anything missing, unknown or not
 * consistent means "no normalized view" and the review falls back to the original, as before.
 */

export interface Box { x: number; y: number; width: number; height: number; }
export interface Point { x: number; y: number; }
export type Matrix = readonly [number, number, number, number, number, number, number, number, number];

export interface NormalizedImage {
  href: string;
  geometryVersion: string;
  toDerivative: Matrix;
  fromDerivative: Matrix;
  width: number;
  height: number;
}

/** Geometry versions whose matrix semantics this client knows. An unknown version is never drawn on. */
const supportedVersions = new Set(['geometry-v1']);

export function displayBox(box: { x: unknown; y: unknown; width: unknown; height: unknown }, orientation: number): Box {
  const left = Number(box.x);
  const top = Number(box.y);
  const width = Number(box.width);
  const height = Number(box.height);
  const right = left + width;
  const bottom = top + height;
  switch (orientation) {
    case 2: return { x: 1 - right, y: top, width, height };
    case 3: return { x: 1 - right, y: 1 - bottom, width, height };
    case 4: return { x: left, y: 1 - bottom, width, height };
    case 5: return { x: top, y: left, width: height, height: width };
    case 6: return { x: 1 - bottom, y: left, width: height, height: width };
    case 7: return { x: 1 - bottom, y: 1 - right, width: height, height: width };
    case 8: return { x: top, y: 1 - right, width: height, height: width };
    default: return { x: left, y: top, width, height };
  }
}

function readMatrix(value: unknown): Matrix | null {
  if (!Array.isArray(value) || value.length !== 9) return null;
  const numbers = value.map(Number);
  return numbers.every(Number.isFinite) ? numbers as unknown as Matrix : null;
}

/** Point through a homography, or null when it falls at or behind the horizon (w ≤ 0) or is not finite. */
export function project(matrix: Matrix, point: Point): Point | null {
  const [a, b, c, d, e, f, g, h, i] = matrix;
  const w = g * point.x + h * point.y + i;
  if (!(w > 1e-9)) return null;
  const x = (a * point.x + b * point.y + c) / w;
  const y = (d * point.x + e * point.y + f) / w;
  return Number.isFinite(x) && Number.isFinite(y) ? { x, y } : null;
}

function multiply(left: Matrix, right: Matrix): number[] {
  const at = (matrix: Matrix, row: number, column: number) => matrix[row * 3 + column] ?? Number.NaN;
  const result: number[] = [];
  for (let row = 0; row < 3; row++) {
    for (let column = 0; column < 3; column++) {
      result.push(at(left, row, 0) * at(right, 0, column) + at(left, row, 1) * at(right, 1, column)
        + at(left, row, 2) * at(right, 2, column));
    }
  }
  return result;
}

/**
 * The pair is usable only if the two matrices are inverse of each other (up to scale) and the whole unit square stays in front
 * of the horizon both ways: otherwise a box would be drawn in the wrong place, which is worse than showing the original.
 */
function consistent(to: Matrix, from: Matrix): boolean {
  const product = multiply(to, from);
  const scale = product[8] ?? Number.NaN;
  if (!Number.isFinite(scale) || Math.abs(scale) < 1e-9) return false;
  if (!product.every((value, index) => Math.abs(value / scale - (index % 4 === 0 ? 1 : 0)) < 1e-3)) return false;
  const corners = [{ x: 0, y: 0 }, { x: 1, y: 0 }, { x: 1, y: 1 }, { x: 0, y: 1 }];
  return corners.every(corner => project(to, corner) !== null && project(from, corner) !== null);
}

/** `images[].normalized` when present and valid; null for absent, unknown version, bad matrices or bad sizes. */
export function readNormalizedImage(image: unknown): NormalizedImage | null {
  const value = (image as { normalized?: unknown } | null)?.normalized;
  if (!value || typeof value !== 'object') return null;
  const item = value as Record<string, unknown>;
  const toDerivative = readMatrix(item['toDerivative']);
  const fromDerivative = readMatrix(item['fromDerivative']);
  const width = Number(item['width']);
  const height = Number(item['height']);
  if (typeof item['href'] !== 'string' || !item['href'] || typeof item['geometryVersion'] !== 'string'
    || !supportedVersions.has(item['geometryVersion']) || !toDerivative || !fromDerivative
    || !(width > 0) || !(height > 0) || !consistent(toDerivative, fromDerivative)) return null;
  return { href: item['href'], geometryVersion: item['geometryVersion'], toDerivative, fromDerivative, width, height };
}

/** `review.evidence[].normalizedBox` when present, valid and of the same geometry version as the normalized image. */
export function readNormalizedBox(evidence: unknown, geometryVersion: string): Box | null {
  const item = evidence as { normalizedBox?: unknown; geometryVersion?: unknown } | null;
  const box = item?.normalizedBox as Record<string, unknown> | null | undefined;
  if (!box || typeof box !== 'object' || item?.geometryVersion !== geometryVersion) return null;
  const result = { x: Number(box['x']), y: Number(box['y']), width: Number(box['width']), height: Number(box['height']) };
  return Object.values(result).every(Number.isFinite) && result.width >= 0 && result.height >= 0 ? result : null;
}

/** The four corners of a derivative-space box carried into the normalized image (clockwise from top left), or null. */
export function toNormalizedQuad(box: Box, fromDerivative: Matrix): Point[] | null {
  const corners = [
    { x: box.x, y: box.y }, { x: box.x + box.width, y: box.y },
    { x: box.x + box.width, y: box.y + box.height }, { x: box.x, y: box.y + box.height },
  ].map(corner => project(fromDerivative, corner));
  return corners.every((corner): corner is Point => corner !== null) ? corners as Point[] : null;
}

export function bounds(points: readonly Point[]): Box {
  const xs = points.map(point => point.x);
  const ys = points.map(point => point.y);
  const x = Math.min(...xs);
  const y = Math.min(...ys);
  return { x, y, width: Math.max(...xs) - x, height: Math.max(...ys) - y };
}
