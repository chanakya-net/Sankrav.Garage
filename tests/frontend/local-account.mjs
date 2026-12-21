// Disposable local Identity + Garage stacks only. No traces, URLs, sessions or mail contents in output.
import { chromium } from "@playwright/test";
import { createHash, createHmac, randomUUID, X509Certificate } from "node:crypto";
import { readFileSync } from "node:fs";
import { homedir } from "node:os";
import { strict as assert } from "node:assert";

const origin = "https://garage.sankrav.test";
const account = "accounts.sankrav.test";
const {
  IDENTITY_HTTPS_PORT = "8443",
  IDENTITY_MAIL_PORT = "8125",
  IDENTITY_CERT_FILE,
  GARAGE_IDENTITY_DIR,
} = process.env;
const pins = [
  (GARAGE_IDENTITY_DIR ?? homedir() + "/.local/share/garage-private/identity") + "/tls.crt",
  IDENTITY_CERT_FILE,
].map((file) => {
  const certificate = new X509Certificate(readFileSync(file));
  const key = certificate.publicKey.export({ type: "spki", format: "der" });
  return createHash("sha256").update(key).digest("base64");
});
for (const port of [IDENTITY_HTTPS_PORT, IDENTITY_MAIL_PORT]) assert(/^\d{1,5}$/.test(port));
const context = await chromium.launchPersistentContext("", {
  channel: "chromium",
  viewport: null,
  locale: "en-IN",
  args: [
    "--ignore-certificate-errors-spki-list=" + pins.join(","),
    "--host-resolver-rules=MAP garage.sankrav.test 127.0.0.1, MAP " +
      account +
      ":8443 127.0.0.1:" +
      IDENTITY_HTTPS_PORT,
  ],
});

context.setDefaultTimeout(12_000);
const tab = context.pages()[0];
const cdp = await context.newCDPSession(tab);
const manifestId = origin + "/";
let installed = false;
let page = tab;
const email = "browser-" + randomUUID() + "@sankrav.test";
const responses = [];
const password = "Test-" + randomUUID() + "-A8!";
let phase = "sign-in";

async function messageText(address) {
  const api = "http://127.0.0.1:" + IDENTITY_MAIL_PORT + "/api/v1/";
  for (let i = 0; i < 30; i++) {
    const mail = await (await fetch(api + "messages")).json();
    const message = mail.messages.find((m) => m.To.some((r) => r.Address === address));
    if (message) {
      const contents = await (await fetch(api + "message/" + message.ID)).json();
      return contents.Text;
    }
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  throw new Error("Mail unavailable");
}

async function createWorkshop() {
  await page.locator('input[formcontrolname="name"]').fill("Local test workshop");
  await page.locator('input[formcontrolname="phone"]').fill("+919876543210");
  await page.locator('textarea[formcontrolname="address"]').fill("42 Ring Road");
  await page.getByRole("button", { name: "Create workshop" }).click();
}

// RFC 6238 fixture for this run's synthetic account. Never persist or log the enrollment secret.
function authenticatorCode(key) {
  const bits = key
    .replaceAll(/[^A-Z2-7]/g, "")
    .split("")
    .map((c) => "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".indexOf(c).toString(2).padStart(5, "0"))
    .join("");
  const bytes = Buffer.from(bits.match(/.{8}/g).map((byte) => parseInt(byte, 2)));
  const step = Buffer.alloc(8);
  step.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30_000)));
  const digest = createHmac("sha1", bytes).update(step).digest();
  const value = digest.readUInt32BE(digest.at(-1) & 15) & 0x7fffffff;
  return String(value % 1000000).padStart(6, "0");
}

async function verifyOwner() {
  phase = "account security";
  const popup = context.waitForEvent("page");
  await page.getByRole("link", { name: "Manage Sankrav Account" }).click();
  const security = await popup;
  await security.locator("#mfa-begin-button").click();
  phase = "authenticator enrolment";
  const key = await security.locator("[data-mfa-key]").innerText();
  await security.locator("#mfa-first-code").fill(authenticatorCode(key));
  await security.locator("form:has(#mfa-first-code) button[type=submit]").click();
  await security.locator("[data-recovery-codes]").waitFor();
  await security.close();
  phase = "fresh owner sign-in";
  await page.getByRole("button", { name: "Continue", exact: true }).click();
  await page.locator("#signin-identifier").fill(email);
  await page.locator("#signin-password").fill(password);
  await page.locator("form.auth-form:has(#signin-password) button[type=submit]").click();
  phase = "authenticator challenge";
  await page.locator("#mfa-totp-code").waitFor();
  // Wait for the next valid step to avoid reusing the enrollment proof.
  await new Promise((resolve) => setTimeout(resolve, 31_000 - (Date.now() % 30_000)));
  await page.locator("#mfa-totp-code").fill(authenticatorCode(key));
  await page.locator("form:has(#mfa-totp-code) button[type=submit]").click();
  phase = "owner workshop";
  await page.waitForURL(origin + "/workshop-setup");
  assert.equal(await page.locator('input[formcontrolname="name"]').inputValue(), "Local test workshop");
  assert.equal(await page.locator('input[formcontrolname="phone"]').inputValue(), "+919876543210");
  assert.equal(await page.locator('textarea[formcontrolname="address"]').inputValue(), "42 Ring Road");
  await page.getByRole("button", { name: "Create workshop" }).click();
  await page.waitForURL(origin + "/app/jobs");
  await page.getByText("No open jobs yet").waitFor();
}

