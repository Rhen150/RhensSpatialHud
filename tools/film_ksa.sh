#!/usr/bin/env bash
#
# Records a video of SpatialHud in the game: launches KSA, lets the mod's scripted tour play
# (src/Scenario.cs, Film), and records the game's own window with ffmpeg while it does.
#
#   ./tools/film_ksa.sh              # build, deploy, launch, record, close the game it started
#   ./tools/film_ksa.sh --no-deploy
#
# The recording is of the game's window alone (ffmpeg's gfxcapture, Windows Graphics Capture, by window
# handle): nothing else on the screen is in it, the mouse pointer is left out, and it does not matter if
# another window is in front. It lands in film/spatialhud_tour_<date>_<time>.mp4.
#
# Like the test: never while the owner has a game open (the script refuses if KSA is running), a
# 1920 x 1080 muted window, and the game's manifest and settings put back afterwards.
#
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
USERDIR="${KSA_USER_DIR:-$USERPROFILE/Documents/My Games/Kitten Space Agency}"
STARMAP_DIR="${STARMAP_DIR:-$USERPROFILE/Tools/StarMap}"
FFMPEG="${FFMPEG:-$(ls "$LOCALAPPDATA"/Microsoft/WinGet/Packages/Gyan.FFmpeg_*/ffmpeg-*/bin/ffmpeg.exe 2>/dev/null | head -1)}"
SECONDS_TO_RECORD="${FILM_SECONDS:-90}"
LOG="$USERDIR/logs/SpatialHud.log"
SETTINGS="$USERDIR/settings.toml"
MANIFEST="$USERDIR/manifest.toml"
OUT_DIR="$REPO/film"
OUT="$OUT_DIR/spatialhud_tour_$(date +%Y%m%d_%H%M%S).mp4"
DEPLOY=1
for a in "$@"; do [[ "$a" == "--no-deploy" ]] && DEPLOY=0; done

[[ -x "$FFMPEG" ]] || { echo "error: ffmpeg not found (set FFMPEG to its path)" >&2; exit 1; }
if ps -W 2>/dev/null | grep -qiE '[\/](KSA|StarMap)(\.exe)?$'; then
    echo "error: KSA is already running; refusing to touch somebody's session." >&2
    exit 1
fi
(( DEPLOY )) && "$REPO/tools/deploy.sh"
mkdir -p "$OUT_DIR"

SETTINGS_BACKUP="$(mktemp)"; MANIFEST_BACKUP="$(mktemp)"
cp "$SETTINGS" "$SETTINGS_BACKUP"; cp "$MANIFEST" "$MANIFEST_BACKUP"
# The mod's own settings (the owner's layout: where each panel is, how big, the backing) are kept too.
# The scripted run moves and resets everything, and one of its clicks saves the file (2026-11-27: a
# test run wiped a layout the owner had just arranged).
MODSET="$USERDIR/SpatialHud/settings.txt"
MODSET_BACKUP="$(mktemp)"
if [[ -f "$MODSET" ]]; then cp "$MODSET" "$MODSET_BACKUP"; else rm -f "$MODSET_BACKUP"; fi
restore_modset() { [[ -f "$MODSET_BACKUP" ]] || return 0; cp "$MODSET_BACKUP" "$MODSET"; rm -f "$MODSET_BACKUP"; }
MYPID=""
restore_settings() { [[ -f "$SETTINGS_BACKUP" ]] || return 0; cp "$SETTINGS_BACKUP" "$SETTINGS"; rm -f "$SETTINGS_BACKUP"; }
restore_manifest() { [[ -f "$MANIFEST_BACKUP" ]] || return 0; cp "$MANIFEST_BACKUP" "$MANIFEST"; rm -f "$MANIFEST_BACKUP"; }
cleanup() {
    # Only the game this script started is closed, by its process id.
    if [[ -n "$MYPID" ]]; then taskkill //PID "$MYPID" //T //F >/dev/null 2>&1 || true; sleep 2; fi
    restore_settings
    restore_manifest
    restore_modset      # after the game is gone, or it would save over this again
    rm -f "$USERDIR/logs/spatialhud_scenario.txt"
}
trap cleanup EXIT

if grep -q 'id = "SpatialHud"' "$MANIFEST"; then
    sed -i -e '/id = "SpatialHud"/{n;s/enabled = .*/enabled = true/}' "$MANIFEST"
else
    printf '\n[[mods]]\nid = "SpatialHud"\nenabled = true\n' >> "$MANIFEST"
fi
sed -i -e 's/^vsync = true/vsync = false/' -e 's/^welcomePopup = true/welcomePopup = false/' -e 's/^checkForUpdates = true/checkForUpdates = false/' \
       -e 's/^masterVolume = .*/masterVolume = 0/' \
       -e 's/^width = .*/width = 1920/' -e 's/^height = .*/height = 1080/' -e 's/^mode = "Borderless"/mode = "Windowed"/' "$SETTINGS"
echo "film" > "$USERDIR/logs/spatialhud_scenario.txt"
rm -f "$LOG"
echo "launching $STARMAP_DIR/StarMap.exe"
( cd "$STARMAP_DIR" && ./StarMap.exe >/dev/null 2>&1 & )
for _ in 1 2 3 4 5 6 7 8 9 10; do
    MYPID="$(tasklist //FI "IMAGENAME eq StarMap.exe" //FO CSV //NH 2>/dev/null | grep -i '^"StarMap.exe"' | head -1 | cut -d, -f2 | tr -d '"')"
    [[ -n "$MYPID" ]] && break
    sleep 1
done
echo "started as process ${MYPID:-unknown}"

# wait for the tour to begin, then record the game's window for its length
start=$(date +%s)
began=0
while (( $(date +%s) - start < 180 )); do
    sleep 1
    [[ -f "$LOG" ]] || continue
    restore_settings
    restore_manifest
    grep -q "SCENARIO END" "$LOG" && break
    if grep -q "FILM START" "$LOG"; then began=1; break; fi
done
if (( ! began )); then
    cat "$LOG" 2>/dev/null || true
    echo "VERDICT FAIL the tour never began" >&2
    exit 1
fi
HWND="$(powershell -NoProfile -Command "(Get-Process -Id $MYPID).MainWindowHandle.ToInt64()" | tr -d '\r\n ')"
# by its window handle; if the process reports none, by the window's title
SOURCE="hwnd=$HWND"
[[ "$HWND" =~ ^[1-9][0-9]*$ ]] || SOURCE="window_title=(?i)kitten space agency"
echo "recording window ($SOURCE) for $SECONDS_TO_RECORD s to $OUT"
"$FFMPEG" -hide_banner -loglevel error -y -f lavfi \
    -i "gfxcapture=$SOURCE:capture_cursor=0:max_framerate=60,hwdownload,format=bgra" \
    -t "$SECONDS_TO_RECORD" -vf "format=yuv420p" -c:v libx264 -preset veryfast -crf 17 -r 60 -movflags +faststart "$(cygpath -w "$OUT")" \
    || echo "ffmpeg reported an error" >&2

# the tour ends a few seconds before the recording does
for _ in $(seq 1 20); do grep -q "SCENARIO END" "$LOG" && break; sleep 1; done
grep -E "FILM|film|SCENARIO|ERROR" "$LOG" 2>/dev/null || true
ls -la "$OUT" 2>/dev/null || { echo "VERDICT FAIL no video was written" >&2; exit 1; }
echo "VERDICT PASS $OUT"
