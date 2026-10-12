# JetBrains Commit / Diff / Merge 交互语义清单（Rebased 源码深读）

- 分析对象：`D:\.cache\rebased-src`（Rebased / IntelliJ Community 源码树）
- 主要源码根：
  - `plugins/git4idea/backend/src/`（Git 插件：commit / index(stage) / conflicts / annotate / diff）
  - `platform/diff-impl/src/`、`platform/diff-api/`（Diff Viewer / Merge 三路合并框架）
  - `platform/vcs-impl/src/`、`platform/vcs-impl/resources/META-INF/VcsActions.xml`（通用 VCS 动作与行级 stage）
  - `platform/util/diff/src/com/intellij/diff/comparison/`（ByWord / 比较策略）
- 对比对象：本仓库 `Editor/Diff/`、`Editor/GitWindow.cs` Commit 页、`Editor/GitSession.cs`、`Editor/BlameWindow.cs`
- 分析方式：逐文件通读 + grep 交叉验证（未运行 IDE）
- 文档定位：t2 交付物，供差距矩阵 / 路线图引用。所有「证据」列均为 `相对 D:\.cache\rebased-src 的路径:行号`。

> 术语约定：下文把 IntelliJ 的 **Staging Area（Commit 工具窗左侧的 Staged/Unstaged/Conflicts/Untracked/Ignored 五分区树）** 与 **Commit 面板（右侧消息编辑 + 选项）** 合称「Commit 面板」。

---

## 0. 执行摘要

1. **Commit 面板**：Rebased 的 Commit 工具窗 = 左「GitStageTree 五分区勾选/拖放树」+ 右「NonModalCommitPanel 消息 + 选项」。选项含 **Author 覆盖、Amend、Sign-off、Renames 单独提交**，错误态由 `GitStageCommitProgressPanel.buildErrorText()` 按 6 种组合文案精确区分（`GitStageCommitProgressPanel.kt:139-149`）。本仓库已有 staged/unstaged 双折叠 + amend/signoff/no-verify + 模板下拉，**缺 Author 覆盖、Renames 单独提交、Commit All 开关、Ignored/Untracked 分区、拖放暂存、目录级操作组**。
2. **Diff Viewer**：框架级能力极其完整：并排/统一/三栏三种 viewer（`SimpleDiffTool` / `UnifiedDiffTool` / `ThreesideTextDiffViewer`）、**默认 `HIGHLIGHT_POLICY = BY_WORD`**（`TextDiffSettingsHolder.kt:46`）、忽略空白三档策略（`DiffBundle.properties:276-282`）、同步滚动/对齐模式、折叠上下文行数 1/2/4/8/关闭、gutter 图标操作（`DiffGutterOperation`）、导航动作组 PreviousDiff/NextDiff/PrevChange/GoToChange/NextChange。本仓库 DiffViewer 是**纯 unified 单栏**，有词级高亮与 hunk 级 Stage/Revert，**缺并排视图、忽略空白、导航、折叠展开、gutter 操作图标**。
3. **行级 stage（selective staging）**：IntelliJ 最强差异点——diff gutter 有**复选框**可把「变更行/块」纳入或排除提交（`LocalTrackerDiffUtil.kt:326-350` 复选框 renderer、`:619-700` 部分行选择动作），且支持**部分选择行拆分块**。本仓库只有 hunk 级（`GitSession.UnstageHunk` 已实现但 UI 未接）。
4. **Merge3**：三路合并框架 = `MergeRequest`(output + 3 contents) + 4 个终态 `LEFT/RIGHT/RESOLVED/CANCEL`（`TextMergeRequestImpl.java:89-110`）+ 逐冲突块 `Accept Left/Right` + `handleResolvedCase` 部分解决确认（`MergeThreesideViewer.java:325-397`）+ 取消时「恢复原始冲突内容」二次确认（`MergeUtil.java:158-171`）。git4idea 的冲突视图是**独立 Conflicts 工具窗**（`GitConflictsPanel`），冲突类型以灰字后缀标注（both modified / deleted by you …）。本仓库 Merge3Window **只有 Ours/Theirs 两栏 + 整侧接受**，Base 数据已加载但被丢弃（`Merge3Window.cs:210` `out _`），无逐块接受、无可编辑结果、无恢复确认。
5. **Blame**：Rebased 的 blame 是**编辑器 gutter 模式**（`Annotate` 动作挂到 `Diff.EditorGutterPopupMenu` 首位，`VcsActions.xml:22-26`），三 aspect（Revision/Date/Author）可勾选显隐，tooltip 内含 hash 超链接跳 Log，行悬停 `100ms` 后渲染**行内 ByWord diff**（`InlineDiffFromAnnotation.java:96-227`），双击/`showAffectedPaths` 跳 VcsLog 对应 revision。本仓库 BlameWindow 是**独立 IMGUI 窗口**、四列文本，无着色、无跳转、无悬停 diff。

---

## 1. Commit 面板

### 1.1 布局与分区（changes tree）

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| Staged / Unstaged / Conflicted / Untracked / Ignored **五个** kind 节点，树根下按 `sortOrder = [CONFLICTED, STAGED, UNSTAGED, UNTRACKED, IGNORED]` 排序 | `plugins/git4idea/backend/src/index/ui/GitStageTree.kt:426-457`（`enum NodeKind` + `sortOrder`），`:121-128`（`createKindNode`） | **部分**：`GitWindow.cs:2806-2827` 只有 Staged / Changes 两个 `Foldout`；无 Conflicts / Untracked / Ignored 分区 |
| Conflicts 节点标题带 **"Resolve Conflicts" 超链接**，点击直接弹合并对话框 | `GitStageTree.kt:332-346`（`MyKindNode.render` 中 `VcsBundle.message("changes.nodetitle.merge.conflicts.resolve.link.label")` → `showMergeDialog`） | **缺失**：冲突只在顶栏红色徽标（`GitWindow.cs:2590-2595`） |
| 节点后缀灰字标注**冲突类型**（both modified / deleted by you / added by them …） | `GitStageTree.kt:312-315` + `GitConflictsUtil.kt:86-101`（`getConflictType` 7 种组合） | **缺失**：Merge3Window 头部只显示路径 |
| Ignored 文件可切换显示（默认关） | `GitStageUiSettings.kt:19-22, 74-87`（`ignoredFilesShown`，workspace 持久化） | **缺失** |
| Hover 图标即点即 stage/unstage（无需右键） | `GitStageTree.kt:87-100`（`HoverChangesTree` → `GitStageHoverIcon`） | **缺失** |
| **拖放暂存**：从 Unstaged 拖到 Staged 节点（或反向）即执行 stage/unstage | `GitStageTree.kt:377-423`（`MyDnDSupport` + `getDndOperation(targetKind)`） | **缺失**（UITK 无内建 DnD） |
| Untracked 文件过多时折叠为 "N files" 汇总节点 | `GitStageTree.kt:276-291`（`MyUntrackedNode` / `ChangesBrowserSpecificFilePathsNode`） | **缺失**：untracked 与 modified 混在同一折叠区 |
| 树状态策略按 kind 记录展开/折叠 | `GitStageTree.kt:499-526`（`GitStageTreeStateStrategy`） | **部分**：Foldout 展开态无持久化 |
| 勾选 = 是否纳入提交（checkbox 语义） | `GitStageTree.kt:103` `getToggleClickCount() = 2`；平台层 `ChangesTree` checkbox | **已有**：`ChangesTree(ChangesTree.Mode.Checkable)`，`GitWindow.cs:2808-2826` |

