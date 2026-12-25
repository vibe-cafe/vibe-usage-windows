# macOS ↔ Windows 对齐说明 (Parity Notes)

本项目以 `vibe-usage-app`（macOS, SwiftUI）为功能与视觉基准。本文档记录 1:1 对齐的映射关系与少数平台差异，最近一次按 macOS 0.8.0（`5d786c6`）核对是 2026-11-25（Cursor 单独登录按同期的 macOS 实现和《Cursor-加密凭据-方案》第 3 节文案，2026-11-26）；文中写明「Windows 尚未跟进」的，是两端还没对齐的部分。

## 视觉常量（源自 Swift 源码，落在 `tailwind.config.cjs`）

| Token | 值 | Swift 来源 |
|---|---|---|
| 面板尺寸 | 520×620，圆角 12（Windows 为默认尺寸，窗口可调整，见「平台差异」11） | `MenuBarController.panelWidth/Height`, contentView cornerRadius |
| 背景 | `#0A0A0A` | `Color(white: 0.04)` |
| 卡片 | bg `#171717` / 边框 `#292929` / 圆角 4 | `Color(white: 0.09/0.16)` |
| 文字 | `#FFFFFF` / `#A1A1A1` / `#616161` / `#808080` | `.white`, `white: 0.63/0.38/0.5` |
| 费用绿 | `#33CC80` | `(0.2, 0.8, 0.5)` |
| 活跃蓝 | `#6199FF` | `(0.38, 0.6, 1.0)` |
| 更新链接蓝 | `#66B3FF` | `(0.4, 0.7, 1.0)` |
| 清除红 | `#FF6B6B` | `(1.0, 0.42, 0.42)` |
| 配额条三段色 | `#D9D9D9` / `#F59E0B` / `#F04545`（<70 / 70–90 / ≥90） | `ProgressBar.color(for:)` |
| Donut 色板 | `#3B82F6 #0FBA83 #F59E0B #F04545 #8C5CF5 #ED4D99`，其他 `#525252` | `DistributionChartsView` |
| 开启动画 | 220ms `cubic-bezier(0.22,1,0.36,1)`，scale 0.9→1 + y4 + 70% 淡入 | `animateOpen` |
| 关闭动画 | 140ms `cubic-bezier(0.5,0,0.9,0.4)`，scale→0.94 | `animateClose` |
| 展开动画 | 「› 详情」和「› 其余 N 个」走同一条弹簧（时长 0.2 s、回弹 0.15，约 0.28 s 停稳）：盒子淡入淡出，箭头转 90°，面板远离任务栏的那条边从点击那一刻起跟着同一条弹簧走；工作区放不下时，「其余」的顶边先跟着盒子长到工作区边上再停住，下面的内容在碰边以前不动；没停稳又点同一个，从屏上的高度和速度掉头，点另一个则从静止起步 | `ModernPanelMotion.disclosure`（`Spring.snappy(duration: 0.2)`）、`PanelHeightAnimator`、`ModernDisclosureChevron` |
| 面板时钟 | 面板开着时从打开那一刻起每 30 秒走一次：页脚「上次同步 N 分钟前」原地换字；订阅配额按新时间重算，进度三角原地移动，朗读文字和开着的浮层跟着换，控件不换，键盘焦点、讲述人、悬停和展开中的「其余」都不受影响；配额卡显示的东西变了形状（某个窗口过了重置时间、提醒出现或消失）时，像收到新读数一样处理：变了的行在原行里重画行内，只有卡片框架变了才重画这张卡（「其余 N 个」收起时，里面各行只算角标、朗读名和是哪几家）。近期消耗不按时钟刷新，24H 曲线和「现在」那一格等下一次数据变化（自动同步、切周期）才前进；过午夜立即显示新一天的加载态并重读所选周期。经典面板同样到点只改文字（页脚「上次同步: N 分钟前」、额度的经过时间条和悬停文字），和冻结的 Tauri 面板 React 重渲染一样不换控件；它的用量部分到了新的整点时只重画用量部分（页头、额度区和页脚不动，额度上开着的悬停提示不关）；过了午夜，已登录时按切换周期的方式重读所选周期，整块重画（悬停提示会关） | `ModernSyncStatus`、`ModernQuotaCardBody` 的 `TimelineView(.periodic(from: .now, by: 30))`；过午夜靠 `NSCalendarDayChanged` |
| 后端事件 | 每个事件只更新读它的那一块，控件不换：同步状态只改页脚（同步那一行在原处重画，「更新数据」原地改字、等待状态和提示）；额度读数只改订阅配额（读数变了的行在原行里重画行内，其余行只跟时间，「刷新额度」原地切转圈；订阅增减、换顺序、选中变化、「其余 N 个」的角标或内容变化才重画这张卡）；更新提示只重画页头；设置按前后真正变了的内容决定（显示模式、区域只动配额卡，启用的订阅动配额卡和近期消耗，「显示订阅配额」开关动整个面板，和面板无关的设置不动面板）；用量和活跃时长的读数（以及读取失败）只改近期消耗里的数字：四个数字按钮原样保留、原地换数和朗读名，曲线那块换新（悬停中的那一格重新挂上），详情盒里 AI 工时原地换字、变了的分布原地重排（「其余 N 个」按钮保留，展开中的列表跟着换、滚动位置保留）；周期、筛选、订阅小标签、「› 详情」、Token/费用都不换；只有卡片的框架变了（周期、筛选、筛选条的名字、订阅小标签、大数字、单位、分布指标、详情盒开着与否）才重画这张卡，读数到来时展开或收起的动画还没停也照旧重画。打开中的筛选菜单在显示的选项变了时原地重画（键盘停在同一行；终端和模型行按在列表里的位置认，列表增减行时键盘停在同一位置；子菜单的滚动位置保留）；开着「时间」子菜单时不重画（它的列表不读读数，拿走日期框会把输入到一半的日期提交掉），等下一次重画再跟上。账号状态、样式切换和外观（浅色、深色、跟随系统）切换整面板重画。「刷新额度」等待时原地变成不可点；点它（鼠标、回车或讲述人）时键盘焦点在它上面，Windows 会把焦点交给下一个控件，等它重新可点时焦点回到它（这期间用户自己挪过焦点就不动；接手的那一行不亮、不挂浮层）。「更新数据」等待时不变成不可点，键盘留在它上面（见下文页脚一行）。经典面板：页脚同样原地改，页头只重画页头，额度读数在额度区里原地改（各张卡的数字、进度条、悬停提示、转圈和记录时间原地换，开着的悬停提示不关；某个标签的字或某张卡的样子变了只重画那一个，这张卡上开着的悬停提示会关，Mac 只要那一行还在就不关；订阅增减、换顺序、换显示模式、错误行出现或消失才重画额度区；换前排（点标签、滚轮、拖动卡片条）只移标签高亮、滚动卡片条，不重画卡片，照 Mac 只有用户自己滚动才改前排、滚到最右边时前排是最后一张，点最后一张卡的标签前排就是它）；卡片条能用鼠标按住拖动（照冻结的 Tauri 面板 `finishCardsDrag`），松手时按松手位置定前排、再吸附到最近的卡片，没拖过 4 DIP 的按下不改前排；从卡片里的按钮（重试、另有 N 项、登录卡片）上按下不会拖动，按钮照常能点，用量读数只重画用量区（页头、邀请条、额度区、页脚不动） | SwiftUI 按读到的状态刷新：`ModernSyncStatus` 读同步状态，`ModernQuotaCard` 读 `quotaPanelDisplay`，页头读 `availableUpdate`，`quotaCardProviders` 配额卡和近期消耗都读；`ModernRecentUsageBody` 只在读完次数、加载中、周期、筛选、账号、面板打开次数（`presentation`）变了时重算数字和曲线，`RecentUsagePlot` 以 `.id(hero)` 保留悬停，`ModernDetailsGrid` 的 `openRemainder` 跨读数保留 |
| 标题栏 | 两个窗口都固定深色（`tauri.conf.json` 的 `theme: "Dark"`，设置窗口的恢复建窗代码同样设置），Windows 浅色主题下也不会出现一条白色标题栏 | 面板无边框深色；设置窗口 `NSAppearance(named: .darkAqua)` |
| 品牌图形 | 单色，开启用 `#E9E9E9`、未开启变灰（面板图标行 45% 不透明度，设置里 `#9C9C9C` 再乘 72%）；面板图标行、卡片标题、设置共用 | `ProviderGlyph`，`SettingsTheme.text` / `secondaryText` |

聚合口径（`src/lib/aggregate.ts` ↔ Swift 各 View 的 filtered/chartData）：

- 总 Token = input + output + reasoning + cachedInput + cacheCreation5mTokens + cacheCreation1hTokens（`computedTotal`，旧数据缺少的缓存写入项按 0 算）
- 趋势图 Token 三段堆叠为 output + reasoning（白 0.9）、input + 缓存写入（白 0.5）、缓存读取（白 0.24）
- 自定义日期按本地日历选整日。Windows 的用量和活跃时长来自同一份 `/api/usage` 响应，请求携带选择日期时的 IANA 时区，以及起始日零点至末日次日零点前 1 毫秒的 UTC ISO 时刻（macOS #119）。
- 模型筛选**不作用于 sessions**（活跃时长）— macOS 既有行为，保持一致
- 「今天」与「24H」同拉 `days=1`，仅客户端 midnight cutoff 不同（菜单栏/托盘统计同样应用 cutoff）
- Donut Top6 + 其他；空维度值显示「未知」

## 组件映射

