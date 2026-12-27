// Installs the development app on every connected emulator or USB device, pointed at the local Docker API.
// Android 17 blocks apps from 10.0.2.2, so the app uses its own loopback and adb forwards the ports to this machine.
import { execFileSync } from 'node:child_process';
import { join } from 'node:path';

const root = join(import.meta.dirname, '../..');
const android = join(root, 'src/mobile/android');
const sdk = process.env.ANDROID_HOME;
if (!sdk) throw new Error('Set ANDROID_HOME to the Android SDK folder.');
const adb = join(sdk, 'platform-tools/adb');
const api = process.env.GARAGE_API_PORT ?? '8080';
const photos = process.env.GARAGE_AZURITE_BLOB_PORT ?? '10010';
const app = 'com.sankrav.garage.dev';

const health = await fetch('http://127.0.0.1:' + api + '/health').catch(() => null);
if (!health?.ok) {
  throw new Error(
    'The local API is not healthy. From the Garage root, run python3 eng/bootstrap-packages.py ' +
    'then docker compose -f src/backend/docker-compose.yml --profile full up -d --build.'
  );
}

const devices = execFileSync(adb, ['devices'], { encoding: 'utf8' })
  .split('\n').slice(1).filter((line) => line.endsWith('\tdevice')).map((line) => line.split('\t')[0]);
if (devices.length === 0) throw new Error('Start an emulator or connect a device first.');

execFileSync('./gradlew', [':app:assembleDevelopmentDebug', '-q', '-Pdevelopment.garageHost=127.0.0.1', '-Pdevelopment.garagePort=' + api,
  '-Pdevelopment.photoPort=' + photos],
  { cwd: android, stdio: 'inherit' });
const apk = join(android, 'app/build/outputs/apk/development/debug/app-development-debug.apk');
for (const device of devices) {
  const run = (...args) => execFileSync(adb, ['-s', device, ...args], { stdio: ['ignore', 'ignore', 'inherit'] });
  run('reverse', 'tcp:' + api, 'tcp:' + api);
  run('reverse', 'tcp:' + photos, 'tcp:' + photos);
  run('install', '-r', apk);
  run('shell', 'am', 'start', '-n', app + '/com.sankrav.garage.MainActivity');
  console.log('Installed and started on ' + device);
}
console.log('Port forwarding ends when a device restarts. Run this again after a restart.');
