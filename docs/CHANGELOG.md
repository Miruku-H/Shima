# Changelog

本文件记录 **Shima**（基于开源项目 [fttawa/IslandX](https://github.com/fttawa/IslandX) MIT 版本演进）的主要新增能力、界面迭代与工程改进。

## Unreleased

<!-- notesZh: 全面更换为 100% 原创程序化矢量视效并移除旧版代理脚本，补全 Open-Meteo 与 OpenStreetMap 应用内及文档/官网署名，官网改为安装包优先并补充 SmartScreen 校验说明与无关联声明，新增全新安装首次引导卡片、媒体会话模块化拆分、零磁盘开销内存诊断环形缓冲与设置页导出诊断日志，以及 xUnit 测试套件迁移。 -->
<!-- notesEn: Replaced legacy visual assets with 100% original procedural WPF vectors and removed the retired Cloudflare lyric-proxy function, added Open-Meteo & OpenStreetMap attributions in-app and across README/site, updated the website to put the installer first with SmartScreen verification commands, non-affiliation footer and static English dates, added a first-run 3-toggle onboarding card, modularized MediaSessionProvider, added a zero-disk-IO diagnostic ring buffer with Settings Export Diagnostics, and migrated automated regression suites to xUnit (`tests/Shima.Tests`). -->

### 中文

- **播放器独立歌词微调** 在「音乐与歌词」的微调面板中按播放器保存偏移，当前应用自动置顶。可归零、移除或在播放时重新添加。设备、应用、单曲各可调 ±2000 ms，原有配置继续生效。Apple Music 连续上报整秒时，Shima 会保留两次上报之间累积的毫秒进度。
- **合规视觉重绘、数据署名与官网透明化改进**：以 100% 原创程序化 WPF 矢量几何全面替换旧版内嵌位图与曲目视觉资源，并移除不再使用的 Cloudflare 歌词代理云函数；在应用内展开天气卡片（深浅双岛可点击外链）、首次引导卡、设置提示、`README` 与官网补齐 Open-Meteo（CC BY 4.0）与 OpenStreetMap（`© OpenStreetMap contributors`，ODbL）署名；官网 Hero 与下载区改为 60 MB 安装包优先、206 MB 免安装版次之，补充未签名开源构建 SmartScreen 首次运行说明与可复制的 `Get-FileHash` / `gh attestation verify` 校验命令，透明说明剪贴板历史默认开启与本机 DPAPI 加密，修复英文静态页日期渲染，并在页脚与 `README` 补齐与 Apple、Google、OpenAI 无关联声明。
- **全新安装首次启动 3 项偏好引导卡**：仅在全新安装（旧版 `config.json` 自动迁移为已展示、绝不打扰老用户）于开机欢迎与启动保护期落定后弹出一次轻量宣纸风引导卡，直观提供 3 项隐私开关（逐句歌词默认关、实时天气默认关并附数据署名链接、剪贴板历史默认开并透明说明本机加密），确认即实时生效（空闲 0% CPU）。
- **媒体会话架构模块化重构**：将 `MediaSessionProvider.cs` 按职责拆分为 `MediaCoverArtFetcher`、`LyricsTimingCalibrator` 与 `NetEaseTrackResolver` 三个单向依赖子模块（主文件精简逾四成），同时保留全部既有测试钩子与行为兼容性。
- **零磁盘开销内存诊断环形缓冲与设置页导出诊断信息**：在 `Core/Diag.cs` 新增 512 条固定容量线程安全环形缓冲（5 秒同源突发折叠计数、零稳态磁盘 I/O、0% 空闲 CPU），将全局数百处静默 `catch` 接入异常记录；在「设置 → 关于与数据」新增「导出诊断信息」（支持 `Ctrl+K` 双语与拼音检索），一键导出自动脱敏（剥离用户路径、邮箱、令牌与个人便签/剪贴板内容）的运行摘要与崩溃日志尾部。
- **自动化回归测试迁移至 xUnit（`tests/Shima.Tests`）**：将原 `tools/WeatherProbe` 中的全部离线单元与 UI 回归测试套件迁移至独立 xUnit 测试项目 `tests/Shima.Tests`（接入 `dotnet test` 与 CI/发版流水线，产品代码 `src/` 仍严格保持零第三方 NuGet 依赖，测试全程零污染真实用户配置）。
- **模型档位流光**。紧凑胶囊只在推理档位文字上显示流光，保留原有背景；AI 启动时右侧弹出的 2.2 秒模型横幅、运行小球与展开任务面板均同步呈现内腔柔光、随机微粒、状态点光晕与流光文字，悬停、收缩交接与改变尺寸时动效连续（非高阶模型与减弱动态下严格 0% 空闲 CPU）。
- **更新介绍的欢迎动画**。在「查看更新」末页点击「结束」，页面会收拢成屏幕中央的金色 Shima 字样和当前版本号。点击或按 Esc 可跳过，开启减弱动态或高对比度时会直接关闭。
- 花譜新曲开场会等概率选用「绯樱星轨」或「蝶渡星海」，展开卡徽章与本次开场一致。
- **纯音乐中文铭文精简为「纯音乐」**：将中文界面下纯音乐「圣殿光棱」胶囊中央的衬线铭文由「纯音乐 · 请欣赏」精简为「纯音乐」，英文界面保持 `I N S T R U M E N T A L` 不变。
- **升级后「查看更新」胶囊提示与原生 2×4 视觉对比窗**：仅在旧版本升级后的首次启动（严格排除全新下载与异常恢复启动），于版本欢迎手写动画完播且启动交互解锁后弹出停留 60 秒的「查看更新 / What's New」岛体胶囊（悬停自动暂停倒计时、支持独立关闭按钮与深/浅双岛自适应，静态停留严格 0% 空闲 CPU）；点击胶囊或前往设置页「关于与数据 → 查看更新了什么」（已接入双语与拼音模糊搜索）即可打开原生 WPF 2×4 原样/新版视觉亮点对比窗。
- **花譜间奏彩窗「樱羽天球」**。花譜歌曲进入间奏时，十二扇琉璃窗依次透光，双星绕着五瓣樱花运行。两侧只保留细线、进度珠点和星芒。其他歌曲仍从原有六款中随机选择。
- **高负载下切歌延迟、旧歌重唱与进度错位修复**：修复系统高 CPU/内存负载下播放器（如网易云音乐）已切至下一曲时，Shima 仍停留在上一曲并从头重唱旧歌词、约数十秒后才切歌且进度偏慢的问题。根因在于：① `TryGetMediaPropertiesAsync` 在 2 秒超时后直接丢弃本轮元数据刷新且无重试，也没有将 SMTC 时间轴与缓存曲目元数据做分歧对账；② 播放器音频引擎先将 SMTC 时间轴切到新曲 `00:00`（而 Electron/SMTC 元数据滞后更新）时，旧曲直接把新曲 `00:00` 当成回跳并重播前段歌词，且新曲元数据迟到落地时又被 `IsStalePreSwitchTimeline` 500ms 窗口误杀导致进度归零；③ `AdvanceTimelinePosition` 在连续播放收到迟到超过 5 秒的新时间戳时放弃滞后补偿。现新增 WinRT 超时取消与有界退避重试（3 秒重试超时）、时间轴-元数据分歧检测与可疑回跳短时隔离（防止旧歌归零重唱并自动触发轻量延后对账，零缩略图 I/O）、曲尾超界看门狗、`IsStalePreSwitchTimeline` 预送达新曲时间轴放行（保持旧曲防串与单曲循环零延迟），以及连续播放 >5 秒严格更新时间戳的真实滞后补偿（同时对非换歌封面读取加 120ms 上限、封面追查发现换歌立即交接，并将 SMTC 时间轴/状态事件回调卸载出 WinRT 线程）。
- **艺人开场后接长前奏水纹潮起点与柔缓浮现适配**：修复花譜（K01）、初音未来（M04）与 Alan Walker（AW-2）专属开场及 H1 / KE05 谢幕播完（约 5.7–6.2 秒）后，长前奏 I-02B「潋滟水纹潮」仍按固定 2.2 秒起算导致刚谢幕就满不透明硬弹在胶囊约 1/3 处的问题。现以首次锁存的实际交接时刻作为动态起点（常规曲目仍自 2.2 秒起算），并同步在艺人开场起播及曲目切出前奏时清理旧锁存、支持向回拖入交接点前平滑拉低起点防前跳，使水纹潮在谢幕后稳定自最左侧 0% 柔缓浮现并完整流畅地扫至首句前 280ms 交接 V7-A 退潮托字。
- **设置页「关于与数据」新增 GitHub Star 支持卡片**：在「意见反馈」与版权隐私卡片之间新增暖金宣纸风 GitHub Star 邀请卡片（「如果你很喜欢 Shima，可以在 GitHub 给我一个 Star！这对我是很大的动力！」）与一键直达仓库按钮（中英双语、无障碍标签与设置模糊搜索同步覆盖）。
- **Codex 运行气泡与卡片补齐 `Ultra` 及新增思考等级显示**：修复 `CodexUsageReader.FormatEffortTag` 缺少 `ultra` 映射且将未枚举思考等级静默丢弃的问题，使 Codex 在 `ultra` 等档位运行时与 AGY 一致在右侧 2.2 秒模型横幅（如 `GPT-6.3 Astra (Ultra)`）、运行任务浮层、上下文预览与 7 天用量中完整显示思考等级；同步补充 `reasoning.effort` / `model_reasoning_effort` 字段回落、未知安全档位自动首字母格式化以及 `AgyQuotaFormat` 的 `Ultra`/`Persist` 对齐。
- **托盘右键菜单复用闪帧与纵向跳动根治**：修复右键系统托盘 Shima 图标每次打开菜单都先闪一下完整旧画面再重新淡入的问题。根因有二：① `TrayMenuWindow` 复用 `WS_EX_LAYERED` HWND 时，`HideMenu()` 设置 `MenuSurface.Opacity = 0` 后同步调用 `Hide()` 会立刻中止 WPF MIL 提交，导致 DWM 分层表面仍保留上次 `Opacity = 1.0` 的不透明像素，再次 `Show()` 在 MIL 刷新前闪出旧画面再跌回全透明重播淡入；② `MeasureCardSize()` 直接取包含外层阴影边距（32 DIP）的 `MenuSurface.DesiredSize.Height`，导致 `Show()` 前定位偏高 32 DIP（200% DPI 下 64px）并触发多余的同屏尺寸修正与纵跳。现改为在 `Hide()` 后与 `Show()` 前通过 Win32 `UpdateLayeredWindow(SourceConstantAlpha = 0)` 同步归零分层常量透明度（MIL 首帧提交原子恢复 `255`），在 `OnSourceInitialized` 禁用系统 DWM 显隐过渡（`DWMWA_TRANSITIONS_FORCEDISABLED`），`MeasureCardSize()` 准确扣除阴影外边距，并预置级联分节起始位移、缓存等尺寸 G3 轮廓与补齐显示期间 `OnDeactivated` 守卫。
- **「系统弹窗」新增整点报时独立开关与自定义时间配置**：将此前常驻挂在时钟模块的整点报时拆出为独立可开关的系统弹窗项（关闭仅停用报时弹窗，不影响灵动岛基础时钟显示），补齐设置页「功能 → 系统弹窗」3×2 网格；并在开关开启后展开紧凑三合一「报时与自定义时刻」面板，支持切换报时频率（整点 / 半点 / 15 分 / 仅自定义）、配置周期报时生效时段（支持跨午夜免打扰）、增删启停最多 24 条带可选短备注的固定时刻提醒（如 `09:30 · 喝水`，到点在右侧胶囊弹出且在时钟视图下也照常提醒）以及一键「试弹」预览；接入设置页双语与拼音模糊搜索，分享导出配置时自动剔除个人自定义时刻与备注，空闲零额外定时器（0% 空闲 CPU）。
- **Codex 登出与未登录态额度卡片防关闭/防卡死修复**：修复退出 Codex 登录或处于未登录态时，`CodexMonitor` 在活跃态调用 `Clear()` 临时把 `codex-quota` 移出 `PluginStateStore` 的问题——此前该瞬时移除不仅会在退出登录时强拆已打开的 Codex 卡片并触发多次工具栏重建，还会在未登录时点击底栏 `{}` 图标后因 `lifecycle.cadence` 回报 `state.clear + login` 而在约 20ms 内自动关闭组件（表现为「点不开」）；改为仅在停用/卸载/撤权 `Stop()` 时移出存储，瞬时状态切换与重试失败原地刷新，并在已处于 `login` 态且伴生进程健康时跳过 `auth.json` 删除触发的冗余重拉。同步修复 `StdioJsonRpcTransport` 在持有 `_gate` 时触发控制通道溢出调用 `End()` 同步释放管道的潜在 UI 线程阻塞，改为先释锁并在 UI 线程一律转交线程池收尾。
- **Codex 7 天模型用量统计准确性与大日志文件续读修复**：修复 `CodexUsageReader.ExtractUsageRecordTokens` 优先读取回合累计字段 `turn_token_usage` 并在每次工具调用记录上重复相加，导致长 Agent 回合 7 天 Token 用量呈平方级虚高数十倍的问题（改为优先读取单次请求字段 `usage`，仅在缺失时回退）；同步将 `ReadIncrementalJsonl` 升级为 1 MB 池化分块流式读取并跨块跟踪超长行跳过状态，解除原有 8 MB 单次读取上限对已完成大历史会话的截断。
- 开机自启时，早晨、下午、傍晚和深夜的中英文问候会在岛中央逐笔写出。移除旁边的日月图标，开启减弱动态效果时直接显示写好的字。
- **UI 线程防假死与长卡片缩窗防饿死修复**：修复自动亮暗背景采样（`SurfaceTheme: Auto`）在 UI 线程同步执行桌面 GDI `GetDC`/`BitBlt`/`GetDIBits`、Codex 账号持久化（`WriteThrough` + `Flush(true)` + `File.Replace`）与伴生进程/同步匿名管道释放及 SHA-256 校验（`CodexMonitor` / `StdioJsonRpcTransport` / `JobBoundProcess`）阻塞 UI 消息泵的问题——桌面亮度采样改为单飞后台线程执行并带过期代次校验与非阻塞关窗清理，Codex 账号写盘移出锁外并改为合并式后台队列落盘，修复 `StdioJsonRpcTransport` 握手超时持锁释放子进程的潜在死锁并加入 `CancelIoEx` 与 UI 线程离场管道清理，`CodexUsageReader` 不再持锁执行 `FileInfo` 磁盘查询；同步将长卡片收起后的延后缩窗调度从 `DispatcherPriority.Background` 提升至 `DispatcherPriority.Loaded`，避免右侧运行球 120fps 持续渲染饿死缩窗导致大分层窗口长期滞留与 DWM/MIL 压力激增。
- **长前奏 I-02B「潋滟水纹潮」音乐律动可视化与全局「减弱动态效果」开关**：为非纯音乐、含同步歌词且首句开口 ≥ 12 秒（上限 90 秒且不超过曲长 45%）的歌曲新增收起态 40px 原高前奏潮汐渲染层（`IntroLiquidTideView`）：切歌 2.2 秒后浮现（未锁存空降剩余不足 5 秒不触发），直接复用现有 `AudioPulse.Spectrum` 6 对数频段零新增采集驱动二阶弹簧阻尼低频潮涌、三重错速斜向叠浪、水下教堂彩玻焦散光网与高频瞬态 24 槽星沫，波前同步点亮歌名液态掠光与上下 G3 湿润亮边；临近首句 280ms 拍岸回澜，并与首句 V7-A 字母磁吸重组同频完成 0.92s「退潮托字」交接（深/浅双岛及普通封面色/花譜/初音全链路自适应，零 `BlurEffect`、`StepAndUpdate` 零每帧堆分配、接入 240fps 渲染通路，暂停或归寂后严格 0% 空闲 CPU）。同步在设置页「通用 → 岛体外观与位置」新增应用内全局「减弱动态效果」开关（接入搜索与配置导入导出/重置，同时仍自动跟随 Windows 系统设置）；开启后即刻同时取消间奏玫瑰彩窗（平滑回归清晰歌名而非空白胶囊）、前奏水波及装饰性弹簧动效并释放渲染循环。
- **整点 12 小时纯文本报时、U 盘 `in/out` 胶囊与 Wi-Fi W2 琉璃波纹胶囊**：右侧整点报时移除左侧时钟图标，中英文界面统一显示英文 12 小时制（如 `8:00 PM`、`12:00 AM`）；U 盘接入与弹出由 32×32 纯图标圆升级为右侧胶囊，显示蓝色/绿色 U 盘图标 + 盘符 + 统一英文 `in` / `out`（如 `E: in`、`E: out`）；Wi-Fi 连接与断开升级为 W2 琉璃波纹胶囊（`WifiLiquidSignalView` 120fps 纯矢量渲染、零模糊滤镜）：连接时翠绿光学琉璃光带左向右扫过、三段信号弧逐段弹起并滑入 `Wi-Fi`，断开时赤红余波右向左回撤、带底色镂空保护层的红色斜杠斜切落锁并显示 `No Wi-Fi`，自适应深/浅双岛并在 1.12s 动效完播或开启减弱动态效果后自动释放渲染循环（空闲 0% CPU）。
- **艺人专属开场统一谢幕退场动效（KE05 · 星尘浮华）**：为花譜（K01）、初音未来（M04）、Alan Walker（AW-2）及未来所有新增艺人专属开场接入统一的 0.88s「星尘浮华」退场层（`ArtistIntroExitView`），取代原有的原地硬淡出。退场前 42% 开场字标与 H1 歌名微幅呼吸外扩轻升并在专属主题薄雾中温润消隐（花譜花冠与初音星场保持连贯活态不再冻结），后段严守零重影隔离，由 24 颗自适应胶囊高度且带内缘柔化的光学散景光点与四芒星芒承接，按呼吸节拍依次清透凝结出封面（附一瞬主题微框）、双行歌词或单行标题与频谱；自带花譜樱粉、初音青瓷冰蓝、Alan Walker 星银与未来艺人封面主色派生色板，支持黑/白双岛连续适配，零 `BlurEffect` 且完播/打断即刻摘除渲染保持空闲 0% CPU。
- **纯音乐金色流光固定自左向右掠过**：调整纯音乐「圣殿光棱」胶囊扫光及展开卡片（歌名、进度条与封面鎏金细框）的有机流光引擎 `EvaluateOrganicSheen`，移除约 18% 概率的右→左反向回掠，统一固定为自左向右掠过；同时完整保留每轮独立的随机扫光时长（2.65–4.80s）、随机呼吸停顿（0.45–1.90s）、随机光带宽度、随机斜角与随机暖度亮度。
- **三阶段丝滑启动与开机避峰入场保护**：重构冷启与开机自启（`--autostart`）时序，以「前几秒暂缓交互与后台服务」换取全程 120fps 无卡顿展翅动画：开机自启先以 0% CPU 静默避峰 3.5 秒等待系统桌面与驱动稳定（手动双击唤起可立即取消等待）；随后在不可见态完成动画热路径 JIT、目标文字 DirectWrite 字体缓存、单次桌面亮暗对齐与连续流畅帧门禁（`SmoothCadenceGate`）预热，确认渲染节奏稳定后再 100% 独占 UI 线程完成入场展开；待入场落定后分四波错峰挂载托盘、硬件/媒体服务与内置插件（推迟 Codex 伴生子进程冷启并在岛体形变期间自动礼让），首帧前同步移除 UI 线程 `dwm.exe` 进程快照扫描，全部挂载完成后自动解锁点击/悬停/右键与热键交互（空闲仍严格 0% CPU）。
- **右侧全部悬浮气泡始终音乐融合律动（琉璃光球 + 全形态共振丝弦）**：无论主岛体停留在歌词/音乐页、其他栏、展开卡片（如 AirPods 连接弹窗）还是灵动点态，只要正在播歌且右侧有非音频条悬浮元素（若右侧本身已是独立 6 条音频频谱球则保持纯净不叠加，右侧无悬浮元素时绝不凭空生球），右侧全部悬浮气泡均自动适配双色液态光潮、表镜微反光与闭合共振丝弦：Agent 运行球与上下文高水位预警（≥80% / ≥92%）胶囊保留 `FullOrb`（`r=8.6` 内环丝弦，预警态自动左聚焦退让不挡百分比）；其他 32×32 圆形悬浮球（AirPods/蓝牙摘戴、音量/静音、电源、剪贴板、受限网络、麦克风静音提示与单点隐私）自动启用 `OrbHalo`（外圈环轨丝弦，避让中心图标与圆点）；全部宽悬浮胶囊（Wi-Fi/No Wi-Fi 液态波纹胶囊自动礼让扫光并在完播后渐强、U 盘 `in/out`、整点/自定义报时、系统与插件通知、切歌/模型横幅、固定插件微胶囊与双/三点隐私胶囊）自动启用 `CapsulePerimeter`（128 点等弧长跑道周缘丝弦，与居中文字保持清晰净空，气泡形态切换时丝弦连续形变零跳变）。右侧悬浮球与 6 条频谱小球在纯音乐下亦直接跟随歌曲封面主色派生双色（不再强制染黄）并适配暗/亮双岛，暂停音乐、关闭后台听歌小球开关、右侧无悬浮气泡或开启减弱动态效果时平滑归零并释放音频采集（空闲 0% CPU）。
- **展开音乐卡片播放平台图标**：在展开态音乐卡片右上角显示当前播放器的本机图标（通过 Windows Shell API 按需提取，不内置第三方商标资源，空闲零开销）。覆盖 40 余款国内外主流、开源及本地 Hi-Fi 音乐播放器，严格排除浏览器及 PWA/WebView2 网页播放源；适配深浅色岛体自适应细描边与标题跑马灯宽度扣减，避免文字与图标重叠。
- **Codex 备用账号防跨号续聊串额与 120fps 切号动效**：修复切换 Codex 账号后在旧号创建的对话中继续发送消息时，被动会话扫描把当前活跃号实时额度误写给备用号的问题（新增会话内未到期重置时刻跳变拦截、运行期增量日志隔离、双窗口重置指纹防串与已污染备号缓存自动修复）；同步将 Codex 卡片切号过渡统一接入与 AGY 同源的 120fps 整卡快照无位移交叉淡化弹簧并加入渲染指纹跳过无变化重建，消除切号时底部黑块空洞、旧版 7 天用量重影压按钮与 60fps 横滑卡顿。
- **Apple Music 歌词与元信息匹配修复**：修复 Apple Music for Windows 通过 SMTC 传入 `Artist — Album` 拼接歌手名且专辑为空导致歌词检索失配的问题，改为仅对 Apple Music/iTunes 来源按首个带空格全角破折号拆分歌手与专辑；歌词匹配接入网易云 `cloudsearch` 接口解析跨语言歌曲/歌手/专辑别名（并在异常或空结果时回退旧搜索接口，保留混音/翻唱与时长防误配护栏），同时为 LRCLIB 增加带严格 ±3s 时长锁的去专辑名回退重试与 `- Single` / `- EP` 发行后缀归一化。
- **Codex 同 Team 多席位账号识别与平滑迁移**：修复同一 ChatGPT Team 工作区下切换不同成员账号时，伴生端与会话被动扫描仅按工作区 `chatgptAccountId` 哈希导致账号键碰撞并原地覆盖主号的问题；改为 `chatgptAccountId + userId` 复合单向哈希键，同时补充 `legacyAccountKey` 平滑迁移旧版 `accounts.json` 别名与记录并阻止旧会话复活重复条目。

### English

- **Per-player lyric timing** remembers a separate adjustment for each player. The active app appears first. Reset it, remove it, or add it back during playback. Device, app and track adjustments each support ±2000 ms and keep existing values. Shima now preserves fractional progress between regular whole-second reports from Apple Music.
- **Original procedural visuals, data attributions & website transparency**: Replaced legacy embedded raster artwork with 100% original procedural WPF vector graphics and removed the retired Cloudflare lyric-proxy function; added Open-Meteo (CC BY 4.0) and OpenStreetMap (`© OpenStreetMap contributors`, ODbL) attributions inside the expanded weather card (clickable links across dark/light surfaces), first-run card, settings hint, READMEs, and website; promoted the ~60 MB installer as the primary website CTA ahead of the portable build, added unsigned open-source SmartScreen guidance with copyable `Get-FileHash` / `gh attestation verify` commands, disclosed default-on DPAPI-encrypted clipboard history, fixed static English dates for crawlers, and added the Apple/Google/OpenAI non-affiliation notice.
- **First-run 3-toggle onboarding card**: On brand-new installs only (legacy `config.json` migrates cleanly with `FirstRunSetupShown = true`), displays a one-time warm-cream setup card after startup settles with 3 transparent switches (Word-timed lyrics OFF, Weather OFF with attribution links, Clipboard history ON with local DPAPI disclosure) applied live at 0% idle CPU.
- **Modular `MediaSessionProvider` refactoring**: Extracted `MediaCoverArtFetcher`, `LyricsTimingCalibrator`, and `NetEaseTrackResolver` under `Providers/Media/` with a clean one-way dependency DAG (reducing `MediaSessionProvider.cs` by >41%) while preserving all existing contracts and test hooks.
- **Zero-disk-IO diagnostic ring buffer & Settings Export Diagnostics**: Added a thread-safe 512-entry in-memory ring buffer in `Core/Diag.cs` (5s burst deduplication, zero steady-state disk I/O, 0% idle CPU), wired hundreds of previously silent `catch` blocks into `Diag.RecordSwallowed(...)`, and added **Export diagnostics** in Settings → About & data (indexed in `Ctrl+K` search) exporting a privacy-sanitized runtime report and crash-log tail.
- **xUnit test suite migration (`tests/Shima.Tests`)**: Migrated all automated regression suites from `tools/WeatherProbe` into an idiomatic xUnit test project (`tests/Shima.Tests`) wired into `dotnet test`, CI, and release workflows while keeping `src/` strictly zero-NuGet and guarding user `config.json` against any writes.
- **Model tier shimmer**. On the compact island, the shimmer follows the reasoning effort label and leaves the background unchanged; the 2.2s right-side AI startup model banner, detached running orb, and expanded tasks panel all synchronize interior glow, randomized micro-particles, status-dot flare, and iridescent model text seamlessly across hover, shrink-to-orb handoffs, and resizes (0% idle CPU for standard tiers and Reduced Motion).
- **A welcome at the end of What's New**. Select Done on the last page to watch the page gather into gold lettering with the current Shima version at the center of your display. Click or press Esc to skip. With reduced motion or high contrast enabled, the window closes immediately.
- KAF tracks now randomly open with either the cherry blossom or the butterfly. The expanded player keeps the matching emblem.
- **Shortened Chinese instrumental pill inscription to 「纯音乐」**: Simplified the Chinese serif inscription inside the instrumental prism capsule from `纯音乐 · 请欣赏` to `纯音乐` while keeping the English `I N S T R U M E N T A L` inscription unchanged.
- **Post-upgrade "What's New" capsule pill & native 2×4 visual comparison window**: Exclusively after upgrading from a previous version (never on fresh downloads or recovery launches), Shima now shows a 60-second "What's New" island capsule pill once the version welcome finishes and startup interaction unlocks—with hover-to-pause countdown, a dedicated dismiss button, dark/light surface adaptation, and 0% idle CPU while parked. Clicking the pill or the permanent "What's New" button in Settings → About & data (indexed in bilingual/Pinyin fuzzy search) opens a native WPF 2×4 Before/After visual comparison window.
- **KAF interlude window**. A five-petal cherry blossom and two orbiting stars sit inside twelve stained-glass panes. Thin lines, progress beads and a single star on each side frame the dial. Other tracks keep the original six random designs.
- **High-load track-switch lag, ended-song lyric replay & progress drift fix**: Fixed a bug under heavy CPU/RAM load where a player (such as NetEase Cloud Music) had already advanced to the next track while Shima stayed stuck on the previous song, replayed its earlier lyrics from the beginning, took tens of seconds to switch, and showed inaccurate progress. Root causes: (1) `TryGetMediaPropertiesAsync` 2s timeouts dropped metadata refreshes with no retry and no timeline-vs-metadata reconciliation; (2) when the player's audio engine switched SMTC `TimelineProperties` to the next song's `00:00` before `MediaProperties` updated, Shima rewound the stale track to `00:00` and replayed earlier lyrics, and when the delayed metadata finally arrived `IsStalePreSwitchTimeline`'s 500ms window rejected the new track's timeline and reset progress; (3) `AdvanceTimelinePosition` capped lag compensation at 5s during continuous playback. Added cancellation + bounded backoff retry (`3s` retry timeout) on metadata timeout, timeline-vs-metadata divergence detection with bounded wraparound quarantine and lightweight follow-up reconciliation (zero thumbnail I/O when unchanged) to catch delayed player `DisplayUpdater` writes, a past-end watchdog, pre-delivered timeline acceptance in `IsStalePreSwitchTimeline` (preserving stale pre-switch filtering and zero-latency single-track repeat), and track-window lag compensation for strictly newer timestamps during continuous playback (plus a 120ms artwork cap on unchanged refreshes, early chase handoff on track change, and off-WinRT-thread event offloading).
- **Artist-intro to long-intro liquid tide handoff adaptation**: Fixed the I-02B long-intro liquid tide abruptly popping in at full opacity roughly one-third across the pill immediately after KAF (K01), Hatsune Miku (M04), or Alan Walker (AW-2) artist intros + H1/KE05 exits (~5.7–6.2s) finished, because wave progress and fade-in were previously anchored to the fixed 2.2s mark. The tide now anchors its origin to the actual handoff timestamp on first latch (preserving the 2.2s origin for standard tracks), resets stale latches when an artist intro starts or leaves the intro window, and smoothly lowers its origin on backward seeks before the handoff point so the wave always blooms gently from the far-left edge (0%) and sweeps cleanly to the 280ms pre-vocal shore handoff.
- **GitHub Star support card in Settings → About & data**: Added a warm parchment-gold GitHub Star card between Send Feedback and the copyright/privacy card with bilingual copy, a direct repository CTA button, accessibility metadata, and Settings fuzzy search coverage.
- **Codex running bubble & card `Ultra` and future reasoning-effort display**: Fixed `CodexUsageReader.FormatEffortTag` omitting `ultra` and silently dropping unrecognized reasoning efforts—restoring full effort suffixes in the right-side 2.2s model banner (e.g., `GPT-6.3 Astra (Ultra)`), running-tasks popover, context preview card, and 7-day usage rows to match AGY; also added `reasoning.effort` / `model_reasoning_effort` fallbacks, safe Title-Case formatting for future effort tiers, and `Ultra`/`Persist` parity in `AgyQuotaFormat`.
- **Tray right-click menu stale-frame flash & vertical jump fix**: Eliminated the repeatable flash-then-fade artifact when opening the Shima tray context menu. Fixed two compounding root causes: (1) reusing a `WS_EX_LAYERED` HWND across `Hide()`/`Show()` left DWM's retained layered bitmap stuck at the previous `Opacity = 1.0` frame because synchronous `Hide()` halted WPF MIL presentation before the `Opacity = 0` visual change could commit, causing `Show()` to briefly display the stale opaque card, drop to transparent when MIL flushed `Opacity = 0`, and then fade in again; (2) `MeasureCardSize()` read `MenuSurface.DesiredSize.Height` without deducting `ShadowMargin` (`32 DIP`, or `64px` at 200% DPI), placing the window 32 DIP too high before `Show()` and triggering a spurious size correction and vertical jump. `TrayMenuWindow` now synchronously clears the layered surface constant alpha via `UpdateLayeredWindow(SourceConstantAlpha = 0)` after `Hide()` and immediately before `Show()` (atomically restored to `255` on WPF MIL's first fresh frame), disables system DWM show/hide transitions via `DWMWA_TRANSITIONS_FORCEDISABLED`, deducts `ShadowMargin` in `MeasureCardSize()`, pre-seeds staggered cascade offsets, caches same-size G3 squircle geometries, and guards `OnDeactivated` while showing.
- **Hourly Chime toggle & custom time schedule in System alerts**: Exposed top-of-hour chiming as an independent toggle under `Features → System alerts` (disabling chimes keeps the fallback clock running) to complete the 3×2 alerts grid, and added an inline **Chime & Custom Times** configuration panel supporting chime frequency (`Hourly` / `30 min` / `15 min` / `Custom`), periodic active hours with overnight range support, up to 24 custom reminder times with optional short notes (e.g. `9:30 AM · Water`, delivered even while viewing the clock), and one-click right-pill preview. Indexed in bilingual/Pinyin Settings search, excluded personal custom times from shareable exports, and reuses the single minute-aligned clock timer at 0% idle CPU.
- **Codex logout card stability & logged-out toolbar click fix**: Fixed `CodexMonitor` transiently removing `codex-quota` from `PluginStateStore` inside `Clear()` and `Failed()` while enabled—previously causing active Codex cards to be torn down with repeated toolbar rebuilds on Codex logout, and causing clicks on the dedicated `{}` Codex toolbar button while logged out to self-close within ~20 ms when `lifecycle.cadence` triggered `state.clear + state.status("login")`. `codex-quota` now updates in place for transient clears/failures and is removed only in `Stop()`, redundant companion recycles are skipped when `auth.json` is removed while already in a healthy `"login"` state, and `StdioJsonRpcTransport` now releases `_gate` before `End(RpcFault.Overflow)` and always offloads UI-thread child pipe teardown to the thread pool.
- **Codex 7-day model usage accuracy & large session streaming fix**: Fixed `CodexUsageReader.ExtractUsageRecordTokens` prioritizing the cumulative per-turn `turn_token_usage` object over the per-request `usage` object on every `token_usage_record` line, which caused quadratic O(N²) overcounting across multi-step agent turns; also upgraded `ReadIncrementalJsonl` to stream in pooled 1 MB chunks with cross-chunk oversized-line skipping so completed session logs larger than 8 MB are no longer truncated on initial scan.
- At sign-in, Shima now handwrites the time-of-day greeting in English or Chinese, centered without a sun or moon badge. Reduced motion shows the finished lettering immediately.
- **UI-thread freeze & deferred window-shrink starvation fixes**: Eliminated synchronous UI-thread stalls that could trigger Windows "Application Not Responding" ghosting under GPU/DWM or disk load: moved real desktop GDI `GetDC`/`BitBlt`/`GetDIBits` sampling (`BackdropContrastSampler`, `SurfaceTheme: Auto`) onto a single-flight background worker with generation staleness checks and non-blocking close disposal; moved `CodexAccountStore` `WriteThrough` + `Flush(true)` persistence out of `_gate` onto a coalesced background writer; fixed `StdioJsonRpcTransport` handshake timeout calling child disposal while holding `_gate`, added `CancelIoEx` + idempotent `TerminateJob` with off-UI-thread pipe teardown, and offloaded `CodexMonitor` `Pin()` SHA-256 verification and `CreateProcessW` off the UI thread; moved `CodexUsageReader` `FileInfo` disk stats outside `_gate`; and raised `ScheduleDeferredWindowHeightUpdate` from `DispatcherPriority.Background` to `DispatcherPriority.Loaded` so continuous 120fps right-orb spinning cannot starve tall-card window shrinking and leave an oversized layered surface attached to DWM.
- **Long-intro I-02B "Iridescent Caustic Lagoon" visualizer & global "Reduce motion" toggle**: Added a compact 40px intro progress tide renderer (`IntroLiquidTideView`) for non-instrumental synced-lyric tracks whose first vocal starts at ≥ 12s (capped at ≤ 90s and ≤ 45% of track duration). Emerging 2.2s after track switch (with a ≥ 5s remaining entry guard for unlatched mid-intro seeks), it reuses the existing 6-band `AudioPulse.Spectrum` at zero extra capture cost to drive spring-damped bass surges, triple slanted overlapping wave crests, underwater stained-glass caustics, 24-slot onset star-foam sparks, wavefront-synced title gleam, and wet G3 top/bottom bevel highlights; at 280ms before the first vocal it ripples off the right wall and hands off via a synchronized 0.92s "Ebb-and-Lift" mist transition into the V7-A kinetic first-lyric animation (dark/light + default/KAF/Miku palette adaptation, zero `BlurEffect`, zero per-frame allocation in `StepAndUpdate`, 240fps high-refresh cadence, 0% idle CPU when paused/settled). Also added an in-app global "Reduce motion" toggle under Settings → General → Appearance & Position (indexed in search, export/import/reset, while still honoring Windows Reduce Motion); enabling it immediately cancels both the interlude Rose Window (falling back cleanly to the track title instead of an empty pill) and the intro liquid wave alongside decorative spring effects, releasing the render loop to 0% idle CPU.
- **Icon-free 12h top-of-hour chime, USB `in/out` capsule & W2 Wi-Fi Liquid Signal Pill**: Removed the clock glyph from the right-side top-of-hour banner and standardized on an English 12-hour format (`8:00 PM`, `12:00 AM`) across both Chinese and English UI modes; upgraded USB arrival/ejection notifications from a 32×32 icon orb to a right-side capsule showing a blue/green USB icon + drive letters + unified English `in` / `out` (`E: in`, `E: out`); upgraded Wi-Fi connect/disconnect alerts to the W2 Liquid Signal Pill (`WifiLiquidSignalView`, 120fps pure vector, zero blur): connecting sweeps an emerald optical sheen left-to-right with cascading signal arcs and `Wi-Fi`, disconnecting drains crimson right-to-left with a knockout-edged red slash and `No Wi-Fi`, adapting seamlessly to dark/light surfaces and releasing the render loop after the 1.12s animation or under Reduced Motion (0% idle CPU).
- **Unified stardust dissolve exit for artist intros (KE05 · Stardust Dissolve & Breath)**: Added a shared 0.88s `ArtistIntroExitView` exit transition replacing the flat crossfade for KAF (K01), Hatsune Miku (M04), Alan Walker (AW-2), and all future artist intros. During the first 42%, the lockup and H1 sliding title gently lift and dissolve into artist-tinted mist while keeping KAF's blossom and Miku's starfield smoothly alive; after a strict zero-overlap cutoff, 24 height-adaptive, edge-feathered optical bokeh orbs and four-point stars bridge a staggered condensation of the artwork (with a brief themed rim glow), two-line lyrics or single-line title, and spectrum bars. Includes bespoke dark/light palettes for KAF, Miku, and Alan Walker plus automatic accent-derived fallback for future artists, with zero `BlurEffect` and 0% idle CPU after completion or interruption.
- **Fixed left-to-right instrumental golden sheen**: Updated the organic golden sheen engine (`EvaluateOrganicSheen`) driving the instrumental compact capsule prism and expanded card highlights (title, progress fill, and artwork gold rim) to always sweep left-to-right instead of occasionally reversing right-to-left (~18%), while preserving full per-pass randomness across sweep duration (2.65–4.80s), breathing rest interval (0.45–1.90s), band width, slant angle, and luminance warmth.
- **Three-phase silky startup & boot-storm entrance protection**: Re-architected cold and auto-start (`--autostart`) launch sequencing to trade brief initial non-interactivity for jitter-free 120fps entrance expansion. Auto-start waits quietly at 0% CPU for 3.5s while the Windows desktop and drivers settle (cancelled immediately if the user manually activates Shima); the window then warms up the animation hot-path JIT, DirectWrite glyph cache, initial Auto light/dark backdrop alignment, and a consecutive smooth-frame cadence gate (`SmoothCadenceGate`) invisibly before revealing with 100% dedicated UI-thread headroom. Tray host, hardware/media providers, and plugins mount in staggered waves after the entrance settles (deferring Codex companion startup and yielding during active island morphs), initial `dwm.exe` snapshot lookup moves off the pre-first-frame UI thread, and interaction unlocks automatically once mounting completes (retaining 0% idle CPU).
- **Always-on music fusion across all right-side floating bubbles (Liquid Glass Core + Harmonic Silk)**: Whenever music is playing and any non-spectrum right-side floating bubble is visible—across the lyrics/music view, other tabs, expanded cards (such as the AirPods battery popup), and Dot mode (leaving the standalone 6-bar music spectrum orb clean without redundant aura, and never spawning an empty orb on its own)—every right-side bubble automatically blends dual-tone liquid glass clouds, top dome sheen, and continuous twin harmonic silk waves: running-agent orbs and high-water context alert pills (≥80% / ≥92%) use `FullOrb` (`r=8.6` inner orbit with left-focused alert damping), all other 32×32 circular orbs (AirPods/Bluetooth ear-detection, volume/mute, power, clipboard, captive network, mic-mute hint, and 1-dot privacy) use `OrbHalo` (outer perimeter silk framing center glyphs and dots), and all wide floating capsules (Wi-Fi/No Wi-Fi liquid pill with gentle sweep yielding, USB `in/out`, hourly/custom chimes, system/plugin/media/model banners, pinned plugin pill, and 2–3 dot privacy pills) use `CapsulePerimeter` (128-point arc-length stadium silk keeping full text clearance and morphing continuously across widths). Right-side bubbles and the 6-bar music orb now follow each song's own cover-derived palette even for instrumental tracks (removing the forced gold tint on right-side bubbles), adapt to dark/light surfaces, and settle cleanly to zero with audio capture released when paused, empty, disabled, or under Reduced Motion (0% idle CPU).
- **Expanded media card music platform icon**: Displays the active player's local icon in the top-right corner of the expanded media card, extracted on demand via the Windows Shell API with zero bundled third-party logo assets and zero idle overhead. Covers 40+ domestic, open-source, global, and local Hi-Fi music players while strictly excluding browsers and PWA/WebView2 hosts; includes adaptive light/dark hairline rings and header title-budget deductions to prevent overlap.
- **Codex standby cross-account isolation & 120fps card account switching**: Prevented resumed threads (created under a standby seat and continued after switching accounts) from overwriting the standby account's cached quota with the live active account's rate limits (mid-session reset-anchor takeover detection, live-tail standby isolation, dual-reset collision rejection, and automatic self-healing of previously poisoned passive entries); unified Codex account-tab switching onto IslandWindow's 120fps full-card `PluginSwapSnapshot` spring (pixel-locked header crossfade with render fingerprinting), eliminating the bottom black void, unclipped `Model Usage (7d)` ghosting across footer buttons, and 60fps horizontal-slide stutter.
- **Apple Music metadata & cross-language lyrics matching fix**: Fixed Apple Music for Windows SMTC payloads that concatenate `Artist — Album` into the artist field with an empty album by splitting on the first spaced em-dash only for Apple Music/iTunes sources when album metadata is blank. Upgraded NetEase lyric search to use `cloudsearch` for cross-language track, artist, and album alias matching (with safe fallback to the legacy search endpoint, preserving remix/cover and duration guards), and added a duration-locked LRCLIB retry without `album_name` alongside `- Single` / `- EP` album suffix normalization.
- **Codex multi-seat account tracking within the same Team workspace**: Fixed account-key collisions when switching between different member seats inside the same ChatGPT Team workspace (where `chatgptAccountId` and `rateLimits.accountId` are shared across seats); switched both the companion bridge and passive session reader to a composite one-way hash of `chatgptAccountId + userId`, with seamless `legacyAccountKey` migration for existing `accounts.json` aliases and anti-resurrection protection against older session logs.

