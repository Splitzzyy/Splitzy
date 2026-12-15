import { HttpTestingController, TestRequest } from '@angular/common/http/testing';

/** Waits until the condition holds, e.g. for work that runs once a Web Lock is granted (asynchronously). */
export async function until(condition: () => boolean, timeoutMs = 500): Promise<void> {
  for (let waited = 0; waited < timeoutMs && !condition(); waited += 5) await new Promise(resolve => setTimeout(resolve, 5));
  expect(condition()).withContext('condition not reached').toBeTrue();
}

/** Waits for requests to `url` and takes them (match() removes what it returns), including any duplicate. */
export async function sentRequests(http: HttpTestingController, url: string, timeoutMs = 500): Promise<TestRequest[]> {
  const requests: TestRequest[] = [];
  await until(() => (requests.push(...http.match(url)), requests.length > 0), timeoutMs);
  await new Promise(resolve => setTimeout(resolve, 20));
  requests.push(...http.match(url));
  return requests;
}
