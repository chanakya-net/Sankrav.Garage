import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync, writeFileSync } from 'node:fs';

// Sankrav Garage brand kit. Android supplies the adaptive launcher's outer mask.
const icons = 'src/frontend/sankrav-garage/public/icons/';
const maskable = readFileSync(icons + 'install-icon-maskable.svg');
const tile = readFileSync(icons + 'icon-512x512.png');
const hash = (bytes) => createHash('sha256').update(bytes).digest('hex');
const exportsByLayer = {
  background: 'res/drawable-xxxhdpi/launcher_background.png',
  foreground: 'res/drawable-xxxhdpi/launcher_foreground.png',
  monochrome: 'res/drawable-xxxhdpi/launcher_monochrome.png',
};

async function render({ source, layer }) {
  const svg = new DOMParser().parseFromString(source, 'image/svg+xml').documentElement;
  const rect = svg.querySelector('rect[fill="url(#garage-tile)"]');
  const gradient = svg.querySelector('linearGradient#garage-tile');
  const artwork = svg.querySelector(':scope > g');
  const emblem = artwork?.querySelector(':scope > g');
  if (!rect || !gradient || !artwork || !emblem || svg.getAttribute('viewBox') !== '0 0 128 128') {
    throw Error('Unexpected install icon geometry');
  }
  const size = 432;
  svg.setAttribute('width', size);
  svg.setAttribute('height', size);
  // Android clips a 108 dp adaptive layer to its middle 72 dp. Extend only
  // the gradient tile into the overscan so the visible vehicle mark keeps its proportions.
  svg.setAttribute('viewBox', '-32 -32 192 192');
  if (layer === 'background') {
    gradient.setAttribute('x1', '-20');
    gradient.setAttribute('y1', '-24');
    gradient.setAttribute('x2', '148');
    gradient.setAttribute('y2', '152');
    svg.replaceChildren(svg.querySelector('defs'), rect);
    for (const axis of ['x', 'y']) rect.setAttribute(axis, '-32');
    for (const edge of ['height', 'width']) rect.setAttribute(edge, '192');
  } else {
    rect.remove();
  }

  const canvas = document.createElement('canvas');
  canvas.width = canvas.height = size;
  const ctx = canvas.getContext('2d');
  async function draw(node) {
    const img = new Image();
    img.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(new XMLSerializer().serializeToString(node));
    await img.decode();
    ctx.drawImage(img, 0, 0);
  }
  if (layer === 'monochrome') {
    // The themed launcher takes its colour from Android. Draw the white vehicle and wrench
    // silhouette, then cut out the inner S-mark so it remains visible in the alpha mask.
    const silhouette = svg.cloneNode(true);
    silhouette.querySelector(':scope > g > g')?.remove();
    await draw(silhouette);
    ctx.globalCompositeOperation = 'destination-out';
    const cutout = svg.cloneNode(false);
    const group = artwork.cloneNode(false);
    group.appendChild(emblem.cloneNode(true));
    cutout.appendChild(group);
    await draw(cutout);
  } else {
    await draw(svg);
  }
  return canvas.toDataURL().split(',')[1];
}

async function rasterize(page, layer) {
  const data = await page.evaluate(render, { source: maskable.toString('utf8'), layer });
  return Buffer.from(data, 'base64');
}

export async function writeIcons(page, androidRoot, emit, refresh) {
  emit('res/drawable-nodpi/brand_symbol.png', tile);
  const stamp = 'src/mobile/brand-digests.json';
  const digests = { 'install-icon-maskable.svg': hash(maskable), 'icon-512x512.png': hash(tile) };
  for (const [layer, path] of Object.entries(exportsByLayer)) {
    if (refresh) emit(path, await rasterize(page, layer));
    const bytes = readFileSync(androidRoot + '/' + path);
    assert.equal(bytes.readUInt32BE(16), 432);
    assert.equal(bytes.readUInt32BE(20), 432);
    digests[path] = hash(bytes);
  }
  // Compare bytes on every host without requiring identical SVG anti-aliasing across different operating systems.
  if (refresh) writeFileSync(stamp, JSON.stringify(digests, null, 2) + '\n');
  assert.deepEqual(digests, JSON.parse(readFileSync(stamp, 'utf8')), 'Regenerate brand with --icons');
  emit('res/mipmap-anydpi/ic_launcher.xml', `<?xml version="1.0" encoding="utf-8"?>
<adaptive-icon xmlns:android="http://schemas.android.com/apk/res/android">
    <background android:drawable="@drawable/launcher_background" />
    <foreground android:drawable="@drawable/launcher_foreground" />
    <monochrome android:drawable="@drawable/launcher_monochrome" />
</adaptive-icon>
`);
}