## v2.0.1 — 2026-12-25

<!-- notesZh: Shima 2.0.1 修复双屏混合 DPI 托盘菜单宽度裁切与重定向用户目录插件开关失效，新增设置页零依赖模糊搜索（Ctrl+K / Ctrl+F）与灵动点「仅点击灵动点展开」子选项；圣诞帽开关改为仅 12 月 24–25 日显示，并补齐日语注音预览中「溶（と）」的缺失假名。 -->
<!-- notesEn: Shima 2.0.1 fixes mixed-DPI tray menu width clipping and plugin toggles on redirected user profile directories, adds zero-dependency fuzzy search in Settings (Ctrl+K / Ctrl+F) and a Dot Mode click-only expand sub-option, limits the Christmas hat toggle to Dec 24–25 only, and restores the missing furigana reading on 溶 in the Japanese settings preview. -->

### 中文

- **混合 DPI 托盘菜单与岛体跨屏防裁切**：修复双屏混合缩放（如 200% + 100%）下首次或跨屏弹出托盘右键菜单时，Windows `WM_DPICHANGED` 二次缩放导致窗口宽度被腰斩裁切的问题（托盘菜单升级 `SizeToContent="WidthAndHeight"` + `Min/MaxWidth=292` + `OnDpiChanged` 异步落位复核），并同步加固主岛跨屏 DPI 变更后的逻辑/物理尺寸自愈。
- **插件存储路径兼容重定向用户目录与错误可见性**：修复 `PluginLocalPath` 从盘符根目录逐级校验导致 `Users` / `AppData` / `AppData\Local` 经目录联接搬迁或含 Windows 透明重解析点（OneDrive 云占位 / VHDX / CompactOS / Dedup）时，全部内置插件开关点击无响应且提示「请检查本机插件文件与权限」的问题（改为仅严格校验受信任系统用户目录之下的重定向链接），同时将内置插件存储异常接入设置页告警提示与诊断日志。
- **灵动点「仅点击展开」子选项**：在设置页「通用 → 灵动点模式」下新增可选子开关「仅点击灵动点展开」（默认关闭，保留既有悬停展开体验）；开启后彻底关闭顶部隐形悬停感应区，鼠标划过不展开、不遮挡浏览器标签栏与关闭按钮，仅点击灵动点细条才展开，收起后立即回归细条（0% 空闲 CPU）。
- **设置页零依赖模糊搜索（`Ctrl+K` / `Ctrl+F`）**：新增纯本地零依赖模糊检索，支持中英双语同义词与口语问题词、拼音全拼与首字母、英文容错拼写、多词乱序匹配及社区插件动态收录；点击结果直达对应标签页并自动展开折叠抽屉、滚动定位及柔和脉冲高亮（支持减少动态模式，空闲 0% CPU）。
- **圣诞帽装饰季节限定开关**：在设置页「通用 → 岛体外观与位置」新增「圣诞帽装饰」开关，仅在 12 月 24–25 日圣诞期间显示并允许手动开关；非圣诞时段自动隐藏开关与帽子，避免节后残留无法关闭。
- **修复日语注音设置预览缺失假名**：补齐「日语初学者注音」设置预览示意图中 `溶` 字缺失的假名注音 `（と）`，与实际渲染输出保持一致。

