import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';

function failWith(cwd, command, args, pattern) {
  const result = spawnSync(command, args, { cwd, encoding: 'utf8', maxBuffer: 8 * 1024 * 1024 });
  if (result.error) throw result.error;
  const output = result.stdout + '\n' + result.stderr;
  if (result.signal || !result.status || !pattern.test(output)) {
    throw new Error(command + ' did not reject the invalid example for ' + pattern + '\n' + output.slice(-4000));
  }
}

function writeFixture(path, source) {
  mkdirSync(dirname(path), { recursive: true });
  writeFileSync(path, source);
}

export function verifyAndroidTools(directory) {
  const project = join(directory, 'android');
  const tools = [
    'gradlew', 'gradle/wrapper/gradle-wrapper.jar', 'gradle/wrapper/gradle-wrapper.properties',
    'gradle/libs.versions.toml', 'gradle.properties', 'settings.gradle.kts', 'settings-gradle.lockfile',
    'build.gradle.kts', 'app/build.gradle.kts', 'app/gradle.lockfile', 'detekt.yml', '.editorconfig',
  ];
  if (existsSync('src/mobile/android/benchmark/build.gradle.kts')) {
    tools.push('benchmark/build.gradle.kts', 'benchmark/gradle.lockfile');
  }
  for (const file of tools) {
    mkdirSync(dirname(join(project, file)), { recursive: true });
    copyFileSync('src/mobile/android/' + file, join(project, file));
  }
  const source = project + '/app/src/main';
  writeFixture(source + '/AndroidManifest.xml', '<manifest><application/></manifest>\n');
  writeFixture(source + '/res/layout/example.xml', [
    '<TextView xmlns:android="http://schemas.android.com/apk/res/android"',
    '    android:layout_width="wrap_content" android:layout_height="wrap_content"',
    '    android:text="Untranslated"/>',
  ].join('\n'));
  writeFixture(source + '/java/com/sankrav/garage/Invalid.kt', [
    'package com.sankrav.garage', '', 'import java.time.*', '',
    'fun nextDay(date: LocalDate): LocalDate {',
    '    var result = date',
    ...Array(85).fill('    result = result.plusDays(1)'),
    '    return result', '}', '',
  ].join('\n'));

  failWith(project, './gradlew', [
    '--continue', ':app:ktlint', ':app:detekt', ':app:lintDevelopmentDebug',
  ], /BUILD FAILED/);
  const reports = project + '/app/build/reports/';
  const read = (path) => readFileSync(reports + path, 'utf8');
  assert.match(read('ktlint.xml'), /no-wildcard-imports/);
  assert.match(read('detekt.xml'), /LongMethod/);
  assert.match(read('lint-results-developmentDebug.xml'), /id="HardcodedText"/);
}
