import { JwtDecoderService } from './jwt-decoder.service';

describe('JwtDecoderService', () => {
  const service = new JwtDecoderService();

  /** Unpadded base64url, as in a real JWT. */
  const encode = (payload: object) =>
    btoa(String.fromCharCode(...new TextEncoder().encode(JSON.stringify(payload))))
      .replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

  // An unpadded base64 length is never 4n+1, so these are all the lengths a token can have.
  [{ name: 'Zoë', rest: 0 }, { name: 'Zoëa', rest: 2 }, { name: 'Zoëab', rest: 3 }].forEach(({ name, rest }) => {
    it(`decodes a payload of length 4n+${rest}`, () => {
      const payload = { email: 'zoe@example.com', name, exp: 1, iat: 0 };
      const encoded = encode(payload);
      expect(encoded.length % 4).toBe(rest);

      expect(service.decode(`h.${encoded}.s`)).toEqual(payload);
      expect(service.getExpiration(`h.${encoded}.s`)).toBe(1000);
    });
  });

  it('returns null for a payload of the impossible length 4n+1', () => {
    spyOn(console, 'error');
    expect(service.decode('h.eyJhI.s')).toBeNull();
  });
});