### English

- **Mixed-DPI tray menu & island cross-monitor sizing**: Fixed tray context menu width clipping on mixed-DPI multi-monitor setups (e.g. 200% + 100%) caused by Windows `WM_DPICHANGED` double-scaling on first or cross-monitor popup (`SizeToContent="WidthAndHeight"`, `Min/MaxWidth=292`, async `OnDpiChanged` re-check), and hardened `IslandWindow` cross-monitor DPI logical/physical sizing recovery.
- **Redirected user profile plugin storage compatibility**: Fixed plugin toggles failing on systems where `Users` / `AppData` / `AppData\Local` are relocated via junctions or transparent Windows reparse points (OneDrive / VHDX / CompactOS / Dedup), and surfaced built-in plugin storage warnings accurately in Settings and diagnostics.
- **Dot Mode "Click dot only to expand" option**: Added an optional sub-toggle under `General → Dot mode` (off by default) that disables the invisible top hover zone so browser tabs and close buttons stay completely unobstructed; click the slim dot bar to expand, and it collapses straight back to the bar at 0% idle CPU.
- **Zero-dependency Settings fuzzy search (`Ctrl+K` / `Ctrl+F`)**: Added fast, local fuzzy search across settings, shortcuts, and installed plugins with bilingual synonyms, Pinyin full/initials, typo tolerance, out-of-order multi-token matching, direct tab navigation, drawer auto-expansion, smooth scrolling, and subtle highlight pulse (respects Reduced Motion, 0% idle CPU).
- **Seasonal Christmas hat toggle**: Added a Christmas hat toggle in General settings shown strictly during Dec 24–25; outside that window both the toggle and hat automatically hide so it can never remain stuck visible off-season.
- **Japanese furigana preview fix**: Restored the missing furigana reading (`と`) on `溶` in the Japanese Beginner Furigana settings preview schematic.

