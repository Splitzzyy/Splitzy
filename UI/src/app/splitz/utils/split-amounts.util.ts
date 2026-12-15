// Money is split in whole paise so shares always add up to exactly the total.
// Same rules as the API (Helper.AllocateSplits): round half away from zero, extra paise go to the first shares.

/** Converts rupees to whole paise, rounding half up (1.005 → 101) despite floating-point error. */
/** Largest amount the API stores (numeric(10,2) columns). */
export const MAX_AMOUNT = 99_999_999.99;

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
 * Custom shares may be up to 1 paisa off the total, as before: the API gives that paisa to a share, so
 * older expenses saved that way stay editable.
 */
export function isSplitTotalAccepted(total: number, shares: number[]): boolean {
  const sharesPaise = shares.reduce((sum, share) => sum + toPaise(share), 0);
  return Math.abs(toPaise(total) - sharesPaise) <= 1;
}
