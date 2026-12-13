// Money is split in whole paise so shares always add up to exactly the total.
// Same rules as the API (Helper.AllocateSplits) and the web app: round half away from zero,
// extra paise go to the first shares.

/** Converts rupees to whole paise, rounding half up (1.005 → 101) despite floating-point error. */
export function toPaise(rupees: number): number {
  return Math.round(Number(((rupees || 0) * 100).toFixed(6)));
}

/** Rounds rupees to 2 decimal places (half up). */
export function roundToPaise(rupees: number): number {
  return toPaise(rupees) / 100;
}

/** Splits `total` into `count` equal shares in whole paise that add up exactly; the first shares get the extra paise. */
export function splitEqually(total: number, count: number): number[] {
  if (count <= 0) return [];
  const paise = toPaise(total);
  const base = Math.floor(paise / count);
  const extra = paise - base * count;
  return Array.from({ length: count }, (_, i) => (base + (i < extra ? 1 : 0)) / 100);
}

/**
 * Splits `total` by percentages in whole paise that add up exactly (largest remainder first).
 * Percentages are used as weights, so they should add up to 100.
 */
export function splitByPercentages(total: number, percentages: number[]): number[] {
  const weightSum = percentages.reduce((sum, p) => sum + Math.max(0, p || 0), 0);
  if (weightSum <= 0) return percentages.map(() => 0);

  const paise = toPaise(total);
  const exact = percentages.map((p) => (paise * Math.max(0, p || 0)) / weightSum);
  const shares = exact.map(Math.floor);
  let extra = paise - shares.reduce((sum, s) => sum + s, 0);

  exact
    .map((value, i) => ({ i, remainder: value - shares[i] }))
    .sort((a, b) => b.remainder - a.remainder || a.i - b.i)
    .forEach(({ i }) => {
      if (extra > 0) {
        shares[i] += 1;
        extra -= 1;
      }
    });

  return shares.map((s) => s / 100);
}