### 1.2 消息编辑与选项

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| 摘要 + 详情（多行）编辑器 | `NonModalCommitPanel`（`GitStageCommitPanel.kt:38`） | **已有**：`GitWindow.cs:2839-2849` `msgSummary` / `msgBody` |
| **Author 覆盖**（`--author=`）+ 与 git config 不一致时黄色警告气球 | `GitCommitOptions.kt:91`（`authorField = VcsUserEditor(project, getKnownCommitAuthors())`）、`:239-252`（`showAuthorWarning`）、`GitRepositoryCommitter.kt:125`（`--author=$it`） | **缺失** |
| **Author Date 覆盖**（`--date`） | `GitCommitOptions.kt:54-66`（`COMMIT_AUTHOR_DATE_KEY`）、`GitRepositoryCommitter.kt:126` | **缺失** |
| **Sign-off** 复选框，tooltip 预览将要写入的 `Signed-off-by:` 行 | `GitCommitOptions.kt:92-100` | **已有**：`optSignoff`（`GitWindow.cs:2860`），但 tooltip 无签名预览 |
| **Amend**（含 "Amend 到某个指定提交" 的 squash 变体） | `GitCommitOptions.kt:142-146`（`ToggleAmendCommitOption`）、`GitRepositoryCommitter.kt:119-120`（`--amend` / `--allow-empty`）、`GitAmendSpecificCommitSquasher.kt` | **部分**：只有 `--amend` toggle（`GitWindow.cs:2859`）；UI 不提示「HEAD 将被替换」 |
| **Renames 单独提交**（文件移动拆成额外提交） | `GitCommitOptions.kt:101-104, 229-237`、`GitRepositoryCommitter.kt` 的 movement provider | **缺失** |
| **No verify（skip hooks）** | `GitRepositoryCommitter.kt:122`（`--no-verify`） | **已有**：`optNoVerify`（`GitWindow.cs:2861`）+ `GitCommitTaskEx.cs:37` |
| **Cleanup = strip**（剥离注释行） | `GitRepositoryCommitter.kt:123` | **缺失** |
| 提交模板文件（`commit.template`）自动加载 + 变更时刷新编辑器 | `GitTemplateCommitMessageProvider.kt:16-27, 54-64` | **部分**：模板需手动从下拉选择（`GitWindow.cs:1450-1496`），无自动填充/变更监听 |
| 最近提交消息（按当前用户 / 未发布过滤） | `GitRecentCommitsProvider.kt:41-59, 142-184` | **部分**：`sessionMessages` + `RecentMessages(5)`（`GitWindow.cs:1457-1477`），无用户过滤/未发布过滤 |
| GPG / pinentry 失败**特化为专用提示** | `GitRepositoryCommitter.kt:134-191`（`GitGpgProblemDetector` / `GitPinentryProblemDetector`） | **部分**：`GitSession.DetectGpgError` 子串探测（`GitWindow.cs:1718-1719`） |
| 错误文案按 6 种组合精确区分 | `GitStageCommitProgressPanel.kt:139-149` | **部分**：只有 `CommitNothingStaged` / `CommitConflictInProgress` 两条（`GitWindow.cs:1680-1683`） |
| 提交按钮启用条件 | `GitStageCommitWorkflowHandler.kt:86-94`（`isEmptyRoots` / `isUnmerged` 参与校验） | **已有**：`UpdateCommitButton` 仅要求摘要非空（`GitWindow.cs:1622-1629`），实际校验在 `CommitNow` 同步 `LoadStatus`（`:1644-1686`） |
| 提交成功后清空消息 + 记录到「最近消息」 | `GitStageCommitWorkflowHandler.kt:102-109`（`CommitStateCleaner`） | **已有**：`GitWindow.cs:1705-1710` |

### 1.3 Staging Area 专属开关

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| **Commit All** 开关：无 staged 但有 tracked 变更时，按钮变 "Commit All" 直接提交全部 tracked | `GitStageCommitPanel.kt:107-108, 110-116`、`GitStageCommitWorkflowHandler.kt:77-80, 112-117`、`GitStageUiSettings.kt:45-66` | **缺失** |
| **Staging area 可整体启用/禁用**（回退到旧 Commit 工具窗） | `intellij.vcs.git.backend.xml:444-445`（`Git.Stage.Enable/Disable`）、`GitStagingAreaCommitMode.kt:9-10`（`isLocalChangesTabHidden` / `isDefaultCommitActionDisabled`） | 不适用（本仓库无双模式） |
| **Root inclusion**：多仓库项目可选择提交哪些 root | `GitStageRootInclusionModel.kt`、`GitStageCommitPanel.kt:98-99` | **缺失**（单仓库假设） |

