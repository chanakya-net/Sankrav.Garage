import { describe, expect, it } from 'vitest';
import type { EdgeRequest, EdgeSettings } from './proxy-edge';
import { decide, originHost, parseTrustedEdge } from './proxy-edge';

const EVENTS = '/internal/identity/events';
const LOGOUT = '/internal/identity/backchannel-logout';
const settings: EdgeSettings = {
  publicHost: 'garage.example.com',
  receiverHost: 'garage-receiver.example.com',
  trust: parseTrustedEdge('100.100.0.0/17'),
};

function request(change: Partial<EdgeRequest> = {}): EdgeRequest {
  return {
    method: 'GET', url: '/api/jobs', host: 'garage.example.com', peer: '::ffff:100.100.3.4',
    forwardedFor: '203.0.113.9', ...change,
  };
}

const receiver = (change: Partial<EdgeRequest> = {}) =>
  request({ method: 'POST', url: EVENTS, host: 'garage-receiver.example.com', ...change });

describe('trusted edge', () => {
  it('accepts single addresses and ranges', () => {
    const trust = parseTrustedEdge('172.30.76.5, 100.100.0.0/17,fd00::/8');
    expect(trust.trusts('172.30.76.5')).toBe(true);
    expect(trust.trusts('::ffff:100.100.127.255')).toBe(true);
    expect(trust.trusts('fd00::1')).toBe(true);
    expect(trust.trusts('172.30.76.6')).toBe(false);
    expect(trust.trusts('100.100.128.0')).toBe(false);
    expect(trust.trusts(undefined)).toBe(false);
  });

  it('trusts nobody when it is not set', () => {
    const trust = parseTrustedEdge(' ');
    expect(trust.configured).toBe(false);
    expect(trust.trusts('127.0.0.1')).toBe(false);
  });

  it.each(['edge', '10.0.0.0/0', '10.0.0.0/33', '10.0.0.0/', '10.0.0.0/8/8', '10.0.0.0/x', '10.0.0'])(
    'refuses to start with %s', (value) => {
      expect(() => parseTrustedEdge(value)).toThrow('TRUSTED_EDGE');
    });
});

describe('origins', () => {
  it('accepts only an exact HTTPS origin', () => {
    expect(originHost('PUBLIC_ORIGIN', 'https://garage.example.com')).toBe('garage.example.com');
    expect(originHost('PUBLIC_ORIGIN', '')).toBeNull();
    expect(() => originHost('PUBLIC_ORIGIN', 'http://garage.example.com')).toThrow('PUBLIC_ORIGIN');
    expect(() => originHost('PUBLIC_ORIGIN', 'https://garage.example.com/app')).toThrow('PUBLIC_ORIGIN');
  });
});

describe('site requests', () => {
  it('passes the public host and the visitor address to the API', () => {
    expect(decide(request(), settings)).toEqual({ kind: 'site', headers: {
      'x-forwarded-host': 'garage.example.com', 'x-forwarded-proto': 'https', 'x-forwarded-for': '203.0.113.9',
    } });
  });

  it('believes only the address the edge added last', () => {
    const decision = decide(request({ forwardedFor: '198.51.100.1, 203.0.113.9' }), settings);
    expect(decision).toMatchObject({ headers: { 'x-forwarded-for': '203.0.113.9' } });
  });

  it('uses the caller address when the forwarded one is missing or invalid', () => {
    for (const forwardedFor of [undefined, 'nonsense', '203.0.113.9,']) {
      expect(decide(request({ forwardedFor }), settings)).toMatchObject({
        headers: { 'x-forwarded-for': '::ffff:100.100.3.4' },
      });
    }
  });

  it('refuses another host and callers that bypass the edge', () => {
    expect(decide(request({ host: 'other.example.com' }), settings)).toEqual({ kind: 'refuse', status: 400 });
    expect(decide(request({ host: undefined }), settings)).toEqual({ kind: 'refuse', status: 400 });
    expect(decide(request({ peer: '203.0.113.50' }), settings)).toEqual({ kind: 'refuse', status: 400 });
    expect(decide(request({ url: 'http://garage.example.com/internal/x' }), settings)).toEqual({ kind: 'refuse', status: 400 });
  });

  it('never serves the receiver paths on the public host', () => {
    for (const url of [EVENTS, LOGOUT, '/internal/anything']) {
      expect(decide(request({ method: 'POST', url }), settings)).toEqual({ kind: 'refuse', status: 404 });
    }
  });

  it('ignores a forwarded address from an unknown caller in local development', () => {
    const local: EdgeSettings = { publicHost: null, receiverHost: null, trust: parseTrustedEdge(undefined) };
    expect(decide(request({ host: 'localhost:4000', peer: '127.0.0.1' }), local)).toEqual({
      kind: 'site', headers: { 'x-forwarded-for': '127.0.0.1' },
    });
  });
});

describe('health probe', () => {
  it('answers on an internal host name without the edge', () => {
    expect(decide(request({ url: '/healthz', host: '100.100.0.9:4000', peer: '10.0.0.1' }), settings))
      .toEqual({ kind: 'health' });
  });

  it('is not served on the receiver host', () => {
    expect(decide(receiver({ method: 'GET', url: '/healthz' }), settings)).toEqual({ kind: 'refuse', status: 404 });
  });
});

describe('Identity receiver', () => {
  it.each([['POST', EVENTS], ['POST', LOGOUT], ['HEAD', EVENTS], ['HEAD', LOGOUT]])('passes %s %s on', (method, url) => {
    expect(decide(receiver({ method, url, host: 'Garage-Receiver.example.com' }), settings)).toEqual({
      kind: 'receiver', headers: {
        'x-forwarded-host': 'garage-receiver.example.com', 'x-forwarded-proto': 'https', 'x-forwarded-for': '203.0.113.9',
      },
    });
  });

  it.each([
    ['GET', EVENTS], ['PUT', EVENTS], ['POST', '/'], ['POST', EVENTS + '/'], ['POST', EVENTS + '?a=1'],
    ['POST', EVENTS.toUpperCase()], ['POST', '/internal/identity/other'], ['POST', '/internal/identity/%65vents'],
    ['GET', '/api/jobs'], ['GET', '/health'], ['GET', '/d/token'],
  ])('answers 404 to %s %s', (method, url) => {
    expect(decide(receiver({ method, url }), settings)).toEqual({ kind: 'refuse', status: 404 });
  });

  it('refuses callers that bypass the edge', () => {
    expect(decide(receiver({ peer: '203.0.113.50' }), settings)).toEqual({ kind: 'refuse', status: 400 });
  });

  it('is off unless its own host is configured', () => {
    const off: EdgeSettings = { ...settings, receiverHost: null };
    expect(decide(receiver(), off)).toEqual({ kind: 'refuse', status: 400 });
  });
});
