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
check('deploy','workflows: [Build]','environment: dev','required_reviewers','PLAN_SHA256','image-digests-','docker buildx imagetools inspect')
version = pathlib.Path('infra/azure/.opentofu-version').read_text().strip()
assert set(re.findall(r'tofu_version: "([^"]+)"', (root / 'deploy.yml').read_text())) == {version}
# The release accepts a build only when its commit ID has this repository's length.
commit = subprocess.run(['git','rev-parse','HEAD'],check=True,capture_output=True,text=True).stdout.strip()
commit_check = re.search(r'\[\[ "\$commit" =~ (\S+) \]\]', (root / 'deploy.yml').read_text())
assert commit_check and re.fullmatch(commit_check[1],commit),'deploy.yml refuses the commit IDs of this repository'
commit_check = re.search(r'\[\[ ! \$commit =~ (\S+) \]\]', pathlib.Path('deploy/k3s/find-images.sh').read_text())
assert commit_check and re.fullmatch(commit_check[1],commit),'find-images.sh refuses the commit IDs of this repository'
check('release-k3s','environment: dev-k3s','required_reviewers','Leave the commit empty to stop something','deploy/k3s/release.sh "$CHANGE"')
assert 'azure/login' not in (root / 'release-k3s.yml').read_text(),'the k3s release must not get an Azure identity'
check('mobile','bun run --cwd src check:android','37.2','api: "33"','dependency-review-action','android_devices.result')
check('frontend-quality','bun run --cwd src lint:frontend')
PY
