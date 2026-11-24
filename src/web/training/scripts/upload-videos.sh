#!/usr/bin/env bash
# Uploads the training videos to the R2 bucket the portal streams them from (src/web/training/README.md):
#
#   src/web/training/scripts/upload-videos.sh <folder-with-mp4s> [wrangler options]
#
# Every <id>.mp4 in the folder, or in an <id>/ folder inside it (as training/out holds them), whose id is a module of
# content/modules.json, is put in the bucket hc360-training-videos as videos/<id>.mp4. Wrangler needs a Cloudflare
# login (wrangler login) or CLOUDFLARE_API_TOKEN (with R2 edit) and CLOUDFLARE_ACCOUNT_ID. It is the repository's
# pinned Wrangler (npm ci --prefix .github/demo-site --ignore-scripts --no-audit --no-fund), or WRANGLER.
#
# Options after the folder take the place of --remote: the tests upload to a local R2 with
# "--local --persist-to <dir> --config src/web/training/wrangler.local.jsonc".
set -euo pipefail

here=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
root=$(cd "$here/../../../.." && pwd)
bucket=hc360-training-videos

if [ $# -lt 1 ] || [ ! -d "$1" ]; then
  echo "Usage: $0 <folder-with-mp4s> [wrangler options]" >&2
  exit 2
fi
folder=$1
shift
target=("$@")
if [ ${#target[@]} -eq 0 ]; then
  target=(--remote)
fi

wrangler=${WRANGLER:-$root/.github/demo-site/node_modules/.bin/wrangler}
if [ ! -x "$wrangler" ]; then
  echo "Wrangler is not installed: npm ci --prefix .github/demo-site --ignore-scripts --no-audit --no-fund" >&2
  exit 2
fi
export WRANGLER_SEND_METRICS=${WRANGLER_SEND_METRICS:-false}

modules=()
while IFS= read -r id; do
  modules+=("$id")
done < <(node -e 'for (const m of require(process.argv[1])) console.log(m.id)' "$here/../content/modules.json")

uploaded=0
missing=()
for id in "${modules[@]}"; do
  file=""
  for candidate in "$folder/$id.mp4" "$folder/$id/$id.mp4"; do
    if [ -f "$candidate" ]; then
      file=$candidate
      break
    fi
  done
  if [ -z "$file" ]; then
    missing+=("$id")
    continue
  fi
  echo "videos/$id.mp4 <- $file ($(du -hL "$file" | cut -f1))"
  "$wrangler" r2 object put "$bucket/videos/$id.mp4" --file "$file" --content-type video/mp4 "${target[@]}"
  uploaded=$((uploaded + 1))
done

# MP4 files that are no module's: named wrongly, or for a video not in content/modules.json.
while IFS= read -r file; do
  name=$(basename "$file" .mp4)
  if ! printf '%s\n' "${modules[@]}" | grep -qx -- "$name"; then
    echo "Not uploaded (no module $name in content/modules.json): $file" >&2
  fi
done < <(find "$folder" -maxdepth 2 -name '*.mp4' \( -type f -o -type l \) | sort)

echo "$uploaded of ${#modules[@]} videos uploaded to $bucket."
if [ ${#missing[@]} -gt 0 ]; then
  echo "No video in $folder for: ${missing[*]}" >&2
fi
if [ "$uploaded" -eq 0 ]; then
  exit 1
fi
