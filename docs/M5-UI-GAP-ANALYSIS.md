# M5 · UI 交互差距矩阵与分级路线图（unity-git-bettergui vs Rebased / IntelliJ）

- 产出角色：synthesizer（t5）｜日期：2026-10-12
- 定位：把四路调研（VcsLog / Commit·Diff·Merge·Blame 语义、本仓库 UI 清单、Unity 2022.3 控件实测）
  合成为**一张可执行的差距矩阵 + 一条带依赖顺序的路线图**，作为 M6 及之后所有 UI 改造的任务书。
- 输入文档（本文件的所有结论均可回溯到这四份）：
  | 输入 | 文档 | 负责 |
  |---|---|---|
  | t1 JetBrains VcsLog 面板交互语义 | [jetbrains-vcslog-interaction-semantics.md](jetbrains-vcslog-interaction-semantics.md) | log-researcher |
  | t2 Commit / Diff / Merge / Blame 交互语义 | [M6-JETBRAINS-COMMIT-DIFF-MERGE-SEMANTICS.md](M6-JETBRAINS-COMMIT-DIFF-MERGE-SEMANTICS.md) | commit-researcher |
  | t3 本仓库 UI 功能清单与性能隐患 | [M5-REPO-UI-INVENTORY.md](M5-REPO-UI-INVENTORY.md) | repo-analyst |
  | t4 Unity 2022.3 控件实测 + Rebased 官方截图 | [M5-UNITY-UIELEMENTS-PROBE.md](M5-UNITY-UIELEMENTS-PROBE.md)、[screenshots/rebased-official-screenshot.png](screenshots/rebased-official-screenshot.png) | ui-prober |
- 源码基线：JetBrains 侧 = `D:\.cache\rebased-src`（IntelliJ Community shallow clone）；
  本仓库侧 = `E:\Users\30885\unity-git-bettergui` 当前工作区。所有「证据」列格式为 `文件:行号`。
- 图例：**已有** = 语义等价，无需工作；**部分** = 有雏形但语义/交互不完整；**缺失** = 无实现。
  另设**未接通** = 数据层已实现但 UI 从未调用（本仓库特有的"半成品"类别，优先级高于纯功能缺失）。

---

## 0. 执行摘要

1. **规模**：矩阵共收录 **116 个条目**。其中五张面板矩阵（Log 23 + Commit 17 + Diff 16 + Merge 21 + Blame 10 = **87 项**）
   与 t1/t2 的差距矩阵逐条对应，状态分布为 **已有 14 / 部分 15 / 缺失 53 / 未接通 3 / 不适用 2**
   （Log：2 已有 / 5 部分 / 16 缺失；Commit：2 / 4 / 10 / 1 不适用；Diff：2 / 5 / 8 / 1 未接通；
   Merge：5 / 4 / 11 / 1 未接通；Blame：1 / 0 / 9）；
   另有分支与窗口框架 10 项（部分 4 / 缺失 6）、性能硬伤 12 项、已实现未接通与死代码 7 项
   （其中 5 项与面板矩阵的 D12/M3/M7 重叠，单列是为了突出"性价比最高的一批"）。
2. **唯一真正的 P0 是性能，不是功能**：`GraphTable` 全量建行 + 全量重绘（`Editor/GraphTable.cs:114,119-153,247-310`）
   与 `BlameWindow` 每帧重建控件（`Editor/BlameWindow.cs:47-65`）是两个"打开就掉帧"级别的硬伤；
   前者在 `LoadHistory(200)`（`Editor/GitWindow.cs:2229`）的栅栏下只是卡顿，扩到 1000 行即不可用。
   **Unity 2022.3.22f1 实测确认 `MultiColumnListView` 可用**，因此 P0 的正路是把行虚拟化
   交给 UITK，而不是手写 `scrollOffset → [firstRow,lastRow]`——本仓库无需升级 Unity 版本。
3. **有 7 项"数据层已就绪、UI 只差接线"**（`GitSession.UnstageHunk`、`RunDiffUnified0Public`、
   `Merge3Window` 的 Base、`ResolveConflictDelete`、`PullRebase`、`WordDiff.BuildRichText`、
   `DiffFold` 展开）。这些是**性价比最高的一批**：单项工作量 S（半天到一天），但每项都直接消掉
   一个 JetBrains 侧的一等公民能力。
4. **Unity 2022.3 的控件短板无一构成阻塞**：10 个缺失控件（Toolbar 全家 9 个 + `PropertyField`）
   全部可用 `VisualElement` 手拼替代；真正受限的是**平台能力**而非控件——
   Unity Editor 没有编辑器 gutter 扩展点（⇒ blame/行内 VCS marker 只能做窗口近似）、
   UITK 2022.3 无内建拖放（⇒ JetBrains 的拖放暂存降级为 hover 图标 + 右键）。
5. **路线图分 5 级（S0-S4）**：S0 虚拟化地基（3 项，全部 P0）→ S1 未接通接线（7 项，S/M）→
   S2 高频功能缺口（筛选体系 / Diff 增强 / Merge3 三栏）→ S3 细节打磨（refs 分组、详情面板、
   键盘导航）→ S4 平台受限项与长期（列模型、DnD、编辑器 gutter）。
6. **总工作量估计**：S0 ≈ 11.5-17.5 人日，S1 ≈ 5-6.5 人日，S2 ≈ 21-32 人日，S3 ≈ 19-27 人日，
   S4 ≈ 16-22 人日。**S0+S1 合计约 2-3 周**即可把"可用性"拉到 JetBrains 的同一量级。

---

## 1. 差距矩阵（完整功能矩阵表）

> 每一行 = 一个能力点。`JetBrains 证据` 列给出对照来源，`本仓库证据` 列给出我方代码位置。
> 带 ★ 的项是"开关总则"（见 §5）要求必须落可回退开关的条目。

### 1.1 Log / 图谱面板（对应 t1，23 项；t1 原表 20 项，本条补齐键盘导航族的 3 项拆分）

