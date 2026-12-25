# Windows follow-up acceptance — exit cleanup and build environment

Mac handles integration; Windows verifies native behavior. Both repositories use
`fix/windows-acceptance`. Clone the supplied Git bundles and verify all hashes
and both actual HEADs against MANIFEST.json before testing. The Windows bundle
is a source snapshot; `sourceCommit` is the original Mac development commit.
Diagnostics must record the actual cloned snapshot HEAD.

## Native update channels (0.8.0 candidate)

Use synthetic profiles and a local release service for this checklist. Record the installed version, channel, request paths, counts and both windows' install actions.

1. Start fresh and with 0.7.11 settings. Expect stable and automatic checks enabled. With each channel selected, startup, the next 24-hour tick and a manual check each fetch one manifest. Opening About or the panel and switching channels add zero checks. Disable automatic checks, switch channels, restart and advance the clock. Only a manual check may issue a request.
2. Offer stable 0.8.0 and preview 0.8.2 to a 0.8.0 client. Switch back with a preview offer visible and a second check delayed. Both install actions disappear and stay absent after that response. With 0.8.2 installed, stable 0.8.0 offers nothing. Publish 0.8.4 to both fixtures and verify both clients can update.
3. Return 404 on preview, retry after restoring it, then test stable 404. During download the channel is locked. A missing or wrong SHA-256 prevents installer launch. After failure retry or switch. External-test builds expose neither preference and send zero manifest and installer requests.
4. With a recording proxy and a local redirect to a second host, verify each manifest and installer hop under manual proxy, explicit PAC (proxy and direct), proxy environment variables, bypass, live changes and proxy failure. Check destinations, counts, absence of account headers and cookies, and firewall logs. Recheck with a real Windows proxy and TUN.
5. Rehearse native → Tauri rollback → native recovery. Choose preview and disable automatic checks before rollback, save another setting in Tauri, and confirm both original choices after recovery. Verify installer digest, relaunch, sign-in and autostart on the installation VM.

## Accepted evidence and preserved failures

The complete 0.5.13 return was received and all **64 checksum targets** verified,
including the installer and 12 cropped screenshots. CLI `5387113efc20` / Windows
snapshot `14c7ccb5bf29` / development `458feb52202b` was tested on Windows:

- CLI and actual vendored CLI: 377 total / 367 pass / 0 fail / 10 explained skips.
  All eight originally failing cases executed successfully, including ACLs.
- Both real 168-character-source release builds passed: automatic short Cargo
  target and explicit target override. Source/Vite cwd remained unchanged.
- Installed 0.5.13 / windows-acceptance-1789260418 identity and Codex/Kimi positive
  quotas match diagnostics/screenshots. GUI, installation and final restoration
  evidence has now been reviewed on Mac. This is evidence review, not a second
  Windows execution. Dropdown screenshots alone do not establish numerical
  correctness of every filter/date combination.
- Preserve raw Cargo LNK1104/101, initial PSModulePath ACL failures and initial
  missing-pnpm failure. Preserve the first uninstall's leftover node.exe/empty
  CLI directories; two later clean uninstalls do not erase it.
- The much older CLI 4ab7b98 result (359 pass / 8 fail / 10 skip) remains a failed
  historical baseline. Do not rewrite it using later passes.

## New revision

App **0.5.12**, CLI **0.11.0**, unpublished. This revision has not yet run on
Windows. Read package.json for the app version. That revision predates the
current CLI model: the app no longer carries a pinned snapshot — it resolves
`@vibe-cafe/vibe-usage@latest` at run time through
`src-tauri/resources/cli-bootstrap.mjs`.

- LONGPATH-CARGO-01: `scripts/cargo-windows.ps1` applies the same stable short
  target policy to development Cargo commands, forwards arguments and exit
  codes, preserves explicit targets and restores the caller environment.
  Cargo has no dynamic pre-command hook: an unconfigured bare `cargo test`
  still has the native Windows long-path limitation. This is documented and
  mitigated through the supported entry, not claimed to be fixed in Cargo.
