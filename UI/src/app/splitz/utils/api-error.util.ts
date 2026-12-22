/** Message from a failed API call: the API sends a plain string or `{ message }`, a proxy in front of it an HTML page. */
export function apiErrorMessage(error: any, fallback: string): string {
  const body = error?.error;
  if (typeof body === 'string' && body.trim() && !body.trim().startsWith('<')) return body;
  return body?.message || fallback;
}
