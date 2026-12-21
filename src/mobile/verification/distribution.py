"""Fail closed on missing, placeholder or wrong-environment Android deployment settings."""

import argparse
import os
from pathlib import Path
import re
import subprocess
import zipfile


def require(ok, message):
    if not ok:
        raise SystemExit(message)


def approved_endpoint(environment, configured):
    host = os.environ.get(environment.upper() + "_APPROVED_GARAGE_HOST", "")
    labels = host.split(".")
    valid = (
        1 < len(labels) and len(host) <= 253
        and re.fullmatch(r"[a-z]{2,63}", labels[-1])
        and labels[-1] not in ("invalid", "test", "example", "local", "localhost")
        and all(re.fullmatch(r"[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?", label) for label in labels)
    )
    require(valid, "Provide the approved HTTPS garage host for this environment.")
    expected = "https://" + host + "/api"
    require(configured in (expected, expected + "/"), "Garage URL does not match the approved environment.")


def verify_android_signer(report, expected):
    # apksigner uses either numbered signers or signature-scheme prefixes.
    digests = re.findall(r"^.*certificate SHA-256 digest: ([a-fA-F0-9]{64})$", report, flags=re.MULTILINE)
    require(bool(digests) and {value.lower() for value in digests} == {expected.lower()},
            "Unexpected Android signing certificate.")


def verify_identity_boundary(package):
    """Check APK resources, manifest and bytecode, including UTF-16 strings in binary XML."""
    prohibited = (
        b"garage-web-", b"garage-android-", b"identity--code-redemption--", b"identity--product-",
        b"accounts.sankrav.", b"accounts.test.sankrav.", b"/accept-invitation", b"auth/sign-in",
        b"auth/password-reset", b"auth/register", b"invitations/accept",
    )
    for name in package.namelist():
        data = package.read(name).replace(b"\x00", b"").lower()
        require(not any(value in data for value in prohibited), "Garage identity boundary violation in " + name)


def check_android(apk, identifier, environment):
    sdk = Path(os.environ["ANDROID_HOME"])
    analyzer = sdk / "cmdline-tools" / os.environ.get("MOBILE_ANDROID_TOOLS", "latest") / "bin" / "apkanalyzer"
    package = subprocess.check_output([analyzer, "manifest", "application-id", apk], text=True, stderr=subprocess.PIPE)
    require(package.strip() == identifier, "Incorrect Android distribution identity.")
    version = re.search(r'buildToolsVersion\s*=\s*"([\d.]+)"',
                        (Path(__file__).resolve().parents[1] / "android/app/build.gradle.kts").read_text())
    require(version, "Missing Android build tools configuration.")
    signer = sdk / "build-tools" / version.group(1) / "apksigner"
    result = subprocess.check_output([signer, "verify", "--print-certs", apk], text=True, stderr=subprocess.PIPE)
    expected = os.environ.get(environment.upper() + "_ANDROID_CERT_SHA256", "").lower()
    verify_android_signer(result, expected)
    with zipfile.ZipFile(apk) as package:
        verify_identity_boundary(package)
        endpoints = set()
        for name in package.namelist():
            if re.fullmatch(r"classes\d*\.dex", name):
                endpoints.update(re.findall(rb"https://[A-Za-z0-9.-]+/api/\x00", package.read(name)))
        require(len(endpoints) == 1, "Expected exactly one garage endpoint in the Android package.")
        approved_endpoint(environment, endpoints.pop()[:-1].decode("ascii"))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("environment", choices=("staging", "production"))
    parser.add_argument("artifact", type=Path)
    args = parser.parse_args()
    identifier = "com.sankrav.garage" + (".staging" if args.environment == "staging" else "")
    if args.artifact.suffix == ".apk":
        check_android(args.artifact, identifier, args.environment)
    else:
        raise SystemExit("Expected a signed .apk.")
    print("Mobile distribution checks passed.")


if __name__ == "__main__":
    try:
        main()
    except (KeyError, OSError, ValueError, subprocess.CalledProcessError, zipfile.BadZipFile):
        raise SystemExit("Unable to verify the Android package, signing or build settings.") from None
