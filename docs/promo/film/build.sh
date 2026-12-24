#!/usr/bin/env bash
# Builds one film in 4K and 1080p. Needs macOS (`say`, voice "Jamie (Premium)"), ffmpeg with soxr, Node 22+, Playwright
# (`npm ci` in clients/web) and the screen recordings: CAP=<folder with w-send, m-topup, ... each with meta.json and its frames>.
#   CAP=... WORK=... docs/promo/film/build.sh long|short              # everything
#   CAP=... WORK=... docs/promo/film/build.sh long sound|video|mux    # one step; "video" continues where it stopped
#   PARTS=24 JOBS=3 : number of frame ranges, and how many are rendered at the same time
#   vs-kill|vs-fifty|vs-scale|vs-outbox : the vertical YouTube Shorts (vkit.mjs, 1080×1920) -> ../shorts/<name>-{4k,1080p}.mp4; no screen recordings needed (CAP can be any folder)
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
film="${1:?long or short}" step="${2:-all}"
export WORK="${WORK:-$(mktemp -d)}" CAP="${CAP:?set CAP to the screen recordings}" film
PARTS="${PARTS:-24}" JOBS="${JOBS:-3}" seg="$WORK/seg-$film"
case $film in long) out=../digital-wallet-full-30min;; short) out=../digital-wallet-short;; *) mkdir -p ../shorts; out=../shorts/$film;; esac
[[ $film == vs-* ]] && small=1080:1920 || small=1920:1080   # vs-*: vertical Shorts

if [[ $step == all || $step == sound ]]; then
  node voice.mjs "$film"; node music.mjs "$film"
  pre="highshelf=f=6500:g=-2.5,acompressor=threshold=-30dB:ratio=3.5:attack=3:release=100:makeup=3:knee=4,aresample=192000:resampler=soxr,alimiter=limit=0.37:attack=3:release=60:level=false,aresample=18000:resampler=soxr:precision=28,aresample=48000:resampler=soxr:precision=28"
  ffmpeg -v error -y -i "$WORK/voice-$film.wav" -af "$pre" -c:a pcm_f32le "$WORK/pre-$film.wav"
  # the voice leads; the music sits under it and steps back while somebody speaks
  ffmpeg -v error -y -i "$WORK/pre-$film.wav" -i "$WORK/music-$film.wav" -filter_complex \
    "[0]aformat=channel_layouts=stereo,asplit[v][k];[1]aresample=48000:resampler=soxr,volume=0.28[m];[m][k]sidechaincompress=threshold=0.03:ratio=4:attack=60:release=700[d];[v][d]amix=inputs=2:normalize=0[a]" -map "[a]" -c:a pcm_f32le "$WORK/mix-$film.wav"
  m=$(ffmpeg -hide_banner -i "$WORK/mix-$film.wav" -af loudnorm=I=-16:TP=-1.5:LRA=11:print_format=json -f null - 2>&1 | sed -n '/^{/,/^}/p')
  v() { echo "$m" | python3 -c "import json,sys; print(json.load(sys.stdin)['$1'])"; }
  ffmpeg -hide_banner -y -i "$WORK/mix-$film.wav" -af "loudnorm=I=-16:TP=-1.5:LRA=11:measured_I=$(v input_i):measured_TP=$(v input_tp):measured_LRA=$(v input_lra):measured_thresh=$(v input_thresh):offset=$(v target_offset):linear=true:print_format=json,aresample=48000" -c:a pcm_s16le "$WORK/master-$film.wav" 2>&1 | grep -E 'normalization_type|output_(i|tp)'
fi
if [[ $step == all || $step == video ]]; then
  mkdir -p "$seg"
  node -e "
    const T=JSON.parse(require('fs').readFileSync('timeline-$film.json')),F=Math.ceil(T.duration*30),n=$PARTS,s=Math.ceil(F/n);
    for(let i=0;i<n;i++)console.log(i*s,Math.min(F,(i+1)*s),String(i).padStart(3,'0'))" > "$seg/ranges"
  # a part is written to a temporary name first, so a finished file is always a complete one
  export seg; xargs -P "$JOBS" -L 1 bash -c '[[ -s "$seg/$2.mp4" ]] || { node render.mjs "$film" part "$0" "$1" "$seg/tmp-$2.mp4" >> "$seg/$2.log" 2>&1 && mv "$seg/tmp-$2.mp4" "$seg/$2.mp4" && echo "part $2 done"; }' < "$seg/ranges"
fi
if [[ $step == all || $step == mux ]]; then
  for f in "$seg"/[0-9]*.mp4; do echo "file '$f'"; done > "$seg/list.txt"
  [[ $(wc -l < "$seg/list.txt") -eq $(wc -l < "$seg/ranges") ]] || { echo "some parts are missing: run the video step again" >&2; exit 1; }
  ffmpeg -v error -y -f concat -safe 0 -i "$seg/list.txt" -i "$WORK/master-$film.wav" -map 0:v -map 1:a -c:v copy -c:a aac -b:a 256k -shortest -movflags +faststart "$out-4k.mp4"
  ffmpeg -v error -y -i "$out-4k.mp4" -vf scale=$small:flags=lanczos -c:v libx264 -preset medium -crf 20 -pix_fmt yuv420p -c:a copy -movflags +faststart "$out-1080p.mp4"
fi
