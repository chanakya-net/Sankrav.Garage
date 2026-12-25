#!/bin/bash
# Compares the API's login keys on Container Apps with those on the cluster. For the owner, with Azure and cluster access.
#   compare  Changes nothing. Fails if the two folders differ.
#   sync     Gives each folder the files that only the other one has, then compares.
# It handles every file that the API reads: keys and also revocations. It never prints their contents, only names and dates.
# See "Copy the login keys" in README.md.
set -euo pipefail
umask 077
cd "$(dirname "$0")"

folder=/var/garage-keys
share=(--account-name stsankravgaragekeys --share-name garage-keys --auth-mode login --backup-intent --only-show-errors)

kube() {
  kubectl --namespace garage "$@"
}

# kubectl may be set to another cluster on this computer. Only the platform's has this namespace with this label.
right_cluster() {
  local product
  product=$(kube get namespace garage --ignore-not-found --output 'jsonpath={.metadata.labels.platform\.sankrav\.com/product}') || return 1
  [[ $product == garage ]]
}

start_pod() {
  if [[ -z ${API_IMAGE:-} ]]; then
    API_IMAGE=$(kube get deployment api --ignore-not-found --output 'jsonpath={.spec.template.spec.containers[0].image}')
  fi
  if [[ -z $API_IMAGE ]]; then
    echo "Set API_IMAGE to the image of the API, as in README.md." >&2
    return 1
  fi
  export API_IMAGE
  kube delete pod keys --ignore-not-found --now > /dev/null
  # shellcheck disable=SC2016 # envsubst needs the name, not the value.
  envsubst '$API_IMAGE' < keys.yaml | kube apply --filename - > /dev/null
  # Not "Ready": this pod must never be ready, see keys.yaml.
  kube wait pod/keys --for=condition=ContainersReady --timeout=3m > /dev/null
}

# The size of each file must be the one in Azure's list, so a download that broke off is noticed.
fetch_old() {
  local name size
  mkdir "$dir/old"
  az storage file list "${share[@]}" --num-results '*' --output tsv \
    --query "[?type=='file' && ends_with(name, '.xml')].[name, properties.contentLength]" > "$dir/list"
  while IFS=$'\t' read -r name size; do
    az storage file download "${share[@]}" --path "$name" --dest "$dir/old/$name" --output none < /dev/null
    if [[ $(wc -c < "$dir/old/$name") -ne $size ]]; then
      echo "$name did not arrive completely." >&2
      return 1
    fi
  done < "$dir/list"
}

fetch_new() {
  mkdir "$dir/new"
  # shellcheck disable=SC2016 # The pod's own shell reads "$@".
  in_folder 'sha256sum -- "$@"' > "$dir/sums"
  # shellcheck disable=SC2016
  in_folder 'tar -c -- "$@"' > "$dir/new.tar"
  if [[ -s $dir/sums ]]; then
    tar -C "$dir/new" -xf "$dir/new.tar"
    (cd "$dir/new" && shasum -a 256 --check --status "$dir/sums") || {
      echo "The cluster's files did not arrive completely." >&2
      return 1
    }
  fi
}

# Runs a command in the pod with the names of all files that the API reads. Does nothing if there are none.
in_folder() {
  kube exec keys -- sh -c "cd $folder && set -- *.xml && if [ -e \"\$1\" ]; then $1; fi"
}

fetch() {
  rm -rf "$dir/old" "$dir/new"
  fetch_old
  fetch_new
  echo "Container Apps: $(count old) files. Cluster: $(count new) files."
}

count() {
  find "$dir/$1" -type f | wc -l | tr -d ' '
}

# The names that only the first of two folders has.
only_in() {
  comm -23 <(cd "$dir/$1" && ls) <(cd "$dir/$2" && ls)
}

same() {
  diff -rq "$dir/old" "$dir/new" > /dev/null
}

# The names that both folders have, but not with the same contents.
different() {
  local name
  for name in $(comm -12 <(cd "$dir/old" && ls) <(cd "$dir/new" && ls)); do
    cmp -s "$dir/old/$name" "$dir/new/$name" || echo "$name"
  done
}