### 1.4 右键 / 上下文动作

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| Stage / Unstage / **Stage without content**（`git add --intent-to-add`） | `intellij.vcs.git.backend.xml:446-449`（`Git.Stage.Add` / `Git.Stage.Add.No.Content`） | **部分**：`GitWindow.cs:1788-1792`；无 intent-to-add |
| Revert（丢弃工作区改动）/ Delete / Ignore.File | `intellij.vcs.git.backend.xml:505-507` | **部分**：`GitWindow.cs:1794-1799`（discard）；无 ignore.file |
| **Stash Files**（从树直接 stash 选中文件） | `intellij.vcs.git.backend.xml:466, 504` | **缺失** |
| Show Staged / Show Local 版本 | `intellij.vcs.git.backend.xml:460-461` | **缺失** |
| **Compare Local↔Staged / Staged↔HEAD / Local↔Staged↔HEAD 三版比较** | `intellij.vcs.git.backend.xml:462-465`、`GitStageCompareThreeVersionsAction.kt:41-50` | **缺失**（DiffViewer 只做 HEAD vs worktree 与 ref vs ref） |
| Create Patch to file / clipboard | `intellij.vcs.git.backend.xml:513-514` | **缺失** |
| Show Tabbed File History | `intellij.vcs.git.backend.xml:516` | **部分**：GraphTable 是常驻历史视图 |
| 文件菜单按 **本地文件 / index 虚拟文件** 两套分发 | `intellij.vcs.git.backend.xml:518-532`（`Git.Stage.Local.File.Menu` / `Git.Stage.Index.File.Menu` + `GitIndexVirtualFile*`） | 不适用（无 index VFS） |

---

## 2. Diff Viewer

### 2.1 视图模式与切换

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| **并排（side-by-side）viewer** | `platform/diff-impl/src/com/intellij/diff/tools/simple/SimpleDiffTool.java:10` + `ThreesideTextDiffViewerEx.java` | **缺失** |
| **统一（unified）viewer** | `platform/diff-impl/src/com/intellij/diff/tools/fragmented/UnifiedDiffTool.java:12` | **已有**：`DiffViewer.cs:9-19`（注释明说「D2 决策：unified 单栏」） |
| 三栏 viewer（merge / 三版本比较） | `.../tools/simple/ThreesideTextDiffViewerEx.java`、`GitStageCompareThreeVersionsAction.kt:41-50` | **缺失**（Merge3Window 只 ours/theirs 两栏） |
| 视图切换入口 `Diff.DiffModes` 组 + `SwapSidesInDiffWindow`（交换左右） | `platform/diff-impl/resources/intellij.platform.diff.impl.actions.xml:44-46, 52-53` | **缺失** |
| Diff 在编辑器标签页 / 独立窗口间移动 | `VcsActions.xml:461-469`（`Vcs.Diff.ShowDiffInEditorTab` / `ShowDiffInNewWindow`） | **缺失**（只有 `EditorWindow`） |
| 二进制 / 错误 / 加载中 / 文件过大 卡片态 | `UnifiedDiffPanel.java:21-70` | **部分**：`DiffViewer.cs:204-206` 只有 Binary 行 |

### 2.2 高亮粒度与忽略策略

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| **Highlighting policy：Lines / Words / Split changes / Characters / None** | `platform/diff-api/resources/messages/DiffBundle.properties:270-275` | **部分**：只实现 Words（`WordDiff.cs`）；无 Lines/Split/None 切换 |
| **默认策略 = BY_WORD** | `platform/diff-impl/src/com/intellij/diff/tools/util/base/TextDiffSettingsHolder.kt:46` | **一致**（默认词级） |
| **Ignore policy：None / Trim whitespaces / Ignore whitespaces / Ignore whitespaces and empty lines / Ignore formatting / Ignore language-specific** | `DiffBundle.properties:276-282`；`platform/util/diff/src/com/intellij/diff/comparison/ComparisonPolicy.kt:4-8`（`DEFAULT / TRIM_WHITESPACES / IGNORE_WHITESPACES`）；映射见 `TextDiffViewerUtil.java:390-396` | **缺失** |
| 三路合并的 ByWord（base↔left / base↔right） | `platform/util/diff/src/com/intellij/diff/comparison/MergeResolveUtil.kt:80, 171-172`（`ByWordRt.compare`） | **部分**：Merge3Window 用自研 `WordDiff.Compare`（`Merge3Window.cs:245-264`） |
| 上下文行数 1 / 2 / 4 / 8 / 关闭 + 折叠未变片段 | `TextDiffSettingsHolder.kt:30-31`（`CONTEXT_RANGE_MODES = [1,2,4,8,-1]`）；`TextDiffViewerUtil.java:438-469`（`ToggleExpandByDefaultAction`） | **部分**：`DiffFold.MaxFileRows=400` 硬折叠（`DiffRows.cs:37-41`），且 **Fold 行不可展开**（`DiffViewer.cs:192-213` 只设样式） |

### 2.3 Gutter、导航与行级暂存

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| 行号 gutter（old/new 双列） | `DiffLineNumberConverter.java`、`DiffLineSeparatorRenderer.java` | **部分**：`DiffViewer.cs:242-255` `BuildGutter` 单列（Context/Old 用 OldLineNo，New 用 NewLineNo），无双列同时显示 |
| gutter 图标操作（可点击、带 tooltip、支持修饰键变体） | `platform/diff-impl/src/com/intellij/diff/util/DiffGutterRenderer.java:17-73`、`DiffGutterOperation.java:14-102` | **缺失** |
| 导航：PreviousDiff / NextDiff / OpenInEditor / PrevChange / GoToChange popup / NextChange | `platform/diff-impl/src/com/intellij/diff/impl/DiffRequestProcessor.java:543-559` | **缺失**（`M5-REPO-UI-INVENTORY.md:117` 已记） |
| 「到达最后一个变更后跳到下一个文件」 | `DiffSettingsConfigurable.kt:41-44` | **缺失** |
| 同步滚动 + 对齐变更模式 | `TextDiffViewerUtil.java:405-436`（`ToggleAutoScrollAction`，对齐模式下禁用） | **缺失** |
| **行/块级「纳入提交 / 排除提交」checkbox（gutter 图标）** | `platform/vcs-impl/src/com/intellij/openapi/vcs/changes/actions/diff/lst/LocalTrackerDiffUtil.kt:326-350`（`createCheckboxToggle` + `CheckboxDiffGutterRenderer`）、`:353-371`（`toggleBlockExclusion` / `toggleLinePartialExclusion`） | **缺失** |
| **部分选择行 → 拆分变更块**（选中 hunk 内若干行才暂存） | `LocalTrackerDiffUtil.kt:619-700`（`PartiallyExcludeSelectedLinesFromCommitAction`，`isPartialBlockSelection` 分支文案 "N of M lines"） | **缺失** |
| 动作 id（可绑快捷键） | `platform/vcs-impl/resources/META-INF/VcsActions.xml:445-450`（`Vcs.Diff.Include/Exclude/IncludeWholeChangedLinesIntoCommit`，挂到 `Diff.KeymapGroup`） | 不适用 |
| 状态栏显示「已纳入 X / 已排除 Y 处变更」 | `LocalTrackerDiffUtil.kt:377-389`（`getStatusText`） | **缺失** |
| 编辑器内 changed-line gutter marker + 弹窗（stage / rollback / show diff / copy / toggle word diff） | `LineStatusTrackerMarkerRenderer.kt:81-90`、`LineStatusMarkerPopupActions.kt:154-168`（`ToggleByWordDiffAction`）、`GitStageLineStatusTracker.kt:825-841` | **缺失**（本仓库无行内 VCS marker） |
| Diff 内直接三版比较并**从 diff 应用 staged/unstage/revert** | `GitStageLineStatusTracker.kt:854-884`（`StageShowDiffAction`：HEAD / staged / local 三内容，`VCS_DIFF_ACCEPT_RIGHT_TO_BASE_ACTION_TEXT` = "Add unstaged range" 等） | **缺失** |
| Stage 弹窗的**词级 diff 默认开** | `GitStageLineStatusTracker.kt:638-660`（`installWordDiff` → `ByWord.compare(staged, current)` / `(vcs, current)`）、`:643`（`SHOW_LST_WORD_DIFFERENCES` 开关） | **缺失** |

