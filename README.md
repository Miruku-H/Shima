<p align="center">
  <a href="https://shima.miruku.tech/zh/"><img src="docs/images/shima/tide.svg" width="100%" alt="Shima 島 · Windows 桌面灵动岛。海岛教堂旁，音乐胶囊收成一扇玫瑰窗，再变成时钟。" /></a>
</p>

<p align="center">
  <strong>Shima · Windows 开源灵动岛</strong><br/>
  抬眼看歌词、耳机电量和 AI 额度。
</p>

<p align="center">
  <a href="https://github.com/Miruku-H/Shima/releases/download/v2.0.1/Shima-Setup.exe"><strong>安装版</strong></a> · <a href="https://github.com/Miruku-H/Shima/releases/download/v2.0.1/Shima.exe">便携版</a> · <a href="https://shima.miruku.tech/zh/">在线体验</a> · <a href="README.en.md">English</a>
  <br/>
  <sub><a href="https://github.com/Miruku-H/Shima/releases/tag/v2.0.1">v2.0.1</a> · Windows 10 / 11 x64 · <a href="LICENSE">MIT</a></sub>
</p>

## 从一行歌词到播放器

听歌时，原文和翻译分两行显示在封面与频谱之间。点一下胶囊，就能切歌、调音量、切换耳机。切到时钟后，右边的小球还会随音乐跳动，点它就能回到播放器。

<picture>
  <source media="(max-width: 600px) and (prefers-color-scheme: dark)" srcset="docs/images/shima/music-white.png" />
  <source media="(max-width: 600px)" srcset="docs/images/shima/music-dark.png" />
  <img src="docs/images/shima/readme-hero.png" alt="Shima 音乐播放器、音量滑条和输出设备切换" />
</picture>

**第一次使用**，右键系统托盘里的 Shima 图标，打开 **设置 → 音乐与歌词 → 显示逐句歌词**。歌词和天气默认关闭。使用蓝牙耳机时，可以单独微调耳机延迟，歌词偏早就向右调。

<details>
<summary><strong>音乐与歌词</strong>　播放器与间奏彩窗</summary>

逐字歌词优先匹配 AMLL TTML DB，也能从网易云音乐和 LRCLIB 查找。扬声器和耳机可以分别校准，单曲还能记住自己的偏移量。

