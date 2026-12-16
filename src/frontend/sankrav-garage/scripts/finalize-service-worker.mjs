import fs from 'node:fs';
import path from 'node:path';

const browserDir = path.resolve('dist/sankrav-garage/browser');
const workerPath = path.join(browserDir, 'ngsw-worker.js');
const innerWorkerPath = path.join(browserDir, 'ngsw-angular-worker.js');
const wrapperSource = path.resolve('service-worker/protected-api-worker.js');

if (fs.existsSync(workerPath)) {
  fs.renameSync(workerPath, innerWorkerPath);
  fs.copyFileSync(wrapperSource, workerPath);
}
