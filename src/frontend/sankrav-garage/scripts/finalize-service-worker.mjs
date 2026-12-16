import fs from 'node:fs';
import path from 'node:path';

const browserDir = path.resolve('dist/sankrav-garage/browser');
const workerPath = path.join(browserDir, 'ngsw-worker.js');
const innerWorkerPath = path.join(browserDir, 'ngsw-angular-worker.js');
const wrapperSource = path.resolve('service-worker/protected-api-worker.js');

if (fs.existsSync(workerPath)) {
  fs.renameSync(workerPath, innerWorkerPath);
  fs.copyFileSync(wrapperSource, workerPath);

  // Background Sync uploader (Android): the same queue and upload code as the page, bundled for the worker.
  const result = await Bun.build({
    entrypoints: [path.resolve('src/app/core/outbox/background-sync.worker.ts')],
    target: 'browser',
    format: 'iife',
    minify: true,
  });
  if (!result.success) {
    for (const log of result.logs) {
      console.error(log);
    }
    process.exit(1);
  }
  fs.writeFileSync(path.join(browserDir, 'garage-background-sync.js'), await result.outputs[0].text());
}
