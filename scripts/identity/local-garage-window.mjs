#!/usr/bin/env bun
// Opens a separate, temporary browser window that reaches the local Garage. In that window only, links to
// https://garage.sankrav.com (the address in the approved WhatsApp button) open the same page on
// https://garage.sankrav.test. Nothing on the computer is changed: no hosts file, no certificate, no admin
// password. Closing the window or pressing Ctrl+C ends everything and removes the temporary profile.
//
//   bun scripts/identity/local-garage-window.mjs            Garage and WhatsApp Web
//   bun scripts/identity/local-garage-window.mjs <link>     one link copied from a WhatsApp message
import { execFileSync, spawn } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { homedir, tmpdir } from 'node:os';
import path from 'node:path';

const PUBLIC_HOST = 'garage.sankrav.com';
const LOCAL_HOST = 'garage.sankrav.test';
const ACCOUNT_HOST = 'accounts.sankrav.test';
const BROWSERS = ['Google Chrome', 'Brave Browser', 'Microsoft Edge', 'Chromium'];

function findBrowser() {
  if (process.env.GARAGE_BROWSER) return process.env.GARAGE_BROWSER;
  for (const name of BROWSERS) {
    for (const folder of ['/Applications', path.join(homedir(), 'Applications')]) {
      const file = path.join(folder, `${name}.app`, 'Contents/MacOS', name);
      if (existsSync(file)) return file;
    }
  }
  throw new Error(`Install one of these browsers, or set GARAGE_BROWSER: ${BROWSERS.join(', ')}.`);
}

/** The key fingerprint a Chromium browser accepts for one run instead of a trusted certificate. */
function fingerprint(certificate) {
  const key = execFileSync('openssl', ['x509', '-noout', '-pubkey'], { input: certificate });
  const der = execFileSync('openssl', ['pkey', '-pubin', '-outform', 'der'], { input: key });
  return execFileSync('openssl', ['dgst', '-sha256', '-binary'], { input: der }).toString('base64');
}

function servedCertificate(host, port) {
  try {
    return execFileSync('openssl', ['s_client', '-connect', `127.0.0.1:${port}`, '-servername', host], {
      input: '',
      stdio: ['pipe', 'pipe', 'ignore'],
      timeout: 5000,
    });
  } catch {
    return null;
  }
}

const link = process.argv[2];
if (link && (!URL.canParse(link) || new URL(link).origin !== `https://${PUBLIC_HOST}`)) {
  throw new Error(`The link must start with https://${PUBLIC_HOST}/.`);
}
const browser = findBrowser();
const garageCertificate = servedCertificate(LOCAL_HOST, 443);
if (!garageCertificate) throw new Error('The local Garage is not running on port 443.');
const accountCertificate = servedCertificate(ACCOUNT_HOST, 8443);

const profile = mkdtempSync(path.join(tmpdir(), 'garage-window-'));
let server;
let window;
let isClosed = false;
function close() {
  if (isClosed) return;
  isClosed = true;
  window?.kill();
  server?.stop(true);
  rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 });
}
process.on('exit', close);
for (const signal of ['SIGINT', 'SIGTERM', 'SIGHUP']) process.on(signal, () => process.exit(0));

const keyFile = path.join(profile, 'redirect.key');
const certFile = path.join(profile, 'redirect.crt');
execFileSync('openssl', [
  'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-days', '1', '-subj', `/CN=${PUBLIC_HOST}`,
  '-keyout', keyFile, '-out', certFile,
], { stdio: 'ignore' });
const redirectCertificate = readFileSync(certFile);
server = Bun.serve({
  hostname: '127.0.0.1',
  port: 0,
  tls: { key: readFileSync(keyFile), cert: redirectCertificate },
  fetch(request) {
    const url = new URL(request.url);
    return Response.redirect(`https://${LOCAL_HOST}${url.pathname}${url.search}`, 307);
  },
});

const accepted = [redirectCertificate, garageCertificate, accountCertificate].filter(Boolean).map(fingerprint);
window = spawn(browser, [
  `--user-data-dir=${path.join(profile, 'browser')}`,
  '--no-first-run',
  '--no-default-browser-check',
  `--host-resolver-rules=MAP ${PUBLIC_HOST} 127.0.0.1:${server.port}, MAP *.sankrav.test 127.0.0.1`,
  `--ignore-certificate-errors-spki-list=${accepted.join(',')}`,
  ...(process.env.GARAGE_BROWSER_ARGS?.split(' ') ?? []),
  ...(link ? [link] : [`https://${LOCAL_HOST}/`, 'https://web.whatsapp.com/']),
], { stdio: process.env.GARAGE_BROWSER_ARGS ? 'inherit' : 'ignore' });
window.on('exit', () => process.exit(0));
window.on('error', () => process.exit(1));
console.log('The window is open. Close it or press Ctrl+C to end. Your normal browser is not affected.');
