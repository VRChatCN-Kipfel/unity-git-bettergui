# 本仓库 UI 层功能清单与性能隐患报告

- 分析对象：`E:\Users\30885\unity-git-bettergui`（Unity 2022.3 包工程）
- 覆盖范围：Editor 根下 UI 文件、`Editor/Diff/`、`Editor/GraphEngine/`、`Editor/I18n/`、`Editor/Templates/`
- 分析方式：逐文件通读源码 + grep 交叉验证（未运行 Unity，所有结论以代码为准）
- 报告定位：为「与 Rebased / IntelliJ 交互差距矩阵」提供**本仓库已有能力**与**性能/架构隐患**两路输入

---

## 0. 执行摘要

1. **UI 技术栈**：除 4 个窗口外全部为 UITK（UIElements）。GitWindow / GraphTable / ChangesTree / DiffViewer / Merge3Window / BranchesPanel / IgnoreTemplateWindow / LanguageWindow 均为 UITK。
2. **IMGUI 残留共 4 处**（不是任务书假设的「BlameWindow 全项目唯一」）：`BlameWindow.cs:47`、`BranchPopups.cs:72`（CompareWindow）、`RemoteManagerWindow.cs:46`、`PromptDialog.cs:28`。BlameWindow 是其中唯一「数据量大且本应虚拟化」的，危害最大；其余三个是小窗口/弹窗，属低优先级技术债。
3. **图谱表格无虚拟化**：`GraphTable.SetData()` 为**全量 200 行**创建 `VisualElement + Label + refs chip`，`graphColumn.style.height = printer.Rows * RowHeight`（GraphTable.cs:114）撑出全量高度，`PaintGraph`（GraphTable.cs:227-311）**每次重绘都遍历全部行的全部边和节点**。风险已量化，见 §3。
4. **WordDiff / DiffRichText 已完全接入** DiffRows（DiffRows.cs:168-195）与 Merge3Window（Merge3Window.cs:245-264）；但 `WordDiff.BuildRichText()`（WordDiff.cs:202）是**唯一未被任何调用方使用**的 API（只在 GitWindow 冒烟里被断言）。
5. **I18n / Templates 体系完整**（M4 交付），键表 234 个常量、语言包三层发现（内置/项目/用户本地）、忽略模板三层发现。

---

## 1. 功能清单（逐文件：文件:行号 + 能力边界 + 已知不足）

### 1.1 Editor/GitWindow.cs（2896 行，主窗口）

| 功能 | 证据 | 能力边界 | 已知不足 |
|---|---|---|---|
| 双 Tab（Log / Commit）+ 分支筛选下拉 + ignore 模板入口 + 冲突徽标 | 工具栏 `BuildLayout` GitWindow.cs:2564-2596 | 顶栏 5 个控件；Tab 仅 2 个，无第 3 面板 | Tab 用 `display` 切换，Commit 页 TreeView 状态常驻内存 |
| Log 页三栏：左图谱表 / 右上改动树 / 右下提交详情 | `BuildLogPage` GitWindow.cs:2747-2785 | 两个 `TwoPaneSplitView` 嵌套；图谱 pane 固定 420px 最小宽 | 无持久化分割位置；图谱 pane 无「按分支分组折叠」 |
| Commit 页：staged/unstaged 双折叠勾选树 + 消息编辑 + amend/signoff/no-verify + 提交 | `BuildCommitPage` GitWindow.cs:2791-2886 | 勾选=暂存语义（JetBrains 直觉）；模板下拉含会话消息 + `git log` 最近 + `commit.template` | 无「commit 前钩子冲突预览」；amend 未在 UI 上提示当前 HEAD 将被替换 |
| 提交语境右键：Copy Hash/Summary、New Branch、Compare、Create Tag、Uncommit、Reset(Soft/Mixed/Hard)、Revert、Checkout、Cherry-Pick | `BuildCommitContextActions` GitWindow.cs:1984-2028 | 15 项；Uncommit 仅 row==0 启用（GitWindow.cs:2012） | 无 Squash / Interactively Rebase / Reword；Reset 无「保留索引」细化 |
| 文件/目录右键：Stage/Unstage(All)、Revert(discard)、Open、Copy Path、Blame | `BuildFileContextActions` GitWindow.cs:1740-1818 | 目录递归按 `path.StartsWith(dir+"/")` 前缀匹配（GitWindow.cs:1751-1753） | 前缀匹配对「目录名恰好是另一目录前缀」有误伤（如 `a/` vs `ab/` 因 `"/"` 分隔实际安全，但大小写敏感）；无「Show in Explorer / Diff with HEAD 双栏」 |
| 双击文件 → 单文件 diff（HEAD vs 工作区，worktreeMode=true） | `OpenFileDiff` GitWindow.cs:1912-1951 | 未跟踪文件走「整文件新增视图」`BuildUntrackedRows`（GitWindow.cs:1897-1909） | 只支持单文件，不支持多选 |
| 双击提交详情文件 → 该提交 vs 第一父 | `OpenCommitFileDiff` GitWindow.cs:1846-1894 | merge 提交只对 parents[0]，未用 PerParent 分组 | 与 Merge3Window/分节树能力不一致 |
| 后台轮询：指纹 1.5s / 冲突 3s，全部 git I/O 在 `Task.Run` | `OnEditorUpdate` GitWindow.cs:2255-2289、`StartPoll` 2294-2334 | 单飞 + 30s 超时兜底；`IsRendered()` 用 `panel != null` 跳过后台标签 | **`IsRendered` 语义不完整**（GitWindow.cs:2238-2246 注释自认）：窗口被遮挡/最小化时仍轮询；指纹比较在**主线程**执行 `GetFingerprint()`（`Directory.GetFiles` 递归 + `FileInfo` 逐文件），仓库 refs 多时主线程 STW |
| 图谱引擎管线组装 + refs 标签映射 | `BuildGraphPipeline` GitWindow.cs:2416-2454 | 4 段管线 + refs chip | 每次刷新全量重建 `RowPrinter`（含全量排序），无增量 |
| 提交详情按需加载（merge/root 走后台 git） | `ShowCommitDetail` GitWindow.cs:2456-2493 | 过期结果按 `graphTable.SelectedRow != row` 丢弃 | 无取消令牌，切走再切回会重复跑 git |
| merge 视图：Merged(all parents) + 每父一节 | `RenderChanges` GitWindow.cs:2496-2530 | 分节树 | 无「按目录合并视图」 |
| 冲突徽标 + 点击开 3-way | `ApplyConflictBadge` GitWindow.cs:2368-2393、`OpenMerge3` 2395-2414 | 0 冲突但 merge/rebase 在途 → 绿色可继续 | 无逐文件快速跳转 |
| 历史窗口固定 200 条 | `RefreshData` GitWindow.cs:2229 `session.LoadHistory(200, ...)` | — | **无分页/无限滚动**，>200 提交的仓库看不到更早历史；分支筛选是全量拉取后内存过滤（GitSession.cs:163-186） |

