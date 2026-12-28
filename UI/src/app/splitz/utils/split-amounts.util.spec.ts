import { isSplitTotalAccepted, roundToPaise, splitEqually, toPaise } from './split-amounts.util';

const sumPaise = (shares: number[]) => shares.reduce((sum, s) => sum + toPaise(s), 0);

describe('split-amounts.util', () => {
  describe('toPaise / roundToPaise', () => {
    it('rounds half up despite floating-point error', () => {
      expect(toPaise(1.005)).toBe(101);
      expect(toPaise(2.345)).toBe(235);
      expect(roundToPaise(298.094)).toBe(298.09);
      expect(roundToPaise(298.095)).toBe(298.1);
    });

    it('treats empty input as zero', () => {
      expect(toPaise(NaN)).toBe(0);
      expect(toPaise(undefined as unknown as number)).toBe(0);
    });
  });

  describe('splitEqually', () => {
    const cases: [number, number][] = [
      [200, 3], [100, 3], [100, 6], [10, 7], [1000, 9], [298.09, 3], [282.11, 4], [0.05, 3], [0.01, 3], [99999.99, 7],
    ];

    cases.forEach(([total, count]) => {
      it(`₹${total} ÷ ${count} adds up exactly, shares differ by at most one paisa`, () => {
        const shares = splitEqually(total, count);

        expect(shares.length).toBe(count);
        expect(sumPaise(shares)).toBe(toPaise(total));
        const paise = shares.map(toPaise);
        expect(Math.max(...paise) - Math.min(...paise)).toBeLessThanOrEqual(1);
        shares.forEach(s => expect(roundToPaise(s)).toBe(s));
      });
    });

    it('starts with the extra paise at another share, depending on the total, and wraps around', () => {
      expect(splitEqually(100, 3)).toEqual([33.34, 33.33, 33.33]);
      expect(splitEqually(400, 3)).toEqual([133.33, 133.34, 133.33]);
      expect(splitEqually(700, 3)).toEqual([233.33, 233.33, 233.34]);
      expect(splitEqually(200, 3)).toEqual([66.67, 66.67, 66.66]);
      expect(splitEqually(800, 3)).toEqual([266.67, 266.66, 266.67]);
      expect(splitEqually(0.01, 3)).toEqual([0.01, 0, 0]);
    });

    it('gives everyone the extra paisa equally often', () => {
      const times = [0, 0, 0];
      for (let paise = 1; paise <= 900; paise++) splitEqually(paise / 100, 3).forEach((share, i) => times[i] += toPaise(share) - Math.floor(paise / 3));
      expect(times).toEqual([300, 300, 300]);
    });

    it('returns no shares for no people', () => {
      expect(splitEqually(100, 0)).toEqual([]);
    });

    it('splits a total with more than 2 decimals as its rounded value', () => {
      expect(sumPaise(splitEqually(100.005, 2))).toBe(10001);
    });
  });

  describe('isSplitTotalAccepted', () => {
    it('accepts shares that add up exactly', () => {
      expect(isSplitTotalAccepted(100, [33.34, 33.33, 33.33])).toBeTrue();
      expect(isSplitTotalAccepted(0.3, [0.1, 0.2])).toBeTrue();
    });

    it('accepts shares 1 paisa off, like older expenses (66.67 x 3 for 200)', () => {
      expect(isSplitTotalAccepted(200, [66.67, 66.67, 66.67])).toBeTrue();
      expect(isSplitTotalAccepted(100, [33.33, 33.33, 33.33])).toBeTrue();
    });

    it('rejects shares 2 paise or more off', () => {
      expect(isSplitTotalAccepted(100, [50, 49.98])).toBeFalse();
      expect(isSplitTotalAccepted(100, [50, 50.02])).toBeFalse();
      expect(isSplitTotalAccepted(100, [])).toBeFalse();
    });
  });
});
