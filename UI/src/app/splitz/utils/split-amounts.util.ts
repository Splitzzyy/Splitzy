// Money is split in whole paise so shares always add up to exactly the total.
// Rounds like the API (half away from zero). The API keeps shares that add up, so who gets the extra paise is decided here.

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

/**
 * Splits `total` into `count` equal shares in whole paise that add up exactly. The extra paise go to the shares from
 * position `base % count` on, wrapping around, so it isn't always the same person who pays them (#280). For people sorted by user id.
 */
export function splitEqually(total: number, count: number): number[] {
  if (count <= 0) return [];
  const paise = toPaise(total);
  const base = Math.floor(paise / count);
  const extra = paise - base * count;
  const first = base % count;
  return Array.from({ length: count }, (_, i) => (base + ((i - first + count) % count < extra ? 1 : 0)) / 100);
}

/**
 * Custom shares may be up to 1 paisa off the total, as before: the API gives that paisa to a share, so
 * older expenses saved that way stay editable.
 */
export function isSplitTotalAccepted(total: number, shares: number[]): boolean {
  const sharesPaise = shares.reduce((sum, share) => sum + toPaise(share), 0);
  return Math.abs(toPaise(total) - sharesPaise) <= 1;
}