| # | 能力 | 状态 | 本仓库证据 | JetBrains 证据 | 差距说明 |
|---|---|---|---|---|---|
| L1 | 行级虚拟化（只渲染可见行） | **缺失** | `Editor/GraphTable.cs:114`（全表高度）、`:119-153`（全表建 Label/VisualElement）、`:247-310`（全表重绘） | `ui/table/GraphTableModel.kt:46-48`（`getRowCount` 只返回计数） | 本仓库 O(N) 元素 × 每次 repaint；见 §2.1 |
| L2 | 行级 LRU 缓存 + 元数据预取窗口 | 缺失 | `Editor/GraphEngine/RowPrinter.cs:91-143`（一次构建全部行） | `graph/impl/print/PrintElementGeneratorImpl.kt:39,246-268,282`（`SLRUMap(100,200)`）；`GraphTableModel.kt:126-137`（预取 20/40 行） | 随 L1 一并解决 |
| L3 | per-cell graphWidth（行内槽位口径） | **已有** | `Editor/GraphEngine/RowPrinter.cs:66-71`；`Editor/GraphTable.cs:105-107,126` | `ui/render/GraphCommitCellUtil.kt:14-33` | 语义已移植，口径一致 |
| L4 | recommendedWidth 下限（图谱列不抖动） | 缺失 | 无（`graphWidthPx` 取全表最大行宽，`Editor/GraphTable.cs:103`） | `GraphCommitCellUtil.kt:14-33`（`min(MAX_GRAPH_WIDTH=6, recommendedWidth)` 下限） | 宽行把所有行文本推右 |
| L5 | 列模型（Author/Date/Hash 列）+ 列序持久化 + 动态列宽 | 缺失 | 单列 ScrollView（`Editor/GitWindow.cs:2756-2759`） | `ui/table/VcsLogGraphTable.java:322-342,484-551,603-620` | 2022.3 有 `MultiColumnListView`，见 §2.2 |
| L6 | hover 行背景 | 缺失 | `Editor/GraphTable.cs` 无 hover 态 | `VcsLogGraphTable.java:814-821` | 随虚拟化一并做（`PointerMoveEvent`） |
| L7 | 行型态着色（UNMATCHED 灰 / current-branch 底 / merge 灰） | 缺失 | 仅"选中行蓝底"（`Editor/GraphTable.cs:233-244,288-295`） | `VcsLogGraphTable.java:773-777`；`highlighters/CurrentBranchHighlighter.java:27-57`；`MergeCommitsHighlighter.java:20-27` | 需 refs→行映射 |
| L8 | 筛选器 chip（名称+值+箭头/关闭；Enter/Down/Delete） | 缺失 | 只有"按钮+菜单"（`Editor/GitWindow.cs:2646-2660`） | `util/ui/FilterComponent.java:77-128,199-220` | 2022.3 无 `Toolbar*`，需手拼，见 §2.3 |
| L9 | 文本筛选（regex / match-case / 历史 / 即输即筛 / 命中高亮） | 缺失 | `Editor/GraphTable.cs` 无任何文本输入（消息是只读 `Label`，`:134`） | `ui/filter/VcsLogClassicFilterUi.kt:223-311`；`ui/filter/TextFilterModel.kt:95-102`（text+hash 双过滤器） | 2022.3 `TextField` 可用，见 §2.3 |
| L10 | user / date / path(root+structure) 筛选 | 缺失 | 无 | `ui/filter/UserFilterPopupComponent.java`；`DateFilterPopupComponent.java:52-112`；`StructureFilterPopupComponent.java:372-501` | date/path 需 `git log --since/--until/-- path` |
| L11 | branch 多选 + `a..b` 区间 + 收藏 + recent | 部分 | 单选/不选（`Editor/GitWindow.cs:2551,2646-2714`）；落盘 key `kf.gitui.graph.filter`（`:2551`） | `ui/filter/BranchFilterPopupComponent.java:84-132,156-202` | 已有单选雏形与 EditorPrefs 形状 |
| L12 | graph options（排序类型 / LinearBek / FirstParent / No merges）+ 角标 | 缺失 | 无 | `ui/filter/VcsLogGraphOptionsChooserGroup.java:50-92` | No-merges 可先在内存过滤 |
| L13 | 空态分级（no commits / no commits matching / error）+ reset 链接 | 部分 | 单行 `graphStatus`（`Editor/GitWindow.cs:2450-2453,2754`） | `ui/frame/VcsLogMainGraphTable.java:50-87`；`VcsLogFilterUiEx.java:51-54` | 有状态文本，无分级与动作链接 |
| L14 | refs 分组（tracked 合并 / 当前分支优先 / detached HEAD 组） | 缺失 | `Editor/GraphTable.cs:159-182` 扁平 chip 列表 | `log/GitRefManager.kt:93-132`（`groupForTable`）、`:296-332`（tracked 合并） | `GitSession.LoadRefs()`（`Editor/GitSession.cs:348`）已有类型数据 |
| L15 | refs 多色标签图标 / 名称截断 / compact / 左对齐 / tooltip / 收藏 | 缺失 | `MakeRefChip` 四色实心 chip（`Editor/GraphTable.cs:159-182`），`DisplayName` 未截断 | `ui/render/LabelIcon.java:65-127`；`LabelPainter.java:162-173,319-332`；`SimpleRefGroup.kt:18-23` | 长分支名会撑破布局（t3 §1.2） |
| L16 | 长边开关 + `edgeWithArrowSize` 第二阈值 + 箭头 tooltip | 部分 | `RowPrinter.cs:36-45` 阈值一致；`Editor/GraphTable.cs:254-263` 画箭头 + 14×14 命中区 | `PrintElementGeneratorImpl.kt:44-51,214-235`；`GraphCommitCellController.java:140-170` | 判定已一致，缺开关与 tooltip；★（见 §5） |
| L17 | 几何命中（节点圆 / 边线段距离） | 部分 | 14×14 矩形近似（`Editor/GraphTable.cs:50-55`） | `SimpleGraphCellPainter.kt:59-77,111-123` | 矩形够用，精度可后置 |
| L18 | Changes to parent N 数据模型 + 父分组树 | **已有** | `Editor/GitWindow.cs:2512-2527`；`Editor/ChangesTree.cs:96-101,182-189` | `ui/frame/VcsLogAsyncChangesTreeModel.kt:205-257`；`VcsLogChangesTreeComponents.kt:46-53` | 语义同构（含 "✓ no merge conflicts"） |
| L19 ★ | SHOW_CHANGES_FROM_PARENTS 开关 + changes 上限 + 多选详情 | 缺失 | 始终显示父分组，无上限（`Editor/GitWindow.cs:2512-2527`） | `VcsLogAsyncChangesTreeModel.kt:83-90,137-145`；`details/CommitDetailsListPanel.kt:107-150` | 大 merge 会一次性渲染全部父 diff |
| L20 | 详情内容（hash+author+签名 / branches vs tags / containing branches / root 色块 / hash 链接） | 缺失 | 仅 `detailText` 一段纯文本（`Editor/GitWindow.cs:2492,2774`） | `ui/details/commit/CommitDetailsPanel.kt:56-115,203-319` | containing branches 需 `git branch --contains` |
| L21 | 键盘导航（↑↓/Home/End/PageUp/PageDown） | 缺失 | `Editor/GraphTable.cs:77-89` 仅鼠标点击 | `VcsLogGraphTable.java:626-658` | 2022.3 `KeyDownEvent` / `NavigationMoveEvent` 均可用 |
| L22 | speed search / Ctrl+C 复制 / Ctrl·Shift 多选 | 缺失 | `Select` 单选（`Editor/GraphTable.cs:184-195`） | `ui/table/VcsLogSpeedSearch.java:23-73`；`VcsLogGraphTable.java:689-709` | 多选是 L19 多选详情的前置 |
| L23 | 选中恢复（刷新后按 commit 恢复）+ 导航历史（前进/后退）+ Go to hash/ref 弹窗 | 缺失 | 无（`RefreshData` 后选中丢失） | `VcsLogGraphTable.java:304-307,866-869`；`VcsLogUiUtil.java:115-123`；`actions/GoToHashOrRefPopup.java:57-134` | 导航历史需一个 query place 栈 |

### 1.2 Commit 面板（对应 t2，17 项）

| # | 能力 | 状态 | 本仓库证据 | JetBrains 证据 | 差距说明 |
|---|---|---|---|---|---|
| C1 | staged/unstaged 分区 + 勾选暂存 | **已有** | `Editor/GitWindow.cs:2806-2827` + `ChangesTree(Mode.Checkable)` | `index/ui/GitStageTree.kt:121-128` | 勾选=暂存语义已对齐 |
| C2 | 五分区（+Conflicts/Untracked/Ignored） | 部分 | 只有 Staged / Changes 两个 Foldout（`Editor/GitWindow.cs:2806-2827`） | `GitStageTree.kt:426-457`（`sortOrder` 五 kind） | `GitStatusEntry.Ignored/Untracked` 属性已存在（`Editor/Api/Api/Git/GitStatusEntry.cs:153-154`）但 `git status` 未带 `--ignored`（`GitStatusTask.cs:19`） |
| C3 | Conflicts 节点 + "Resolve Conflicts" 链接 + 冲突类型灰字 | 缺失 | 仅顶栏红色徽标（`Editor/GitWindow.cs:2590-2595`） | `GitStageTree.kt:312-315,332-346`；`GitConflictsUtil.kt:86-101`（7 种冲突类型） | `LoadConflictBlobs` 的 `hasOurs/hasTheirs` 已算未用（`Merge3Window.cs:210`） |
| C4 | Hover 图标 stage/unstage（无需右键） | 缺失 | 无 | `GitStageTree.kt:87-100`（`GitStageHoverIcon`） | 2022.3 可仿 hover 高亮实现，见 §2.4 |
| C5 | 拖放暂存（Unstaged → Staged） | 缺失 | 无 | `GitStageTree.kt:377-423`（`MyDnDSupport`） | **平台受限**：UITK 2022.3 无内建 DnD，见 §2.4 |
| C6 | Amend / Sign-off / No-verify | **已有** | `Editor/GitWindow.cs:2859-2861` + `GitCommitTaskEx.cs:35-38` | `GitRepositoryCommitter.kt:119-123` | 缺 signoff 的 tooltip 签名预览 |
| C7 | Author 覆盖（`--author=`）+ 与 config 不一致黄警告 | 缺失 | 无 | `GitCommitOptions.kt:91,239-252`；`GitRepositoryCommitter.kt:125` | 数据层只差一个参数 |
| C8 | Author-Date 覆盖（`--date`） | 缺失 | 无 | `GitCommitOptions.kt:54-66`；`GitRepositoryCommitter.kt:126` | 同上 |
| C9 | Renames 单独提交 | 缺失 | 无 | `GitCommitOptions.kt:101-104,229-237` | 需两阶段 commit |
| C10 | Commit All 开关（无 staged 时直接提交全部 tracked） | 缺失 | 提交按钮只校验摘要非空（`Editor/GitWindow.cs:1622-1629`） | `GitStageCommitPanel.kt:107-116`；`GitStageCommitWorkflowHandler.kt:77-80,112-117` | 与 C2 的 tracked 分类耦合 |
| C11 | Root inclusion（多仓库） | 缺失 | 无 | `GitStageRootInclusionModel.kt` | 本仓库单仓库假设，列为不适用 |
| C12 | 模板自动加载 + 变更时刷新编辑器 | 部分 | 手动下拉（`Editor/GitWindow.cs:1450-1506`） | `commit/GitTemplateCommitMessageProvider.kt:16-64` | 已有 `commit.template` 读取（t3 §1.1） |
| C13 | 最近消息（按当前用户 / 未发布过滤） | 部分 | `sessionMessages` + `RecentMessages(5)`（`Editor/GitWindow.cs:1457-1477`） | `commit/GitRecentCommitsProvider.kt:142-184` | 无用户/未发布过滤 |
| C14 | 错误文案按 6 种组合精细分档 | 部分 | 只有 `CommitNothingStaged` / `CommitConflictInProgress`（`Editor/GitWindow.cs:1680-1683`） | `GitStageCommitProgressPanel.kt:139-149` | I18n 键已可扩 |
| C15 | GPG / pinentry 失败特化提示 | 部分 | `GitSession.DetectGpgError` 子串探测（`Editor/GitWindow.cs:1718-1719`；`Editor/GitSession.cs:500-505`） | `GitRepositoryCommitter.kt:134-191`（`GitGpgProblemDetector` / `GitPinentryProblemDetector`） | pinentry 分支未区分 |
| C16 | 右键：intent-to-add / Stash files / Show staged / 三版比较 / Create patch | 缺失 | 只有 Stage/Unstage/Discard/Open/Copy Path/Blame（`Editor/GitWindow.cs:1740-1818`） | `intellij.vcs.git.backend.xml:447,460-465,466,504,513-514` | intent-to-add 与 Create patch 成本低 |
| C17 | Changelist（多变更列表） | 不适用 | 单列表 | 平台 `LocalChangeList` 体系 | ROADMAP 非目标明确不做 |

