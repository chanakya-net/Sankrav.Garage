#!/usr/bin/env bash
set -euo pipefail
scripts="$(cd "$(dirname "$0")/.." && pwd)"
export GITHUB_REPOSITORY=chanakya-net/Sankrav.Garage GITHUB_RUN_ATTEMPT=2 GITHUB_SHA=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
export GITHUB_SERVER_URL=https://github.com RELEASE_APPS="garage-api garage-web"
work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT
cd "$work"
export PATH="$work:$PATH" GITHUB_STEP_SUMMARY="$work/summary" GITHUB_OUTPUT="$work/output"
manifest="$scripts/dev-release-manifest.sh"
resolve="$scripts/resolve-dev-release.sh"
review="$scripts/review-dev-release.sh"
reject() { if "$@" >/dev/null 2>&1; then echo "Unexpected success $*"; exit 1; fi; }
for name in api migrate web; do
  jq -n --arg key "$name" --arg ref "ghcr.io/chanakya-net/sankrav.garage/$name@sha256:$(printf '%064d' 2)" '{($key):$ref}' >"$name.json"
done
"$manifest" write dev-release.json api.json migrate.json web.json
"$manifest" select dev-release.json 2 garage-api | jq -e 'keys==["api","migrate"]' >/dev/null
"$manifest" select dev-release.json 2 garage-web | jq -e 'keys==["web"]' >/dev/null
reject "$manifest" select dev-release.json 1 garage-api
reject "$manifest" select dev-release.json 2 garage-web garage-web
for invalid in '.commit="invalid"' '.images.other=.images.api' '.images.web=.images.api' 'del(.images.migrate)' '.images.api="api:latest"'; do
  jq "$invalid" dev-release.json >bad.json
  reject "$manifest" available bad.json 2 garage-api
done
cat >gh <<'SH'
#!/usr/bin/env bash
set -eu
case "$2" in
  */runs\?*page=1) cat runs ;;
  */runs\?*) echo '{"workflow_runs":[]}' ;;
  */artifacts\?*) jq -cn --arg d "$DIGEST" '{artifacts:[{name:"dev-release-2",id:3,digest:$d,expired:false}]}' ;;
  */3/zip) cat release.zip ;;
  */environments/dev) cat environment ;;
  *) exit 2 ;;
esac
SH
chmod +x gh
jq -n --arg repo "$GITHUB_REPOSITORY" --arg sha "$GITHUB_SHA" '{workflow_runs:[{
  id:100,head_repository:{full_name:$repo},repository:{full_name:$repo},head_sha:$sha,head_branch:"main",
  path:".github/workflows/build.yml",event:"push",status:"completed",conclusion:"success",run_attempt:2
}]}' >runs
# GitHub returns the repository's full Git object ID. Check both formats and reject abbreviations.
for length in 40 64 39 41 63 65; do
  jq --arg sha "$(printf '%0*d' "$length" 1)" '.workflow_runs[0] | .head_sha=$sha' runs >run.json
  if [[ "$length" == 40 || "$length" == 64 ]]; then
    [[ "$("$manifest" verify-run run.json)" == 2 ]]
  else
    reject "$manifest" verify-run run.json
  fi
done
for change in '.head_branch="fork"' '.head_repository.full_name="untrusted"' '.event="pull_request"' '.conclusion="failure"'; do
  jq ".workflow_runs[0] | $change" runs >bad.json
  reject "$manifest" verify-run bad.json
done
pack() {
  zip -q release.zip dev-release.json
  DIGEST="sha256:$(shasum -a 256 release.zip | cut -d ' ' -f1)"
  export DIGEST
}
pack
REQUIRE_DISPATCH_COMMIT=true "$resolve" resolved.json garage-api garage-web
jq -e '.sources.web.run_id=="100" and .sources.migrate.commit==.sources.api.commit' resolved.json >/dev/null
DIGEST='' reject "$resolve" missing garage-api
DIGEST="sha256:$(printf '%064d' 1)" reject "$resolve" mismatch garage-api
GITHUB_SHA=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb REQUIRE_DISPATCH_COMMIT=true reject "$resolve" stale garage-api
"$manifest" write dev-release.json api.json migrate.json
pack
REQUIRE_DISPATCH_COMMIT=true reject "$resolve" partial garage-api garage-web
echo '{}' >environment
reject "$review" resolved.json
echo '{"protection_rules":[{"type":"required_reviewers","reviewers":[{}]}]}' >environment
"$review" resolved.json
grep -q 'Build 100' summary