- UNINSTALL-RACE-01: managed CLI/probe children start suspended, are assigned
  to an unnamed Windows Job Object, then resume. Descendants cannot escape
  before assignment. App quit closes the spawn gate, terminates only its owned
  jobs and waits up to 5 seconds for them to empty. Job handles also kill their
  members when the app is forcibly terminated. Browser and updater launchers
  are outside this scope. Scope drop cancels descendants on timeout as well.
  NSIS retries only the packaged node.exe for 3 seconds, then uses /REBOOTOK;
  it removes only known empty CLI directories, never shared config/credentials.
  Deferred deletion reports exit 3010 (reboot required); do not reinstall into
  that directory before the pending deletion is completed.
  This fixes a source-level cleanup gap consistent with the report; the first
  failure's exact root cause is not proven by the available logs.
- PSMODULEPATH-01: the ACL test child chooses its own Windows PowerShell inbox
  modules, so a PS7 host's module paths do not load incompatible Security DLLs.
  Do not manually clean PSModulePath for the new test; exercise the bad host.
- TOOL-PATH-01: a pnpm run child recovers existing pnpm shims from npm_execpath
  and keeps npm_node_execpath's Node first on PATH. No auto-download of pnpm or
  npm latest is added. If no usable installation exists, fail with instructions.
- CLI-VERSION-01: `--version` and `-v` print the version from the shipped
  package.json and exit successfully without reading config or starting sync.
- PNPM-LONGPATH-01: `.pnpmfile.cjs` uses a short Windows virtual store keyed by
  the canonical checkout path (pnpm >=10.8, <11). Explicit virtual-store overrides
  are authoritative; other platforms keep pnpm defaults. Regress A install/build,
  B production install, A build again, concurrent builds and explicit overrides.
- RELEASE-PRIVACY-01: the supported Tauri build wrapper remaps source/home paths
  for rustc, including dependencies, and restores plain/encoded flags on failure.
  Scan installed EXE payloads, not only compressed setup files; preserve failures.
- QUOTA-SELECTOR-01: display discovery separately from a matching quota result;
  never equate an unread product with no-data, or use another provider's snapshot.
- QUOTA-PRESENTATION-01: every enabled product always renders its own card, in
  selection order, in one horizontally scrolling row; the section never folds
  into a generic line, and a third selection never evicts the first. Empty copy
  is graded by source and never guesses: refresh in flight, the live Codex
  endpoint's own `allowed:false` / `limit_reached:true` verdict, the same
  endpoint answering without a window, local detection with nothing read yet,
  and no local install/login. Verify on Windows that a product whose source
  cannot tell "used up" apart from "nothing here" never shows 「已用满」, and that
  four or more enabled products scroll instead of shrinking below 240px.
- PARITY-UI-01: official provider artwork (six products, transparent container
  marks) instead of the previous mismatched replacements, and the settings order
  数据同步 → 订阅配额 → 常规 → 数据目录（高级）→ 测试诊断 → 关于 → 危险操作 with the
  set-once directory controls collapsed and ZCode's key form inside its own
  row. Capture cropped screenshots of the panel and the settings window on
  Windows; browser rendering on macOS is not native evidence.

## Commands and evidence

Use Windows x64, Node 22 (node:sqlite), pnpm >=10.8 <11, Rust 1.88 and MSVC/SDK. Keep the
same deliberately long clone location, with CLI in sibling `vibe-usage`.
Do not import old target/dist/node_modules. Do not re-vendor npm latest.

In the CLI checkout (with the original PS7 host module-path contamination):

```powershell
node --test
```

In the Windows checkout, save every command's full output and native exit code:

```powershell
node scripts/check-version.mjs
powershell -NoProfile -File scripts/test-windows-build-paths.ps1
# Also run with pwsh if already installed:
pwsh -NoProfile -File scripts/test-windows-build-paths.ps1
pnpm install --frozen-lockfile
pnpm test
pnpm build
node scripts/fetch-node.mjs
powershell -NoProfile -File scripts/cargo-windows.ps1 test --workspace
powershell -NoProfile -File scripts/cargo-windows.ps1 test --workspace --features external-test-diagnostics
powershell -NoProfile -File scripts/cargo-windows.ps1 test -p vibe-usage-app --features external-test-diagnostics process_lifecycle -- --nocapture
node src-tauri/resources/cli-bootstrap.mjs --version   # 启动器能解析并运行 npm latest
powershell -NoProfile -File scripts/cargo-windows.ps1 test -p vibe-usage-app --features external-test-diagnostics credential_manager_roundtrip_isolated -- --ignored --nocapture
pnpm run release:windows:test
```