### 1.3 Diff Viewer（对应 t2，16 项）

| # | 能力 | 状态 | 本仓库证据 | JetBrains 证据 | 差距说明 |
|---|---|---|---|---|---|
| D1 | unified 单栏 + 行级底色 + 词级高亮 | **已有** | `Editor/Diff/DiffViewer.cs:165-219`；`Editor/Diff/DiffRows.cs:161-202` | `UnifiedDiffTool.java`；`DiffBundle.properties:194` | 词级高亮已接入（t3 §4.1 修正了任务书假设） |
| D2 | 并排（side-by-side）视图 + 视图切换 | 缺失 | `DiffViewer.cs:9-19` 注释明说 unified 单栏 | `tools/simple/SimpleDiffTool.java`；`actions.xml:44-46,52-53` | 2022.3 可用 `TwoPaneSplitView` 拼，见 §2.5 |
| D3 | 三栏 diff（HEAD / staged / local） | 缺失 | 无 | `ThreesideTextDiffViewerEx.java`；`GitStageCompareThreeVersionsAction.kt:41-50` | 与 D12 的 `--cached` 视图同一地基 |
| D4 | 忽略空白（Trim / Ignore / +empty lines / formatting） | 缺失 | 无 | `DiffBundle.properties:276-282`；`comparison/ComparisonPolicy.kt:4-8`；`TextDiffViewerUtil.java:390-396` | 最低成本 = `git diff -w` 走参数 |
| D5 | Highlighting policy 切换（Lines/Words/Split/None） | 部分 | 仅 Words 固定（`Editor/Diff/WordDiff.cs`） | `DiffBundle.properties:270-275`；`TextDiffSettingsHolder.kt:46` | 默认 BY_WORD 已一致 |
| D6 | 上下文行数 1/2/4/8/关闭 + 折叠展开 | 部分 | `DiffRows.cs:107-138` 硬折叠 `MaxFileRows=400`，且 **Fold 行不可展开**（`DiffViewer.cs:192-213` 只设样式） | `TextDiffSettingsHolder.kt:30-31`；`TextDiffViewerUtil.java:438-469` | **文案与行为不符**（t3 §1.6.2） |
| D7 | gutter 行号（old/new 双列） | 部分 | 单列（`DiffViewer.cs:242-255`） | `DiffLineNumberConverter.java` | — |
| D8 | gutter 图标操作（可点击 + tooltip + 修饰键变体） | 缺失 | 无 | `util/DiffGutterRenderer.java:17-73`；`DiffGutterOperation.java:14-102` | 与 D13 同一入口 |
| D9 | 导航 Prev/Next change + GoToChange popup + Prev/Next file | 缺失 | 无 | `impl/DiffRequestProcessor.java:543-559` | `DiffRow.HunkIndex` 已有，成本 S |
| D10 | 同步滚动 / 对齐变更模式 | 缺失 | 无 | `TextDiffViewerUtil.java:405-436` | 并排视图的前置 |
| D11 | hunk 级 Stage / Revert | **已有** | `DiffViewer.cs:128-148`；`GitSession.cs:1064-1081`；`GitExt/GitPatchBuilder.cs` | —（平台走 `git apply` 封装） | 无上下文 hunk 已禁用（`DiffViewer.cs:133`） |
| D12 | hunk 级 Unstage（`--cached -R`） | **未接通** | `GitSession.cs:1091-1095` 已实现，`DiffViewer.cs:125-127` 明说不做 | — | 数据层就绪，只差 UI 分支 |
| D13 | 行/块级「纳入提交 / 排除提交」checkbox | 缺失 | 无 | `vcs-impl/.../diff/lst/LocalTrackerDiffUtil.kt:326-350,619-700`；`VcsActions.xml:445-450` | **JetBrains 最强差异点**；需 `GitPatchBuilder` 行切片 |
| D14 | 编辑器内 changed-line marker + stage 弹窗 | 平台受限（不做） | 无 | `LineStatusTrackerMarkerRenderer.kt:81-90`；`GitStageLineStatusTracker.kt:825-841` | **平台受限（2026-10 复核）**：Unity 2022.3 的 `UnityEditor` 无代码编辑器 gutter/marker 扩展点。其"逐行 stage"的功能价值已由 S4-1/D13 在 DiffViewer 内覆盖（同窗口逐行勾选 + apply），差的只是"在代码编辑器里"这个位置 |
| D15 | diff 内三版比较 + 从 diff 应用 staged/unstage/revert | 缺失 | 无 | `GitStageLineStatusTracker.kt:854-884` | 依赖 D3 |
| D16 | 二进制 / 错误 / 加载中 / 文件过大 卡片态 | 部分 | 仅 Binary 行（`DiffViewer.cs:204-206`） | `UnifiedDiffPanel.java:21-70` | — |

### 1.4 Merge3 三路冲突（对应 t2，21 项）

| # | 能力 | 状态 | 本仓库证据 | JetBrains 证据 | 差距说明 |
|---|---|---|---|---|---|
| M1 | 冲突文件列表 + 选择 | **已有** | `Editor/Diff/Merge3Window.cs:88-99` | `conflicts/GitConflictsPanel.kt:52` | 扁平 ListView |
| M2 | Ours / Theirs 两栏 + 词级高亮 | **已有** | `Merge3Window.cs:102-118,233-268` | — | 自研 `WordDiff.Compare` 按行号配对 |
| M3 | **Base 第三栏** | **未接通** | `GitSession.cs:930-935` 加载了 Base，`Merge3Window.cs:210` `out _` 丢弃 | `diff-impl/.../requests/TextMergeRequestImpl.java:50-51,66-71` | 数据在手，纯 UI（S） |
| M4 | 可编辑合并结果文档（output content） | 缺失 | 无 | `TextMergeRequestImpl.java:24-25,105-107` | 2022.3 `TextField multiline` 可做 |
| M5 | **逐冲突块 Accept Left/Right** | 缺失 | 仅整侧（`Merge3Window.cs:283-312` / `GitSession.cs:960-967`） | `diff-impl/.../merge/MergeThreesideViewer.java:301-354` | 需解析 `<<<<<<< / ======= / >>>>>>>` 段 |
| M6 | 整侧接受（`checkout --ours/--theirs` + add） | **已有** | `GitSession.cs:960-967` | `GitMergeHandler.java:78-100` | — |
| M7 | 删除侧冲突（对侧已删除）处理 | 部分 | `GitSession.cs:970-975` `ResolveConflictDelete` 已实现，UI 未接 | `GitConflictsUtil.kt:89-101` | 未接通 |
| M8 | rebase 时 Ours/Theirs 语义对调 | **已有** | `Merge3Window.cs:114-115`（标签对调） | `GitMergeHandler.java:171-177` | 执行侧仍按 git 语义（`:288-290` 注释自认） |
| M9 | Abort merge / Abort rebase | **已有** | `Merge3Window.cs:152-166` | — | — |
| M10 | Continue rebase | **已有** | `Merge3Window.cs:168-178` | — | — |
| M11 | Continue merge（读 MERGE_MSG 预填） | 部分 | `GitWindow.cs:1660-1677` 放行提交但不预填消息 | `GitMergeCommitMessagePolicy.kt` / `GitMergeCommitMessageReader.kt` | — |
| M12 | 部分解决确认（"Apply changes and mark resolved"） | 缺失 | 无 | `MergeThreesideViewer.java:356-397`；`DiffBundle.properties:382-385` | 依赖 M4/M5 |
| M13 | Cancel 时「恢复原始冲突内容」确认 | 缺失 | Abort 直接 `merge --abort`（`Merge3Window.cs:152-166`） | `diff-impl/.../merge/MergeUtil.java:158-171` | — |
| M14 | Cancel 前「丢弃未保存改动」确认 | 部分 | 有通用 abort confirm（`Merge3Window.cs:155-157`） | `MergeUtil.java:144-156`；`DiffBundle.properties:247-248` | 文案非专用 |
| M15 | 冲突操作锁（并发互斥） | 缺失 | 无 | `GitConflictsUtil.kt:20-22` | 与后台轮询叠加时重要 |
| M16 | 已开合并窗口再次触发时前置聚焦 | 缺失 | 无 | `MergeConflictResolveUtil.kt:62,127-132` | EditorWindow 已有 `Focus()`，成本 S |
| M17 | 编辑器内冲突通知条（含 resolve 链接） | 缺失 | 无 | `MergeConflictResolveUtil.kt:165-240` | 可用 Unity `NotificationItem` 近似 |
| M18 | 冲突失效检测（外部 git 使冲突消失时通知） | 缺失 | 无 | `GitMergeHandler.java:191-208` | — |
| M19 | 自动应用非冲突变更 | 不适用 | 无 | `TextDiffSettingsHolder.kt:35`；`DiffSettingsConfigurable.kt:57-59` | ROADMAP 非目标（不自研 3-way 合并引擎），见 §7-3 |
| M20 | 冲突列表目录分组 / Group By | 缺失 | 扁平路径（`Merge3Window.cs:88-99`） | `GitConflictsPanel.kt:231-235` | 可复用 `ChangesTree.Group`（`ChangesTree.cs:210-264`） |
| M21 | ‹› 文件导航 | **已有** | `Merge3Window.cs:133-136,276-281` | — | — |

