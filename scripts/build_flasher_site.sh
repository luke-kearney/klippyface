#!/usr/bin/env bash
# Builds the browser flasher site: flasher/index.html, one ESP Web Tools
# manifest per board, and each board's firmware cut into its parts.
#
# A release's -full.bin is one flat image from 0x0, so writing it also
# overwrites the board's settings (NVS, 0x9000-0xe000). The manifests list
# the bootloader, partition table, boot_app0 and app separately instead, so
# an install without erase keeps WiFi, the display's name and the server
# address (#55).
#   scripts/build_flasher_site.sh <version> <dir with -full.bin files> <out dir>
# Used by .github/workflows/pages.yml; run it locally and serve <out dir> on
# http://localhost to test (Web Serial needs https or localhost).
set -euo pipefail

if [ $# -ne 3 ]; then
  echo "usage: $0 <version> <firmware dir> <out dir>" >&2
  exit 2
fi
version=$1
firmware_dir=$2
out=$3
root=$(cd "$(dirname "$0")/.." && pwd)

# env | ESP Web Tools chip family | name (keep in step with flasher/index.html)
boards=(
  "esp32dev|ESP32|ESP32 DevKit"
  "esp32s3-ws-lcd169|ESP32-S3|Waveshare ESP32-S3-Touch-LCD-1.69"
  "esp32s3-ws-lcd128|ESP32-S3|Waveshare ESP32-S3-LCD-1.28"
  "esp32s3-ws-touch-lcd128|ESP32-S3|Waveshare ESP32-S3-Touch-LCD-1.28"
  "esp32c3|ESP32-C3|ESP32-C3 board"
)

# Flash layout, the same in every partition table in use (default.csv and
# default_16MB.csv): partition table at 0x8000, NVS 0x9000-0xe000, otadata
# (boot_app0) at 0xe000, app at 0x10000. Sizes are in 4096-byte blocks.
block=4096
partitions_at=$((0x8000))
nvs_at=$((0x9000))
boot_app0_at=$((0xe000))
app_at=$((0x10000))

# slice <file> <from> <to> <out>: bytes [from, to) of a file
slice() {
  dd if="$1" of="$4" bs=$block skip=$(($2 / block)) count=$((($3 - $2) / block)) status=none
}

# byte_at <file> <offset>: one byte as two hex digits
byte_at() {
  od -An -tx1 -j "$2" -N 1 "$1" | tr -d ' \n'
}

rm -rf "$out"
mkdir -p "$out/firmware"
cp "$root/flasher/index.html" "$out/"

for entry in "${boards[@]}"; do
  IFS='|' read -r env chip name <<< "$entry"
  bin="klippyface-firmware-$version-$env-full.bin"
  if [ ! -f "$firmware_dir/$bin" ]; then
    echo "missing $firmware_dir/$bin" >&2
    exit 1
  fi
  full="$firmware_dir/$bin"
  base="klippyface-firmware-$version-$env"

  # The classic ESP32's bootloader sits at 0x1000; the S3 and C3 start at 0x0
  if [ "$chip" = "ESP32" ]; then bootloader_at=$((0x1000)); else bootloader_at=0; fi

  # Refuse an image that isn't laid out as assumed, rather than publish a
  # flasher that writes parts to the wrong place
  if [ "$(byte_at "$full" $bootloader_at)" != "e9" ] ||
     [ "$(byte_at "$full" $partitions_at)" != "aa" ] ||
     [ "$(byte_at "$full" $app_at)" != "e9" ]; then
    echo "$bin: bootloader, partition table or app is not where expected" >&2
    exit 1
  fi
  if [ "$(dd if="$full" bs=$block skip=$((nvs_at / block)) count=$(((boot_app0_at - nvs_at) / block)) status=none | tr -d '\377' | wc -c)" -ne 0 ]; then
    echo "$bin: expected nothing in the settings area (0x9000-0xe000)" >&2
    exit 1
  fi

  slice "$full" $bootloader_at $partitions_at "$out/firmware/$base-bootloader.bin"
  slice "$full" $partitions_at $nvs_at "$out/firmware/$base-partitions.bin"
  slice "$full" $boot_app0_at $app_at "$out/firmware/$base-boot_app0.bin"
  tail -c +$((app_at + 1)) "$full" > "$out/firmware/$base.bin"

  jq -n --arg name "Klippyface ($name)" --arg version "$version" --arg chip "$chip" \
    --arg base "firmware/$base" \
    --argjson bootloader_at $bootloader_at --argjson partitions_at $partitions_at \
    --argjson boot_app0_at $boot_app0_at --argjson app_at $app_at '{
    name: $name,
    version: $version,
    new_install_prompt_erase: true,
    builds: [{ chipFamily: $chip, parts: [
      { path: ($base + "-bootloader.bin"), offset: $bootloader_at },
      { path: ($base + "-partitions.bin"), offset: $partitions_at },
      { path: ($base + "-boot_app0.bin"), offset: $boot_app0_at },
      { path: ($base + ".bin"), offset: $app_at }
    ] }]
  }' > "$out/manifest-$env.json"
  echo "$env: $bin ($chip)"
done
