import { ChildProcess, spawn } from 'node:child_process';
import { createWriteStream, existsSync, mkdirSync, readFileSync, statSync } from 'node:fs';
import { createServer, request } from 'node:http';
import { AddressInfo, createServer as createTcpServer, Server } from 'node:net';
import { extname, join } from 'node:path';
import { DATABASE, sql } from './database';

const UI = join(__dirname, '..');
const WEB = join(UI, 'dist/e2e');
const API = join(UI, '../backend/splitzy-dotnet/bin/Release/net10.0');
// The policy of the live site, so that a page that breaks it fails here
const POLICY = readFileSync(join(UI, 'nginx.conf'), 'utf8').match(/add_header Content-Security-Policy "([^"]+)"/)![1];
const TYPES: Record<string, string> = {
  '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.woff2': 'font/woff2', '.png': 'image/png', '.svg': 'image/svg+xml', '.webmanifest': 'application/manifest+json'
};

/**
 * Playwright calls it before the first test: a new database, the API, and the web app on the same address, as nginx does.
 * What it returns runs after the last test, also when tests failed.
 */
export default async function start(): Promise<() => Promise<void>> {
  const undo: (() => unknown)[] = [];
  const stop = async () => {
    for (const step of undo.splice(0).reverse()) await Promise.resolve().then(step).catch(error => console.error('Clean-up:', error));
  };
  try {
    await sql('postgres', `DROP DATABASE IF EXISTS ${DATABASE} WITH (FORCE)`);
    await sql('postgres', `CREATE DATABASE ${DATABASE}`);
    undo.push(() => sql('postgres', `DROP DATABASE IF EXISTS ${DATABASE} WITH (FORCE)`));

    // In place of the message broker: hangs up at once, so no email is ever queued and no request waits for one
    const broker = createTcpServer(socket => socket.on('error', () => { }).destroy());
    const brokerPort = await listen(broker);
    undo.push(() => broker.close());

    const spare = createTcpServer();
    const apiPort = await listen(spare);
    await new Promise(done => spare.close(done));
    const web = webServer(apiPort);
    const url = `http://localhost:${await listen(web)}`;
    undo.push(() => { web.close(); web.closeAllConnections(); });

    const api = startApi(apiPort, brokerPort, url);
    undo.push(() => ended(api, () => api.kill()));
    for (const until = Date.now() + 60_000; ; await new Promise(done => setTimeout(done, 200))) {
      if (await fetch(`http://127.0.0.1:${apiPort}/health`).then(answer => answer.ok, () => false)) break;
      if (api.exitCode !== null || Date.now() > until) throw new Error('The API did not start, see UI/test-results/api.log');
    }
    process.env['E2E_URL'] = url;
  } catch (error) {
    await stop();
    throw error;
  }
  return stop;
}

const listen = (server: Server) => new Promise<number>((done, fail) =>
  server.once('error', fail).listen(0, '127.0.0.1', () => done((server.address() as AddressInfo).port)));

const ended = (child: ChildProcess, kill: () => void) => new Promise<void>(done => {
  if (child.exitCode !== null || !child.pid) return done();
  child.once('exit', () => done());
  kill();
});

function startApi(port: number, brokerPort: number, url: string): ChildProcess {
  // Real settings may be in the environment of this computer: none of them reaches the API
  const system = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/__|:|^(MW|OTEL|ASPNETCORE|LOG_FILE)/i.test(name)));
  mkdirSync(join(UI, 'test-results'), { recursive: true });
  const log = createWriteStream(join(UI, 'test-results/api.log'));
  const { SPLITZY_TEST_POSTGRES: server } = process.env;
  const api = spawn('dotnet', [join(API, 'splitzy-dotnet.dll')], {
    cwd: API,
    env: {
      ...system,
      ASPNETCORE_ENVIRONMENT: 'EndToEnd', // no appsettings of its own, so only the placeholders of appsettings.json
      ASPNETCORE_URLS: `http://127.0.0.1:${port}`,
      Postgres__ConnectionString: `${server};Database=${DATABASE}`,
      Jwt__Key: 'end-to-end-test-only-'.padEnd(40, 'a'),
      OtpJwt__Key: 'end-to-end-test-only-'.padEnd(40, 'b'),
      App__FrontendBaseUrl: url,
      MessagingService__HostName: '127.0.0.1',
      MessagingService__Port: String(brokerPort),
      Push__Enabled: 'false',
      Currencies: 'USD,EUR' // besides INR
    }
  });
  api.stdout.pipe(log, { end: false });
  api.stderr.pipe(log, { end: false });
  api.once('error', error => log.write(String(error)));
  return api;
}

/** The files of the build, index.html for the addresses of the app, and /api passed on to the API. */
function webServer(apiPort: number) {
  return createServer((req, res) => {
    const path = decodeURIComponent(new URL(req.url!, 'http://localhost').pathname);
    if (!path.startsWith('/api/')) {
      const file = [join(WEB, path), join(WEB, 'index.html')].find(name => existsSync(name) && statSync(name).isFile())!;
      res.writeHead(200, {
        'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream', ...(file.endsWith('.html') && { 'Content-Security-Policy': POLICY })
      }).end(readFileSync(file));
      return;
    }
    const passed = request({ port: apiPort, host: '127.0.0.1', path: req.url, method: req.method, headers: req.headers }, answer => {
      // The site has https, this address doesn't: WebKit would drop the refresh cookie
      const cookies = answer.headers['set-cookie']?.map(cookie => cookie.replace(/; secure/i, '').replace(/samesite=none/i, 'samesite=lax'));
      res.writeHead(answer.statusCode!, { ...answer.headers, ...(cookies && { 'set-cookie': cookies }) });
      answer.pipe(res);
    });
    passed.on('error', () => res.headersSent ? res.destroy() : res.writeHead(502).end());
    req.pipe(passed);
  });
}
