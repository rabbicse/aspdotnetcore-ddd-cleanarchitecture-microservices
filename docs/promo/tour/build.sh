#!/usr/bin/env bash
# Builds the long tour (4K and 1080p). Needs macOS (`say`), ffmpeg, Node 22+, Playwright (`npm ci` in clients/web) and the
# screen recordings: CAP=<folder with w-onboard, m-send, o-jaeger, ... each with meta.json and its frames>.
#   CAP=... WORK=... PARTS=4 docs/promo/tour/build.sh        # everything
#   CAP=... WORK=... docs/promo/tour/build.sh mux            # only join rendered parts ($WORK/seg*.mp4) and the sound
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
export WORK="${WORK:-$(mktemp -d)}" CAP="${CAP:-}" PARTS="${PARTS:-4}"
if [[ "${1:-}" != mux ]]; then
  : "${CAP:?set CAP to the screen recordings}"
  node voice.mjs; node music.mjs
  pids=(); for ((n = 0; n < PARTS; n++)); do node render.mjs part "$n" "$PARTS" & pids+=($!); done
  for p in "${pids[@]}"; do wait "$p"; done
fi
for f in "$WORK"/seg*.mp4; do echo "file '$f'"; done > "$WORK/list.txt"
ffmpeg -v error -y -i "$WORK/voice.wav" -i "$WORK/music.wav" -filter_complex \
  "[0]aformat=channel_layouts=stereo,asplit[v][k];[1]volume=0.3[m];[m][k]sidechaincompress=threshold=0.03:ratio=4:attack=60:release=700[d];[v][d]amix=inputs=2:normalize=0,loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000[a]" \
  -map "[a]" "$WORK/mix.wav"
ffmpeg -v error -y -f concat -safe 0 -i "$WORK/list.txt" -i "$WORK/mix.wav" -map 0:v -map 1:a -c:v copy -c:a aac -b:a 224k -shortest -movflags +faststart ../digital-wallet-tour-4k.mp4
ffmpeg -v error -y -i ../digital-wallet-tour-4k.mp4 -vf scale=1920:1080:flags=lanczos -c:v libx264 -preset slow -crf 21 -pix_fmt yuv420p -c:a copy -movflags +faststart ../digital-wallet-tour-1080p.mp4