### 1.5 Blame（对应 t2，10 项）

| # | 能力 | 状态 | 本仓库证据 | JetBrains 证据 | 差距说明 |
|---|---|---|---|---|---|
| B1 | 逐行 blame 数据（提交/作者/行号/内容/未提交标记） | **已有** | `Editor/GitBlame.cs:5-84` | `annotate/GitFileAnnotation.java:356-410` | — |
| B2 | 作者着色 | 缺失 | `Editor/BlameWindow.cs:47-65` 无任何颜色 | `vcs-impl/.../annotate/TextAnnotationPresentation.java:26-33` | 可按 author 稳定 hash 取色 |
| B3 | aspect 显隐（Revision / Date / Author） | 缺失 | 固定四列（`BlameWindow.cs:57-62`） | `GitFileAnnotation.java:84-128` | — |
| B4 | tooltip（hash 链接 + author + date + path + message） | 缺失 | 无 tooltip | `GitFileAnnotation.java:184-205` | 2022.3 `VisualElement.tooltip` 可用 |
| B5 | 点击 revision 跳提交 / Log | 缺失 | 无 | `GitFileAnnotation.java:256-284` | 需 GraphTable "选中指定 commit" API |
| B6 | 行悬停行内 ByWord diff | 缺失 | 无 | `vcs-impl/.../actions/InlineDiffFromAnnotation.java:96-227` | 需 `git show <sha>:<path>` 能力 |
| B7 | blame 作为编辑器 gutter 模式 | 缺失（平台受限） | 独立 IMGUI 窗口（`BlameWindow.cs:12-26`） | `VcsActions.xml:22-26` | Unity 无编辑器 gutter 扩展点，见 §2.6 |
| B8 | 对指定 revision blame（Annotate Revision） | 缺失 | 只对工作区文件（`GitWindow.cs:1808-1817`） | `AnnotateRevisionAction.java:31-34` | — |
| B9 | `-w` / `-M` 选项 | 缺失 | 无 | git4idea `GitAnnotationProvider` | `GitBlameTask` 参数扩展 |
| B10 | 虚拟化列表 | **缺失（P0）** | `BlameWindow.cs:54-64` 每帧 `foreach` 重建 4 个 `GUILayout` | — | 千行文件 = 4000 控件/帧，见 §2.1 |

### 1.6 分支面板 / 远程 / 窗口框架（t3 补充，10 项）

| # | 能力 | 状态 | 本仓库证据 | 对照来源 | 差距说明 |
|---|---|---|---|---|---|
| F1 | Push/Fetch/Merge/Rebase 异步化 | 部分（阻塞） | `Editor/BranchesPanel.cs:397-405` `RunOp` 同步执行 | 本仓库自家目标（`GitWindow.cs:2255-2334` 已全异步） | **自相矛盾**：网络操作卡 UI 线程（t3 P5） |
| F2 | Stash 列表与管理 | 缺失 | 无 | `intellij.vcs.git.backend.xml:466,504` | ROADMAP 未列入 M6，需评审 |
| F3 | 双分支互比（Compare two branches） | 部分 | 只支持 vs current（`BranchPopups.cs:72`） | `GitBranchesTreeModel` | — |
| F4 | Remote prune / 远程批量管理 | 缺失 | `RemoteManagerWindow.cs:46` 仅 IMGUI 基础管理 | git4idea remote 面板 | 先迁 UITK |
| F5 | Submodule UI | 缺失 | 无 | git4idea submodule | Unity 工程常用，建议进 M6 |
| F6 | LFS UI | 缺失 | 无 | git4idea lfs | 大 Asset 工程相关 |
| F7 | Tab 仅 2 个（Log / Commit），无第 3 面板 | 部分 | `Editor/GitWindow.cs:2624-2625` | Rebased 官方截图：Log 位于主编辑器区标签页 | 冲突工具窗/Stash 需新 Tab 或窗口 |
| F8 | 工具窗 dock 化 / 布局持久化 | 缺失 | 分割位置不持久化（t3 §1.1） | IntelliJ toolwindow | — |
| F9 | 设置页（GPG / 模板路径 / 图形选项） | 缺失 | 无 | `DiffSettingsConfigurable.kt` 等 | 开关总则可先用 EditorPrefs（§5） |
| F10 | Project 窗口资产状态图标（支柱四） | 部分 | ROADMAP §2 #7 列目标，未在 UI 清单出现 | Unity 特有（JetBrains 无此层） | 属 M4/M6 范围，本矩阵不展开 |

### 1.7 性能硬伤（t3，8 项；与上面的状态列独立，属"正确性/可用性"维度）

| # | 硬伤 | 证据 | 量化 | 状态 |
|---|---|---|---|---|
| P0-a | GraphTable 无虚拟化 | `Editor/GraphTable.cs:114,119-153,247-310`；`Editor/GraphEngine/RowPrinter.cs:91-143` | n=200 ⇒ ~202 VisualElement + 200 Label + R refs chip，4400px 内容高；每次重绘 ~400-800 个 Painter2D 图元；`Select(row)` = O(200) 样式写入 + 全表重绘 | **P0** |
| P0-b | BlameWindow IMGUI 无虚拟化 | `Editor/BlameWindow.cs:47-65` | 千行文件 = 每帧 4000 个 `GUILayout` 控件；无 loading 态（首帧空白） | **P0** |
| P0-c | `arrowHits` 只在 `SetData` 清空 | `Editor/GraphTable.cs:109` vs `:261` | 重绘累积无上限 ⇒ 内存单调增长 + 命中判定退化 | **P0（新发现 bug）** |
| P1-a | ~~`GetFingerprint()` 在主线程~~ **已基本解决（2026-10-12 复核修正）** | 高频路径已在后台：`Editor/GitWindow.cs:2621`（`Task.Run`）→ `:2626`；`fix(poll)` 改造时已搬走，注释明写"绝不阻塞主线程"。仅剩 `Editor/GitWindow.cs:2513` 一次性初始化在主线程 | 该次为打开窗口时一次（收 refs 元数据），阻塞量级为毫秒；且它必须先完成以建立 `lastFingerprint` 基准，提前延后反而破坏首轮刷新 | 已解决 |
| P1-b | DiffViewer 全量建行无虚拟化 | `Editor/Diff/DiffViewer.cs:96-112` | 万行 diff ⇒ 4 万 VisualElement | P1 |
| P1-c | BranchesPanel `Rebuild()` 全量 Clear+重建 | `Editor/BranchesPanel.cs:114` | 选中一行即重建全部行（含回调重挂） | P1 |
| P1-d | `IsRendered()` 语义不完整 | `Editor/GitWindow.cs:2238-2246`（注释自认） | 遮挡/最小化仍每 1.5s 跑 git | P1 |
| P2-a | 引擎分配（`GetParentNodes`/`GetChildNodes` 每次 `new List`；`EdgesInRow.RemoveAll`；RowPrinter 每行 List） | `Editor/GraphEngine/GraphLayout.cs:63`；`EdgesInRow.cs:50`；`RowPrinter.cs` | 200 节点数百次小 List；在途边多时 O(n²) | P2 |
| P2-b | `LoadHistory(200)` 硬编码、无分页/无限滚动 | `Editor/GitWindow.cs:2229`；`GitSession.cs:141-187` | >200 提交看不到更早历史；分支筛选是全量拉 + 内存过滤 | P2 |
| P2-c | `WordDiff` LCS 全矩阵 | `Editor/Diff/WordDiff.cs:160` | 256×256 ≈ 260KB/行对 | P2 |
| P2-d | I18n 缺失键每次 `Debug.LogWarning` | `Editor/I18n/I18n.cs:387-392` | 拼错键即每帧告警刷屏 | P2 |
| P2-e | `ChangesTree.Emit` 每层扫全目录集 | `Editor/ChangesTree.cs:246-259` | 深路径 Unity 工程分组劣化 | P2 |

### 1.8 已实现未接通 / 死代码（t3 §4.2，7 项——**性价比最高的一批**）