async function inviteStaff() {
  phase = "invite staff";
  const address = "mechanic-" + randomUUID() + "@sankrav.test";
  await page.goto(origin + "/app/staff");
  await page.locator("#invite-email").fill(address);
  const sent = page.waitForResponse((r) => r.request().method() === "POST" && r.url().endsWith("/invitations"));
  await page.getByRole("button", { name: "Send invitation" }).click();
  assert((await sent).ok());
  phase = "invitation mail";
  const body = await messageText(address);
  const link = body.match(/https:\/\/accounts\.sankrav\.test:8443\/Account\/Invitation#[\w.-]+/)[0];
  const code = body.match(/\b\d{8}\b/)[0];
  const invited = await context.browser().newContext();
  try {
    phase = "invitee registration";
    const shared = process.env.GARAGE_TEST_SHARED_JOIN === "1";
    const invitePassword = "Test-" + randomUUID() + "-A8!";
    const guest = await invited.newPage();
    guest.setDefaultTimeout(10_000);
    if (shared) {
      await guest.goto(origin + "/sign-in");
      await guest.getByLabel("Shared phone").check();
    }
    await guest.goto(link);
    await guest.locator("#create-name").fill("Test Mechanic");
    await guest.locator("#create-password").fill(invitePassword);
    await guest.locator("#invitation-register [name=accepted]").check();
    await guest.locator("#invitation-code").fill(code);
    await guest.locator("#invitation-register button[type=submit]").click();
    phase = "invitee enrolment";
    const key = await guest.locator("[data-mfa-key]").innerText();
    await guest.locator("#mfa-first-code").fill(authenticatorCode(key));
    await guest.locator("form:has(#mfa-first-code) button[type=submit]").click();
    await guest.locator("[data-recovery-codes]").waitFor();
    phase = "invitation handoff";
    await guest.locator("#invitation-continue button").click();
    const proceed = guest.locator('form[action*="Continue"] button[type=submit]').first();
    const enter = guest.getByRole("link", { name: "Continue on the web" });
    await enter.or(proceed).or(guest.locator("#signin-identifier")).first().waitFor();
    if (await proceed.isVisible()) await proceed.click();
    if (shared) {
      phase = "shared join fresh sign-in";
      await guest.locator("#signin-identifier").fill(address);
      await guest.locator("#signin-password").fill(invitePassword);
      await guest.locator("form.auth-form:has(#signin-password) button[type=submit]").click();
      await guest.locator("#mfa-totp-code").waitFor();
      await new Promise((resolve) => setTimeout(resolve, 31_000 - (Date.now() % 30_000)));
      await guest.locator("#mfa-totp-code").fill(authenticatorCode(key));
      await guest.locator("form:has(#mfa-totp-code) button[type=submit]").click();
    }
    phase = "joined workshop";
    await enter.or(proceed).first().waitFor();
    if (await proceed.isVisible()) await proceed.click();
    await enter.click();
    await guest.waitForURL(origin + "/app/jobs");
    await guest.getByText("Local test workshop").first().waitFor();
    await guest.getByText("No open jobs yet").waitFor();
    if (shared) {
      phase = "shared role";
      assert(
        await guest.evaluate(() => {
          const session = JSON.parse(sessionStorage.getItem("garage.auth.session.temporary"));
          return session?.rememberMe === false && session?.activeWorkshop?.role === "Mechanic";
        }),
      );
    }
  } finally {
    await invited.close();
  }
}

async function verifyAppChannel(cancel = false) {
  const app = await page.context().newPage();
  await app.goto(origin + "/app-open/android");
  phase = "app start";
  const verifier = randomUUID().replaceAll("-", "") + randomUUID().slice(0, 11);
  const installationId = randomUUID();
  const challenge = createHash("sha256").update(verifier).digest("base64url");
  const { attempt, signInUrl } = await app.evaluate(
    async (body) =>
      (
        await fetch("/api/identity/app/start", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(body),
        })
      ).json(),
    { channel: "android", challenge, installationId, forceFresh: cancel },
  );
  assert.equal(new URL(signInUrl).origin, origin);
  phase = "app redirect";
  const automatic = app.waitForResponse((response) => response.url().startsWith(origin + "/app-return/android"));
  await app.goto(signInUrl);
  if (cancel) {
    phase = "cancelled app authentication";
    await app.locator("a[data-cancel-link]").click();
  }
  assert.equal((await automatic).status(), 204);
  phase = "manual app return";
  const manual = app.getByRole("link", { name: "Return to Sankrav Garage" });
  const returnUrl = await manual.getAttribute("href");
  await manual.click();
  phase = "app fallback";
  await app.waitForURL(origin + "/app-return/android");
  await app.getByText(/Open this link on a phone/).waitFor();
  assert(await app.evaluate(() => sessionStorage.length === 0));
  phase = "app replay";
  const returnCode = new URL(returnUrl).hash.slice(1);
  const responses = await app.evaluate(
    async (body) => {
      const finish = async () =>
        (
          await fetch("/api/identity/app/complete", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify(body),
          })
        ).json();
      const first = await finish();
      const second = await finish();
      return [first.outcome, second.outcome, !!first.session, !!second.session];
    },
    { attempt, returnCode, verifier, installationId },
  );
  assert.deepEqual(responses, [cancel ? "restart" : "signed-in", "restart", !cancel, false]);
  await app.close();
}