Native lifecycle tests must execute: shutdown gate, child/grandchild cleanup
without killing an unrelated helper, cancellation, and bundled-node image
unlock/removal after shutdown. Do not skip these to obtain green results.
The Node removal fixture copies only the bundled runtime to a temporary dir,
launches a no-network dummy script, and removes only its own copy.
CLI should still run 377 cases with 10 explained Windows skips; compare names
and reasons. ACL setup/cleanup failures remain failures.

Test the Cargo entry with unset and explicit short CARGO_TARGET_DIR, verify
that it returns a deliberately failing Cargo command's nonzero code, and that
its caller environment is restored. Do not claim bare Cargo gained a hook.
Run release from the isolated pnpm entry used in the failed baseline, without
manually adding its shim directory to PATH; require the wrapper to recover it.
Both automatic and explicit target release runs remain required.

## Quit/uninstall regression

Produce VibeUsage-0.5.12-Windows-External-Test-Setup.exe; record SHA256, bytes,
Authenticode and diagnostic identity. appBuild is windows-acceptance-<Unix secs>.
The installed executable must run from the installation directory.

1. Exercise UI quit and tray quit while sync and quota work are in flight.
   Observe owned app/node processes, quit latency and exit timestamps. Ensure
   unrelated terminals/Node processes remain alive. Do not globally taskkill node.
2. Immediately start silent uninstall after quit, without manually waiting for
   all child processes to disappear (that would bypass the reported race).
   Run at least five cycles, preserving the first failure and every residual
   file/directory listing. Test normal idle quit as a separate control.
3. Verify the three-second NSIS retry and any reboot-required outcome honestly.
   Do not reboot the user's machine automatically or silently remove leftover
   files to turn a failure into a pass. Record cleanup separately.
4. Verify same-version reinstall/uninstall, final absence of installation entries
   and processes, shared config hash preservation and test settings restoration.
   Do not reset shared config or overwrite existing ZCode credentials.
5. Recheck quota selection/persistence, real Codex/Kimi, external update isolation,
   windows/tray, sync, dates and filters. For date/filter correctness, capture
   selected values and settled results before/after; opening a menu is not proof
   of a changed result. Active's shared cumulative-session semantics stay unchanged.

The existing provider subscriptions may be reused; no purchases. no_data is not
positive quota success. Claude/Grok/ZCode stay BLOCKED without valid conditions.
Network/sleep disruption needs a user-chosen safe window. Old-version upgrades,
long running and reset boundaries stay NOT RUN until actually exercised.
A valid Windows signature is required before public release; no replacement
certificate or security-setting changes are authorized.

## Return package

Return evidence/REPORT.md, every referenced raw log (including failures),  cropped
and redacted screenshots, installed-external-diagnostics-final.jsonl, the exact
installer (or accessible location), and SHA256SUMS covering every attachment and
installer. No desktop apps, key fragments or raw account/session data in images.

Small Windows fixes may be appended to this branch, with a patch/bundle relative
to the supplied snapshot HEAD and a rebuilt installer with new identity/hash.
No generated artifacts/credentials in Git, no push/PR/npm/Release publication.
Do not mark full acceptance passed: report each remaining gap and prerequisite.

## Cursor 单独登录（2026-11-26 起，PR「Cursor 单独登录」）

前提：npm 上的 CLI 已是 0.15.10 或更新（带 vibe-cafe/vibe-usage#210）；要用真实 Cursor 账号，用谁的账号、什么时候测由维护者当次决定。外测版和正式版用同一条凭据（和 ZCode Key 一样），同一个 Windows 用户下在外测版里「退出」也会删掉正式版的单独登录；要保留正式版的登录，就换一个 Windows 用户测。测完在设置里「退出」，并在 cursor.com 设置的 Sessions 里撤销测试时多出的「Desktop App」条目。截图里不能出现邮箱以外的账号信息，凭据管理器的内容不截图。

