#!/usr/bin/env bash
# Hosted Linux runners only. An existing developer AVD must never be replaced.
set -euo pipefail
: "${ANDROID_HOME:?}" "${RUNNER_TEMP:?}"
[[ "${GITHUB_ACTIONS:-}" == true && "$RUNNER_OS" == Linux ]] || exit 1
export ANDROID_AVD_HOME
ANDROID_AVD_HOME="$(mktemp -d "$RUNNER_TEMP/avd.XXXXXX")"
image="system-images;android-${1:?};${2:?};x86_64"
export PATH="$ANDROID_HOME/cmdline-tools/${MOBILE_ANDROID_TOOLS:-latest}/bin:$ANDROID_HOME/emulator:$ANDROID_HOME/platform-tools:$PATH"

# Build while the system image downloads, but finish before the emulator boots so they never compete for the CPU.
build_log="$ANDROID_AVD_HOME/build.log"
(cd src/mobile/android && ./gradlew -Pdevelopment.garageHost=10.0.2.2 :app:assembleDevelopmentDebug :app:assembleDevelopmentDebugAndroidTest) >"$build_log" 2>&1 &
build=$!
sdkmanager --install emulator "$image"
printf 'no\n' | avdmanager create avd --name garage --package "$image" --device pixel_6
wait "$build" || { cat "$build_log"; exit 1; }

if [[ ! -w /dev/kvm ]]; then sudo chown "$(id -u)" /dev/kvm; fi
emulator -avd garage -no-window -no-snapshot -no-boot-anim -no-audio -gpu software -camera-back emulated &
pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT
timeout 180 adb wait-for-device
for _ in {1..120}; do
  kill -0 "$pid"
  if [[ "$(adb shell getprop sys.boot_completed | tr -d '\r')" == 1 ]]; then
    adb shell input keyevent 82
    adb logcat -G 16M || true
    status=0
    (cd src/mobile/android && ./gradlew -Pdevelopment.garageHost=10.0.2.2 :app:connectedDevelopmentDebugAndroidTest) || status=$?
    # Gradle prints only a path to its report, so this also runs after a failure to name the failing tests. It also finds a
    # crash of the app, which Gradle can report as a success.
    python3 scripts/quality/mobile/android/reports.py connected || status=1
    if [[ "$status" != 0 ]]; then
      # A crash of the app leaves no test result. Only the device log tells the reason, and it is uploaded with the results.
      results=src/mobile/android/app/build/outputs/androidTest-results/connected
      mkdir -p "$results"
      timeout 60 adb logcat -d -b all >"$results/logcat.txt" || true
      timeout 60 adb logcat -d -b crash | tail -n 200 || true
    fi
    exit "$status"
  fi
  sleep 2
done
echo 'Android emulator did not finish booting.' >&2
exit 1
