#!/usr/bin/env python3
"""Allow the existing coverage license only while its unchanged projects move."""
import pathlib
import subprocess
import sys
import xml.etree.ElementTree as ET

PACKAGE = "Microsoft.Testing.Extensions.CodeCoverage"
OLD_ROOT = "tests/backend/"
NEW_ROOT = "src/backend/tests/"


def git(*args):
    return subprocess.check_output(["git", *args], text=True)


def references(root):
    return sorted(
        ET.tostring(node, encoding="unicode")
        for node in root.iter("PackageReference")
        if node.get("Include", "").casefold() == PACKAGE.casefold()
    )


def version(root):
    return [node.get("Version") for node in root.iter("PackageVersion") if node.get("Include") == PACKAGE]


def main(base):
    old_version = version(ET.fromstring(git("show", f"{base}:Directory.Packages.props")))
    new_version = version(ET.parse("src/backend/Directory.Packages.props").getroot())
    if old_version != ["18.12.0"] or new_version != old_version:
        return
    old_files = git("ls-tree", "-r", "--name-only", base, "--", OLD_ROOT).splitlines()
    new_files = git("ls-files", "--", NEW_ROOT).splitlines()
    old_refs = {}
    new_refs = {}
    for filename in old_files:
        if filename.endswith(".csproj"):
            refs = references(ET.fromstring(git("show", f"{base}:{filename}")))
            if refs:
                old_refs[filename.removeprefix(OLD_ROOT)] = refs
    for filename in new_files:
        if filename.endswith(".csproj"):
            refs = references(ET.parse(filename).getroot())
            if refs:
                new_refs[filename.removeprefix(NEW_ROOT)] = refs
    # Any additional reference outside the moved projects must receive normal review.
    other_refs = []
    for filename in git("ls-files", "--", "*.csproj").splitlines():
        if not filename.startswith(NEW_ROOT):
            other_refs.extend(references(ET.parse(filename).getroot()))
    if old_refs and old_refs == new_refs and not other_refs:
        print("pkg:nuget/Microsoft.Testing.Extensions.CodeCoverage")


if __name__ == "__main__":
    try:
        main(sys.argv[1])
    except (IndexError, OSError, subprocess.CalledProcessError, ET.ParseError):
        # Failure to prove the move leaves dependency review fully enforced.
        pass