sync() {
  local name
  if [[ -n $(different) ]]; then
    echo "Different contents under one name. Nothing was changed: $(different)" >&2
    return 1
  fi
  for name in $(only_in old new); do
    # The API ignores a name that does not end in .xml, so it never reads half a file.
    kube exec --stdin keys -- sh -c "umask 077 && cat > '$folder/$name.new' && mv '$folder/$name.new' '$folder/$name'" < "$dir/old/$name"
    echo "Copied to the cluster: $name"
  done
  for name in $(only_in new old); do
    az storage file upload "${share[@]}" --path "$name" --source "$dir/new/$name" --output none < /dev/null
    echo "Copied to Container Apps: $name"
  done
  fetch
}

# Same rules as in ASP.NET Core: the API uses the key that became active last. It looks once a day, and makes a new key
# when that one, and the key after it, end within three days. If the one in use has ended or is revoked, it makes one at once.
dates() {
  python3 -I - "$1" << 'PYTHON'
import datetime, pathlib, re, sys
import xml.etree.ElementTree as xml

def when(text):
    day, zone = re.fullmatch(r"(.{19})(?:\.\d+)?(Z|[+-]\d\d:\d\d)", text.strip()).groups()
    return datetime.datetime.fromisoformat(day + zone.replace("Z", "+00:00"))

keys, revoked, all_before = [], set(), None
for file in sorted(pathlib.Path(sys.argv[1]).iterdir()):
    root = xml.parse(file).getroot()
    if root.tag == "key":
        dates = (when(root.findtext(name)) for name in ("activationDate", "expirationDate", "creationDate"))
        keys.append((*dates, root.get("id").lower()))
    elif root.tag == "revocation":
        name = root.find("key").get("id").lower()
        if name == "*":
            date = when(root.findtext("revocationDate"))
            all_before = max(all_before or date, date)
        else:
            revoked.add(name)
    else:
        sys.exit(f"{file.name} is neither a key nor a revocation.")

def is_revoked(key):
    return key[3] in revoked or (all_before is not None and key[2] < all_before)

def in_use(at):
    active = [key for key in keys if key[0] <= at + datetime.timedelta(minutes=5)]
    key = max(active, key=lambda key: key[0], default=None)
    return key if key and not is_revoked(key) and key[1] > at else None

now = datetime.datetime.now(datetime.timezone.utc)
for key in sorted(keys):
    note = "  revoked" if is_revoked(key) else ""
    print(f"{key[3]}  active from {key[0]:%Y-%m-%d %H:%M}  until {key[1]:%Y-%m-%d %H:%M} UTC{note}")
key = in_use(now)
if key is None:
    sys.exit("No key can be used now. Each API would make its own new one.")
following = in_use(key[1])
while following and following[1] > key[1]:
    key, following = following, in_use(following[1])
due = key[1] - datetime.timedelta(days=3)
print(f"In use now: {in_use(now)[3]}")
print(f"The next new key can be made from {due:%Y-%m-%d %H:%M} UTC on.")
if due <= now:
    sys.exit("That can happen at any moment, on each side separately.")
PYTHON
}

case ${1:-} in
  compare | sync) ;;
  *)
    echo "Use: keys.sh compare | sync" >&2
    exit 1
    ;;
esac
if ! right_cluster; then
  echo "This is not the cluster with Garage. Open the shell from \"Use the cluster\" in Sankrav.Identity first." >&2
  exit 1
fi
dir=$(mktemp -d)
trap 'rm -rf "$dir"; kube delete pod keys --ignore-not-found --now > /dev/null' EXIT
start_pod
fetch
[[ $1 == compare ]] || sync
if ! same; then
  different | sed 's/^/Different contents: /'
  only_in old new | sed 's/^/Only on Container Apps: /'
  only_in new old | sed 's/^/Only on the cluster: /'
  echo "The folders differ." >&2
  exit 1
fi
echo "Both folders have the same files with the same contents."
dates "$dir/new"
