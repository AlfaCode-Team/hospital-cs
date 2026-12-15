#!/usr/bin/env bash
#
# Regenerate every derived brand file from the two SVGs beside this script.
#
# THE OUTPUTS ARE COMMITTED, and this is why: the Windows build needs
# hospital-node.ico to compile at all (ApplicationIcon), and the MSI needs two
# BMPs. Generating them in CI would put ImageMagick and librsvg on the critical
# path of a release, on three runners, for files that change about once a year.
# Run this by hand when a colour or the mark changes, and commit what falls out.
#
#   brew install imagemagick librsvg      # macOS
#   apt-get install imagemagick librsvg2-bin
#
set -euo pipefail

cd "$(dirname "$0")"
out_icon="../src/Hospital.Node/Resources/hospital-node.ico"
out_wix="../installer/windows/assets"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

have() { command -v "$1" >/dev/null 2>&1; }
have rsvg-convert || { echo "rsvg-convert is not installed (brew install librsvg)" >&2; exit 1; }
have magick       || { echo "magick is not installed (brew install imagemagick)" >&2; exit 1; }

# ── The icon ────────────────────────────────────────────────────────────────
# EVERY SIZE IS RENDERED FROM THE VECTOR, never downscaled from one big raster:
# the mark's arms are 1/8 of the square, so at 16px they are exactly 2px —
# but only if the rasteriser is told 16, and a bicubic downscale of 256 blurs
# them across three. 20, 24 and 40 are there for 125%, 150% and 250% display
# scaling, which Windows picks before it will scale 32 up.
sizes=(16 20 24 32 40 48 64 96 128 256)
layers=()
for size in "${sizes[@]}"; do
  rsvg-convert -w "$size" -h "$size" mark.svg -o "$work/mark-$size.png"
  layers+=("$work/mark-$size.png")
done
mkdir -p "$(dirname "$out_icon")"
magick "${layers[@]}" "$out_icon"

# ── Plain rasters, for a README, a docs page or a package's own metadata ─────
rsvg-convert -w 256  -h 256  mark.svg     -o mark-256.png
rsvg-convert -w 1024 -h 1024 mark.svg     -o mark-1024.png
rsvg-convert -w 520  -h 120  wordmark.svg -o wordmark.png

# ── The two bitmaps the MSI user interface draws ────────────────────────────
# 24-BIT BMP3, NOT PNG AND NOT 32-BIT. The Windows Installer UI predates alpha:
# a 32-bit BMP renders with a black fringe on the dialogs, and a PNG renders as
# nothing at all with no error anywhere.
#
# The sizes are fixed by WixUI and the SAFE AREA inside them is fixed by where
# WixUI puts its text:
#   dialog 493x312 — text starts at 135 of 370 dialog units, so art must stay
#                    left of 180px and the rest must be flat enough for black
#                    text to sit on.
#   banner  493x58 — the title is drawn at the LEFT, so the mark goes right.
mkdir -p "$out_wix"

# The left panel is drawn as its own vector so the text inside it comes from a
# rasteriser rather than from ImageMagick's font lookup, which on a Mac with no
# fontconfig entry silently draws nothing.
cat > "$work/panel.svg" <<'PANEL'
<?xml version="1.0" encoding="UTF-8"?>
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 180 312" width="180" height="312">
  <rect width="180" height="312" fill="#005499"/>
  <rect x="42" y="96" width="96" height="96" fill="#ffffff" opacity="0"/>
  <path d="M84 108h12v24h24v12h-24v24h-12v-24H60v-12h24z" fill="#ffffff"/>
  <text x="90" y="216" text-anchor="middle" font-family="Segoe UI, Helvetica Neue, Arial, sans-serif" font-size="17" font-weight="600" fill="#ffffff">HKM Hospital</text>
  <text x="90" y="238" text-anchor="middle" font-family="Segoe UI, Helvetica Neue, Arial, sans-serif" font-size="13" fill="#cce4f7">Branch node</text>
</svg>
PANEL
rsvg-convert -w 180 -h 312 "$work/panel.svg" -o "$work/panel.png"
magick -size 493x312 "xc:#f0f0f0" \
  "$work/panel.png" -geometry +0+0 -composite \
  -fill "#d0d0d0" -draw "rectangle 180,0 180,311" \
  -alpha remove -alpha off -type TrueColor "BMP3:$out_wix/dialog.bmp"

rsvg-convert -w 40 -h 40 mark.svg -o "$work/mark-40.png"
magick -size 493x58 "xc:#f0f0f0" \
  "$work/mark-40.png" -geometry +444+9 -composite \
  -alpha remove -alpha off -type TrueColor "BMP3:$out_wix/banner.bmp"

echo "icon   $out_icon"
echo "bitmaps $out_wix/dialog.bmp, $out_wix/banner.bmp"
echo "rasters brand/mark-256.png, brand/mark-1024.png, brand/wordmark.png"
