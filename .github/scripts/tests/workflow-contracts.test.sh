#!/usr/bin/env bash
set -euo pipefail
python3 - <<'PY'
import pathlib, re, subprocess
root = pathlib.Path('.github/workflows')
for file in root.glob('*.yml'):
    text = file.read_text()
    for action in re.findall(r'uses:\s*(\S+)', text):
        assert action.startswith('./') or re.fullmatch(r'[^@]+@[0-9a-f]{40}',action),action
    assert text.count('actions/checkout@') == text.count('persist-credentials: false'),file
    assert 'permissions:\n  contents: read' in text
    assert 'pull_request_target' not in text
def check(name,*keys):
    text = (root / (name + '.yml')).read_text()
    for key in keys:
        assert key in text,(name,key)
check('build','web_e2e:', 'needs.web_e2e.result','bun run --cwd src test:e2e','GARAGE_PREGENERATED_HANDLERS',
      'provenance: mode=max','sbom: true','image-ref: ${{ steps.reference.outputs.image }}','packages: write')
check('build','test-infrastructure.sh','needs.infrastructure.result','image-digests-${{ github.sha }}')
build = (root / 'build.yml').read_text()
jobs = dict(re.findall(r'^  (\w+):\n(.*?)(?=^  \w+:|\Z)',build.split('\njobs:\n')[1],re.M|re.S))
changes = jobs['changes']
assert "packages: read" in changes and "packages: write" not in changes
assert "github.repository == 'chanakya-net/Sankrav.Garage'" in changes
assert "github.event.pull_request.head.repo.full_name == github.repository" in changes
assert changes.count("if: github.event_name != 'pull_request' || steps.detect.outputs.garage_backend == 'true'") == 2
assert "eng/identity/*.nupkg" in changes and "eng/messaging/*.nupkg" in changes
for job, body in jobs.items():
    if job == "changes":
        continue
    if job not in {"backend", "backend_analysis", "images", "publish_images"}:
        assert "garage-backend-packages" not in body
        continue
    if job in {"images", "publish_images"}:
        assert body.count("if: matrix.image.name != 'web'") == 2
        use = 'Build pull-request image' if job == 'images' else 'Login to GHCR'
    else:
        assert "needs.changes.outputs.garage_backend == 'true'" in body
        use = 'dotnet '
    assert body.index('name: garage-backend-packages') < body.index('python3 eng/bootstrap-packages.py --verify-only') < body.index(use)
for file in ('Dockerfile', 'Dockerfile.migrate'):
    docker = pathlib.Path('src/backend/sankrav-garage', file).read_text()
    assert docker.index('RUN bash eng/verify-packages.sh') < docker.index('RUN dotnet restore')
    assert 'GITHUB_TOKEN' not in docker
# The release accepts a build only when its commit ID has this repository's length.
commit = subprocess.run(['git','rev-parse','HEAD'],check=True,capture_output=True,text=True).stdout.strip()
commit_check = re.search(r'\[\[ ! \$commit =~ (\S+) \]\]', pathlib.Path('deploy/k3s/find-images.sh').read_text())
assert commit_check and re.fullmatch(commit_check[1],commit),'find-images.sh refuses the commit IDs of this repository'
check('release-k3s','environment: dev-k3s','required_reviewers','Release newest version','Roll back to previous version','deploy/k3s/release.sh "$COMMAND"')
assert 'azure/login' not in (root / 'release-k3s.yml').read_text(),'the k3s release must not get an Azure identity'
check('mobile','bun run --cwd src check:android','37.2','api: "33"','dependency-review-action','android_devices.result')
check('frontend-quality','bun run --cwd src lint:frontend')
PY
