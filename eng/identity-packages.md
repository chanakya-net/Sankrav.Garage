# Garage backend packages

After cloning or changing pins, run `python3 eng/bootstrap-packages.py` before restore or Docker builds. Use Python 3.9+ and `--verify-only` to check a populated cache offline. Allow connectivity for uncached public dependencies. Never pass tokens or NuGet credentials into Docker.

If a CI retry loses its transfer artifact, rerun the entire build. On a checksum mismatch, stop and compare the manifest with the producer release. Remove only corrupt files and rerun bootstrap. If another build shared a version, restore with a fresh `NUGET_PACKAGES` directory.

Review [Identity](https://github.com/chanakya-net/Sankrav.Identity/releases) or [Messages](https://github.com/chanakya-net/Sankrav.Messages/releases) release provenance and checksums. Update the family's [pins](../src/backend/Directory.Packages.props) and sorted [Identity](identity/SHA256SUMS) or [Messages](messaging/SHA256SUMS) manifest together. Keep one stable version per family. Never commit package binaries. Run bootstrap, a clean restore, the Release build and integration suite, then both backend Docker builds. Before accepting a Messages update, check the application-only utility route, including protobuf field 18 and the absence of a tenant ID.
