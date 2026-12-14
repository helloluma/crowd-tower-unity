#!/bin/sh
# Fetches the Microsoft Rocketbox originals (MIT; 95 avatars and 14 motion clips, about 3.5 GB) into source-assets/Rocketbox,
# skipping any already there. tools/rocketbox.tsv lists each address and where it goes. Then run tools/bake_people.py.
cd "$(dirname "$0")/.." || exit 1
while IFS="$(printf '\t')" read -r url to; do
  [ -s "source-assets/Rocketbox/$to" ] && continue
  mkdir -p "source-assets/Rocketbox/$(dirname "$to")"
  # to a .part name first: a download cut short must not pass for the finished file on the next run
  curl -fsSL --retry 3 -o "source-assets/Rocketbox/$to.part" "$url" && mv "source-assets/Rocketbox/$to.part" "source-assets/Rocketbox/$to" || { echo "could not fetch $to"; exit 1; }
done < tools/rocketbox.tsv
echo "source-assets/Rocketbox is complete"
