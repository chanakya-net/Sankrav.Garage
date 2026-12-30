"""Cold and warm cache behaviour of licences.py, without network access."""
from pathlib import Path
import tempfile
import unittest

import licences

APACHE = "<licenses><license><name>Apache-2.0</name></license></licenses>"


def pom(body):
    return f'<project xmlns="http://maven.apache.org/POM/4.0.0">{body}</project>'.encode()


class LicencesTest(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.cache = Path(self.temp.name)
        self.fetched = []
        self.remote = {}
        self.saved = (licences.CACHE, licences.fetch)
        licences.CACHE = self.cache

        def fetch(url):
            self.fetched.append(url)
            if url not in self.remote:
                raise AssertionError(f"Unexpected fetch {url}")
            return self.remote[url]

        licences.fetch = fetch

    def tearDown(self):
        licences.CACHE, licences.fetch = self.saved
        self.temp.cleanup()

    def cache_pom(self, group, artifact, version, body):
        folder = self.cache / group / artifact / version / "0123abcd"
        folder.mkdir(parents=True)
        (folder / f"{artifact}-{version}.pom").write_bytes(pom(body))

    def test_warm_cache_needs_no_network(self):
        self.cache_pom("androidx.room", "room-runtime", "2.8.5", APACHE)
        licences.verify("androidx.room:room-runtime:2.8.5")
        self.assertEqual(self.fetched, [])

    def test_cold_cache_routes_google_groups_to_google_maven(self):
        cases = {
            "androidx.room:room-runtime:2.8.5": licences.GOOGLE_MAVEN + "/androidx/room/room-runtime/2.8.5/room-runtime-2.8.5.pom",
            "com.google.firebase:firebase-messaging:25.0.1":
                licences.GOOGLE_MAVEN + "/com/google/firebase/firebase-messaging/25.0.1/firebase-messaging-25.0.1.pom",
            "com.google.android.gms:play-services-base:18.9.0":
                licences.GOOGLE_MAVEN + "/com/google/android/gms/play-services-base/18.9.0/play-services-base-18.9.0.pom",
            "com.google.ai.edge.litert:litert:2.5.0":
                licences.GOOGLE_MAVEN + "/com/google/ai/edge/litert/litert/2.5.0/litert-2.5.0.pom",
            "com.squareup.okhttp3:okhttp:5.5.1": licences.MAVEN_CENTRAL + "/com/squareup/okhttp3/okhttp/5.5.1/okhttp-5.5.1.pom",
            "com.google.guava:guava:33.8.0-jre": licences.MAVEN_CENTRAL + "/com/google/guava/guava/33.8.0-jre/guava-33.8.0-jre.pom",
            "androidxtra:lib:1.0": licences.MAVEN_CENTRAL + "/androidxtra/lib/1.0/lib-1.0.pom",
        }
        for coordinate, url in cases.items():
            self.remote[url] = pom(APACHE)
            licences.verify(coordinate)
        self.assertEqual(self.fetched, list(cases.values()))

    def test_parent_resolves_by_its_own_coordinates(self):
        child = (
            "<parent><groupId>org.example</groupId><artifactId>parent</artifactId><version>3</version></parent>"
            "<repositories><repository><url>https://attacker.invalid/repo</url></repository></repositories>"
        )
        self.cache_pom("androidx.example", "child", "1.0", child)
        parent = licences.MAVEN_CENTRAL + "/org/example/parent/3/parent-3.pom"
        self.remote[parent] = pom(APACHE)
        licences.verify("androidx.example:child:1.0")
        self.assertEqual(self.fetched, [parent])

    def test_rejects_unpinned_or_malformed_coordinates(self):
        for coordinate in ["androidx.room:room-runtime", "androidx.room:room-runtime:2.+", "../x:y:1", "a:b:1:c"]:
            with self.assertRaises(ValueError):
                licences.verify(coordinate)
        self.assertEqual(self.fetched, [])

    def test_unreviewed_or_missing_license_fails(self):
        self.cache_pom("org.example", "proprietary", "1", "<licenses><license><name>Proprietary</name></license></licenses>")
        self.cache_pom("org.example", "silent", "1", "")
        for coordinate in ["org.example:proprietary:1", "org.example:silent:1"]:
            with self.assertRaises(ValueError):
                licences.verify(coordinate)


if __name__ == "__main__":
    unittest.main()