### 1.2 Editor/GraphTable.cs（313 行，图谱表格）

| 功能 | 证据 | 能力边界 | 已知不足 |
|---|---|---|---|
| 图谱列与消息列同格（JetBrains GraphCommitCellRenderer 理念） | 类注释 GraphTable.cs:8-13 | 单列 ScrollView，左自绘右逐行 Label | 两列非同一虚拟化域，见 §3 |
| per-cell 行宽压缩（行内槽位口径） | `SetData` GraphTable.cs:100-107；`RowWidth` 语义见 RowPrinter.cs:66-71 | 每行文本缩进 = 本行实际槽位数 | `graphWidthPx` 取全表最大行宽（GraphTable.cs:103），宽行会把所有行文本推右 |
| refs chip（HEAD/本地/远程/标签着色，HEAD 加粗） | `MakeRefChip` GraphTable.cs:159-182 | 4 类色 | chip 无省略，长分支名会撑破布局；`DisplayName` 未截断 |
| 选中行贯通背景 + 节点圆环 | `Select` GraphTable.cs:184-195、`PaintGraph` 232-244 | 选中行图/文蓝条连成一条 | `Select` 每行写 `style.backgroundColor`（O(n) 样式写入） |
| 长边箭头 + 点击跳转对端提交 | `ArrowHit` / `HitTestArrow` GraphTable.cs:38-55、254-263 | `LongEdgeSize=30` 阈值（RowPrinter.cs:36） | 命中区 `arrowHits` **每次重绘累积不清空**（只在 `SetData` 清一次），重复点击后列表无限增长 → 内存泄漏 + 命中判定退化，见 §3.3 |
| 泳道色：黄金角发散 | `LaneColor` GraphTable.cs:197-202 | 任意 lane 数可区分 | 相邻 lane 色相可能仍接近（黄金角近似），无对比度保障 |
| 点击行选中 | `OnGraphClicked` GraphTable.cs:77-89 | `(int)(pos.y / RowHeight)` 反算行号 | 反算未校验 `printer.Rows` 与 `log.Count` 一致性（两者理论上相等） |
| tooltip：parents + files 数 | GraphTable.cs:139-140 | — | 无作者/日期 tooltip（JetBrains 有） |

### 1.3 Editor/ChangesTree.cs（372 行，改动树）

| 功能 | 证据 | 能力边界 | 已知不足 |
|---|---|---|---|
| `TreeView` 目录分组（目录在前、文件在后、组内名序） | `Group` ChangesTree.cs:210-264 | 纯静态可测 | `Emit` 用 LINQ `dirSet.Where(...)` 递归，**每层 O(全部目录数)**，深路径仓库（如 Unity 工程 `Assets/...`）复杂度劣化 |
| staged 目录聚合（子树全暂存才算勾选） | `DirStaged` ChangesTree.cs:231-241 | 带 memo cache | 缓存 key 只有目录串，同一目录在不同 section 重复计算 |
| X/Y 双列状态（"M"/"AM"） | `FromEntry` ChangesTree.cs:131-146 | — | 未展示 `??`/`!!` 的未跟踪/忽略二态视觉区分（StatusChar 有映射但 UI 只用同一 chip） |
| 分节树（merge 每父分组） | `BuildSectioned` ChangesTree.cs:187-207 | OpsPath 保留真实路径 | 分节头是「目录型」节点，视觉与真实目录无异 |
| 行模板：toggle + status chip + name + tooltip | `MakeRow`/`BindRow` ChangesTree.cs:282-346 | TreeView 行复用（**本仓库唯一正确虚拟化的列表**） | `BindRow` 里 `el.Q<Label>("chip")` 每绑定查 3 次（可缓存） |
| 两种模式：ReadOnly（提交详情）/ Checkable（Commit 页） | `Mode` ChangesTree.cs:28、337-345 | — | Checkable 模式 toggle 无「三态/部分选中」视觉 |
| 右键动作源 + 双击 | ChangesTree.cs:314-315、348-358 | — | 无键盘导航增强（TreeView 默认） |

