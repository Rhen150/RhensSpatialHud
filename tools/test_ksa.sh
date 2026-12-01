#!/usr/bin/env bash
#
# Runs SpatialHud's in-game check unattended (src/Scenario.cs) and exits 0 on PASS, 1 on FAIL or TIMEOUT.
# One launch takes every picture the check needs. KSA takes over part of the screen and loads the PC:
# never start this while the owner has a game open (the script refuses if KSA is running).
#
#   ./tools/test_ksa.sh              # build, deploy, launch, wait for the verdict, close the game it started
#   ./tools/test_ksa.sh --no-deploy
#
# The mod is switched on in the game's manifest for this launch only, and the manifest and settings are put
# back as they were afterwards. Pictures land in My Games/Kitten Space Agency/exports/screenshots.
#
set -euo pipefail

REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
USERDIR="${KSA_USER_DIR:-$USERPROFILE/Documents/My Games/Kitten Space Agency}"
STARMAP_DIR="${STARMAP_DIR:-$USERPROFILE/Tools/StarMap}"
TIMEOUT="${HUD_TIMEOUT:-330}"
LOG="$USERDIR/logs/SpatialHud.log"
SETTINGS="$USERDIR/settings.toml"
MANIFEST="$USERDIR/manifest.toml"
DEPLOY=1
for a in "$@"; do [[ "$a" == "--no-deploy" ]] && DEPLOY=0; done

if ps -W 2>/dev/null | grep -qiE '[\/](KSA|StarMap)(\.exe)?$'; then
    echo "error: KSA is already running; refusing to touch somebody's session." >&2
    exit 1
fi
(( DEPLOY )) && "$REPO/tools/deploy.sh"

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
    # Only the game this script started is closed, by its process id, never every KSA there is.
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
# A test launch is small, quiet and light: a 1920 x 1080 window, no sound, smaller shadow maps.
sed -i -e 's/^vsync = true/vsync = false/' -e 's/^welcomePopup = true/welcomePopup = false/' -e 's/^checkForUpdates = true/checkForUpdates = false/' \
       -e 's/^masterVolume = .*/masterVolume = 0/' \
       -e 's/^width = .*/width = 1920/' -e 's/^height = .*/height = 1080/' -e 's/^mode = "Borderless"/mode = "Windowed"/' \
       -e 's/^terrainShadowMapSize = .*/terrainShadowMapSize = 2048/' -e 's/^cascadedShadowMapSize = .*/cascadedShadowMapSize = 2048/' \
       -e 's/^LightAtlasShadowMapSize = .*/LightAtlasShadowMapSize = 2048/' "$SETTINGS"
echo "run" > "$USERDIR/logs/spatialhud_scenario.txt"
rm -f "$LOG"
date +%s > "$REPO/tools/.last_test_started"
echo "launching $STARMAP_DIR/StarMap.exe"
( cd "$STARMAP_DIR" && ./StarMap.exe >/dev/null 2>&1 & )
for _ in 1 2 3 4 5 6 7 8 9 10; do
    MYPID="$(tasklist //FI "IMAGENAME eq StarMap.exe" //FO CSV //NH 2>/dev/null | grep -i '^"StarMap.exe"' | head -1 | cut -d, -f2 | tr -d '"')"
    [[ -n "$MYPID" ]] && break
    sleep 1
done
echo "started as process ${MYPID:-unknown}"

start=$(date +%s)
verdict=TIMEOUT
while (( $(date +%s) - start < TIMEOUT )); do
    sleep 3
    [[ -f "$LOG" ]] || continue
    # The mod's log is there, so the game has read its settings and manifest: the owner's own go back at once.
    restore_settings
    restore_manifest
    if grep -q "SCENARIO END" "$LOG"; then
        grep -q "SCENARIO PASS" "$LOG" && ! grep -q "SCENARIO FAIL" "$LOG" && verdict=PASS || verdict=FAIL
        break
    fi
    if [[ -n "$MYPID" ]] && ! tasklist //FI "PID eq $MYPID" //NH 2>/dev/null | grep -q "$MYPID"; then
        echo "the game has gone (a crash, or closed by hand)" >&2
        verdict=FAIL
        break
    fi
done
cat "$LOG" 2>/dev/null || echo "(no mod log at $LOG)"
echo "VERDICT $verdict"
[[ "$verdict" == PASS ]]
