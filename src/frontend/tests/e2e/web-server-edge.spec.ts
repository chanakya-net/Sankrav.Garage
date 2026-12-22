import { spawn, type ChildProcess } from 'node:child_process';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import path from 'node:path';
import { expect, test } from '@playwright/test';

// Runs the built web server the way Azure does: behind a proxy, with the API and its receiver port as separate targets.
const appDir = path.resolve(__dirname, '../../sankrav-garage');
const EVENTS = '/internal/identity/events';
const SITE = 'garage.example.com';
const RECEIVER = 'garage-receiver.example.com';

interface Reply { status: number; body: string }
interface Call { target: string; method: string; url: string; headers: http.IncomingHttpHeaders; body: string }

const calls: Call[] = [];
const servers: http.Server[] = [];
let web: ChildProcess;
let port: number;
let warnings = '';

async function listen(target: string): Promise<number> {
  const server = http.createServer((req, res) => {
    let body = '';
    req.on('data', (chunk) => { body += chunk; });
    req.on('end', () => {
      calls.push({ target, method: req.method ?? '', url: req.url ?? '', headers: req.headers, body });
      res.end(target);
    });
  });
  servers.push(server);
  await new Promise<void>((resolve) => { server.listen(0, '127.0.0.1', resolve); });
  return (server.address() as AddressInfo).port;
}

async function freePort(): Promise<number> {
  const server = http.createServer();
  await new Promise<void>((resolve) => { server.listen(0, '127.0.0.1', resolve); });
  const free = (server.address() as AddressInfo).port;
  await new Promise((resolve) => { server.close(resolve); });
  return free;
}

function send(method: string, url: string, host: string, body = '', agent?: http.Agent): Promise<Reply> {
  return new Promise((resolve, reject) => {
    const headers = { Host: host, 'X-Forwarded-For': '198.51.100.1, 203.0.113.9', 'X-Forwarded-Host': 'evil.example', Authorization: 'Bearer x' };
    const request = http.request({ host: '127.0.0.1', port, method, path: url, headers, agent }, (response) => {
      let text = '';
      response.on('data', (chunk) => { text += chunk; });
      response.on('end', () => { resolve({ status: response.statusCode ?? 0, body: text }); });
    });
    request.on('error', reject);
    request.end(body);
  });
}

test.beforeAll(async () => {
  const [api, receiver] = [await listen('api'), await listen('receiver')];
  port = await freePort();
  web = spawn('node', ['dist/sankrav-garage/server/server.mjs'], {
    cwd: appDir,
    stdio: ['ignore', 'inherit', 'pipe'],
    env: {
      PATH: process.env['PATH'], PORT: String(port), WEB_BIND_HOST: '127.0.0.1', TRUSTED_EDGE: '127.0.0.0/8',
      PUBLIC_ORIGIN: `https://${SITE}`, API_ORIGIN: `http://localhost:${api}`,
      RECEIVER_ORIGIN: `https://${RECEIVER}`, RECEIVER_TARGET: `http://localhost:${receiver}`,
    },
  });
  web.stderr?.on('data', (chunk) => { warnings += chunk; });
  await expect.poll(() => send('GET', '/healthz', 'probe').then((r) => r.status, () => 0), { timeout: 15_000 }).toBe(200);
});

test.afterAll(() => {
  web?.kill();
  for (const server of servers) server.close();
});

test.beforeEach(() => { calls.length = 0; });

test('sends site calls to the API under its own host name', async () => {
  expect(await send('GET', '/api/jobs?page=2', SITE)).toEqual({ status: 200, body: 'api' });
  expect(calls).toHaveLength(1);
  expect(calls[0]).toMatchObject({ target: 'api', url: '/api/jobs?page=2', headers: {
    'x-forwarded-host': SITE, 'x-forwarded-proto': 'https', 'x-forwarded-for': '203.0.113.9',
  } });
  expect(calls[0].headers.host).toMatch(/^localhost:/);
});

test('passes only Identity messages to the receiver port', async () => {
  expect(await send('POST', EVENTS, RECEIVER, '{"id":1}')).toEqual({ status: 200, body: 'receiver' });
  expect((await send('HEAD', EVENTS, RECEIVER)).status).toBe(200);
  expect(calls.map(({ target, method }) => [target, method])).toEqual([['receiver', 'POST'], ['receiver', 'HEAD']]);
  expect(calls[0]).toMatchObject({ body: '{"id":1}', headers: {
    'x-forwarded-host': RECEIVER, 'x-forwarded-proto': 'https', authorization: 'Bearer x',
  } });
});

test('keeps the two addresses apart', async () => {
  for (const url of ['/', '/api/jobs', '/health', '/healthz', '/internal/identity/other']) {
    expect((await send('GET', url, RECEIVER)).status).toBe(404);
  }
  expect((await send('GET', EVENTS, RECEIVER)).status).toBe(404);
  expect((await send('POST', EVENTS, SITE)).status).toBe(404);
  expect((await send('POST', EVENTS, 'other.example.com')).status).toBe(400);
  expect(calls).toEqual([]);
});

test('keeps nothing from earlier requests on a busy connection', async () => {
  const agent = new http.Agent({ keepAlive: true, maxSockets: 1 });
  for (let i = 0; i < 15; i++) {
    expect((await send('GET', '/api/jobs', SITE, '', agent)).status).toBe(200);
  }
  agent.destroy();
  // Node warns once more than ten handlers of one kind pile up on a connection.
  expect(warnings).not.toContain('MaxListenersExceededWarning');
});
