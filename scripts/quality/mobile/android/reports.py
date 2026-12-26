"""Parse tool-owned XML and validate test execution and optimized release output."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

APP = Path("src/mobile/android/app")
BUILD = APP / "build"
ANDROID = "{http://schemas.android.com/apk/res/android}"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def issue(tool, file, node, rule, location):
    path = Path(file)
    if not path.is_absolute():
        path = APP / path
    path = path.resolve().relative_to(Path.cwd().resolve())
    require(path.is_file() and str(path).startswith("src/mobile/android/"), f"Unknown {tool} source {path}")
    return {
        "file": path.as_posix(),
        "line": int(location.get("line", "1")),
        "fileScope": "line" not in location,
        "column": int(location.get("column", "1")),
        "tool": tool,
        "rule": rule,
        "severity": "Suggestion" if node.get("severity", "").lower() in ("information", "info", "hint") else "Error",
        "message": node["message"],
        "suppressed": False,
    }


def read_lint(path, tool):
    root = ET.parse(path).getroot()
    if tool in ("ktlint", "detekt"):
        require(root.tag == "checkstyle", f"Invalid checkstyle output from {tool}")
        for source in root:
            require(source.tag == "file", f"Unexpected {tool} node")
            for error in source:
                require(error.tag == "error", f"Unexpected {tool} finding")
                yield issue(tool, source.attrib["name"], error.attrib, error.attrib["source"], error.attrib)
        return
    require(root.tag == "issues", f"Invalid {tool} output")
    for finding in root:
        require(finding.tag == "issue", f"Unexpected {tool} finding")
        location = finding.find("location")
        require(location is not None, f"Unlocated {tool} diagnostic")
        yield issue(tool, location.attrib["file"], finding.attrib, finding.attrib["id"], location.attrib)


def verify_counts(root, path):
    cases = list(root.iter("testcase"))
    require(int(root.attrib["tests"]) == len(cases), f"Incomplete suite {path}")
    failed = [
        f"{case.get('classname')}.{case.get('name')}: {(problem.get('message') or problem.text or '').strip()[:500]}"
        for case in cases for problem in case if problem.tag in {"failure", "error", "skipped"}
    ]
    require(not failed, f"Non-passing tests in {path}:\n" + "\n".join(failed))
    for attribute in ["failures", "errors", "skipped"]:
        require(int(root.get(attribute, "0")) == 0, f"Non-passing suite in {path}: {attribute}")
    return cases


def require_tests(folder, suites, source=None):
    executed = set()
    methods = set()
    count = 0
    for path in folder.rglob("TEST-*.xml"):
        root = ET.parse(path).getroot()
        require(root.tag in {"testsuite", "testsuites"}, f"Missing JUnit test suite in {path}")
        if root.tag == "testsuites":
            require(len(root.findall("testsuite")) > 0, f"No connected test suite in {path}")
            for child in root.findall("testsuite"):
                verify_counts(child, path)
        for case in verify_counts(root, path):
            require(not any(child.tag in {"error", "failure", "skipped"} for child in case), f"Non-passing test in {path}")
            suite = case.attrib["classname"].split(".")[-1]
            executed.add(suite)
            methods.add((suite, case.get("name")))
            count += 1
    missing = suites.difference(executed)
    require(count > 0 and not missing, f"Missing test execution in {folder}: {sorted(missing)}")
    if source:
        pattern = re.compile(r"@Test\s+(?:public\s+)?fun\s+(\w+)\(")
        expected = {(path.stem, case) for path in source.rglob("*.kt") for case in pattern.findall(path.read_text())}
        require(expected and methods == expected, f"Missing or unexpected Android tests: {expected ^ methods}")
    print(f"Verified {count} Android tests in {folder}")


def android_cli(tool):
    version = os.environ.get("MOBILE_ANDROID_TOOLS", "latest")
    return Path(os.environ["ANDROID_HOME"]) / "cmdline-tools" / version / "bin" / tool


def analyze(subcommand, artifact):
    command = android_cli("apkanalyzer")
    return subprocess.check_output([command, *subcommand, artifact], text=True).strip()


def gradle_locks():
    locks = {}
    for module in APP.parent.glob("*/build.gradle.kts"):
        path = module.with_name("gradle.lockfile")
        rows = path.read_text(encoding="utf-8").splitlines()
        expected = {row.split("=")[0] for row in rows if row and not row.startswith(("#", "empty="))}
        require(expected, f"Empty Gradle lock for {module}")
        locks[path.relative_to(APP.parent).as_posix()] = expected
    require("app/gradle.lockfile" in locks, "Missing application lock")
    return locks


def collect_locks(folder):
    for name in gradle_locks():
        target = folder / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(APP.parent / name, target)


def require_scan(path):
    data = json.loads(path.read_text(encoding="utf-8"))
    packages = {}
    advisories = []
    for result in data["Results"]:
        if result["Type"] != "gradle":
            continue
        packages[result["Target"]] = {item["ID"] for item in result.get("Packages", [])}
        for item in result.get("Vulnerabilities", []):
            if item["Severity"] in {"HIGH", "CRITICAL"}:
                advisories.append(item["PkgName"] + " " + item["VulnerabilityID"])
    expected = gradle_locks()
    require(packages.keys() == expected.keys(), f"Missing or unexpected Gradle lock: {expected.keys() ^ packages.keys()}")
    for name, dependencies in expected.items():
        delta = dependencies ^ packages[name]
        require(not delta, f"Gradle scan coverage mismatch: {name} {sorted(delta)}")
        print(f"Verified scan coverage for {len(dependencies)} packages in {name}")
    require(not advisories, f"Review vulnerable mobile dependencies: {advisories}")


def require_profile_sources(folder):
    startup_path = folder / "startup-prof.txt"
    baseline_path = folder / "baseline-prof.txt"
    startup = set(startup_path.read_text(encoding="utf-8").splitlines())
    baseline = set(baseline_path.read_text(encoding="utf-8").splitlines())
    ignored = subprocess.run(["git", "check-ignore", "--no-index", "-q", str(startup_path)])
    require(ignored.returncode == 1, "Startup profile is ignored or unavailable to Git")
    ignored = subprocess.run(["git", "check-ignore", "--no-index", "-q", str(baseline_path)])
    require(ignored.returncode == 1, "Baseline profile is ignored or unavailable to Git")
    launch = re.compile(r"^[HP]*S[HP]*Lcom/sankrav/garage/MainActivity;->onCreate\(")
    interactive = re.compile(r"^[HSP]+Lcom/sankrav/garage/(?:core/ui/|theme/SettingsScreen|GarageModel).*;->")
    require(any(launch.match(rule) for rule in startup), "Missing app launch profile")
    require(startup.issubset(baseline), "Baseline profile lacks startup coverage")
    require(any(interactive.match(rule) for rule in baseline - startup), "Baseline profile lacks interactive coverage")


def require_profile(apk, flavor):
    mapping = BUILD / "outputs/mapping" / (flavor + "Release") / "mapping.txt"
    require(mapping.stat().st_size > 0, "R8 mapping not emitted")
    with tempfile.TemporaryDirectory() as temp:
        profile = Path(temp) / "baseline.prof"
        rules = Path(temp) / "baseline.txt"
        with zipfile.ZipFile(apk) as package:
            profile.write_bytes(package.read("assets/dexopt/baseline.prof"))
        subprocess.run([
            android_cli("profgen"), "dumpProfile", "--profile", profile, "--apk", apk,
            "--map", mapping, "--strict", "--output", rules,
        ], check=True)
        startup = re.compile(r"^[HP]*S[HP]*Lcom/sankrav/garage/")
        require(any(startup.match(line) for line in rules.read_text().splitlines()), "No app startup methods in release profile")


def resource(apk, table, reference):
    # Resource optimization can rename XML files. Follow the manifest ID into
    # the packaged table rather than assuming the source filename survived R8.
    identifier = reference.split("/")[-1]
    files = re.findall(r"resource " + re.escape(identifier) + r" xml/\S+\s+\(\) \(file\) (\S+\.xml)", table)
    require(len(files) == 1, f"Unresolved release configuration: {reference}")
    return ET.fromstring(analyze(["resources", "xml", "--file", files[0]], apk))


def require_privacy(apk, application):
    version = re.search(r'buildToolsVersion\s*=\s*"([\d.]+)"', (APP / "build.gradle.kts").read_text())
    require(version, "The Android build tools version must be pinned")
    aapt = Path(os.environ["ANDROID_HOME"]) / "build-tools" / version.group(1) / "aapt2"
    table = subprocess.check_output([aapt, "dump", "resources", apk], text=True)
    transport = resource(apk, table, application[ANDROID + "networkSecurityConfig"])
    cleartext = [node.get("cleartextTrafficPermitted") for node in transport.iter() if "cleartextTrafficPermitted" in node.attrib]
    require(cleartext and set(cleartext) == {"false"}, "Release APK allows cleartext traffic")
    backup = resource(apk, table, application[ANDROID + "dataExtractionRules"])
    for setting in ["cloud-backup", "device-transfer"]:
        excluded = {item.get("domain") for item in backup.findall(setting + "/exclude") if item.get("path") == "."}
        require({"root", "database", "file", "sharedpref"}.issubset(excluded), f"Incomplete backup exclusions for {setting}")


def require_build(flavor, variant, suffix):
    artifacts = list((BUILD / "outputs" / "apk" / flavor / variant).glob("*.apk"))
    require(len(artifacts) == 1, f"Expected exactly one {flavor} {variant} APK")
    apk = artifacts[0]
    manifest = ET.fromstring(analyze(["manifest", "print"], apk))
    require(manifest.attrib["package"] == "com.sankrav.garage" + suffix, f"Unexpected {flavor} app identifier")
    sdk = manifest.find("uses-sdk").attrib
    require(sdk[ANDROID + "minSdkVersion"] == "33", "Android support minimum changed")
    require(sdk[ANDROID + "targetSdkVersion"] == "37", "Android target changed")
    application = manifest.find("application").attrib
    if variant == "debug":
        return
    require(application.get(ANDROID + "debuggable", "false") == "false", "Release APK is debuggable")
    require(application.get(ANDROID + "allowBackup") == "false", "Backup must be disabled")
    require(application.get(ANDROID + "usesCleartextTraffic") == "false", "Release requires encrypted transport")
    require_privacy(apk, application)
    require_profile(apk, flavor)
    estimate = int(analyze(["apk", "download-size"], apk))
    require(estimate > 0, "Empty download estimate")
    message = f"{flavor.title()} Android APK · {apk.stat().st_size} bytes · estimated download {estimate} bytes"
    print(message)
    if "GITHUB_STEP_SUMMARY" in os.environ:
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
            print(message, file=summary)


if __name__ == "__main__":
    mode = sys.argv[1]
    if mode == "lint":
        print(json.dumps(list(read_lint(Path(sys.argv[2]), sys.argv[3]))))
    elif mode == "unit":
        require_tests(
            BUILD / "test-results/testDevelopmentDebugUnitTest",
            {"AdaptiveLayoutTest", "MoneyMathContractTest", "GarageApiTest"},
            APP / "src/test",
        )
    elif mode == "connected":
        require_tests(
            BUILD / "outputs/androidTest-results/connected",
            {"FoldableTransitionTest", "StartupTest", "SecureStorageTest"},
            APP / "src/androidTest",
        )
    elif mode == "release":
        require_profile_sources(APP / "src/main/generated/baselineProfiles")
        require_build("development", "debug", ".dev")
        require_build("staging", "release", ".staging")
        require_build("production", "release", "")
    elif mode == "vulnerabilities":
        require_scan(Path(sys.argv[2]))
    elif mode == "collect-locks":
        collect_locks(Path(sys.argv[2]))
    else:
        raise ValueError("Unknown validation command")
