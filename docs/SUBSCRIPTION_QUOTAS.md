# 订阅配额实现与复测边界

## 用量项顺序

2026-09-19 已批准：通用时间窗口按周期从短到长排列。确定的通用别名使用紧凑标签（`Daily` → `1d`、`Weekly` / `1w` → `7d`），所以同时存在两个常用窗口时始终显示 `5h` 在上、`7d` 在下。产品专属、模型专属和功能额度随后保持各自原始相对顺序。经典面板由 `native/src/VibeUsage.Display/ClassicQuota.cs` 的 `Meters` 排序；没有 5h 窗口的产品直接从首个真实窗口开始。

经典面板的 Codex 卡片没有 5h 窗口，`meters` 里也没有其他额度项时（有没有 7d 窗口不影响），`native/src/VibeUsage.Display/ClassicQuota.cs` 的 `FiveHourPlaceholder` 为 Pro / Prolite 显示「不限额」。Plus、Business 和 Business ProLite 在接口报告 `fiveHourNotEnforced` 时显示「不限额」，其余情况显示「近 5 小时无活动」。其他套餐不补这一行。

用户可以选择任意数量的订阅产品，按设置中的顺序显示。经典面板为每个已选产品画一张卡片，多于两张时横向滚动。新版面板从 5 家起显示前 3 家，其余折叠。自动检测只影响首次推荐（首次启动会勾选全部已检测且已就绪的产品，Antigravity / AGY 除外：Google 表示不支持第三方读取额度，要用户自己打开；已保存的选择不变）；手动选择不受安装路径限制。

## 数据流和职责

- `crates/core/src/quota_product.rs`：应用侧产品目录，集中维护名称、可用性、CLI 路由、常规目录和命令检测。Windows 应用安装位置在同一模块适配。
- `crates/backend/src/commands.rs` 在启动时初始化默认选择，处理选择、区域和用户输入的凭据。下文的 Rust 服务文件均位于 `crates/backend/src/services/`。
- `rate_limits.rs`：刷新调度和短期内存缓存。Codex 和 Claude 由原生后端读取，其他已接入产品通过 `quota_cli.rs` 调用 CLI 的版本化 JSON 接口；CLI 结果里的可选 `emptyReason` 会映射到 `RateLimitEmptyReason`，缺失或未知取值保持 `None`（向前兼容）。每张卡片的快照另带 `source`（实际来源）和 `liveFailure`（固定失败原因），见下文「失败原因和来源（不放原文）」。
- `native/src/VibeUsage.Display/` 负责额度展示规则。图标行、卡片与设置页共用 `native/src/VibeUsage.App/Panel/ProviderMarks.cs` 中的 Lobe Icons 单色路径。

## 什么时候读（八家同一条规则）

维护者 2026-12-31 批准（「用户都打开面板了，肯定得查呀，点刷新就更是了」），取代 2026-11-24 Antigravity 的「用过才问 Google」和 AGY、Grok 的 5 分钟间隔：

- **打开面板就读。** 距上次读取不到 60 秒的不重读（`rate_limits.rs` 的 `MAX_AGE`，八家相同）；因网络出口暂停的由 `recheck_egress` 每次打开都重新判断。打开时正好在单读某一家，就等它读完，再读其余到期的。
- **点刷新就读。**「刷新额度」「重试」「更新数据」不看间隔；已有一轮在读时合并到那一轮。
- **没人看就不读。** 启动、开机自启、定时同步都不读额度，面板一直开着也不会定时重读。改了额度相关的设置之后照旧重读：打开一张卡、登录或退出 Cursor、改 ZCode 的区域或 Key，都只读这一家；改「没检测到代理时」读到期的（清除 ZCode 的 Key 会关掉这张卡，不读）。后台同步发现 Cursor 登录失效时只清掉旧数、通知外壳，下次打开面板或点刷新再读；读额度时自己发现的，当场重读 Cursor（`cursor_login.rs` 的 `after_end`）。
- **换了账号，旧数立刻消失。** Cursor 登录有变化、ZCode 换区域或 Key 时，先清掉那一家并发事件，不等正在读的一轮（AGY 可能占 20 秒）；设置页也不等。那一轮结束后再单独读它，途中用旧账号读回来的结果丢弃。
- **关掉「显示订阅配额」就不读。** 面板上看不到额度，所以打开面板不读，「更新数据」只同步用量；重新打开开关后，下次打开面板时读。关掉时丢掉已有的读数（`rate_limits.rs` 的 `forget`），设置的状态列退回「已检测 / 未检测到」，不留着不会再更新的旧告警。这时在设置里改某一家仍读那一家，改「没检测到代理时」不读。
- **第一次打开。** 启动后还没读过的卡片，面板首帧就是读取中（`QuotaRefresh.Opening`），Codex 有匹配的快照就先显示那份数字；开机自启、代理还没就绪时打开，读取中一直显示到代理就绪，就绪后只读一次。没读过的产品在设置里不算告警。
- **例外。** Claude 在「没有订阅额度」后的 30 分钟等待照旧，见下一节。

网络隐私原则逐条：启动的程序、代理、出口检测和暂停、遥测开关、单独关闭每一家都不变（第 1–4 条）；AGY 和 Grok 的读取变多，但只发生在打开面板或点刷新时，启动那次没人看的读取去掉了，隐私说明已同步（第 5 条）。AGY 和另一家经 CLI 读的同时到期时启动器运行两次，npm 的最新版本也查两次，不带账号。

## Claude 探测约束（与 macOS 逐项一致）

**读取顺序**（原生版，vibe-usage-windows#224，照 macOS `RateLimitCoordinator`）：先实时读，Claude 桌面端记录垫底。`crates/backend/src/services/claude_usage.rs` 的 `read` 依次是：

- 组织策略禁止，或者没有可启动的 Claude Code：有记录就原样显示记录，包括它不能用的四种原因；没有记录才写策略或「未找到 Claude Code」。
- 卡片上还没有数字、记录可用：先显示记录，再去读。
- 实时读到就用实时的，记录过期、装了多份桌面端、涉及多个组织都不影响。
- Claude Code 回答没有订阅额度（`sessionWithoutPlanLimits`）时，记录可用就显示记录，不写失败原因。之后 30 分钟内，只要记录可用，就不再自动启动 Claude Code，也不算线路、不做出口检测。重启 App 或电脑、在经典面板重试其他产品时也遵守这个限制。没有可用记录时照常询问，收到同样答复就写「未使用订阅登录」，不新建或延长等待。
  - 原生版在应用自己的 `local_data/claude-wait-until.json` 只存截止时间（Unix 毫秒）。重启只等剩余时间。缺文件、损坏、已到期或剩余超过 30 分钟时不沿用。进程内用单调时钟计时，写入失败仍有效。实时读到额度、关掉 Claude 卡片或到期后下次读取时清除。关闭卡片前发起的读取即使稍后才结束，也不能恢复等待。
  - 手动刷新 Claude 或全部额度可以提前尝试。如果手动读取被暂停或失败（如超时），原因提示只保存在内存里，等待期间仅在自动显示同一份桌面端样本时沿用。
- 读取失败或暂停：见下文「Claude 实时读取失败时」。

**账号。**桌面端和 Claude Code 各自登录，可能不是同一个账号。桌面端记录最新一条样本（24 小时以内）的 `org`，和 `~/.claude.json` 的 `oauthAccount.organizationUuid` 都知道、而且不同时，Claude Code 的数在悬停里写「来源：Claude Code 登录的账号」（快照的 `sourceLabel`；经典在每一行的悬停末尾，卡面不写）。后者只有在读数的账号和这个文件里登录的账号对得上时才算数；任一边不知道就不写。组织编号只在内存里比（`OrganizationScope`），不进快照、日志和诊断。

新版面板悬停「其余 N 个」时，Claude 数字下方也显示该行浮层的来源行；上方已经写了它的数字是多久前的（见下文「旧数字」），下方就不重复。跨账号的旧数同时注明多久前读取（不知道时间时写「缓存」或「上次实时读取」）和读取失败原因。暂停原因在浮层上方只写一次。

`crates/backend/src/services/claude_usage.rs` 的 `probe_command` 通过 `PROBE_ARGS` 和 `--settings` 构造探测命令。参数和请求体由单元测试覆盖。