try {
  phase = "install";
  await tab.goto(origin + "/sign-in");
  await tab.getByRole("button", { name: "Continue with Sankrav Account" }).waitFor();
  await cdp.send("PWA.install", { manifestId, installUrlOrBundleUrl: manifestId });
  installed = true;
  await cdp.send("PWA.changeAppUserSettings", { manifestId, displayMode: "standalone" });
  const launched = context.waitForEvent("page");
  await cdp.send("PWA.launch", { manifestId });
  page = await launched;
  await page.getByRole("button", { name: "Continue with Sankrav Account" }).waitFor();
  assert(await page.evaluate(() => matchMedia("(display-mode: standalone)").matches));
  phase = "sign-in";
  page.on("response", (response) => {
    const { pathname } = new URL(response.url());
    if (pathname.startsWith("/api/identity/")) responses.push([pathname.split("/").at(-1), response.status()]);
  });
  await page.getByRole("button", { name: "Continue with Sankrav Account" }).click();
  phase = "registration";
  await page.locator('a[href*="/Account/Create"]').click();
  assert.equal(new URL(page.url()).hostname, account);
  await page.locator("#create-name").fill("Garage Browser Test");
  await page.locator("#create-email").fill(email);
  await page.locator("#create-password").fill(password);
  await page.locator("[name=accepted]").check();
  await page.locator("form.auth-form button[type=submit]").click();
  phase = "email confirmation";
  await page.locator("#verify-code").waitFor();
  await page.locator("#verify-code").fill((await messageText(email)).match(/\b\d{6}\b/)[0]);
  await page.locator("#confirmation button[type=submit]").click();
  phase = "account sign-in";
  await page.locator('.panel-footer a[href*="/Account/SignIn"]').click();
  await page.locator("#signin-identifier").fill(email);
  await page.locator("#signin-password").fill(password);
  await page.locator("form.auth-form:has(#signin-password) button[type=submit]").click();
  phase = "callback";
  await page.waitForURL((url) =>
    [origin + "/workshop-setup", "/Account/ContinueAs"].includes(
      url.origin === origin ? url.origin + url.pathname : url.pathname,
    ),
  );
  if (new URL(page.url()).pathname === "/Account/ContinueAs") {
    await page.locator('form[action*="Continue"] button[type=submit]').first().click();
    await page.waitForURL(origin + "/workshop-setup");
  }
  assert.deepEqual(responses, [
    ["bootstrap", 200],
    ["start", 200],
    ["callback", 303],
    ["bootstrap", 200],
    ["complete", 200],
  ]);
  phase = "service worker";
  await page.waitForFunction(async () => !!(await navigator.serviceWorker.getRegistration())?.active);
  await page.reload();
  await page.waitForURL(origin + "/workshop-setup");
  phase = "app channel and replay";
  await verifyAppChannel();
  await verifyAppChannel(true);
  phase = "first use owner gate";
  await createWorkshop();
  await page.getByRole("heading", { name: "Two-step verification needed" }).waitFor();
  if (process.env.GARAGE_TEST_MFA === "1" || process.env.GARAGE_TEST_INVITE === "1") await verifyOwner();
  if (process.env.GARAGE_TEST_INVITE === "1") await inviteStaff();
  phase = "sign-out";
  const signOut = page.waitForResponse((r) => r.url() === origin + "/api/auth/sign-out");
  await page.getByRole("button", { name: "Sign out", exact: true }).click();
  assert.equal((await signOut).status(), 200);
  await page.getByText(/Signing out of your Sankrav Account/).waitFor();
  assert(
    await page.evaluate(async () => {
      for (const name of await caches.keys()) {
        for (const request of await (await caches.open(name)).keys()) {
          if (/^\/(api|join|sign-in|app-sign-in|app-return)(\/|$)/.test(new URL(request.url).pathname)) return false;
        }
      }
      return sessionStorage.length === 0;
    }),
  );
  console.log("PASS", context.browser()?.version(), responses);
} catch {
  console.error("Local account test failed at", phase, responses);
  process.exitCode = 1;
} finally {
  try {
    if (installed) await cdp.send("PWA.uninstall", { manifestId });
  } finally {
    await context.close();
  }
}