1. 设置 →「订阅配额」→ Cursor 开关下面：未登录时左边「未登录」、右边「登录」，没有说明文字。把 npm 的 CLI 换成旧版不可行，所以「CLI 不支持就不显示按钮」只由前端单元测试覆盖。
2. 点「登录」：默认浏览器打开 `https://cursor.com/loginDeepControl?…`（页面标题「Sign in to Cursor CLI」）；这一行变成「请在浏览器里确认；如果 Cursor 让你去邮箱确认，点完邮件里的链接再回来」+「取消」。确认（需要时去邮箱点链接）后 5 分钟内变成邮箱 +「退出」，随后自动同步一次。
3. 再点一次「登录」后点「取消」：这一行回到「登录」，任务管理器里没有残留的、属于 Vibe Usage 的 `node.exe`。
4. 控制面板 → 凭据管理器 → Windows 凭据 → 普通凭据：只多出 `ai.vibecafe.vibe-usage.windows/cursor/login`（凭据长时还有 `/2`），没有动别的条目。Windows 安全中心（Defender）全程没有提示。
5. 本机 Cursor 已加密或没登录的情况下，单独登录后 Cursor 额度卡片能读到当前账期额度；本机 Cursor 已加密且没有单独登录时，卡片显示「需要登录 Cursor」，点整张卡片打开设置并滚到 Cursor 这一行（短暂高亮）。
6. 日志：登录、同步、刷新额度之后，在 `%LOCALAPPDATA%\ai.vibecafe.vibe-usage.windows\logs\sync.log` 里搜 `accessToken`、`refreshToken`、`eyJ`（令牌开头），都搜不到。「复制诊断信息」的内容里也没有。
7. 代理：开着 Clash 的系统代理（再测一次 PAC 模式），Clash 的连接列表里能看到 `cursor.com`、`api2.cursor.sh` 走代理；把系统代理指到一个没人监听的端口再点「登录」，显示「连不上 Cursor，请检查网络和代理后重试」或「无法按你的代理设置连接 Cursor，未发送任何请求」，没有直连（关掉代理软件后防火墙或路由器日志里没有这两个主机的直连）。
8. 撤销：在 cursor.com 撤销这条「Desktop App」后最多 10 分钟，下一次读取时卡片显示「Cursor 登录已失效」，设置这一行显示「登录已失效」+「重新登录」；之后 Clash 里不再出现发往 `cursor.com`、`api2.cursor.sh` 的新连接。
9. 「退出」：先在同一行展开「退出 Cursor 登录？」「只删除 Vibe Usage 里的这份登录，Cursor 编辑器不受影响。」，点「退出」后凭据管理器里的条目消失，这一行回到「登录」，Cursor 编辑器仍是登录状态。
10. 重启 App、开机自启（系统设了代理时）后，已登录状态还在，额度和同步照常；开机自启、代理还没就绪时，续期和其他读取一样先等代理。
11. 续期要到期前 7 天才会触发，真机上只能等，不改系统时间（会影响别的程序）；由 CLI 实测（11-25 维护者账号强制续期两次）和单元测试覆盖。
12. 卸载后凭据管理器里的条目还在（和 ZCode Key 一样，`PRIVACY.md` 写明了），手动删除即可。
13. 开着「开机自启动」重启电脑：登录后不弹主窗口，只出现托盘图标。系统设了代理、代理软件还没起来时点开面板，用量区显示「加载中」，代理就绪后才出数（最多约 2 分钟），期间没有发往服务器的直连。分别用托盘左键、托盘菜单「打开面板」打开，主窗口按上次的大小出现；App 已在托盘时双击桌面快捷方式，主窗口弹出；先退出 App 再双击快捷方式，主窗口照常弹出。

## 外观：浅色、深色、跟随系统（W6，#153）

前提：原生版，新版面板。不需要账号，用演示数据或任何已登录状态都行。Windows 11 和 Windows 10 各走一遍。截图用真机原尺寸，100% 和 150% 缩放各一套。

