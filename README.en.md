<p align="center">
  <a href="https://shima.miruku.tech/"><img src="docs/images/shima/tide.svg" width="100%" alt="Shima 島 · Dynamic Island for Windows. Beside an island cathedral, a music capsule folds into a rose window and opens into a clock." /></a>
</p>

<p align="center">
  <strong>Shima · Dynamic Island for Windows</strong><br/>
  Lyrics, battery levels and AI quotas at a glance.
</p>

<p align="center">
  <a href="https://github.com/Miruku-H/Shima/releases/download/v2.0.1/Shima-Setup.exe"><strong>Installer</strong></a> · <a href="https://github.com/Miruku-H/Shima/releases/download/v2.0.1/Shima.exe">Portable</a> · <a href="https://shima.miruku.tech/">Demo</a> · <a href="README.md">中文</a>
  <br/>
  <sub><a href="https://github.com/Miruku-H/Shima/releases/tag/v2.0.1">v2.0.1</a> · Windows 10 / 11 x64 · <a href="LICENSE">MIT</a></sub>
</p>

## From lyrics to playback

The current line and its translation sit between the cover art and the spectrum. Click once to skip a track, adjust the volume or switch audio outputs. When you switch to the clock, a small orb keeps time with the music. Click it to get back to the player.

<picture>
  <source media="(max-width: 600px) and (prefers-color-scheme: dark)" srcset="docs/images/shima/music-white.png" />
  <source media="(max-width: 600px)" srcset="docs/images/shima/music-dark.png" />
  <img src="docs/images/shima/readme-hero.png" alt="Shima music player with volume and audio output controls" />
</picture>

**On first launch**, right-click the Shima tray icon and turn on **Settings → Music & Lyrics → Show live lyrics**. Lyrics and weather are off by default. Bluetooth headphones have their own timing adjustment. If lyrics appear early, move the slider to the right.

<details>
<summary><strong>Music and lyrics</strong></summary>

Shima looks for word timing in AMLL TTML DB first, then tries NetEase Music and LRCLIB. It remembers timing adjustments for individual tracks and calibrates speakers and headphones separately.