### 1.4 Editor/BranchesPanel.cs（585 行，分支面板）

| 功能 | 证据 | 能力边界 | 已知不足 |
|---|---|---|---|
| Local / Remotes / Tags 三节 + 折叠 + EditorPrefs 持久化 | `Rebuild`/`DrawSection` BranchesPanel.cs:112-143 | — | `Rebuild()` **全量 Clear + 重建**（BranchesPanel.cs:114），远程分支多的仓库每次刷新都重建几百个 VisualElement |
| 过滤框（空格分词全命中、忽略大小写） | `ApplyFilter` BranchesPanel.cs:103-110 | JetBrains searcher 语义 | 只匹配 DisplayName，不匹配 upstream/commit |
| 行标签：★ 主分支 / » 当前 / ↑↓ ahead-behind | `FormatRefLabel` BranchesPanel.cs:156-169 | BMP 符号规避 emoji 渲染问题 | ahead/behind 只在**有上游**时有值；无「最近切换」分组 |
| 单击选中、双击签出、悬停高亮 | `RenderRow` BranchesPanel.cs:195-225 | — | `MouseEnter/Leave` 每次进出触发 `ApplyRowStyle` 直接写样式，无节流 |
| 右键动作集：current / other local / remote / tag 四套 | `BuildContextActions` BranchesPanel.cs:239-347 | 含 upstream 子菜单、rebase 组、tag push/delete-remote | 无 Stash 组、无「Branch from selected commit」以外的多选操作；无「Compare two branches」（只支持 vs current） |
| 空白右键：New Branch / New Tag / Manage Remotes | `BuildBlankActions` BranchesPanel.cs:350-361 | — | 无「New Branch from commit hash」 |
| Push/Fetch/Merge/Rebase/Checkout/Delete/Rename 执行层 | BranchesPanel.cs:407-583 | Delete 未合并 → 强制删除二次确认 | **全部同步执行 git**（`RunOp` BranchesPanel.cs:397-405），push/fetch 会卡 UI 线程（对比 GitWindow 已全面异步化） |

### 1.5 Editor/BlameWindow.cs（67 行，Blame）

| 功能 | 证据 | 能力边界 | 已知不足 |
|---|---|---|---|
| `git blame --porcelain` 逐行显示：行号 / 短号 / 作者 / 内容 | `OnGUI` BlameWindow.cs:47-65 | 后台 `Task.Run` + `ctx.Post` | **IMGUI + 无虚拟化**：`foreach (var l in lines)` 每帧为每行建 4 个 `GUILayout` 控件；千行文件 = 每帧 4000 个控件 → 详见 §4 |
| 入口：工作区文件右键 Blame | GitWindow.cs:1808-1817 | 未跟踪文件禁用并置灰 | 无「跳到提交」「复制 hash」；无 blame 设置（忽略空白移动 `-w`） |

### 1.6 Editor/Diff/（6 文件）

#### 1.6.1 DiffModels.cs（299 行）
- `UnifiedDiffParser`：`diff --git` / `index` / `---`/`+++` / new|deleted / rename / `/dev/null` / `@@ -l,c +l,c @@`（c 省略=1）/ `\ No newline` / Binary（DiffModels.cs:60-154）。路径引号反转义（DiffModels.cs:219-246）。
- `HunkLinePairing.Pair/PairAligned`：hunk 内 `-`/`+` 按序配对（DiffModels.cs:255-298）。
- 已知不足：不识别 `--- a/x` 前的 `old mode/new mode`（无害）；`rename from/to` 只被忽略不产出 rename 行；`@@ ... @@ section heading` 的 section 文本被丢弃（DiffModels.cs:162 后无处理）。

#### 1.6.2 DiffRows.cs（214 行）
- 6 种行类型（DiffRows.cs:8-17）；文件头 / hunk 头 / Context / Old / New / Binary / Fold。
- 词级高亮接入：Old/New 行跑 `WordDiff.Compare` → `DiffRichText.Build{Deleted,Added}Line`，无对侧或退化 → 整行 `WrapDeleted/WrapAdded`（DiffRows.cs:161-202）。
- 大文件折叠：`MaxFileRows=400`，超限只产 hunk 摘要行（DiffRows.cs:107-138）。
- **Fold 行不可展开**：DiffViewer 未给 Fold 行挂点击（DiffViewer.cs:192-213 只设样式），`DiffFold.FoldLabel` 自称 "click to expand" 但无实现 → **文案与行为不符**。
- 已知不足：配对按「第 i 个 `-` 配第 i 个 `+`」，git 的「先删后增」块语义下会产生错位词级高亮（如删 3 行增 1 行时，第 2/3 个 Old 无对侧走整行染色，尚可；但删 1 增 3 时 new 侧同理）。

#### 1.6.3 WordDiff.cs（221 行）
- 分词：ASCII 字母数字 `_` 连写 / CJK 逐字符 / 连续空白单 token / 其余单字符（WordDiff.cs:106-144）。
- LCS 朴素 DP + 回溯（WordDiff.cs:156-194）；`MaxTokens=256` 超限返回 null（整行退化）。
- 输出 `DiffFragment`（old/new 双侧偏移）。
- `BuildRichText(frags, line, sideIsOld, delOpen, delClose, addOpen, addClose)`：**零调用方**（仅 GitWindow.cs:601-604 冒烟断言）→ 已实现未接入能力 #1。
- 已知不足：LCS 为 O(n·m) 全矩阵（`int[n+1,m+1]`），256×256 = 65k int ≈ 260KB 分配/行对；无 Myers 优化；不忽略大小写（注释说"会折叠大小写"但 `LcsOps` 用 `StringComparison.Ordinal`，与注释不符）。

