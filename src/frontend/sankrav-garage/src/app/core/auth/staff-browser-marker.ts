/**
 * Marks this browser as a staff browser, so the customer approval page at /a/... refuses to take an answer here:
 * an adviser must not approve work on the customer's behalf from a workshop phone. The cookie holds no secret and
 * no session, only "1". It is set whenever a session is saved or found, and removed synchronously on sign-out or
 * when the app starts and finds no session. It lives as long as the session does: one year for a remembered sign-in,
 * and only until the browser closes (a session cookie, no Max-Age) when "remember me" was not ticked, so a shared
 * phone does not keep marking itself after a one-off sign-in is gone.
 *
 * SameSite=Lax, not Strict: the approval link is opened from an email app, which is a top-level GET navigation from
 * another site. A Strict cookie is not sent on that first GET /a/{token}, so the page could not see this is a staff
 * browser. Lax still keeps it off cross-site sub-requests and cross-site POSTs.
 */
export const STAFF_MARKER_COOKIE = 'sg_staff_signed_in';
const ONE_YEAR_SECONDS = 365 * 24 * 60 * 60;

function secureSuffix(): string {
  return globalThis.location?.protocol === 'https:' ? '; Secure' : '';
}

/** The cookie attributes, kept in one place so setting and clearing always match. */
export function staffMarkerAttributes(): string {
  return `Path=/; SameSite=Lax${secureSuffix()}`;
}

/** `remembered`: the session survives the browser closing, so the marker does too; otherwise it is a session cookie. */
export function markStaffBrowser(remembered: boolean): void {
  try {
    if (typeof document !== 'undefined') {
      const lifetime = remembered ? `Max-Age=${ONE_YEAR_SECONDS}; ` : '';
      document.cookie = `${STAFF_MARKER_COOKIE}=1; ${lifetime}${staffMarkerAttributes()}`;
    }
  } catch {
    // Cookies may be blocked; the approval page then relies on its own checks.
  }
}

export function clearStaffBrowserMarker(): void {
  try {
    if (typeof document !== 'undefined') {
      document.cookie = `${STAFF_MARKER_COOKIE}=; Max-Age=0; ${staffMarkerAttributes()}`;
    }
  } catch {
    // Nothing to clear when cookies are blocked.
  }
}
