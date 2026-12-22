#!/usr/bin/env bash
set -euo pipefail
python3 - <<'PY'
import pathlib, re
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
check('mobile','bun run --cwd src check:android','37.2','api: "33"','dependency-review-action','android_devices.result')
check('frontend-quality','bun run --cwd src lint:frontend')
PY
