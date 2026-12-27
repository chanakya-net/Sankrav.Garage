# Garage backend packages

Run `python3 eng/bootstrap-packages.py` from the Garage root after cloning or updating package pins, before the first restore, build, test or Docker Compose build. Python 3.9 or newer suffices. The script downloads missing files and verifies SHA-256. To check a populated cache offline, run `python3 eng/bootstrap-packages.py --verify-only`. Public NuGet dependencies still need their usual cache or connectivity.

| Source | Packages | Manifest |
| --- | --- | --- |
| [Sankrav Identity releases](https://github.com/chanakya-net/Sankrav.Identity/releases) | Sankrav.Identity.AspNetCore, Sankrav.Identity.Client, Sankrav.Identity.Contracts | [identity/SHA256SUMS](identity/SHA256SUMS) |
| [Sankrav Messages releases](https://github.com/chanakya-net/Sankrav.Messages/releases) | MessageBridge.Contracts, MessageBridge.Publisher | [messaging/SHA256SUMS](messaging/SHA256SUMS) |

Local and fork builds use public GitHub release assets tagged `packages-vX.Y.Z` without credentials. The main repository's CI downloads from GitHub Packages in a job with read-only access, shares the package files within that run and verifies them again before each backend build. The transfer artifact expires after one day. If a delayed job retry needs it again, rerun the entire build. The Docker builds check the same files offline. Never pass a package token or a NuGet credentials file to Docker.

[Directory.Packages.props](../src/backend/Directory.Packages.props) selects one exact stable version per family. [NuGet.Config](../src/backend/NuGet.Config) maps the two families to their local directories. Only the manifests belong in Git. On a mismatch, stop and compare the reviewed manifest with the producer release. Remove a corrupt cached file, then rerun bootstrap. If you tried another build under the same version in your global NuGet cache, restore with a fresh `NUGET_PACKAGES` directory.

For a version change, review the producer's release, attestation and checksums. Change only the corresponding pins and manifest together, in package name order. Keep both MessageBridge packages on the same version. Garage supplies its own persistence. Run bootstrap, a clean restore, the Release build and integration suite, then both backend Docker builds. Before accepting a Messages update, check the application-only utility route, including protobuf field 18 and the absence of a tenant ID.
