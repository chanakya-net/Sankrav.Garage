import { BlockList, isIP } from 'node:net';

/**
 * Decides which address a request is for, who the visitor is and what may pass. Kept apart from `server.ts` so it can
 * be unit tested.
 */

/** The only two requests Sankrav Identity sends. HEAD lets its Publisher check that they exist. */
const RECEIVER_PATHS = new Set(['/internal/identity/events', '/internal/identity/backchannel-logout']);
const RECEIVER_METHODS = new Set(['POST', 'HEAD']);

export interface EdgeTrust {
  /** False when no proxy is configured. Every caller is then treated as the visitor. */
  readonly configured: boolean;
  trusts(address: string | undefined): boolean;
}

export interface EdgeSettings {
  readonly publicHost: string | null;
  readonly receiverHost: string | null;
  readonly trust: EdgeTrust;
}

export interface EdgeRequest {
  readonly method: string;
  readonly url: string;
  readonly host: string | undefined;
  readonly peer: string | undefined;
  readonly forwardedFor: string | undefined;
}

export type EdgeDecision =
  | { readonly kind: 'site' | 'receiver'; readonly headers: Readonly<Record<string, string>> }
  | { readonly kind: 'health' }
  | { readonly kind: 'refuse'; readonly status: 400 | 404 };

/** Reads `TRUSTED_EDGE`: IP addresses or ranges, separated by commas. A mistake stops the server from starting. */
export function parseTrustedEdge(value: string | undefined): EdgeTrust {
  const entries = (value ?? '').split(',').map((entry) => entry.trim()).filter(Boolean);
  const list = new BlockList();
  for (const entry of entries) {
    const [address, prefix, extra] = entry.split('/');
    const family = isIP(address);
    const longest = family === 6 ? 128 : 32;
    const bits = prefix === undefined ? longest : Number(prefix);
    if (!family || extra !== undefined || prefix === '' || !Number.isInteger(bits) || bits < 1 || bits > longest) {
      throw new Error('TRUSTED_EDGE must list IP addresses or ranges');
    }
    list.addSubnet(address, bits, family === 6 ? 'ipv6' : 'ipv4');
  }
  return {
    configured: entries.length > 0,
    trusts: (address) => {
      const ip = plainAddress(address);
      const family = isIP(ip);
      return family !== 0 && list.check(ip, family === 6 ? 'ipv6' : 'ipv4');
    },
  };
}

/** An HTTPS origin's host, or null when the setting is empty. */
export function originHost(name: string, value: string | undefined): string | null {
  if (!value) {
    return null;
  }
  const url = new URL(value);
  if (url.protocol !== 'https:' || url.href !== url.origin + '/') {
    throw new Error(`${name} must be an HTTPS origin`);
  }
  return url.host;
}

export function decide(request: EdgeRequest, settings: EdgeSettings): EdgeDecision {
  const { publicHost, receiverHost, trust } = settings;
  const host = request.host?.toLowerCase();
  const trusted = trust.trusts(request.peer);
  const bypassed = trust.configured && !trusted;

  if (receiverHost !== null && host === receiverHost) {
    if (bypassed) return { kind: 'refuse', status: 400 };
    if (!isReceiverCall(request)) return { kind: 'refuse', status: 404 };
    return { kind: 'receiver', headers: forwardedHeaders(request, trusted, receiverHost) };
  }
  // Container health probes use an internal host name and do not come through the edge.
  if (request.url === '/healthz') {
    return { kind: 'health' };
  }
  // A full address in the request line could name a different host than the one checked here.
  if (!request.url.startsWith('/') || (publicHost !== null && (bypassed || host !== publicHost))) {
    return { kind: 'refuse', status: 400 };
  }
  if (request.url.startsWith('/internal/')) {
    return { kind: 'refuse', status: 404 };
  }
  return { kind: 'site', headers: forwardedHeaders(request, trusted, publicHost) };
}

function isReceiverCall(request: EdgeRequest): boolean {
  return RECEIVER_METHODS.has(request.method) && RECEIVER_PATHS.has(request.url);
}

function forwardedHeaders(request: EdgeRequest, trusted: boolean, host: string | null): Record<string, string> {
  const headers: Record<string, string> = {};
  if (host !== null) {
    headers['x-forwarded-host'] = host;
    headers['x-forwarded-proto'] = 'https';
  }
  // The edge adds the address it saw at the end. Anything before that was supplied by the caller.
  const seen = trusted ? request.forwardedFor?.split(',').at(-1)?.trim() : undefined;
  const visitor = seen && isIP(seen) ? seen : request.peer;
  if (visitor) {
    headers['x-forwarded-for'] = visitor;
  }
  return headers;
}

/** Node reports an IPv4 caller on a dual-stack socket as `::ffff:192.0.2.1`. */
function plainAddress(address: string | undefined): string {
  return address?.replace(/^::ffff:(?=\d+\.)/i, '') ?? '';
}
