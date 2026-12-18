import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, rmSync } from 'node:fs';

const module = 'src/mobile/android/app';
const gradle = [
  '--continue', ':app:ktlint', ':app:detekt', ':app:lintDevelopmentDebug', ':app:lintStagingRelease', ':app:lintProductionRelease',
  ':app:testDevelopmentDebugUnitTest', ':app:assembleDevelopmentDebug', ':app:assembleStagingRelease', ':app:assembleProductionRelease',
];
const reports = new Map([
  ['ktlint.xml', 'ktlint'],
  ['detekt.xml', 'detekt'],
  ['lint-results-developmentDebug.xml', 'Android Lint'],
  ['lint-results-stagingRelease.xml', 'Android Lint'],
  ['lint-results-productionRelease.xml', 'Android Lint'],
]);
const androidReader = 'scripts/quality/mobile/android/reports.py';

function run(command, args, options) {
  const result = spawnSync(command, args, { stdio: 'inherit', ...options });
  if (result.error) throw result.error;
  if (result.signal) throw new Error(command + ' was terminated by ' + result.signal);
  return result.status;
}

export function mergeIssues(files, findings) {
  if (!Array.isArray(findings)) throw new Error('Incomplete native report');
  for (const { file, ...issue } of findings) {
    if (!file?.startsWith('src/mobile/') || file.includes('../') || !existsSync(file) ||
        !issue.rule || !issue.tool || !issue.message || !Number.isInteger(issue.line) || issue.line < 1 ||
        !Number.isInteger(issue.column) || issue.column < 1) throw new Error('Malformed or unlocated native finding');
    const items = files[file] ??= [];
    if (!items.some((existing) => JSON.stringify(existing) === JSON.stringify(issue))) items.push(issue);
  }
}

export function runAndroid(result) {
  const folder = module + '/build/reports/';
  // Require evidence from this invocation even when earlier Gradle outputs exist.
  for (const name of reports.keys()) rmSync(folder + name, { force: true });
  const tasks = existsSync('src/mobile/android/benchmark/build.gradle.kts') ? [...gradle, ':benchmark:assemble'] : gradle;
  const status = run('./gradlew', ['-Pdevelopment.garageHost=10.0.2.2', ...tasks], { cwd: 'src/mobile/android' });
  const missing = [];
  for (const [name, tool] of reports) {
    if (!existsSync(folder + name)) {
      missing.push(name);
      continue;
    }
    const json = execFileSync('python3', [androidReader, 'lint', folder + name, tool], { encoding: 'utf8', maxBuffer: 8 * 1024 * 1024 });
    mergeIssues(result.files, JSON.parse(json));
    if (!result.tools.includes(tool)) result.tools.push(tool);
  }
  if (missing.length) throw new Error('Missing Android reports: ' + missing.join(', '));
  if (status !== 0) throw new Error('Android validation failed');
  execFileSync('python3', [androidReader, 'unit'], { stdio: 'inherit' });
  execFileSync('python3', [androidReader, 'release'], { stdio: 'inherit' });
  execFileSync('python3', ['-B', 'scripts/quality/mobile/android/test_licences.py'], { stdio: 'inherit' });
  execFileSync('python3', ['scripts/quality/mobile/android/licences.py'], { stdio: 'inherit' });
}