## v2.0.0 — 2026-12-25

<!-- notesZh: Shima 2.0 新增五款可选插件。用 Codex 卡片查看 5 小时和 7 天额度、重置时间与本地用量。日语注音、内存清理、久坐提醒和待办速记也可以按需开启。右键工具栏支持独立格子与分组，快捷键支持双击右键。 -->
<!-- notesEn: Shima 2.0 adds five optional plugins. Check Codex limits, reset times and local usage, annotate Japanese lyrics, trim memory, schedule breaks and keep quick notes. Give a plugin its own tile, group it with others or assign a double right-click shortcut. -->

### 中文

- **先看效果，再开插件**。设置分为通用、功能、音乐与歌词、插件、关于与数据五页。五款内置插件默认关闭。预览随注音方式、提醒间隔和工具栏布局变化。开发期的离线额度样例已移除，原有样例授权不会开启真实监控。
- **Codex 额度**。经确认后通过本机 Codex 客户端读取限额。收起时看剩余比例，展开看 5 小时和 7 天窗口、重置倒计时、用量趋势和上下文。支持低额度、恢复提醒及多个账号的别名与隐藏设置。切换登录仍在 Codex 内完成。
- **另四款内置插件**。给日语歌词标注假名或罗马音，在时钟里一键整理后台内存，按自己的节奏安排久坐提醒，随手记待办与便签。笔记正文由 Windows 在本地加密。
- **右键工具栏与快捷键**。插件可以独占一个格子，也可加入合集。格子多时自动换行，可将一个插件固定在右侧。七项快捷键默认留空，可选右键双击灵动岛触发。
- **社区插件**。可选打开精选目录，或从 ZIP 离线导入经核验的包。首次使用需确认权限，未审阅的程序仅展示来源。
- **稳定性与显示**。改善 AGY 多账号和上下文统计、歌词衔接、间奏彩窗和跨屏定位。修复长卡片裁切、休眠恢复、文件中转与更新回退问题。

### English

- **Preview before enabling**. Five optional plugins are off by default. Settings now has five tabs. Previews follow the reading mode, break interval and toolbar layout. Permissions for the retired offline quota demo never enable the live monitor.
- **Codex quota**. With your approval, Shima reads limits from the local Codex client. Check remaining quota at a glance, then expand for reset times, usage trends and context. Manage local aliases, hide accounts and get low-quota and recovery alerts. Sign in or switch accounts in Codex.
- **Four everyday tools**. Read Japanese lyrics with furigana or romaji, trim memory from the clock, schedule breaks and jot down tasks or notes. Windows encrypts note text locally.
- **Toolbar and shortcuts**. Give each plugin its own tile or group several together. Tiles wrap onto additional rows. Pin one plugin on the right. Seven optional shortcuts now support a double right-click on the island.
- **Community plugins**. Browse the opt-in curated catalog or import verified ZIP packages offline. Review permissions before enabling. Unreviewed programs are listed for reference only.
- **Reliability**. Improved AGY account and context reporting, lyric transitions, interlude visuals and mixed-DPI placement. Fixed clipped cards, resume behavior, file shelf handling and update recovery.

## v1.5.1 — 2026-12-21

- **安装包分发与 Brotli 压缩自动更新（保留免安装单文件版）**：
  - 新增当前用户双语安装包 `Shima-Setup.exe`（Inno Setup 7.1.1，默认装至 `%LOCALAPPDATA%\Programs\Shima`，无需管理员权限，自动写入开始菜单快捷方式与 Windows「应用」卸载项，卸载时默认保留本地配置；与免安装版 `Shima.exe` 共用配置且岛体尺寸保持不变）；
  - 新增 Brotli 压缩更新包 `Shima.exe.br`（由约 195 MB 压缩至约 70 MB），`UpdateService` 优先经国内 Cloudflare 镜像与 GitHub Releases 下载 `.br` 并双向核验压缩包及还原后 `Shima.exe` 的 SHA-256，异常或缺失时自动回落原始 `Shima.exe`；同步保持对旧版签名清单的向后兼容；
  - 官网 `shima.miruku.tech`（中/英）按签名清单自动在安装版与免安装版下载之间切换，并在下载区同时提供免安装版入口。
- **悬停自动展开、托盘一键暂隐与网易云 SMTC 交互引导**：
  - 设置页「通用与外观」新增 **悬停自动展开** 开关（默认关闭）：开启后鼠标移入岛体 0ms 即刻弹出详情卡片、离开边界 0ms 即刻回弹收起（跨子控件防误抖、拖动音量/进度/工具栏期间不抢收、手动点击收起后移开前不反弹，兼容灵动点模式）；
  - 系统托盘右键菜单将快捷中转按钮替换为 **隐藏灵动岛 / Hide Island** 开关（仅当前会话生效，开启后 0% CPU 挂起渲染与音频采集，顶栏徽章切为「已隐藏」，抗全屏退出与全局热键反跳；拨关开关、左键点击托盘或居中召回即可恢复），并修复托盘窗口复用 HWND 再次弹出时残留上次点击行深色聚焦高亮的问题；
  - 设置页「音乐与歌词」最底部新增按需打开的 **网易云音乐开启 SMTC 三步动画引导**（仅点击「查看引导」时弹出，内嵌脱敏实机截图、120fps 动态矢量特效箭头、可开关同源放大镜与中英双语切换，减少动态模式与关闭后 0% CPU）。
