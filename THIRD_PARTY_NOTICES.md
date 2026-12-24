# Third-Party Notices

Kanjo is MIT licensed (see [LICENSE](LICENSE)). It reuses or ships the third-party material listed below. The packaged CLI, macOS app and Windows app carry this file.

## Tokei

- Project: <https://github.com/cclank/tokei>
- What Kanjo reuses:
  - the price table: `cli/pricing.json` is a copy of Tokei's OpenRouter-derived catalog, and `cli/kanjo/pricing.py` includes Tokei's built-in official API prices (`_DEFAULT_PRICES`) and its family and version-matching rules;
  - parser approaches: the log parsers for workbuddy, workbuddy_ai, grok_bot, qoderwork, qodercli, qodercli_cn, zcode, kimicode, musecode, codebuddy, qoder_ide, hermes, openclaw, devin, mimocode, prime_agent, omp, deepseek_harness and qwenwork are adapted from Tokei, and `cli/kanjo/perf.py` (output speed and TTFT helpers) is ported from Tokei.
- License: Tokei's README declares the MIT License. The upstream repository publishes no LICENSE file and no copyright line, so the copyright line below is a placeholder that Kanjo chose and is not taken from any upstream file. The upstream MIT grant itself is not confirmed by a license file.

Copyright (c) cclank and Tokei contributors

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Other bundled components

| Component | Version | Shipped in | License | Link |
|---|---|---|---|---|
| Python (embeddable package) | 3.12.8 | Windows (`python\`) | PSF License Agreement (Python Software Foundation License Version 2) | <https://github.com/python/cpython/blob/main/LICENSE> |
| tzdata (Python package) | 2025.2 | Windows (`python\Lib\site-packages\tzdata`) | Apache License 2.0 (package). The embedded IANA tz database data: see upstream | <https://github.com/python/tzdata>, <https://www.iana.org/time-zones> |
| zstandard (Python package, bundled once #236 is merged) | 0.26.0 | Windows (`python\Lib\site-packages\zstandard`) | BSD 3-Clause; includes the Zstandard library (BSD) | <https://github.com/indygreg/python-zstandard> |
| Velopack (runtime library) | 1.2.158 | Windows (`Velopack.dll`, updater) | MIT | <https://github.com/velopack/velopack> |
| Avalonia (Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Skia) | 11.3.6 | Windows | MIT. Transitive native dependencies (e.g. SkiaSharp): see upstream | <https://github.com/AvaloniaUI/Avalonia> |
| Inter (via Avalonia.Fonts.Inter) | 11.3.6 package | Windows | SIL Open Font License 1.1 | <https://github.com/rsms/inter> |
| Microsoft.Win32.SystemEvents | 10.0.0 | Windows | See upstream (.NET runtime libraries) | <https://github.com/dotnet/runtime> |
| .NET runtime (self-contained publish) | net10.0 | Windows | See upstream | <https://github.com/dotnet/runtime> |
| Sparkle 2 | 2.10.1 (`Package.resolved`) | macOS app (`Contents/Frameworks/Sparkle.framework`) | MIT. Bundled parts: bsdiff (BSD-style), sais-lite (MIT-style), Portable C Ed25519 (zlib-style), SUSignatureVerifier (BSD-style) | <https://github.com/sparkle-project/Sparkle> |

Notes:

- No third-party icon sets or fonts are bundled beyond Inter. The app icons (`windows/src/Kanjo.App/Assets/`, `ui/Resources/`) and the tray and UI icons drawn in code are Kanjo's own.
- The vpk command-line tool (Velopack packer) and the NuGet build tooling run at build time and are not shipped.
- Licenses marked "see upstream" were not verified from files in this repository or from the project pages fetched for this notice.
