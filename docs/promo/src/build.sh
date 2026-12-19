#!/usr/bin/env bash
# Rebuilds the promo video. Needs macOS (the `say` voice), ffmpeg, Node 22+ and `npm ci` in clients/web (Playwright).
#   docs/promo/src/build.sh            VOICE="Daniel (Enhanced)" docs/promo/src/build.sh
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
export WORK="${WORK:-$(mktemp -d)}"
[[ "${1:-}" == mux ]] || { node voice.mjs; node music.mjs; node render.mjs video; }
# With the voice: music ducks under it. Without: for recording your own narration over it.
ffmpeg -v error -y -i "$WORK/video.mp4" -i "$WORK/voice.wav" -i "$WORK/music.wav" -filter_complex \
  "[1]highpass=f=70,volume=0.9,aformat=channel_layouts=stereo,asplit[v][k];[2]volume=0.8[m];[m][k]sidechaincompress=threshold=0.03:ratio=5:attack=40:release=500[d];[v][d]amix=inputs=2:normalize=0,loudnorm=I=-15:TP=-1.5:LRA=9,aresample=48000[a]" \
  -map 0:v -map "[a]" -c:v copy -c:a aac -b:a 192k -movflags +faststart ../digital-wallet-promo.mp4
ffmpeg -v error -y -i "$WORK/video.mp4" -i "$WORK/music.wav" -filter_complex "[1]loudnorm=I=-20:TP=-2,aresample=48000[a]" \
  -map 0:v -map "[a]" -c:v copy -c:a aac -b:a 192k -movflags +faststart ../digital-wallet-promo-no-voice.mp4