- **官网**：加入在线体验和手机复制下载链接，保留 GitHub 源码与备用下载。首屏演示新增文件中转，下载区提供首次使用步骤，常见问题补充播放器兼容、全屏避让、退出与反馈说明。
- **间奏彩窗**：六款彩窗已点亮的刻度随音乐向内伸缩，未点亮的刻度保持原长。启用减少动态效果时关闭刻度律动。官网无声演示使用模拟节拍。
- **教堂彩窗**：恢复最初的 B1 矢量窗格、四种交替配色和旋转花心。客户端每段间奏从六款中等概率抽取一款，同段暂停、拖动和展开收回保持不变。官网支持单独预览六款彩窗。
- **官网**：重写中英文产品介绍和使用说明，新增功能索引，区分动画测试数据和静止时的资源占用。
- **官网音乐演示**：首页与音乐功能区共用六款间奏彩窗，支持直接预览、暂停、拖动进度及光虹退场。演示曲目可切换，按原曲时间轴显示网易云音乐的歌词与译文，未取得歌词时显示曲名和歌手，不播放音频。
- **官网交互体验**：六个功能区默认可操作，客户端截图保留在独立标签。双语歌词随播放换句，超宽行独立滚动，支持暂停、拖动和键盘定位。新增输出切换、耳机摘戴联动、后台音乐小球、上下文明细、剪贴板清空和逐小时天气查看。
- **官网与双语 README 画廊**：用客户端窗口重新导出界面，恢复双语歌词右侧六段频谱和留白，校正间奏退场、展开逐帧图及任务与上下文弹窗的相对位置。
- **新增歌词时间同步防卡顿自校准护栏与单曲独立偏移记忆**：
  - `AudioPulse` 采集循环新增调度超期卡顿检测（`> 120ms`），联动 `PipelineLatencyCalibrator` 在起播前 `600ms` 邻近窗口、系统休眠恢复或等待首帧出声期间发生卡顿时自动拒臂/丢弃受污染样本，避免系统偶发卡顿拉偏滚动中位数与全局歌词节拍；
  - 新增单曲独立歌词微调偏移记忆（`-1000..+1000 ms`，最多 200 条，优先按播放器曲目 ID 隔离同歌名不同版本，无 ID 时回落规范化歌名+歌手），以叠加方式作用于当前扬声器/耳机偏移之上（换设备无需重调，0 ms 自动移除，完整导出保留、分享导出自动剔除隐私曲目键）；
  - 设置页「音乐与歌词」时间同步卡片新增「当前曲目微调（叠加生效）」滑块/输入框、单曲归零、已记住曲目数与一键清空全部按钮，并在实时延迟状态行同步显示当前单曲微调值。
- **优化《Rrhar'il》单曲彩蛋切歌响应、平滑淡入与第 4 幕视频节拍同步**：
  - 统一单曲演出听感时间轴口径（纳入播放器管道领先+自校准夹紧、蓝牙延迟、耳机/扬声器手动微调与动画前瞻），并在 `At` 阶段后台预加载 `1.5 MB` 动态视频帧包、缩短第 4 幕爆发帧淡入至 `0.18s` 且 `u=0` 当拍以 `0.55` 高可见度直显，消除第 4 幕视频滞后约 1 秒的问题；
  - 修复播放器先发新曲时间轴再发新曲名时切歌过滤误扣 2 秒的竞态，并利用最近播放内存同版本已知时长为切歌首帧兜底识别（不伪造进度条），消除特效晚出；
  - 取消切歌进入 `Clock`/`Phi` 阶段的首帧硬 `SnapTo`，改由岛体弹簧平滑展开并与常规胶囊层 `0.24s` 交叉淡入淡出，兼容切歌转场、消除硬闪切与旧快照悬空。
- **修复纯音乐展开歌名流光逐词重复、切歌进度条消失与《Rrhar'il》开场判定线截断**：
  - 纯音乐展开卡片与胶囊歌名金色流光画刷改用 `BrushMappingMode.Absolute` 覆盖整段歌名跨度（并独立缓存避免跨控件串用），彻底消除多词英文歌名开启换行后按单个单词各自独立扫光的割裂现象；
  - `ActivityScheduler.IsSameVisual` 纳入进度条存在性跃迁（`Progress` 在 `null` 与有效值间切换必唤醒 UI），并同步收起无进度时的时间行，修复展开音乐卡切到下一首后旧时间轴被过滤导致进度条永久消失的问题；
  - 扩大 Phigros 版《Rrhar'il》开场判定线半长至 `600px`（由岛体 G3 轮廓干净裁切），修复开场向上扫动的判定线（`L1`/`L5`/`L6`）在胶囊中部截断的问题。
- **新增 Phigros 版《Rrhar'il》单曲专属五幕隐藏彩蛋与展开卡 φ 徽章**：支持全平台严格识别 Phigros 游戏版（排除原曲/加长版/翻唱），依次呈现 AT 17 开场双滑键时钟、平行右滑 `AT 17`、`13.895s` 重音起向下微展的 10 秒左缘无框动态视频与黑体发光台词（含 32 拍岛体律动与岛外放射光晕、末尾平滑淡出），以及 `02:10.105` 敲钟重音处居中亮起的黄色 `φ`；展开音乐卡片同步在右上角展示圆形 `φ` 徽章，非播放时段零资源常驻。
- **修复艺人/特殊曲目开场右滑展开末尾的高度回缩波动**：将 `ArtistIntroTitleSlideView` 展开阶段高度保持与开场高度（`58px`）严格一致，确保右滑展开与定格全程水平平行、零上下跳动。
- **播放时间轴、倍速与休眠同步修复**：
  - 修复全屏避让、息屏或锁屏超过 30 秒返回后将视觉暂停误判为系统休眠导致进度与歌词永久倒退的问题；改用真实系统休眠检测并完整接入 `PlaybackRate` 倍速外推与边界唤醒调度。
  - 完善 SMTC 小幅抖动阻尼与防倒走护栏（±350ms 阻尼收敛与零正向棘轮漂移，消除换句、重复回声与彩窗预展开边界二次触发；起播缓冲回零、短距离回拖、主动跳转关键帧回落及单曲循环无时间戳刷新均立即对齐），并修复切歌元数据与时长到达时序竞态、取消旧搜词竞态、并发拖拽跳转覆盖、同曲 `NCM-ID` 升级误判换歌及 AirPods 摘戴快速回戴续播失败。
- **WASAPI 管道延迟自校准加固**：修复 `AudioPulse` 冷启动与静音轮询偏置、偶数样本中位数偏大及跨播放器/切歌/跳转/切换输出设备残留待采状态的问题，并补齐网易云全变体识别与多语言免提设备识别。
- **多源歌词匹配、解析与译文对齐加固**：
  - 强化网易云搜索评分（硬拒纯音乐/降速/加速/现场/Remix 等版本冲突及有艺人时的超长时长错配）、非网易云路径保护 LRCLIB 已确认 `instrumental:true`、修复共享搜索任务取消毒化缓存及快速 A→B→A 切歌重试，修正 LRCLIB 400/HTML/缺时长响应分类。
  - 加固 YRC/TTML/LRC 解析与跨源译文对齐（MAD 门禁拒配不再回落未校验拼接、重复副歌采用最近邻锚点并保留无译文哨兵、行首连续时间标签锚定防行尾/行内标签吞字、同时间戳译文保真与稳定排序、TTML 前置 `x-bg` 起始时刻/韩文连写与重叠对唱 `runningMaxEnd` 清屏、YRC 仅制作人行与 BOM/词边界处理）。
- **界面进度、动效生命周期与设置落盘修复**：
  - 展开音乐卡片进度条与时间标签统一读取同一乐观/外推时间轴，消除松手回弹；修复纯音乐切回人声时歌词层透明残留、非彩窗回退歌名后旧歌词闪影、冷启动/关频谱时三艺人开场误播或重播、280ms 预展开窗口暂停黑屏、纯音乐跑马灯空转及视觉暂停残留动画重播。
  - 修复关闭设置窗口调用退出级 `Flush` 永久禁用配置防抖并遗漏挂起歌词偏移落盘的问题，补齐偏移输入框跨区域负号解析与蓝牙音箱手动微调合计展示。

<!-- notesEn: Adds a bilingual current-user Windows installer (Shima-Setup.exe) alongside the portable single-file Shima.exe and introduces Brotli-compressed auto-updates (Shima.exe.br, ~70 MB vs ~195 MB) with dual SHA-256 verification and automatic raw .exe fallback; adds an instant Hover Auto-Expand toggle in Settings (0ms enter expand / 0ms leave collapse), replaces the tray shelf pills with a 0% idle-CPU Hide Island switch (plus fixes stale focus highlight on tray reopen), and adds an on-demand 3-step animated NetEase Cloud Music SMTC guide at the bottom of Music & Lyrics; adds per-track lyric offset memory, stutter-guarded WASAPI pipeline latency calibration, six audio-reactive interlude stained-glass designs (including the classic Cathedral Window), and comprehensive playback timeline, playback-rate, multi-source lyrics parsing, and UI stability fixes. -->

## v1.5.0 — 2026-12-17

- **全面统一 Shima 架构与无缝兼容迁移**：统一项目解决方案、命名空间、程序集、资源 URI、脚本、CI 与文档标识为 `Shima`，同时兼容迁移旧版配置、DPAPI 剪贴板、最近播放、开机自启禁用状态、开始菜单快捷方式与跨版本单实例唤醒（保留旧版目录以便回滚，不覆盖已有 Shima 配置）。
- **全栈性能、帧率与常驻内存优化（Wave 0–3.4）**：
  - 引入系统电源/锁屏/息屏感知与全屏暂停渲染调度，后台与闲置时彻底消除无效轮询与重绘；背景对比采样、时钟精准边界唤醒、AirPods BLE、隐私状态监控、AGY 本地读取、音乐/歌词缓存与剪贴板/文件中转站均升级为低唤醒、零冗余分配与异步节流落盘。
  - 优化灵动岛与设置窗口渲染热路径（缓存文字排版、矢量路径与按 DPI 适配预览图解码、减少每帧堆分配与重复布局），同时保持全岛 120fps+ 丝滑体验。
- **桌面交互与视觉细节打磨**：
  - 收起态的标题、副标题和歌词在图标与右边界之间居中（显示频谱时以频谱左缘为界，胶囊宽度和两端位置不变）；同步修正纯时钟收起态时间与日期偏左问题。
  - 修复点击系统托盘图标展开灵动岛后不自动收起的问题。
  - 设置窗口顶栏新增暖米白同款「最小化」按钮（支持中英双语提示与读屏无障碍标签）。
  - 修复程序运行中替换单文件后，右键托盘可能打不开菜单、连续点击后闪退的问题；菜单组件加载失败时仍可展开、收起或退出 Shima。
- **音乐与动效修复**：
  - 修复网易云音乐 SMTC 停留 `Opened` 状态时无法持续显示实时播放卡片的问题：基于自身进程音频会话确认有声播放并立即切回实时曲目，不伪造进度或歌词；修正部分播放器暂停后回到时钟，再从岛上继续播放时进度条与歌词从头计时的问题。
  - 间奏彩窗瓣间珠在指针抵达后原位渐亮、两翼圆点随进度平滑长大，淡出星芒与光束随当次配色及深浅主题自适应，并移除主瓣伸展完成时额外亮起的内嵌小珠；修正花譜与初音未来开场时右侧歌名偏低的问题。

<!-- notesEn: Unifies the solution, namespaces, assembly, resource URIs, scripts, CI, and docs under Shima while seamlessly migrating legacy IslandX config, DPAPI clipboard history, recent media, startup state, Start Menu shortcuts, and single-instance wakeups; delivers Wave 0-3.4 full-stack performance, memory, and power-aware scheduling optimizations across rendering, backdrop sampling, BLE, privacy sensors, AGY reader, lyrics/media caches, and async shelf/clipboard persistence while preserving 120fps+ motion; centers compact titles, subtitles, clock, and lyrics cleanly between the icon and right edge (or spectrum bars); adds a warm-cream Minimize button to the Settings window header; fixes auto-collapse after expanding via the tray icon and tray right-click resilience after live single-file replacement; fixes NetEase Opened-state playback detection and pause-resume lyric/progress continuity; and refines interlude stained-glass fade colors and KAF/Miku intro title alignment. -->

## v1.4.4 — 2026-12-15

- **灵动点恢复经典细条**。前台和后台播放音乐时均保持 `68×8`，悬停即可展开。主胶囊和后台音乐小球的频谱保留。
- **音乐开场与展开徽章**。花譜换用「绯樱星轨」，初音未来换用「青瓷折光」，沿用原有的歌名滑出与歌词衔接。
- **间奏彩窗**。每段间奏从五款彩窗中等概率抽取一款，窗格和中心图案随播放进度变化。每片主窗提前一格由内向外延伸，指针到达时刚好完成，边缘小珠保持原位，指针抵达才亮起。同段暂停、拖动或展开再收起时保持原款。

<!-- notesEn: Dot mode keeps the classic 68 × 8 bar during both foreground and background playback. Hover to expand it. KAF and Hatsune Miku get new intros and matching badges on the expanded player. Each interlude picks one of five stained-glass designs and keeps it when you pause, seek or expand the player. Each pane finishes filling as the hand reaches it, and the rim lights up on contact. -->

## v1.4.3 — 2026-12-15

- **还原音乐律动条经典手感**：将 `AudioPulse` 有声采集轮询间隔 `ActivePollMs` 还原回 `v1.0–v1.2.4` 原版 `10ms`，恢复前几天自然跟拍的音乐律动幅度与起伏手感，同时保留 120fps 丝滑渲染与全部近期能力。
- **三艺人专属开场升级「H1 · 歌名滑出」编排**：花譜 K1 花开、初音未来 H2 星环零一与 Alan Walker AW-2 墨迹播完后，岛体宽高、开场字标位缩与主题色歌名共用同一条 `cubic-bezier(0.32, 0.72, 0, 1)` 曲线同帧舒展（全程保留右侧余量、绝不撞边回弹），歌名穿过紧贴歌手名右缘随动的 16px 柔边羽化遮罩滑出定格后平滑交接至常规胶囊/歌词，兼容超长标题省略号与短标题光学居中。
- **艺人主题色彩蛋、展开专属徽章与无标签纯音乐有机金色流光**：播放花譜（KAF）与初音未来（Hatsune Miku）曲目时，胶囊歌名 `CompactAgyMarquee`、歌词、V7-A 首句过渡、R1 回声、全三处律动条及展开音乐卡片自动切为专属樱花粉 / 冰蓝色并在标题行右侧呈现专属矢量徽章（普通曲目零占宽）；新增仅制作人行、`pureMusic`/`nolyric`、LRCLIB `instrumental:true` 与显式纯音乐后缀无标签纯音乐识别，并重构收起态与展开态纯音乐金色流光为首尾归零 C² 连续的有机随机节奏引擎（彻底消除换圈卡顿，暂停/收起 0% CPU）。
- **设置页音频延迟自定义引导与官网英文默认主页**：在设置页「音乐与歌词」页首新增「自由微调音频延迟 · 去调整 ↓」醒目引导条；`shima.miruku.tech` 根路径默认展示英文主页并支持顶部一键切换 `/zh/` 中文版（兼容 `/en/` 历史外链）。

