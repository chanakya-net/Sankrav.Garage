import { existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from 'node:fs';
import { candidates, fingerprint, nativeSources } from './mobile/repository.mjs';

const directory = 'artifacts/mobile';
const pathFor = (platform) => directory + '/' + platform + '.json';

export function saveDiagnostics(result) {
  const path = pathFor(result.platform);
  const temporary = path + '.' + process.pid + '.tmp';
  mkdirSync(directory, { recursive: true });
  writeFileSync(temporary, JSON.stringify(result, null, 2) + '\n');
  renameSync(temporary, path);
}

function validIssue(issue, length) {
  return Number.isInteger(issue.line) && issue.line > 0 && issue.line <= length &&
    Number.isInteger(issue.column) && issue.column > 0 &&
    ['Error', 'Warning', 'Suggestion'].includes(issue.severity) &&
    ['rule', 'message', 'tool'].every((field) => typeof issue[field] === 'string' && issue[field].trim()) &&
    typeof issue.suppressed === 'boolean' && (!issue.suppressed || issue.reason?.trim());
}

export function importDiagnostics(report, expected) {
  const { platform, revision } = expected;
  if (!report) return { platform, status: 'missing' };
  if (typeof report.revision !== 'string' || !report.revision || typeof report.created !== 'string') {
    return { platform, status: 'invalid' };
  }
  const record = { platform, revision: report.revision, created: report.created };
  if (report.platform !== platform || !report.files || !Array.isArray(report.tools) || !report.tools.length ||
      report.tools.some((name) => typeof name !== 'string' || !name.trim())) {
    return { ...record, status: 'invalid' };
  }
  if (report.revision !== revision || report.fingerprint !== expected.fingerprint) return { ...record, status: 'stale' };
  if (!expected.sources.length || expected.sources.some((file) => !Object.hasOwn(report.files, file))) {
    return { ...record, status: 'incomplete' };
  }

  const files = {};
  for (const [file, issues] of Object.entries(report.files)) {
    if (!expected.allowed.has(file) || !Array.isArray(issues)) return { ...record, status: 'invalid' };
    const length = issues.length ? readFileSync(file, 'utf8').split(/\r?\n/).length : 0;
    if (issues.some((item) => !validIssue(item, length))) return { ...record, status: 'invalid' };
    files[file] = issues.map((item) => ({ ...item, revision, platform }));
  }
  return { ...record, tools: report.tools, status: report.complete === true ? 'current' : 'incomplete', files };
}

export function mobileReports(revision) {
  const platforms = [];
  const files = {};
  for (const platform of ['android']) {
    const path = pathFor(platform);
    if (!existsSync(path)) {
      platforms.push({ platform, status: 'missing' });
      continue;
    }
    try {
      const report = JSON.parse(readFileSync(path, 'utf8'));
      const result = importDiagnostics(report, {
        platform,
        revision,
        fingerprint: fingerprint(platform),
        sources: nativeSources(platform),
        allowed: new Set(candidates('src/mobile/' + platform)),
      });
      const { files: selected, ...summary } = result;
      Object.assign(files, selected);
      platforms.push(summary);
    } catch {
      platforms.push({ platform, status: 'invalid' });
    }
  }
  return { platforms, files };
}
