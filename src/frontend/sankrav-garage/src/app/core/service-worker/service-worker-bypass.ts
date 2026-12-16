export function isApiUrl(url: string): boolean {
  if (url.startsWith('/api/') || url === '/api') {
    return true;
  }

  try {
    const baseOrigin = globalThis.location?.origin ?? 'http://localhost';
    const parsed = new URL(url, baseOrigin);
    if (parsed.origin !== baseOrigin) {
      return false;
    }
    return parsed.pathname === '/api' || parsed.pathname.startsWith('/api/');
  } catch {
    return false;
  }
}

export const NGSW_BYPASS_HEADER = 'ngsw-bypass';
