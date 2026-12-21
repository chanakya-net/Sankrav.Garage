import assert from 'node:assert/strict';
import { test } from 'node:test';
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import {
  androidText,
  argumentOrder,
  errorCodeMap,
  errorMapKotlin,
  placeholders,
  validateTranslations,
} from './mobile-assets-strings.mjs';
import { checkContrast } from './mobile-assets-theme.mjs';

test('missing, blank and interpolated translations fail before native resources are emitted', () => {
  const source = { name: 'Name' };
  validateTranslations({ name: 'नाम' }, source);
  for (const missing of [{}, { name: '' }, { name: ' ' }, { name: '{{ name }}' }, { name: '%1$s' }, { name: '%@' }]) {
    assert.throws(() => validateTranslations(missing, source));
  }
});

test('placeholders accept only simple named {{ name }} tokens, repeats included', () => {
  assert.deepEqual(placeholders('Open {{ days }} days'), ['days']);
  assert.deepEqual(placeholders('{{days}} and {{  days  }} and {{ date_2 }}'), ['days', 'days', 'date_2']);
  assert.deepEqual(placeholders('No parameters, 50% done'), []);
  assert.deepEqual(argumentOrder('{{ b }} then {{ a }} then {{ b }}'), ['b', 'a']);
});

test('malformed braces, expressions and raw format directives are rejected', () => {
  const bad = [
    '{{ days', 'days }}', '{ days }', '{{ }}', '{{ days + 1 }}', '{{ a.b }}', '{{ a | upper }}', '{{ 1a }}',
    '{{{ days }}}', '${days}', '{{ days }} {{', '%s', '%1$s', '%d', '%@', '100%%', '{{ days }} %s', '%2$s {{ days }}',
  ];
  for (const text of bad) {
    assert.throws(() => placeholders(text), text);
    assert.throws(() => validateTranslations({ key: text }, { key: text }), text);
  }
});

test('locales may reorder placeholders but must keep the same names and counts', () => {
  const english = { key: '{{ version }} approved {{ approved }} declined {{ declined }} again {{ approved }}' };
  validateTranslations({ key: '{{ declined }} / {{ approved }} / {{ approved }} / {{ version }}' }, english);
  const wrong = [
    '{{ version }} {{ approved }} {{ declined }}',
    '{{ version }} {{ approved }} {{ approved }} {{ declined }} {{ extra }}',
    '{{ version }} {{ approved }} {{ approved }}',
    '{{ version }} {{ approved }} {{ declined }} {{ declined }}',
    'version approved declined',
  ];
  for (const text of wrong) assert.throws(() => validateTranslations({ key: text }, english), text);
});

test('android text uses indexed arguments in locked order, reuses repeats and escapes percent', () => {
  const order = ['version', 'approved', 'declined'];
  assert.equal(androidText('v{{ version }}', ['version']), 'v%1$s');
  assert.equal(androidText('{{ declined }} नामंज़ूर, {{ approved }} मंज़ूर, v{{ version }}', order), '%3$s नामंज़ूर, %2$s मंज़ूर, v%1$s');
  assert.equal(androidText('{{ approved }} of {{ approved }}', order), '%2$s of %2$s');
  assert.equal(androidText('Save {{ version }}% now', order), 'Save %1$s%% now');
  assert.equal(androidText("Don't <wait> & \"go\"... 5%", undefined), 'Don\\\'t &lt;wait&gt; &amp; \\"go\\"… 5%');
  assert.throws(() => androidText('{{ other }}', order), /not locked/);
});

