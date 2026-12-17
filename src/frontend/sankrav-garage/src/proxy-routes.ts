/**
 * Which proxy timeout an incoming path gets in `server.ts`. Kept apart from the server so it can be unit tested.
 * Photo uploads get the longest; anything that renders a PDF on the way gets the document timeout; the rest of /api
 * gets the short one.
 */

/** PUT /api/jobs/{jobId}/photos/{photoId}: up to 2 MB, which takes 25–60 s on a slow 2G/3G uplink. */
const PHOTO_UPLOAD_PATH = /^\/api\/jobs\/[^/]+\/photos\/[^/]+$/;

/**
 * Stage 5 writes that freeze a document and render its PDF before answering: making an estimate, saving the
 * completion summary, and delivering (which makes a completion summary first when none exists yet).
 */
const WORK_DOCUMENT_PATH = /^\/api\/jobs\/[^/]+\/(estimates|completion|delivery)\/?$/;

/** The customer's pages: shared documents under /d/ and approval requests under /a/. Served by the API, never the PWA. */
export function isCustomerPage(pathname: string): boolean {
  return pathname === '/d' || pathname.startsWith('/d/') || pathname === '/a' || pathname.startsWith('/a/');
}

export function isPhotoUpload(pathname: string, method: string | undefined): boolean {
  return method === 'PUT' && PHOTO_UPLOAD_PATH.test(pathname);
}

/** Routes that may render a PDF while the person waits, so they get the 30 s document timeout. */
export function isDocumentRoute(pathname: string): boolean {
  return (
    isCustomerPage(pathname) ||
    (pathname.startsWith('/api/') &&
      (pathname.includes('/documents') || pathname.endsWith('/pdf') || WORK_DOCUMENT_PATH.test(pathname)))
  );
}