### 2.4 hunk 级 stage/unstage（本仓库已有能力）

| 语义 | JetBrains 侧对应 | 本仓库证据 |
|---|---|---|
| 从 diff 切 hunk 打 patch（保留 `\ No newline`、上下文补齐、LF 行尾） | 平台无等价公开实现（git4idea 走 `git apply` 封装） | `Editor/GitExt/GitPatchBuilder.cs:16-31, 44-80`（`HunkHasContext` / `WriteHunkPatch`） |
| Stage hunk = `git apply --cached`；Revert hunk = `git apply -R`；Unstage = `apply --cached -R` | — | `Editor/GitSession.cs:1064-1081`（`ApplyHunk`）、`:1091-1095`（`UnstageHunk`，**已实现但 UI 未接：DiffViewer 只挂 Stage/Revert**，见 `DiffViewer.cs:125-148`） |
| 无上下文 hunk → 禁用操作 | — | `DiffViewer.cs:133`（`HunkHasContext` → `Enabled = usable`） |

---

## 3. Merge3 三路冲突解决

### 3.1 冲突列表视图（git4idea）

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| 独立 **Conflicts 工具窗**（不是 commit 页内的面板） | `plugins/git4idea/backend/src/conflicts/GitConflictsView.kt:25-70`、`GitConflictsToolWindowManager.java` | **部分**：`Merge3Window` 独立 EditorWindow（`Merge3Window.cs:31-44`），但入口只有徽标按钮 |
| 树形冲突列表 + 目录分组 | `GitConflictsPanel.kt:52, 225-235`（`MyChangesTree` + `installGroupingSupport(..., listOf(DIRECTORY_GROUPING))`） | **部分**：`ListView` 扁平路径列表（`Merge3Window.cs:88-99`） |
| 双击 / Enter 打开合并窗口 | `GitConflictsPanel.kt:70-82` | **缺失**：只能单击选中（`Merge3Window.cs:94-98`） |
| 工具栏：Resolve / Accept Yours / Accept Theirs / Group By | `GitConflictsView.kt:41-48` | **部分**：操作条有 Accept Yours/Theirs + ‹› 导航 + Abort + Continue（`Merge3Window.cs:125-150`） |
| 底部描述条显示 merge 描述 | `GitConflictsView.kt:52-59` | **缺失** |
| 后台加载 + `MergingUpdateQueue(300ms)` 合并刷新 | `GitConflictsPanel.kt:57, 107-137` | **部分**：`Reload()` 同步跑（`Merge3Window.cs:46-62`） |
| 反向 merge（rebase）时 Ours/Theirs **语义对调** | `GitConflictsPanel.kt:116, 144-157`（`isReverseRoot` → `reversedRoots`）、`GitMergeHandler.java:87, 171-177` | **已有**：`rebaseMode` 标签对调（`Merge3Window.cs:114-115`），但按钮执行侧仍按 git 语义（`Merge3Window.cs:288-290` 注释） |
| 冲突操作**锁**（同一文件并发操作互斥） | `GitConflictsUtil.kt:20-22`（`BackgroundableActionLock`）、`GitConflictsPanel.kt:139-159` | **缺失** |
| 已打开的合并窗口**再次触发时前置聚焦**而非重开 | `MergeConflictResolveUtil.kt:62, 127-132`（`focusActiveMergeWindow`） | **缺失** |
| 编辑器内**通知条**（有冲突 → 建议解决 / 解决中 → 聚焦或取消） | `MergeConflictResolveUtil.kt:165-240`（`NotificationProvider` + `MergeConflictEditorNotificationPanel`，含 `MergeResolveActionSupport` 插件化链接） | **缺失** |

