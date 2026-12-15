/** Message from a failed API call: the API sends a plain string or `{ message }`. */
export function apiErrorMessage(error: any, fallback: string): string {
  const body = error?.error;
  if (typeof body === 'string' && body.trim()) return body;
  return body?.message || fallback;
}
