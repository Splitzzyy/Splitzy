/** The group invite someone opened before signing in (#236), so they return to it afterwards. */
const KEY = 'pendingInvite';
const MAX_AGE_MS = 24 * 60 * 60 * 1000;

/** What the API issues: 128 bits, base64url. Only this is stored and put in a route, never a URL from outside. */
export function isInviteToken(token: unknown): token is string {
  return typeof token === 'string' && /^[A-Za-z0-9_-]{22}$/.test(token);
}

export function savePendingInvite(token: string): void {
  localStorage.setItem(KEY, JSON.stringify({ token, at: Date.now() }));
}

export function clearPendingInvite(): void {
  localStorage.removeItem(KEY);
}

export function pendingInviteToken(): string | null {
  try {
    const { token, at } = JSON.parse(localStorage.getItem(KEY) ?? '{}');
    const age = Date.now() - at; // NaN without a time, negative when the clock was changed
    if (isInviteToken(token) && age >= 0 && age < MAX_AGE_MS) return token;
  } catch { /* not ours: dropped below */ }
  clearPendingInvite();
  return null;
}
