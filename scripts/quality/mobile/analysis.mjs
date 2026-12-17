import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { limits } from '../scope.mjs';

const options = { encoding: 'utf8', maxBuffer: 32 * 1024 * 1024 };
const descriptions = {
  'max-len': 'Keep the line within ' + limits.lineLength + ' characters.',
  'max-lines': 'Keep the file within ' + limits.lines + ' lines.',
  'max-lines-per-function': 'Keep the function within ' + limits.functionLines + ' lines.',
  'max-params': 'Accept at most ' + limits.parameters + ' parameters.',
  'max-depth': 'Limit nested control flow to ' + limits.depth + ' levels.',
  'view-io': 'Move network or database access out of the view.',
  'feature-import': 'Use app navigation or a shared contract for cross-feature communication.',
  'unsafe-log': 'Remove direct logging of application data.',
  'literal-theme': 'Read visual values from the native theme.',
  unlocalized: 'Use a localized resource for this control or accessibility label.',
  'parse-error': 'The native compiler could not parse this source file.',
  'invalid-suppression': 'Provide a specific rule, reason and adjacent finding. Avoid blanket or stale suppressions.',
};

function inspectKotlin(files, args) {
  const script = resolve('scripts/quality/mobile/android/compiler.gradle');
  const location = execFileSync('./gradlew', ['--quiet', '--init-script', script, 'mobileCompilerLocation'], {
    ...options,
    cwd: 'src/mobile/android',
  }).match(/^compilerLib=(.+)$/m)?.[1];
  if (!location) throw new Error('The Gradle wrapper did not locate its bundled Kotlin compiler');
  const source = 'scripts/quality/mobile/android/InspectKotlin.java';
  return execFileSync('java', ['-cp', join(location, '*'), source, ...args, ...files], options);
}

function measureLines(lines) {
  const issues = [];
  if (lines.length > limits.lines) issues.push({ line: 1, column: 1, rule: 'max-lines' });
  lines.forEach((line, index) => {
    if ([...line].length > limits.lineLength) {
      issues.push({ line: index + 1, column: limits.lineLength + 1, rule: 'max-len' });
    }
  });
  return issues;
}

function suppressions(lines, issues) {
  lines.forEach((line, index) => {
    if (!/\/\/\s*mobile-ignore\b|@(?:file:)?Suppress(?:Lint)?\s*\(|\/\/\s*noinspection/.test(line)) {
      return;
    }
    const local = line.match(/^\s*\/\/\s*mobile-ignore\s+([\w-]+)\s+--\s+(\S.+)$/);
    if (local && !['parse-error', 'invalid-suppression', 'unsafe-log'].includes(local[1])) {
      const matched = issues.filter((issue) => issue.rule === local[1] && issue.line === index + 2);
      if (matched.length === 1) {
        matched[0].suppressed = true;
        matched[0].reason = local[2];
        return;
      }
    }
    issues.push({ line: index + 1, column: 1, rule: 'invalid-suppression' });
  });
}

export function collect(files, output, tool) {
  const pending = new Set(files);
  const results = {};
  for (const line of output.trim().split(/\r?\n/)) {
    if (!line) continue;
    const { file, issues } = JSON.parse(line);
    if (!pending.delete(file) || !Array.isArray(issues)) throw new Error('Unexpected analyzer result: ' + file);
    const lines = readFileSync(file, 'utf8').replace(/\r?\n$/, '').split(/\r?\n/);
    issues.push(...measureLines(lines));
    suppressions(lines, issues);
    results[file] = issues.map((issue) => {
      if (!Object.hasOwn(descriptions, issue.rule) || !Number.isInteger(issue.line) || issue.line < 1 || issue.line > lines.length ||
          !Number.isInteger(issue.column) || issue.column < 1) throw new Error('Invalid analyzer location or rule for ' + file);
      return { tool, severity: 'Error', message: descriptions[issue.rule], suppressed: false, ...issue };
    });
  }
  if (pending.size) throw new Error('Missing analyzer output for ' + Array.from(pending).join(', '));
  return results;
}

export function analyze(platform, files) {
  if (!files.length) throw new Error('No native sources selected for ' + platform);
  const args = [limits.functionLines, limits.parameters, limits.depth].map(String);
  if (platform === 'android') return collect(files, inspectKotlin(files, args), 'Kotlin PSI');
  throw new Error('Unknown platform ' + platform);
}