1. 切换：设置 →「外观」有浅色、深色、跟随系统三张图。点浅色，设置窗口和开着的新版面板当场变浅；点深色当场变回。卡片、浮层、菜单、提示框、滚动条、输入框没有残留旧颜色。重启 App 后保持上次的选择。
2. 默认值：全新安装默认「跟随系统」；从旧版升级（已有 `interface-style.txt`，或 Tauri 版留下的设置、同步记录）默认「深色」。外测版不管有没有旧安装都默认「跟随系统」。
3. 跟随系统时实时换色：选「跟随系统」，在 Windows 设置 → 个性化 → 颜色里改「选择默认应用模式」，面板和设置窗口开着时当场跟着变，不用重启。只改「选择默认 Windows 模式」（任务栏、开始菜单那一项）时，App 不变。
4. App 和系统深浅不一致时的观感：系统深色、App 选浅色，以及反过来，各看一遍。
   - 设置窗口标题栏的最小化、关闭按钮（最大化是灰的）：颜色、悬停和按下效果跟着 App 的深浅，图标看得清。
   - 确认框：「确定要重置配置吗？」「退出 Cursor 登录？」跟着 App 的深浅，文字和按钮看得清。确认框开着时在系统里切换深浅，确认框跟着换色，已选的内容不丢。
   - 文件夹选择器：「数据目录」页点「添加目录…」，弹出的是系统自己画的选择器，跟着 Windows 的深浅走，不跟 App。记下它和 App 深浅不一致时的样子，看能不能接受。#175 之后待真机复核：托盘菜单改成按 App 强制深浅后，选择器可能改为跟着 App 走。
5. 经典面板：切到经典样式后重复第 1、3 条，经典面板也当场换色，浅色和 Mac 经典浅色对得上；窗口外框、阴影、转圈、加载中提示、筛选菜单、日期框、悬停提示都跟着换，没有残留深色。App 和系统深浅不一致时，再看一眼「自定义」日期的日历弹层和悬停提示：这两个是系统控件，跟着 App 的深浅，文字看得清。
6. 托盘右键菜单跟着 App 的外观：App 选深色、系统是浅色时，右键菜单是深色；App 选浅色、系统是深色时，右键菜单是浅色；选「跟随系统」时跟着 Windows 的默认应用模式。另外看三种情况：
   - 重启电脑（或退出后重开 App），不打开面板和设置，直接右键托盘图标，菜单已经是 App 选的深浅。
   - 选「跟随系统」，不重启 App，在系统设置里切换深浅，再右键托盘图标，菜单换成新的深浅。
   - 上面几条在 Windows 10 1903 及以上和 Windows 11 各看一遍。
   设置窗口标题栏的系统菜单（右键标题栏或 Alt+空格）也跟着 App 的深浅。Windows 10 1809 有深色菜单，但那里的入口签名不同，只能跟随系统、不能按 App 强制，所以代码在 build 18362 以下不启用，右键菜单保持浅色。

## 2026 年终总结入口（PR #193）

前提：原生版，新版面板，已登录；服务器的 `/api/usage` 回复带 `yearReview: {year: 2026, show: true}`（服务端上线前用测试服务器或维护者指定的方式打开）。不需要额外账号，打开的是网页，不在截图里留账号信息。

1. 顶栏「Vibe Usage」后面出现「2026 年终总结 ↗」胶囊，和「发现更新」同高、同色（宽度随文字）；两个同时出现时排在「发现更新」后面，不压到「网页版」，面板不变高。100% 和 150% 各截一张原尺寸图，深浅各一套。
2. 点胶囊（或 Tab 到它按回车）：默认浏览器打开 `<所配置的服务器>/usage/2026`；自定义服务器地址带路径时，路径保留。
3. 托盘右键菜单最上面是「2026 年终总结」，下面一条分隔线，再往下是原来的四项，「打开面板」仍是加粗的默认项；菜单深浅跟着 App。
4. 浏览器已经开着、或者最小化时，从托盘菜单选「2026 年终总结」：浏览器来到最前面，打开 `<服务器>/usage/2026`（新标签或已有窗口都行），不会只在任务栏闪烁。从面板顶栏点一次，结果一样。
5. 服务器把 `show` 改成 false（或回复里没有这个字段）后，下一次读取用量（换周期或「更新数据」），胶囊和托盘菜单里的这一项都消失。
6. 面板关着，用 CLI 把共享配置换到别的服务器或重置掉（不经过 App），不打开面板，直接右键托盘图标：菜单里没有「2026 年终总结」。
7. 全程用防火墙日志或代理软件的连接列表看：出现入口、打开菜单都不多出发往服务器的请求，只有点了以后浏览器打开网页。

## 托盘图标双击（2026-12-11 用户反馈）

前提：原生版，新版面板和经典面板各走一遍。不需要账号，演示数据就行。100% 和 150% 缩放各一次；顺手把 Windows 设置 → 蓝牙和其他设备 → 鼠标 → 其他鼠标设置里的双击速度调到最慢再走一遍第 1 条，测完调回。

