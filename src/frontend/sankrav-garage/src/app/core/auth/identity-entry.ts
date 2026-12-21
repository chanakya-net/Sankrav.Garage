/** Before Angular parses or logs a URL, take one in-memory copy, then remove the sensitive part. */
let entry: string | null = null;

export function captureEntry(): void {
  switch (location.pathname) {
    case '/join':
      entry = location.hash.slice(1);
      break;
    case '/app-sign-in': {
      const params = new URLSearchParams(location.search);
      entry = params.getAll('attempt').length === 1 ? params.get('attempt') : null;
      break;
    }
    default:
      // The fallback must not even inspect the return code.
      if (!/^\/app-(return|open)\//.test(location.pathname)) return;
  }
  history.replaceState(null, '', location.pathname);
}

export function takeEntry(): string | null {
  const value = entry;
  entry = null;
  return value;
}