#### 1.6.4 DiffRichText.cs（86 行）
- `Escape`（& < >）、`BuildDeletedLine`/`BuildAddedLine`（`<mark=#FF6B6B55>` / `<mark=#6BCB7755>` 半透明底色）、`BuildPlainLine`、`WrapDeleted`/`WrapAdded`。
- 已接入：DiffRows（全部路径）、Merge3Window（Merge3Window.cs:245-264）、GitWindow 空态提示（GitWindow.cs:1883）。
- 已知不足：只转义 3 个字符，未处理 Unity rich text 的其他标签形态风险；`<mark>` 在 Unity 2022.3 需要 TextCore 支持，深浅色主题下对比度未适配。

#### 1.6.5 DiffViewer.cs（257 行）
- unified 单栏；gutter 行号 + `-`/`+` 符号 + 富文本 Label（DiffViewer.cs:165-219）。
- hunk 级 Stage/Revert（仅 worktreeMode + Old/New 行）：`BuildHunkActions` 静态可测（DiffViewer.cs:128-148）；无上下文 hunk → 禁用（DiffViewer.cs:133 `HunkHasContext`）。
- 空态提示（DiffViewer.cs:85-94）。
- **无虚拟化**：`RebuildRows` 把每行建成 `VisualElement + 3 Label` 一次性全加进 `ScrollView`（DiffViewer.cs:96-112）。万行 diff = 4 万个 VisualElement。
- `RefreshData()` 只调 `focusedWindow?.Repaint()`（DiffViewer.cs:115-118），hunk 操作后**不重建行内容**，行内文本可能与实际文件不一致（靠外部 `onWorktreeMutated` 刷新主窗口间接掩盖）。
- 无 Unstage（注释明说属 `--cached` 视图，DiffViewer.cs:125-127）。
- 无并排（side-by-side）视图、无行内导航、无「跳到下一个变更」。

#### 1.6.6 Merge3Window.cs（314 行）
- 冲突文件横向条（ListView）+ Ours/Theirs 双栏（TwoPaneSplitView）+ 操作条。
- rebase 模式标签对调（Merge3Window.cs:114-115）。
- 词级高亮：ours/theirs 逐行配对跑 WordDiff（Merge3Window.cs:233-268）——**注意：这里用的是「按行号配对」，不是 DiffRows 的 hunk 配对**，行数不齐时按 `Math.Max` 补空串。
- Accept Ours/Theirs（`checkout --ours/--theirs` + add）、Abort、Continue Rebase。
- 已知不足：**无 Base 列**（`blobs.Base` 加载了但 UI 不用，Merge3Window.cs:210 out 参数丢弃）；无「逐冲突块 Accept Left/Right/Both」；无可手动编辑的合并结果视图（只能整侧接受）。

### 1.7 Editor/GraphEngine/（4 文件）

| 文件 | 功能 | 边界 / 不足 |
|---|---|---|
| PermanentLinearGraph.cs（128 行） | CSR + `simpleNodes` 位图（单父且父=i+1 隐式零存储）；长边显式 CSR；子边 CSR | 未加载提交的父在构建期**静默丢弃**（PermanentLinearGraph.cs:75-76 `commitIndex.TryGetValue` 失败即跳过）→ 边界提交的边消失，与 JetBrains NOT_LOAD_COMMIT 语义不同 |
| GraphLayout.cs（92 行） | head 栈式 DFS + 回溯开新泳道 | `GetParentNodes`/`GetChildNodes` **每次调用 `new List<int>` + 分配**（GraphLayout.cs:63），DFS 内每节点调用 → 全量分配垃圾；`LaneCount` 返回 head 数而非真实槽位峰值（注释自认） |
| EdgesInRow.cs（60 行） | E(r) 递推快照 | `current.RemoveAll` 为 O(n) 线性查找（EdgesInRow.cs:50），在途边多时整体 O(n²) |
| RowPrinter.cs（223 行） | 行内元素带统一排序（`GraphElementComparatorByLayoutIndex` 移植）+ 长边 ArrowDown/ArrowUp/Hidden | `sortedElements`/`nodes`/`edges` 每行独立 `List`，200 行 = 600+ 小 List；`FindEdgePosition` 每边 O(行元素数) |

### 1.8 Editor/I18n/（8 文件）

| 功能 | 证据 | 边界 / 不足 |
|---|---|---|
| 英文基线键表（234 键常量 + 表值） | I18n.cs:23-241、I18nKeys.cs:10-248 | 缺失键返回键名 + `Debug.LogWarning`（I18n.cs:387-392）→ **每次调用都告警**，刷屏风险 |
| 语言切换：先恢复英文基线再叠加译文（允许部分翻译） | `ApplyLanguage` I18n.cs:312-329 | 无 plural / gender 规则；`string.Format` 直接格式化（I18n.cs:395-398），占位符不匹配会抛异常（LanguagePack 有校验但仅对语言包文件） |
| 系统语言猜测 | `GuessLanguageFromSystem` I18n.cs:353-369 | 覆盖 9 种，未覆盖走英文 |
| 语言包三层发现 + 合并 | LanguagePackLibrary.cs:108-160 | 内置 / `.gitui-i18n/` / `UserSettings/GitBetterGui/I18n/` |
| 覆盖率 / 未知键 / 占位符不匹配键 明示 | LanguagePack.cs:65-112 | 骨架导出（LanguageWindow.cs:272-301）+ CLI `I18nTools.ExportSkeleton` |
| 扁平 JSON 解析/序列化 | FlatJson.cs | 无嵌套、无注释 |
| LanguageWindow：ListView + 覆盖率 + 一键应用 | LanguageWindow.cs:98-181 | ListView 已虚拟化；`BuildUI` 全量重建（每次 Rescan/Apply） |