### 3.2 三路合并 viewer 语义

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| **三栏：Ours / Base / Theirs**（`contents.size() == 3` 断言） | `platform/diff-impl/src/com/intellij/diff/requests/TextMergeRequestImpl.java:50-51, 66-71` | **缺失**：只有 Ours / Theirs 两栏（`Merge3Window.cs:102-118`）；Base 已加载但 `out _` 丢弃（`Merge3Window.cs:210`，`GitSession.cs:935`） |
| 底部**可编辑输出文档**（output content） | `TextMergeRequestImpl.java:24-25, 63-65, 105-107` | **缺失**：无合并结果编辑区 |
| **逐冲突块** Accept Left / Accept Right（作用于选中 change） | `MergeThreesideViewer.java:301-331, 333-354`（`getResolveAction` → `replaceChanges(getAllChanges(), side, true)`） | **缺失**：只有整侧 `checkout --ours/--theirs` + `add`（`Merge3Window.cs:283-312` / `GitSession.cs:960-967`） |
| **Apply Changes（部分解决）**：仍有未解决变更时确认 "Apply changes and mark resolved" / "Continue merge" | `MergeThreesideViewer.java:356-397`（`handleResolvedCase`）、`DiffBundle.properties:382-385` | **缺失** |
| **Save and Close** vs **Apply Changes** vs **Cancel** 三终态 | `DiffBundle.properties:249-253`；`MergeThreesideViewer.java:1125-1135`（`logDialogButton(MergeResult.CANCEL, ...)`） | **部分**：只有 Accept + Abort + Continue Rebase |
| **RESOLVED 语义 = 输出文档内容即结果**；LEFT/RIGHT = 整侧替换 | `TextMergeRequestImpl.java:89-110` | **缺失** |
| **CANCEL 时「恢复原始冲突内容」**（`checkIsValid` 失败 → 询问 restore / do nothing） | `MergeUtil.java:158-171`（`shouldRestoreOriginalContentOnCancel`）、`DiffBundle.properties:189`（`merge.conflict.is.outdated`） | **缺失**：Abort 直接 `merge --abort` / `rebase --abort`（`Merge3Window.cs:152-166`） |
| **CANCEL 前「丢弃未保存改动」确认**（yes=Discard / no=Continue Merge） | `MergeUtil.java:144-156`（`showConfirmDiscardChangesDialog`）、`DiffBundle.properties:247-248` | **部分**：Abort 有确认框（`Merge3Window.cs:155-157`），但文案是通用 abort confirm |
| 自动应用**非冲突变更** | `TextDiffSettingsHolder.kt:35`（`MERGE_AUTO_APPLY_NON_CONFLICTED_CHANGES`）、`DiffSettingsConfigurable.kt:57-59` | **缺失** |
| 自动解决 import 冲突 | `TextDiffSettingsHolder.kt:36`、`DiffSettingsConfigurable.kt:61-63`、`VcsActions.xml:460`（`Vcs.Diff.ResolveConflictsInImports`） | 不适用 |
| 合并窗口内 gutter 显示 changed-line marker（三栏版） | `platform/diff-impl/src/com/intellij/diff/merge/MergeThreesideLineStatusMarkerRenderer.kt:54` | **缺失** |
| 解决后回调：标记 `git add` + 脏范围通知 | `GitMergeHandler.java:159-169`（`onConflictResolved` → `markConflictResolved`）、`MergeConflictResolveUtil.kt:134-153`（`applyResult` 先 save document 再后台 finish） | **部分**：`GitSession.AcceptConflictSide` 做 checkout+add，但无「先保存结果文档」步骤（无结果文档） |
| 解决结果 → `ConflictSide` 映射（LEFT/RIGHT 在反向 merge 下对调） | `GitMergeHandler.java:171-177`（`getResolutionSide`） | **部分**：`Merge3Window.cs:288-290` 注释承认标签对调但操作按 git 语义 |
| 冲突失效检测（外部 git 操作使冲突消失时通知） | `GitMergeHandler.java:191-208`（`checkIsValid` + `fireConflictInvalid`） | **缺失** |
| 冲突类型：both deleted / both added / both modified / deleted by you / deleted by them / added by you / added by them | `GitConflictsUtil.kt:86-101` | **缺失**（`LoadConflictBlobs` 有 `hasOurs/hasTheirs`，`Merge3Window.cs:210` 未用） |
| merge 完成后 `git commit` 收尾（读 MERGE_MSG） | `GitMergeCommitMessagePolicy.kt` / `GitMergeCommitMessageReader.kt` | **部分**：`GitWindow.cs:1660-1677` 放行提交完成 merge，但消息编辑器不预填 MERGE_MSG |

---

## 4. Blame 面板

| 语义 | JetBrains 证据 | 本仓库对应 / 缺口 |
|---|---|---|
| Blame 作为**编辑器 gutter 模式**（Annotate 挂到 `Diff.EditorGutterPopupMenu` 首位） | `platform/vcs-impl/resources/META-INF/VcsActions.xml:22-26`（`Annotate` + `add-to-group group-id="Diff.EditorGutterPopupMenu" anchor="first"`） | **缺失**：Blame 是独立 IMGUI 窗口（`BlameWindow.cs:12-26`） |
| 三 aspect（Revision / Date / Author）可勾选显隐，`showByDefault` 区分 | `GitFileAnnotation.java:84-128` | **缺失**：固定四列（行号/短号/作者/内容，`BlameWindow.cs:57-62`），无 aspect 开关 |
| 行内**作者着色**（`TextAnnotationPresentation.getColor(line)` 返回 `ColorKey`） | `platform/vcs-impl/src/com/intellij/openapi/vcs/annotate/TextAnnotationPresentation.java:26-33`（`getFontType` / `getColor` / `getActions`） | **缺失**：`BlameWindow.cs` 无任何颜色 |
| tooltip：hash（可点击跳 Log）+ author + date + path + 提交消息块 | `GitFileAnnotation.java:184-205`（`AnnotationTooltipBuilder` + `GitCommitTooltipLinkHandler.createLink`） | **缺失**：无 tooltip |
| **点击 revision → 跳 VcsLog 对应提交**（含 rename 后的 path） | `GitFileAnnotation.java:256-284`（`showAffectedPaths` → `VcsLogNavigationUtil.jumpToRevisionAsync(project, root, hash, filePath)`） | **缺失** |
| 跳转失败兜底：加载并显示该 revision 的 committed changes | `GitFileAnnotation.java:273-282`（`loadAndShowCommittedChangesDetails`） | **缺失** |
| **行悬停 → 行内 ByWord diff**（before/after 内容对比，100ms 防抖） | `platform/vcs-impl/src/com/intellij/openapi/vcs/actions/InlineDiffFromAnnotation.java:96-116, 158-227`；开关 `AnnotateDiffOnHoverToggleAction.java:15-48` | **缺失** |
| 悬停 diff 内容与当前行不一致时用 ByWord 重新对齐 | `InlineDiffFromAnnotation.java:232-247`（`adjustChangesToCurrent`） | 不适用 |
| 行级修改详情（before/after + InnerChange） | `GitFileAnnotation.java:580-594`（`GitLineModificationDetailsProvider`）、`DefaultLineModificationDetailsProvider.java` | **缺失** |
| 从历史条目「Annotate Revision」（对指定 revision blame） | `VcsActions.xml:309-316`、`AnnotateRevisionAction.java:31-34` | **缺失**：Blame 只能对工作区文件（`GitWindow.cs:1808-1817`） |
| annotation 缓存代理 | `VcsAnnotationCachedProxy.java:39-64` | **缺失** |
| 未提交行标记（`0000…`） | 上游 `git blame --porcelain` 语义 | **已有**：`GitBlame.cs:65-76` 组头解析 + `BlameWindow` 展示 |
| blame 数据模型（commit id / 短号 / 作者 / 摘要 / 行号 / 内容） | `GitFileAnnotation.java:356-410`（`LineInfo`） | **已有**：`GitBlame.cs:5-20`（`BlameLine`） |
| blame 忽略空白移动（`-w`）/ 检测行内移动（`-M`） | git4idea `GitAnnotationProvider` 参数 | **缺失**（`M5-REPO-UI-INVENTORY.md:82` 已记） |

