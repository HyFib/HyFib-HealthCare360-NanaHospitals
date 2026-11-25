#!/usr/bin/env bash
# Uploads the training videos to the R2 bucket the portal streams them from (src/web/training/README.md):
#
#   src/web/training/scripts/upload-videos.sh <folder-with-mp4s> [wrangler options]
#
# Every <id>.mp4 whose id is a module of content/modules.json is put in the bucket hc360-training-videos as
# videos/<id>.mp4. It is looked for in the folder and up to two folders down: training/out holds each video in an <id>/
# folder, and the unzipped package (training/pipeline/package.mjs) in a folder for each wave. Wrangler needs a
# Cloudflare login (wrangler login) or CLOUDFLARE_API_TOKEN (with R2 edit) and CLOUDFLARE_ACCOUNT_ID. It is the
# repository's pinned Wrangler (npm ci --prefix .github/demo-site --ignore-scripts --no-audit --no-fund), or WRANGLER.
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
twice=()
for id in "${modules[@]}"; do
  found=()
  while IFS= read -r candidate; do
    found+=("$candidate")
  done < <(find "$folder" -maxdepth 3 -name "$id.mp4" \( -type f -o -type l \) | sort)
  if [ ${#found[@]} -eq 0 ]; then
    missing+=("$id")
    continue
  fi
  # Two copies may be two different takes: which one staff should see is for a person to say.
  if [ ${#found[@]} -gt 1 ]; then
    echo "Not uploaded: ${#found[@]} files are $id.mp4: ${found[*]}" >&2
    twice+=("$id")
    continue
  fi
  file=${found[0]}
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
done < <(find "$folder" -maxdepth 3 -name '*.mp4' \( -type f -o -type l \) | sort)

echo "$uploaded of ${#modules[@]} videos uploaded to $bucket."
if [ ${#missing[@]} -gt 0 ]; then
  echo "No video in $folder for: ${missing[*]}" >&2
fi
if [ ${#twice[@]} -gt 0 ]; then
  echo "Keep one file for each of: ${twice[*]}, and run this again." >&2
  exit 1
fi
if [ "$uploaded" -eq 0 ]; then
  exit 1
fi
