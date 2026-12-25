# Vibe Usage

Windows 应用，自动追踪 AI 编程工具的 Token 用量和费用。App 常驻系统托盘，默认同步的数据可在 [vibefriends.com/usage](https://vibefriends.com/usage) 查看。0.8.0 起是 WinUI 3 原生版，此前的 Tauri 版已冻结。

## 下载

从 [Releases](https://github.com/vibe-cafe/vibe-usage-windows/releases/latest) 下载 `VibeUsage-x.y.z-Windows-Setup.exe` 并运行（per-user 安装，无需管理员权限，安装时不联网）。从旧版升级是原地覆盖，设置、登录和开机自启都保留。

**首次安装如果看到「Windows 已保护你的电脑」，点「更多信息」→「仍要运行」。** 这是因为安装包目前没有 Windows 认可的签名，会显示「未知发布者」。换成 Windows 信任的签名之前，从网页下载后第一次运行安装包时都会出现这个提示。

## 配置

本机订阅配额无需 Vibe Usage 账号即可使用。若还需要跨设备 Token/费用统计：

1. 打开 Vibe Usage，在订阅配额下方点击「登录并链接数据」（也可以在「设置 → 数据同步」里点「链接」）
2. 浏览器自动打开所用服务器提供的审批页（正式版默认使用 `https://vibefriends.com`），登录后确认验证码与 App 一致
3. 点击「确认链接」 — app 自动拿到 Key 并开始同步

配置与 CLI 共享 `%USERPROFILE%\.vibe-usage\config.json`，可与 `npx @vibe-cafe/vibe-usage` 共存。App 读取旧生产地址时在内存中映射到新站，配置文件由 CLI 同步时迁移。自定义服务器同样用于设备绑定、面板用量，以及「网页版」（经典面板叫「详情」）的 `/usage` 和「排行榜」的 `/rank`。

## 功能

- 系统托盘常驻，点击托盘图标打开用量面板，右键菜单可以打开面板、立即同步、进设置和退出
- 后台每 30 分钟自动同步数据，也可手动「更新数据」（同步用量，并刷新全部已开启的订阅配额）
- **近期消耗**：费用、Token、缓存、活跃四个数字，点哪个，下面的曲线就画哪个，费用和 Token 再点可切换单位；展开「详情」看 AI 工时、模型分布、Token 构成、终端分布和工具分布
- **订阅配额监控**：自动检测 Codex、Claude Code、Kimi Code、ZCode、Grok、Cursor、OpenCode Go 与 Antigravity / AGY，在「设置 → 订阅配额」里逐个开关、拖动排序。面板上每家一行，按设置里的顺序排；5 家起露出前 3 家，其余收进「其余 N 个」。指着一行可看套餐、每个额度的用量和重置时间；点一行，近期消耗只算这一家，再点取消（只开启一家时点了不筛）。额度可以显示已用或剩余。Antigravity / AGY 通过你已登录的官方 agy 或 Antigravity 桌面端读取 5 小时与每周额度。Cursor 由 CLI 读取当前账期额度（悬停可看 Cursor 模型与第三方模型各占多少）：新版 Cursor 加密了本机登录时，在设置里「登录」一次 Cursor 即可，没加密的照旧复用 Cursor 自己的登录
- 两种面板样式：在「设置 → 外观」切换新版和经典。全新安装默认新版，从 Tauri 版升级默认经典。外观可选浅色、深色或跟随系统
- 未读到数据时不猜：只有数据源明确报告配额用尽才显示「已用完」，其余情况按来源写明原因，例如「没有生效的额度窗口」「未检测到安装」「没读到额度，原因未知」
- Codex / Claude 使用只读原生适配；Kimi Code 使用官方 CLI 登录；Grok 由 CLI 运行官方 `grok` 命令行、用它自己的登录查一次当前账期（只查账单，不开对话、不耗额度；没检测到代理时先做出口检测），查不到时读官方 CLI 的结构化配额日志；ZCode 使用用户明确提供的 BigModel（国内）或 Z.ai（海外）Coding Plan Key
- ZCode Key 只保存在当前 Windows 用户的 Credential Manager 中，不写入设置文件、不回显，也不会跨区域试发
- 支持今天 / 24H / 7D / 30D / 90D / 自定义日期（默认 24H），以及终端 / 工具 / 模型筛选，经典面板另有项目筛选
- 鼠标悬停托盘图标可查看面板当前周期的费用和 Token 数，两项在「设置 → 通用」分别开关，默认只显示费用
- 内置 Node 运行时与 CLI 启动器，开箱即用，无需安装 Node.js；CLI 本体在调用时从 npm 解析 `@vibe-cafe/vibe-usage@latest` 并按版本缓存
- 可在「设置 → 数据目录」为 Codex、Grok、Antigravity / AGY 添加多个 Multica 或其他隔离运行时目录；各工具默认目录仍会继续扫描
- **用量来源**：「设置 → 用量来源」列出能统计的全部工具，标明这台电脑上检测到了哪些
- **反馈问题**：「设置 → 用量来源 → 反馈问题」用浏览器打开 GitHub 新建 Issue 的页面，并预先填好内容：App、系统、运行环境和 CLI 的版本，检测到的和最近同步过的来源，最近的同步结果，以及各来源的状态码和次数。不含路径、用户名、电脑名、账号、Key 和项目名。点按钮时才整理，App 自己不联网；填好的内容随网页地址发给 GitHub，由你补充后自己提交，提交后是公开的
- 订阅配额读取对齐 macOS：Codex 优先读取实时官方用量、离线回退会话日志；Claude 使用无工具、无提示、无会话持久化的只读探测，不修改 Claude 状态栏配置
- 每次调用先查 npm `latest`，上游修复就能在两次应用发版之间到达用户。固定 CLI 版本会静默落后，Windows 版 0.5.12 就曾因此随包发出了只认 DSH V0 的解析器。
- 需要下载时，启动器先确认源元数据含有 SHA-512 摘要，校验安装包后再解压到暂存目录，用原子改名完成安装。缺少摘要、校验失败或解析、下载、安装出错时，改跑版本号最高的可用完整缓存。没有可用缓存时才报告启动失败。每次安装成功后保留刚安装的版本和其余最新的两个完整版本，其他启动器仍在使用的版本会额外保留。
- 外测包可导出严格脱敏的配额诊断；正式 tag Release 不编译诊断实现，设置入口也不会显示
- 支持开机自启动、单实例、应用内检查更新；「设置 → 关于」可选稳定版或预览版通道，也可关掉自动检查

构建冻结的 Tauri 版需要 pnpm 10.8 或更新的 10.x。仓库 `.pnpmfile.cjs` 在 Windows 将 virtual store 放到 `%LOCALAPPDATA%/vbu-pnpm-vstore/<checkout-path-hash>`；按规范化 checkout 路径隔离，而不是只按版本号隔离。其他平台保留 pnpm 默认目录。用户显式 `virtual-store-dir` 配置优先；不要让独立 checkout 显式共用同一目录。修改 hook 后应同步更新锁文件中的 pnpmfileChecksum，保留原锁定依赖。

Tauri 版的 Release 构建入口在编译阶段重映射用户目录、Cargo/Rustup 自定义目录和源码路径，并恢复调用者的 Rust flags。必须扫描安装后的程序确认无私有构建路径，不能只扫描压缩安装器。额外回归：`node --test scripts/test-pnpm-store.cjs`、`powershell -NoProfile -File scripts/test-windows-rust-paths.ps1`（也用 PowerShell 7 执行）。

Windows 开发时通过 `scripts/cargo-windows.ps1` 执行 Cargo 子命令；原生 `cargo test` 不会自动调用本项目脚本，在长路径下仍可能触发 MSVC LNK1104。

长路径源码目录构建时，这个脚本和 Tauri 版的构建脚本自动把 Cargo 输出放到 `%LOCALAPPDATA%\vbu-t\<工作区哈希>`；源码和 Vite 工作目录保持原路径。显式设置的 `CARGO_TARGET_DIR` 优先，安装包和签名验证都使用实际输出目录。Windows 修复基线及尚未完成的验收见 [任务单](docs/WINDOWS_ACCEPTANCE.md)。

## 系统要求

- Windows 10 1809（build 17763）或更高版本 / Windows 11，x64。更低的版本、32 位系统和 Windows 10 on Arm 会被安装包拒绝
- 无其他前置依赖（.NET、Windows App SDK、CLI 启动器与 Node 22 运行时随应用捆绑，不需要 WebView2）

## 从源码构建

在 Windows 上编译，需要 MSVC 和 Windows SDK、.NET 10 SDK、Rust 1.88、Node 22，打安装包另需 NSIS：

```powershell
git clone https://github.com/vibe-cafe/vibe-usage-windows.git
cd vibe-usage-windows

cargo build --locked --release -p vibe-ffi      # Rust 后端 vibe_ffi.dll
node scripts/fetch-node.mjs                     # 随包的 node.exe
dotnet publish native/src/VibeUsage.App/VibeUsage.App.csproj -c Release -r win-x64 -p:Platform=x64 -o out/app
node native/installer/build.mjs --app out/app --out out/setup.exe --kind release
```

外测包使用独立的 “Vibe Usage Test” 应用身份，不会覆盖已安装的正式版：编译 `vibe-ffi` 时加 `--features external-test-diagnostics`，发布时加 `-p:NativeBuildKind=external-test`，打包时用 `--kind external-test`。[Native installer](.github/workflows/native-installer.yml) 工作流的附件里也有打好的外测包。

外测包不检查更新，「设置 → 关于」的版本号后面标「外测」，后端也拒绝检查和安装更新命令。要测正式版的升级，用发布流水线手动运行时选的「候选包」（native-candidate），见 [Windows 一键更新](docs/WINDOWS_UPDATE.md)。外测身份不等于账户数据全部隔离：外测版和正式版共用 `~\.vibe-usage` 里的账号配置和同步状态，以及凭据管理器里的 Cursor 登录和 ZCode Key，测试前请保留现有状态。完整任务单见 [Windows 原生验收](docs/WINDOWS_ACCEPTANCE.md)。

开发调试时给主程序加 `--fake-backend`，用内存假数据画面板，不联网、不读写凭据和用户数据。启动前先完全退出正在运行的同一版本（正式版或外测版），否则单实例只会叫出已开着的那个面板，看到的是真账号的数据。构建布局、启动参数和安装包的细节见 [native/README.md](native/README.md)。

冻结的 Tauri 版只处理影响用户数据或安全的严重问题，并留作回退包。它的构建入口：

```powershell
# 首次：安装工具链 (Node 22 / Rust 1.88 / VS Build Tools)
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/setup-windows-build-env.ps1

pnpm install
pnpm run release:windows       # 产出 VibeUsage-<version>-Windows-Setup.exe + latest.json
pnpm run release:windows:test  # 产出带脱敏诊断的本地外测安装包，不生成发布清单
pnpm tauri dev                 # 开发调试
```

双击 `BUILD-WINDOWS-EXTERNAL-TEST.cmd` 会安装工具链并打出 Tauri 外测包。Tauri 版的代码签名构建可通过环境变量提供证书：

- `WINDOWS_CODESIGN_PFX_BASE64` + `WINDOWS_CODESIGN_PFX_PASSWORD`：Base64 编码的 PFX 证书及密码
- `WINDOWS_CODESIGN_CERT_THUMBPRINT`：已安装到证书库的代码签名证书 thumbprint
- `WINDOWS_CODESIGN_TIMESTAMP_URL`：可选，默认 `http://timestamp.digicert.com`

## 测试

```bash
dotnet test native/tests/VibeUsage.Display.Tests -c Release   # 面板展示规则（与 Swift 用例同名）
dotnet test native/tests/VibeUsage.App.Tests -c Release       # 外壳的纯逻辑（打开和收起、定位、筛选、设置等）
dotnet test native/tests/VibeUsage.Backend.Tests -c Release   # 后端的 C# 封装和接口契约
powershell -NoProfile -File scripts/cargo-windows.ps1 test --workspace   # Rust 单测，原生和 Tauri 两套（配置迁移、产品发现/选择、配额桥、凭据边界等）
pnpm test                # Tauri 前端单测（formatters/aggregate/modelFamilies，与 Swift 实现对拍）
powershell -NoProfile -File scripts/cargo-windows.ps1 test --workspace --features external-test-diagnostics # 外测更新隔离
node --test tests/run-codex-usage-record.mjs   # Codex 用量记录（依赖下面的 CLI 解析）
```

涉及 CLI 行为的用例（`cliQuotaContract` / `cliConfigState` / `extraRoots` / `opencodeRoots` / `dshCompat` / `kimiQuota` / `uploadIdentity` / `codexUsageRecord`）不再对内置快照断言：`tests/cliUnderTest.mjs` 会调用发布用的启动器解析一次 npm `latest`，把这些断言指向用户真正会运行的那份 CLI（结果缓存在 `.cli-under-test/`，首次之后的运行只花一次元数据请求）。需要临时改用本地 CLI checkout 时设 `VIBE_USAGE_CLI_DIR`。

新版面板的“活跃时长”取服务端去重后的结果。经典面板按会话累加 `activeSeconds`，并行会话会重复计时，Codex 单轮内也没有空闲截断；它不是人的实际使用时长。

## 架构

```
WinUI 3 外壳 (C#, .NET 10)      native/src/VibeUsage.App，不写联网代码
  ├─ Shell / Panel / Settings   托盘图标、贴着托盘的面板（新版和经典）、设置窗口
  ├─ VibeUsage.Display          展示规则：额度行、周期、筛选、曲线和分布的计算
  └─ VibeUsage.Backend          后端的 C# 封装
       └─ C ABI（native/contract）
vibe_ffi.dll (Rust)             crates/ffi、crates/backend、crates/core
  ├─ api_client          GET /api/usage、/api/usage/activity、设备链接 code/poll
  ├─ sync_engine         spawn node <CLI 启动器> sync（120s 超时、CREATE_NO_WINDOW）
  ├─ scheduler           30 分钟同步，另有 24h 更新检查
  ├─ rate_limits         Codex / Claude 原生读取，其余产品经 CLI（quota_cli）
  ├─ quota_product       只读本地发现 + 产品选择策略
  ├─ zcode_credentials、cursor_login   Windows Credential Manager 安全存储
  ├─ statusline_hook     仅安全退休旧版本能够证明归属的 Claude hook
  └─ updater             latest.json / preview.json + SHA-256 校验 + NSIS 被动模式覆盖升级（/P /UPDATE /R）
随包资源
  ├─ cli-bootstrap.mjs   CLI 启动器：解析并缓存 npm latest，再用内置 Node 运行
  └─ node\node.exe       22 LTS（scripts/fetch-node.mjs, 构建时下载）
```

`src-tauri/` 和 `src/` 是冻结的 Tauri 版（React + WebView2），和原生版共用 `crates/core` 与 CLI 启动器。

App 会发出哪些请求见 [PRIVACY.md](PRIVACY.md)，联网行为的最高原则、承诺边界和现有缺口见 [docs/NETWORK_PRIVACY.md](docs/NETWORK_PRIVACY.md)。

## 相关项目

- [vibe-usage-app](https://github.com/vibe-cafe/vibe-usage-app) — macOS 版（本项目的功能与视觉基准）
- [@vibe-cafe/vibe-usage](https://github.com/vibe-cafe/vibe-usage) — 命令行同步工具
- [vibefriends.com/usage](https://vibefriends.com/usage) — Web 仪表盘

## Code signing policy

安装包目前不做代码签名。0.7.10 及更早的版本用过自签名证书（`CN=VibeCafé`），Windows 同样不认，效果和不签名一样。所以从网页下载后第一次运行安装包时，会显示「Windows 已保护你的电脑」和「未知发布者」，点「更多信息」→「仍要运行」即可。暂时没有换成受信任证书的计划。

- **安装包从哪来**：由本仓库源码经 [Release 工作流](.github/workflows/release.yml) 在 GitHub 托管的构建机上编译，并上传到 Release 页面。
- **App 内更新**：App 从最新 Release 读取 `latest.json`（预览版通道读 `preview.json`），下载新安装包后先核对其中的 SHA-256，一致才启动安装。
- **运行时下载的组件**：App 运行时从 npm 下载的命令行组件 [`@vibe-cafe/vibe-usage`](https://github.com/vibe-cafe/vibe-usage) 不在安装包里，也不在签名范围内。它是同一团队维护的 MIT 开源项目；启动器下载后，先按 npm 公布的 sha512 校验，再运行。
- **隐私政策**：[PRIVACY.md](PRIVACY.md)

## License

[MIT](LICENSE)

## 自动刷新与跨设备统计

- 不论面板开没开，本机日志都每 30 分钟同步一次。启动、打开面板、切换周期和同步成功后读取当前周期的用量，打开面板可复用最近 60 秒的结果；已开启的订阅配额按各产品的缓存间隔读取。面板一直开着不会每分钟重读。
- 费用默认汇总当前账号、时间范围内的全部终端。终端/工具/模型筛选（经典面板另有项目）仍然有效，筛选生效时可以一键清除。比较 Mac 与 Windows 时，应使用相同账号、时间范围、时区和筛选。
- Windows 的 Claude 桌面发现同时支持普通 Roaming、打包应用的 LocalCache 目录，以及打包应用 2026-11 更新后使用的 `%LOCALAPPDATA%\Claude-Data\claude_<包后缀>`；同一个包的新旧目录算一份安装。安装目录类型不代表软件下载渠道。
- 设置「关于」里的「复制诊断信息」只在点击时生成一份最小本机摘要（固定字段和错误码，不含路径、Key、对话内容和任何原文），由用户自己复制发送；App 在本机保留最近 10 次同步摘要。详见 [docs/DIAGNOSTICS.md](docs/DIAGNOSTICS.md)。
- Claude 桌面额度仅只读解析已有的 `plan-usage-history.json` v2，不访问桌面凭据或改动 Claude。多安装或多组织记录不猜测账号；记录超过 15 分钟标为历史非实时，超过 24 小时不显示百分比。它是账户额度观察值，不能转换为本机 Token、费用或实时余额。记录更新速度由 Claude 决定。

- Codex 同时识别持久化 `token_usage_record` 与旧 `token_count`：缺少旧事件时仍采集请求用量，两种事件同时存在时不重复计数。解析缓存版本升级后会自动重扫已有日志，无需修改原始日志或手动清空上传记录。
