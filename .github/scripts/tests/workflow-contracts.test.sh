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
check('deploy-dev','environment: dev','RELEASE_DEPLOYMENTS_ENABLED','REQUIRE_DISPATCH_COMMIT','docker pull --platform linux/amd64')
check('infra-plan','-refresh=false','head.repo.full_name == github.repository','public-plan-summary.jq')
check('infra-apply','environment: dev-infra','REVIEWED_PLAN_DIGEST')
check('mobile','bun run --cwd src check:android','37.2','api: "33"','dependency-review-action','android_devices.result')
check('oidc-smoke-test','tfstate-garage-dev','dev.tfstate')
check('frontend-quality','bun run --cwd src lint:frontend')
PY
