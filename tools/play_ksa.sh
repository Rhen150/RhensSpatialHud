#!/usr/bin/env bash
#
# Starts KSA for the owner to play with SpatialHud: a craft is put into a low orbit (src/Scenario.cs,
# the "play" request) and then the mod does nothing more. The game is left running; this script never
# closes it.
#
#   ./tools/play_ksa.sh              # build, deploy, switch the mod on, launch, wait for the craft
#   ./tools/play_ksa.sh --no-deploy
#
# Unlike the test and the film, the owner's own settings are used as they are (their screen size, their
# sound), and nothing is put back afterwards because nothing but the mod's "enabled" line is changed.
# Refuses if KSA is already running.
#
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
USERDIR="${KSA_USER_DIR:-$USERPROFILE/Documents/My Games/Kitten Space Agency}"
STARMAP_DIR="${STARMAP_DIR:-$USERPROFILE/Tools/StarMap}"
TIMEOUT="${HUD_TIMEOUT:-240}"
LOG="$USERDIR/logs/SpatialHud.log"
MANIFEST="$USERDIR/manifest.toml"
REQUEST="$USERDIR/logs/spatialhud_scenario.txt"
DEPLOY=1
for a in "$@"; do [[ "$a" == "--no-deploy" ]] && DEPLOY=0; done

if ps -W 2>/dev/null | grep -qiE '[\/](KSA|StarMap)(\.exe)?$'; then
    echo "error: KSA is already running; refusing to touch somebody's session." >&2
    exit 1
fi
(( DEPLOY )) && "$REPO/tools/deploy.sh"

if grep -q 'id = "SpatialHud"' "$MANIFEST"; then
    sed -i -e '/id = "SpatialHud"/{n;s/enabled = .*/enabled = true/}' "$MANIFEST"
else
    printf '\n[[mods]]\nid = "SpatialHud"\nenabled = true\n' >> "$MANIFEST"
fi

# A request the game never read must not be left for the owner's next launch to find.
trap 'rm -f "$REQUEST"' EXIT
echo "play" > "$REQUEST"
rm -f "$LOG"
echo "launching $STARMAP_DIR/StarMap.exe"
# "start" hands the game to Windows, so it outlives this script and the shell that ran it.
( cd "$STARMAP_DIR" && cmd.exe //c start "" StarMap.exe )

start=$(date +%s)
while (( $(date +%s) - start < TIMEOUT )); do
    sleep 3
    [[ -f "$LOG" ]] || continue
    if grep -q "SCENARIO HANDOFF" "$LOG"; then
        grep "SCENARIO HANDOFF" "$LOG"
        echo "READY"
        exit 0
    fi
    if grep -q "SCENARIO FAIL" "$LOG"; then
        grep "SCENARIO FAIL" "$LOG" >&2
        echo "the craft was not put in orbit; the game is left open" >&2
        exit 1
    fi
done
echo "no word from the mod after $TIMEOUT s; the game, if it started, is left open" >&2
tail -5 "$LOG" 2>/dev/null >&2 || true
exit 1