<!-- notesEn: Restores AudioPulse active polling to the classic 10ms cadence from v1.2.4 so music spectrum bars recover their natural amplitude and rhythm while keeping 120fps rendering; upgrades the three artist intros (KAF K1, Hatsune Miku H2, Alan Walker AW-2) with the unified H1 song-title slide-out choreography (single cubic-bezier expansion, 16px feathered reveal mask, zero edge collision); adds KAF cherry-blossom pink and Hatsune Miku ice-blue music themes across compact title, lyrics, spectrum bars, and expanded cards with dedicated header emblems; adds unlabeled instrumental detection (credits-only lyrics, NetEase/LRCLIB flags, explicit suffixes) and replaces fixed-period instrumental gold sheen with an organic C2-continuous sheen engine (0% idle CPU); adds a prominent customizable audio timing banner in Settings and defaults shima.miruku.tech to English with /zh/ toggle. -->

## v1.4.2 — 2026-12-14

- **初音未来专属「H2 · 星环零一」开场动效**：切入并起播初音未来曲目时，灵动岛舒展至 `236×58` 胶囊画布，以高级制表盘美学顺时针点亮 48 道青瓷发丝微刻度、冰青月弧巡游归位、环心浮现纤细衬线 `01` 并缀以 2 点位山茶玫红宝石点，右侧明朝体「初音ミク」与轻体宽距「HATSUNE MIKU」柔和去模糊滑入，停留后平滑交接至歌名胶囊；并入统一三艺人开场生命周期（歌手优先仲裁、每首新歌仅播一次、深浅双主题自适应、点击展开即时让位），精准覆盖中文（`初音未来`/`初音未來`）、日文（`初音ミク`/`はつねみく`/`ハツネミク`/词边界 `ミク`）与英文（`Hatsune Miku`/`Miku Hatsune`/受保护独立词 `Miku`）并排除 `Miku Ito`/`Komiku`/`コミック` 等误匹配。
- **灵动点模式放音乐升级为「D3 · 悬空纯声波」实时律动条**：放歌且处于灵动点态时平滑淡隐胶囊底壳，直接在屏幕顶缘以 `68×14` 悬浮 11 根纺锤轮廓圆头频谱竖条（由 WASAPI 6 段实时 FFT 映射到 120fps 零堆分配平滑插值，11 根沿横轴连续呈现专辑主色渐变，按桌面背景明暗自动反转亮暗对比并附双层无模糊柔影）；支持后台放歌联动，鼠标悬停瞬间凝出底壳展开为完整胶囊，暂停或关闭频谱后自动归位静默 `68×8` 且保持 `0% CPU`。
- **重塑 B1 玫瑰彩窗退场动效为「V1 · 光虹展幕」**：消除原高刚度急刹硬灭与中段黑洞断层；彩窗顺时针 `+26°` 凝光收拢并点亮中央星芒后，化作水平鎏金彩玻光棱向两侧舒展，波前依次以中心展幕与柔焦收锐唤醒双语歌词、点亮封面教堂金环余晖与右侧频谱，深浅双主题自适应，0.74s 完播即释放 0% CPU。
- **设置页「关于 Shima」新增私密意见反馈卡片**：支持按「问题反馈 / 功能建议 / 其他」分类填写反馈、选填联系方式与可开关的脱敏版本号/系统环境摘要，无需登录账号即可经 `shima.miruku.tech/api/feedback` 私密投递至开发者邮箱；本地实时字数统计、防连点锁、限流/断网保留草稿与中英双语即时联动。
- **精简设置页「关于 Shima」版权与致谢区**：移除界面内第三方产品与上游项目说明卡片及外链按钮（开源致谢与 MIT 归属保留在仓库文档与 `LICENSE` 中），底部外链收整为三列等宽卡片（GitHub 仓库 / 官方网站 / MIT 许可证）。
- **统一全端落日海湾品牌图标**：替换设置窗口侧边栏顶标、关于页主标、窗口任务栏图标与托盘右键菜单顶栏图标为新版 Shima 落日海湾品牌图标，移除残留旧版黑胶囊绿点微标。
- **零大文件下载发版签验与云端独立校验工作流**：升级 `tools/verify-release.mjs` 支持 `--remote` 远程摘要校验并新增 `.github/workflows/verify-release.yml`，离线签名仅拉取数 KB 清单文件，完整的 192 MB 二进制流式 SHA-256 与 Sigstore 来源证明复核全移交 GitHub 云端机房独立完成。

<!-- notesEn: Adds the H2 Celestial 01 intro for Hatsune Miku with unified three-artist lifecycle arbitration and strict Chinese/Japanese/English matching; upgrades Dot mode playback to D3 Floating Naked Bars (11 backdrop-adaptive horizontal-gradient audio bars driven at 120fps with dual-layer soft shadow, instant shell hover solidify, background playback support, and 0% idle CPU); redesigns the B1 Rose Window exit into V1 Prismatic Unfurl (0.74s zero-gap transition); adds an accountless private Feedback card and streamlines the About credits layout in Settings; unifies the sunset bay brand icon across Settings and the tray menu; and introduces zero-download local release verification plus an independent cloud verify-release workflow. -->

## v1.4.1 — 2026-12-14

- **花譜（KAF）专属「K1 花开」开场动效**：切入并起播花譜曲目时，灵动岛舒展至 212×58 胶囊画布，五片粉蓝渐变花瓣错峰弹性绽开并伴随 -60° 回旋、雪白花心淡入与「花譜 KAF」去模糊滑入，停留后平滑交接至歌名/歌词；与 Alan Walker AW-2 统一艺人开场生命周期（歌手优先于曲名仲裁、每首新歌仅播一次、深浅双主题自适应、点击展开即时让位），精准覆盖中文（`花谱`/`花譜`）、英文（`KAF`/`ＫＡＦ`）与日文（`花譜`/`かふ`/`カフ`）并排除 `KAFU`/`カフェ`/`カフカ`/`百花谱` 等误匹配。
- **歌词与玫瑰彩窗自校准机制**：引入 `PipelineLatencyCalibrator`，在歌曲中段暂停续播时基于 WASAPI 首帧出声实测播放器真实管道延迟（严格过滤前奏/尾奏留白与单次缓冲异常，取 5 次滚动中位数并在 ±150ms 安全护栏内自动修正）；`ComputeNextTickDelayMs` 补齐彩窗开唱前 `280ms` 预展开边界精准唤醒，彩窗进度钟加入 SMTC 锚点阻尼收敛防抖防倒走；设置页自动延迟状态行实时展示「自动 + 手动 = 合计」与音频自校准修正量，杜绝耳机偏移无意叠加双扣。
- **自动更新国内/海外自动选路与秒级切换**：在 `UpdateService` 依据本地地区/语言/时区与清单可达性自动排序下载线路（国内直连环境优先 `shima.miruku.tech/download/` Cloudflare 镜像、海外或校园网白名单拦截官网时优先直连 GitHub Releases，任一线响应头超 10 秒自动切回另一线，并为仅含 GitHub 链接的旧清单自动补齐国内镜像候选）；`release.yml` 清单 `urls` 同步写入官网镜像与 GitHub 双链，Cloudflare 下载代理补齐 `Shima-arm64.exe` 白名单。

<!-- notesEn: Adds the K1 blooming artist intro for KAF with unified artist-intro arbitration and strict multilingual matching (Chinese 花谱/花譜, English KAF, Japanese 花譜/かふ/カフ with false-positive guards); introduces WASAPI first-sound pipeline latency self-calibration (±150ms rolling median), precise 280ms pre-open Rose Window wakeups, monotonic SMTC clock damping, and combined latency readout in Settings; upgrades auto-update downloads with domestic/overseas mirror selection, 10s response-header failover between Cloudflare mirror and GitHub Releases, and ARM64 mirror whitelist support. -->

## v1.4.0 — 2026-12-14

音乐与歌词体验迎来全面重构：新增多源逐字精准对时、主流蓝牙耳机自动延迟校准、五套专属音乐/歌词动效，并将全岛低帧率区域与启动链路全面升级至 120fps+ 丝滑高刷。

### 音乐与歌词动效

- **V7-A 字母磁吸重组**：歌名过渡到第一句歌词时，相同字符沿抛物线直飞重组；中/英/日跨语种或重合不足 3 枚时，自动挑选领航字在弧顶 3D 翻面并伴随四芒星芒变身落位，完播无缝交接。
- **Alan Walker 专属手绘开场（AW-2）**：切入并起播 Alan Walker 曲目时，灵动岛舒展至 212×58 墨迹画布，按真实钢笔停顿节拍手绘交叠 A + W 与外围未闭合呼吸细圆弧（每首新歌仅播一次，深浅双主题自适应，点击展开即时让位）。
- **B1 玫瑰彩窗间奏与 R1 重复回声**：≥ 10 秒已知间奏收圆绽放十二瓣玫瑰彩窗与双翼星光（修复网易云 YRC/TTML 句尾超长空白与无空行纯 LRC ≥ 18 秒间奏识别，开唱前 280ms 预展开且零重影零闪回）；连续重复歌词原地停留并扩散回声与 `×N` 弹性角标，完整兼容长歌词滚动态。
- **纯音乐「圣殿光棱 / 琉璃圣光」**：歌名驻留后柔和过渡为鎏金光轴、四角星芒、封面金晕与中英铭文（`I N S T R U M E N T A L` / `纯音乐 · 请欣赏`）；自动过滤 `[Verse]` / `[Chorus]` / `[Outro]` 等段落结构标记，并将中文纯音乐提示行自动翻译为英文单行。

### 多源歌词对时与耳机自适应

- **多源单一主时间轴歌词引擎**：网易云曲目优先匹配社区 CC0 精校逐字词库 **AMLL TTML DB**，未命中自动回落网易云逐字 `yrc`/`ytlrc` 与常规 `lrc`/`tlyric`；非网易云与兜底路径接入 ±3s 时长校核的 **LRCLIB**，并通过 MAD 锚点漂移守卫安全补全跨源译文；设置页新增当前歌词源实时状态行与独立开关。
- **主流耳机自动延迟校准与自动切换**：经硬件 VID/PID 与传输方式直识 AirPods 全系及 Sony / Bose / Beats / Galaxy Buds / Sennheiser 等耳机与有线输出，设置页新增「自适应耳机延迟」开关与耳机偏移一键「归零」按钮；新连入非免提耳机且当前为外放时自动切为默认输出（手动切回外放保留选择不反抢）。
- **播放链路稳定性加固**：恢复独立 110ms 换句前瞻与精准行边界唤醒；系统性修复多会话选播、旧封面追查、跨应用元数据清理、`-460` 主机级冷却与乐观进度跳转体验。

### 全岛 120fps+ 高刷与启动流畅度

- **全岛低帧率区域拉满 120fps+**：音乐频谱与右侧后台音乐小球由 `36fps` 升至 `120fps` 并新增零堆分配指数平滑插值（取消 27ms 节流、有声采集轮询收紧至 5ms）；移除全岛弹簧收尾半帧率降频、修正高刷屏分频取整防跌落、AGY 任务进度扫光接入 120fps、细化玫瑰彩窗步进消除超长间奏丢帧。
- **开机启动与唤出加速**：后台线程分片卸载启动期磁盘/COM/WinRT/BLE/音频枚举初始化，新增常规冷启与开机问候顶部微胶囊流体舒展动画，渲染首帧夹紧防跳帧，托盘弹层保活延长至 10 分钟。

### 系统与交互修复

- 修复 Windows 11 24H2/25H2 低电量触发系统自动省电后在电量卡无法关闭的问题（补齐 WNF `ForceOff(0)` / `ForceOn(1)` / `Auto(2)` 三态覆写）。
- 修复托盘右键菜单 `VisualTarget` 重入异常（异步投递与自愈重建）及玫瑰彩窗与右侧 AGY 旋转球并存时点击展开的递归崩溃。
- 取消启动时自动弹出 AirPods 耳机电量卡片，改为仅在运行期真正开盖或新连接时弹出。

<!-- notesEn: Major music, lyrics, and high-refresh release: adds a multi-source single-master lyrics engine (AMLL TTML DB, NetEase YRC/YTLRC, LRCLIB with MAD translation alignment) and automatic Bluetooth headphone latency calibration (AirPods VID/PID and mainstream RTINGS profiles with adaptive toggle, reset-to-zero, and auto audio switching); introduces five signature music animations (V7-A kinetic magnetic title-to-lyric transition, Alan Walker AW-2 minimalist ink intro, B1 Rose Window interlude with YRC/TTML/LRC gap fixes, R1 echo repeat with marquee support, and Cathedral Prism EN-3/ZH-3 instrumental pill); upgrades all sub-120fps island visuals (spectrum bars with zero-alloc 120fps smoothing, spring settle tails, AGY task sheen, and Rose Window stepping) plus async startup slicing and fluid bloom; fixes Windows 11 24H2/25H2 low-battery Energy Saver ForceOff override, tray VisualTarget re-entrancy, and AirPods startup silence. -->

## v1.3.2 — 2026-12-12

- 恢复灵动岛深浅主题切换时较柔和的渐变。切换窗口后仍会快速判断背景明暗，颜色确定后再平滑过渡。开启系统减少动画时继续采用快速切换。
- 隔离本地自检使用的岛体和上下文预览窗口，避免开发期间的模拟卡片盖住正在使用的桌面。