| # | 项 | 证据 | 缺失的那一半 | 状态 |
|---|---|---|---|---|
| U1 | hunk 级 Unstage（`--cached -R`） | `Editor/GitSession.cs:1091-1095` | `DiffViewer.cs:125-127` 明说不做；需 `--cached` 视图来源 | **未接通** |
| U2 | `RunDiffUnified0Public()`（U0 无上下文 diff） | `Editor/GitSession.cs:1110-1117` | UI 无调用方 | 未接通 |
| U3 | Merge3 Base 第三栏 | `Editor/GitSession.cs:930-935` + `Merge3Window.cs:210` `out _` | 三栏 UI | 未接通 |
| U4 | `ResolveConflictDelete(path, keptSide)` | `Editor/GitSession.cs:970-975` | Merge3Window 只用 `AcceptConflictSide` | 未接通 |
| U5 | `PullRebase(remote, branch)` | `Editor/GitSession.cs:1037` | BranchesPanel 的 Update 走 `Pull()` | 未接通 |
| U6 | `WordDiff.BuildRichText()` | `Editor/Diff/WordDiff.cs:202-219` | 零调用方（仅 `GitWindow.cs:601-604` 冒烟断言） | 死代码/重复实现 |
| U7 | `DiffFold` "click to expand" | `Editor/Diff/DiffRows.cs:40`；`DiffViewer.cs:192-213` | 未挂点击事件 | 文案与行为不符 |

---

## 2. Unity 2022.3 控件实测结论表

> 依据 [M5-UNITY-UIELEMENTS-PROBE.md](M5-UNITY-UIELEMENTS-PROBE.md)（Unity 2022.3.22f1 全程序集反射，
> 64 探测 / 54 可用 / 10 缺失）。本节回答每一个问题：**这项差距在 2022.3 下能不能实现？替代方案是什么？**

### 2.1 虚拟化与大数据列表（对应 L1/L2/P0-a/P0-b/P1-b）

| 需求 | 2022.3 可用控件 | 能否实现 | 替代方案 / 备注 |
|---|---|---|---|
| Log 表格行虚拟化 + 多列 | ✅ `MultiColumnListView` + `Columns` + `Column` + `.columns` | **能，且是正路** | `itemsSource = List<GitLogEntry>`；`graphColumn` 降级为 cell 级 `generateVisualContent` 渲染器；`RowPrinter`（纯数据层）原样复用，改造边界 = `GraphTable` + `GitWindow.BuildLogPage()`（`GitWindow.cs:2747-2761`） |
| 固定行高 / 回收 | ✅ `BaseVerticalCollectionView.fixedItemHeight` + `virtualizationMethod` | 能 | ChangesTree 已证明本仓库可用（`ChangesTree.cs:64-73`） |
| Blame 千行列表 | ✅ `ListView` + `fixedItemHeight` | **能** | 从 IMGUI 整体迁 UITK；顺带补 loading 态与 tooltip（B4） |
| Diff 万行 | ✅ `ListView` | 能 | 与 Blame 同一模式；注意行高需按内容测量（`DiffRows` 行类型异质） |
| 树形虚拟化 | ✅ `TreeView` / `MultiColumnTreeView` | 能 | 后者可做 M20 的冲突目录分组 |
| ⚠️ `VisualElement.dataSource` | ❌ 缺失（2023+） | — | 用 `ListView.itemsSource` / 列绑定 |
| ⚠️ `TreeView.viewRequest` | ❌ 缺失（2023+） | — | 2022.3 用 `SetRootItems` / `TreeViewItemData`（ChangesTree 已在用） |

**结论：S0 全部可做，无一项需要升级 Unity。**

#### 2.1.1 S0-1 实施约束（captain 交叉校验，2026-10-12）

> 矩阵初稿的 S0-1 写法是「messageColumn → MultiColumnListView + graphColumn 降为 cell 级渲染器」。
> 该方案是整条路线图的核心支柱，故由 captain 派 log-researcher 从 JetBrains 侧独立交叉校验
> 三个结构性问题。结论：**方案成立**，但有三条必须遵守的实施约束 + 一条列对齐决策。
> 完整校验过程见 [M5-S0-1-IMPLEMENTATION-CONSTRAINTS.md](M5-S0-1-IMPLEMENTATION-CONSTRAINTS.md)。

1. **可见行区间由渲染层自己算，数据层不告知**（支持，无分歧）。
   cell 渲染器入口签名只收 `row/column`，无任何 visibleRange 参数
   （`GraphCommitCellRenderer.kt:66-82`）；可见区间是渲染层用 Swing viewport 自己算的
   （`VcsLogGraphTable.java:251/643/832` 三处 `ScrollingUtil.getVisibleRows(this)`，
   `:828-844` `viewportSet` 挂 viewport change listener）。数据层唯一"感知区间"之处是
   **预取/追加翻页**而非渲染（`GraphTableModel.kt:63-65` 的 `requestMore`、
   `:126-137` 的 20/40 行 metadata 预热）。
   → UITK 的 `MultiColumnListView` 内部自己算可见区间并只 `bindItem` 可见行，**与之同构**，
     我方 cell 渲染器同样只需要 row index。

2. **cell 渲染器拿得到 row index，且比 JetBrains 更省**（支持，且强于原假设）。
   JetBrains 的数据链是「row → `VcsLogColumn.getValue(model,row)` →
   组装 `GraphCommitCell.RealCommit(..., printElements, ...)`（`GraphCommitCell.kt:15-24`）→
   `getTableCellRendererComponentImpl(..., row, column)`」，row index 一路显式传递，
   渲染器自身不持有行号。
   → 我方 `bindItem` 签名就是 `Action<VisualElement, int>`（element, index），
     `RowPrinter.GetNodesInRow(index) / GetEdgesInRow(index) / RowWidth(index)` 直接可取，
     **无需为每行构造 value 对象**（JetBrains 的 cell value 里塞的是 printElements 集合）。

3. **长边在 cell 级绘制下本来就是断续的——这是 JetBrains 的既定设计，不是缺陷**（修正认知）。
   `PrintElementGeneratorImpl.kt:126-173`：每行只生成本行节点 + 本行在途边，长边中部
   **不生成绘制元素**；`SimpleGraphCellPainter.kt:147-170` 也只画 `rowCenter ± rowHeight`。
   跨行的长边靠**两端箭头**表达方向（`:214-235`，`LONG_EDGE_SIZE=30` 时只在 `up+1` 行画
   向下箭头、`down-1` 行画向上箭头，中部 28 行什么都不画）。这是"可读性换性能"的既定取舍。
   → 我方 `GraphTable.cs:247-277` 从"本行中心画到邻行中心"等价于 JetBrains 的
     `y2 = rowCenter ± rowHeight`，**语义一致，迁移时保留即可**，不必追求视觉连续。
   → 但**槽位连续性必须保留**：长边中部虽不画，槽位仍占位（`RowPrinter.cs:121-138`
     注释已写明 Hidden 行"不产出绘制元素"但槽位保留），否则中间行泳道宽度会塌。
     这一点 `RowPrinter` 已正确处理，改造时不得破坏。

**由此产生的实施约束（已追加进 S0-1 验收）**：

- **列对齐**：JetBrains 用 `appendTextPadding(graphWidth)`
  （`GraphCommitCellRenderer.kt:238/242/345`）实现**每行不同的缩进**；而
  `MultiColumnListView` 的 `Column` 是**整列统一宽度**，做不到 per-row 缩进。
  两条路：(a) 图谱列固定宽度 = 全表 `maxWidth`（`GraphTable.cs:103` 已有全局宽度概念），
  牺牲 per-cell 压缩；(b) **图谱与消息合并为同一 cell**（cell 内嵌 `Row` =
  图谱 `VisualElement` + `Label`），`Column` 只作行容器。
  建议 (b)：与 JetBrains"同格"理念一致（`GraphTable.cs:9-11` 类注释），
  且 `fixedItemHeight` 统一行高天然满足对齐，还顺带保留 per-row 缩进能力。
  **→ 2026-10-14 仓库作者拍板：采用 (a) 固定宽度图谱列**（否决建议 (b)，
  知情接受"消息被最宽行推右"的代价；保留独立列头利于 S4-4）。
 详见 [M5-S0-1-CONTRACT.md](M5-S0-1-CONTRACT.md) §2/§8。

- **数据层窗口化是并行的第二个 P0**：`WindowedVcsCommitsDataModel.kt:19-57` 是 JetBrains 对
  "只加载可见窗口数据"的又一实现（`requestData(commits)` 按 CommitId 窗口请求、
  `dataStore.keys.retainAll` 淘汰）。我方 `git log` 是一次性取全部
  （`GitWindow.cs:2229 LoadHistory(200, ...)`）。只做 UI 虚拟化**不解决数据层全量**；
  但 200 行上限下 UI 虚拟化已能把卡顿从"必现"降到"可接受"，数据层窗口化可延后到 S4-8。

### 2.2 顶栏 / 工具条 / 筛选器（对应 L5/L8/L9/L10/F9）

