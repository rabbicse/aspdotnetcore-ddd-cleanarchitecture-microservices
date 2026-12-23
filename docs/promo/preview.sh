#!/usr/bin/env bash
# Makes the README preview (assets/preview.webp, its still poster) and the link card (assets/social-preview.png) from the short film.
# Needs ffmpeg with libwebp and the rendered film (docs/promo/film/build.sh short). Times are seconds into the film.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
tmp=$(mktemp -d) out=../../assets i=0
trap 'rm -rf "$tmp"' EXIT
for t in 30.4 48.2 88 107 173.5 192 252 278 300 326.5; do
  n=$(printf %02d $i); i=$((i + 1)); echo "file '$tmp/$n.mp4'" >> "$tmp/list"
  ffmpeg -v error -y -ss "$t" -t 2.5 -i digital-wallet-short-1080p.mp4 -an -vf "fps=12,scale=1200:-2:flags=lanczos" -c:v libx264 -crf 6 -preset fast "$tmp/$n.mp4" &
done
wait
ffmpeg -v error -y -f concat -safe 0 -i "$tmp/list" -c:v libwebp_anim -quality 82 -compression_level 5 -loop 0 "$out/preview.webp"
# the title without its caption, 2:1
ffmpeg -v error -y -ss 32.4 -i digital-wallet-short-4k.mp4 -frames:v 1 -vf "crop=3760:1880:40:0,scale=1280:640:flags=lanczos" "$out/social-preview.png"
ffmpeg -v error -y -ss 32.4 -i digital-wallet-short-4k.mp4 -frames:v 1 -vf "scale=1200:-2:flags=lanczos" -c:v libwebp -quality 82 "$out/preview-still.webp"