<!-- notesEn: Restored the gentler transition between light and dark island surfaces while keeping fast background detection and reduced-motion support. Developer self-tests now keep sample island and context preview windows off the visible desktop. -->

## v1.3.1 — 2026-12-12

展开时钟即可查看秒数、本地日期、UTC 偏移与时区城市。Shima 使用 Windows 的时区设置，无需定位。音乐与歌词页现在可以分别调节扬声器和耳机的歌词偏移，切换输出设备时自动切换。

### 桌面交互

- 设置页切换时直接合成前后两页，标题、导航与内容分层滑动。滚轮滚动采用平滑位移，主页预览可切换官网同款昼夜景色。支持系统减少动画选项。

- 音量控件从电池卡移到音乐卡。点击喇叭切换静音，拖动滑条或滚动鼠标调节系统音量，旁边显示百分比。仍可切换输出设备。
- 更新为落日海湾图标。开始菜单将指向当前程序的旧版 IslandX 快捷方式迁移为 Shima，并统一 Windows 应用标识。

- 时钟支持夏令时以及半小时、45 分钟偏移。修复小幅回拨后重复报时的问题。
- 拖动进度条时切歌会取消这次跳转。改进同名歌曲的歌词、译文、封面和播放历史匹配。
- AirPods 自动续播会核对原来的播放器、曲目和输出设备。耳机来源变化时重新识别佩戴状态，过期电量不再当作实时读数。
- 改进多屏全屏避让、跟随光标、隐藏时的渲染开销、读屏操作和系统减少动画支持。

### 数据与系统

- 退出 Antigravity 后停止显示运行指示和上下文浮窗，保留手动查看本地额度的入口。

- 剪贴板和文件中转站的保留时间互不影响。自动粘贴前会检查目标窗口和内容。修复历史文件被占用时覆盖旧记录的问题，清理失败可以重试。
- 设置保存失败时给出提示。新增分享副本导出，省略位置、显示器与账号信息。
- 省电阈值按原电源计划恢复。改进低电量提醒、音频输出切换、USB 插拔、网络切换和下载完成提示。
- AGY 任务浮层与上下文提醒更易查看，修复多账号提醒、隐藏与别名刷新、额度文件短暂写入不完整以及等长上下文更新的问题。
- 降雨时间和强度按当前这段雨计算。切换位置后取消旧请求，减少定位指示误报。

### 更新与官网