| 需求 | 2022.3 状态 | 能否实现 | 替代方案 |
|---|---|---|---|
| 工具条容器 | ❌ `Toolbar` 缺失 | 能（手拼） | `VisualElement` + `flexDirection.Row` + padding——本仓库 `toolbar` 已是这么做的（`GitWindow.cs:2565-2596`） |
| 搜索框 | ❌ `ToolbarSearchField` 缺失 | 能（手拼） | `TextField` + 左侧 `Label("🔍")` + 自绘清除 `Button("×")`；**无原生 placeholder API**，需绝对定位半透明 `Label` 模拟 |
| 下拉菜单按钮 | ❌ `ToolbarMenu` 缺失 | 能 | `Button` + `GenericMenu`（`GitWindow.cs:2646-2660` 已是该模式） |
| 筛选 chip（名称+值+箭头/关闭） | ❌ `ToolbarBreadcrumbs` 缺失 | 能（手拼） | `Label` + `Button("×")` 序列；t1 已明确 **VcsLog 没有 breadcrumbs 组件**，chip 当前值汇总即其等价物 |
| 日期选择 | ❌ 无日期控件 | 能 | 三个快捷 `Button`（最近一天/一周）+ `TextField` 手输 ISO 日期 |
| 多列表格（Author/Date/Hash） | ✅ `MultiColumnListView` | 能 | 列宽估算封顶（对齐 `VcsLogGraphTable.java:484-551`） |
| 设置页字段绑定 | ❌ `PropertyField` / `InspectorElement` 缺失 | 能（手拼） | `Label` + 控件逐行手写；短期用 EditorPrefs + 工具条菜单承载开关（§5） |

### 2.3 交互事件（对应 L6/L16/L17/L21/B4）

| 需求 | 2022.3 状态 | 能否实现 |
|---|---|---|
| hover 行背景 / hover 图标 stage（C4） | ✅ `PointerMoveEvent` / `PointerLeaveEvent` + 样式 | 能；BranchesPanel 已有 hover 先例（`BranchesPanel.cs:195-225`） |
| 键盘导航（↑↓/Home/End/PageUp/Down） | ✅ `KeyDownEvent` + `NavigationMoveEvent` | 能；`MultiColumnListView.selectedIndicesChanged` 可直接挂 |
| 箭头/边几何命中 | ✅ `generateVisualContent` + 自绘命中区 | 能；现有 `ArrowHit`/`HitTestArrow`（`GraphTable.cs:38-55`）机制保留，改为按可见区间生成 |
| tooltip | ✅ `VisualElement.tooltip` | 能（含 B4 的 hash 链接文本） |
| 右键菜单 | ✅ `ContextualMenuManager` / `GenericMenu` | 能（本仓库 `GitContextMenu.cs` 已在用） |

### 2.4 拖放与编辑器集成（对应 C5/D14/B7）

| 需求 | 2022.3 状态 | 能否实现 | 替代方案 |
|---|---|---|---|
| 拖放暂存（Unstaged→Staged） | ❌ UITK 2022.3 无内建 DnD | **不能（原生）** | 降级为：hover 图标（C4）+ 右键 Stage/Unstage + 勾选树；或用 `PointerMoveEvent` + `DragAndDrop`（IMGUI 的 `DragAndDrop.PrepareStartDrag`）做简化版 |
| 编辑器 gutter changed-line marker | ❌ Unity 无编辑器 gutter 扩展点 | **不能** | 降级为 DiffViewer 内 gutter 图标（D8）+ 独立 blame 窗口 |
| blame 作为编辑器 gutter 模式 | ❌ 同上 | **不能** | 保持独立窗口，但迁 UITK + 虚拟化 + 着色 + tooltip + 点击跳转（B2/B4/B5）——用户体验损失可控 |
| 编辑器内冲突通知条 | ⚠️ 部分 | 能（近似） | `SceneView`/`EditorWindow` 的 `NotificationItem`，或主窗口顶部 `Label` 条 |

### 2.5 Diff 视图（对应 D2/D3/D10）

| 需求 | 2022.3 状态 | 能否实现 | 替代方案 |
|---|---|---|---|
| 并排视图 | ✅ `TwoPaneSplitView`（已在用） | 能 | 左右两个行容器 + 配对行等高；同步滚动用 `Scroller.value` 联动 |
| 三栏（HEAD/staged/local） | ✅ `TwoPaneSplitView` 嵌套 | 能 | 需 D12/U1 的 `--cached` diff 来源 |
| 富文本高亮 | ✅ `<mark>` / `<s>`（`DiffRichText.cs` 已用） | 能 | 深浅色主题对比度需适配（t3 §1.6.4） |
| 自绘 | ✅ `Painter2D` 全套（Begin/MoveTo/LineTo/Arc/Fill/Stroke） | 能 | 图谱与 blame 行内 diff 都用它 |

### 2.6 汇总：2022.3 下的能力边界

- **可以完全对齐 JetBrains 的**：虚拟化（全部列表）、多列、筛选体系、refs 分组/着色、长边箭头、
  详情面板、键盘导航、Diff 并排/三栏/忽略空白/导航、Merge3 三栏 + 逐块接受 + 可编辑结果、
  Blame 着色/tooltip/跳转（窗口形态）。
- **只能降级近似的**：拖放暂存（→ hover 图标 + 右键）、编辑器 gutter marker（→ diff 内 gutter 图标）、
  blame gutter 模式（→ 独立 UITK 窗口）。
- **必须放弃的**：Changelist/Shelf（ROADMAP 非目标）、行内 VCS marker 的编辑器原生集成、
  多 root 项目（本仓库单仓库假设）。

---

## 3. 迁移可行性与工作量估计

> 可行性 = 高（纯 UI 或已有数据层）/ 中（需数据层小扩展或中等重构）/ 低（平台受限需绕路）。
> 工作量：S ≤ 1 人日，M = 2-4 人日，L = 5-10 人日，XL > 10 人日。

### 3.1 S0 虚拟化地基（全部 P0，无依赖，先做）

| 项 | 关联 | 可行性 | 工作量 | 说明 |
|---|---|---|---|---|
| S0-1 GraphTable → `MultiColumnListView` + cell 图谱渲染 | L1/L2/L3/L4/L6/L17/P0-a | 高 | **L（8-13）** | 改造边界 = `GraphTable.cs` + `GitWindow.cs:2747-2761`；引擎不动。附带修 P0-c（`arrowHits` 按可见区间生成） |
| S0-2 BlameWindow IMGUI → UITK `ListView` | B10/P0-b/B2/B3/B4 | 高 | M（3-4） | 每帧 4000 控件 → 复用行；顺带加 loading 态与 author 着色 |
| S0-3 `arrowHits` 清理 + `Select` 只改 2 行 | P0-c/P0-a | 高 | S（0.5） | 独立 bug fix，可与 S0-1 分开提交 |
### 3.2 S1 已实现未接通（性价比最高）

| 项 | 关联 | 可行性 | 工作量 | 说明 |
|---|---|---|---|---|
| S1-1 hunk 级 Unstage 接入 DiffViewer | D12/U1 | 高 | S（1） | `GitSession.cs:1091-1095` 已实现；DiffViewer 需区分 `--cached` diff 来源 |
| S1-2 U0 diff 采集接入 | U2 | 高 | S（0.5） | `RunDiffUnified0Public` 供无上下文场景 |
| S1-3 Merge3 Base 第三栏 | M3/U3 | 高 | S（1） | `TwoPaneSplitView` 改三 pane，`Merge3Window.cs:210` 不再丢弃 |
| S1-4 `ResolveConflictDelete` 入口 | M7/U4 | 高 | S（0.5） | 冲突类型标注（C3）顺带做 |
| S1-5 `PullRebase` 入口 | U5 | 高 | S（0.5） | BranchesPanel Update 菜单加一项 |
| S1-6 `DiffFold` 可展开（或删文案） | D6/U7 | 高 | S（1） | 挂点击 → 展开该文件全量行 |
| S1-7 `BuildRichText` 与 `DiffRichText` 二选一 | U6 | 高 | S（0.5） | 建议删 `BuildRichText`，保留 `DiffRichText`（已在用） |

### 3.3 S2 高频功能缺口

