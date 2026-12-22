import { IdempotencyKeys } from './idempotency.util';

describe('IdempotencyKeys', () => {
  it('keeps the key for the same content; changed content and another form get a new one', () => {
    const form = new IdempotencyKeys();
    const first = form.addTo({ amount: 1 });
    expect(first).toEqual({ amount: 1, idempotencyKey: jasmine.stringMatching(/^\d+(-\d+){3}$/) as any });
    expect(form.addTo({ amount: 1 }).idempotencyKey).toBe(first.idempotencyKey);
    expect(form.addTo({ amount: 2 }).idempotencyKey).not.toBe(first.idempotencyKey);
    expect(new IdempotencyKeys().addTo({ amount: 1 }).idempotencyKey).not.toBe(first.idempotencyKey);
  });
});