---

## 5. 差距矩阵汇总（Commit / Diff / Merge / Blame）

图例：**已有** = 语义等价；**部分** = 有雏形但语义/交互不完整；**缺失** = 无实现。

### 5.1 Commit 面板

| # | 能力 | 状态 | JetBrains 证据 | 本仓库证据 / 缺口 |
|---|---|---|---|---|
| C1 | staged/unstaged 分区 + 勾选暂存 | 部分 | `GitStageTree.kt:121-128` | `GitWindow.cs:2806-2827`（无 Conflicts/Untracked/Ignored 分区） |
| C2 | 冲突分区 + 冲突类型标注 + Resolve 链接 | 缺失 | `GitStageTree.kt:332-346`、`GitConflictsUtil.kt:86-101` | 仅顶栏徽标 `GitWindow.cs:2590-2595` |
| C3 | Ignored / Untracked 分区与显隐 | 缺失 | `GitStageUiSettings.kt:74-87`、`GitStageTree.kt:276-291` | — |
| C4 | Hover 图标 stage/unstage | 缺失 | `GitStageTree.kt:87-100` | — |
| C5 | 拖放暂存 | 缺失 | `GitStageTree.kt:377-423` | — |
| C6 | Amend / Sign-off / No-verify | 已有 | `GitRepositoryCommitter.kt:119-123` | `GitWindow.cs:2859-2861` + `GitCommitTaskEx.cs:35-38` |
| C7 | Author / Author-Date 覆盖 | 缺失 | `GitCommitOptions.kt:91, 239-252`；`GitRepositoryCommitter.kt:125-126` | — |
| C8 | Renames 单独提交 | 缺失 | `GitCommitOptions.kt:101-104` | — |
| C9 | Commit All 开关 | 缺失 | `GitStageCommitPanel.kt:107-116`、`GitStageCommitWorkflowHandler.kt:77-80` | — |
| C10 | Root inclusion（多仓库） | 缺失 | `GitStageRootInclusionModel.kt` | — |
| C11 | 模板自动加载 / 变更刷新 | 部分 | `GitTemplateCommitMessageProvider.kt:16-64` | `GitWindow.cs:1450-1506`（手动下拉） |
| C12 | 最近消息（用户/未发布过滤） | 部分 | `GitRecentCommitsProvider.kt:142-184` | `GitWindow.cs:1457-1477` |
| C13 | 错误文案精细分档 | 部分 | `GitStageCommitProgressPanel.kt:139-149` | `GitWindow.cs:1680-1683` |
| C14 | GPG 失败特化提示 | 部分 | `GitRepositoryCommitter.kt:134-191` | `GitWindow.cs:1718-1719` |
| C15 | 右键：Stage / Unstage / Discard / Open / Copy Path | 已有 | `intellij.vcs.git.backend.xml:497-517` | `GitWindow.cs:1740-1818` |
| C16 | 右键：intent-to-add / Stash files / Show staged / 三版比较 / Create patch | 缺失 | `intellij.vcs.git.backend.xml:447, 466, 460-465, 513-514` | — |
| C17 | Changelist（多变更列表） | 缺失 | 平台 `LocalChangeList` 体系 | 不适用（单列表） |

### 5.2 Diff Viewer

| # | 能力 | 状态 | JetBrains 证据 | 本仓库证据 / 缺口 |
|---|---|---|---|---|
| D1 | unified 单栏 + 行级底色 + 词级高亮 | 已有 | `UnifiedDiffTool.java`、`DiffBundle.properties:194` | `DiffViewer.cs:165-219`、`DiffRows.cs:161-202` |
| D2 | **并排视图** + 视图切换 | 缺失 | `SimpleDiffTool.java`、`actions.xml:44-46, 52-53` | `DiffViewer.cs:9-19` 注释明说 unified 单栏 |
| D3 | 三栏 diff（HEAD/staged/local） | 缺失 | `ThreesideTextDiffViewerEx.java`、`GitStageCompareThreeVersionsAction.kt:41-50` | — |
| D4 | 忽略空白（Trim / Ignore / +empty lines / formatting） | 缺失 | `DiffBundle.properties:276-282`、`ComparisonPolicy.kt:4-8`、`TextDiffViewerUtil.java:390-396` | — |
| D5 | Highlighting policy 切换（Lines/Words/Split/None） | 部分 | `DiffBundle.properties:270-275`、`TextDiffSettingsHolder.kt:46` | 仅 Words 固定（`WordDiff.cs`） |
| D6 | 上下文行数 1/2/4/8/关闭 + 折叠展开 | 部分 | `TextDiffSettingsHolder.kt:30-31`、`TextDiffViewerUtil.java:438-469` | `DiffRows.cs:107-138` 硬折叠且 Fold 不可展开 |
| D7 | gutter 行号（old/new 双列） | 部分 | `DiffLineNumberConverter.java` | `DiffViewer.cs:242-255` 单列 |
| D8 | gutter 图标操作 | 缺失 | `DiffGutterRenderer.java:17-73`、`DiffGutterOperation.java:14-102` | — |
| D9 | 导航 Prev/Next change + GoToChange popup + Prev/Next file | 缺失 | `DiffRequestProcessor.java:543-559` | — |
| D10 | 同步滚动 / 对齐变更 | 缺失 | `TextDiffViewerUtil.java:405-436` | — |
| D11 | hunk 级 Stage / Revert | 已有 | — | `DiffViewer.cs:128-148`、`GitSession.cs:1064-1081`、`GitPatchBuilder.cs` |
| D12 | hunk 级 Unstage（`--cached -R`） | 部分（实现未接） | — | `GitSession.cs:1091-1095` 有 `UnstageHunk`，`DiffViewer.cs:125-127` 明说不做 |
| D13 | **行/块级纳入/排除提交** | 缺失 | `LocalTrackerDiffUtil.kt:326-350, 619-700`、`VcsActions.xml:445-450` | — |
| D14 | 编辑器内 changed-line marker + stage 弹窗 | 缺失 | `LineStatusTrackerMarkerRenderer.kt:81-90`、`GitStageLineStatusTracker.kt:825-841` | — |
| D15 | diff 内三版比较 + 从 diff 应用 staged/unstage/revert | 缺失 | `GitStageLineStatusTracker.kt:854-884` | — |
| D16 | 二进制 / 错误 / 加载卡片态 | 部分 | `UnifiedDiffPanel.java:21-70` | `DiffViewer.cs:204-206` 仅 Binary 行 |

