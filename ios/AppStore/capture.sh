#!/usr/bin/env bash
# Captures raw App Store material for ONE language on a simulator:
#   out/<lang>/raw/*.png            screenshots (1320x2868 framebuffer)
#   out/<lang>/raw/preview-take.mov simulator screen recording of the preview storyline
#   out/<lang>/raw/*.marker         epoch timestamps of the storyline scenes
# Usage: ./capture.sh --lang en [--device "iPhone 18 Pro Max"] [--setup] [--no-build] [--only shots|video] [--keep-booted]
#   --setup   once per fresh simulator: put the real Kanjo widgets on Home Screen page 1
set -euo pipefail
cd "$(dirname "$0")"
HERE=$PWD
ROOT=$(cd ../.. && pwd)

LANG_CODE=en DEVICE="iPhone 18 Pro Max" SETUP=0 BUILD=1 ONLY=all KEEP=0
while [[ $# -gt 0 ]]; do
  case $1 in
    --lang) LANG_CODE=$2; shift 2;;
    --device) DEVICE=$2; shift 2;;
    --setup) SETUP=1; shift;;
    --no-build) BUILD=0; shift;;
    --only) ONLY=$2; shift 2;;
    --keep-booted) KEEP=1; shift;;
    *) echo "unknown option $1" >&2; exit 2;;
  esac
done

DD=${DERIVED_DATA:-$HERE/out/.derived}          # override with DERIVED_DATA=/some/scratch/dir
OUT=$HERE/out/$LANG_CODE/raw
mkdir -p "$OUT" "$DD"

copy_field() { python3 -I -c "import json,sys; print(json.load(open('copy.json'))['languages'][sys.argv[1]][sys.argv[2]])" "$LANG_CODE" "$1"; }
MENU_NAME=$(copy_field menuName)
LOCALE=$(copy_field locale)
UDID=$(xcrun simctl list devices available | grep -F "$DEVICE (" | head -1 | sed -E 's/.*\(([0-9A-F-]{36})\).*/\1/')
[[ -n $UDID ]] || { echo "no existing simulator named '$DEVICE' (this script never creates simulators)" >&2; exit 1; }
echo "==> $DEVICE $UDID, language $LANG_CODE ($MENU_NAME)"

# Never overlap with another big build/test (disk I/O froze this machine once).
wait_idle() {
  for _ in $(seq 1 120); do
    if pgrep -x xcodebuild >/dev/null || pgrep -x swift-build >/dev/null; then echo "   waiting: another xcodebuild is running"; sleep 15; else return 0; fi
  done
  echo "another build kept running; giving up" >&2; exit 1
}

ORIG_LANG= ORIG_LOCALE=
cleanup() {
  if [[ -n $ORIG_LANG ]]; then   # put the simulator's system language back (effective from its next boot)
    xcrun simctl spawn "$UDID" defaults write -g AppleLanguages -array "$ORIG_LANG" 2>/dev/null || true
    xcrun simctl spawn "$UDID" defaults write -g AppleLocale -string "$ORIG_LOCALE" 2>/dev/null || true
    KEEP=0   # it is still running in the capture language, so it has to shut down even with --keep-booted
  fi
  xcrun simctl status_bar "$UDID" clear 2>/dev/null || true
  xcrun simctl --set testing delete all >/dev/null 2>&1 || true
  [[ $KEEP == 1 ]] || xcrun simctl shutdown "$UDID" 2>/dev/null || true
}
trap cleanup EXIT

