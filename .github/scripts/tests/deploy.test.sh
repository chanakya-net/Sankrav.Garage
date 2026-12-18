#!/usr/bin/env bash
set -euo pipefail
fixture="$(mktemp -d)"
trap 'rm -rf -- "$fixture"' EXIT
export fixture PATH="$fixture:$PATH" RESOURCE_GROUP=test MAX_POLLS=1 POLL_INTERVAL_SECONDS=0 GITHUB_STEP_SUMMARY="$fixture/summary"
export IMAGES='{"api":"new-api","web":"new-web","migrate":"new-migrate"}'
cat >"$fixture/az" <<'SH'
#!/usr/bin/env bash
set -eu
args="$*"
name=""
while (($#)); do
  case "$1" in
    --name) name="${2#sankrav-garage-dev-}" ;;
    --image) image="$2" ;;
    --yaml) template="$2" ;;
  esac
  shift
done
case "$args" in
  'containerapp revision list'*)
    if [[ "$args" == *healthState* ]]; then
      jq -n --arg image "$(cat "$fixture/$name")" '[{health:"Healthy",running:"Running",name:"ready",image:$image}]'
    else echo "[\"old-$name\"]"; fi ;;
  'containerapp job show'*) echo '{"containers":[{"name":"migrate","env":[]}]}' ;;
  'containerapp job start'*)
    jq -e '.containers[0] | .image=="new-migrate" and .command==["/app/apply-dev-migration.sh"]' "$template" >/dev/null
    echo migration >>"$fixture/log"
    echo execution ;;
  'containerapp job execution show'*) echo "${RESULT:-Succeeded}" ;;
  'containerapp update'*) echo "$image" >"$fixture/$name"; echo "$image" >>"$fixture/log" ;;
  'containerapp show'*) echo garage.example.test ;;
  *) exit 1 ;;
esac
SH
cat >"$fixture/curl" <<'SH'
#!/usr/bin/env bash
case "$*" in
  *example.test/health) echo "${HEALTH:-invalid}" ;;
  *example.test/) echo 200 ;;
  *) exit 1 ;;
esac
SH
chmod +x "$fixture"/{az,curl}
deploy=.github/scripts/deploy-dev-release.sh
if RESULT=Failed "$deploy" >/dev/null 2>&1; then exit 1; fi
[[ "$(cat "$fixture/log")" == migration ]]
: >"$fixture/log"
if "$deploy" >/dev/null 2>&1; then exit 1; fi
diff -u <(printf '%s\n' migration new-api new-web old-web old-api) "$fixture/log"
: >"$fixture/log"
HEALTH='{"status":"ok"}' "$deploy"
diff -u <(printf '%s\n' migration new-api new-web) "$fixture/log"