During an interlude, the rose window lights up petal by petal. The lit marks pulse inward to the beat, then a sweep of color brings the next line back. [Try all six windows](https://shima.miruku.tech/#rose-showcase)

<p align="center">
  <img src="docs/images/shima/music-dark.png" width="376" alt="Expanded music player, dark island" />
  <img src="docs/images/shima/music-white.png" width="376" alt="Expanded music player, adaptive light island" />
</p>

<p align="center">
  <img src="docs/images/shima/music-lyrics-dark.png" width="376" alt="Compact live bilingual lyrics" />
  <img src="docs/images/shima/music-lyrics-light.png" width="376" alt="Light island with bilingual lyrics and a six-band spectrum" />
</p>

<p align="center">
  <img src="docs/images/shima/music-orb-light.png" width="420" alt="Detached 32x32 background music orb" />
</p>

<p align="center">
  <img src="docs/images/shima/music-interlude-rose.png" width="360" alt="Interlude 12-petal stained-glass rose window" />
  <img src="docs/images/shima/music-interlude-exit.png" width="376" alt="Prismatic unfurl transition from stained-glass interlude back to lyrics" />
</p>

</details>

## While you work

**Check your limits while you code.** Shima shows your 5-hour and 7-day Antigravity quotas, context usage and task progress. For Codex, enable the quota monitor in **Settings → Plugins** to see reset times and an estimate of when you’ll reach your limit.

<details>
<summary><strong>Quotas and context</strong></summary>

Use aliases for multiple Antigravity accounts and expand the card for a context breakdown, an estimate of when the window will fill and a task checklist. The cards show sample data.

<p align="center">
  <img src="docs/images/shima/codex-dark-en.png" width="376" alt="Codex quota card in dark mode" />
  <img src="docs/images/shima/codex-light-en.png" width="376" alt="Codex quota card in light mode" />
</p>

<p align="center">
  <img src="docs/images/shima/agy-quota-dark.png" width="376" alt="Antigravity dual-pool quota card" />
  <img src="docs/images/shima/agy-context-dark.png" width="376" alt="AGY context window and task checklist, dark island" />
</p>

<p align="center">
  <img src="docs/images/shima/agy-context-light.png" width="600" alt="AGY context window and task checklist, light island" />
</p>

</details>

**Carry files between windows.** Drag files onto the island, switch windows, then drag them out. The shelf keeps files for five hours by default. You can also paste from clipboard history.

**Check your AirPods.** Open the lid to see the battery level of each earbud and the case at the top of the screen.

<details>
<summary><strong>Everyday tools</strong></summary>

With supported ear detection, removing an earbud pauses playback. Put it back within 60 seconds to resume. The clock shows seconds, the local date and UTC offset without location access. Separate dots indicate camera, microphone and location activity.

<p align="center">
  <img src="docs/images/shima/airpods-dark.png" width="376" alt="AirPods open-case three-column battery card" />
  <img src="docs/images/shima/clock-expanded-dark.png" width="376" alt="Expanded clock with seconds and UTC time zone" />
</p>

<p align="center">
  <img src="docs/images/shima/clipboard-white.png" width="376" alt="DPAPI-encrypted clipboard history" />
  <img src="docs/images/shima/files-shelf.png" width="376" alt="Temporary file shelf" />
</p>

<p align="center">
  <img src="docs/images/shima/battery-powersaver.png" width="376" alt="Battery and Windows 11 one-click Energy Saver" />
  <img src="docs/images/shima/weather-chart.png" width="376" alt="Weather and rainfall forecast chart" />
</p>

<p align="center">
  <img src="docs/images/shima/privacy-dots.png" width="376" alt="Three-color separate privacy dots" />
  <img src="docs/images/shima/capsule-white-dock.png" width="376" alt="Adaptive white capsule and bottom view toolbar" />
</p>

</details>

**Keep the tools you use.** Right-click the island to open the toolbar. Give plugins their own tiles, group them or pin one on the right. To keep browser tabs within reach, enable Dot mode and select **Click dot only to expand**.

<details>
<summary><strong>Settings and plugins</strong></summary>

Codex Quota, Japanese Ruby, RAM Cleaner, Stand-up Reminder and Quick Notes are all off by default. Preview them in **Settings → Plugins** before enabling them.

<p align="center">
  <img src="docs/images/shima/settings-general-en.png" width="376" alt="Warm-cream Settings center, General tab" />
  <img src="docs/images/shima/settings-music-en.png" width="376" alt="Warm-cream Settings center, Music and Lyrics tab" />
</p>

<p align="center">
  <img src="docs/images/shima/settings-features-en.png" width="376" alt="Features" />
  <img src="docs/images/shima/settings-plugins-en.png" width="376" alt="Plugin settings" />
</p>

<p align="center">
  <img src="docs/images/shima/settings-about-en.png" width="376" alt="Warm-cream Settings center, About and Feedback tab" />
  <img src="docs/images/shima/tray-menu-en.png" width="230" alt="Warm-cream Tray Menu" />
</p>

</details>

<details>
<summary><strong>Motion and appearance</strong></summary>

As the capsule opens, its width leads and its height follows. G3 continuous-curvature corners keep the outline smooth. The island turns light on dark backgrounds and dark on light backgrounds. Rendering stops when idle.

UI screenshots come from the Windows app at 2× resolution with sample data. The cover is a separate illustration.

<p align="center">
  <img src="docs/images/g3-corner-4x.png" width="376" alt="G3 continuous-curvature squircle vs circular arc diagram" />
  <img src="docs/images/morph-expand.png" width="320" alt="Real WPF staggered spring expansion frames" />
</p>

</details>

## Getting started

[Downloads and checksums](https://github.com/Miruku-H/Shima/releases/latest) · Windows 10 version 1809 or later and Windows 11 (x64). For Windows on ARM, build the native ARM64 version from source.

The installer (`Shima-Setup.exe`) adds a Start menu entry and an uninstaller without requiring administrator rights. The portable app (`Shima.exe`) runs as a single file. Both use the same local settings and include the .NET runtime.

- **Click** to expand or collapse a card. To open cards on hover, enable **Hover Auto-Expand**.
- **Right-click the tray icon** to change language, switch themes or temporarily hide the island. Shima steps aside for full-screen games.
- **Press `Ctrl+K` or `Ctrl+F` in Settings** to search in English, Chinese or Pinyin. Global shortcuts start unassigned. Set them in **Features → Shortcuts**.

<details>
<summary><strong>Privacy and network access</strong></summary>

- **Local data.** Shima collects no telemetry. Settings and file shelf records stay on your device. Clipboard history is on by default. Windows DPAPI encrypts saved text for the current user. Shima skips content marked sensitive or excluded from history. You can disable the feature in Settings.
- **Lyrics and weather.** Enable AMLL TTML DB, NetEase Music and LRCLIB individually. Weather, precipitation forecasts and alerts are opt-in under **Features → Weather**.
- **Antigravity.** When Shima detects `~/.gemini/antigravity`, it reads local session databases and synced data in read-only mode. It prefers `shima-quota-sync` and also supports `agy-powertools`. This module makes no network requests, reads no credentials and displays no email addresses. You can turn it off.
- **Plugins.** The Codex companion requires separate consent. It runs with your user permissions and can access files and the network. Quota comes from the local client. Usage and context statistics come from local session logs. DPAPI encrypts note and task text. Shared settings exclude that text and plugin permissions.
- **Updates and feedback.** On startup, Shima anonymously checks an Ed25519-signed update manifest. You can disable this check. Feedback is sent only when you submit it.

</details>

<details>
<summary><strong>Recent releases</strong></summary>

- [2.0.1](https://github.com/Miruku-H/Shima/releases/tag/v2.0.1) adds settings search and click-only Dot mode. It fixes tray menu clipping across displays and plugin toggles in redirected user folders.
- [2.0.0](https://github.com/Miruku-H/Shima/releases/tag/v2.0.0) introduces optional plugins, toolbar groups and offline verification for community plugins.
- [1.5.1](https://github.com/Miruku-H/Shima/releases/tag/v1.5.1) adds an installer, compressed updates, hover expansion, a tray option to hide the island and automatic lyrics timing calibration.

[Full changelog](docs/CHANGELOG.md)

</details>

## Development

[Architecture and performance](docs/DESIGN.md) · [Project history](docs/PLAN.md) · [Plugin starter](https://github.com/Miruku-H/shima-plugin-template) · [Plugin registry](https://github.com/Miruku-H/shima-plugins-registry) · [Contributing](CONTRIBUTING.md)

<details>
<summary><strong>Build from source</strong> · Windows and .NET 10 SDK</summary>

```powershell
dotnet build Shima.slnx -c Release

# Self-test
dotnet run --project tools/WeatherProbe/WeatherProbe.csproj -c Release -- --selftest
dotnet run --project tools/PluginProbe/PluginProbe.csproj -c Release
dotnet run --project tools/AirPodsProbe/AirPodsProbe.csproj -c Release

# Pack a single-file build (x64 default; pass -Arch arm64 for Windows on ARM)
.\tools\pack.ps1

# Build installer Shima-Setup.exe, compressed update Shima.exe.br and checksums from dist\Shima.exe
$iscc = .\tools\get-inno.ps1 -Directory $env:TEMP\shima-inno
.\tools\pack-distribution.ps1 -Iscc $iscc
```

</details>

<details>
<summary><strong>How Shima builds on IslandX</strong></summary>

| Area | Upstream `fttawa/IslandX` | `Miruku-H/Shima` |
|---|---|---|
| Core motion & refresh | G3 corners, staggered springs, base providers | Preserved & upgraded to full-island 120fps+, power-aware suspension, cached layouts, and 120fps zero-alloc spectrum smoothing (~0% idle CPU) |
| Music & lyrics | Basic playback controls | AMLL / NetEase YRC / LRCLIB multi-source word-timed lyrics, WASAPI self-calibration, headphone latency adaptation, volume slider, output switcher & 32×32 background orb |
| Antigravity (AGY) | — | Built-in 5h / 7d dual-pool quota tracker, account aliases, plus zero-plugin native context window, alert pill &amp; task checklist progress (read-only local) |
| Plugins & Codex | — | Card previews, dedicated tiles, quota alerts, local tools and an opt-in catalog |
| AirPods | Basic support | Native BLE 3-part battery, 16 original icons, OS Bluetooth anti-crosstalk gate, in-ear auto-pause & 60s auto-resume, silent startup |
| Appearance & Displays | Static theme | Real-time light/dark adaptation, optical centering, expanded UTC clock, multi-monitor placement, 90% / 100% / 115% scale, warm-cream bilingual Settings & Tray |
| Productivity, Privacy & Updates | Core cards | DPAPI-encrypted clipboard history, file shelf, accountless private feedback, opt-in online features, Ed25519-signed dual-route updates &amp; Windows ARM64 support |

</details>

<p align="center">
  <img src="docs/images/shima/rose.svg" width="390" alt="" />
</p>

### Credits

Shima builds on [fttawa’s IslandX](https://github.com/fttawa/IslandX) (MIT), including its spring engine, G3 corners and base providers. [WinIsland](https://github.com/WinIslandProject/WinIsland) (GPL-3.0) inspired the toolbar’s look and proportions. Shima implements it independently.

Thanks to [@the-snowpear](https://github.com/the-snowpear) for Antigravity context usage, task progress and alerts ([#4](https://github.com/Miruku-H/Shima/pull/4), [#5](https://github.com/Miruku-H/Shima/pull/5)), to [@fttawa](https://github.com/fttawa) for ARM64 builds and update safeguards ([#6](https://github.com/Miruku-H/Shima/pull/6)), and to the [LINUX DO](https://linux.do) community for feedback.

<p align="center">
  <em>画面の上に、静かに浮かぶ小さな島。</em><br/>
  <sub><a href="LICENSE">MIT</a> · © 2026 fttawa (upstream) and Miruku-H (additions and changes)</sub>
</p>