test('the locked argument mapping matches the English reference and the compiled resources', () => {
  const locked = JSON.parse(readFileSync('src/mobile/string-arguments.json', 'utf8'));
  assert.deepEqual(locked.jobs_ageing, ['days']);
  assert.deepEqual(locked.jobs_due_on, ['date']);
  assert.deepEqual(locked.work_estimate_waiting, ['version', 'count']);
  assert.deepEqual(locked.documents_version_badge, ['version']);
  assert.deepEqual(locked.alerts_kind_approval_answered, ['version', 'approved', 'declined']);
  assert.deepEqual(locked.sign_out_queue_summary, ['preparing', 'waiting', 'uploading', 'failed', 'blocked']);
  const reference = JSON.parse(readFileSync('src/frontend/sankrav-garage/public/assets/i18n/en-IN.json', 'utf8'));
  assert.equal(reference.jobs.ageing, 'Open {{ days }} days');
  const directories = ['values', ...['bn', 'gu', 'hi', 'kn', 'ml', 'mr', 'ta', 'te'].map((code) => `values-${code}-rIN`)];
  for (const directory of directories) {
    const xml = readFileSync(`src/mobile/android/app/src/main/res/${directory}/strings.xml`, 'utf8');
    assert.doesNotMatch(xml, /\{\{|\}\}/, directory);
    for (const [key, names] of Object.entries(locked)) {
      const body = xml.match(new RegExp(`<string name="${key}">(.*)</string>`))?.[1] ?? '';
      const found = new Set(Array.from(body.matchAll(/%(\d+)\$s/g), (match) => Number(match[1])));
      assert.deepEqual([...found].sort(), names.map((_, index) => index + 1), `${directory} ${key}`);
    }
  }
});

test('error code allowlist rejects malformed codes and missing resources and emits a Kotlin map', () => {
  const names = ['error_generic', 'error_job_not_found'];
  const entries = errorCodeMap({ 'Job.NotFound': 'error_job_not_found', 'Request.Invalid': 'error_generic' }, names);
  assert.deepEqual(entries.map(([code]) => code), ['Job.NotFound', 'Request.Invalid']);
  assert.throws(() => errorCodeMap({ 'Job.NotFound': 'error_missing' }, names), /missing string/);
  assert.throws(() => errorCodeMap({ 'job_not_found': 'error_generic' }, names), /Malformed/);
  assert.throws(() => errorCodeMap({ 'Job.Not.Found': 'error_generic' }, names), /Malformed/);
  const kotlin = errorMapKotlin(entries);
  assert.match(kotlin, /"Job.NotFound" to R.string.error_job_not_found,/);
  const shipped = JSON.parse(readFileSync('src/mobile/error-codes.json', 'utf8'));
  for (const code of ['Auth.InvalidRefreshToken', 'Invitation.InvalidOrExpired', 'Identity.Unavailable', 'Job.RevisionConflict', 'RateLimit.Unavailable']) {
    assert.ok(Object.hasOwn(shipped, code), code);
  }
});

test('every stage 1 and 2 server error code in the C# source is in the allowlist', () => {
  const sources = [];
  const walk = (directory) => {
    for (const entry of readdirSync(directory, { withFileTypes: true })) {
      if (entry.isDirectory()) walk(join(directory, entry.name));
      else if (entry.name.endsWith('.cs')) sources.push(join(directory, entry.name));
    }
  };
  walk('src/backend/sankrav-garage');
  const found = new Set();
  for (const file of sources) {
    for (const match of readFileSync(file, 'utf8').matchAll(/"((?:Auth|Invitation|Workshop|Customer|Vehicle|Job|RateLimit|Photo|Approval|Completion|Estimate|Favourite|Line|Work|Document)\.[A-Z][A-Za-z]+)"/g)) {
      found.add(match[1]);
    }
  }
  assert.ok(found.size > 30, 'Expected to find the server error codes');
  const shipped = JSON.parse(readFileSync('src/mobile/error-codes.json', 'utf8'));
  const internalOnly = new Set(['Auth.PermissionNotDeclared']);
  const missing = [...found].filter((code) => !Object.hasOwn(shipped, code) && !internalOnly.has(code));
  assert.deepEqual(missing, []);
});

test('contrast checks include transparent status backgrounds composited over the native surface', () => {
  const white = [255, 255, 255, 255];
  const black = [0, 0, 0, 255];
  const roles = {
    surface: white, surface2: white, bg: white, ink: black, ink2: black, muted: black, mutedOnSurface2: black,
    primarySoft: [0, 0, 0, 15], primaryInk: black, danger: black, dangerOnSolid: white,
    primary: black, primaryFg: white, successFg: black, successBg: white, dangerFg: black, dangerBg: white,
    warnFg: black, warnBg: white, infoFg: black, infoBg: [0, 0, 0, 10],
  };
  const palette = { id: 'sample', theme: 'light', roles };
  checkContrast(palette);
  roles.infoBg = [0, 0, 0, 230];
  assert.throws(() => checkContrast(palette), /infoFg on infoBg/);
  roles.infoFg = white;
  checkContrast(palette);
  roles.muted = [255, 255, 255, 40];
  assert.throws(() => checkContrast(palette), /muted on surface/);
});