到了间奏，彩窗随进度逐瓣点亮，已亮的刻度随节拍向内跳动。下一句唱起时，一道光虹把歌词带回来。[在线试试六款彩窗](https://shima.miruku.tech/zh/#rose-showcase)

<p align="center">
  <img src="docs/images/shima/music-dark.png" width="376" alt="音乐播放器（深色岛）" />
  <img src="docs/images/shima/music-white.png" width="376" alt="音乐播放器（浅色岛）" />
</p>

<p align="center">
  <img src="docs/images/shima/music-lyrics-dark.png" width="376" alt="收起态实时双语歌词" />
  <img src="docs/images/shima/music-lyrics-light.png" width="376" alt="浅色岛双语歌词与六段频谱" />
</p>

<p align="center">
  <img src="docs/images/shima/music-orb-light.png" width="420" alt="后台听歌 32×32 律动小球" />
</p>

<p align="center">
  <img src="docs/images/shima/music-interlude-rose.png" width="360" alt="间奏等待时的十二瓣玫瑰彩窗" />
  <img src="docs/images/shima/music-interlude-exit.png" width="376" alt="间奏彩窗退场光虹展幕过渡" />
</p>

</details>

## 工作时的灵动岛

**查看 AI 额度。** Antigravity 可以显示 5 小时和 7 天额度、上下文占用和任务进度。如果你用 Codex，在 **设置 → 插件** 里单独启用额度监控，就能查看重置时间和预计用完的时间。

<details>
<summary><strong>额度与上下文</strong>　Codex 和 Antigravity</summary>

Antigravity 支持多账号别名，可以展开查看上下文各部分的占比、预计触顶时间和任务清单。额度和会话均为示例数据。

<p align="center">
  <img src="docs/images/shima/codex-dark-zh.png" width="376" alt="Codex 深色额度卡" />
  <img src="docs/images/shima/codex-light-zh.png" width="376" alt="Codex 浅色额度卡" />
</p>

<p align="center">
  <img src="docs/images/shima/agy-quota-dark.png" width="376" alt="Antigravity 双池额度卡片" />
  <img src="docs/images/shima/agy-context-dark.png" width="376" alt="AGY 上下文窗口与任务进度（深色岛）" />
</p>

<p align="center">
  <img src="docs/images/shima/agy-context-light.png" width="600" alt="AGY 上下文窗口与任务进度（浅色岛）" />
</p>

</details>

**跨窗口传文件。** 把文件拖到岛上暂存，切到目标窗口再拖出去。文件默认保留 5 小时。复制过的文字也能从剪贴板历史中直接粘贴。

**查看耳机电量。** 打开 AirPods 充电盒，左右耳和充电盒的电量就会出现在屏幕顶端。

<details>
<summary><strong>日常工具</strong>　耳机、时钟与天气</summary>

支持入耳检测的耳机摘下可暂停，60 秒内戴回可续播。展开时钟能看到本地日期、秒数和 UTC 偏移，无需定位。摄像头、麦克风和定位各有独立的提示点。

<p align="center">
  <img src="docs/images/shima/airpods-dark.png" width="376" alt="AirPods 开盖三栏电量卡片" />
  <img src="docs/images/shima/clock-expanded-dark.png" width="376" alt="展开时钟与本地时区卡片" />
</p>

<p align="center">
  <img src="docs/images/shima/clipboard-white.png" width="376" alt="DPAPI 加密剪贴板历史" />
  <img src="docs/images/shima/files-shelf.png" width="376" alt="临时文件中转站" />
</p>

<p align="center">
  <img src="docs/images/shima/battery-powersaver.png" width="376" alt="电量与 Win11 一键省电" />
  <img src="docs/images/shima/weather-chart.png" width="376" alt="天气与逐段降水柱状图" />
</p>

<p align="center">
  <img src="docs/images/shima/privacy-dots.png" width="376" alt="三色分体隐私指示点" />
  <img src="docs/images/shima/capsule-white-dock.png" width="376" alt="浅色胶囊与底部视图工具栏" />
</p>

</details>

**整理工具栏。** 右键灵动岛打开工具栏，插件可以单独摆放、分组或固定到右侧。想把浏览器标签栏让出来，打开灵动点模式，勾选「仅点击灵动点展开」。

<details>
<summary><strong>设置与插件</strong>　内置插件与托盘菜单</summary>

Codex 额度监控、日语注音、内存清理、久坐提醒和待办速记默认全部关闭。在「设置 → 插件」中先看预览，再决定开启哪些。

<p align="center">
  <img src="docs/images/shima/settings-general-zh.png" width="376" alt="暖米白设置中心 · 通用与外观" />
  <img src="docs/images/shima/settings-music-zh.png" width="376" alt="暖米白设置中心 · 音乐与歌词" />
</p>

<p align="center">
  <img src="docs/images/shima/settings-features-zh.png" width="376" alt="功能设置" />
  <img src="docs/images/shima/settings-plugins-zh.png" width="376" alt="插件设置" />
</p>

<p align="center">
  <img src="docs/images/shima/settings-about-zh.png" width="376" alt="暖米白设置中心 · 关于与私密反馈" />
  <img src="docs/images/shima/tray-menu-zh.png" width="230" alt="暖米白宣纸风托盘右键菜单" />
</p>

</details>

<details>
<summary><strong>设计细节</strong>　圆角、弹簧和深浅切换</summary>

胶囊展开时，宽度先伸展，高度随后跟上。G3 连续曲率圆角让轮廓平滑过渡。深色背景下岛体变浅，浅色背景下变深。空闲时停止渲染。

以上界面截图由 Windows 客户端以 2 倍分辨率渲染，使用演示数据。首图是独立绘制的动画。

<p align="center">
  <img src="docs/images/g3-corner-4x.png" width="376" alt="G3 连续曲率圆角与普通圆角对比示意" />
  <img src="docs/images/morph-expand.png" width="320" alt="胶囊展开为音乐卡片的 WPF 弹簧动画逐帧截图" />
</p>

</details>

## 安装与使用

[下载最新版与校验文件](https://github.com/Miruku-H/Shima/releases/latest) · 适用于 Windows 10 1809 及以上版本和 Windows 11（x64）。ARM64 设备可从源码构建。

安装版 `Shima-Setup.exe` 会添加开始菜单和卸载入口，无需管理员权限。便携版 `Shima.exe` 下载后直接运行。两者共用本机设置，都无需另装 .NET。

- **左键**展开或收起卡片。也可以在设置里开启「悬停自动展开」。
- **右键托盘图标**可切换语言、外观或暂时隐藏灵动岛。全屏游戏时，Shima 会自动让位。
- **在设置里按 `Ctrl+K` 或 `Ctrl+F`**，输入中文、英文或拼音首字母就能找选项。全局快捷键默认留空，可在「功能 → 快捷键」逐一绑定。

<details>
<summary><strong>隐私与联网</strong>　哪些数据留在本机？</summary>

- **本机数据。** Shima 不收集遥测。设置和文件中转记录保存在本机。剪贴板历史默认开启，落盘文本由 Windows DPAPI 按当前用户加密，跳过标记为敏感或禁止进入历史的内容。可在设置中关闭。
- **歌词与天气。** 歌词可分别启用 AMLL TTML DB、网易云音乐和 LRCLIB。天气、降水预报与预警需要在「功能 → 天气」中开启。
- **Antigravity。** 检测到 `~/.gemini/antigravity` 后，模块会只读访问本地会话数据库和同步数据，优先使用 `shima-quota-sync`，兼容 `agy-powertools`。模块不联网、不读凭据、不展示邮箱，可随时关闭。
- **插件。** Codex 伴生程序需要单独确认，以当前用户权限运行，可访问文件和网络。额度来自本机客户端，用量和上下文来自本地会话日志。待办与便签正文由 DPAPI 加密，分享设置时不含正文和插件授权。
- **更新与反馈。** 启动时匿名检查经 Ed25519 签名的更新清单，可在设置中关闭。只有主动提交反馈时才会发送反馈内容。

</details>

<details>
<summary><strong>版本记录</strong>　最近的更新</summary>

- [2.0.1](https://github.com/Miruku-H/Shima/releases/tag/v2.0.1) 加入设置搜索和灵动点防误触，修复跨屏缩放时托盘菜单裁切、用户目录重定向后插件开关失效等问题。
- [2.0.0](https://github.com/Miruku-H/Shima/releases/tag/v2.0.0) 加入可选插件、工具栏分组和社区插件离线校验。
- [1.5.1](https://github.com/Miruku-H/Shima/releases/tag/v1.5.1) 加入安装版、压缩更新、悬停展开、托盘暂隐和歌词延迟自校准。

[全部更新日志](docs/CHANGELOG.md)

</details>

## 开发与贡献

[架构与性能](docs/DESIGN.md) · [实施记录](docs/PLAN.md) · [插件模板](https://github.com/Miruku-H/shima-plugin-template) · [社区插件目录](https://github.com/Miruku-H/shima-plugins-registry) · [贡献指南](CONTRIBUTING.md)

<details>
<summary><strong>从源码构建</strong>　Windows · .NET 10 SDK</summary>

```powershell
dotnet build Shima.slnx -c Release

# 自检
dotnet run --project tools/WeatherProbe/WeatherProbe.csproj -c Release -- --selftest
dotnet run --project tools/PluginProbe/PluginProbe.csproj -c Release
dotnet run --project tools/AirPodsProbe/AirPodsProbe.csproj -c Release

# 打包单文件（默认 x64；ARM64 可加 -Arch arm64）
.\tools\pack.ps1

# 基于 dist\Shima.exe 生成安装包 Shima-Setup.exe、压缩更新包 Shima.exe.br 与校验清单
$iscc = .\tools\get-inno.ps1 -Directory $env:TEMP\shima-inno
.\tools\pack-distribution.ps1 -Iscc $iscc
```

</details>

<details>
<summary><strong>Shima 与上游 IslandX 的区别</strong></summary>

| 维度 | 上游 `fttawa/IslandX` | 本项目 `Miruku-H/Shima` |
|---|---|---|
| 核心动效与高刷 | G3 圆角、错峰弹簧、基础 Provider | 完整继承，并升级全岛 120fps+ 原生高刷、电源感知休眠、排版与路径缓存及 120fps 频谱平滑（空闲停渲 ~0% CPU） |
| 音乐与歌词 | 基础播放控制 | AMLL / 网易云 YRC / LRCLIB 多源逐字对时、WASAPI 自校准与耳机延迟适配、音量滑条、自动切输出与后台 32×32 律动小球 |
| Antigravity (AGY) | — | 内置 5h / 7d 双池额度监控、多账号别名，以及零插件原生上下文窗口、预警微胶囊与任务清单进度（本地只读） |
| 插件与 Codex | — | 卡片预览、独立工具栏格子、额度提醒、本机小工具与可选社区目录 |
| AirPods | 基础支持 | 原生 BLE 三栏电量、16 款原创图标、OS 蓝牙连接防串台、入耳检测 60 秒自动续播与开机静默 |
| 外观与多屏 | 固定主题 | 实时深浅背景黑白自适应、光学居中、展开秒数与 UTC 时区时钟、多显示器定位、90% / 100% / 115% 缩放与暖米白双语设置中心/托盘 |
| 效率、隐私与更新 | 基础卡片 | DPAPI 加密剪贴板、文件中转站、免登录私密意见反馈、联网功能默认关闭、Ed25519 离线签名双链更新与 Windows ARM64 构建支持 |

</details>

<p align="center">
  <img src="docs/images/shima/rose.svg" width="390" alt="" />
</p>

### 致谢

Shima 基于 [fttawa 的 IslandX](https://github.com/fttawa/IslandX)（MIT）继续开发，沿用了弹簧引擎、G3 圆角和基础 Provider。工具栏的外观与尺寸参考了 [WinIsland](https://github.com/WinIslandProject/WinIsland)（GPL-3.0），实现独立编写。

感谢 [@the-snowpear](https://github.com/the-snowpear) 带来的 Antigravity 上下文、任务清单和预警动画（[#4](https://github.com/Miruku-H/Shima/pull/4)、[#5](https://github.com/Miruku-H/Shima/pull/5)），感谢 [@fttawa](https://github.com/fttawa) 加入 ARM64 构建与跨架构更新防护（[#6](https://github.com/Miruku-H/Shima/pull/6)），也感谢 [LINUX DO](https://linux.do) 社区的反馈。

<p align="center">
  <em>画面の上に、静かに浮かぶ小さな島。</em><br/>
  <sub><a href="LICENSE">MIT</a> · © 2026 fttawa（上游）与 Miruku-H（新增及修改）</sub>
</p>
