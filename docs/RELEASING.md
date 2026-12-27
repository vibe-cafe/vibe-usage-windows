# Windows 发版说明（Release notes）

## 发版说明从哪来

正式版和公测版都用带注释的标签。工作流把标签说明写进发布草稿，附件齐备后公开。轻量标签不能用来发版。

## 发布渠道

| 源码发布类型 | 标签 | 发布页与更新入口 |
|---|---|---|
| `stable` | `vX.Y.Z` | 正式页设为 Latest。安装包、`latest.json` 和逐字节相同的 `preview.json` 一起公开。 |
| `preview` | `preview-X.Y.Z` | 原生正式安装身份。公测页标为 prerelease，`make_latest: false`，附安装包和本次 `preview.json`。核验实物后，只替换 Latest 页的 `preview.json`。 |

原生待发提交在 `VibeUsage.App.csproj` 中填写 `Version` 和 `WindowsReleaseType`。发布类型只供工作流选择标签，不写用户偏好。两类标签共用一个递增的三段数字序列，例如正式 0.8.0、公测 0.8.2、正式 0.8.4。版本号必须高于其他所有保留标签的版本，包括已撤回的版本和历史 `fallback-*` 标签。不能用 `-beta` 后缀，也不能用同一数字把公测转正。

等上一个公共标签（`v*`、`preview-*`）的发版作业结束后再推新标签。较高的标签可能使前一次发布触发 `must exceed retained tag`，同一并发组也只保留一个待运行项。

构建作业核对安装包的 Windows 产品名、版本资源和最终 SHA-256。两份清单沿用 `version`、`notes`、`pub_date`、`url`、`sha256`；下载地址固定在安装包自己的标签页。安装包目前未签名（#113）。

### 发布前

手动运行 `Release → native-candidate` 生成真机候选包，核对双击、带 `/P /UPDATE /R` 运行（App 内升级就是这样启动安装包的）、SmartScreen、重开和数据保留。运行 `rehearsal` 做[升级演练](WINDOWS_UPDATE.md#升级演练)，核对从 0.7.10、0.7.11 限速升级到原生版，以及原生版在 App 内升级到下一补丁版本。两种手动运行只生成 Actions 附件。确认常规 CI、原生应用和安装器场景通过后，核对待发提交、版本、标签和说明。标签必须是 `v` 或 `preview-` 加 `VibeUsage.App.csproj` 的 `Version`，并和 `WindowsReleaseType` 对得上，否则工作流在构建前失败。每次推标签都需 Hogan 当次同意。

### 公测与中断重跑

1. 发布公测前确认 Latest 正式页允许替换附件，核对当前两份清单。
2. `release.yml` 将正式和公测标签作业串行。构建成功后，当前运行的 `release-input` 附件保留原包、Windows 版本资源核对结果、本次清单。公测另存 `baseline/page.json` 中的正式页 ID 和标签，以及该页原样的两份清单。维护者应在附件到期前留存撤回所需的基线。
3. 发布作业先比对已上传附件，同一标签同名不同内容会停止。公测页公开后，从固定公测地址读回清单和 EXE，核对内容，再比较 Latest、正式页 ID 和两份旧清单。替换后从两个公共入口复核，稳定清单须与留存字节相同。替换或读回失败时，按原正式页 ID 恢复旧预览清单并从其标签地址回读。
4. 上传中断可在同一 Actions 运行重跑失败作业，复用 `release-input`。草稿补传缺失或未完成的附件，已公开页只核验。若覆盖时 runner 消失，重跑可用留存基线补回清单。已撤下的 EXE 不得补发。人工撤回和重发要等公共标签作业结束，并在完成前暂停推新标签。

   若已有更高的保留标签，须换用高于所有保留标签的版本。若 Latest 或旧附件变化，停止当前发布，按公测页进度重新准备。

   - 尚未建草稿时，先删除本次运行的 `release-input` 附件，再选 **Re-run all jobs** 以新基线重建。
   - 草稿或公测页已存在时，重建会改变安装包字节，`publish-windows-release.mjs stage` 会拒绝同名冲突，只能换用更高版本。

### 撤回问题版本

先按[撤回步骤](WINDOWS_UPDATE.md#撤回)从受影响的更新清单撤下问题版本，核验公开入口。撤下后不会再有人升到它，但已经装上的用户不会自动降级，要发一个版本号更高的好版本：

- **只有公测有问题**：发更高的 `preview-X.Y.Z`，它只更新公测入口。不要为此发正式版，正式版用户没受影响。不急的话，也可以等下一个正式版，它会同时更新两个入口。
- **正式版有问题**：发更高的 `vX.Y.Z`，两个入口一起更新。

不能给上一个好版本的旧提交补打新标签，它的 `Version` 还是旧号。在 `main` 上撤回有问题的改动，把 `Version` 改到高于所有保留标签，核对 `WindowsReleaseType`，照「发布前」验证后再打标签。

## 模板

打标签时用 `git tag -a vX.Y.Z -F <说明文件>`，说明文件按下面的格式写：

```text
Vibe Usage for Windows X.Y.Z

- 修复：……（#PR）
- 功能：……（#PR）

首次安装如果看到「Windows 已保护你的电脑」，点「更多信息」→「仍要运行」。
```

## 检查项

- [ ] 随包的 Node（`scripts/fetch-node.mjs` 的 `NODE_VERSION`）没有落下 22 系列的安全更新，对照 <https://nodejs.org/en/blog/vulnerability>。
- [ ] 标签是带注释的标签，第一行是 `Vibe Usage for Windows X.Y.Z`。
- [ ] 每一条改动写清是修复还是功能，并带上 PR 编号。
- [ ] 最后一段是安装提示。安装包换成 Windows 信任的签名、并且下载后不再被 SmartScreen 拦下之前，每一版都要保留这一句。
- [ ] 推送标签后，打开 Release 页面，确认说明文字显示完整。
