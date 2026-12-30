#!/usr/bin/env python3
"""Turns the raw simulator material from capture.sh into App Store ready files.

  python3 compose.py --lang en            # screenshots + preview video
  python3 compose.py --lang zh-Hans --only shots

Outputs (all git-ignored):
  out/<lang>/screenshots/6.9-inch_1320x2868/NN-<id>.png     primary set (6.9" display)
  out/<lang>/screenshots/6.3-inch_1206x2622/NN-<id>.png     optional down-scaled copies
  out/<lang>/screenshots/6.7-inch_1290x2796/NN-<id>.png
  out/<lang>/preview/6.9-inch_886x1920/kanjo-preview-<lang>.mp4
  out/<lang>/contact-sheet-screenshots.png, contact-sheet-preview.png, preview-report.txt
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

from PIL import Image

HERE = Path(__file__).resolve().parent
COPY = json.loads((HERE / "copy.json").read_text(encoding="utf-8"))

SHOT_SIZES = {"6.9-inch_1320x2868": (1320, 2868), "6.3-inch_1206x2622": (1206, 2622), "6.7-inch_1290x2796": (1290, 2796)}
PREVIEW_SIZE = (886, 1920)
TARGET_MAX = 27.0   # seconds; App Store limit is 30
CAPTION_WINDOWS = [  # (caption key, (marker, offset s), (marker, offset s)); markers sit before each action, XCUITest adds ~1 s lead
    ("overview", ("start", 0.3), ("map", 0.3)),
    ("projects", ("map", 0.9), ("recap", -0.9)),
    ("recap", ("recap", -0.7), ("quotas", 0.1)),
    ("quotas", ("quotas", 1.5), ("order", 0.8)),
    ("order", ("order", 1.5), ("widgets", 0.4)),
    ("widgets", ("widgets", 0.9), ("end", -0.3)),
]


def run(cmd, **kw):
    print("  $", " ".join(str(c) for c in cmd)[:200])
    return subprocess.run([str(c) for c in cmd], check=True, **kw)


def composer():
    """Compiles tools/compose.swift (AppKit text/shape renderer) once; needs only the Xcode toolchain."""
    binary = HERE / "out" / ".bin" / "compose"
    src = HERE / "tools" / "compose.swift"
    if not binary.exists() or binary.stat().st_mtime < src.stat().st_mtime:
        binary.parent.mkdir(parents=True, exist_ok=True)
        run(["swiftc", "-O", src, "-o", binary])
    return binary


def render(jobs):
    spec = HERE / "out" / ".bin" / "spec.json"
    spec.parent.mkdir(parents=True, exist_ok=True)
    spec.write_text(json.dumps({"accent": COPY["accent"], "jobs": jobs}, ensure_ascii=False), encoding="utf-8")
    run([composer(), spec])


def make_screenshots(lang, out):
    texts = COPY["languages"][lang]["shots"]
    shots = COPY["shots"]
    raw = out / "raw"
    primary = out / "screenshots" / "6.9-inch_1320x2868"
    primary.mkdir(parents=True, exist_ok=True)
    jobs, files = [], []
    for i, (shot, t) in enumerate(zip(shots, texts), start=1):
        src = raw / f"{shot['raw']}.png"
        if not src.exists():
            sys.exit(f"missing raw screenshot {src} (run capture.sh --lang {lang})")
        name = f"{i:02d}-{shot['id']}.png"
        files.append(name)
        job = {"type": "shot", "out": str(primary / name), "raw": str(src), "line1": t[0], "line2": t[1], "sub": t[2],
               "tone": shot["tone"]}
        if shot.get("pro"):
            job["note"] = COPY["languages"][lang]["proNote"]
        jobs.append(job)
    render(jobs)
    # Re-save without alpha (App Store Connect rejects alpha channels) and derive the optional sizes.
    for name in files:
        im = Image.open(primary / name).convert("RGB")
        assert im.size == (1320, 2868), im.size
        im.save(primary / name, optimize=True)
        for folder, size in SHOT_SIZES.items():
            if folder.startswith("6.9"):
                continue
            d = out / "screenshots" / folder
            d.mkdir(parents=True, exist_ok=True)
            im.resize(size, Image.LANCZOS).save(d / name, optimize=True)
    # contact sheet
    ims = [Image.open(primary / n).resize((330, 717)) for n in files]
    sheet = Image.new("RGB", (len(ims) * 340, 717), "white")
    for i, im in enumerate(ims):
        sheet.paste(im, (i * 340, 0))
    sheet.save(out / "contact-sheet-screenshots.png")
    print(f"screenshots: {len(files)} x {primary}")


def ffprobe_json(path):
    r = subprocess.run(["ffprobe", "-v", "error", "-show_format", "-show_streams", "-of", "json", str(path)],
                       check=True, capture_output=True, text=True)
    return json.loads(r.stdout)


def sync_flashes(take):
    """Video times at which the two dark-mode flashes (sync points around the take) begin."""
    w, h = 66, 143
    proc = subprocess.Popen(["ffmpeg", "-v", "error", "-i", str(take), "-vf", f"fps=30,scale={w}:{h},format=gray",
                             "-f", "rawvideo", "-"], stdout=subprocess.PIPE)
    luma = []
    while True:
        buf = proc.stdout.read(w * h)
        if len(buf) < w * h:
            break
        area = buf[12 * w:78 * w]           # upper half below the status bar: cards or widgets, white in light mode
        luma.append(sum(area) / len(area))
    proc.wait()
    # A flash is half a second or more below 120 that gets really dark (< 85) at some point: the Home Screen
    # repaints wallpaper and widgets in steps, so it can hover around 100 for a while. Its time is the first frame < 120.
    runs, start = [], None
    for i, v in enumerate(luma + [255.0]):
        if v < 120 and start is None:
            start = i
        elif v >= 120 and start is not None:
            dark = [k for k in range(start, i) if luma[k] < 85]
            if i - start >= 15 and dark:
                runs.append(start / 30)
            start = None
    if len(runs) != 2:
        sys.exit(f"expected 2 dark-mode sync flashes in {take}, found them at {runs}; re-run capture.sh --only video")
    return runs


def make_preview(lang, out, max_mb=None):
    raw = out / "raw"
    take = raw / "preview-take.mov"
    if not take.exists():
        sys.exit(f"missing {take} (run capture.sh --lang {lang})")
    wall = {p.stem: float(p.read_text()) for p in raw.glob("*.marker")}
    e1, e2 = wall["sync-start"], wall["sync-end"]
    v1, v2 = sync_flashes(take)
    rate = (v2 - v1) / (e2 - e1)
    print(f"sync: video {v1:.2f}s..{v2:.2f}s for {e2 - e1:.2f}s wall clock (rate {rate:.3f})")
    if not 0.7 <= rate <= 1.15:
        sys.exit("recording clock and wall clock disagree too much; re-run capture.sh --only video")
    marks = {k: v1 + (t - e1) * rate for k, t in wall.items()}   # in video time
    for need in ("start", "map", "recap", "quotas", "order", "widgets", "end"):
        if need not in marks:
            sys.exit(f"marker '{need}' missing in {raw}")
    marks["end"] -= 0.5   # stay clear of the closing flash: the Home Screen starts darkening before it is detected
    t0 = marks["start"]
    src_dur = marks["end"] - t0
    # XCUITest adds idle time per interaction; speed the take up a little if it is too long (max 1.3x, never slower).
    speed = max(1.0, src_dur / TARGET_MAX)
    dur = src_dur / speed                                   # output duration
    rel = {k: (v - t0) / speed for k, v in marks.items()}   # marker times on the output timeline
    print(f"take {src_dur:.2f}s, speed {speed:.2f}x -> preview {dur:.2f}s", {k: round(v, 2) for k, v in rel.items()})
    if speed > 1.3 or not 15 <= dur <= 30:
        sys.exit("cannot land in 15-30 s; adjust the choreography in capture/UITests/CaptureTests.swift")

    caps = COPY["languages"][lang]["captions"]
    cdir = out / "preview" / ".captions"
    cdir.mkdir(parents=True, exist_ok=True)
    windows, jobs = [], []
    for key, (m0, o0), (m1, o1) in CAPTION_WINDOWS:
        a, b = rel[m0] + o0, rel[m1] + o1
        png = cdir / f"{key}.png"
        job = {"type": "caption", "out": str(png), "text": caps[key], "width": PREVIEW_SIZE[0], "height": PREVIEW_SIZE[1]}
        if key in COPY["proCaptions"]:
            job["note"] = COPY["languages"][lang]["proNote"]
        jobs.append(job)
        windows.append((png, max(a, 0.0), min(b, dur)))
    render(jobs)

    pdir = out / "preview" / "6.9-inch_886x1920"
    pdir.mkdir(parents=True, exist_ok=True)
    dest = pdir / f"kanjo-preview-{lang}.mp4"
    cmd = ["ffmpeg", "-y", "-hide_banner", "-loglevel", "error", "-i", take]
    for png, a, b in windows:
        cmd += ["-loop", "1", "-framerate", "30", "-t", f"{dur:.3f}", "-i", png]
    cmd += ["-f", "lavfi", "-t", f"{dur:.3f}", "-i", "anullsrc=channel_layout=stereo:sample_rate=48000"]
    # simctl recordings are variable frame rate (no frames while the screen is static): make them CFR *before*
    # trimming and overlaying, otherwise a static opening is filled with a later frame, caption alpha included.
    fc = [f"[0:v]fps=30,tpad=stop_mode=clone:stop_duration=15,trim=start={t0:.3f}:duration={src_dur:.3f},"
          f"setpts=(PTS-STARTPTS)/{speed:.4f},fps=30,scale={PREVIEW_SIZE[0]}:{PREVIEW_SIZE[1]}:flags=lanczos,setsar=1,format=yuv420p[v0]"]
    last = "v0"
    for i, (png, a, b) in enumerate(windows, start=1):
        fc.append(f"[{i}:v]format=rgba,fade=t=in:st={a:.2f}:d=0.35:alpha=1,fade=t=out:st={b - 0.35:.2f}:d=0.35:alpha=1[c{i}]")
        fc.append(f"[{last}][c{i}]overlay=0:0:eof_action=pass:format=auto[v{i}]")
        last = f"v{i}"
    fc.append(f"[{last}]format=yuv420p[vout]")
    n_audio = len(windows) + 1
    video = ["-filter_complex", ";".join(fc), "-map", "[vout]",
             "-c:v", "libx264", "-profile:v", "high", "-level:v", "4.0", "-pix_fmt", "yuv420p", "-r", "30", "-fps_mode", "cfr"]
    audio = ["-map", f"{n_audio}:a", "-c:a", "aac_at", "-aac_at_mode", "cbr", "-b:a", "256k", "-ar", "48000", "-ac", "2"]
    tail = ["-t", f"{dur:.3f}", "-movflags", "+faststart", dest]
    if max_mb is None:
        run(cmd + video + ["-b:v", "11M", "-minrate", "11M", "-maxrate", "11M", "-bufsize", "22M",
                           "-x264-params", "nal-hrd=cbr:force-cfr=1"] + audio + tail)
    else:
        # Two passes at the average bitrate that fits the cap (1 MB = 1e6 bytes, 4% left for muxing and rate error).
        kbps = int((max_mb * 1e6 * 0.96 * 8 / dur - 256e3) / 1e3)
        rate = ["-preset", "slow", "-b:v", f"{kbps}k", "-maxrate", f"{kbps * 3}k", "-bufsize", f"{kbps * 4}k",
                "-passlogfile", pdir / ".x264"]
        run(cmd + video + rate + ["-pass", "1", "-map", f"{n_audio}:a", "-c:a", "pcm_s16le", "-t", f"{dur:.3f}", "-f", "null", "-"])
        run(cmd + video + rate + ["-pass", "2"] + audio + tail)
        for log in pdir.glob(".x264*"):
            log.unlink()
        if dest.stat().st_size >= max_mb * 1e6:
            sys.exit(f"{dest} is {dest.stat().st_size / 1e6:.2f} MB, over the {max_mb} MB cap")

    info = ffprobe_json(dest)
    v = next(s for s in info["streams"] if s["codec_type"] == "video")
    a = next(s for s in info["streams"] if s["codec_type"] == "audio")
    fmt = info["format"]
    report = [
        f"file: {dest}",
        f"container: {fmt['format_name']}  size: {int(fmt['size']) / 1e6:.2f} MB (limit {max_mb or 500} MB)",
        f"duration: {float(fmt['duration']):.2f} s (15-30 s)",
        f"video: {v['codec_name']} {v.get('profile')} level {int(v.get('level', 0)) / 10} {v['pix_fmt']} {v['width']}x{v['height']} "
        f"fps {v['avg_frame_rate']} (r_frame_rate {v['r_frame_rate']}) bitrate {int(v.get('bit_rate', 0)) / 1e6:.2f} Mbps",
        f"audio: {a['codec_name']} {a.get('profile')} {a['channels']} ch {a['sample_rate']} Hz {int(a.get('bit_rate', 0)) / 1e3:.0f} kbps",
    ]
    (out / "preview-report.txt").write_text("\n".join(report) + "\n")
    print("\n".join(report))

    # contact sheet: 8 evenly spaced frames
    frames = []
    for k in range(8):
        t = (k + 0.5) * float(fmt["duration"]) / 8
        fp = out / "preview" / f".frame{k}.png"
        run(["ffmpeg", "-y", "-hide_banner", "-loglevel", "error", "-ss", f"{t:.2f}", "-i", dest, "-frames:v", "1", fp])
        frames.append(Image.open(fp).resize((300, 650)))
        fp.unlink()
    sheet = Image.new("RGB", (8 * 308, 650), "white")
    for i, im in enumerate(frames):
        sheet.paste(im, (i * 308, 0))
    sheet.save(out / "contact-sheet-preview.png")


def export(lang, out, dest):
    """Copies the upload set (primary screenshots, plus preview.mp4 when it was rendered) into <dest>/<lang>/."""
    d = Path(dest).expanduser() / lang
    d.mkdir(parents=True, exist_ok=True)
    for i, shot in enumerate(COPY["shots"], start=1):
        name = f"{i:02d}-{shot['id']}.png"
        shutil.copy2(out / "screenshots" / "6.9-inch_1320x2868" / name, d / name)
    preview = out / "preview" / "6.9-inch_886x1920" / f"kanjo-preview-{lang}.mp4"
    if preview.exists():
        shutil.copy2(preview, d / "preview.mp4")
    print(f"exported to {d}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--lang", default="en")
    ap.add_argument("--only", choices=["shots", "video", "all"], default="all")
    ap.add_argument("--max-mb", type=float, help="keep the preview under this many MB (two-pass, lower bitrate)")
    ap.add_argument("--export", metavar="DIR", help="also copy the upload set to DIR/<lang>/")
    args = ap.parse_args()
    if args.lang not in COPY["languages"]:
        sys.exit(f"no copy for {args.lang} in copy.json")
    out = HERE / "out" / args.lang
    if args.only in ("all", "shots"):
        make_screenshots(args.lang, out)
    if args.only in ("all", "video"):
        make_preview(args.lang, out, args.max_mb)
    if args.export:
        export(args.lang, out, args.export)


if __name__ == "__main__":
    main()