### 1.9 Editor/Templates/（5 文件）

| 功能 | 证据 | 边界 / 不足 |
|---|---|---|
| 三层模板发现：包内 BuiltIn / `.gitui-ignore-templates/` / `UserSettings/.../IgnoreTemplates/` | GitIgnoreTemplateLibrary.cs:14-26 | id 必须 lowercase kebab-case（GitIgnoreTemplate.IsValidId） |
| 结果预览（对当前 .gitignore 真实计算 merge/overwrite） | IgnoreTemplateWindow.cs:214-252 | 预览只算「新增/已存在」，不检测规则冲突/否定 |
| Merge（追加缺失）/ Overwrite（先备份 .bak） | GitIgnoreWriter | 无「按 section 合并」 |
| 导出当前 .gitignore 为项目共享模板 | IgnoreTemplateWindow.cs:288-318 | 无导出到用户本地层的选项 |
| ListView 已虚拟化 | IgnoreTemplateWindow.cs:100-109 | — |

---

## 2. 硬伤一：GraphTable 虚拟化缺失（量化风险）

### 2.1 代码事实

```csharp
// Editor/GraphTable.cs:114
graphColumn.style.height = printer.Rows * RowHeight;   // 全量高度
```
```csharp
// Editor/GraphTable.cs:119-153
for (var r = 0; r < log.Count; r++) {
    var rowEl = new VisualElement(); ...              // 每行 1 个容器
    foreach (var rf in refs) rowEl.Add(MakeRefChip(rf)); // 每 ref 1 个 Label
    var label = new Label($"  {log[r].ShortID}  {log[r].Summary}"); // +1 Label
    rowEl.Add(label); ...
    messageColumn.Add(rowEl);                        // 全部一次性入列
}
```
```csharp
// Editor/GraphTable.cs:227-311  PaintGraph
for (var r = 0; r < printer.Rows; r++)               // 每次重绘遍历全表
    foreach (var e in printer.GetEdgesInRow(r)) { ... painter.Stroke(); }
for (var r = 0; r < printer.Rows; r++)
    foreach (var n in printer.GetNodesInRow(r)) { ... painter.Arc(...); }
```

- `GraphTable` 挂在 `ScrollView` 内（GitWindow.cs:2756-2759），UITK `ScrollView` **不做子元素虚拟化**，只裁剪绘制。因此「全量高度 + 全量子元素」意味着全部元素都参与布局与命中测试。
- `PaintGraph` 由 `generateVisualContent` 驱动：`Select()` 每点一行都 `graphColumn.MarkDirtyRepaint()`（GraphTable.cs:193），`SetData` 也调一次（:155）。选中行点击即触发一次全表重绘。

### 2.2 量化（n = 提交数，RowHeight = 22px，LaneWidth = 16px）

窗口固定加载 `logEntries = session.LoadHistory(200, ...)`（GitWindow.cs:2229），故 **n 上限 = 200**，但每个元素的数量取决于 refs。

| 指标 | n=200 的实测推演 |
|---|---|
| 常驻 VisualElement | 1(graphColumn) + 1(messageColumn) + **200 行容器** = 202 |
| 常驻 Label | **200 消息 Label + R 个 refs chip**（R = 落在窗口内的 refs 总数；一个 20 分支 + 20 远程 + 30 标签的仓库 R≈70，多数集中在顶部若干行） |
| 布局高度 | `200 × 22 = 4400px` 内容高（约 20 屏） |
| 每次重绘的绘制调用 | 全表边 + 全表节点。边数 ≈ 每节点长边数累加；普通线性历史每行 1 条下行边 ⇒ 约 200-400 次 `BeginPath/MoveTo/LineTo/Stroke`，加 200 次 `Arc+Fill`（节点），选中行再加 1 次 `Arc+Stroke` ⇒ **~400-800 个 Painter2D 图元/帧** |
| `SetData` 一次性成本 | 200 × (1 VisualElement + 1 Label + 分配 `rowOffsets[200]` + refs chip)；外加 `RowPrinter.Build` 全量排序 + `EdgesInRow` 全量递推 |
| `Select(row)` 成本 | O(200) 次 `style.backgroundColor` 写入（触发 200 次样式重算/失效传播）+ 1 次全表 `MarkDirtyRepaint` |
| 滚动成本 | 每帧全表子元素参与 layout（UITK 的 Yoga 布局对 200+ 元素），即使只露出 ~20 行 |

**风险量化结论**：

1. **内存/布局**：每提交 ≈ 2-3 个托管 VisualElement + 2-3 个 Label。200 提交 + 70 refs chip ≈ **500-600 个常驻 UI 对象**，全部参与 Yoga 布局与命中测试。Unity 编辑器里这个量级通常不会崩，但已进入「滚动掉帧」区间。
2. **重绘放大**：任何选中/反选都触发**全表** Painter2D 重绘（400-800 图元）。若用户在 200 行表里连续按 ↑↓ 键切换选中，每键一次全表重绘 → 输入延迟明显。
3. **`arrowHits` 泄漏（叠加风险，见 §3.3）**：重绘不清空命中列表，长边点击越多列表越长，`HitTestArrow` 与后续重绘都随之劣化。
4. **缩放瓶颈**：若把 200 提高到 JetBrains 常见的 1000/5000 行窗口，绘制调用与 UI 对象数线性增长 5-25 倍 → 200 行的「可感知卡顿」会变成 1000 行的「不可用」。**当前 200 上限是掩盖问题的临时栅栏，不是设计上的虚拟化。**

