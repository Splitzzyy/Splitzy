import { Client } from 'pg';

export const DATABASE = 'splitzy_e2e';

/** Runs one statement on the throwaway PostgreSQL of SPLITZY_TEST_POSTGRES (the variable of the API's own tests). */
export async function sql(database: string, text: string, values: unknown[] = []): Promise<any[]> {
  const { host, port = '5432', username, password } = settings();
  const client = new Client({ host, port: Number(port), user: username, password, database });
  await client.connect();
  try {
    return (await client.query(text, values)).rows;
  } finally {
    await client.end();
  }
}

/** "Host=localhost;Port=55432;..." with the names in lower case */
function settings(): Record<string, string | undefined> {
  const text = process.env['SPLITZY_TEST_POSTGRES'];
  if (!text) throw new Error('SPLITZY_TEST_POSTGRES is not set, see UI/README.md');
  const found: Record<string, string | undefined> = Object.fromEntries(text.split(';').filter(part => part.trim())
    .map(part => [part.split('=')[0].trim().toLowerCase(), part.slice(part.indexOf('=') + 1).trim()]));
  if (!['localhost', '127.0.0.1'].includes(found['host'] ?? '')) throw new Error('The end-to-end tests only use a PostgreSQL on this computer');
  if (!process.env['CI'] && (found['port'] ?? '5432') === '5432') throw new Error('Port 5432 is usually your own PostgreSQL: use a throwaway one on another port');
  return found;
}