### 5.3 Merge3

| # | 能力 | 状态 | JetBrains 证据 | 本仓库证据 / 缺口 |
|---|---|---|---|---|
| M1 | 冲突文件列表 + 选择 | 已有 | `GitConflictsPanel.kt:52` | `Merge3Window.cs:88-99` |
| M2 | Ours / Theirs 两栏 + 词级高亮 | 已有 | — | `Merge3Window.cs:102-118, 233-268` |
| M3 | **Base 第三栏** | 缺失 | `TextMergeRequestImpl.java:50-51, 66-71` | `GitSession.cs:935` 加载了 Base，`Merge3Window.cs:210` 丢弃 |
| M4 | **可编辑合并结果文档** | 缺失 | `TextMergeRequestImpl.java:24-25, 105-107` | — |
| M5 | **逐冲突块 Accept Left/Right** | 缺失 | `MergeThreesideViewer.java:301-354` | 仅整侧 `Merge3Window.cs:283-312` |
| M6 | 整侧接受（checkout --ours/--theirs + add） | 已有 | `GitMergeHandler.java:78-100` | `GitSession.cs:960-967` |
| M7 | 删除侧冲突（对侧已删除）处理 | 部分 | `GitConflictsUtil.kt:89-101` | `GitSession.cs:970-975` `ResolveConflictDelete` 简化为 add 路径 |
| M8 | rebase 时 Ours/Theirs 语义对调 | 已有 | `GitMergeHandler.java:171-177` | `Merge3Window.cs:114-115`（标签对调） |
| M9 | Abort merge / Abort rebase | 已有 | — | `Merge3Window.cs:152-166` |
| M10 | Continue rebase | 已有 | — | `Merge3Window.cs:168-178` |
| M11 | **Continue merge（提交收尾读 MERGE_MSG）** | 部分 | `GitMergeCommitMessagePolicy.kt` | `GitWindow.cs:1660-1677` 放行提交，但不预填消息 |
| M12 | **部分解决确认**（Apply changes and mark resolved） | 缺失 | `MergeThreesideViewer.java:356-397`、`DiffBundle.properties:382-385` | — |
| M13 | **Cancel 时恢复原始冲突内容确认** | 缺失 | `MergeUtil.java:158-171` | — |
| M14 | **Cancel 前丢弃未保存改动确认** | 部分 | `MergeUtil.java:144-156`、`DiffBundle.properties:247-248` | `Merge3Window.cs:155-157`（通用 confirm） |
| M15 | 冲突操作锁（并发互斥） | 缺失 | `GitConflictsUtil.kt:20-22` | — |
| M16 | 已开合并窗口前置聚焦 | 缺失 | `MergeConflictResolveUtil.kt:62, 127-132` | — |
| M17 | 编辑器内冲突通知条（含插件化 resolve 链接） | 缺失 | `MergeConflictResolveUtil.kt:165-240` | — |
| M18 | 冲突失效检测与通知 | 缺失 | `GitMergeHandler.java:191-208` | — |
| M19 | 自动应用非冲突变更 | 缺失 | `TextDiffSettingsHolder.kt:35`、`DiffSettingsConfigurable.kt:57-59` | — |
| M20 | 目录分组 / Group By | 缺失 | `GitConflictsPanel.kt:231-235` | — |
| M21 | ‹› 文件导航 | 已有 | — | `Merge3Window.cs:133-136, 276-281` |

### 5.4 Blame

| # | 能力 | 状态 | JetBrains 证据 | 本仓库证据 / 缺口 |
|---|---|---|---|---|
| B1 | 逐行 blame 数据（提交/作者/行号/内容/未提交标记） | 已有 | `GitFileAnnotation.java:356-410` | `GitBlame.cs:5-84` |
| B2 | **作者着色** | 缺失 | `TextAnnotationPresentation.java:26-33`（`getColor`） | `BlameWindow.cs:47-65` 无颜色 |
| B3 | aspect 显隐（Revision/Date/Author） | 缺失 | `GitFileAnnotation.java:84-128` | 固定列 |
| B4 | tooltip（hash 链接 + author + date + path + message） | 缺失 | `GitFileAnnotation.java:184-205` | — |
| B5 | **点击 revision 跳提交 / Log** | 缺失 | `GitFileAnnotation.java:256-284` | — |
| B6 | **行悬停行内 diff** | 缺失 | `InlineDiffFromAnnotation.java:96-227` | — |
| B7 | blame 作为编辑器 gutter 模式 | 缺失 | `VcsActions.xml:22-26` | 独立窗口 |
| B8 | 对指定 revision blame | 缺失 | `AnnotateRevisionAction.java:31-34` | 只对工作区（`GitWindow.cs:1808-1817`） |
| B9 | `-w` / `-M` 选项 | 缺失 | git4idea `GitAnnotationProvider` | — |
| B10 | 虚拟化列表 | 缺失（IMGUI 全量） | — | `BlameWindow.cs:54-64` |

---

## 6. 迁移可行性初评（供路线图引用）