### 2.3 迁移到虚拟化的可行路径（供路线图参考）

- 保留 `graphColumn` 为**覆盖层**，但把高度改为「视口高度」并改用 `ScrollView` 的 `verticalScroller.value` 驱动绘制区间（Unity 2022.3 无 `ListView` 的自定义绘制钩子，需要手写 `scrollOffset → [firstRow, lastRow]`）。
- 或者：`messageColumn` 改用 `ListView`（2022.3 可用，`makeItem/bindItem`），`graphColumn` 按 `ListView` 的可见行区间重绘。这是最小改动路径：ChangesTree 已经证明 `TreeView` 在本仓库可用（ChangesTree.cs:64-73）。
- 需同步处理：`arrowHits` 改为按可见区间生成；`Select` 改为只改 2 行样式（旧选中 + 新选中）而非全表。

---

## 3. 硬伤二（附带发现）：IMGUI 残留共 4 处，BlameWindow 危害最大

任务书假设「BlameWindow 是全项目唯一 IMGUI `OnGUI()`」。**核查结果：不成立。**

grep `void OnGUI` 全仓命中 4 处：

| # | 文件:行 | 窗口 | 数据规模 | 虚拟化 | 危害 |
|---|---|---|---|---|---|
| 1 | `Editor/BlameWindow.cs:47` | BlameWindow | **与文件行数成正比**（千行级常见） | **无**（`foreach (var l in lines)` 每帧重建 GUILayout） | **高**：唯一「数据量大且无虚拟化」的 IMGUI |
| 2 | `Editor/BranchPopups.cs:72` | CompareWindow（选分支第一步） | 与 refs 数成正比（几十~几百） | 无 | 中：选完即关，暴露时间短；但 IMGUI 每帧 `foreach` + `GUILayout.Button` |
| #3 | `Editor/RemoteManagerWindow.cs:46` | RemoteManagerWindow | 与 remote 数成正比（通常 <10） | 无 | 低 |
| #4 | `Editor/PromptDialog.cs:28` | PromptDialog 内嵌模态窗 | 1 个输入框 | 无 | 低（刻意轻量，可保留） |

**BlameWindow 具体风险量化**（IMGUI 无虚拟化 + 无行高缓存）：

- 每帧为每行创建 4 个 `EditorGUILayout.LabelField`（BlameWindow.cs:58-61）→ N 行 = **4N 个 GUILayout 控件/帧**。
- 1000 行 `.cs` 文件 = 每帧 4000 个控件；Unity IMGUI 下这是典型的「 blame 窗口一打开编辑器就掉到个位数帧」。
- 与 GraphTable 的区别：GraphTable 至少把高度和子元素一次性建好（滚动时不重建），BlameWindow 是**每帧重建全部控件**，N 越大越不可用。
- 附带：`BlameWindow.Load` 没有加载中状态（`OnGUI` 直接 `foreach`，首帧 `lines` 为空 = 空白窗口，无 "loading…"），且未跟踪文件已在入口处禁用（GitWindow.cs:1815）。

**结论：迁移优先级 = BlameWindow >> CompareWindow > RemoteManagerWindow > PromptDialog。**

---

## 4. 附带发现：WordDiff / DiffRichText 「已实现但未接入」盘点

任务书要求盘点这两处未接入能力。核查结果**部分修正**：

### 4.1 已接入（非缺口）

| 能力 | 调用方 |
|---|---|
| `WordDiff.Compare` + `DiffRichText.BuildDeletedLine/BuildAddedLine/WrapDeleted/WrapAdded/BuildPlainLine` | **DiffRows.cs:168-195**（DiffViewer 的全部词级高亮都走这里） |
| 同一组 API | **Merge3Window.cs:245-264**（Ours/Theirs 词级染色） |
| `DiffRichText.BuildPlainLine` | GitWindow.cs:1883（空态提示） |

→ **DiffViewer 已完整接入词级高亮**，不是缺口。

### 4.2 真正未接入的能力

1. **`WordDiff.BuildRichText(...)`（WordDiff.cs:202-219）零调用方**。
   它允许调用方**自定义高亮标记串**（参数 `deletedMarkOpen/Close`、`addedMarkOpen/Close`），而 `DiffRichText` 把标记硬编码为 `<mark=#RRGGBBAA>`。也就是说：项目里并存两套「片段→富文本」实现，一套（DiffRichText）在用，一套（BuildRichText）只在 GitWindow.cs:601-604 冒烟里被断言。属于**死代码/重复实现**，建议二选一（要么删 BuildRichText，要么把 DiffRichText 改为委托它并传入主题色标记）。