| 项 | 关联 | 可行性 | 工作量 | 依赖 |
|---|---|---|---|---|
| S2-1 筛选体系（text + chip 控件 + branch 多选 + No merges） | L8/L9/L11/L12/L13 | 高 | M（3-4） | S0-1（大表下即输即筛才成立）；需 `LoadHistory` 支持参数 |
| S2-2 user / date / path 筛选 | L10 | 中 | M（3-4） | S2-1；path 需仓库根相对路径解析 |
| S2-3 DiffViewer 虚拟化 | P1-b | 高 | M（3） | 无（可与 S0 并行） |
| S2-4 Diff 导航 Prev/Next change + GoToChange | D9 | 高 | S（1） | S2-3 |
| S2-5 忽略空白策略（≥2 档） | D4 | 中 | S-M（1-2） | DiffRows/DiffViewer 参数化 |
| S2-6 并排 / 统一切换 + 同步滚动 | D2/D10 | 中 | M（3-4） | S2-3；2022.3 `TwoPaneSplitView` 可拼 |
| S2-7 Merge3 逐冲突块 Accept + 可编辑结果 + Apply Changes | M4/M5/M12/M13 | 中 | L（6-8） | S1-3（Base 列）；需解析 conflict marker 段 |
| S2-8 BranchesPanel 异步化 + 增量重建 | F1/P1-c | 高 | S-M（1-2） | 无 |
| S2-9 `GetFingerprint` 移出主线程 | P1-a | — | **已完成（2026-10-12 复核修正）** | — 高频轮询路径已在 `Task.Run` 内（GitWindow.cs:2621/2626），`fix(poll)` 改造时已搬走；剩余一次性初始化阻塞毫秒级且承担首轮基准职责，不宜延后 |
| S2-10 Commit 页 Author / Author-Date 覆盖 | C7/C8 | 高 | S（1） | `GitCommitTaskEx` 加参数 |
| S2-11 Commit 页五分区（+Conflicts/Untracked/Ignored） | C2/C3 | 中 | M（3-4） | `git status --ignored`（`GitStatusTask.cs:19`） |
| S2-12 Blame 点击跳提交 + 对指定 revision blame | B5/B8 | 中 | S-M（1-2） | 需 GraphTable "选中指定 commit" API（S0-1 后自然具备） |

### 3.4 S3 细节打磨

| 项 | 关联 | 可行性 | 工作量 | 依赖 |
|---|---|---|---|---|
| S3-1 refs 分组（tracked/current-branch/detached）+ 多色图标 + 截断 | L14/L15 | 高 | M（3-4） | `GitSession.LoadRefs()` 已有类型 |
| S3-2 SHOW_CHANGES_FROM_PARENTS 开关 ★ + changes 上限 | L19 | 高 | S（1） | 无；遵循 §5 四件套 |
| S3-3 SHOW_LONG_EDGES 开关 ★ + 第二阈值 + 箭头 tooltip | L16 | 高 | S-M（1-2） | 无 |
| S3-4 详情面板结构化（hash/author/branches vs tags/containing branches） | L20 | 中 | M（3-4） | containing branches 需 `git branch --contains` |
| S3-5 键盘导航 + speed search + 复制 | L21/L22 | 高 | M（2-3） | S0-1 |
| S3-6 多选详情 + 选中恢复 + 导航历史 | L19/L23 | 中 | M（3-4） | S3-5 |
| S3-7 recommendedWidth 下限 + 行型态着色 + hover | L4/L6/L7 | 高 | S-M（1-2） | S0-1 |
| S3-8 Diff gutter 行号双列 + gutter 图标 + 卡片态 | D7/D8/D16 | 高 | S-M（1-2） | S2-3 |
| S3-9 Merge3 目录分组 + 前置聚焦 + 失效检测 | M16/M18/M20 | 高 | S-M（1-2） | 无 |
| S3-10 Commit All + 错误文案分档 + GPG 特化 | C10/C14/C15 | 中 | M（2-3） | S2-11 |
| S3-11 Blame `-w`/`-M` + aspect 显隐 + 行悬停 diff | B3/B6/B9 | 中 | M（3-4） | B6 需 `git show <sha>:<path>` |
| S3-12 死代码/性能清理（I18n 告警、WordDiff 矩阵、引擎分配） | P2-a~P2-e | 高 | S-M（合计 2-3） | 无 |

### 3.5 S4 平台受限与长期

| 项 | 关联 | 可行性 | 工作量 | 说明 |
|---|---|---|---|---|
| S4-1 行/块级纳入/排除提交（selective staging） | D13 | 中 | L（6-8） | JetBrains 最强差异点；需 `GitPatchBuilder` 行切片 + gutter checkbox |
| S4-2 拖放暂存（降级方案：hover 图标 + 简化 DnD） | C5/C4 | 低 | M-L（4-6） | UITK 无内建 DnD |
| S4-3 diff 内三版比较 + 从 diff 应用 staged/unstage/revert | D3/D15 | 中 | M（3-4） | 依赖 S2-6/S1-1 |
| S4-4 列模型 + 列序持久化 + 动态列宽 | L5 | 中 | M-L（4-6） | S0-1 之后自然落地 |
| S4-5 Stash / Submodule / LFS UI | F2/F5/F6 | 中 | M each | 需评审是否入 M6 |
| S4-6 编辑器 gutter marker（行内 VCS marker） | D14 | 低（平台受限） | L | Unity 无扩展点；功能价值已由 S4-1 覆盖（2026-10 判定不做，见 D14 行） |
| S4-7 Go to hash/ref 弹窗 + 空态动作链接 | L13/L23 | 高 | S-M（1-2） | 无 |
| S4-8 LoadHistory 分页 / 无限滚动 | P2-b | 中 | M（3-4） | 与 L1 虚拟化天然衔接（"加载更多"哨兵行） |

---

## 4. 分级路线图（带依赖顺序）

排序原则（任务书要求）：**性能硬伤 > 已实现未接通 > 功能缺失 > 细节打磨 > 平台受限**。
每一级内部再按依赖排序；每级可独立验收、独立提交（遵循"一个 PR 一种功能"的工程纪律）。

```
S0 虚拟化地基 ──┬─→ S1 未接通接线（7 项，全部 ≤1 人日）
                ├─→ S2-3 DiffViewer 虚拟化 ──→ S2-4/S2-5/S2-6/S3-8 ──→ S4-1/S4-3
                └─→ S2-1 筛选体系 ──→ S2-2 ──→ S3-1/S3-5/S3-6
S1-3 Merge3 Base ──→ S2-7 Merge3 三栏+逐块接受 ──→ S3-9
S0-1 ──→ S2-12/S3-5/S3-6/S3-7/S4-4
```

### S0 · 虚拟化地基（P0，全部先做；约 11.5-17.5 人日）

| 顺序 | 任务 | 验收标准 | 工作量 |
|---|---|---|---|
| S0-3 | `arrowHits` 清理 + `Select` 只改 2 行（独立 bug fix） | 连续点击长边 100 次，`arrowHits.Count` 不增长；选中切换不触发全表样式写入 | 0.5 |
| S0-1 | GraphTable → `MultiColumnListView` + cell 图谱渲染 | `LoadHistory(2000)` 下常驻 VisualElement 与行数无关（≤ ~60）；选中/滚动不触发全表重绘；`RowPrinter` 与引擎零改动 | 8-13 |
| S0-2 | BlameWindow → UITK `ListView` | 5000 行文件打开后编辑器帧率不回落到个位数；有 loading 态 | 3-4 |

**为什么 S0 必须最先**：S1/S2 的每一项都建立在"列表能承载大数据"之上。没有虚拟化，
即输即筛的筛选器（S2-1）、Blame 跳转（S2-12）、分页（S4-8）全都会在真实仓库上失效。

### S1 · 已实现未接通（约 5-6.5 人日；单项 ≤ 1 人日，可并行/穿插提交）

S1-1 → S1-2 → S1-3 → S1-4 → S1-5 → S1-6 → S1-7（顺序仅因共享 Diff/Merge3 文件，避免冲突）。

### S2 · 高频功能缺口（约 21-32 人日）

S2-1 筛选体系 → S2-2 user/date/path → S2-8/S2-9/S2-10（无依赖，可并行）
→ S2-3 DiffViewer 虚拟化 → S2-4 导航 → S2-5 忽略空白 → S2-6 并排
→ S2-7 Merge3 三栏+逐块接受（依赖 S1-3）→ S2-11 Commit 五分区 → S2-12 Blame 跳转

### S3 · 细节打磨（约 19-27 人日）

S3-1 refs 分组 → S3-2/S3-3 开关（★，遵循 §5）→ S3-4 详情结构化 → S3-5 键盘导航
→ S3-6 多选详情/选中恢复/导航历史 → S3-7 recommendedWidth/行型态/hover
→ S3-8 gutter 增强 → S3-9 Merge3 打磨 → S3-10 Commit All/错误分档 → S3-11 Blame 选项
→ S3-12 性能/死代码清理

### S4 · 平台受限与长期（约 16-22 人日）

S4-1 selective staging（最大单项）→ S4-3 diff 内三版比较 → S4-2 拖放降级 → S4-4 列模型
→ S4-5 Stash/Submodule/LFS（需评审）→ S4-7 Go to hash → S4-8 分页 → S4-6（平台受限，长期）

### 4.1 与 ROADMAP 的对应

- S0/S1 属 ROADMAP §3 M3「已收口」后的**质量返工**（性能与接线），不新增功能宣言。
- S2-1/S2-2 筛选体系对应 ROADMAP §2 #1「Bek 排序、refs 行内标签」的完整化（蓝图 = vcs-log filter 全模块）。
- S2-7/S3-9 对应 §2 #5「3-way 冲突」的完整化（ours/theirs/**base**/result 四内容）。
- S2-3~S2-6 对应 §2 #4「Diff 层」的完整化（side-by-side/unified、hunk 级、行级）。
- S2-12/S3-11 对应 §2 #4「文件历史/blame」。
- S4-5 Stash/Submodule/LFS **不在 ROADMAP 现有里程碑内**，需 captain 决策是否开 M6 或记为"明确不做"。

