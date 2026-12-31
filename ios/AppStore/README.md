# Kanjo for iPhone: App Store media

Repeatable pipeline for the App Store **App Preview video** and **marketing screenshots**, one run per language.
Everything generated lands in `out/<lang>/` and is git-ignored. Only scripts, copy and this README are committed.
Nothing here uploads to App Store Connect; that is done by hand.

## Verified Apple specs (read 2026-12-15)

Taken from the live App Store Connect help pages (they show no revision date, only "Copyright 2026 Apple Inc."), plus Apple's
preview content guidance. Re-check before a submission, Apple changes these pages.

Sources
- App previews: <https://developer.apple.com/help/app-store-connect/reference/app-information/app-preview-specifications/>
- Screenshots: <https://developer.apple.com/help/app-store-connect/reference/app-information/screenshot-specifications/>
- Preview content rules: <https://developer.apple.com/app-store/app-previews/>
- Product page overview: <https://developer.apple.com/app-store/product-page/>

### App Preview (iPhone)

| Item | Spec |
|---|---|
| Count | up to 3 per device size and localization, optional |
| Length | **15 to 30 seconds** |
| File size | max 500 MB |
| Resolution (portrait) | **886 x 1920** for every Dynamic Island / Face ID iPhone class (large and medium) and iPhone Duo. Landscape 1920 x 886. Home Button iPhones: 1080 x 1920 (5.5" and 4"), 750 x 1334 (4.7"). "Device resolution is for reference only, use the accepted resolution." |
| Which sizes can be derived | One 886 x 1920 preview serves all Dynamic Island / Face ID iPhones (a class that is missing is scaled from the neighbouring class). The iPhone 18 Pro Max (6.9") is the "Dynamic Island (large)" class. |
| Containers | H.264: `.mov`, `.m4v`, `.mp4`. ProRes 422 (HQ only): `.mov` |
| H.264 | progressive, up to High Profile level 4.0, target bit rate 10 to 12 Mbps |
| Frame rate | max **30 fps** (the page does not mention VFR, we ship constant 30) |
| Audio | stereo AAC 256 kbps, 44.1 or 48 kHz (one 2 channel track or two mono tracks). The page does **not** say audio is mandatory; we ship a silent stereo AAC track to be safe |
| Poster frame | default is the 5 s frame, settable in App Store Connect; changing it on an approved preview needs a new version |
| Processing | can take up to 24 h after upload |

Content rules (app-previews page): show only content inside the app, no people or fingers or over-the-shoulder shots of
a device; appropriate for all ages; only content you hold the rights to; transitions must not imply functionality the app
lacks; native UI resolution, no zooming; previews autoplay muted so captions may add context, keep them legible and on
screen long enough; no seasonal or dated references, no prices; disclose if features need an in-app purchase,
subscription or login. Metadata must be accurate (App Review Guidelines, `#accurate-metadata`).
The pages list no explicit rule about device frames; we simply use no frame.

### Screenshots (iPhone)

| Display class | Accepted portrait sizes |
|---|---|
| Dynamic Island (large), 6.9" class (iPhone 18/17/16 Pro Max, Air, Plus ...) | **1320 x 2868**, 1290 x 2796, 1260 x 2736 |
| Dynamic Island (medium), 6.3" class (Pro, base models) | 1206 x 2622, 1179 x 2556 |
| Face ID (large), 6.5" class | 1284 x 2778, 1242 x 2688 |

- Count: 1 to **10** per device size; formats `.png`, `.jpg`, `.jpeg`; **no alpha channel or transparency**.
- Required: at least one iPhone screenshot set for Dynamic Island (medium) *or* a larger class that scales down to it. If the UI
  is the same across sizes you may upload only the highest resolution, App Store Connect scales it down. We deliver
  1320 x 2868 as the primary set and also pre-scaled 1206 x 2622 and 1290 x 2796 copies.
- The first one to three screenshots appear in search results when there is no preview, so slot 1 carries the main message.
  Screenshots must show the app in use (Guideline 2.3.3).
- iPhone Duo screenshot sizes (1398 x 2034 outer, 2007 x 2853 inner) become required from April 2027 for apps built with the
  iOS 27.1 SDK or later; not produced here.

## What is produced

```
out/<lang>/raw/                      simulator framebuffer screenshots, preview take (.mov), scene and sync markers
out/<lang>/screenshots/6.9-inch_1320x2868/01-overview.png ... 06-agents.png   <- upload these (primary)
out/<lang>/screenshots/6.3-inch_1206x2622/                                   optional scaled copies
out/<lang>/screenshots/6.7-inch_1290x2796/                                   optional scaled copies
out/<lang>/preview/6.9-inch_886x1920/kanjo-preview-<lang>.mp4                <- upload this
out/<lang>/preview-report.txt        ffprobe facts of the exported preview
out/<lang>/contact-sheet-*.png       quick visual check
```

Screenshot order: 1 Overview (where did the AI money go), 2 Quotas, 3 widgets on the Home Screen, 4 Subscriptions,
5 yearly recap, 6 Agents. The background uses the app's own colours (`tone` in `copy.json`). Preview storyline (about 25 s): Overview, project detail, Quotas tab (scrolling), Widget order
sheet dragging a subscription to slot 1, Home Screen widgets following the new order. Captions are lower-third pills.

## How it works

1. `capture.sh` builds the iOS app (Debug, **signed**, simulator), installs it on the existing **iPhone 18 Pro Max**
   simulator, sets a clean status bar (9:41, full battery/signal) and runs XCUITests from `capture/` that drive the app
   by bundle id with the bundled sample data (`-useSampleSnapshot`). The language is switched through the app's own
   globe menu (same preference a user changes), and for the duration of the run the simulator's system language is set
   to match, so Home Screen labels are localized too (one reboot, restored afterwards). Screenshots come from
   `XCUIScreen` (native 1320 x 2868), the video from `xcrun simctl io recordVideo`. The test writes a timestamp before
   each scene and flashes dark mode once before and once after the take; `compose.py` finds the two flashes in the
   recording and uses them to place the trim points and captions.
2. `compose.py` renders the marketing images and caption overlays through `tools/compose.swift` (AppKit/CoreText,
   so CJK and Devanagari shape correctly with system fonts), strips alpha, derives the optional sizes, and encodes
   the preview with ffmpeg: H.264 High@4.0, yuv420p, 886 x 1920, constant 30 fps, about 11 Mbps CBR, silent AAC stereo
   48 kHz 256 kbps, `+faststart`.
3. A take is about 30 s of wall clock (XCUITest adds idle time to every interaction); `compose.py` speeds it up
   uniformly, about 1.1x, to a 27 s preview. With `--max-mb N` the preview is encoded in two passes to stay under N MB
   (about 2.4 Mbps for 9.5 MB), which is below Apple's 10 to 12 Mbps *target* bit rate; leave the option out for that.
4. The app now moves the sample's dates itself every time it loads them, and the reset times that show up in screenshots
   come from `ios/Shared/SampleSnapshotShifter.swift`. `capture.sh` still installs a copy of the built app whose
   `sample-snapshot.json` is moved to today by `tools/shift_sample.py`; the repo and the shipped app are untouched.
5. The status bar override, test clones and simulator are cleaned up / shut down at the end of `capture.sh`.

Requirements: Xcode (with `swiftc`, `xcodebuild`), `xcodegen`, `ffmpeg`/`ffprobe`, Python 3 with Pillow. No global installs.

## Run it for a language

```bash
cd ios/AppStore
# once per fresh simulator: puts the real Kanjo widgets on Home Screen page 1 (needed for screenshot 3 and the preview ending)
./capture.sh --lang en --setup
python3 compose.py --lang en

# further languages: the simulator already has the widgets
./capture.sh --lang zh-Hans && python3 compose.py --lang zh-Hans
```

To produce the upload set (6 screenshots at 1320 x 2868, and `preview.mp4` if it was rendered) in a folder outside the worktree:

```bash
python3 compose.py --lang en --max-mb 9.5 --export ~/Documents/Kanjo-AppStore-media/<version>
```

Capture options: `--only shots|video`, `--no-build` (reuse the last build), `--device "iPhone 18 Pro Max"`,
`--keep-booted`, `DERIVED_DATA=/some/dir` to keep build products elsewhere (default `out/.derived`).
The script waits while another `xcodebuild` is running (parallel builds froze the machine once). It never creates
a simulator. If you run `xcodebuild test` yourself add `-parallel-testing-enabled NO` and afterwards
`xcrun simctl --set testing delete all`.

## Adding / updating a language

1. The language must exist in the app (`AppLanguage` in `ui/Sources/KanjoCore/SettingsKeys.swift`, strings in
   `ui/Sources/KanjoCore/Resources/<lang>.lproj`).
2. `copy.json` has an entry per language: `menuName` must equal the label of that language in the app's globe menu
   (the test taps that menu item), `shots` has `[line 1 (ink), line 2 (tone colour), subtitle]` for the six screenshots, and
   `captions` has the six preview captions, and `locale` is the simulator locale used while capturing. All seven
   languages have been rendered; none of the copy has been reviewed by a native speaker.
3. `./capture.sh --lang <code> && python3 compose.py --lang <code>`, then check `out/<lang>/contact-sheet-*.png`.

## Kanjo Pro

Widgets and the Widget order sheet need the Kanjo Pro in-app purchase. The tests pass `-unlockPro` (Debug builds only),
and Apple requires disclosing paid features: each language's `proNote` in `copy.json` is printed on the shots marked
`"pro": true` and under the captions listed in `proCaptions`.

## Gotchas learned while building this

- `simctl io recordVideo` timestamps are not wall clock: nothing is written while the screen is static and long idle
  stretches get compressed (we lost 10 s to an xcodebuild startup). Never time anything from the recording's start;
  that is what the two dark-mode sync flashes are for. Also convert to constant frame rate *before* trimming or
  overlaying, or a static opening gets filled with a later frame.
- Unsigned simulator builds (`CODE_SIGNING_ALLOWED=NO`) lose the app-group entitlement: Home Screen widgets then render
  only grey placeholders. Build signed (the script does).
- Widget order and language are persisted in the simulator; `testScreenshots` and `testPreviewTake` reset the order first.
- `-startTabOverview` and friends only pick the tab at launch; the tests switch tabs through the segmented control.
- The Overview is scrolled by the tests to show the project map together with the total; the tab bar is hidden while
  scrolled, so tests scroll back before switching tabs.
- Sample mode shows a "Sample data" banner and "Sample" tags in widgets. That is honest for demo data; hide nothing.
- The simulator's Home Screen shows stock Apple apps next to the widgets. Remove other installed apps' icons from page 1 if a
  different simulator has extra ones.
- Never record or screenshot the "Apple Account Verification" system dialog. If it appears, dismiss it with Not Now and rerun.
