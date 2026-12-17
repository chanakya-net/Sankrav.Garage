import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { saveDiagnostics } from '../mobile-report.mjs';
import { verifyAndAnalyze } from './examples.mjs';
import { runAndroid } from './native-tools.mjs';
import { verifyAndroidTools } from './negative.mjs';
import { fingerprint, nativeSources, revision } from './repository.mjs';

const platform = process.argv[2] ?? 'android';
if (platform !== 'android') throw new Error('Only Android is configured right now.');
const sources = nativeSources(platform);
if (sources.length === 0) throw new Error('Missing native source suite');
const result = {
  platform,
  revision: revision(),
  fingerprint: fingerprint(platform),
  complete: false,
  created: new Date().toISOString(),
  tools: [],
  files: {},
};

function logErrors(files) {
  let errors = 0;
  for (const [file, issues] of Object.entries(files)) {
    for (const issue of issues) {
      if (issue.suppressed || issue.severity !== 'Error') continue;
      console.error(file + ':' + issue.line + ':' + issue.column, issue.rule, issue.message);
      errors++;
    }
  }
  if (errors > 0) throw new Error(errors + ' native errors');
}

const directory = mkdtempSync(join(tmpdir(), 'sankrav-garage-mobile-'));
try {
  saveDiagnostics(result);
  result.files = verifyAndAnalyze(platform, sources, directory);
  result.tools.push('Kotlin PSI');
  logErrors(result.files);
  verifyAndroidTools(directory);
  runAndroid(result);
  logErrors(result.files);
  if (result.revision !== revision() || result.fingerprint !== fingerprint(platform)) {
    throw new Error('Source or revision changed during analysis. Run again to produce current results.');
  }
  result.complete = true;
  console.log(platform + ' checks passed for ' + sources.length + ' handwritten files.');
} finally {
  saveDiagnostics(result);
  rmSync(directory, { recursive: true, force: true });
}