- 查找程序与「已检测」用同一条规则（`crates/core/src/claude_code.rs`，2026-11-09 起）：依次是 `VIBE_USAGE_CLAUDE_BIN`、`~\.local\bin\claude.exe`、`~\.claude\local\claude.exe`、`%LOCALAPPDATA%\Programs\Claude Code\claude.exe`，再按 PATH 目录顺序、目录内按 PATHEXT 顺序找 `claude.*`（与 `quota_product::path_executables` 共用）。以前读取时只找 `claude.exe`，而 npm 安装只在 PATH 上放 `claude.cmd`，结果是「已检测」却永远读不到；macOS `discoverBinaries` 一直会查 PATH。`.cmd` / `.bat` 不经 `cmd.exe` 运行（探测参数里的 JSON 会被 cmd 改写），而是把 npm / pnpm / Yarn 生成的 shim 当文本读，取最后一个以 `%dp0%` 或 `%~dp0` 开头的带引号路径：是 `.exe` 就直接启动（npm 版 Claude Code 2.1.x 的 `bin\claude.exe` 即此类），是 `.js` 就用 shim 同目录的 `node.exe`、否则 PATH 上第一个 `node.exe` 运行（与 shim 自己的选择一致）；两处都没有时才退回 App 内置的 Node（fnm 这类 Node 管理器只在它挂钩的 shell 里把 `node` 放进 PATH，开机自启的 App 看不到），指向另一个 `.cmd` 时最多再跟一层。解析不了的 shim、无扩展名的 POSIX `claude`、`.ps1` 都跳过。PATH 上 `WindowsApps` 目录里的 `claude.exe` 读取时也跳过（「已检测」仍算它，桌面端本来就算已检测）：那是旧版 Claude 桌面端注册的应用别名，运行它打开的是桌面应用（[官方说明](https://code.claude.com/docs/en/troubleshoot-install)）。去重后最多试 3 个候选，卡片显示最后一个候选的原因（与 macOS 一致）。
- 必须带 `--print`。Claude Code 2.1.246 起，`--input-format stream-json` 缺 `--print` 会直接报错退出，探测在 `initialize` 之前就失败（vibe-usage-app#35；Windows 到 #25 才补上）。
- 用户关掉的流量照样关着，额度照常读（网络隐私最高原则第 4、6 条，2026-11-24 起）。按 Claude Code 2.1.330 的代码和只记主机名的本机代理实测：`CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC` 会拦下 Claude Code 认为非必要的所有请求，查额度（`/api/oauth/usage`）也在内；开着时 `get_usage` 只用 Claude Code 自己存的 `cachedUsageUtilization` 快照回答（60 秒内直接复用，查不到时最多拿 1 小时内的旧数），而这个快照没有任何地方会刷新，用户自己的会话也不会。所以探测进程只清掉这个总开关，同时打开 Claude Code 所有能单独关闭的开关（`vibe_core::claude_nonessential::QUIET_ENVIRONMENT`：快速模式（顺带省掉组织快速模式状态请求）、遥测、错误报告、自动更新、bug/反馈命令和问卷、GrowthBook 与功能开关、vitals、模型目录、安装检查、官方插件市场自动安装、`DO_NOT_TRACK`），环境变量和进程内 `--settings`（`probe_settings()`，命令行设置的优先级高于用户的设置文件，Claude Code 启动后会重新读那些文件的 `env`）里各放一份。用 Claude Code 2.1.330、登录有效、设了代理变量时实测，只观察到连往 `api.anthropic.com` 的连接，按代码对应查额度一次（60 秒内有它自己的快照时不发），外加每次启动都会发、没有单独开关能关的 `/api/claude_cli/bootstrap`；同样条件下总开关开着时一个请求都没发。按代码，Claude Code 还可能在同一地址、用同一账号：没设代理变量时预连接（`HEAD /api/hello`）；账号资料缺失或超过一天时刷新（`/api/oauth/profile`）；Team / Enterprise 账号读取远端托管设置和组织策略限制（`/api/claude_code/settings`、`/api/claude_code/policy_limits`）；符合条件的 Pro / Max 账号（个人订阅也算）在邀请资格缓存缺失或超过一天时刷新；登录过期时向 `platform.claude.com` 续期。用户或组织显式开启的 OpenTelemetry 导出、显式开启的网关模型发现不在这组开关里，照原设置；自定义 `ANTHROPIC_BASE_URL` 时预连接发往它。Claude Code 配成 Bedrock / Vertex / Foundry 等第三方服务时，这类登录没有订阅额度（`rate_limits_available: false`，卡片显示「Claude Code 未使用订阅登录」），而 Claude Code 启动时为确认模型可用，可能用用户的云账号向一个或多个模型各发一个固定的 `.`（`max_tokens: 1`），可能产生少量用量；App 不去识别这种配置（要和 Claude Code 对这几个键的布尔解析、设置优先级完全一致太容易出错，误判会让订阅用户看不到额度），和 main 一样照常启动并在隐私说明里写明。试过但没采用：按主机名过滤的本机中转分不开这几次请求（同一个主机）；解开 TLS 的中转能分开，但要让用户的 Claude 登录令牌以明文经过我们的进程；总开关开着时本机没有新鲜的额度记录；`--bare` 根本不读登录。组织的托管设置优先级高于 `--settings`。托管设置里的 `env` 在 Claude Code 2.1.330 里按键合并（schema 原文「env keeps its own per-key union」，与 `managedSourcesBehavior` 无关），所以对这一个键，设了它的最高来源说了算：注册表 HKLM `SOFTWARE\Policies\ClaudeCode` 的 `Settings` 设了这个键就以它为准，否则看 `C:\Program Files\ClaudeCode\managed-settings.json` 加按顺序合并的 `managed-settings.d\*.json`（后面的文件设了这个键就以它为准，空字符串也算）；HKLM 和托管文件都没有策略时才看 HKCU。这样算出来总开关是开的（`is_forced_by_policy`；托管设置里只用这个键和几个代理变量，其余内容在内存里随即丢弃），就不启动额度探测；Claude 桌面端记录照常读取和显示（读它不联网，过期或无法确认时显示它自己的原因），没有桌面端记录、原本要启动 Claude Code 时，卡片为 `NoData` + `nonessentialTrafficDisabled`（「组织策略关闭了 Claude Code 非必要流量 · 无法读取」），不显示旧数、没有重试，每次刷新都重新检查。claude.ai 后台下发的托管设置本机看不到，这种情况下探测照常运行，Claude Code 可能用自己的近期快照回答，也可能没有窗口。`managedSourcesBehavior`（含显式 `merge`）不影响这个键的判断，因为 `env` 默认就逐键合并；只有组织显式关掉逐键合并（`CLAUDE_CODE_DISABLE_ADMIN_ENV_UNION`）、或机器策略 JSON 损坏时，App 与 Claude Code 的判断可能不同。托管 `env` 的变量名和 Claude Code 一样不区分大小写。与 macOS `ClaudeNonessentialTraffic` 一致；#190 的通用暂停代码里叫 `vendorTrafficDisabled`。不传 `--bare`。
- `get_usage` 请求必须带 `skip_behaviors: true`（2026-11-06 经维护者按架构审批门批准）。不带时，Claude Code 会先扫描最近 7 天的本地对话记录，为 `/usage` 生成消耗分析，扫完才回答。卡片不使用这部分，而重度用户的这次扫描可能超过单个程序 8 秒的预算（#25）。配额与套餐字段在两种情况下来自同一路径。
- 原生版套餐徽标默认按 `get_usage` 的 `subscription_type` 显示，首字母大写。显式返回 `ultra` 时显示 Ultra。返回 `max` 时，只有同一次探针的 `initialize` 回复中 `account.subscriptionType` 去掉首尾空白后与 `Claude Ultra` 完全匹配（忽略大小写），才显示 Ultra。字段缺失或为其他值时仍显示 Max。5 小时窗口不参与判断。内存缓存保存已解析的徽标，Claude Code 的磁盘回退快照仍无套餐徽标。
- Rust 从 Claude Code 实时回复的 `rate_limits.limits` 和缓存的 `cachedUsageUtilization.utilization.limits` 解析 Fable 等模型周额度。只取 `group == "weekly"` 且有模型名的行，名称和已用百分比分别来自 `scope.model.display_name` 和 `percent`。周期为 7 天。`resets_at` 支持 Unix 秒和 ISO 时刻，读取时已到或已过重置时间就跳过该行，缺少重置时间则保留。
- 原生版照 macOS `ClaudeUsageProbe` 再读三项。`rate_limits.seven_day_opus` / `seven_day_sonnet` 按 5h、7d 的同一条窗口规则解析，缓存（`cachedUsageUtilization.utilization`）里也读，照 macOS `ClaudeUsageCache`。`rate_limits.extra_usage` 只读实时回答：`is_enabled` 为真且 `monthly_limit` 大于 0 时，给一行「额外」，值为 `used_credits / monthly_limit` 的百分比（计算顺序同 macOS：两项各除以 100，再算占比）；没有 `is_enabled`、未启用、`monthly_limit` 缺失或不大于 0 时没有这一行；开关为真、上限有效、只有 `used_credits` 缺失或为 `null` 时显示已用 0%。两边额度都以账户货币的最小单位计，金额不显示，macOS 也只显示百分比，金额只给网页皮肤用。
  - 这三项使用 `ProviderRateLimit` 的现有字段：Opus、Sonnet 接在 `modelScopedMeters` 的模型行后面，id 用保留名 `seven_day_opus` / `seven_day_sonnet`（`claude_models::SEVEN_DAY_MODELS`），标签是 Opus、Sonnet；原生壳的 `DisplayMapping` 把它们还原成 macOS 的 `sevenDayOpus` / `sevenDaySonnet`。「额外」是 `meters` 里的一行 `on-demand`，标签「额外」，和 Cursor 的按需额度同一种行。
- 新版面板照 macOS 新版：5h、7d、Fable 等命名模型行、Opus、Sonnet、「额外」。经典卡片照 macOS 经典：5h、7d、Opus、Sonnet、「额外」，超过 3 行时折叠；Fable 等命名模型行在经典卡片不显示（#95，维护者决定）。新版的「额外」行不画进度三角、不按节奏变红；经典的「额外」行照 macOS 经典，和其他行一样按用量着色。
- 返回的模型列表以本次为准，空列表会清空旧行。只有整个 `limits` 字段缺失、账号可核对且模型尚未到重置时间，才沿用上次实时读数。只沿用 Fable 这类命名模型行（同 macOS）；Opus、Sonnet 只看本次读数，本次没有就不显示。缺 `limits` 却带了 Opus 或 Sonnet 的快照，模型列表也算「本次给了」，上次实时读到的命名模型行不再沿用。账号按既有回复中的邮箱与组织名在进程内比对，缓存参与比对时还须匹配缓存和当前账号 UUID。读到套餐变更或关闭 Claude 配额时，清除之前的模型读数。
- 窗口为 `null` 视为「没有该窗口」，不是坏数据。实时回答、`~/.claude.json` 缓存、Claude Desktop 记录（`crates/core/src/rate_limit/claude_desktop.rs`）三条路径都只跳过该窗口，保留其余窗口。Claude Desktop 记录里非空但不是数字的值仍判整条无效；实时回答和缓存遇到不合法的窗口只丢掉该窗口。
- 原生版读 `~/.claude.json` 缓存时，5h、7d、Opus、Sonnet 过了重置时间，和实时回答一样保留百分比和重置时间、去掉窗口时长（同 macOS `ClaudeUsageCache.window`），5h、7d 都过了也照样用这份缓存。新版浮层里过期的每一行写「已重置，等下次读取」，5h、7d 全过期时卡片这一行写短词「已重置」；经典照 macOS 经典留着百分比、不画时间条，悬停写「重置 剩余 已重置」。缓存超过 7 天不用、账号不符不用，这两条不变。
  - 状态随之变化（和 macOS 一致）：实时读取失败、而缓存未满 7 天且 5h、7d 全过期时，以前这份缓存被整个丢掉，卡片是失败说明加「重试」；现在显示这份缓存，不再有「重试」，经典的标签不再有琥珀点，设置里的状态列显示「已检测」，失败原因只写在来源行（例如「来源：缓存 · 读取超时」）。
- Claude Desktop 记录 `plan-usage-history.json` 在三处查找：普通安装的 `%APPDATA%\Claude`；MSIX 包旧版的 `%LOCALAPPDATA%\Packages\Claude_<包后缀>\LocalCache\Roaming\Claude`；MSIX 包 2026-11 更新后写入的 `%LOCALAPPDATA%\Claude-Data\claude_<包后缀>`（记录直接在这一层，#27）。`Claude_` / `claude_` 前缀不区分大小写，后缀只接受字母和数字。判断「装了多份」按安装而不是按目录：同一个包后缀的新旧两个目录算同一份安装，两处都有记录时取修改时间较新的一份（同样新时取新目录）；只有包后缀不同、或普通安装与 MSIX 包同时有记录，才算多份安装、不猜账号。比较前先解析链接（`canonicalize`，失败时用原路径），用户把旧目录链接到新目录时同一个文件只算一次。

## Antigravity / AGY 探测约束（与 CLI 查找规则一致）

2026-11-19 接入（vibe-cafe/vibe-usage-windows#54），对齐 macOS 0.7.4（vibe-cafe/vibe-usage-app#53）。读取全部由 CLI 完成（`quota fetch --product antigravity`）。2026-11-24 按 Hogan 批准的办法改过（工作区《交接笔记/隐私修复/Antigravity额度读取-封号风险与新做法》），其中「用过才问」2026-12-31 起取消：

- **每次都问 Google**（vibe-cafe/vibe-usage#332）。CLI 每次 `quota fetch` 都真的去读，不再先看本机有没有用过。多久读一次只由 App 决定，见上文「什么时候读」。读失败时显示上次读到的数，标成缓存并写明原因，只留还没到重置时间的窗口，不猜数字；确认需要登录时丢掉旧数。上次的数记录在 `~\.vibe-usage\antigravity-quota.json`，不含任何令牌或账号。0.7.9 之前的 App 会每分钟轮询，CLI 对它们 5 分钟内最多真读一次，其间返回上次的结果，读失败或需要登录也一样。
- **问的顺序。** ① 官方的 `agy -p /usage --output-format json`（只给 1.1.11 及以后，版本检查结果按程序记住）；② 正在运行的桌面端自己的本机服务：一条 PowerShell 查本会话里路径带 antigravity 的 `language_server` 进程和它监听的端口，用它命令行里自己的本机 CSRF 令牌，只发到这个进程的 `127.0.0.1` 端口（桌面端 2.42.0 的命令行里不再有这个令牌，会跳过这一步）；③ 前两步都不行才临时启动桌面端自带的 `language_server`（agy 用完了这一轮的时间，下一次先问桌面端，桌面端答不上来，剩下的时间再问 agy；桌面端一直答得上来就保持这个顺序，答不上来或 agy 换了版本才恢复），版本号读安装目录 `resources\app\package.json`，没有就读 `resources\app.asar` 里的 `package.json`，读不到就不启动（不再写死 `2.33.0`）；按它日志里报的协议（2.42.0 是 HTTP，更早是 HTTPS）访问 `127.0.0.1`（vibe-cafe/vibe-usage#297）。
- **agy 子进程。** 只在我们启动的 agy 里设 `AGY_CLI_DISABLE_AUTO_UPDATE=true`；它的 PATH 最前面放什么都不做的 `rundll32.bat`，`BROWSER` 指向 `browser.bat`，静默登录失败时 agy 想打开浏览器会先碰到它们，CLI 随即结束 agy。agy 若不经这两条路、直接调系统接口打开浏览器，这一层拦不住。agy 报「需要登录」后不停用，下一次读取照样再问，由替身立即结束。2026-12-22 在 Windows 11 虚拟机里用 agy 1.6.1 验证过：未登录时 agy 经 PATH 调 `rundll32`，被替身拦下，没有打开浏览器。
- **App 这边。** 和其他产品同一条规则，见上文「什么时候读」。设置里 AGY 那一行不写「Google 表示不支持第三方读取额度」：维护者 2026-11-26 定从界面删掉（嫌防守性文字多），这个事实只写在 `PRIVACY.md`。
- **单独放在最后读。** CLI 给 AGY 最多 20 秒，平时也要几秒，而它现在每次打开都读。所以一轮的顺序是 Codex、Claude、其他经 CLI 读的（Kimi / ZCode / Grok / Cursor / OpenCode Go 同一次运行，最慢的一个决定这几家什么时候回来），最后单独为 AGY 再运行一次 CLI。前面几家先显示、先停转圈，它们整次失败也不影响 AGY；两次运行各有 30 秒预算。只有其中一边到期时只运行一次。macOS 同样处理（维护者 2026-12-31）。

- CLI 找 `agy.exe` 的顺序：`ANTIGRAVITY_CLI_PATH`（测试用）→ `~\.local\bin\agy.exe` → PATH 上的 `agy.exe` → 官方安装位置 `%LOCALAPPDATA%\agy\bin\agy.exe`。最后一项由 vibe-cafe/vibe-usage#176 加入（要等它发到 npm 才生效）；官方文档（antigravity.google/docs/getting-started）和安装脚本 `install.ps1` / `install.cmd` 都装到这里，要等 `agy install` 改了用户环境变量才进 PATH，而开机自启、一直挂在托盘的 App 看不到之后改的 PATH（App 把自己启动时的 PATH 传给 CLI）。CLI 发版前，agy 不在 App 的 PATH 上时卡片会显示「请安装 agy 或 Antigravity」。
- 代理（`crates/backend/src/system_proxy.rs` 的 `proxy_variables`）：每次 CLI 运行都按当下的系统代理（手动代理、按协议分开的写法、例外列表、PAC 由 WinHTTP 求值）给出 `HTTPS_PROXY` / `HTTP_PROXY` 和 `NODE_USE_ENV_PROXY=1`；只开 SOCKS 时传 `socks5://` 并把开关设为 `0`；PAC 求值失败时，系统里同时开着手动代理就用手动代理（和 Windows 自己一样），否则指向一个关闭的本机端口，让请求失败而不是直连（一批主机中只要有一个的 PAC 结果拿不准，PAC 没判为直连的主机这一轮都指向这个端口，不借用 PAC 给别的主机的代理，vibe-usage-windows#204）；App 自己的环境里已有代理变量（含 `ALL_PROXY`）时沿用它，不注入系统代理。Node 22.21+/24 在这种环境下连 `127.0.0.1` 也会交给代理，代理不在本机或 Clash 走全局模式时就读不到额度，所以 `NO_PROXY` 总会并进 `localhost,127.0.0.1,::1`（大小写两种写法合并，保留用户原有的条目，`*` 保持原样），同步、配额、诊断都经过 `sync_engine::cli_command` 这一处；CLI 发往 agy 的请求自己也不走代理（vibe-cafe/vibe-usage#176）。
- 只认 `agy.exe`，不认 `.cmd` / `.bat`：官方渠道只发 exe；Node 不经 shell 启动不了 `.cmd`；有报道说 Antigravity 桌面端也会注册 `agy` 这个命令名，那种启动器会打开桌面端，而不是读额度。
- App 的「已检测」（`quota_product.rs`）：`~\.gemini\antigravity-cli`、`~\.gemini\antigravity`、上面两个固定位置（`quota_product::antigravity_cli_paths`，与 CLI 的 `antigravityInstallPaths()` 是同一份列表，改一边要改另一边）、PATH 上的 `agy`（按 PATHEXT，和其他产品一样）、桌面端 `Programs\Antigravity\Antigravity.exe`（Antigravity 2.0 桌面端和 1.x IDE 共用）和 `Programs\Antigravity IDE\Antigravity IDE.exe`（2.x 独立 IDE），根目录是 `%LOCALAPPDATA%`、`%LOCALAPPDATA%\Programs` 和 Program Files。官方文档没写桌面端装在哪，这两个位置来自 Google AI 开发者论坛的用户报告，是推断。只装了桌面端或 IDE、没装 agy 也算「已检测」（macOS 认 `Antigravity.app` 也是这样）；首次启动不会自动勾上（2026-11-26 起 Antigravity 一律由用户自己打开），用户打开后卡片提示去装 agy。
- Antigravity / AGY 卡片显示一个模型组的 5h / 7d（优先 Gemini）。`programNotFound` 或旧 CLI 的 `missing_credentials` 显示「请安装 agy 或 Antigravity」，登录被拒显示「请在 Antigravity 中登录」。`programNoAnswer` 显示「没有返回额度」。有缓存时保留额度条，在下面写「来源：缓存 · 没有返回额度」。

## Grok 主动读取（2026-11-25 Hogan 批准，工作区《Grok主动读取-审批门方案》）

读取全部由 CLI 完成（`quota fetch --product grok`，vibe-cafe/vibe-usage 的 Grok 主动读取 PR，要等它发到 npm 才生效）：

- CLI 找到官方 `grok.exe`（`%USERPROFILE%\.grok\bin`、PATH；不认 `.cmd` / `.bat`）后，先过出口检测，再启动 `grok agent --no-leader stdio`，只发 `initialize` 和 `_x.ai/billing` 两条消息问当前账期，拿到就结束进程，整次最多 10 秒。不建会话、不发提示词、不耗额度；Grok 用它自己的登录问 xAI，App 和 CLI 都不读 Grok 的登录文件。子进程里设 `GROK_DISABLE_AUTOUPDATER=1`，去掉 ZCode 的两个 Key 变量，代理变量原样继承（`system_proxy.rs` 给 CLI 的那一套）。
- 结果：问到当前账期 → `source: live`；没登录 → `unauthorized` + `credentialsMissing`，不显示旧数；用 xAI API Key 登录 → 「当前登录方式不含订阅额度」；其他失败（账单服务出错、Grok 太旧、超时、没装）→ 照旧读 Grok 日志末尾里它上次查到的数（`source: local`），并带 `failureReason`（`programNoAnswer` / `programOutdated` / `timedOut` / `programNotFound`），来源行写明原因。本周还没用过时 Grok 不写百分比，按 0% 显示（和 Grok 自己的界面一致）。
- 出口检测：Grok 在 CLI 的 `EGRESS_GATED_PRODUCTS` 里，检测主机是 `cli-chat-proxy.grok.com` 自己。暂停时不启动 Grok：日志里有本账期的数就照常显示（CLI 结果是 `ok` + `source: local`，另带 `pauseReason`，来源行写明暂停原因），没有就是 `unsupported` + `pauseReason`，卡片一行原因，和 Antigravity 一样。
- App 这边：和其他产品同一条规则，见上文「什么时候读」。出口检测暂停时，下一次刷新就重读（`recheck_egress`，见下节），暂停期间 CLI 不启动 Grok，只重新判断出口。
- **真机待测**：`grok.exe` 的实际安装位置、能否直接启动、超时后进程树收尾（`taskkill /T /F`）。

## Cursor 探测约束（单独登录：2026-11-25 Hogan 批准，工作区《Cursor-加密凭据-方案》）

2026-11-25 接入，对齐 macOS（vibe-cafe/vibe-usage-app#53）；最初由外部贡献者在 vibe-cafe/vibe-usage-windows#23 实现，这里在最新 main 上只保留了 Cursor 部分。Cursor 3.27 起把本机登录加密（vibe-cafe/vibe-usage#144），不解密；同日 Hogan 批准「单独登录」：用户在设置里登录一次 Cursor，App 保存这份登录，CLI 用它读用量和额度（CLI vibe-cafe/vibe-usage#210，0.15.10 起）。App 刷新 Cursor 配额时调用 `quota fetch --product cursor`，同步用量时调用 CLI 的 `sync`。两种读取都由 CLI 发请求。

- **读什么。** CLI 认登录的顺序：App 经标准输入递来的单独登录（`--cursor-login-stdin`）→ CLI 自己存的 `~/.vibe-usage/cursor-login.json` → Cursor 自己 `%APPDATA%\Cursor\User\globalStorage\state.vscdb` 里的 `cursorAuth/accessToken`（只读这一行，不续期、不写 Cursor 的库）。不读浏览器 Cookie。App 自己不碰 Cursor 的任何文件；「已检测」只看 `~\.cursor`、`%APPDATA%\Cursor`、`Programs\Cursor\Cursor.exe` 和 PATH 上的 `cursor`。
  - CLI 0.15.12 起，额度通常从 `api2.cursor.sh` 的 `aiserver.v1.DashboardService/GetCurrentPeriodUsage` 读，用 Bearer 令牌。这一步读到额度后，套餐名用同一个令牌查同服务的 `GetPlanInfo`。已查到的套餐名按账号缓存 24 小时，缓存还有效时就少发这一次请求。
  - 主接口没有额度窗口、返回格式读不懂或报部分客户端错误时，CLI 用同一令牌拼成 Cookie，改读 `cursor.com/api/usage-summary`。没有额度窗口时，这个账号在接下来 24 小时直接读网页接口。Windows App 低于 0.7.10 且 CLI 检测到系统代理时，也直接读网页接口。超时、限流等临时失败时，有可用的同账号额度缓存就显示上次的数。
- **单独登录（`services/cursor_login.rs`）。** 设置「订阅配额」里 Cursor 开关下面一行，四种状态：未登录「未登录」+「登录」；等待中「请在浏览器里确认；如果 Cursor 让你去邮箱确认，点完邮件里的链接再回来」+「取消」；已登录显示邮箱（读不到写「Cursor 账号」）+「退出」；已失效「登录已失效」+「重新登录」，旁边一个次要的「退出」（不用确认，直接删掉这条失效记录）。原有的灰字「以 Cursor 命令行的身份登录，只用来读用量」维护者 11-26 定从界面删掉（设置页不放解释性句子），这个事实只写在 `PRIVACY.md`。文案见 `native/src/VibeUsage.App/Settings/SettingsRules.cs` 的 `Cursor`。CLI 不支持单独登录时不显示登录和重新登录按钮，已有的登录仍可退出。
  - **登录**：App 启动 `login cursor --json`。CLI 先输出 `{"event":"open","url":…}`，App 核对地址确实是 `https://cursor.com/loginDeepControl`（https、主机就是 `cursor.com`、没有端口和用户名、路径一致，`is_login_url`），通过才用默认浏览器打开，否则停掉 CLI，显示「登录地址不对，已取消」。登录成功后 CLI 输出 `{"event":"credential",…}`，App 存进凭据管理器；失败时输出 `{"event":"error","code":…}`，App 只认固定代码（`timeout` / `network` / `proxy`，其余算「Cursor 没有完成登录，请重试」），不保留 `message`。「取消」直接结束这个 CLI 和它启动的一切（Job 对象）。App 自己再兜一层 6 分钟上限（CLI 最多等 5 分钟，启动器可能先查 npm）。等待期间每秒重新读一次系统给 `api2.cursor.sh` 和 `cursor.com` 的路线（手动代理和 PAC；App 自己有代理变量时不读），开了、关了或换了代理就停掉这次登录，显示「代理设置变了，请重新登录」（和 macOS 一样），免得 CLI 按旧路线继续轮询和读邮箱。原来走代理的主机，PAC 一时答不上来不算变化（CLI 仍用原来的代理，不会直连）；原来直连的主机答不上来就算变化（刚开了 PAC）。取舍：App 拦不住 CLI 已经发出的请求，开代理后到下一次检查之间（不到 1 秒）CLI 可能还按旧路线轮询一次；用户开了代理还要重新打开 Cursor 页面、点确认，这么短的时间里拿不到登录。PAC 的答案按主机缓存 60 秒（原有），只改 PAC 规则、不换地址时要等缓存过期才看得出。没有 Node.js 时显示「没有可用的 Node.js 或 Bun」。
  - **保存**：Windows 凭据管理器里 Vibe Usage 自己的一条 `ai.vibecafe.vibe-usage.windows/cursor/login`（`services/credential_store.rs`，和 ZCode Key 同一套读写，`windows-sys` 的 `Win32_Security_Credentials` 原本就有，只存取我们自己的条目）。只留 CLI 凭据里已知的字段，刷新令牌和访问令牌相同就不重复存。单条上限 2560 字节，超过时分成最多 4 条（`/2`…`/4`），主条目最后写、最先删，读到缺条就当作读不了。
  - **交给 CLI**：每次 `sync` 和 `quota fetch` 都加 `--cursor-login-stdin`，凭据从标准输入递过去，写完就关；不放进参数和环境变量。到期要续期时先续期，再读代理准备命令（续期可能要一分钟，代理要按启动时的来）；命令准备好之后、启动前一刻再核对一次登录，这期间点了「退出」或重新登录就按当下的来。续期命令自己也在准备好之后核对，期间退出就不续。App 没有单独登录时省掉这个参数，CLI 按前面的顺序找登录。
  - **续期**：离到期（凭据自带的 `expiresAt`，约登录后 60 天）不到 7 天时，在交给 CLI 之前先跑 `login cursor --refresh --json --cursor-login-stdin`：拿到新凭据就存好再用；Cursor 说结束（`{"event":"expired"}`）就判定失效；其他失败 6 小时内不再试，旧凭据没过期就照用。续期一次只跑一个（每续期一次，cursor.com 的 Sessions 里多一条）。
  - **被拒后**：CLI 对 App 递来的凭据不续期，被 Cursor 拒绝（或已过期）就报 `signIn: expired`（同步里是「Cursor 登录已失效…」那句提示，告警码 `cursor_login_expired`）。App 收到后续期一次：成功就存好，额度这次立刻用新凭据再读一次（同步等下一次）；续期被拒，或者刚续出来、还没被 Cursor 接受过（实时读到额度、同步里没有 Cursor 的提示）就在一小时内又被拒，判定失效，不再续（每续一次 cursor.com 多一条会话）；超过一小时的拒绝另算，照常续期一次；续期没完成（网络等）卡片显示「登录续期失败」。
  - **失效**：凭据管理器里只留失效时间和邮箱，令牌删掉。之后每次运行仍递这条不含令牌的记录，CLI 把它当作无法使用的登录：额度报 `signIn: expired`，同步跳过 Cursor，不发任何带登录的请求，也不退回去读 Cursor 本机登录（和 CLI 自己存的失效文件行为一致）。「重新登录」或「退出」后恢复。
  - **退出**：点「退出」先在同一行展开确认，只有一句：「退出 Cursor 登录？」「只删除 Vibe Usage 里的这份登录，Cursor 编辑器不受影响。」+「取消」「退出」（维护者 11-26 定，嫌原来那段字太多）。撤销办法（cursor.com 设置的 Sessions 里显示为「Desktop App」，每续期一次多一条，按时间认，别撤正在用的 Cursor 编辑器那条，最多 10 分钟生效）和「Cursor 本机的登录还能读时照旧读取」写在 `PRIVACY.md`，不放界面；CLI `logout cursor` 的终端提示不变。确认后删掉凭据管理器里的条目；那一刻已经在跑的一次同步、额度读取或续期会跑完（和 CLI 自己「同步中途退出」的取舍一样），之后的运行不再带这份登录。Cursor 没有公开的注销接口，官网那边的登录留到自然过期或用户自己撤销。退出后 CLI 按前面的顺序找登录。换成另一个账号时，CLI 的防串账保护会让它等 App 最后一次同步满 7 天后才开始同步（CLI `APP_ACCOUNT_NOTICE`），额度照常读。
  - **CLI 支不支持**：设置窗口显示时（启动时预先加载的隐藏窗口不算），App 在后台跑一次 `help --all`，看有没有 `login cursor`；没有（CLI 早于 0.15.10）就不显示「登录」，已登录或已失效的仍能「退出」。支持的结论记到退出 App，不支持的一小时后再查，查失败下次打开设置再查。
  - **不进日志**：登录和续期命令的标准输出只在内存里解析，标准错误直接丢弃，不写 `sync.log`、诊断和同步记录。同步本身的输出照旧进 `sync.log`，CLI 保证不在里面打印凭据。
- **代理。** 和其他 CLI 产品一样经 `sync_engine::cli_command` 注入当下的系统代理（`system_proxy.rs`）。`cursor.com` 和 `api2.cursor.sh`（查额度、查套餐名、登录轮询和续期）都在开机代理探测和代理变量的主机清单里，PAC 对这两个主机给出的答案都会交给 CLI。CLI 照不了的代理（如只开 SOCKS4）返回 `unsupported` + `proxyUnsupported`，不发请求；登录时报 `proxy`，设置里显示「无法按你的代理设置连接 Cursor，未发送任何请求」。只靠 Windows「自动检测设置」（WPAD）下发代理、没有 PAC 地址和代理变量的网络，`system_proxy.rs` 目前认不出，会按直连（已知缺口，工作区《隐私修复/B块按第6条复查》记为后续；Windows 上的 Cursor 同步原来就走这条路，登录和续期也受影响）。Cursor 不在出口检测名单里（名单只有维护者点名的四家），登录和续期同样不检测，与 macOS 和 CLI 相同。
- **卡片。** 账期额度带时间进度条，通常显示 `Month`，约一周的账期显示 `7d`。按需额度显示为「额外」。Cursor 模型 / 第三方模型各用了多少只放在账期额度的悬停提示里（CLI 的 `breakdown`，标签映射 `quota_cli.rs:display_label`，与 macOS `QuotaCLIBridge.displayLabel` 相同）。套餐名在标题旁。悬停提示与 macOS `TooltipView` 一致：标题把 `5h` / `7d` / `Month` 写成「5 小时窗口 / 7 天窗口 / 月度窗口」，每行带「Token 用量」「时间」或「重置」小标签（对所有产品生效，PARITY 第 7 条）。
- **登录状态。** CLI 的 `signIn` 为 `required` 时显示「需要登录 Cursor」，为 `expired` 时显示「Cursor 登录已失效」。设置状态列对应「需登录 / 已失效」。新版面板点「去登录」，经典面板点登录提示卡片，都会通过 `SettingsDestination.Quotas` 定位 Cursor 行。`SettingsModel` 等待 CLI 支持检查结束，可配置时展开该行。
- **其他结果。** 缺少登录信息或登录被拒时，新版面板引导用户去登录，经典面板提供重试。凭据加密和续期失败分别显示「登录信息已加密，暂时读不了」「登录续期失败」。`retryable_error` 可重试。CLI 返回同账号缓存时按来源和失败原因标注。缓存按用户编号的单向哈希分开，续期不影响复用。
- **刷新。** 间隔见上文「什么时候读」。登录或退出后，App 丢掉 Cursor 卡片的内存快照并只重读 Cursor。判定失效时也丢掉快照：读额度时发现的当场重读 Cursor，后台同步发现的不读，等下次打开面板或点刷新。登录成功后马上同步一次，CLI 从上次成功同步的那周起往回补被跳过的用量（前提是 cursor.com 还留着记录）。首次启动且本机检测到 Cursor 时默认勾选（维护者 2026-11-08 定，见 CLI `AGENTS.md`）；已经初始化过选择的老用户不会被自动加上。
- **撤回。** CLI 撤掉单独登录时，新版 CLI 必须继续接受 `--cursor-login-stdin`（忽略内容即可）：App 有单独登录时每次都带这个参数，旧版 CLI 不认识它会让整次 `quota fetch` 失败（其他产品的卡片一起报错），`sync` 则会忽略它、改读 Cursor 本机登录。同样的情况也出现在登录后用户把 npm 源换成还停在 0.15.9 的镜像时（极少见，没有为它加检查）。App 撤回时隐藏登录行即可，凭据管理器里的条目留着无害。

## 出口检测（网络隐私最高原则第 3 条，2026-11-24）

`crates/backend/src/egress_check.rs` 的 `check_codex` 和 `check_claude` 负责检查。Codex（`codex_usage::send`，每次尝试之前，因为每次尝试都重新取路线）和 Claude（`claude_usage::fetch`，策略检查之后、有可启动的 Claude Code 时）在带账号的请求发出前检查：这个地址的实时路线（`system_proxy::live_route`，含应用自己的代理变量和 PAC）是直连时，才用关掉所有代理、不跟随跳转的独立客户端访问 `https://<主机>/cdn-cgi/trace`，5 秒、最多读 4 KiB，只取 `loc=`。Codex 只查 `chatgpt.com` / `chat.openai.com`（`chatgpt_base_url` 指向别处是用户自选的中转，OpenAI 看到的是中转）；Claude 按最终交给它的环境判断：先生成启动 Claude Code 的代理变量（应用自己的，或系统代理加上 PAC 判为直连、补进 `NO_PROXY` 的主机），再叠加 Claude Code 自己 `settings.json` 里 `env` 的代理键（只读这几个键；文件可以是 UTF-8、带 BOM 的 UTF-8 或带 BOM 的小端 UTF-16，PowerShell 5.1 会写出后两种；和 Claude Code 一样不认大端 UTF-16）。Claude Code 认 `HTTPS_PROXY` / `HTTP_PROXY`，不认 `ALL_PROXY` 里的 SOCKS 地址；只写在它自己设置里的 `ALL_PROXY=http://…` 它会用，App 目前当成没有代理，先按直连查出口（vibe-usage-app#325）（2026-12-23 在 macOS 上用假账号、断外网实测 2.1.332 和 2.1.354：前两个变量里写 `socks5://`、`socks5h://`、`socks4://` 地址，它都当 HTTP 代理用，发 `CONNECT` 过去，混合端口能读，只开 SOCKS 的端口读不出；不带协议头的地址写在环境变量里照常用，写在 `settings.json` 里连接失败；测过的这几种都不会直连，别的写法没测。Windows 上还没实测）；`NO_PROXY` 和 `no_proxy` 合起来看。`.api.anthropic.com`、`*.anthropic.com` 这类写法各运行时读法不一（三轮审查对 Claude Code 的读法说法不同），所以两头稳妥：任何读法下都直连的主机（`*` 或主机本身）才发检测；只在某种读法下直连时，不放行也不检测，按「无法确认」暂停（选「暂停读取」时是「未检测到代理」，选「照常读取」时照旧读取）。不把要走代理的主机改成直连去检测。公司托管设置 `env` 里的这几个键（变量名不分大小写）叠在最上面，来源和合并顺序与非必要流量总开关相同（`claude_nonessential::managed_env`）：它盖过用户的设置，也盖过 App 交给 Claude Code 的变量，中转也不例外。claude.ai 后台下发的看不到。系统把 Claude Code 要连的任何一个主机（`system_proxy::CLAUDE_HOSTS`）交给 SOCKS、而 Claude Code 到这个主机不会走能用的 HTTP 代理时（它根本没有 HTTP 代理；别的主机走 HTTP 时它拿到的那个、它自己 `settings.json` 里配的都算，但要是完整的 `http://` / `https://` 地址，`socks…://` 开头的、不带协议头的 `127.0.0.1:7890` 都不算，确认不了那是 HTTP 端口；或者它自己的 `NO_PROXY` 在任何一种读法下可能放掉这个主机，`*`、主机本身、`.anthropic.com` 这类都算），原生版先用本机中转（见下），中转用不上时不启动 Claude Code，也不检测（免得匿名检测绕过用户的 SOCKS 代理；Claude Code 自己的例外只管它自己，不让 App 绕过系统给这个主机的 SOCKS），「没检测到代理时」三种设置下都一样（检测到了代理，只是 Claude Code 跟不上）：卡片保留可用的 Claude 桌面端记录，缺少可用记录时才显示无数据。暂停原因是 `egressUnconfirmed`（「无法确认网络出口，已暂停读取」；原生版里，问题就在代理本身，也就是 `ALL_PROXY` 写的是 SOCKS4 或认不出的 SOCKS 地址，或 SOCKS 代理带账号密码时，改写 `proxyUnsupported`「代理无法照着走，已暂停读取」，和 Mac 一致，`egress_check::beyond_relay`，暂停的范围不变），不显示上次实时读数或 Claude Code 的 `~/.claude.json` 缓存（这种暂停要持续到用户改代理，缓存只会越来越旧），没有重试，下次刷新重新判断（`egress_check::ClaudeRoute::SocksUnusable`，2026-11-25 起；此前这种情况被当成「已走代理」放行，Claude Code 带着账号直连，即差距盘点 G21）。App 自己的 `NO_PROXY` 放掉的主机系统路线就是直连，照直连检测。App 自己环境里有代理变量时不解析系统代理，改看变量本身：`HTTPS_PROXY` / `HTTP_PROXY`（大小写共四个）只要设了一个就按已走代理照常读；四个都没设、只有 `ALL_PROXY=socks…://` 时，Claude Code 会绕过它直连，所以原生版同样先用中转，用不上就不启动、不检测，按 `SocksUnusable` 暂停（vibe-usage-windows#134）。App 环境里的 `ALL_PROXY=http://…` 会改写成 `HTTPS_PROXY` 交给 Claude Code，照常读；只写在 Claude Code 自己设置里的没人替它改写，按直连检测。变量来自 App 的环境还是 Claude Code 自己的 `settings.json` 都算，后者优先，大小写两种写法在 Windows 上是同一个变量。例外列表写明 `CLAUDE_HOSTS` 全部直连时（`*`，或逐个写出主机，可带 `:443`）是用户自己的规则，照直连检测；`.anthropic.com` 这类写法不算写明。Claude 桌面端记录是本机文件，暂停时照样显示。**本机中转**（`crates/backend/src/claude_relay.rs`，对齐 macOS `ClaudeSOCKSRelay`，vibe-usage-windows#134）：判断为 `SocksUnusable`、代理是不带账号密码的 SOCKS5（`ALL_PROXY` 写 `socks5://`、`socks5h://`、`socks://`；系统代理或 PAC 给出的 SOCKS 看不出版本，一律按 SOCKS5 走，和 Codex 一样，实际是 SOCKS4 时握手失败、读取失败；系统给了 SOCKS 时只用系统那个，不看 Claude Code 设置里的 `ALL_PROXY`），又没有别的主机走 HTTP 代理时（`egress_check::relay_routes`），App 在 `127.0.0.1` 的随机端口为这一次读取开一个 HTTP `CONNECT` 中转，把它当 HTTP 代理交给 Claude Code，再按这份环境重新判断一次（`way_out`）：系统或 App 的 `NO_PROXY` 判为直连的主机照直连检测，Claude Code 自己的例外列表点名了 SOCKS 主机的仍暂停。中转只认这次的随机凭据，只放行 `anthropic.com`、`claude.com`、`claude.ai` 及其子域名的 443 端口，主机名原样交给 SOCKS 代理；代码里没有直连这条路，代理连不上、拒绝或中途断开都是读取失败；随这次读取一起关闭。中转起不来，照原样暂停。暂停的产品在下一次刷新时一定重读（不受 60 秒间隔限制），保留旧数时面板标签也亮琥珀点。Claude 的地区不支持、无法确认、未检测到代理这三种暂停，卡片上已有读数时保留这些数字、换上暂停原因（和 macOS 一致：`EgressCheck` 的暂停归为「没读到」，有读数就 `markLiveFailure`），不发请求，下一次刷新照样重查出口；只有上面 SOCKS 跟不上那种不留实时读到的数字，有桌面端记录时显示记录。`CN` / `HK` / `MO` →「网络出口在中国大陆 / 香港 / 澳门，已暂停读取」，没结果、`XX`、`T1` →「无法确认网络出口，已暂停读取」，设置「没检测到代理时」选「暂停读取」→「未检测到代理，已暂停读取」，不发检测；选「照常读取」就照旧直接读；默认「自动判断（推荐）」做上面的检测（`settings.json` 的 `egressMode`：`auto` / `pause` / `allow`，不认识的值按 `auto`）。拉起 CLI 时两个设置总是显式写成 `1` / `0`，用户为终端设的同名环境变量不会盖过设置页。这三种都是暂停不是失败：有本机来源的数（Codex 会话日志、Claude 缓存或桌面端记录）照常显示，来源行写明原因（上面 SOCKS 那种不显示 Claude 缓存）；没有就只显示这一行，没有重试按钮。结果按主机和网卡地址摘要缓存在内存里：支持地区 10 分钟，其他 1 分钟；同一时间只检测一次。Grok 和 Antigravity 由 CLI 检测（`pauseReason`，`quota_cli.rs` 映射成同样的原因），两个设置用环境变量转给它。**真机待测**：`GetAdaptersAddresses` 求网卡摘要、开关 TUN（Wintun）后重新检测、Clash 系统代理 / TUN / 全关三种状态；PAC 对 Anthropic 返回 SOCKS 时装好的 App 的整条链路（vibe-usage-windows#203：原生版已改用 `WinHttpGetProxyForUrlEx`，Windows CI 用真实 WinHTTP 测过，`SOCKS …` 按 SOCKS 交回；WinHTTP 不认 `SOCKS5`、`HTTPS` 写法，只写 `SOCKS5 …; DIRECT` 的 PAC 在 Windows 看来就是直连，所以 App 自己读脚本、把这两种写法改成 `SOCKS` / `PROXY`（后者记为 TLS 代理）再交给 WinHTTP 求值，规则同 CLI，vibe-usage-windows#205）。

## 空态判定（不猜）

无数据时，经典面板的刷新提示为「正在读取订阅配额…」，新版面板显示加载占位。网络暂停和 Cursor 登录提示单独处理。普通空态按 `emptyReason`、`liveFailure` 的顺序取文案。两者都没有时，尚无读取时间则显示「尚未读取」，否则按本机检测结果显示「没读到额度，原因未知」或「未检测到安装」。具体规则见 `native/src/VibeUsage.Display/ClassicQuota.cs` 的 `Status` 和 `QuotaReading.cs` 的 `Resolve`。

| 原因 | 卡片 | 设置 |
|---|---|---|
| `limitReached`（Codex 接口报告已用满） | 经典「额度已用满 · 等待重置」，新版「已用完」 | 已用满 |
| `noWindow` | 没有生效的额度窗口 | 无窗口 |
| `notEntitled`（如 OpenCode Go 无订阅） | 未订阅 <产品名> | 未订阅 |
| `sessionWithoutPlanLimits`（Claude Code 返回 `rate_limits_available:false`：用了令牌（如 Magpie、中转站）、API Key、云厂商，或没登录；令牌优先于已存的 claude.ai 登录，订阅用户也会落到这里；原生版有可用的桌面端记录时显示记录，不出现这个空态） | Claude「Claude Code 未使用订阅登录」，其他产品「当前登录方式不含订阅额度」 | Claude「未用订阅登录」，其他产品「不适用」 |
| `periodEnded` | Grok「账期已结束 · 用一次 Grok 后更新」，AGY「额度已重置 · 下次读取时更新」，其他产品「上个周期已结束」 | 待更新 |
| `noLocalRecord` | Grok「暂无记录 · 用一次 Grok 后更新」，AGY「用过 Antigravity 后显示」，其他产品「本机暂无记录」 | 无记录 |
| 应用本地的 `nonessentialTrafficDisabled` | 组织策略关闭了 Claude Code 非必要流量 · 无法读取 | 已禁止 |

Cursor 另有 CLI 的 `signIn`（`required` / `expired`），卡片显示「需要登录 Cursor」/「Cursor 登录已失效」，设置显示「需登录 / 已失效」，见上文「Cursor 探测约束」。

CLI 的六种空态代码见 `quota_cli.rs`。字段缺失、为 `null` 或代码未知时，桥接层保留 `None`。

CLI 是独立版本的依赖：应用不再内置 CLI 快照，每次都通过 `native/resources/cli-bootstrap.mjs` 运行 npm 上的 `latest`（见 `docs/PARITY.md`「CLI Windows 适配」）。应用 discovery 包含 Windows 安装位置等平台规则，不能把它与 CLI 的跨平台 discovery 当成完全等价。OpenCode Go 的配额由 CLI 读取，凭据也由 CLI 负责：2.x 凭据表的 `opencode-go`、`opencode`（OpenCode 账号登录或服务账号 Key）两项 → 1.x `auth.json` 的 `opencode-go`、`opencode` 两项（2026-11-24 起；此前只读 `opencode-go` 行和 `auth.json` 的 `opencode`，OpenCode 2.4 起的新用户和 1.x 按官方文档登录的用户都会被当成没登录）。CLI 0.13.1 起，没有 Go 订阅的 Key 在 403 时带机器可读的 `emptyReason: notEntitled`，桥接按可选字段解析，卡片显示「未订阅 OpenCode Go」。桥接对 OpenCode Go 单独处理两种登录状态（卡片文案与 macOS 一致）：CLI 报 `missing_credentials` → 无数据 + `credentialsNotFound`，卡片「在 OpenCode 里登录后自动显示」；`expired_credentials`（账号登录过期，CLI 不续期、不发请求）→ 无数据 + `credentialsExpired`，卡片「打开 OpenCode 后自动显示」；`unauthorized`（OpenCode 拒绝了登录）仍是「请在 OpenCode 中重新登录后重试」。其他 CLI 产品也区分缺少凭据和登录失效。Kimi 缺少登录显示「请先登录 Kimi Code」，失效显示「登录已失效，请重新登录」。ZCode 按区域提示配置 BigModel / Z.ai API Key，被拒时显示「API Key 无效，请在设置中更换」。

## 失败原因和来源（不放原文）

2026-11-09 起（一键诊断方案 1a），读取已经得出的失败原因不再只写进看不到的 `log::debug!`，而是作为固定代码带到卡片上。代码与 macOS `ProviderRateLimit.LiveFailure` 共用，文案在 `native/src/VibeUsage.Display/QuotaReading.cs` 的 `FailureText`，与 macOS 卡片一致。只传分类，不传任何原文：Claude Code 的 stderr、启动错误文本、HTTP 响应正文、CLI 的 `message` 都不保留。

- Claude 实时读取的固定原因是「未找到 Claude Code」「启动失败」「读取超时」「没有响应」「没有返回额度」。
- Claude 桌面端记录的四种原因（只有 Windows 有这四种；记录本身 macOS 也读。原先统一显示「桌面额度记录缺失、过期或账号不明确」）：Claude 桌面端记录已过期（最新样本超过 24 小时）/ 装了多份 Claude 桌面端，账号不明确（包后缀不同，或普通安装与 MSIX 包同时有记录；同一个包的新旧目录不算）/ Claude 桌面端记录涉及多个组织，账号不明确（同一份记录里 `org` 不一致；同一账号在个人组织和 Team 组织之间切换也会这样，所以只说组织不同，不断言换过账号）/ Claude 桌面端记录无法解析（读不了、超过 2 MB、格式或版本不符、窗口值非法、时间戳在未来）。
- 接口或凭据失败使用「读取超时」「连接失败」「接口报错 502」（无数字时为「接口报错」）「返回数据无法识别」「未找到登录信息」「登录已失效」。CLI 还能区分读不到登录信息、登录信息已加密、登录续期失败、找不到程序、版本较旧、程序没有返回额度和读不了本机记录。
- CLI 调用本身可能显示「缺少 Node.js」「读取超时」「配额 CLI 出错」「配额 CLI 输出无法识别」「配额 CLI 版本不兼容」「配额 CLI 没有返回结果」。Windows 凭据管理器读取失败沿用「无法读取 Windows 凭据管理器」。CLI 的 `failureReason` 只映射已知代码，`httpStatus` 只用于接口报错。

来源 `source` 的取值：实时读取（Claude Code 探测、Codex 接口、CLI 的 `live`）/ 缓存（原生版的 Codex 额度快照 `codex-rate-limits.json`、`~/.claude.json` 的 `cachedUsageUtilization`、CLI 的 `cache`）/ Claude 桌面端记录 / 本地日志（Codex 会话 JSONL、CLI 的 `local`）。

实时读取成功时来源行留空（例外：确认和 Claude 桌面端不是同一个账号时，悬停写「来源：Claude Code 登录的账号」）。新版面板的浮层怎么写见下一段「旧数字」。CLI 的 `ok` 带 `failureReason` 时保留额度条，经典显示「来源：缓存 / 本地日志 · <原因>」。旧 CLI 从缓存作答而没有具体代码时显示「实时读取失败」。可重试的失败卡显示具体原因或「暂时读不到额度」，下方说明尝试的来源（实时读取、本地日志或缓存）。数字来自 Claude 桌面端记录时，经典面板写「Claude 桌面额度记录 · 非本机独占用量」（记录超过 15 分钟时是「Claude 桌面历史额度 · 非实时 · 非本机独占用量」）；原生版里它顶替没读到的实时额度时写「来源：Claude 桌面端记录 · 读取超时」这类，「记录时间」照旧。

**旧数字（新版面板，维护者 2026-12-31 看 Mac 效果图后批准，「用灰色吧」）。** 显示的不是这次读到的数字时，新版的浮层写明多久前，措辞和 Mac `QuotaStatusText.sourceNote` 相同（`QuotaReading.PopoverSourceNote`，时间用页脚「上次同步」那套相对时间）：

- 我们自己以前读到的（缓存、上次实时读取）：「2 小时前读取 · 没有返回额度」。
- 其他来源保留名字，后面加时间：「来源：Claude 桌面端记录 · 12 分钟前」「来源：本地日志 · 3 小时前 · 读取超时」。新版因此不再另写一行「记录时间」。
- 不知道时间：照旧写「来源：缓存」「来源：上次实时读取 · 读取超时」这类。读取暂停的原因已经写在浮层第一行，这里不重复。这次读成功的不写。
- 另一个 Claude 账号的旧数：「来源：Claude Code 登录的账号 · 2 小时前读取 · 读取超时」。

上次没读成、留着的数字又满 30 分钟时，行图标上加灰色「!」（和其他旧读数同一个角标，朗读「显示上次读取的额度」）。淡黄「!」仍只表示用得偏快，并且优先；暂停照旧是灰色暂停符号。数字不变淡。收起在「其余 N 个」里的按同样的次序选角标，浮层上方写这家的名字和多久前；这家同时用得偏快时，预警在前、多久前在后。经典面板不变。

Claude 实时读取失败时（2026-12-08 起，照 macOS `RateLimitCoordinator` 的 `isNewerSnapshot` 和 `markLiveFailure`）：卡片上已有读数时，`~/.claude.json` 缓存只有数据时间（没有就用读取时间）严格晚于它才替换；否则保留现有的数字、来源和套餐，只换上这次的原因，经典的来源行写「来源：上次实时读取 · 读取超时」这类，新版写多久前读取。没有缓存时同样保留现有读数，不再变成失败卡。保留的读数不重新解析，但其中过了重置时间的窗口照实时读取的规则去掉窗口时长，经典不会画满格时间条（macOS 在 [vibe-usage-app#297](https://github.com/vibe-cafe/vibe-usage-app/pull/297) 做了同样的处理）。卡片上没有读数（失败卡、还没读过）时照旧：有缓存显示缓存，没有就是失败卡。以前不论新旧都换成缓存，一分钟前读到的 70% 可能因为一次超时被换成 6 小时前缓存里的 40%。
  - 换了账号不保留：`~/.claude.json` 里当前登录的账号已知、卡片上读数的账号也已知、两者不同（用户在 Claude Code 里换了账号），就丢掉这份确认属于旧账号的读数，不显示它的数字和套餐。之后这次读到的缓存只要没被认出是别的账号就用，不论新旧：缓存或登录信息缺 `accountUuid`、账号核对不了的缓存也会用；没有可用的缓存才是失败卡。任一边账号不知道时照常保留现有读数。macOS 在 [vibe-usage-app#294](https://github.com/vibe-cafe/vibe-usage-app/pull/294) 做了同样的拦截，两端一致。
  - Claude 桌面端记录也参加比较（vibe-usage-windows#224）：按上面的规则选出的 Claude Code 的数，和可用的桌面端记录，取数据时间更新的那份；macOS 先用 `~/.claude.json` 缓存，没有才用记录。确认两边不是同一个组织时不互相替换，桌面端记录只在没有 Claude Code 的数时用。SOCKS 跟不上的暂停不留 Claude Code 的数，只看桌面端记录。都没有时是失败卡，写实时读取的原因，不写记录不能用的原因。
  - macOS 每次刷新前还会先用 `~/.claude.json` 缓存预涂卡片，Windows 不预涂这份缓存（只用桌面端记录给还没有数字的卡片垫底），所以命名模型行（Fable 等）有几处不同：同账号缓存带 `limits` 时，macOS 用缓存的命名模型行替换当前的；同账号缓存没有 `limits` 时，macOS 改用上次实时读到且未重置的行；没有缓存、缓存属于别的账号或账号核对不了时，macOS 清空命名模型行，例外是两边账号都不知道、来源都是缓存且数据时间相同（同一份缓存再读一次）时，macOS 采用这次缓存的命名模型行。Windows 在卡片原有读数胜出（缓存不比它新）的这些情况下都保留当前读数自带的命名模型行；缓存更新而替换卡片时，命名模型行随缓存一起换。

`proxyUnsupported` 显示「代理无法照着走，已暂停读取」，原生版新面板悬停时下面多一行恢复办法「改用 http:// 开头的代理地址（HTTP 端口或混合端口）」。`proxyUnresolved`（原生版，vibe-usage-windows#210）显示「系统代理没响应，已暂停读取」：系统代理是 PAC 但算不出线路（多半是代理软件没开），或者填的代理地址读不懂（vibe-usage-windows#206；Claude 遇到 `ALL_PROXY` 里读不懂的 SOCKS 地址时是 `proxyUnsupported`），这次读取的请求只能连到关着的本机端口；Claude Code 自己的设置会让它绕开这个端口直连，或者它要用的代理地址读不懂时，不启动它，也不查出口。原生版新面板悬停时下面多一行「检查代理软件有没有打开、代理地址有没有写对」。只按这次请求或子进程实际拿到的线路判断，不另算一次；代理设置读得到、只是连不上时仍是原来的失败原因（例外：Claude 经本机中转读、SOCKS 代理一直连不上、Claude Code 又没答出额度时也写这一句，中转自己知道是代理没开；Claude Code 用它自己存的近期快照答了，就照常显示），凭据、程序、接口状态码这类原因也不变。经 CLI 读的产品，它要连的主机全都没有线路才这样写。这五种暂停均无重试按钮。有本地额度条时仍显示来源与暂停原因，标签亮橙点，设置列显示「已暂停」。新增的显示原因沿用该结果原有的刷新间隔。

## 设置页状态列

面板和设置共用原生应用状态。后端 `rate-limits-updated` 事件带上全部已启用订阅的快照和本轮范围。开始和进度事件的 `providers` 列出尚未完成的产品，结束事件列出本轮实际读取的产品。`get_cached_rate_limits` 只读内存缓存。详见[宿主契约](../native/contract/README.md)。

`native/src/VibeUsage.App/Settings/SettingsRules.cs` 的 `QuotaStatus` 优先显示已启用、刷新已结束的订阅告警。启动后还没读过的不算告警。没有更优先的告警时，即使卡片关闭，ZCode 当前区域缺少 Key 也显示「需 Key」，Cursor 单独登录失效也显示「已失效」。其他已接入产品显示「已检测 / 未检测到」。

## 缓存和失败处理

ZCode 区域或 Key 改变后立即清除该产品内存快照、通知外壳，并递增请求代次，随后只重读 ZCode。旧代次的请求即使后来成功，也不能写回缓存。修改凭据和取得请求上下文采用相同的 settings → cache 加锁顺序。通用设置入口改变区域时也会使缓存失效。

CLI 产品由 CLI 管理持久缓存。`rate_limits.rs` 的 `after_call_failure` 在暂停且当前快照成功时保留数字并标明原因，其他调用失败使用本次失败快照。常规缓存间隔八家都是 60 秒。外部工具切换账号需等下次实际读取才能感知。

ZCode 的 Credential Manager 读取失败只影响 ZCode，其他产品仍可请求。CLI 响应必须完整对应请求集合；缺项、重复、意外产品、未知协议版本均不能作为成功响应缓存。UI 丢弃已被新设置或新刷新取代的异步返回值。

## Windows 新构建必须复测

1. 在两种区域都已配置的测试环境中，先读到 BigModel 配额，再切到 Z.ai 并模拟请求失败；不得显示 BigModel 数据。同一区域替换、删除 Key 也需复测。
2. 在旧请求尚未结束时切换区域/Key，确认旧数字立刻消失、旧返回不覆盖新上下文，设置页不等 AGY 读完；同时验证设置窗与托盘面板的显示一致性。
3. 模拟 ZCode 凭据库读取失败，确认另一个已选产品仍能返回；验证失败后不会继续把过期配额显示为成功。
4. 使用启动器解析的 CLI 验证 Kimi/ZCode/Grok/OpenCode Go 的正常、无数据和失败状态，以及旧设置迁移、首次推荐、空选择和「选择第三项后仍保留前两项」；OpenCode Go 另需用没有 Go 订阅的 Key 复测 403 对应的未订阅空态。Antigravity / AGY 另需复测：agy 只装在默认位置 `%LOCALAPPDATA%\agy\bin`、不在 App 的 PATH 上时仍能读到 5h / 7d；agy 和桌面端都没装时显示「请安装 agy 或 Antigravity」，登录被拒时显示「请在 Antigravity 中登录」。2026-11-24 起另需复测：只装桌面端、桌面端开着时能读（第二步）；桌面端关着时能读（第三步，确认 `resources\app\package.json` 或 `resources\app.asar` 存在，否则这一步不会启动）；agy 登录失效时不弹浏览器；2026-12-31 起另需复测：没用过 Antigravity 时，关掉面板满 1 分钟再打开也会重读（`~\.vibe-usage\antigravity-quota.json` 里 `reading` 的 `readAt` 变新），面板一直开着 5 分钟则不变；agy 登录后第一次读取就有数（要用带 vibe-cafe/vibe-usage#332 的 CLI）。
5. Cursor：登录了 Cursor（明文凭据）时能读到当前账期额度，悬停能看到 Cursor 模型 / 第三方模型；退出 Cursor 登录后卡片显示「请先登录 Cursor」、不显示旧额度；换账号后不显示前一个账号的数；凭据已加密（`cursor-safe-storage:`）时显示「登录信息已加密，暂时读不了」、没有重试按钮（要用带 vibe-cafe/vibe-usage#205、#207 的 CLI）；系统代理开着时请求走代理。2026-11-26 起另需复测单独登录（CLI 0.15.10 起支持，真实账号由维护者当次同意）：见 `docs/WINDOWS_ACCEPTANCE.md`「Cursor 单独登录」。
6. 开机自启后先不开面板，过一会儿看防火墙或代理日志：没有发往厂商的请求，设置的「订阅配额」不把没读过的产品标成告警。第一次打开面板时卡片是读取中，随后出数；1 分钟内再打开不重读，点「刷新额度」立即读。开着 AGY 和另一家经 CLI 读的产品时，另一家先出数、先停转圈，AGY 随后。关掉「显示订阅配额」后打开面板、点「更新数据」，日志里没有发往厂商的请求，设置的状态列没有旧告警。
7. 重跑生命周期准入测试：关闭准入前子进程可运行，关闭后确有 Job 限额拒绝；继续验证取消、退出、无关 Node 存活、忙时立即卸载和升级。

本地 Rust 测试覆盖缓存失效、旧请求回写、请求/响应集合校验及凭据错误隔离；Mac 的通过不替代以上 Windows 实测。账户条件不满足记为 BLOCKED；ZCode Key 由用户在 GUI 输入。
