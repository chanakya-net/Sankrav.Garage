import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname } from 'node:path';
import { createRequire } from 'node:module';
import { writeIcons } from './mobile-assets-icons.mjs';
import { writeStrings } from './mobile-assets-strings.mjs';
import { writeTokens } from './mobile-assets-theme.mjs';

// Resolve from the Bun workspace so local runs and CI use its pinned browser version.
const require = createRequire(new URL('../../src/package.json', import.meta.url));
const { chromium } = require('@playwright/test');
const check = process.argv.includes('--check');
const androidRoot = 'src/mobile/android/app/src/main';
const read = (path) => readFileSync(path, 'utf8');
const hash = (bytes) => createHash('sha256').update(bytes).digest('hex');
const stale = [];

function emit(path, content) {
  const file = androidRoot + '/' + path;
  if (existsSync(file) && readFileSync(file).equals(Buffer.from(content))) return;
  if (check) {
    stale.push(file);
    return;
  }
  mkdirSync(dirname(file), { recursive: true });
  writeFileSync(file, content);
}

function verifyFonts() {
  const fonts = [
    ['ibm_plex_sans', '3b031aa4216174205bd8471f88a49b91f093169e9e87bd5262242bc5967fe2e3'],
    ['plus_jakarta_sans', '89b3fb38aa0d275d7a731d0d817a4f1622b316b4d7fbdedcf02ee9099ff68bc8'],
  ];
  for (const [android, sha] of fonts) {
    assert.equal(hash(readFileSync(`${androidRoot}/res/font/${android}.ttf`)), sha, android);
  }
  const license = read('src/frontend/shared/ui/fonts/LICENSE');
  emit('res/raw/font_license.txt', license);
}

writeStrings(emit);
verifyFonts();
const browser = await chromium.launch();
try {
  const page = await browser.newPage();
  const css = read('src/frontend/shared/ui/styles/tokens.css');
  const service = read('src/frontend/shared/ui/src/theme/ib-theme.service.ts');
  const palettes = Array.from(service.matchAll(/\{ id: '([\w-]+)', name: '([^']+)' \}/g), ([, id, name]) => ({ id, name }));
  assert.equal(palettes[0]?.id, 'ib-default');
  assert.deepEqual(new Set(palettes.slice(1).map((p) => p.id)), new Set(Array.from(css.matchAll(/data-palette='([^']+)'/g), (m) => m[1])));
  await writeTokens(page, css, palettes, emit);
  await writeIcons(page, androidRoot, emit, !check && process.argv.includes('--icons'));
} finally {
  await browser.close();
}
assert.equal(stale.length, 0, 'Regenerate with bun scripts/quality/mobile-assets.mjs\n' + stale.join('\n'));
console.log('Verified Android web palettes, typography, licences and all nine native translations.');
