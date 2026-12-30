"""Require reviewed license declarations for every artifact shipped by the release APK."""
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import re
import subprocess
import xml.etree.ElementTree as ET

CACHE = Path(os.getenv("GRADLE_USER_HOME", Path.home() / ".gradle")) / "caches/modules-2/files-2.1"
GOOGLE_MAVEN = "https://dl.google.com/dl/android/maven2"
MAVEN_CENTRAL = "https://repo.maven.apache.org/maven2"
# Groups published only to Google Maven. A group matches itself and its dotted subgroups, never a longer name.
GOOGLE_GROUPS = ("androidx", "com.google.firebase", "com.google.android.gms", "com.google.android.datatransport",
                 "com.google.ai.edge")
# Additional groups whose publishing repository has been reviewed. Everything else resolves from Maven Central.
REVIEWED_REPOSITORIES = {}
APPROVED = {
    "The Apache Software License, Version 2.0", "The Apache License, Version 2.0", "Apache-2.0",
    "Apache 2.0", "Apache License, Version 2.0", "AGPL-3.0-only",
}
# Exceptions are scoped to reviewed coordinates (group:artifact) and declarations, with notices shipped in the APK.
REVIEWED_LICENSES = {
    "androidx.camera:camera-core": {"BSD-3-Clause"},
    "org.checkerframework:checker-qual": {"The MIT License"},
    # Protocol Buffers runtime repackaged by DataStore, pulled in by firebase-messaging. Notice in firebase-licenses.txt.
    "androidx.datastore:datastore-preferences-external-protobuf": {"BSD-3-Clause"},
    # Google Play services and Firebase client libraries needed by FCM (SPEC 4.7). Their terms are the Android SDK
    # License; each coordinate is listed on its own so a new Google artifact still needs review.
    "com.google.android.gms:play-services-base": {"Android Software Development Kit License"},
    "com.google.android.gms:play-services-basement": {"Android Software Development Kit License"},
    "com.google.android.gms:play-services-cloud-messaging": {"Android Software Development Kit License"},
    "com.google.android.gms:play-services-stats": {"Android Software Development Kit License"},
    "com.google.android.gms:play-services-tasks": {"Android Software Development Kit License"},
    "com.google.firebase:firebase-iid-interop": {"Android Software Development Kit License"},
    "com.google.firebase:firebase-measurement-connector": {"Android Software Development Kit License"},
}
COORDINATE = re.compile(r"[\w-]+(?:\.[\w-]+)*")


def repository(group):
    if any(group == prefix or group.startswith(prefix + ".") for prefix in GOOGLE_GROUPS):
        return GOOGLE_MAVEN
    return REVIEWED_REPOSITORIES.get(group, MAVEN_CENTRAL)


def fetch(url):
    return subprocess.check_output(["curl", "-fsS", "--retry", "3", "--max-time", "20", url])


def read_pom(group, artifact, version):
    for value in (group, artifact, version):
        if not value or not COORDINATE.fullmatch(value):
            raise ValueError("Unpinned Maven coordinate")
    name = f"{artifact}-{version}.pom"
    cached = list((CACHE / group / artifact / version).glob(f"*/{name}"))
    if len(cached) == 1:
        return ET.parse(cached[0]).getroot()
    # Some Gradle metadata records contain only the JAR/AAR. Consult the group's reviewed repository using only
    # the locked coordinates, never a repository or URL declared in a POM.
    return ET.fromstring(fetch(f"{repository(group)}/{group.replace('.', '/')}/{artifact}/{version}/{name}"))


def verify(coordinate):
    parts = coordinate.split(":")
    if len(parts) != 3:
        raise ValueError(f"Invalid Maven coordinate {coordinate}")
    allowed = APPROVED | REVIEWED_LICENSES.get(":".join(parts[:2]), set())
    for _ in range(5):
        pom = read_pom(*parts)
        licenses = {node.text for node in pom.findall("{*}licenses/{*}license/{*}name")}
        if licenses:
            if not licenses.issubset(allowed):
                raise ValueError(f"Review license for {coordinate}: {licenses}")
            return
        parent = pom.find("{*}parent")
        if parent is None:
            break
        # The parent is located by its own coordinates and repository, not the child's.
        parts = [parent.findtext("{*}" + key) for key in ["groupId", "artifactId", "version"]]
    raise ValueError(f"No license for {coordinate}")


if __name__ == "__main__":
    lines = Path("src/mobile/android/app/gradle.lockfile").read_text(encoding="utf-8").splitlines()
    runtime = [row.split("=")[0] for row in lines if "productionReleaseRuntimeClasspath" in row]
    if not runtime:
        raise ValueError("No locked release dependencies")
    with ThreadPoolExecutor(max_workers=4) as pool:
        list(pool.map(verify, runtime))
    print(f"Verified license declarations for {len(runtime)} Android production dependencies.")