1. 面板关着，双击托盘图标：面板弹出并停留，不闪一下就没。图标在任务栏上和在「^」里各试一次（「^」里双击时，「^」自己可能在第二下之前收起，第二下落到别处，记下实际表现）。
2. 面板开着，双击托盘图标：最后面板仍开着（中间可以先收起再弹出）。
3. 单击照旧：单击打开（点图标上离正中心 5 像素以上的位置、点完马上甩开鼠标也一样，没有焦点框，多试几次），隔一会儿再单击收起，不弹回；按住图标 1 秒再松开也是收起不弹回；点别的窗口或任务栏空白处收起。双击打开后马上单击图标，同样收起；打开宽限期过后（图标在任务栏上约 0.4 秒，从「^」打开约 1 秒）、双击后 1.5 秒内点任务栏空白处，同样收起。
4. 键盘：鼠标先移开图标，Win+B 选到图标按回车打开（面板拿到键盘），按 Esc 收起；空格、图标在「^」里各试一次，再换一两档显示缩放（比如 125%、225%）各按一次回车；有触屏时用手指点图标打开，和鼠标点一样，没有焦点框和浮层；右键菜单照常弹出，「打开面板」能打开。
5. 以上都以面板最后开着还是关着为准。`%LOCALAPPDATA%\ai.vibecafe.vibe-usage.windows\logs\shell.log` 只用来诊断：双击一般记作 `tray double-click … -> Open` 或 `-> KeepOpen`，第二次点击若产生 NIN_SELECT，记作 `tray select … -> KeepOpen`；单击记作 `-> Open`、`-> Close` 或 `-> Swallow`（按下时面板已被任务栏收起）。不符合预期时把这几行连同前后的 `hide reason=`、`staying open` 一起附上。

## 开机自启后马上点托盘图标（#225）

前提：原生版，已打开开机自启动，注销再登录（或带 `--autostart` 启动）。图标在任务栏上和在「^」里各走一遍。

1. 图标一出现就点一次，不碰别的：几秒内面板弹出一次并停留。面板出现前连点几下，结果一样。别的自启程序的窗口抢到前面时不弹是预期，日志有 `early open dropped`。
2. 图标一出现就点，马上再点别的程序窗口：面板不弹出来。
3. 图标一出现就右键：菜单只有「打开面板」和「退出」，两项都能用；面板准备好以后再右键，是完整的菜单。
4. 图标一出现就再启动一次应用：从开始菜单或桌面启动，面板准备好后弹出一次；从文件夹窗口启动、再切到别的程序打字，面板不弹出来。从桌面启动后马上去别的程序打字，面板会弹出来，打字不应被打断。
5. 不符合预期时，附上 `shell.log` 里 `early open` 开头的几行和随后的 `show source=`、`hide reason=`。

## 经典面板没登录时的高度（vibe-usage-app#304 对齐）

前提：原生版，经典样式，没登录（设置 → 数据同步 → 重置…，或新装不登录）。100% 和 150% 缩放各一次，深浅各看一眼；任务栏在下面走全部几条，任务栏在上面（Windows 10，或用工具移动任务栏的 Windows 11）至少走第 1、4 条。

1. 打开面板：面板和内容加页脚一样高，登录框和页脚之间只有一小段边距，没有大片空白；页脚和以前一样有「本地配额可直接使用」「更新数据」「关闭」；面板贴着任务栏，和新版面板离任务栏一样近。
2. 点「登录并链接数据」，浏览器打开后（面板会收起）先别确认，再从托盘打开面板：显示验证码，面板比第 1 条高，贴着任务栏的那条边位置不变，顶部不出屏幕。点「取消，重新开始」，回到第 1 条的高度。
3. 再登录一次，在浏览器里拒绝（或等验证码过期），再打开面板：按钮上面多一行原因，面板比第 1 条略高，贴着任务栏的边仍不变。
4. 登录成功后打开面板：是 620 高的仪表盘；设置里重置后再打开，回到第 1 条的高度。面板开着时登录成功（比如把面板固定住测试时），从验证码的高度一步到 620，中间不先缩回第 1 条的高度，贴着任务栏的边不动，不跳出屏幕、不离开任务栏。
5. 没登录时点页脚「更新数据」：订阅额度重新读取（卡片转圈后换成新读数）；点「关闭」退出应用。