2. **`DiffFold.FoldLabel` 声称 "click to expand" 但不可展开**（DiffRows.cs:40、DiffViewer.cs:208-212 只设样式不挂事件）→ 折叠是单向死路，400 行以上的 diff 只能看 hunk 摘要。
3. **`GitSession` 层有三个 hunk 操作方法 UI 从未调用**：
   - `GitSession.ApplyWorktreeHunk(path, hunkIndex, mode)`（GitSession.cs:1084）
   - `GitSession.UnstageHunk(path, hunkIndex)`（GitSession.cs:1091）
   - `GitSession.RunDiffUnified0Public()`（GitSession.cs:1117，U0 无上下文 diff）
   DiffViewer 只用 `ApplyHunk(diffOutput, fileIndex, hunkIndex, mode)`（DiffViewer.cs:155）。后两者对应「暂存区视图的 Unstage hunk」与「U0 采集」，即 §1.6.5 提到缺的 `--cached` 视图所需的半边能力**已在数据层就绪**。
4. **`Merge3Window` 的 `blobs.Base` 被加载但从未显示**（Merge3Window.cs:210 的 `out _`）→ 三列视图的 Base 列数据已在手，缺 UI。
5. **`GitSession.ResolveConflictDelete(path, keptSide)`（GitSession.cs:970）** 无 UI 入口（Merge3Window 只用 `AcceptConflictSide`）。
6. **`GitSession.PullRebase(remote, branch)`（GitSession.cs:1037）** 无 UI 入口（BranchesPanel 的 Update 走 `Pull()`）。

---

## 5. 其他性能隐患（除两项硬伤外）

| # | 位置 | 问题 | 量化 / 影响 |
|---|---|---|---|
| P1 | GitWindow.cs:2259-2266 + `StartPoll` | `IsRendered()` 只覆盖「Dock 标签未激活」，被遮挡/最小化时仍轮询 | 后台标签已优化，但遮挡窗口仍每 1.5s 跑一次 `git`；文档自认 |
| P2 | GitWindow.cs:2311 `s.GetFingerprint()` 在**主线程**执行 | 递归 `Directory.GetFiles(refs, "*", AllDirectories)` + 逐文件 `FileInfo` | 1000+ refs 的仓库主线程 STW 数毫秒~数十毫秒；**与「git I/O 全部搬后台」的注释目标相反**（fingerprint 不走 git 进程但走文件系统） |
| P3 | GraphTable.cs:261 `arrowHits.Add(...)` 只在 `SetData` 清空 | 重绘累积、无上限 | 每次长边箭头重绘都追加；点击 N 次后列表含 N×箭头数 项；内存单调增长 + `HitTestArrow` 遍历变慢 |
| P4 | BranchesPanel.cs:114 `Rebuild()` 全量 Clear+重建 | 每次指纹变化/刷新/折叠切换/选中变更都重建 | 选中一行 → `SetSelected` → `Rebuild` → 全部分支行 VisualElement 重建（含 `MouseEnter/Leave` 回调重挂） |
| P5 | BranchesPanel.cs:397-405 `RunOp` 同步执行 Push/Fetch/Merge/Rebase | 网络 git 操作阻塞 UI 线程 | push 到慢远程直接卡死编辑器；同仓库 GitWindow 已全部 `Task.Run`，此处是遗漏 |
| P6 | GraphLayout.cs:63 / PermanentLinearGraph.cs:33-49 `GetParentNodes/GetChildNodes` 每次 `new List` | 引擎构建期每节点调用 | 200 节点 ⇒ 数百次小 List 分配；1000 节点 ⇒ GC 压力明显 |
| P7 | EdgesInRow.cs:50 `current.RemoveAll(...)` | O(n) 查找 + 移除 | 在途边集合大时整体 O(n²) |
| P8 | ChangesTree.cs:246-259 `dirSet.Where(...)` 递归 | 每层扫全目录集 | 深路径 Unity 工程（`Assets/A/B/C/...`）下分组劣化 |
| P9 | DiffViewer.cs:96-112 `RebuildRows` 全量建行 | 万行 diff ⇒ 4 万 VisualElement | 无虚拟化（对比 ChangesTree 的 TreeView 是正确的） |
| P10 | DiffViewer.cs:115-118 `RefreshData` 只 `Repaint` | hunk 操作后行文本不刷新 | 数据一致性 bug，非纯性能 |
| P11 | I18n.cs:390 `L(key)` 缺失键每次 `Debug.LogWarning` | 拼错键即每帧告警 | 刷屏 + Console 卡顿 |
| P12 | WordDiff.cs:160 `int[n+1,m+1]` 全矩阵 | 256×256 ≈ 260KB/行对 | 大量变更行时 GC 压力；无 Myers/增量 |
| P13 | GitWindow.cs:2229 `LoadHistory(200)` 硬编码 | 无分页/无限滚动 | 大仓库只能看最近 200 条；分支筛选是全量拉 + 内存过滤 |

---

## 6. 与 Rebased / IntelliJ 差距的初步索引（供矩阵汇总）

> 本节只列「本仓库**没有**且 JetBrains/Rebased 侧通常有」的项，详细分级（已有/部分/缺失）由矩阵汇总成员完成。

- **Log 面板**：无并排 diff、无按目录/作者/日期过滤、无长列表虚拟化（§2）、无「高亮当前分支只显示其历史之外」的图形化区别、无 commit 多选批量操作、无 Squash/Interactive rebase/Reword、无 stash 列表。
- **Blame**：IMGUI 无虚拟化（§3）、无跳到提交/复制 hash、无 `-w` 选项。
- **Diff**：无 side-by-side、无 Fold 展开（§4.2）、无 `--cached` 暂存区视图（数据层已备）、无字符级/行内跳转、无「ignore whitespace」开关。
- **3-way 冲突**：无 Base 列（数据已备）、无逐冲突块接受、无可编辑结果区。
- **分支面板**：操作同步阻塞 UI（P5）、无 stash、无双分支互比（只支持 vs current）。
- **远程/子模块/LFS**：无 submodule UI、无 LFS UI、无 remote prune。
- **窗口框架**：Tab 仅 2 个、无工具窗 dock 化、无设置页（Commit 页无 GPG/模板路径配置）。

