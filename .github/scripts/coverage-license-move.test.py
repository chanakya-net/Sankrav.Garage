#!/usr/bin/env python3
import pathlib
import subprocess
import tempfile
import unittest

SCRIPT = pathlib.Path(__file__).with_name("coverage-license-move.py").resolve()
PACKAGE = "Microsoft.Testing.Extensions.CodeCoverage"
PURL = "pkg:nuget/" + PACKAGE


class CoverageMoveTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.root = pathlib.Path(self.tmp.name)
        self.git("init", "-q")
        self.git("config", "user.email", "test@example.test")
        self.git("config", "user.name", "Test")
        self.write("Directory.Packages.props", self.props("18.12.0"))
        self.write("tests/backend/example/Tests.csproj", self.project())
        self.git("add", ".")
        self.git("commit", "-qm", "base")
        self.base = self.git("rev-parse", "HEAD").strip()
        self.git("rm", "-q", "tests/backend/example/Tests.csproj")
        self.write("src/backend/Directory.Packages.props", self.props("18.12.0"))
        self.write("src/backend/tests/example/Tests.csproj", self.project())
        self.git("add", ".")

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.root, text=True)

    def write(self, path, text):
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(text)

    @staticmethod
    def props(version):
        return f'<Project><ItemGroup><PackageVersion Include="{PACKAGE}" Version="{version}" /></ItemGroup></Project>'

    @staticmethod
    def project():
        return f'<Project><ItemGroup><PackageReference Include="{PACKAGE}" /></ItemGroup></Project>'

    def result(self):
        return subprocess.check_output(["python3", str(SCRIPT), self.base], cwd=self.root, text=True).strip()

    def test_unchanged_move_is_allowed(self):
        self.assertEqual(self.result(), PURL)

    def test_changed_version_is_not_allowed(self):
        self.write("src/backend/Directory.Packages.props", self.props("18.13.0"))
        self.assertEqual(self.result(), "")

    def test_new_reference_is_not_allowed(self):
        self.write("src/backend/New.csproj", self.project())
        self.git("add", "src/backend/New.csproj")
        self.assertEqual(self.result(), "")

    def test_changed_reference_is_not_allowed(self):
        self.write("src/backend/tests/example/Tests.csproj", "<Project />")
        self.assertEqual(self.result(), "")


if __name__ == "__main__":
    unittest.main()