## 系统代理没响应（#210）

前提：原生版，已登录；Windows 设置 → 网络 → 代理 →「使用设置脚本」指向代理软件在本机提供的 PAC 地址，没有代理环境变量，没开 TUN。订阅配额里开着 Codex、Claude 和至少一家经 CLI 读的（如 Cursor）。用谁的账号、什么时候测由维护者当次决定。

1. 代理软件开着读到一次数，再退出代理软件（系统里的脚本设置留着），等 1 分钟后点「更新数据」：
   - 已有数字的行留着数字（变淡），图标右上角是灰色暂停角标，浮层第一行「系统代理没响应，已暂停读取」，第二行「检查代理软件有没有打开、代理地址有没有写对」；没有数字的行，行上只写第一句，悬停也是这两行，没有「重试」。
   - 底栏是淡黄标记加「系统代理没响应，已暂停同步」，没有「同步出错」；悬停底栏和托盘图标、讲述人读到的是同一句。
2. 切到经典样式：卡片和底栏是同样两句，标签上是橙点，悬停写「读取已暂停」。
3. 设置 →「订阅配额」对应几行写「已暂停」；「数据同步」写底栏那一句，前面是橙点。
4. 重新打开代理软件，不重启 App，等 1 分钟：点「更新数据」，两句话都消失。不点时，额度在再打开面板时恢复（距上次读取满 1 分钟，Antigravity、Grok 满 5 分钟），底栏在下一次定时同步（最多 30 分钟）后恢复。
5. 对照：代理软件开着、换一个连不通的节点，或把系统代理改成固定地址、指到没人监听的端口（不要用 1 号，那是 App 自己的拦截地址），再点「更新数据」：仍是原来的失败（「读取失败」「同步出错」加原因），不出现上面两句。
6. 代理地址写错（#206）：关掉设置脚本，把注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings` 的 `ProxyEnable` 设为 1，`ProxyServer` 依次填 `socks=127.0.0.1 :7891`（冒号前有空格）、`socks=127.0.0.1：7891`（中文冒号）、`http=my pc:7890;https=my pc:7890`，每次等 1 分钟后点「更新数据」：和第 1 条一样暂停，没有直连，也没有出口检测。改成写对的地址，不重启 App，再点「更新数据」就恢复。最后把 `ProxyEnable` 设回 0，给当前用户加环境变量 `HTTPS_PROXY`，值为 `http://127.0.0.1 :7890`，退出 App 重开：同样暂停、没有直连。测完删掉这个变量。
7. 全程用防火墙日志看：没有发往厂商、同步服务器和 npm 的直连。

## Claude 桌面端和 Claude Code 都装时（#224）

前提：原生版，本机有真的 Claude 桌面端（打开过它的用量显示，记录在 24 小时以内）和真的 Claude Code，出口已确认在支持地区。用谁的账号由维护者当次决定。还没有在 Windows 上对两个真的程序测过。新版面板和经典面板各看一遍。

1. 两边同一个账号，重启 App 打开面板：先出现桌面端记录的数，随后换成实时的数，多出重置倒计时和套餐；没有弹出窗口，读完任务管理器里没有留下的 `claude.exe`。记下从打开到换数用了几秒。悬停不写来源。
2. 在 Claude Code 里换成另一个组织的账号，点「刷新额度」：显示 Claude Code 账号的数，悬停写「来源：Claude Code 登录的账号」，经典卡面上不写。新版启用至少 5 家，把 Claude 排在第 4 位或之后，悬停「其余 N 个」。来源应紧跟 Claude 的数字，展开后悬停该行也能看到，不显示邮箱或组织编号。对照 CI 场景 `win-claude-account-fold` 检查上下行和浮层边缘。
3. 让 Claude Code 用 API Key（只为它设 `ANTHROPIC_API_KEY`），点「刷新额度」后显示桌面端记录的数和「记录时间」，没有失败字样。确认应用的 `%LOCALAPPDATA%\ai.vibecafe.vibe-usage.windows\claude-wait-until.json` 只有一个截止时间。
   - 记录可用时，30 分钟内退出再开 App、重启 Windows、打开面板、切换 ZCode 区域、保存或清除 ZCode 测试密钥、在经典面板重试其他产品，Claude 额度读取都不启动 Claude Code、不算线路、不查出口。登录自启仍有全应用的代理就绪检查，可能解析 Claude 域名的 PAC 规则。截止时间不变，到期后下一次正常读取恢复。
   - 等待中手动刷新 Claude 或全部额度可以提前尝试。若暂停，再打开面板仍显示同一份桌面旧数时应保留暂停提示。改用订阅登录并手动读到实时额度，或关闭 Claude 卡片，文件应删除。重新启用卡片时照常读。
