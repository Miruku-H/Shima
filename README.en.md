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

<p align="center"><sub>Select any animation to try the related demo on the website. Illustrations use sample data.</sub></p>

## Music

To see lyrics, turn on **Settings → Music & Lyrics → Show live lyrics**. For furigana, enable **Japanese Ruby** in Plugins.

<p align="center">
  <a href="https://shima.miruku.tech/#music"><img src="docs/images/shima/gallery/en/player.svg" width="400" alt="Music playback and audio output" /></a> &ensp;
  <a href="https://shima.miruku.tech/#music"><img src="docs/images/shima/gallery/en/lyrics.svg" width="400" alt="Bilingual lyrics with timed highlighting" /></a>
</p>

<p align="center">
  <a href="https://shima.miruku.tech/#rose-showcase"><img src="docs/images/shima/gallery/en/rose.svg" width="400" alt="Watch the interlude light up and try six rose windows" /></a> &ensp;
  <a href="https://shima.miruku.tech/#music"><img src="docs/images/shima/gallery/en/orb.svg" width="400" alt="Background music orb beside the clock" /></a>
</p>

<p align="center">
  <a href="https://shima.miruku.tech/#airpods"><img src="docs/images/shima/gallery/en/airpods.svg" width="400" alt="Open the AirPods case to see all three battery levels" /></a> &ensp;
  <a href="https://shima.miruku.tech/#plugins"><img src="docs/images/shima/gallery/en/ruby.svg" width="400" alt="Furigana plugin for Japanese lyrics" /></a>
</p>

## Work

Drag files onto the island to keep them for five hours by default. Enable **Codex Quota** in Plugins to track your limits.

<p align="center">
  <a href="https://shima.miruku.tech/#clipboard"><img src="docs/images/shima/gallery/en/files.svg" width="400" alt="Drag files between windows with the file shelf" /></a> &ensp;
  <a href="https://shima.miruku.tech/#clipboard"><img src="docs/images/shima/gallery/en/clipboard.svg" width="400" alt="Pick a clipboard entry to paste" /></a>
</p>

<p align="center">
  <a href="https://shima.miruku.tech/#plugins"><img src="docs/images/shima/gallery/en/codex.svg" width="400" alt="Codex 5-hour and 7-day limits" /></a> &ensp;
  <a href="https://shima.miruku.tech/#antigravity"><img src="docs/images/shima/gallery/en/agy.svg" width="400" alt="Antigravity quotas and reset times" /></a>
</p>

<p align="center">
  <a href="https://shima.miruku.tech/#antigravity"><img src="docs/images/shima/gallery/en/context.svg" width="400" alt="Context breakdown and task progress" /></a> &ensp;
  <a href="https://shima.miruku.tech/#demo"><img src="docs/images/shima/gallery/en/toolbar.svg" width="400" alt="Right-click the island to switch views" /></a>
</p>

## Everyday tools

Right-click the island to switch views. To see rain forecasts, turn on **Settings → Features → Weather**.

<p align="center">
  <a href="https://shima.miruku.tech/#demo"><img src="docs/images/shima/gallery/en/clock.svg" width="400" alt="Local time with seconds and UTC offset" /></a> &ensp;
  <a href="https://shima.miruku.tech/#system"><img src="docs/images/shima/gallery/en/weather.svg" width="400" alt="Three-hour rain forecast" /></a>
</p>

<p align="center">
  <a href="https://shima.miruku.tech/#system"><img src="docs/images/shima/gallery/en/power.svg" width="400" alt="Battery level and energy saver" /></a> &ensp;
  <a href="https://shima.miruku.tech/#system"><img src="docs/images/shima/gallery/en/privacy.svg" width="400" alt="Camera, microphone and location indicators" /></a>
</p>

<p align="center">
  <a href="https://shima.miruku.tech/#appearance"><img src="docs/images/shima/gallery/en/theme.svg" width="400" alt="Drag the divider to try adaptive contrast" /></a> &ensp;
  <a href="https://shima.miruku.tech/#craft"><img src="docs/images/shima/gallery/en/spring.svg" width="400" alt="Replay the spring animation as the island expands" /></a>
</p>

## Getting started

[Downloads and checksums](https://github.com/Miruku-H/Shima/releases/latest) · Windows 10 1809+ or Windows 11 (x64). The installer and portable app share settings and include .NET. ARM64 builds are available from source.

Click to expand. Right-click the tray icon for settings, then press `Ctrl+K` to search or set shortcuts.

<details>
<summary><strong>Privacy and network access</strong></summary>

- **Local data.** Shima collects no telemetry. Settings and file shelf records stay on your device. Clipboard history is on by default. Windows DPAPI encrypts saved text for the current user. Shima skips content marked sensitive or excluded from history. You can disable the feature in Settings.
- **Lyrics and weather.** Enable AMLL TTML DB, NetEase Music and LRCLIB individually. Weather, precipitation forecasts and alerts are opt-in under **Features → Weather**.
- **Antigravity.** When Shima detects `~/.gemini/antigravity`, it reads local session databases and synced data in read-only mode. It prefers `shima-quota-sync` and also supports `agy-powertools`. This module makes no network requests, reads no credentials and displays no email addresses. You can turn it off.
- **Plugins.** The Codex companion requires separate consent. It runs with your user permissions and can access files and the network. Quota comes from the local client. Usage and context statistics come from local session logs. DPAPI encrypts note and task text. Shared settings exclude that text and plugin permissions.
- **Updates and feedback.** On startup, Shima anonymously checks an Ed25519-signed update manifest. You can disable this check. Feedback is sent only when you submit it.

</details>

## Development

[Architecture and performance](docs/DESIGN.md) · [Changelog](docs/CHANGELOG.md) · [Project history](docs/PLAN.md) · [Plugin starter](https://github.com/Miruku-H/shima-plugin-template) · [Plugin registry](https://github.com/Miruku-H/shima-plugins-registry) · [Contributing](CONTRIBUTING.md)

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