---

## 5. 开关总则（做减法时必须可回退）

来自 t1 §9.2，本路线图所有"先不显示/先简化"的条目都必须同时落一个**默认值明确**的布尔开关：

| 组成 | 落地方式 | 证据 |
|---|---|---|
| 属性声明 | `EditorPrefs` key（照 `kf.gitui.branches.paneVisible` 形状，`Editor/GitWindow.cs:2549-2550`） | `MainVcsLogUiProperties.java:16` |
| 开关动作 | 工具条按钮/菜单项承载（`GitWindow.cs:2577-2580` 模式），十几行 | `ShowLongEdgesAction.java:13-16`（`BooleanPropertyToggleAction`） |
| 属性变化 → 重算闭环 | 监听 → 重建对应视图 | `CommonVcsLogUiImpl.java:85-114`；`VcsLogAsyncChangesTreeModel.kt:83-90` |
| 未开时的空态引导 | 空态给"Show …"一键链接，而非让功能消失 | `VcsLogChangesTreeComponents.kt:96-101` |

适用条目：**L16 SHOW_LONG_EDGES ★、L19 SHOW_CHANGES_FROM_PARENTS ★**（两者都建议照 JetBrains
默认关闭 + 空态链接），以及 S2-5/S2-6 的 Diff 视图与忽略空白策略切换、S3-11 的 blame aspect。

---

## 6. 证据索引与复核方式

| 主题 | JetBrains 侧 | 本仓库侧 |
|---|---|---|
| Log 面板架构 | `platform/vcs-log/impl/src/com/intellij/vcs/log/ui/{frame,table,render,filter,details}` | `Editor/GitWindow.cs:2747-2785`、`Editor/GraphTable.cs` |
| 筛选体系 | `ui/filter/VcsLogClassicFilterUi.kt`、`TextFilterModel.kt`、`util/ui/FilterComponent.java` | `Editor/GitWindow.cs:2551,2577-2580,2646-2714` |
| refs | `plugins/git4idea/backend/src/log/GitRefManager.kt`、`ui/render/{LabelIcon,LabelPainter}` | `Editor/GraphTable.cs:159-182`、`Editor/GitSession.cs:348` |
| 长边 | `graph/impl/print/PrintElementGeneratorImpl.kt` | `Editor/GraphEngine/RowPrinter.cs:36-45`、`Editor/GraphTable.cs:254-263` |
| 详情/多父 | `ui/frame/VcsLogAsyncChangesTreeModel.kt`、`ui/details/*` | `Editor/GitWindow.cs:2456-2530`、`Editor/ChangesTree.cs:96-101` |
| Commit 面板 | `plugins/git4idea/backend/src/{index/ui,checkin,commit}` | `Editor/GitWindow.cs:2791-2886,1447-1725` |
| Diff | `platform/diff-impl/src/.../{tools,util,impl,merge}`、`platform/vcs-impl/.../diff/lst/LocalTrackerDiffUtil.kt` | `Editor/Diff/*.cs` |
| Merge3 | `platform/diff-impl/.../requests/TextMergeRequestImpl.java`、`plugins/git4idea/backend/src/conflicts/*` | `Editor/Diff/Merge3Window.cs`、`Editor/GitSession.cs:930-995` |
| Blame | `plugins/git4idea/backend/src/annotate/GitFileAnnotation.java`、`platform/vcs-impl/.../actions/InlineDiffFromAnnotation.java` | `Editor/BlameWindow.cs`、`Editor/GitBlame.cs` |
| Unity 控件 | — | [docs/M5-UNITY-UIELEMENTS-PROBE.md](M5-UNITY-UIELEMENTS-PROBE.md)（探针复现方式见该文档 §5） |
| Rebased 视觉基线 | `D:\.cache\rebased-src\screenshot.png`（README.md:7 引用） | [docs/screenshots/rebased-official-screenshot.png](screenshots/rebased-official-screenshot.png) |

**复核命令**（t3 附录 B，可直接重跑）：
```powershell
# IMGUI 残留（预期 4 处）
grep "void OnGUI" Editor --include *.cs
# 虚拟化反证（预期 4 处；S0 完成后 GraphTable/DiffViewer 应入列）
grep "new ListView|new TreeView|virtualization|fixedItemHeight" Editor --include *.cs
# 未接线数据层 API（S1 完成后应递减）
grep "public" Editor/GitSession.cs | Select-String "UnstageHunk|RunDiffUnified0|ResolveConflictDelete|PullRebase"
```

---

## 7. 已知局限与 captain 决议（2026-10-12）

1. **Rebased 打开本仓库的实拍截图：已采集，但因隐私主动撤下，未入库**。
   经过：首轮采集受阻——Rebased 启动阻塞在 IntelliJ 项目信任对话框
   （"Trust Project and Open 'unity-git-bettergui'?"），点击该按钮需逐次人工批准，
   而当时用户不在电脑前，故首轮仅用官方 README 截图。用户回来后批准了 computer use，
   captain 成功补拍三张**打开本仓库实际数据**的截图（Log 面板全景 / 提交详情面板 /
   分支下拉+泳道），并一度提交入库（`0d38661`）。
   随后用户提示"图片和个人隐私信息谨慎考虑后再入库"——**该三张截图含真实隐私数据**
   （作者真实姓名与邮箱、完整 commit hash、时间戳、远程分支名），
   且当时的提交信息正文还把邮箱明文写了进去，构成双重泄露。
   **处置**：经用户临时授权改写历史（这些提交从未推送，`origin/main` 仍为 `0f4ec5e`），
   已用 `git rebase --onto` 将 `0d38661` 与其 revert 提交从 `main` 剔除，
   本地缓存中的原始截图一并删除，含 PII 的备份分支也已删除。
   **当前状态**：`main` 上仅保留官方截图
   [rebased-official-screenshot.png](screenshots/rebased-official-screenshot.png)
   （DetachHead/rebased 作者自己发布的 UI，不含本仓库数据）。

   **沉淀的纪律（后续所有调研/文档一律遵守）**：
   - 凡要入库的截图，先检查是否含真实姓名、邮箱、token、完整 hash、内网地址；
   - 确有必要时用测试仓库/脱敏数据重拍，而非直接截真实仓库；
   - 提交信息正文同样不得出现上述信息（本次的第二重泄露就在消息里）；
   - 拿不准就先不入库，把结论用文字写清，交由仓库作者判断。

   **仍未覆盖的面板**：Diff Viewer 独立视图、Blame、Merge3/Conflict 无视觉证据
   （语义已由 t2 逐条 `path:line` 覆盖）。如需补齐，应在**测试仓库**中制造冲突/打开
   大文件后拍摄，勿再直接截真实仓库。

2. **`Editor/UIElementsProbe.cs` 探针文件的去留**——**决议：删除，不提交**。
   理由：(a) 它是为产出 §2 而写的一次性工具，使命已完成；
   (b) 它的产出（`M5-UNITY-UIELEMENTS-PROBE.md`）已含完整复现方式（该文档 §5），
   包括 `-executeMethod` 一级命名空间、分两遍跑这两个踩坑，任何人可重建；
   (c) 留在包里会成为"看似是产品代码、实则是调研工具"的干扰项，
   且 `com.kf.gitui.editor.asmdef` 会把它编进发布程序集。
   **做法**：从工作区删除（含 `.meta`），在 `M5-UNITY-UIELEMENTS-PROBE.md` §5 保留
   重建用源码要点，使删除无损失。

3. **M19 自动应用非冲突变更**——**决议：标记为「明确不做」，与 ROADMAP 非目标一致**。
   理由：ROADMAP 已明确「不自研 3-way 合并引擎」。自动应用非冲突变更需要自己的
   merge 驱动器来产出结果文档，正是该非目标要避免的能力。JetBrains 侧对应
   `TextDiffSettingsHolder.kt:35` / `DiffSettingsConfigurable.kt:57-59` 是设置项，
   但其背后是完整 merge 引擎。**矩阵中 M19 状态改为「不适用（ROADMAP 非目标）」**，
   避免后续误入排期。

4. **S4-5 Stash / Submodule / LFS**——**决议：暂不纳入 M6，记为「候选」待你拍板**。
   理由：(a) 这三项都不在 ROADMAP 现有里程碑内，按你的规范（仓库作者对范围有最终裁定权、
   新建任务前须先同意）我不擅自扩大范围；
   (b) 三者的现实价值不同——**Submodule 对 Unity 工程最实用**（插件/SDK 常用子模块），
   LFS 对大 Asset 工程相关，Stash 相对次要；
   (c) 工作量各为 M（2-4 人日），都不是小件。
   **建议**：M6 若开，优先考虑 Submodule；Stash 可最后。此项留待你决定是否开 M6 时一并定。

5. 所有工作量估计为**人日**，基于"单人全职权、无评审等待"的假设；实际排期请乘 1.5-2 缓冲。

---

*本文件所有行号基于 2026-10-12 的工作区状态；JetBrains 侧基于 `D:\.cache\rebased-src` 当前 checkout。*