4. 退出代理，让出口落在不支持的地区，或在「没检测到代理时」选「暂停读取」：数字还在，新版变淡、悬停写暂停原因，经典把原因写在卡片的来源行；不启动 Claude Code。恢复后再打开面板，自动变回来。
5. 只装桌面端：和以前一样显示记录。装过在 PATH 上放 `WindowsApps\Claude.exe` 的旧版桌面端时，刷新不会弹出桌面应用；「复制诊断信息」的候选程序里没有它。

## 只有 SOCKS5 代理时读 Claude 额度（#134）

前提：原生版，本机有真的 Claude Code，出口已确认在支持地区，没开 TUN。还没有在 Windows 上对真的 Claude Code 测过。

1. 系统代理只填 `socks=127.0.0.1:<SOCKS5 端口>`，点「更新数据」：Claude 额度照常显示；代理软件的日志里有 `api.anthropic.com`，是主机名不是 IP；没有发往 Anthropic 的直连。
2. 关掉系统代理，改用环境变量 `ALL_PROXY=socks5://127.0.0.1:<端口>`（没有其他代理变量），重启 App：同第 1 条。再改成只写在 Claude Code 的 `settings.json` 的 `env` 里：同第 1 条。
3. 读取时 `Get-NetTCPConnection -State Listen` 能看到 App 在 `127.0.0.1` 上多一个端口，没有防火墙弹窗，读完端口消失。
4. 退出代理软件再点「更新数据」：没有直连。Claude Code 没答出额度时，Claude 写「系统代理没响应，已暂停读取」，旧数字留着；它用自己存的近期快照答了时，照常显示数字，等快照过期再看。
5. 环境变量里的 `ALL_PROXY` 改成 `socks4://…` 或带账号密码：Claude 写「代理无法照着走，已暂停读取」，悬停时下面一行是「改用 http:// 开头的代理地址（HTTP 端口或混合端口）」，没有启动 Claude Code。改成 `http://127.0.0.1:<混合端口>` 再重启 App：照常显示。
6. 系统代理只填 SOCKS5，再在 `C:\Program Files\ClaudeCode\managed-settings.json` 写 `{"env":{"NO_PROXY":"api.anthropic.com"}}`：Claude 写「无法确认网络出口，已暂停读取」，没有启动 Claude Code。测完删掉这个文件。

## 用量来源和「反馈问题」（#227）

前提：原生版，本机装过几种 AI 工具。第 1–4 条可以在测试虚拟机上做；反馈只打开网页，不提交。

1. 设置 →「用量来源」：先写「正在检测…」，随后出现列表，检测到的在前，和本机实际用过的工具对得上。切到别的页再回来不重新检测。点「重新检测」，图标原位换成转圈，列表不消失，按钮和标题不移动。
2. 检测时关掉设置窗口：任务管理器里 App 名下没有留下的 `node.exe`。再打开设置、进这一页，重新检测一次。
3. 点「反馈问题」：默认浏览器来到前面，打开 GitHub 的新建 Issue 页面（没登录时先到登录页，登录后仍带着内容），标题「用量不对：」，正文三个小标题下面空着，诊断信息完整，结尾的代码块闭合。逐行看：没有路径、用户名、计算机名、账号、代理地址和用量数字。
4. 网址较长时也能打开：让几种工具都有同步问题，或在断网、没有列表时点「反馈问题」，网页里的正文仍以完整的代码块结尾，没有从中间截断。
5. 开着代理，用防火墙日志看：打开这一页只有启动器查 npm 的请求（有新版时还会下载 CLI；系统代理用 PAC 时还会读 PAC 脚本），走代理；点「反馈问题」只有浏览器的请求。
6. 100% 和 150% 缩放、深色和浅色各看一遍；Tab 能依次到「反馈问题」「重新检测」，回车能按，按完焦点还在原按钮上；讲述人能读出按钮名和表格内容。
