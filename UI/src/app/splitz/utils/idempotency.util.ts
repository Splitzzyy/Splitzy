/** A request body with the key that goes into its Idempotency-Key header. */
export type Idempotent<T> = T & { idempotencyKey: string };

/**
 * One per form: saving the same content again, e.g. after a lost answer, gets the same key, so the API does it once.
 * Changed content gets a new key.
 */
export class IdempotencyKeys {
  private last = { body: '', key: '' };

  addTo<T extends object>(data: T): Idempotent<T> {
    const body = JSON.stringify(data);
    if (body !== this.last.body) {
      // Not randomUUID(): that needs HTTPS
      this.last = { body, key: crypto.getRandomValues(new Uint32Array(4)).join('-') };
    }
    return { ...data, idempotencyKey: this.last.key };
  }
}
