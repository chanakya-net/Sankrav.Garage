export function isApiUrl(url: string): boolean {
  if (url.startsWith('/api/') || url === '/api') {
    return true;
  }

  try {
    const parsed = new URL(url, globalThis.location?.origin ?? 'http://localhost');
    return parsed.pathname.startsWith('/api/');
  } catch {
    return false;
  }
}

export const NGSW_BYPASS_HEADER = 'ngsw-bypass';