- 更新清单启用 Ed25519 签名校验。更新程序会等待新版完成启动，并限制网络停滞时间。
- [新版官网](https://shima.miruku.tech/) 保留昼夜过渡和灵动岛动画，支持手动切换演示、调整示例音量和查看本地时区。
- 本次提供 Windows x64 单文件程序。源码构建支持 Windows ARM64，更新程序会检查架构。

<!-- notesEn: Context pop-ups now close when Antigravity exits. Settings now use layered page transitions, smoother scrolling and an interactive day/night preview. The Windows app and Start menu use the same Shima identity. Volume controls now live in the music card. Drag the slider, use the wheel or mute the active output. Look for Shima and its new sunset icon in the Start menu. The expanded clock now shows seconds, date, UTC offset and the local time zone without requesting location access. Set separate lyric offsets for headphones and speakers. AirPods resume playback only in the original session. This release improves media seeking, clipboard and file retention, AGY account and context updates, multi-monitor behavior, power plan recovery and accessibility. Settings can be exported as a shareable copy. Updates verify signed manifests and wait for the new app to start. Try the live clock, music controls and day-to-night transitions on the bilingual website. This release includes a Windows x64 executable. Native ARM64 builds are available from source. -->

## v1.2.4 — 2026-12-08

新增 AGY 零插件原生上下文窗口占用与任务清单进度（首条社区 PR #4），全面优化内存占用与后台读盘功耗，重构主位权重与跳转防抖、右键工具栏收回与圆角投影，并加固本地数据安全与稳定性、系统减动效和无障碍支持。

### 新增与优化

- **AGY 零插件原生上下文窗口与任务清单进度**：特别感谢首位社区贡献者 [@the-snowpear](https://github.com/the-snowpear)（[PR #4](https://github.com/Miruku-H/Shima/pull/4) / Closes #3），新增任务浮层进度填充、悬浮 8 类上下文明细卡、触顶 ETA 预测与高水位里程碑提醒，并修复 WPF 进度条圆角裁剪与扩展卡片防打扰逻辑。
- **全面内存与功耗优化**：剪贴板图片无损 PNG 压缩与 96px 缩略图、AGY SQLite 覆盖索引/增量读取/目录缓存/WAL 防抖、环形光栅缓存与环形零分配音频缓冲、无媒体自动挂起、背景采样渐进退避及托盘弹层 30s 闲置释放（实测私有工作集 221→~75 MB、读盘降至 0.02~0.37 MB/s、UI 线程负载大幅下降）。
- **主位权重与跳转防抖重构**：音乐固定压过 AGY 主位、普通刷新不抢位、2.5s 同级冷却、手锁尊重与小球切回不冻词，修复 AGY 掉 10% 与里程碑横幅被遮挡/误吞问题。
- **右键工具栏交互与投影精修**：改用真实光标坐标检测，离开岛体与工具栏约 2 秒自动收回（0% 空闲开销），修复底部左右圆角投影裁切黑耳。

### 安全与稳定性

- **安全与持久化诚实性加固**：最近播放历史 DPAPI 加密落盘与自动迁移、本地 JSON 4 MB 读取上限、封面清理与存储统计目录联接点（ReparsePoint）防越界、临时读锁与损坏隔离、清空/保存/导入失败诚实反馈与原子回滚、最近播放后台写入代际屏障、拒绝空配置与保护部分导入未出现字段、保留跳过版本与导入热键冲突提示。
- **稳定性、系统适配与无障碍升级**：去除硬编码版本兜底、更新重拉失败自动重拉与双失败回滚旧版 + 7 天过期暂存清理、音频输出切换异步 MTA 不阻塞 UI、节电模式残留启动三态对账与一键恢复、媒体发布 `Interlocked` 重入闸门、`SafeFireAndForget` 异常诊断、单实例唤醒 ACK 握手、尊重系统减少动画（`ClientAreaAnimation`/`UIEffects`）、设置中心全页键盘导航与 `AutomationProperties` 读屏支持、Release CI 自动生成并校验 `update.json`。

<!-- notesEn: Added zero-plugin native AGY context window usage and task checklist progress (special thanks to first community contributor @the-snowpear in PR #4 / Closes #3) with task-pill fill, 8-category hover breakdown, ETA prediction, high-watermark milestones, rounded progress-bar clipping, and expanded-card non-intrusiveness fixes. Delivered broad memory and power optimizations (lossless PNG clipboard compression & 96px thumbnails, AGY SQLite covering index/incremental read/dir cache/WAL debounce, ring raster & zero-alloc audio buffers, idle media suspension, progressive backdrop sampling backoff, and 30s tray popup idle release: ~221 to ~75 MB private working set, 0.02-0.37 MB/s disk read). Reworked priority arbitration and jump debounce (music outranks AGY, regular refreshes yield, 2.5s same-priority cooldown, manual-lock respect, lyrics unfreeze on orb return, milestone visibility fixes), cursor-based right-click toolbar auto-retract (~2s, 0% idle) & bottom corner shadow clipping fixes, DPAPI-encrypted recent media history with 4 MB JSON caps, ReparsePoint traversal guards, atomic rollback/honest error reporting, update self-rollback & 7-day staging cleanup, async MTA audio switching, startup power-saver reconciliation, Interlocked media gates, SafeFireAndForget diagnostics, single-instance ACK handshake, system reduced-motion support, full Settings keyboard/screen-reader accessibility, and CI-verified update.json generation. -->

## v1.2.3 — 2026-12-07

新增多显示器与岛体缩放、全屏避让策略、右键工具栏自定义、音乐音源过滤与本地数据管理；同步升级设置页灵动岛同款弹簧切页动效，并将自适应黑/白岛过渡提速约 4 倍。

### 新增

- **多显示器策略与岛体缩放**：通用页新增「显示器定位」（主显示器 / 指定屏幕 / 跟随鼠标所在屏幕）与「岛体缩放」（`90%` / `100%` / `115%`），即时生效并支持多屏 DPI 独立适配。
- **全屏避让策略**：新增「自动避让 / 仅游戏避让 / 始终显示」三档全屏行为切换，兼顾观影、游戏与常驻提醒场景。
- **右键工具栏自定义**：支持在设置中自由调整右键快捷工具栏按钮的显示/隐藏与排列顺序，只保留高频入口。
- **音乐音源过滤与律动小球独立开关**：新增「忽略浏览器音源」选项避免网页音视频抢占音乐卡片，并提供「后台听歌右侧律动小球」独立开关。
- **本地数据管理与配置迁移**：新增本地数据分类占用查看、两步内联安全清空（无需弹窗打断）以及 JSON 配置文件一键导出/导入。

### 优化

- **设置页灵动岛同款弹簧切页动效**：切页升级为 `SpringValue` 物理弹簧驱动的快照交叉淡化与正反向错位滑移，配合左侧液态弹簧导航胶囊，交互质感与岛体保持一致。
- **自适应黑/白岛过渡提速约 4 倍**：重构采样与切换链路（220ms 常态采样 + 65ms 前台切窗即采 + 75ms 快速二次确认 + `780 / 55.86` 物理弹簧），跨深浅窗口切换几乎零迟滞。
- **开源协作文档完善**：补齐 `CONTRIBUTING.md` 贡献指南与 Pull Request 模板，规范本地构建、测试验证与提交检查项。

## v1.2.2 — 2026-12-07

空闲音乐页升级为上次播放播放器卡片，支持保存暂停进度、跨播放源冷启动唤醒续播及网易云关闭后精准恢复对应歌曲。

### 新增

- **空闲态上次播放播放器卡片**：未在播放音乐时，音乐页直接以与实时播放器完全一致的 `420×176` 卡片形态停留（88×88 G3 圆角封面、歌名/歌手、上次暂停进度条与时间戳、居中 `|<` / `▶` / `>|` 控件），优先定位到最近一次专用音乐播放器曲目；点击 `|<` / `>|` 可逐首翻阅历史记录，进入实时播放时零高度跳变丝滑衔接。
- **进度与歌曲 ID 本地持久化**：`RecentMediaStore` 新增暂停进度、总时长与来源歌曲 ID 持久化字段，暂停或会话断开时自动落盘当前播放位置，下次打开继续停在上次进度。
- **冷启动唤醒播放器与网易云精准续播**：播放器关闭后在岛上点击播放，Shima 会自动按本地路径、KnownFolder、商店应用 AUMID、注册表或开始菜单快捷方式拉起对应播放器，并在后台等待 Windows 媒体会话注册后自动补发续播指令；针对网易云音乐还支持通过歌曲 ID（含本机 `playingList` 只读反查）经 `orpheus://song/{id}/?autoplay=1` 冷启动并精准还原到对应歌曲。

## v1.2.1 — 2026-12-07

双源 AGY 账号去重合并、设置页账号管理与全屏/120fps 高帧率体验、自定义中转站留存时长、托盘菜单版本号与中英快切，以及命令期运行态与截屏恢复修复。

### 新增

- **设置页全屏模式与 120fps 高帧率优化**：设置窗口右上角新增全屏切换按钮（同时支持双击标题栏、`F11` 快捷键及全屏态按 `Esc` 优先退出），全屏时满幅无圆角铺陈并将内容卡片居中限宽；全局将 WPF 动画帧率提升至 120fps，配合 `ContentScroll` 120fps 弹簧平滑滚轮与 `BitmapCache` 阴影层缓存，切页与滑动丝滑流畅且空闲 0% CPU。
- **托盘右键菜单直显版本号与语言快切**：托盘菜单顶部品牌栏直接展示当前版本号（如 `v1.2.1`），并新增「语言 `EN | 中文`」暖米黄弹簧滑块，无需进入设置即可一键实时切换中英界面。
- **剪贴板与文件中转站自定义留存时长**：两组留存档位条新增「自定义 / Custom」档位，支持按小时或分钟自由输入留存时长（1 分钟 – 30 天），改动即时生效并落盘。
- **AGY 账号管理卡片与单项恢复**：设置页模块页升级为「已识别账号 (N)」暖纸卡片，直接展示当前活跃标识、配额摘要（无邮箱隐私）、短别名输入框与显眼删除按钮，已删除账号支持逐个点选恢复胶囊或一键全部恢复。

### 修复

- **双源 AGY 账号合并防丢失**：将 `agy-powertools` 原始邮箱规范为与 `shima-quota-sync` 同源的 16 位小写 SHA-256 哈希，改为双源按账号与配额桶逐项去重合并，热号取最新实时采样、未切换的历史备号完整保留，不再因切换新同步插件导致旧账号消失。
- **AGY 执行命令期间不掉运行态**：`AgyUsageReader` 改为扫描会话尾部 20 条步骤，并行工具或后台命令仍在执行（`status = 2`）即使排在较新已完成步骤之后也不再误判为空闲，杜绝执行命令时右侧提示消失、恢复思考后重复弹出横幅。
- **截屏结束不消失**：截屏冻结覆层（`ScreenClippingHost` / `SnippingTool` / `Snipaste` 等）期间不再触发岛体隐身，同时新增 `EVENT_SYSTEM_FOREGROUND` 前台事件钩子与隐藏态 200ms 快速复检，确保任意全屏退出后岛体瞬时恢复。
- **移除勿扰模式（Focus Assist）适配**：彻底移除 Windows 勿扰模式 WNF 监听与右侧勿扰轻提示横幅，保持体验纯粹克制。

## v1.2.0 — 2026-12-06

暖米黄宣纸风托盘菜单与设置中心全面重塑、后台听歌右侧音乐律动小球、剪贴板/中转站独立留存时长与 AGY 账号移出/恢复。

### 新增

- **后台听歌右侧音乐律动小球**：正在播放音乐、主岛不在音乐页（如查看 AGY 额度、时钟、天气或电池）且右侧分离槽位空闲时，自动弹出 `32×32` 独立黑/白自适应圆球，内嵌 6 频段封面主色实时 WASAPI 频谱律动条；右侧有 AGY 旋转小球、隐私点或快捷横幅时自动让位，空闲后丝滑回显；单击小球一键切回音乐主视图，暂停即自动收起保持 0% 空闲 CPU。
- **剪贴板历史与文件中转站独立留存时长**：在「设置 → 功能模块 → 剪贴板与文件中转站」新增两组暖米黄滑动档位条，支持独立配置剪贴板留存（`1h / 5h / 12h / 24h / 7 天 / 永久`）与文件中转站留存（`1h / 5h / 12h / 24h / 退出清空`），修改立即生效并在启动加载前应用；退出时若设为「退出清空」自动清理文件板。
- **AGY 账号移出与一键恢复**：在「设置 → 功能模块 → AGY 额度监控」中每个账号短别名旁新增移出按钮，仅在本地以不可逆盐哈希记录隐藏名单（绝不触碰外部插件文件、绝不存邮箱），移出后实时从岛体切换栏与通知中过滤并在移除当前活跃号时自动补位；底部提供「已移出 N 个账号 · 全部恢复」随时一键还原。
- **暖米黄宣纸风托盘菜单与设置中心全面重塑**：`TrayMenuWindow` 与 `SettingsWindow` 全 6 页升级为官网同款常驻暖米黄宣纸色系（`#F6F4EC / #FAF9F5 / #EFECE2 / #141413`）与衬线标题、等宽微标，带来顶部微呼吸迷你岛品牌微卡、弹簧浮白外观滑块、左侧弹簧滑动导航卡片、错峰卡片浮入与通用页实时互动迷你岛预览舞台。

### 修复与工程

- **测试与探针配置零污染护栏**：`AppConfig` 新增 `BlockDefaultPathWritesForTests` 护栏与 `PersistencePathOverride` 路径覆写，`WeatherProbe` 与 `AirPodsProbe` 全局开启防写保护并校验真实 `%APPDATA%\IslandX\config.json` 全程零触碰，彻底杜绝自检覆盖用户本地配置（如重置 `LyricsEnabled`）。
- **首次使用隐私说明强化**：中英 README 首段正下方及官网音乐、隐私与下载区均补充「歌词与天气默认关闭及开启路径」显眼提示。

## v1.1.1 — 2026-12-06

升级欢迎手写动画、免限流更新回落链与官网实时版本同步。

### 新增

- **升级后首启手写「Welcome to vX.Y.Z」动画**：通过应用内自更新重启或手动升级至新版本后，灵动岛启动时自动以流体手写体逐笔写出 `Welcome to vX.Y.Z`（适配任意版本号与深/浅双主题），播完自动回弹并保持 0% 空闲 CPU。
- **官网一键部署脚本**：新增 `tools/deploy-site.ps1`，发版后自动将 `site/` 与最新 `update.json` 部署到 `shima.miruku.tech`。

### 修复

- **免限流更新清单回落链**：`UpdateService` 依次尝试 `shima.miruku.tech/update.json`、`releases/latest/download/update.json` 与 `raw.githubusercontent.com/.../site/update.json`，彻底规避未认证 GitHub API 60 次/小时 403 限流及站点未部署时的 HTML 响应报错。
- **官网下载链接与版本日期实时同步**：`site/index.html` 改为每次加载实时校验 `./update.json`（含免限流回落），同步更新版本号、发布日期与下载按钮地址，确保访客始终下载最新版本。

## v1.1.0 — 2026-12-06

应用内零依赖自动更新、启动手写「发现更新」动画与独立额度同步插件支持。

### 新增

- **零依赖应用内自动更新**：优先匿名读取静态版本清单（`shima.miruku.tech/update.json`），失败自动回落 GitHub Releases API；严格校验受信任 HTTPS 域名与 64 位 SHA-256；优先下载 Brotli 压缩包（`Shima.exe.br`）加速传输并回落原始 `Shima.exe`；通过零脚本自替换（`--apply-update` / `--cleanup-update`）实现原子替换、最多 3 份备份轮转与校验失败自动回滚；默认启动自动检查（零遥测），可在设置关于页随时关闭或手动检查。
- **启动手写「发现更新 / Update Available」动画**：与首次启动 `Hello` 风格一致的中英双语矢量手写动画，点击即可直达关于页查看更新日志并一键更新；新增设置关于页更新卡片、更新动画预览与托盘更新入口。

### 改进

- **独立额度同步与 100% 满额池支持**：`AgyQuotaProvider` 同时监听 `shima-quota-sync`（主目录）与 `agy-powertools`（回落目录），按采样时间择优并同刻优先 `shima-quota-sync`；支持未消耗 100% 额度池（`resetTimeMs: null`）与 5h 回满提示；同步工具入口指向独立开源组件 [Miruku-H/shima-quota-sync](https://github.com/Miruku-H/shima-quota-sync)。
- **发布流水线与官网同步**：发布工作流自动产出 `Shima.exe.br`、双产物 `SHA256SUMS.txt` 与 `update.json` 并同步官网清单；新增 `tools/release.ps1` 版本校验脚本；官网与说明文档同步更新隐私说明。

## v1.0.2 — 2026-12-05

第二轮审查修复版本，主要修正真实功能缺陷。

### 修复

- **剪贴板历史**：按类型分别限额（文字 / 文件 30 条、图片 10 条），截图不再冲掉文字历史；时间戳改用 UTC，重启后保持原顺序。
- **全屏避让**：无边框 / 浏览器全屏（QUNS_BUSY）及铺满显示器的前台窗口也会避让，不再盖住视频和游戏。
- **点击穿透**：非活动感应区完全透明，不再吞掉附近其他程序的点击。
- **启动容错**：启动第二阶段出错时仍保证托盘可用或报错退出，不会无法退出。
- **文件中转站**：关闭后不再接收拖放。
- **天气**：预警按北京时间正确判断时效（海外电脑不再丢预警）；降雨图高亮不再提前一格；自动定位结果立即保存。
- **歌词**：接口返回非 JSON 时退避重试，不再永久缓存为"无歌词"；保留 LRC 空时间戳，间奏 / 尾奏不再停在上一句；偏移滑块防抖。
- **开机自启**：识别并修复任务管理器中的"已禁用"状态。
- **省电**：原电量阈值持久化，重启后关闭不再写错。
- **AGY 用量**：SQLite 忙 / 半读结果不再被缓存。
- **热键**：拒绝仅带 Shift 的组合键。
- **提示**：静音等侧边提示在所有形态下可见。
- **切歌**：快速切歌不再闪旧快照；最近播放封面改为后台解码。
- **设置窗**：按所在显示器限制尺寸；Alt+F4 关闭前先提交未保存的输入。
- **AirPods**：左右耳图标对调修正。

### 工程

- `pack.ps1 -Output` 增加删除保护（拒绝盘符根、仓库根及上级、用户目录）；仅 `-Deploy` 时才结束正在运行的进程。
- 发布工作流：产物统一命名为 `Shima.exe`；CHANGELOG 小节为空时回退默认文案。

## v1.0.1 — 2026-12-04

以稳定性、隐私与发布可信度为主的修复版本。

### 隐私

- **剪贴板历史隐私**：跳过密码管理器标记为敏感 / 不入历史的剪贴板内容；落盘的剪贴板文本改用 DPAPI（当前用户）加密保存；功能可在设置中关闭。
- **定位隐私**：上报 Nominatim 反查前将坐标四舍五入降精度，并携带规范的 User-Agent。

### 配置与数据可靠性

- **配置不再被覆盖**：配置文件被占用 / 读取失败时不再用默认值覆盖原文件；枚举字段宽松解析（未知值回落默认而非整份作废）；设置变更防抖合并保存；原子写入改为落盘刷写（flush to disk）后替换，断电不丢配置。
- **文件中转站安全删除**：清理暂存副本前校验路径位于中转站目录内，杜绝误删外部文件。

### 线程安全

- AGY 账号别名改为快照读取；修复调度器卡片关闭（dismiss）竞态；单实例退出时的关闭顺序修正；UI 线程可恢复异常不再直接终止进程。

### 媒体链路

- 修复刷新丢失、WinRT 调用超时挂死、事件处理器重复注册；歌词请求失败指数退避；封面图下载限制主机与体积；拒绝从 UNC 路径启动播放器 / 打开文件。

### AirPods

- BLE 监听异常后自动恢复；改用被动扫描（不主动发送扫描请求），降低功耗与射频占用。

### 功耗

- AudioPulse 无声时自动空闲；隐私指示点轮询降频；AGY 探测改为按需进行。

### 渲染

- 跑马灯改由主渲染循环驱动；加载转圈（spinner）修正；几何对象冻结（Freeze）减少分配；频谱绘制修正；托盘图标按 DPI 生成清晰尺寸。

### 工程化

- CI 加固：最小权限、同分支并发取消、Actions 固定到提交 SHA、SDK 由 `global.json` 锁定；新增 `Directory.Build.props`（确定性构建）。
- 新增标签触发的发布工作流：构建前跑全部自检，产出单文件 `Shima.exe`、`SHA256SUMS.txt`，并附带 GitHub 构建来源证明（build provenance attestation）。
- `WeatherProbe` 自检改为跑完全部套件再汇总，任一失败即返回非零退出码。
- `tools/patch-agy-powertools-quota.mjs`：备份与原文件哈希绑定，恢复前校验；20 秒强制轮询改为 `--force-poll` 显式开启。
- 官网改用系统字体栈，不再请求 Google Fonts。

## v1.0.0 — 公开版演进总览

### 外观与流体体验

- **自适应深 / 浅双主题**：支持「自动 / 深色 / 浅色」三段外观；自动模式实时采样顶部屏幕明暗，浅底呈现深黑胶囊、深底自动切换柔白浅色岛。
- **首次启动双语手写动画**：原创矢量手写 **hello → 你好 → Shima** 品牌定帧动画，后续仅在开机自启时轻声问候。
- **高帧率与低空闲功耗**：原生支持高刷流体弹簧形变，静止后自动摘除渲染循环保持极低空闲占用；修复惯性滚动掉帧与高卡片收起尾帧闪烁。
- **全应用实时双语（English / 简体中文）**：设置中心、自绘 G3 托盘菜单、右键工具栏、主岛卡片及各 Provider 均支持运行时即时切换，无需重启。

### 硬件与系统感知

- **AirPods / Beats 原生 BLE 接入**：基于 WinRT BLE 广播解析开盖弹窗、左耳 / 右耳 / 充电盒三栏电量与连接提示（零第三方驱动）；内置已连接型号过滤与同型号临近设备冲突自动撤防机制。
- **原创 24×24 硬件轮廓矢量图标库**：手绘原创 24×24 矢量贝塞尔路径覆盖全系列 16 款 AirPods / Beats 型号（10 大轮廓族），支持外部 `airpods_icons.json` 热加载覆盖。
- **入耳检测自动暂停与恢复**：解析佩戴状态并在摘下时暂停媒体、60 秒内重戴自动恢复，具备防抖与本机已连接守卫。
- **独立分体式硬件隐私指示点**：摄像头（绿）、麦克风（橙）、定位（蓝）独立分体气泡，监听系统隐私注册表状态并支持短时防闪烁保持。
- **一键省电模式**：Win11 零轮询电池/节能状态监听与电源卡片一键开关。
- **右侧事件驱动轻提示**：覆盖大小写/麦克风静音、屏幕亮度、浏览器下载完成定位、省电与勿扰状态、网络断连/受限/重连与切换、U 盘插拔与安全弹出、音频输出设备一键切换。

### 媒体与逐句歌词

- **系统媒体与最近播放**：多会话同源择优接管、悬停进度条精准 Seek、无播放时展示最近播放历史快速唤起、暂停静默平滑回落至时钟。
- **逐句歌词与译文（默认关闭，需手动开启）**：无缝单向循环跑马灯与动态边缘羽化遮罩、LRC 偏移与元信息过滤、IPv4 优先双栈快速请求与封面超时解耦。

### 效率工具

- **剪贴板历史卡片**：岛内自适应展开卡片，支持左键回填至原窗口、右键复制、图片去重、拖出使用与惯性滚动。
- **临时文件中转站（File Shelf）**：拖入暂存、拖出投放至其他应用、5 小时 TTL 自动清理暂存副本与二次确认一键清空。

### Antigravity（AGY）额度与本地活动监控

- **100% 本地只读解析**：支持纯本体零插件本地活动监控（实时活跃会话数与 7 天用量统计），并在安装外部同步数据时展示双池 5h / 7d 额度、倒计时与多账号短别名切换；邮箱字段不展示、不落日志。
- **流畅刷新与状态联动**：基于视觉指纹差分与柔和快照淡入更新，活跃会话自动切入、停机自动回落时钟，并支持紧凑悬浮任务浮层。

### 可靠性与工程化

- **单实例跨进程唤醒**：二次启动自动置顶展开现有实例，支持异常退出后互斥锁恢复。
- **配置与诊断保障**：原子化配置持久化（损坏自动备份恢复）、本地崩溃日志轮转（`%APPDATA%\IslandX\`）、独立天气灾害预警持久化去重。
- **单文件打包与自检体系**：`tools/pack.ps1` 支持自包含单文件打包、SHA-256 校验与 `-Deploy` 历史备份自动轮转（默认保留 3 份）；内置 `WeatherProbe` 与 `AirPodsProbe` 离线确定性自动化自检套件。
