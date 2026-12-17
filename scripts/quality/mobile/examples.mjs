import assert from 'node:assert/strict';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { limits } from '../scope.mjs';
import { analyze } from './analysis.mjs';

function examples() {
  const result = [];
  const add = (source, ...rules) => result.push({ source, rules });
  const member = (body, args = '') => 'fun edit(' + args + ') {\n' + body + '\n}';
  const title = 'package com.sankrav.garage.features.jobs\n';
  const view = (code) => title + '@Composable\n' + member(code);
  const comment = (length) => '//'.padEnd(length, 'a');

  add(comment(limits.lineLength));
  add(comment(limits.lineLength + 1), 'max-len');
  add('// file\n'.repeat(limits.lines));
  add('// file\n'.repeat(limits.lines + 1), 'max-lines');
  add(member(Array(limits.functionLines - 2).fill('// line').join('\n')));
  add(member(Array(limits.functionLines - 1).fill('// line').join('\n')), 'max-lines-per-function');

  const signature = (count) => Array.from({ length: count }, (_, i) => 'p' + i + ': Int').join(', ');
  add(member('', signature(limits.parameters)));
  add(member('', signature(limits.parameters + 1)), 'max-params');
  add(member('', signature(limits.parameters - 1) + ', next: (Int, Int) -> Unit'));
  const branch = 'if (true) {';
  const nested = (count) => member((branch + '\n').repeat(count) + 'return\n' + '}\n'.repeat(count));
  add(nested(limits.depth));
  add(nested(limits.depth + 1), 'max-depth');
  add(member((branch + ' } else ').repeat(limits.depth + 1) + '{}'));
  add(view(('Column {\n').repeat(7) + 'Text(value)\n' + '}\n'.repeat(7)));
  add(member('// if (false) { print("silent") }'));
  add(view('Text("Not translated")'), 'unlocalized');
  add(view('Text(value, modifier = Modifier.padding(7.dp))'), 'literal-theme');
  add(view('Text(value, color = Color.Red)'), 'literal-theme');
  add(view('Text(value, fontFamily = FontFamily(custom))'), 'literal-theme');
  add(view('Text(value, fontWeight = FontWeight.Bold)'), 'literal-theme');
  add(view('OkHttpClient()'), 'view-io');
  add(member('Log.d("Info", token)'), 'unsafe-log');
  add(title + 'import com.sankrav.garage.features.staff.Invite\n', 'feature-import');
  add('// mobile-ignore max-depth -- explained\n' + member(''), 'invalid-suppression');
  add('// mobile-ignore max-params -- one wire definition\n' + member('', signature(limits.parameters + 1)), 'suppressed:max-params');
  return result;
}

export function verifyAndAnalyze(platform, sources, directory) {
  const folder = join(directory, 'Features/Jobs');
  mkdirSync(folder, { recursive: true });
  const cases = new Map();
  for (const { source, rules } of examples()) {
    const file = join(folder, 'Example' + cases.size + 'Screen.kt');
    writeFileSync(file, source);
    cases.set(file, rules);
  }
  const output = analyze(platform, [...sources, ...cases.keys()]);
  for (const [file, rules] of cases) {
    const actual = output[file].map((issue) => (issue.suppressed ? 'suppressed:' : '') + issue.rule).sort();
    assert.deepEqual(actual, rules.sort(), 'Unexpected findings in ' + file);
    delete output[file];
  }
  console.log(platform + ' analyzer verified against ' + cases.size + ' temporary cases.');
  return output;
}