| macOS (Swift) | Windows (React/Rust) |
|---|---|
| `PopoverView` | `PopoverApp` + `DashboardView` |
| `RateLimitCardView` | `components/RateLimitCard.tsx` |
| `FilterTagsView` | `components/FilterTags.tsx` |
| `SummaryCardsView` | `components/SummaryCards.tsx` |
| `BarChartView` | `components/TrendChart.tsx`（自绘 div 堆叠条） |
| `DistributionChartsView` | `components/DistributionGrid.tsx`（自绘 SVG donut） |
| 长名字 `.truncationMode(.middle)` + `.help()`（分布图例/筛选选项，同前缀项目名区分信息在尾部） | `components/MiddleTruncateLabel.tsx`（head 截断 + tail 6 字符不收缩 + `title` 悬浮全名；两段都 `whitespace-pre`，否则拆分处的空格会被 flex 子元素吞掉，显示成「Gemini 4Carbon」） |
| `SettingsView`（NSWindow 700×460，宽度固定、可以拉高，深色，左侧边栏七页：通用 / 外观 / 订阅配额 / 用量来源 / 数据同步 / 数据目录（高级）/ 关于） | `SettingsApp`（独立 WebView 窗口，默认 460×620、可调整；仍是改版前的单页竖排：数据同步 → 订阅配额 → 隐私保护 → 常规 → 数据目录（高级）→ 测试诊断（仅测试构建）→ 关于 → 危险操作。Tauri 版冻结，不跟进；原生外壳的七页见「原生外壳」一节） |
| `SettingsQuotaStatus.status` / `AppState.quotaWarningSnapshot` | `SettingsApp` + `lib/quotaProducts.ts:quotaProductStatusText`。启用且刷新结束后显示读取原因短词。有数但暂停时也显示「已暂停」。设置窗口只读面板内存快照，监听 `rate-limits-updated`。ZCode 行保留按区域的 Key 配置状态。 |
| `AppState`（面板和设置共用一份内存状态） | `state/AppStateContext.tsx` + Rust `AppCtx`。面板和设置是两个 WebView，各存一份设置，靠 `settings-updated` 事件跟上对方；设置窗口改开关时在最新那份上改，不会把面板刚拖好的图标顺序冲掉（#53） |
| `APIClient` | `services/api_client.rs` |
| `SyncEngine`（内置 Node 跑 `cli-bootstrap.mjs`，120s） | `services/sync_engine.rs`（内置 Node 跑同一份 `cli-bootstrap.mjs`，120s，CREATE_NO_WINDOW） |
| 设置中的隔离运行时目录（Codex / Grok / Antigravity） | 原生文件夹选择器 + 同一组 CLI `config roots/add-root/remove-root` 命令 |
| `SyncScheduler`（30 分钟） | `services/scheduler.rs` |
| 八产品订阅配额目录与任意数量选择 | Codex / Claude 原生适配；Kimi / ZCode / Grok / OpenCode Go / Antigravity / AGY 使用版本化 typed CLI bridge（OpenCode Go 的凭据读取由内置 CLI 负责：2.x 凭据表 → 1.x `auth.json` 回退；Antigravity 由 CLI 启动用户已登录的 `agy` 读取，Windows 额外查官方默认安装位置，见 `docs/SUBSCRIPTION_QUOTAS.md`「Antigravity / AGY 探测约束」）；Cursor 同样走 CLI（`quota fetch --product cursor`，与 macOS 0.7.4 起一致；有单独登录时凭据经标准输入递给 CLI，见 `docs/SUBSCRIPTION_QUOTAS.md`「Cursor 探测约束」） |
| `RateLimitCardView`：`QuotaTabStripView`（整目录图标 Tab：已开启的单色图形在前、未开启的变灰在后、可拖动排序、最右齿轮进设置、已启用但非 ok 加琥珀点）+ 一行两张 240px 卡片横滑，Tab 与横滑双向联动（点 Tab 滑过去、滑动时高亮跟随前缘卡片）；卡片只属于已启用产品，全部关闭时只剩图标行 | `components/RateLimitCard.tsx` + `components/QuotaTabStrip.tsx`：同一模型（HTML5 拖放排序、前缘卡片经滚动位置判定、`quotaTabOrder` 顺序与 `quotaProductOrder` 持久化、齿轮调 `open_settings_window`） |
| `RateLimitCardView.allRows` 的 Codex 5h 占位行（`fiveHourNotEnforced` 或 Pro / Prolite →「不限额」，否则「近 5 小时无活动」；维护者 2026-10-24 定）与 `expectsFiveHourWindow` | `lib/quotaProducts.ts:codexFiveHourPlaceholder` / `expectsCodexFiveHour`（同一规则；Windows 原先显示「官方当前未启用」，已对齐） |
| `RateLimitCardView.emptyStateText` / `authorizationText` | `lib/quotaProducts.ts:quotaEmptyStateText` / `quotaAuthorizationText`。六种 CLI 空态、登录缺失与失效、首次占位和未知原因的卡片文案逐字对齐。 |
| `ProviderRateLimit.Source` / `ProviderRateLimit.LiveFailure`（卡片的实际来源和固定失败原因，一键诊断 1a） | Rust `RateLimitSource` / `RateLimitLiveFailure`（同一组代码，另加 Windows 独有的桌面端记录四种原因和凭据管理器）+ `lib/quotaProducts.ts:quotaFailureText` / `quotaProvenanceText`（文案与显示规则一致，见 `docs/SUBSCRIPTION_QUOTAS.md`「失败原因和来源」） |
| `RateLimitCardView.header`（名称旁琥珀色「重置券 ×N」小胶囊；卡片底部不写「数据截至 N 分钟前」，维护者 2026-10-24 删掉，嫌吵） | `RateLimitCard.tsx` 的 `ProviderCard` 同样；Windows 只在数字来自 Claude 桌面端记录（可能落后于账号）时，在底部多写一行「记录时间」，macOS 没有这一行 |
| `ProviderGlyph` / `RateLimitCardView.ProviderIcon`（Lobe Icons 单色图形，八家都有，包括 Antigravity / AGY；绘制尺寸 `size × 18 / 22` 再乘各家的填充比例；设置表格里 22 的格子画 18，未开启再降到 72% 不透明度） | `components/ProviderIcon.tsx`（同一份 SVG 路径数据和比例，`fill-rule: evenodd`；Lobe Icons 的 MIT 声明在 `THIRD_PARTY_NOTICES.md`，和 macOS 一样随安装包分发） |
| ZCode 两区域 Key | BigModel / Z.ai 分开存入 Windows Credential Manager；只向明确选择的区域请求注入 |
| Cursor 单独登录（设置里 Cursor 一行：未登录 + 登录 / 等待（含邮箱确认提示）/ 邮箱 + 退出 / 已失效 + 重新登录（旁边次要的退出），不带说明文字；Vibe Usage 自己的钥匙串条目；每次启动 CLI 用 `--cursor-login-stdin` 递凭据；到期前 7 天 `login cursor --refresh`；卡片 `signIn` 两个空态点开设置。2026-11-25 维护者批准，macOS 由同期 PR 实现） | `services/cursor_login.rs`（登录、续期、被拒后续期一次、失效、退出、检查 CLI 支不支持）+ `services/credential_store.rs`（Credential Manager 读写，和 ZCode 共用；条目 `ai.vibecafe.vibe-usage.windows/cursor/login`，超过单条 2560 字节时分条）+ `lib/cursorLogin.ts`（文案与 macOS 逐字一致）+ `RateLimitCard.tsx`（`signIn` 空态，整张卡片打开设置的 Cursor 一行）。见 `docs/SUBSCRIPTION_QUOTAS.md`「Cursor 探测约束」 |
| `RuntimeDetector` | `crates/core/runtime.rs`（Windows 路径 + 捆绑 node 兜底） |
| `CodexRateLimitReader` | 原生版的实时读取和日志回退共用同一个 Codex Home。回退从每个会话的文件尾以 256 KiB 分块查找最后一条额度记录，再按事件时间跨文件取最新值。缺少有效事件时间时取文件修改时间，与 Mac 一致。见 `crates/backend/src/services/codex_usage.rs`、`crates/core/src/rate_limit/codex.rs`。 |
| `CodexUsageAPI` / `RateLimitCoordinator`（Codex 实时额度） | 原生版从第一个 TOML 表头前读取 `chatgpt_base_url`，支持行尾注释。Windows 也支持单引号；配置地址无效时停止本次实时读取，仍读会话日志。与 Mac 一样，按账号 ID 和完整额度接口地址的 SHA-256 摘要复用快照，冷启动可先显示缓存。关闭卡片会丢弃本轮尚未返回的额度，保留上次保存的快照。没有账号 ID 时，实时数字只在本轮逐组发布及结束时显示。每个窗口保留到重置，整份快照最多保留 7 天。实时读取暂时失败时，显示较新的有效日志或匹配快照，并注明来源和失败原因；都没有数字时显示「重试」，点击只刷新 Codex 一轮。 |
| Claude 模型周额度（macOS #118 的 `modelScopedMeters`）、Opus / Sonnet 周窗口和额外用量 | Windows 的 Rust 层从 Claude Code 实时回复和缓存解析 Fable 等模型周额度，原生版还照 macOS 读 `seven_day_opus`、`seven_day_sonnet` 和 `extra_usage`（映射方式见 [SUBSCRIPTION_QUOTAS.md](SUBSCRIPTION_QUOTAS.md#claude-探测约束与-macos-逐项一致)）。经典卡片照 macOS 经典显示 5h、7d、Opus、Sonnet、「额外」，不显示 Fable；新版面板照 Mac 新版显示 5h、7d、Fable、Opus、Sonnet、「额外」（`native/src/VibeUsage.App/Panel/QuotaCard.cs`，#95）。「额外」是花费占月度上限的百分比，和 Mac 一样不显示金额。冻结的 Tauri 版不读后三项。 |
| `ClaudeUsageProbe`（Claude Code stdio `get_usage` 探测）+ `ClaudeUsageCache` | `src-tauri/src/services/claude_usage.rs`（探测参数与请求体与 macOS 逐项一致，见 `docs/SUBSCRIPTION_QUOTAS.md`「Claude 探测约束」）+ `crates/core/claude_code.rs`（候选程序：与 `discoverBinaries` 一样查 PATH，npm 的 `claude.cmd` 解析到它调用的 `claude.exe` / `cli.js`，不经 cmd.exe；跳过 `WindowsApps` 里旧版 Claude 桌面端的 `claude.exe`；macOS 最后还会试 Claude Desktop 自带的 Claude Code，Windows 尚无此项）+ `crates/core/rate_limit/claude_desktop.rs`（Desktop 记录；macOS 也读桌面端的 `plan-usage-history.json`，Windows 另要处理多处安装位置：`%APPDATA%\Claude`、MSIX 包的 `Packages\Claude_<后缀>\LocalCache\Roaming\Claude` 和 2026-11 起的 `%LOCALAPPDATA%\Claude-Data\claude_<后缀>`，同一包后缀的新旧目录算一份安装，见 `docs/SUBSCRIPTION_QUOTAS.md`）。原生版的 `~/.claude.json` 缓存（`crates/backend/src/services/claude_usage.rs`）照 `ClaudeUsageCache.window`：过了重置时间的窗口保留百分比、去掉窗口时长，面板显示「已重置，等下次读取」；冻结的 Tauri 版仍跳过这种窗口。实时读取失败时，当前读数仍可保留的情况下，原生版照 `isNewerSnapshot` / `markLiveFailure` 只让更新的缓存替换卡片，否则保留现有读数并标上原因；Claude Code 当前登录的账号和读数的账号都已知且不同时，不保留上一个账号的读数，这次读到的可用缓存不论新旧都能接替；保留的读数里过了重置时间的窗口去掉窗口时长。这两条 Mac 分别在 [vibe-usage-app#294](https://github.com/vibe-cafe/vibe-usage-app/pull/294) 和 [vibe-usage-app#297](https://github.com/vibe-cafe/vibe-usage-app/pull/297) 做了同样的处理，两端一致。原生版的读取顺序照 `RateLimitCoordinator`：先实时读，桌面端记录垫底（#224，和 Mac 不同的地方见下文「原生外壳」的差异第 9 条）。Mac 刷新前用 `~/.claude.json` 缓存预涂，Windows 只用桌面端记录垫底，所以命名模型行不同：同账号缓存带 `limits` 时 Mac 换成缓存的行，没有 `limits` 时改用上次实时读到且未重置的行，没有缓存、别的账号或账号核对不了时 Mac 清空命名模型行；旧卡胜出时 Windows 保留当前读数自带的行（细节和例外见 SUBSCRIPTION_QUOTAS「失败原因和来源」） |
| 旧 `StatuslineHook` | `crates/core/statusline_hook.rs` 仅用于安全退休本应用可证明归属的旧 hook |
| 设置「关于」→「诊断信息」：「复制诊断信息」最小本机摘要 + App 本机保留最近 10 次同步摘要（一键诊断 1b；维护者 2026-11-09 在架构审批门批准方案修订二：「可以开工，你派活吧。 1、2、3我都同意。」） | `services/diagnostics.rs`（白名单结构化字段）+ `services/cli_doctor.rs`（并入 CLI 的 `doctor --json`，方案 2′）+ `services/sync_history.rs`（`sync-history.json`）+ `lib/diagnostics.ts`（排版与兜底过滤）；字段、脱敏和存放位置见 `docs/DIAGNOSTICS.md`。macOS 同一功能由 vibe-usage-app 按同一方案实现（并入 `doctor --json` 那一步 macOS 尚未做） |
| `MenuBarController`（NSStatusItem + NSPanel） | `tray.rs` + `panel.rs`（托盘 + 标准主窗口，可调整大小）+ `window_geometry.rs`（再次打开时缩到屏幕放得下再居中） |
| Sparkle | `services/updater.rs`（所选通道清单 + SHA-256 + NSIS 被动模式覆盖升级，见 `docs/WINDOWS_UPDATE.md`） |
| `SMAppService`（登录项） | `auto-launch` crate（HKCU Run 注册表键，值为 `"<完整路径>" --autostart`，引号覆盖含空格的安装路径）。开机自启只进托盘，点图标再打开面板（G02）。已链接账号或启用了配额卡时，面板用量（也供托盘统计）、配额和同步（含手动同步）共用一次启动等待。应用代理变量或系统路由（含 PAC）指定的代理端口能连上就放行，PAC 暂时取不到也会等，上限约 2 分钟。等待期间托盘提示先显示「Vibe Usage」，面板用量显示「加载中」，配额卡显示「正在读取」。放行后用当前账号和服务器读用量，已解绑就不发请求。没设代理时首轮检查即放行，四家厂商的读取仍由出口检测把关。手动启动直接读取。本安装的旧注册值在启动时补上路径引号和缺少的参数，保留任务管理器的启用开关。 |
| `EgressCheck`（没检测到代理时，先匿名检测出口国家再读 Codex、Claude；设置「隐私保护 → 没检测到代理时」三选一（自动判断（推荐）/ 暂停读取 / 照常读取），转给 CLI 检测 Antigravity） | `src-tauri/src/egress_check.rs`（同样的检测主机、地区、缓存时长和文案；网卡地址用 `GetAdaptersAddresses` 求摘要；设置在「隐私保护」分区，同样的弹出菜单（`MenuSelect`，自绘、对齐 macOS 原生弹出菜单），存为 `settings.json` 的 `egressMode`（开发时的两个旧字段读入时映射）；环境变量 `VIBE_USAGE_EGRESS_CHECK=1|0` / `VIBE_USAGE_REQUIRE_PROXY=1|0`） |
| `SystemProxy`（按网址解析系统代理，PAC 由系统求值，交给 CLI、Claude Code 和厂商请求） | `src-tauri/src/system_proxy.rs`（注册表手动代理含按协议分开的写法和例外列表、PAC 由 WinHTTP 求值；代理地址读不懂时，原生版 `crates/backend/src/system_proxy.rs` 让请求失败、不直连，SOCKS 没写端口按 1080，冻结的 Tauri 版没有这两条（vibe-usage-windows#206）；CLI 的主机清单含 `cursor.com`（用量、额度后备、邮箱）和 `api2.cursor.sh`（额度、套餐名、登录轮询、续期）；reqwest 每次请求现解析；CLI 和 Claude 探测按同一份系统代理拿变量，Claude Code 只拿 HTTP 代理；系统把 Claude 的主机交给 SOCKS、Claude Code 又拿不到 HTTP 代理时，两端都用本机中转照常读取：Mac 是 `ClaudeSOCKSRelay`，Windows 原生版是 `crates/backend/src/claude_relay.rs`（vibe-usage-windows#134；只有 `ALL_PROXY` 写了 SOCKS5 时也用，Mac 见 vibe-usage-app#174；和 Mac 不同，它自己从不直连），冻结的 Tauri 版仍暂停） |

## 平台差异（有意为之）

1. **托盘文本**：macOS 菜单栏支持图标旁文字；Windows 托盘不支持。Windows 始终使用高对比 32×32 图标，开启「显示费用/Token」时完整数值显示在托盘悬停提示中，避免小尺寸任务栏图标变得不可读。
2. **「在 Dock 中显示」**：Windows 无 Dock，省略此设置项。托盘右键菜单提供「打开面板/立即同步/设置/退出」（Windows 惯例），服务器打开年终总结时最上面多「2026 年终总结」和一条分隔线。macOS 的状态栏右键菜单自 vibe-usage-app#301 起常驻，只有「设置…」「退出」（选了皮肤时多「恢复原生面板」），年终总结时同样在最上面多「2026 年终总结」和分隔线；两端其余菜单项不同。
3. **运行时**：两端都自带 Node，跑同一份 `cli-bootstrap.mjs`（macOS 的 `check-cli-bootstrap.sh` 保证两份逐字节相同），检测顺序也一样：捆绑 node → 系统 node ≥22.5 → 系统 node ≥20 → bun。只差捆绑的 Node 主版本（Windows 22，macOS 24），用户无感，以后两端一起升。
4. **Claude 配额**：使用受限的只读官方 CLI 探测，不安装 statusline；启动时只退休旧版本可证明归属的包装器。
5. **自更新**：Sparkle → 自研（GitHub Releases 稳定或预览清单、SHA-256 校验、带 `/P /UPDATE /R` 启动 NSIS 安装器：只显示进度条、直接覆盖、装完重开）。UI 入口一致：有新版时标题旁出现蓝色「发现更新」小标，设置里有「检查更新」。macOS 由 Sparkle 先问一次「安装并重新启动」；Windows 点「发现更新」（或设置里查到新版后点「安装更新」）后不再询问，下载期间按钮显示进度。流程、旧版本过渡和撤回见 `docs/WINDOWS_UPDATE.md`。
6. **面板关闭按钮**：macOS footer「关闭」= 退出应用（`NSApplication.terminate`）；Windows 同义（退出到无进程）。托盘常驻由开机自启保证。
7. **配额悬停 tooltip**：交互与内容 1:1；Windows 使用 mouse enter/leave（无 NSTrackingArea 差异）。
8. **配额卡片数量**：与 0.6.1 相同，不设上限、不折叠；选择顺序即卡片顺序，多于两张时横向滚动。首次启动勾选全部「已检测且已就绪」的产品（ZCode 未配置 Key 时除外；Antigravity / AGY 一律不自动勾选，要用户自己打开，2026-11-26 起；已保存的选择不变；与 macOS 一致）。
9. **设置页「托盘」分组**：macOS 的「菜单栏」对应 Windows 的「托盘」，两项合并进「常规」，不单列分组。
10. **品牌图形**（已对齐，保留编号）：两端原先都用彩色官方资产，现在都换成 Lobe Icons 的单色图形（macOS 2026-11-20，Windows 随后跟进），见上方「视觉常量」和「组件映射」。
11. **窗口可调整大小**（vibe-cafe/vibe-usage-windows#51）：macOS 面板固定 520×620，设置窗口 700×460、宽度固定只能拉高。Windows 是带标题栏的普通窗口，固定 620 高在小屏或高缩放下放不下（例如 1366×768 + 125%，逻辑高度约 614，再扣掉任务栏和标题栏），所以两个窗口都允许拖动调整：
    - 主窗口默认 520×620，最小 520×360。宽度不低于设计宽度，否则汇总卡片的数字会被截断；高度不够时内容区滚动。放宽时配额卡片（两张各占一半）、筛选下拉的位置、趋势图横轴跟着伸展。不能最大化。
    - 设置窗口默认 460×620，最小 460×360，整窗滚动；内容列随宽度伸展到 640 后居中，默认宽度下仍是原来的 430 列。
    - 建窗时不超出屏幕可用区（`preventOverflow`）；从托盘再次打开（或打开设置）时，若窗口比所在屏幕的可用区大，先缩小再居中，标题栏不会被推出屏幕。
    - 主窗口大小在隐藏到托盘和退出时写入 `window-size.json`（见下方文件表），下次启动恢复；设置窗口不记。

## CLI Windows 适配（不再内置快照）

Windows 和 macOS 共用 `cli-bootstrap.mjs`。每次先查 npm `latest`，命中完整缓存就直接运行。新下载的包必须与元数据中的 SHA-512 匹配才会解压。缺少摘要、校验不符或下载失败时，两端都以 `download` 阶段回退到版本号最高的完整缓存。只有安装成功才清理，保留刚装好的版本和按回退顺序排在最前的另外两个完整版本，额外保留其他启动器在用的版本。旧缓存继续按 `complete` 标记和入口文件认定完整。

启动器访问 npm 时跟着代理走。HTTP 代理由 Node 的 `NODE_USE_ENV_PROXY`（启动器按 22.21+、24.5+ 认定）或 Bun 自己照着走。系统 Node 更旧、不认这个开关时，或者代理是 SOCKS5 时，由启动器自己选线路：该走代理的经代理建隧道，`NO_PROXY` 名单里的主机直连；每次跳转都按新地址重新判断，最多跳三次。代理连不上、拒绝、超时或地址读不懂都算网络失败，改用缓存，不改走直连。

原先由 `scripts/vendor-cli.mjs` 打的那批 Windows 补丁已随 `windows-support` PR 进入上游（`src/init.js` 的 `cmd /c start`、`codex.js` / `qwen-code.js` 的反斜杠 cwd、`opencode-roots.js` 的 `%LOCALAPPDATA%\opencode`、`amp.js` 的 `%LOCALAPPDATA%\amp\threads`，以及 `config.json` / `state.json` 被误建成目录时的自愈）。

两处不属于"已上游"：

1. **`STATE_DIR` 回退（改由应用侧承担）**：`src/state.js` 只识别 `VIBE_USAGE_STATE_DIR`，不跟随 `VIBE_USAGE_CONFIG_DIR`；`src/config.js` 的 `CONFIG_DIR` 则原生读取。因此 `sync_engine.rs` 同时导出 `VIBE_USAGE_CONFIG_DIR` 与 `VIBE_USAGE_STATE_DIR`（同一个应用配置目录），以保持 Windows 版"状态与配置同目录"的既有语义——否则状态会落到 `~/.vibe-usage/state.json`，卸载也不会清理。
2. **Codex 持久化用量记录（已上游，待发版）**：`src/parsers/codex-usage-record.js` 与 `codex.js` / `codex-cache.js` / `codex-segments.js` 的接线原先只存在于内置副本。现已作为 vibe-cafe/vibe-usage#121 提到上游（`node --test` 528 passed / 0 failed，新增 12 个用例；与内置副本逐字节等价，只剩注释差异）。含该修复的版本发布后，`tests/codexUsageRecord.test.ts` 即应转绿——这条用例就是验收信号。它并非 Windows 专属逻辑（`token_usage_record` 是 Codex 的日志格式），此前放在客户端里，macOS 端跑同一解析器时同样少算。

## 共享文件契约（与 CLI / macOS 版一致）

与 macOS 的 `.atomic` 写入对应，Windows 保存共享账号配置时先写同目录的临时文件，再一步覆盖原文件。原生设置和同步历史共用此写入方式，界面样式文件也通过同目录覆盖移动保存。

| 文件 | 说明 |
|---|---|
| `%USERPROFILE%\.vibe-usage\config.json` | `apiKey` / `apiUrl` / `hostname`（camelCase，与 CLI 共享）。正式版默认地址为 `https://vibefriends.com`，开发版默认使用 `http://localhost:3000`。App 在内存中将旧生产地址映射到新站，自定义地址沿用原值。设备绑定、手动 Key 校验、面板用量、「详情」和「排行榜」都使用解析后的地址。绑定成功时，若服务端返回旧生产地址则保存新地址，未返回地址则保存本次绑定所用地址。保存照 CLI 的 `saveConfig`：文件的位置被文件夹占住时，把文件夹改名为 `config.json.directory-backup-<毫秒时间戳>`，不删除；文件替换不了时直接写原文件（磁盘写满时不这样做，免得清空原来的登录）。原生版「重置配置」只留下 `hostname`、`magpieStartAt`、`kikiStartAt`（本机上传用的设备名和 Magpie / Kiki 模型归属起点；CLI 的 `init` 也保留这三项，另外还保留 `codexExtraHome`、`extraRoots`，这两项重置会删；整个删掉会让重新链接后换设备名或起点，部分历史换个名字再传一遍，vibe-cafe/vibe-usage#163），其余字段连同 Key 一起删除，三项都没有时删除整个文件；Mac 相同。冻结的 Tauri 版仍整个删除。 |
| `%USERPROFILE%\.vibe-usage\state.json` | CLI 增量同步状态；「重置配置」时一并删除（修复 macOS/CLI 的 reset 不清 state 问题） |
| `%USERPROFILE%\.vibe-usage\claude-rate-limits.json` | 旧版本 statusline 留下的抓取文件；当前版本不再读取（`crates/core/rate_limit/claude.rs` 的旧解析器已无调用方），也不安装 statusline |
| `%USERPROFILE%\.codex\sessions\` | Codex 配额日志（只读）。设置了非空 `CODEX_HOME` 时，原生版只读该目录的 `sessions`。Windows 实时读取器按传入的路径取值，Mac 还会展开路径开头的 `~`。 |
| `%APPDATA%\ai.vibecafe.vibe-usage.windows\settings.json` | 应用设置（对应 macOS UserDefaults） |
| `%APPDATA%\ai.vibecafe.vibe-usage.windows\window-size.json` | 主窗口上次的大小（逻辑像素，`{"width","height"}`），只由 App 读写；从未调整过就不建这个文件，内容损坏或尺寸不合理时忽略、用默认大小。「重置配置」不删除（只是界面状态） |
| `%APPDATA%\ai.vibecafe.vibe-usage.windows\sync-history.json` | App 自己的最近 10 次同步摘要（只有类型化字段，见 `docs/DIAGNOSTICS.md`）；「重置配置」时删除 |

## 原生后端（开发中，#87）

`crates/backend` 供原生宿主调用。启动时传入漫游配置目录、本地数据目录、资源目录、版本、自启标志和回调。设置及最近十次同步记录使用漫游配置目录，同步日志使用本地数据目录下的 `logs`。CLI 继续使用与本机 CLI 共用的账号和状态目录。

两种原生面板都在启动、打开面板、切换周期、设备链接成功和同步成功后读取当前周期的用量。打开面板可复用最近 60 秒的结果，已选额度按各产品的缓存间隔读取。面板持续打开不会触发每分钟轮询。新版单独读取活跃时长，经典从用量回复中的会话计算时长。

后台同步间隔为 30 分钟。开机自启时，启动用量、已选额度、手动和定时同步共用代理等待。自动检查更新开启时，启动和每 24 小时独立检查更新，外测构建禁用。在原生设置的「订阅配额」页显示时才发 `settings_shown` 检查 Cursor CLI 登录支持。

原生设置支持按项修改，记录 `quotaProductOrder`、`quotaSelectedTabId` 和上次成功同步的毫秒时间戳 `lastSuccessfulSyncAt`。旧设置缺少这些字段时使用默认值，重置账号会清除同步时间。冻结版继续使用上表所列的服务。

## 原生外壳（开发中，#92）

`native/src/VibeUsage.App` 的新版面板和设置窗口以 Mac 为基准，经典面板以冻结的 Windows Tauri 面板为基准。两种样式共用原生托盘窗口。已有样式选择时沿用该选择。首次选择样式时，正式版检测到旧版设置或 WebView 数据后默认经典，其余情况和外测构建默认新版。「先不用」关闭升级提醒；点「切换新版」后可从提醒直达「外观」设置。样式和提醒一起保存在漫游配置目录的 `interface-style.txt`。 2026-12-01 起和 Mac 一样暂停经典面板的升级提醒（`StylePreference.InviteBannerEnabled` 返回 false，只隐藏横幅，保存的待提醒状态保留）。

经典面板画的颜色都集中在 `Panel/ClassicPalette.cs`，名字照 Mac `ClassicPalette`（vibe-usage-app #271）。深色的数值仍取冻结面板；冻结面板没有浅色，浅色照 Mac `ClassicPalette.light` 一一取值，Mac 带透明度的颜色换成它叠在下面那层上的不透明色。Mac 没有对应、或冻结面板单独配色的部件列在文件末尾，并注明对应的 Mac 颜色，浅色取那个 Mac 颜色的浅色值。加载中提示在 Mac 是毛玻璃（`regularMaterial`），Windows 和深色时一样画成不透明，浅色用 Mac 浅色筛选菜单的底色 `#F9F9FB`（Mac `menu`；提示框 `tooltip` 是 `#FAFAFC`）。经典面板照冻结面板画，不加 Mac 有、冻结面板没有的元素，深浅两套都一样：加载中提示和筛选菜单没有投影；DEBUG 标、重置券只有文字，没有淡色底；悬停提示、日期框用 Windows 系统控件，跟着外观的深浅走。

经典面板的页眉有意跟 Mac 走，不照冻结面板（vibe-usage-app #302，2026-12-11）：标题和「详情」「排行榜」「设置」在窗口上边和分隔线之间上下居中，上下各留 10 DIP；冻结面板是上 12、下 8（`pt-3 pb-2`），按钮看着偏下。Windows 的页眉条 100% 时是 43 DIP、150% 时是 42 DIP（按钮高度按整像素取），按钮墨迹上下都是 10；Mac 改后是 42 pt（9.5 / 9.5）。这点差别有意保留，好让面板和中间滚动区的高度都不动。页脚没改：上下各 8、整条 31 DIP，本来就和冻结面板的 `py-2`、Mac 改后一样。左右仍各留 16，和卡片对齐；登录后的面板高度仍是 620（没登录时见下一段）；深浅两套一样。Mac 原来的毛病是中间滚动区固定 560 高、整列塞不进 620，被上下各裁掉约 8（页眉顶边只剩 4、页脚底边只剩 1.5）；Windows 的滚动区本来就吃剩余高度，没有这个问题。

经典面板没登录时的高度跟 Mac 走，不照冻结面板（vibe-usage-app #304，2026-12-11）：面板和内容加页脚一样高，从页眉经登录框到页脚，登录框和页脚之间只留登录框自己的 12 DIP 内边距和卡片区的 16 DIP。冻结面板和改前的原生版没登录时也是 620 高，登录框和页脚之间一大片空白。等浏览器确认时多出验证码、登录失败时多出原因，面板跟着变高；点「取消，重新开始」、读到额度、卡片变化时也跟着变高或变矮。登录成功后回到 620 的仪表盘，重置配置后再打开回到内容的高度。在验证码画面直接登录成功时，验证码留到账号读回来、和仪表盘一起换掉（`AppModel.LandLinkAsync`），面板从验证码的高度一步到 620，中间不会先缩回没登录的高度；两种面板都是这样。页脚和改前完全一样，没登录时照旧有「本地配额可直接使用」「更新数据」「关闭」：「更新数据」没登录时只刷新订阅额度，是只看额度、不登录的用户手动刷新的地方。和 Mac 有意不同：Mac 的未登录视图没有页脚，所以没登录时也没有手动刷新额度的按钮，退出用状态栏右键菜单；这是 Mac 原有的差异，另记，不在这里改。位置照新版面板（`FlyoutController`，`Panel/ClassicSizing.cs`）：贴着任务栏的那条边不动，另一条边跟着高度走。任务栏在下面时底边不动、顶边移动，在上面时顶边不动、底边移动（和 Mac 只动下边缘相同），在左右两侧时贴着任务栏的那一侧不动，上下仍以托盘图标为中心、不出工作区；屏幕放不下时和新版一样封顶，中间滚动。面板开着时高度变了，新的高度在下一轮界面循环里一次到位，不做动画，Mac 也不做。单测 `ClassicSizingTests` 按四个任务栏位置、100% 和 150% 核对贴任务栏的边不动，用演示后端走一遍登录和重置，并在账号回读变慢时核对从验证码直接到仪表盘；CI 的 actions-smoke 在经典面板上走 136j 的登录（还没拿到验证码、验证码、取消、过期、成功），从设置里重置后再打开，再用 136j-land 记录验证码画面直接登录成功（账号回读晚 1.5 秒）时面板依次经过的高度，每一步截图（`classic-*.png`），检查高度、页脚、点名的控件落在面板里和贴任务栏的边。

外观照 Mac 0.10.0（`AppearancePreference`）：设置 →「外观」选浅色、深色或跟随系统，新版面板和设置窗口当场换色，托盘右键菜单也跟着。Windows 10 1809 其实有深色菜单，但那里的入口签名不同，只能跟随系统、不能按 App 的选择强制深浅，所以代码在 build 18362（1903）以下不启用，菜单保持浅色。跟随系统读 Windows 的「默认应用模式」（`AppsUseLightTheme`，不是任务栏的 `SystemUsesLightTheme`），收到系统的 `ImmersiveColorSet` 广播就重读，不用重启。选择存在漫游配置目录的 `appearance.txt`，和 `interface-style.txt` 一样不在 `settings.json` 里，冻结的 Tauri 版回滚和旧原生版都不会改动它。默认值照 Mac：从旧版升级（已有 `interface-style.txt`，或有 Tauri 版留下的设置、同步记录、窗口大小、WebView 数据）默认深色，新装和外测版默认跟随系统；判断在样式写下第一份选择之前做。经典面板也跟着这里的选择换色（Mac 同样如此）：配色见上文 `ClassicPalette` 那段，窗口外框、投影和系统画的控件（提示框、日期框）和新版面板共用同一套深浅。外壳日志只记「外观变了」和托盘菜单的外观有没有应用上，不记选的是哪一种。

和 Mac 0.10.0 的 `AppState` 一样，两种样式启动和切换时都回到「24H」。终端、工具和模型的手动选择在两种样式间共用，切换后按当前样式计算用量。项目选择在经典面板保留，回到经典时继续生效。

与 Mac 0.9.3（#178）一致，可切换「订阅额度显示」；和 Mac 0.10.0 一样放在「外观」页的「面板」卡里，同一张卡还有「样式」（新版 / 经典）和「显示订阅配额」。新装、Tauri 升级和外测均默认「已用」。两种面板共用原生应用 `settings.json` 中的 `quotaDisplayMode`（`used` / `remaining`），缺失或未知值按「已用」。切换后立即重绘数字、填充、时间标记和标签。最紧窗口、排序、告警和用完预测仍取实际额度。

「显示订阅配额」照 Mac（#177）：关掉后两种面板都不画订阅配额（新版不画订阅配额卡，经典连配额区下面的分隔线一起不画，登录说明不再提「上方订阅配额」），已选的订阅随之取消，额度照常读取，不增减任何请求。存在原生 `settings.json` 的 `showQuotaSection`，缺省或不是布尔值时按显示。冻结的 Tauri 版读设置时忽略这一项；回滚后只有在 Tauri 版里改过设置、重写了文件，这一项才会丢，再升级回原生版时恢复为显示（和 `quotaDisplayMode` 一样）。CI 的 `win-quotas-hidden`、`classic-quotas-hidden` 两个场景截两种面板关掉后的样子。

已用达到 99.5% 且尚未用完时，两种面板都显示「>99%」。新版将不足 1% 的剩余额度写成「<1%」，经典保留一位小数，正值不足 0.05% 时写成「<0.1%」。经典的时间条和额度条同方向，悬停分项始终显示用量，在「剩余」模式下前缀为「已使用」。经典进度条的悬停提示和 Mac `QuotaTooltipPlacement` 一样挂在这一行下方，不挡卡片标题和标签，下方放不下时由 WinUI 翻到上方。水平位置不同：Mac 左边和这一行对齐、不出面板；Windows 由系统按鼠标位置居中摆放，靠左的卡片上提示会伸出面板左边一点，因为 WinUI 用鼠标打开的提示不接受自定义的水平位置（#179 试过放置矩形，只改动了竖直位置）。CI 用同一份 Codex 数据截取新版的 `09`（已用）和 `win-remaining`（剩余）。`win-agy` 和 Mac 的同名样例一样使用「已用」。

| Mac 新版 | 原生外壳 |
|---|---|
| `ModernTheme`（配色、字号、卡片表面） | `Panel/Theme.cs`：数值照抄，点数换成 DIP；颜色集中在 `Panel/Palette.cs`，深浅两套照 Mac 新版（浅色是 12-05 定的调暗方案 A），`Theme` 按当前配色给出，窗口和对话框请求的系统深浅（`Theme.ElementTheme`）也跟着它；Schibsted Grotesk 和 JetBrains Mono 随包，中文回退到微软雅黑；微软雅黑只有细、常规、粗三档，半粗（600）的中文要字时只会得到常规加轻微模拟，所以半粗文字里的中文改按粗体（700）取字，英文、数字和符号仍是半粗（`Panel/CjkText.cs`，#167；Mac 的 PingFang 有真的半粗）。经典面板同样处理：冻结面板的 CSS 600 在浏览器里给中文选的就是雅黑粗体；经典的登录按钮照冻结面板是 500（雅黑常规），自定义日期的「应用」是 600，顶栏「Vibe Usage」和四个统计数字是 700（冻结面板 font-bold，Mac 也是 .bold），数字里的「￥」「千万」同样是粗体。面板文字不随系统「文本大小」放大 |
| `ModernPanelView`（顶栏固定、中间滚动、底栏固定，高度跟内容） | `Panel/PanelWindow.cs`：同样的结构，滚动条浮在卡片上不占宽度；可见边框离任务栏 6 DIP，其他屏幕边缘至少留 8 DIP，高度上限按所在边扣除间距 |
| `ModernHeaderBar`、`ModernFooterBar`、`ModernSyncStatus`、`ModernSyncLabel` | `Panel/PanelContent.cs` 的 `Header`、`Footer`。顶栏照 Mac #301：服务器在 `/api/usage` 回复里打开年终总结（`yearReview`，`show` 为 true）且已登录时，标题后面（有「发现更新」时在它后面）多一个和「发现更新」一样的胶囊「2026 年终总结 ↗」，面板不变高，点了用默认浏览器打开 `<所配置的服务器>/usage/<year>`（`YearReviewEntry`；不新增请求，网址由 App 拼，点击前在本机重读账号，变了就不打开）。和 Mac 有意不同：Windows 的更新按钮下载时写「正在下载更新…」，顶栏放不下两个胶囊，这时年终总结胶囊让位，托盘菜单里照常有。页脚照 Mac #258：左边只显示、不能点，时钟加「上次同步 N 分钟前」，同步中是转圈加「同步中 · 上次同步 …」，出错是淡黄标记加「同步出错」和原因（放不下时截断，悬停看全文）；系统代理没响应时（#210，Windows 才有）是同样的标记加一句「系统代理没响应，已暂停同步」，不写「同步出错」，右边仍是「更新数据」；右边「更新数据」（同步用量并刷新全部已启用的额度，即「立即同步」加「刷新额度」，不新增请求种类；出错后写「重试更新」，同步中变淡（0.48）不能点；和 Mac 有意不同的是 Windows 不把它设成不可用，键盘停在上面时不会被交给旁边的「退出」，同步中按回车不起作用，讲述人读作「正在更新」。经典页脚的「更新数据」同样不设成不可用、同步中按回车不起作用、读作「正在更新」，键盘不会被交给旁边的「关闭」，但同步中不变淡，变淡只用于新版）、细竖线、「退出」；没登录时只有「退出」。文字由 `Panel/SyncLabel.cs` 按 Mac 规则生成。和 Mac 12-04 定稿一样，顶栏下面没有概览那一排（圆钮、「概览」、齿轮），排序只在设置里调 |
| `ModernCard` | `CardFrame`：20 DIP 标题行（右边可放一个按钮，标题后面可跟一个小块，即近期消耗的「Codex ×」），正文在下方 16 DIP（12-04 定稿起，两张卡一起），卡片表面照 `ModernCardBackground` |
| `ModernQuotaCard`（行、空态）、`ModernQuotaRows`（一家一行、角标、浮层、「其余 N 个」）、`ModernQuotaGauges`（刻度条）、`ModernRefreshQuotasButton` | `Panel/QuotaCard.cs`、`Panel/QuotaGauges.cs`、`Panel/Disclosure.cs`：尺寸、行距、字号和画法照抄。每家一行，严格按设置里的顺序；5 家起露出前 3 家，其余收进「其余 N 个」，点开装进嵌在卡片里的盒子。提醒只用图标右上角的角标（淡黄感叹号；读取暂停是灰色暂停符号，数字较旧是灰色感叹号），收起组的角标有告急先显示告急。指着一行，图标下浮出这家的套餐、重置券、提醒、每个额度的用量和重置时间、拆分和来源；点一行，近期消耗只算这一家，再点取消，只有一家时点了不筛。读不到数字的行在条的位置写原因，右边按读取结果给出路：后端允许重试的才有「重试」，Cursor 登录给「去登录」（直达设置里的 Cursor 登录），ZCode 的 Key 和未用订阅登录给「去设置」。行的排序、角标、浮层内容、讲述人文字和各状态文案全部取自展示库 `QuotaPanelDisplay`，界面层不另算。CI 的 `--test-demo=<场景编号>` 用 Mac `PanelSnapshotTests` 的同一批场景（01–10、34–50）和样例数（`State/DemoScenes.cs`），截图可以和 Mac 离屏渲染并排对照 |
| `ModernRecentUsage`、`RecentUsageStrip`（近期消耗：费用、Token、缓存、活跃四个数字并排，一位小数，四个同一字号在 30 到 20 之间一起缩；点哪个画哪个，再点切单位；整行宽的曲线，峰值标签跟着峰顶，不画虚线和竖线；悬停、读取中灰块、换周期变淡、「—」、「暂无数据」）、`ModernUsageFilters`（标题行的订阅胶囊和条件胶囊、筛选菜单、自定义日期）、`ModernDetailsToggleRow`、`ModernDisclosureBox`、`ModernDetailsCards`（曲线下面「› 详情」一行，展开后是嵌进卡片的盒子：第一行 AI 工时，下面模型分布、Token 构成、终端分布、工具分布 2×2；一个 Token / 费用 总开关在「› 详情」行右边，本次运行内记住；72 刻度环、「其余 N 个」列表；Token 数每个按自己的量级写，和环心同一写法：K / M / B，三位有效数字，不到一千写整数，1.22B 的卡里写 1.20B、12.2M、5.50M、40.0K，vibe-usage-app#307；数值除以环心和右边的整数百分比通常差 1 个百分点左右，几处舍入碰在一起时略多；「其余 N 个」按真值求和，和子行显示的数相加可能差末位） | `Panel/RecentUsage.cs`、`Panel/UsageMenu.cs`、`Panel/DetailsCards.cs`：尺寸、字号和画法照抄；数字、字号、曲线点、刻度和坐标、峰值标签和悬停块的位置、悬停内容、排名、份额、格式、筛选胶囊和模型家族全部取自展示库（`UsageDisplaySnapshot`、`RecentUsageChart`、`RecentUsageStrip`、`UsageFiguresKeeper` 等）。AI 工时和活跃时长来自同一次活跃时长读取，不另外请求。打开面板用 `panel_opened`、切换周期用 `select_period`，均传入当前周期和生效的工具、终端。后端分别缓存完整用量桶和服务端时长，时长以 `activity-updated` 事件交付。`change_filters` 只重读对应时长，切换模型在本地筛选。面板开着跨过午夜时重读所选周期。打开时先核对账号（`get_app_status`，本地），核对完之前卡片画加载块；换账号或服务器时清掉全部筛选。CI 场景用 Mac 同编号（近期消耗 14–25、51–54、57–64，详情和页脚 11–13、30–31、55–56）和同一组样例数（`State/DemoUsage.cs`，时钟从今天 15:42 起，默认不走，CI 带 `--test-clock-rate=` 时按倍数走） |
| `AppState.panelWillOpen`、`ModernPanelState.hero`（macOS 0.9.3，#180） | 每次真正打开时 `UsagePanelState.PanelDidOpen()` 取消已选的订阅并收起详情，保留近期消耗主指标；「其余 N 个」也收起。点选费用、Token、缓存或活跃时写入原生 `settings.json` 的 `recentUsageMetric`（`cost`、`token`、`cached`、`activeTime`），重启后恢复，缺省为费用；旧版读到 `cached` 退回费用。时间范围、手动筛选和单位仍随会话保留，经典面板使用自己的趋势指标。CLI 换了账号或服务器时，两种面板的手动筛选和已选的订阅都恢复默认（vibe-usage-app#214）。切换周期，以及新版面板里要发请求的筛选（改终端或工具、点订阅行），先在本机重读账号，不画上一个账号的缓存（#134）；同步成功后也重读一次。只改模型和经典面板的筛选在本机算，不重读。预热不算打开，也不触发读取 |
| `MenuBarController`（菜单栏面板的开合） | `Shell/FlyoutController.cs`、`Shell/TrayIcon.cs`，行为照 Windows，见下 |
| `SettingsView` + `SettingsTheme.modern`（700 宽、180 侧边栏七页、520 页面列；卡片、36 行、组标题、30×18 开关、24 胶囊按钮、标题行右端的动作用 11 号次要色小字加图标（Mac #322）、区域胶囊、24 输入框、6 点状态、菜单） | `Settings/SettingsWindow*.cs`：数值照抄；页面规则（状态列短词、告警快照、表格顺序和拖放、同步行和十条记录、Cursor 一行的字和按钮、版本、链接）在 `Settings/SettingsRules.cs`，窗口自己的状态和动作在 `Settings/SettingsModel.cs`，都能在 macOS 上单测。读取跟着页面走：默认打开「通用」，「外观」什么都不读，「数据同步」（同步记录 `get_sync_history`）和「关于」也只读本机状态；进入「订阅配额」时发 `settings_shown`（后端让 CLI 看支不支持 Cursor 登录），第一次进入「用量来源」时跑一次 CLI 的 `source discover --json`，进入「数据目录」时用本机 CLI 读隔离目录。目录读取失败会显示原因，下次进页再试。成功后切页或重开窗口都复用结果。增删目录成功后立即重读，重置配置成功后等下次进页再读。收集诊断、检查更新、打开链接都等点击。CI 的 `settings` 作业把每个状态（`State/DemoSettings.cs`，和 Mac `SettingsRenderTests` 同名）和 Mac 离屏渲染并排；`chain` 作业在真后端上断言打开通用设置、同步记录和关于不发请求 |

原生设置与 Mac 按 2026-12-01 的约定对齐。面板和托盘的「设置」在窗口关闭后从「通用」打开，窗口已经开着时只前置并保留当前页。配额齿轮、经典面板的灰色产品标签和配额卡入口直达「订阅配额」；「想换回经典」提示直达「外观」，路径写「设置 → 外观 → 样式」。Cursor 卡片的登录入口滚到 Cursor 行并短暂高亮，未登录时等 CLI 确认支持后展开登录。

Windows CI 的托盘冒烟 M3b–M3d 等待实际的「设置」菜单项可点击，再用鼠标选择，验证「关于」前置且保留、关闭隐藏、重开回到「通用」。

新版的筛选胶囊、菜单当前值和选项同 Mac `ModernUsageFilters` 一样从中间省略长名称，沿用经典面板保留尾部的布局。悬停可查看全名。

设置窗口的七个侧边栏图标按 Mac 的 SF Symbols 绘制。通用页图标的横线在顶部，外观用左半实心的圆，订阅配额用开口朝下、指向约 33% 的仪表盘，用量来源用从左到右变高的三根空心柱（「反馈问题」是带感叹号的气泡）。数据同步和「重新检测」共用双箭头，关于页的网站链接用地球，复制诊断用双方框。

**用量来源（#227，对齐 Mac 0.10.3 的 vibe-usage-app#282、#318）**

设置 →「用量来源」只读列出 CLI 能采集的全部工具：名称、「并入」提示、ID、本机有没有数据，检测到的在前。解析、排序和文案照 `UsageSourceCLIBridge`、`SettingsUsageSourcesPage`，在 `Settings/UsageSources.cs`；CLI 由后端启动（`services/usage_sources.rs`），运行环境、扫描目录和代理与同步相同，CLI 启动后最多等 30 秒（开机自启后要先等代理就绪，最多约 2 分钟）。每次打开设置窗口后，第一次进这一页才检测；此后点「重新检测」、增删隔离目录、重新链接或重置配置后再检测，已有的列表留在屏幕上。同一时刻最多一个检测进程，后来的取代先前的，关闭窗口即结束。CLI 的错误输出只用来认「不认识这个命令」，不显示也不进日志。

「反馈问题」用默认浏览器打开 GitHub 的新建 Issue 页面，标题、三个小标题和诊断信息已填好，由用户检查后自己提交。它最多等 8 秒，读不到的写「没取到」，不启动检测，也不跑 `doctor`。诊断信息是固定的几行（`Settings/UsageSourceFeedback.cs`）：App 版本和构建号、Windows 版本和架构、运行环境和版本、CLI 版本、App 最近一次同步的结果、CLI 最近一次同步的结果代码、来源个数，以及有问题的来源的代码（取自 CLI 自己的 `sync-history.json`，只留固定代码、来源 ID、版本号和计数，规则在 `Settings/CliSyncHistory.cs`）。整段文字最后再过一遍脱敏。

**登录、更新与托盘（#97 界面部分）**

- 未链接时按 Mac `ModernSignInBody`（136j、136k、136k-asking、136l）保留「近期消耗」卡片高度和订阅配额，底栏只留退出。面板与设置共用同一次设备链接。首次链接或重新链接成功后，和 Mac `DeviceLinkFlow` 一样，按当前周期和生效的筛选立即补读一次服务器用量，与 CLI 同步并行。收起面板保留步骤，取消后旧验证码、旧错误和已排队的旧事件都失效。浏览器由 Rust 打开。浏览器里确认了、登录密钥却没能写进本机时，新版、经典和设置都写「没能写入 <config.json 的完整路径>：<系统给的原因>」，不算服务端错误；Mac 目前不报这种失败。
- 顶栏使用 Mac 136b 的「发现更新」胶囊。Windows 直接调用已有的 NSIS 更新入口。面板和设置共用下载中、失败原因和重试状态。后端只在「自动检查更新」开启时执行启动和每 24 小时的检查。显示面板只消费本地快照和事件，设置里的手动检查仍须点击。ABI v1 没有已下载字节数和总量，下载时显示转圈和「正在下载更新…」。
- Mac 在菜单栏图标旁显示数字。Windows 在 Explorer 悬停提示里按「悬停托盘时显示费用 / Token」两项开关显示。首次开面板前用启动已有的 `days=1` 结果汇总（面板默认 24H；选了「今天」时按本地今天截取），自启等代理期间只显示应用名。之后跟随面板周期和后端同步成功后的用量事件，始终按全部终端、工具和模型求和。右键菜单见下方平台差异第 4 条，「立即同步」只同步用量，页脚「更新数据」在同步之外还刷新全部额度（Mac #258，经典页脚本来就是这样）。
- 开机自启后面板还没准备好时，点托盘图标会先记下，准备好就弹出一次；中途去了别的窗口就不弹。中途点桌面不算去了别处，照样弹（刚登录时桌面本来就在最前面），和平时点了图标又点桌面就不弹（下方平台差异第 2 条）不同。这时右键菜单先只有「打开面板」和「退出」。

原生设置页的状态列跟随 Mac。没有更优先的读取告警时，ZCode 当前区域缺少 Key 就显示「需 Key」，Cursor 单独登录已失效就显示「已失效」，关闭卡片也能看到。冻结的 Tauri 设置页按当前区域显示「待配置 / 已配置」，关闭 Cursor 时显示本机检测结果，详见 [SUBSCRIPTION_QUOTAS.md 的设置页状态列](SUBSCRIPTION_QUOTAS.md#设置页状态列)。

和 Mac 有意不同的地方：

1. 面板贴着托盘图标弹出；展开「› 详情」或「› 其余 N 个」时贴着任务栏的那条边不动，往远离任务栏的方向长（Mac 是顶边不动、往下长）。系统关掉「动画效果」时，两种展开和收起都直接到位；Mac 在「减少动态效果」下仍播这条弹簧（只有数字滚动看这个设置）。
2. 点托盘图标打开时面板不拿键盘，任务栏输入法的中/英不跟着变，这时 Esc 不起作用，靠点别处、点任务栏空白处或再点图标收起（#85 维护者决定 4，不注册全局热键）。点了图标、面板还没弹出就点了别的窗口或桌面，面板就不再弹出，不会留在那个窗口上面（打开结束和弹出前各看一次前台；点的是系统任务栏或溢出区时都拦得住，用别的 shell 的托盘、或溢出区在打开开始前就已关掉时，只有打开开始后前台变了才拦得住）；面板弹出时前台若是别的程序的窗口（比如启动时没拿到前台），点那个窗口也会收起；例外是资源管理器自己的窗口（桌面、文件夹窗口），而且靠的是那个程序开始鼠标捕获，不是所有点击都算。和 Mac 一样，点面板外面就收（Mac 是点外面任何地方）。键盘打开（Win+B 后回车或空格）、从开始菜单或快捷方式再次启动、手动启动时面板拿到键盘，Esc 可收起，点回原来的窗口也会收起。Windows 11 把托盘图标上的回车和空格也报成点击，不过带的坐标是图标正中心（Windows 11 build 26300 实测，微软文档写的是左上角），鼠标点击带的是实际点的位置。所以坐标在图标正中心（系统给的图标矩形有取整误差，差 1 DIP 以内都算，向上取整：100% 缩放 1 像素，125%～200% 2 像素，225%～300% 3 像素）、按下和收到点击时鼠标都不在图标上、前台还是任务栏或「^」，才按键盘打开；鼠标点完图标马上移开，仍按鼠标打开（只剩一种情况可能误算成键盘：正好点在图标正中心的这个误差范围以内，界面又正忙，处理时鼠标已经离开）。触摸点图标时系统不画鼠标指针（`CURSOR_SUPPRESSED`），照鼠标点击打开，不拿键盘。鼠标正好停在图标上，或者刚用过触摸、还没动鼠标时按回车，仍按鼠标打开。点面板里的按钮不会把键盘从原来的窗口拿走。双击图标时面板打开并停留，面板开着时双击也是最后开着，和 Tauri 版及 Windows 托盘图标的习惯一致（Mac 的菜单栏图标每点一下切换一次）；两下的间隔超过系统双击时间、或者 Windows 不认作双击时，仍是一开一关。
3. Windows 10 和 Windows 11 的托盘面板都由 XAML 绘制 8 DIP 圆角，卡片外沿保留与 Mac 面板一致的细边（`#383A3D`）。
4. 右键托盘图标是系统原生菜单：打开面板（默认项）、立即同步、设置、退出；服务器打开年终总结时最上面多「2026 年终总结」和一条分隔线（`Shell/ShellRules.cs` 的 `TrayMenu`），弹出前和选中后都在本机重读账号，CLI 换了服务器或退出登录就不出现、不打开，选它由浏览器拿前台。Mac 的状态栏右键菜单（#301 起常驻）只有「设置…」「退出」、年终总结那一项和选了皮肤时的「恢复原生面板」，没有「打开面板」「立即同步」。菜单贴着任务栏内侧，关掉后前台还给原来的窗口；用键盘（Win+B 后按菜单键或 Shift+F10）打开菜单再选「打开面板」时，面板拿到键盘，Esc 可收起。
5. 设置窗口是普通 Windows 窗口（在任务栏和 Alt+Tab 里），关掉只是隐藏。
6. 和 Mac 一样，「刷新额度」一律读全部已启用的订阅，选中哪一行都一样；一行的「重试」只读这一家。与 Mac 一样，关闭卡片会撤销该产品尚未发出的读取，其他产品不会因此重读；开启只读新开的一家。已完成的卡片立即显示结果，仍在读取的卡片保留原有数字并转圈。Windows 一次只受理一轮，依次读 Codex、Claude、CLI。刷新中开启的产品在本轮结束后单独补读，排队时又被关闭就跳过。Codex 较慢时，Claude 的实时读取仍需等待。CLI 产品随同一次 CLI 回复一起显示。整轮结束后才能再次刷新或重试。开机等代理期间，已启用的每一家都显示「正在读取」。页脚「更新数据」的额度部分也一样：有任何读取在跑（包括单家「重试」、打开面板时的读取），就只同步、不另起一轮；Mac 只在整轮刷新进行中才加入，单家读取进行中时仍会另起一轮全部刷新。
7. 订阅配额的浮层画在面板最上层，指着一行时挂在图标下面；面板底边太近时挂到图标上面，Mac 只往下挂。
8. 订阅行可以用键盘聚焦，讲述人读出名字、套餐、每根条的用量和重置时间、要不要留意（例如「Codex，Plus，5h 已用 88%，13:20 重置，7d 已用 21%，4 天后重置，需要留意」），聚焦时也挂出浮层，回车等于点击；Mac 只有悬停。只有一家时这一行读作文本。键盘打开面板时焦点落在第一行。
9. Claude 读的是桌面端记录时，来源说明下多一行「记录时间」（Windows 原有规则）；组织策略关掉 Claude Code 非必要流量时，Windows 照常显示桌面端记录、不写策略原因，因为 Windows 后端只在没有桌面端记录时报这个原因。读取顺序和 Mac 一样，先实时读、桌面端记录垫底（#224），另有四处不同：
   - Claude Code 没用订阅登录时，有可用的桌面端记录就继续显示它，之后 30 分钟内不再自动启动 Claude Code，点刷新除外；Mac 改写「未使用订阅登录」，每次都问。
   - 实时读不到时，在卡片上的数、`~/.claude.json` 缓存和桌面端记录里取数据时间最新的；Mac 先用缓存，没有才用记录。
   - 确认 Claude Code 和桌面端登录的不是同一个组织时，悬停写「来源：Claude Code 登录的账号」，读不到时两边的数也不互相替换；Mac 不区分。
   - 旧版桌面端在 `WindowsApps` 里占用 `claude` 命令，找 Claude Code 时跳过它；Mac 没有这个问题。
10. 自定义日期两栏是文本框（yyyy-MM-dd，↑ ↓ 逐日调整，不晚于今天），Mac 是系统日期栏。面板平时被点击不拿键盘（免得抢走原窗口的输入法），点日期栏时把面板调到前台，才能输入。
11. Windows 新版面板在顶栏「设置」右侧提供「×」收起按钮。经典面板从底栏「关闭」退出应用。
12. 订阅行的「重试」比 Mac 收得紧（Hogan 2026-12-07 定）。Mac 把所有读取失败都给「重试」（`ModernQuotaRows` 的 `recovery`：`.readFailed` 一律 `.retry`，包括没有数据而带失败原因的卡）。Windows 只在后端允许重试时给，例如本机没有 Claude Code、登录信息已加密这类重读也没用的失败不给，免得一点就多发一次厂商请求。要登录的出路两端一致（Mac 在 [vibe-usage-app#290](https://github.com/vibe-cafe/vibe-usage-app/pull/290) 跟上，#287 已关）：要在厂商自己的应用里登录的产品，行上直接写去哪里登录（「在 Kimi Code 里重新登录」「运行 grok login 登录」），不放按钮，因为设置里那一行登录不了；Cursor 和 ZCode 在设置里能登录或填 Key，仍给按钮。Claude 例外，两端都认不出「没登录」：额度靠启动 Claude Code 去问，它没登录时的回答和用 API Key 登录、暂时读不到时一样，所以没有旧数可用时，这一行写「未使用订阅登录」加「去设置」，或「读取失败」（能重试时加「重试」），不会写「在 Claude Code 里登录」（vibe-usage-app#291）。
13. 任务栏在底部时（任务栏在左右两侧、托盘图标靠下时同样），展开「› 其余 N 个」或「› 详情」，面板底边不动，顶边在还有空间时往上长，长到工作区上沿（留 8 DIP）就停，再放不下的部分在中间滚动（见第 1 条）。有空间时，被点的那一行随顶边上移，原地再点一下（想收起，或者手快点了两下）可能落到别的控件上；展开「其余」后，第二下可能点中盒子里的某一行，选中那个订阅。展开前面板已经顶到上沿时，被点的那一行不动，没有这个问题。Mac 的面板从菜单栏往下挂、顶边不动，被点的那一行不会因为窗口长高而上移。Hogan 2026-12-09 定：照 Windows 弹出窗口贴着任务栏往上长的习惯，不改（#159）。
14. 代理本身跟不了（`proxyUnsupported`，例如 SOCKS4）时，订阅行的浮层在「代理无法照着走，已暂停读取」下面多一行恢复办法「改用 http:// 开头的代理地址（HTTP 端口或混合端口）」；系统代理没响应（`proxyUnresolved`）时下面多一行「检查代理软件有没有打开、代理地址有没有写对」。两行讲述人也读；Mac 的浮层只写原因。

设置窗口和 Mac 有意不同的地方：

1. 支持标题栏自定义时，WinUI `TitleBar` 在同一行居中显示图标和标题，并使用系统窗口按钮，标题栏和按钮的颜色跟着外观。其他系统沿用系统标题栏，深浅也跟着外观。侧边栏从标题栏下面开始，设置内容区为 700×460 DIP，宽度固定、只能拉高。Mac 的内容伸到透明标题栏下，侧边栏留 52 给红绿灯。
2. 「通用」提供托盘悬停显示费用和 Token、开机自启动。「外观」没有皮肤，所以不分「原生面板 | 自定义皮肤」页签：上面是浅色 / 深色 / 跟随系统三张图，画出当前样式的面板在那种外观下的样子，裁切、缩进、投影和图名加粗照 Mac `AppearanceChoices`（新版铺满整张图；经典左右缩进 22、顶部留 10、上两角圆角 5、黑 25% 投影；跟随系统左浅右深）。Mac 是运行时用样例数据（`AppearancePanelSample`）离屏渲染面板；Windows 打包了同样画面的图（`Assets/AppearanceThumbnails`），是 Windows 面板自己在演示场景 `appearance-sample` 上的 1x 截图，这个场景照 Mac 样例逐项取值：四个订阅和读数（Claude 64%/69% Max，Codex 88%/21% Plus 重置券 2，Cursor 月 59%，Grok 7d 12%）、四个数字（$44.50、70.8M、缓存 67.5M、3.7h）和近期消耗的曲线（Codex 在最近 7 个小时，份额 1、3、2、5、4、2、3）。不完全一样的地方：Mac 的 7 个小时从打开设置的那一刻往回数，Windows 的图截在演示时钟的 15:42，曲线的时间刻度停在那一刻；两边都是静态图，不随用户自己的设置和数据变。图只读安装目录里的文件，不联网，不读用户数据；CI 每轮重截一次，和打包的图差太多就失败，提示换图。下面一张「面板」卡放样式、订阅额度显示和显示订阅配额。两种面板样式使用同一套设置页，经典样式下设置窗口也跟着浅色。
3. 「数据目录」只有「隔离运行时目录」：后端没有 Mac 的「额外 Codex Home」设置（Tauri 版同样没有，缺口 G20），隔离目录能覆盖同样的需要。路径是完整的 Windows 路径，中间省略，悬停看全文。
4. 「关于」的更新照 Windows 自己的更新流程（平台差异 5）：「检查更新…」的结果写在版本下面，查到新版多一个「安装更新」；外测版不自己更新，版本后写「· 外测」、没有按钮。「更新通道」分为稳定版和预览版。新装和旧设置升级默认稳定，切换只清掉旧提示。下载期间锁定通道，切回稳定后保留已装版本。「自动检查更新」默认开启，关闭后仍可手动查。链接是 vibe-usage、vibe-usage-windows 和 VibeCafé。诊断是原生版报告（「Vibe Usage 原生版诊断报告」），点一次收集一次，预览和剪贴板是同一份。
5. 「没检测到代理时」的菜单是 Windows 的弹出层（点外面、Esc 收起，↑ ↓ 回车选），长相照 Mac 新版菜单。确认「重置配置」和「退出 Cursor 登录」用 Windows 的对话框。
6. 表格行除了拖动，还能在开关上按 Alt+↑ / Alt+↓ 调整顺序；侧边栏 ↑ ↓ 切页。
7. App 图标（关于页和侧边栏底部）：Windows 的图标文件是透明底上的黑色图形，深色窗口上看不清，所以照 Mac 图标的样子垫一块浅色圆角底板（按 Apple 图标网格的比例），图形用 `Assets\AppIcon.ico` 本身。
8. 「用量来源」的「反馈问题」：网址最长 2000 个字符（Mac 是 3600），因为 Windows 文档给交给浏览器的网址写的上限约 2083 个（2026-12-23 在 CI 的 build 26100 加 Edge 上实测，2000 和 3600 个字符都原样收到；更早的系统没测）；放不下时从最后一行来源开始省略，用户要填的部分和固定的几行一直保留。系统一行写 Windows 的版本，脱敏规则认 Windows 的路径。CLI 同步失败的代码多认一个 `config_changed`，跟 CLI 现行的代码表一致。

外壳自己不联网：工程用禁用接口清单（`BannedSymbols.txt`）挡住 HTTP、套接字、网页控件、远程图片和启动外部程序，打开网页交给后端的 `open_external`。

## 验收清单

真机验收清单见 `docs/WINDOWS_ACCEPTANCE.md`。