---

## 7. 结论与建议优先级

| 优先级 | 项 | 依据 |
|---|---|---|
| **P0** | BlameWindow IMGUI → UITK + 虚拟化 | 唯一大数据量 IMGUI，千行文件即不可用（§3） |
| **P0** | GraphTable 虚拟化 + `arrowHits` 清理 | 200 行已卡，扩窗即崩；命中泄漏是叠加 bug（§2、P3） |
| **P1** | BranchesPanel 的 Push/Fetch 异步化 | 网络操作阻塞编辑器（P5） |
| **P1** | `GetFingerprint` 移出主线程 | 与自述的「git I/O 全后台」目标矛盾（P2） |
| **P1** | DiffViewer 虚拟化 + Fold 可展开 + `--cached` Unstage hunk 接线 | 数据层已备，UI 缺口明确（§4.2、P9、P10） |
| **P2** | Merge3Window Base 列 + 逐冲突块接受 | 数据已备（§4.2） |
| **P2** | CompareWindow / RemoteManagerWindow 迁 UITK | 技术债统一（§3 表 #2 #3） |
| **P2** | 死代码清理：`WordDiff.BuildRichText` 或 `DiffRichText` 二选一 | 重复实现（§4.2） |
| **P3** | 引擎分配优化（GraphLayout/EdgesInRow/RowPrinter） | GC 压力（P6-P7） |
| **P3** | LoadHistory 分页 / 无限滚动 | 200 上限（P13） |

---

## 附录 A：UI 文件清单与规模

| 文件 | 行数 | UI 框架 |
|---|---|---|
| Editor/GitWindow.cs | 2896 | UITK |
| Editor/BranchesPanel.cs | 585 | UITK |
| Editor/ChangesTree.cs | 372 | UITK（TreeView 虚拟化） |
| Editor/Diff/DiffModels.cs | 299 | 纯数据 |
| Editor/Diff/DiffRows.cs | 214 | 纯数据 |
| Editor/Diff/WordDiff.cs | 221 | 纯算法 |
| Editor/Diff/DiffViewer.cs | 257 | UITK |
| Editor/Diff/DiffRichText.cs | 86 | 纯字符串 |
| Editor/Diff/Merge3Window.cs | 314 | UITK |
| Editor/GraphEngine/RowPrinter.cs | 223 | 纯算法 |
| Editor/GraphEngine/PermanentLinearGraph.cs | 128 | 纯算法 |
| Editor/GraphEngine/GraphLayout.cs | 92 | 纯算法 |
| Editor/GraphEngine/EdgesInRow.cs | 60 | 纯算法 |
| Editor/GraphTable.cs | 313 | UITK（Painter2D 自绘） |
| Editor/BlameWindow.cs | 67 | **IMGUI** |
| Editor/BranchPopups.cs | 139 | **IMGUI**（CompareWindow） |
| Editor/RemoteManagerWindow.cs | 128 | **IMGUI** |
| Editor/PromptDialog.cs | 51 | **IMGUI** |
| Editor/I18n/I18n.cs | 400 | 无 UI |
| Editor/I18n/LanguageWindow.cs | 319 | UITK（ListView 虚拟化） |
| Editor/I18n/LanguagePackLibrary.cs | 328 | 无 UI |
| Editor/I18n/I18nKeys.cs | 250 | 无 UI |
| Editor/I18n/I18nSmokeTest.cs | 351 | 批处理 |
| Editor/I18n/FlatJson.cs | 178 | 无 UI |
| Editor/I18n/LanguagePack.cs | 108 | 无 UI |
| Editor/I18n/I18nTools.cs | 61 | CLI |
| Editor/Templates/IgnoreTemplateWindow.cs | 336 | UITK（ListView 虚拟化） |
| Editor/Templates/GitIgnoreTemplateLibrary.cs | 194 | 无 UI |
| Editor/Templates/GitIgnoreWriter.cs | 176 | 无 UI |
| Editor/Templates/GitIgnoreTemplate.cs | 177 | 无 UI |
| Editor/Templates/IgnoreTemplateSmokeTest.cs | 254 | 批处理 |
| Editor/GitContextMenu.cs | 102 | UITK 桥 |
| Editor/GitSession.cs | 1183 | 无 UI（数据层） |

## 附录 B：核查方法与命令

- 文件枚举：`Get-ChildItem -Recurse -File -Include *.cs | Group-Object DirectoryName`
- IMGUI 定位：`grep "void OnGUI"` → 4 处（BlameWindow / BranchPopups / RemoteManagerWindow / PromptDialog）
- 虚拟化反证：`grep "new ListView|new TreeView|virtualization|fixedItemHeight"` → 只有 ChangesTree(TreeView) / Merge3Window(ListView) / LanguageWindow(ListView) / IgnoreTemplateWindow(ListView) 4 处；GraphTable 与 DiffViewer 均不在列
- `WordDiff`/`DiffRichText` 调用方：`grep "BuildRichText|DiffRichText\.|WordDiff\."` → BuildRichText 仅 GitWindow.cs:601-604 冒烟断言
- 未接线数据层 API：`grep "public ... \w+\("` on GitSession.cs + 交叉验证 UI 调用方
