// Run with: npm test  (Node's built-in test runner; Node 22.18+ loads the .ts source directly)
import { test } from "node:test";
import assert from "node:assert/strict";
import {
  roundToPaise,
  splitByPercentages,
  splitEqually,
  toPaise,
} from "../src/utils/splitAmounts.ts";

const sumPaise = (shares) => shares.reduce((sum, s) => sum + toPaise(s), 0);

test("toPaise rounds half up despite floating-point error", () => {
  assert.equal(toPaise(1.005), 101);
  assert.equal(toPaise(2.345), 235);
  assert.equal(roundToPaise(298.094), 298.09);
  assert.equal(roundToPaise(298.095), 298.1);
  assert.equal(toPaise(NaN), 0);
});

for (const [total, count] of [
  [200, 3], [100, 3], [100, 6], [10, 7], [1000, 9], [298.09, 3], [282.11, 4], [0.05, 3], [0.01, 3], [99999.99, 7],
]) {
  test(`splitEqually ₹${total} ÷ ${count} adds up exactly`, () => {
    const shares = splitEqually(total, count);
    assert.equal(shares.length, count);
    assert.equal(sumPaise(shares), toPaise(total));
    const paise = shares.map(toPaise);
    assert.ok(Math.max(...paise) - Math.min(...paise) <= 1);
  });
}

test("splitEqually gives extra paise to the first shares", () => {
  assert.deepEqual(splitEqually(100, 3), [33.34, 33.33, 33.33]);
  assert.deepEqual(splitEqually(200, 3), [66.67, 66.67, 66.66]);
  assert.deepEqual(splitEqually(0.01, 3), [0.01, 0, 0]);
  assert.deepEqual(splitEqually(100, 0), []);
});

test("splitByPercentages adds up exactly (largest remainder)", () => {
  assert.deepEqual(splitByPercentages(100, [33.33, 33.33, 33.34]), [33.33, 33.33, 33.34]);
  assert.equal(sumPaise(splitByPercentages(298.09, [50, 25, 25])), 29809);
  assert.equal(sumPaise(splitByPercentages(10, [33.333, 33.333, 33.334])), 1000);
  assert.equal(sumPaise(splitByPercentages(0.01, [50, 50])), 1);
});

test("splitByPercentages handles zero and empty percentages", () => {
  assert.deepEqual(splitByPercentages(100, [100, 0]), [100, 0]);
  assert.deepEqual(splitByPercentages(100, [0, 0]), [0, 0]);
  assert.deepEqual(splitByPercentages(100, [NaN, 100]), [0, 100]);
});