| 优先级 | 项 | 可行性 | 工作量 | 依赖 |
|---|---|---|---|---|
| P0 | **Merge3 增加 Base 第三栏**（数据已在 `GitSession.cs:935`） | 高（纯 UI：`TwoPaneSplitView` 改三 pane + `Merge3Window.cs:210` 不再丢弃 base） | S | 无 |
| P0 | **Merge3 逐冲突块 Accept**（按 conflict marker 段切分，而非整侧 checkout） | 中（需解析 `<<<<<<< / ======= / >>>>>>>` 段并生成结果文本写回工作区 + `git add`） | M | 需 Base/结果模型 |
| P0 | **Merge3 可编辑结果文档 + Apply Changes**（对应 `RESOLVED` 语义） | 中（`TextField multiline` + 保存后 `git add`） | M | 同上 |
| P1 | **DiffViewer 忽略空白 + 并排/统一切换** | 中（并排需重排行布局；忽略空白只需 `git diff -w` 或解析层策略开关） | M | DiffRows/DiffViewer 重构 |
| P1 | **DiffViewer 行/块级 stage**（复用 `GitSession.UnstageHunk` + 行选择） | 中（gutter checkbox → 行集 → 生成子 patch） | M | GitPatchBuilder 支持行切片 |
| P1 | **hunk 级 Unstage 接入 DiffViewer** | 高（`GitSession.cs:1091-1095` 已实现，仅需在 `BuildHunkActions` 增加 `--cached` 视图分支） | S | DiffViewer 需区分 staged/unstaged diff 源 |
| P1 | **Diff 导航（Prev/Next change）** | 高（`DiffRow.HunkIndex` 已有，按 HunkHeader 行跳转 + 滚动） | S | DiffViewer 虚拟化（当前无虚拟化，跳转可靠 `ScrollView.scrollOffset`） |
| P2 | **Blame 作者着色 + 点击跳提交** | 高（`BlameLine.CommitId` 已有；着色可按 author 稳定 hash 取色） | S | 需 GraphTable 选中指定 commit 的 API |
| P2 | **Blame 行悬停 diff**（前后版本内容对比） | 中（需 `git show <sha>:<path>` 能力 + 单行 ByWord） | M | GitSession 增加 revision content 读取 |
| P2 | **Commit 页 Author 覆盖 + Renames 单独提交** | 中（`--author` 一行参数；renames 需两阶段 commit） | S-M | GitCommitTaskEx 参数扩展 |
| P2 | **Commit 页 Commit All 开关 + Ignored/Untracked 分区** | 中（需 status 分类更细：`GitStatusEntry` 已有 Untracked，缺 Ignored） | M | Api 层 `git status --ignored` |
| P3 | **拖放暂存 / Hover 图标 stage** | 低（UITK 无内建 DnD；hover 图标可仿 hover 高亮实现） | M-L | UITK 版本限制 |
| P3 | **行内 changed-line marker + stage 弹窗** | 低（Unity Editor 无编辑器 gutter 扩展点，只能在新窗口近似） | L | 需自定义绘制 |

---

## 7. 关键源码索引（便于复核）

| 主题 | 文件 |
|---|---|
| Commit 分区树 / NodeKind / DnD | `plugins/git4idea/backend/src/index/ui/GitStageTree.kt` |
| Commit 面板 + 错误文案 | `plugins/git4idea/backend/src/index/ui/GitStageCommitPanel.kt` |
| Commit 选项 UI | `plugins/git4idea/backend/src/checkin/GitCommitOptions.kt` |
| commit 参数映射 | `plugins/git4idea/backend/src/checkin/GitRepositoryCommitter.kt:118-127` |
| 模板 / 最近消息 | `plugins/git4idea/backend/src/commit/GitTemplateCommitMessageProvider.kt`、`GitRecentCommitsProvider.kt` |
| Stage 动作注册表 | `plugins/git4idea/backend/resources/intellij.vcs.git.backend.xml:437-532` |
| Diff viewer 三态 | `platform/diff-impl/src/com/intellij/diff/tools/simple/SimpleDiffTool.java`、`.../fragmented/UnifiedDiffTool.java`、`.../simple/ThreesideTextDiffViewerEx.java` |
| Diff 设置（highlight/ignore/context） | `platform/diff-impl/src/com/intellij/diff/tools/util/base/TextDiffSettingsHolder.kt`、`.../settings/DiffSettingsConfigurable.kt` |
| Diff 文案键 | `platform/diff-api/resources/messages/DiffBundle.properties:180-289` |
| Diff gutter 操作 | `platform/diff-impl/src/com/intellij/diff/util/DiffGutterRenderer.java`、`DiffGutterOperation.java` |
| Diff 导航动作 | `platform/diff-impl/src/com/intellij/diff/impl/DiffRequestProcessor.java:543-559` |
| 行级 stage（changelist） | `platform/vcs-impl/src/com/intellij/openapi/vcs/changes/actions/diff/lst/LocalTrackerDiffUtil.kt` |
| Stage 词级 diff / 链接面板 | `plugins/git4idea/backend/src/index/GitStageLineStatusTracker.kt:638-841` |
| 三路合并请求与终态 | `platform/diff-impl/src/com/intellij/diff/requests/TextMergeRequestImpl.java` |
| 三路合并 viewer 动作 | `platform/diff-impl/src/com/intellij/diff/merge/MergeThreesideViewer.java:301-397` |
| 合并取消/恢复确认 | `platform/diff-impl/src/com/intellij/diff/merge/MergeUtil.java:120-171` |
| 冲突工具窗 | `plugins/git4idea/backend/src/conflicts/GitConflictsView.kt`、`GitConflictsPanel.kt`、`GitConflictsUtil.kt`、`GitMergeHandler.java` |
| 合并窗口打开/回调/通知 | `plugins/git4idea/backend/src/conflicts/MergeConflictResolveUtil.kt` |
| Blame 数据 / 跳转 / tooltip | `plugins/git4idea/backend/src/annotate/GitFileAnnotation.java` |
| Blame 行内悬停 diff | `platform/vcs-impl/src/com/intellij/openapi/vcs/actions/InlineDiffFromAnnotation.java`、`AnnotateDiffOnHoverToggleAction.java` |
| Annotate 动作挂载点 | `platform/vcs-impl/resources/META-INF/VcsActions.xml:22-26` |

本仓库侧对应文件：`Editor/GitWindow.cs`（Commit 页 `2791-2886`、逻辑 `1447-1725`、文件右键 `1740-1818`、提交 diff `1846-1894`）、`Editor/Diff/DiffViewer.cs`、`Editor/Diff/DiffRows.cs`、`Editor/Diff/WordDiff.cs`、`Editor/Diff/Merge3Window.cs`、`Editor/GitSession.cs:930-995, 1064-1095`、`Editor/BlameWindow.cs`、`Editor/GitBlame.cs`、`Editor/GitExt/GitCommitTaskEx.cs`、`Editor/GitExt/GitPatchBuilder.cs`。