xcrun simctl boot "$UDID" 2>/dev/null || true
xcrun simctl bootstatus "$UDID" -b >/dev/null
# Home Screen labels and system-formatted dates follow the simulator's system language, so match it (needs a reboot).
cur_lang=$(xcrun simctl spawn "$UDID" defaults read -g AppleLanguages | grep -oE '[A-Za-z]{2,}(-[A-Za-z0-9]+)*' | head -1)
if [[ $cur_lang != "$LANG_CODE" && $cur_lang != "$LANG_CODE"-* ]]; then
  ORIG_LOCALE=$(xcrun simctl spawn "$UDID" defaults read -g AppleLocale 2>/dev/null || echo en_US)
  ORIG_LANG=$cur_lang
  echo "==> system language $cur_lang -> $LANG_CODE (restored afterwards)"
  xcrun simctl spawn "$UDID" defaults write -g AppleLanguages -array "$LANG_CODE"
  xcrun simctl spawn "$UDID" defaults write -g AppleLocale -string "$LOCALE"
  xcrun simctl shutdown "$UDID"
  xcrun simctl boot "$UDID"
  xcrun simctl bootstatus "$UDID" -b >/dev/null
  sleep 5
fi
xcrun simctl status_bar "$UDID" override --time 9:41 --batteryState charged --batteryLevel 100 --wifiBars 3 --cellularBars 4 --operatorName ""

if [[ $BUILD == 1 ]]; then
  wait_idle
  # NOT unsigned: widgets need the app-group entitlement, otherwise Home Screen widgets stay empty placeholders.
  xcodebuild -project "$ROOT/ios/Kanjo.xcodeproj" -scheme Kanjo -configuration Debug \
    -destination "platform=iOS Simulator,id=$UDID" -derivedDataPath "$DD/app" build > "$DD/app-build.log" 2>&1 \
    || { tail -30 "$DD/app-build.log"; exit 1; }
fi
(cd capture && xcodegen generate >/dev/null)
# Install a copy whose bundled sample data is dated today (live quota windows); the repo's sample stays untouched.
APP=$DD/install/Kanjo.app
rm -rf "$DD/install"; mkdir -p "$DD/install"
cp -R "$DD/app/Build/Products/Debug-iphonesimulator/Kanjo.app" "$APP"
for json in "$APP/sample-snapshot.json" "$APP"/PlugIns/*.appex/sample-snapshot.json; do
  python3 -I tools/shift_sample.py "$json"
done
for bundle in "$APP"/PlugIns/*.appex "$APP"; do
  codesign --force --sign - --preserve-metadata=identifier,entitlements,flags "$bundle"
done
xcrun simctl install "$UDID" "$APP"

run_test() {  # $1 = test method
  wait_idle
  TEST_RUNNER_KANJO_CAPTURE_OUT="$OUT" TEST_RUNNER_KANJO_LANG="$LANG_CODE" TEST_RUNNER_KANJO_LANG_NAME="$MENU_NAME" \
  xcodebuild test -project capture/KanjoCapture.xcodeproj -scheme KanjoCapture \
    -destination "platform=iOS Simulator,id=$UDID" -derivedDataPath "$DD/capture" \
    -parallel-testing-enabled NO -only-testing:"KanjoCaptureUITests/CaptureTests/$1" > "$DD/$1.log" 2>&1 \
    || { grep -E "error:|failed" "$DD/$1.log" | head; echo "test $1 failed, see $DD/$1.log" >&2; return 1; }
}

if [[ $SETUP == 1 ]]; then run_test testSetupHomeScreen; fi

if [[ $ONLY == all || $ONLY == shots ]]; then
  echo "==> screenshots"; run_test testScreenshots
fi

if [[ $ONLY == all || $ONLY == video ]]; then
  echo "==> preview take"
  rm -f "$OUT/preview-take.mov" "$OUT"/*.marker
  REC_LOG=$DD/record.log; : > "$REC_LOG"
  xcrun simctl io "$UDID" recordVideo --codec h264 --force "$OUT/preview-take.mov" > "$REC_LOG" 2>&1 &
  REC_PID=$!
  for _ in $(seq 1 200); do grep -q "Recording started" "$REC_LOG" && break; sleep 0.05; done
  set +e; run_test testPreviewTake; RC=$?; set -e
  sleep 1
  kill -INT $REC_PID 2>/dev/null || true; wait $REC_PID 2>/dev/null || true
  [[ $RC == 0 ]] || exit $RC
fi
echo "==> raw material in $OUT"
