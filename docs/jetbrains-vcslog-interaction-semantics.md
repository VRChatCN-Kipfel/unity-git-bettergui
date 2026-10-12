# JetBrains git log 面板交互语义清单（IntelliJ VcsLog）

> 调研人：log-researcher ｜ 任务 t1 ｜ 源码基线：`D:\.cache\rebased-src`（IntelliJ Community 源码 shallow clone）
> 对照仓库：`unity-git-bettergui`（Unity 2022.3 UIElements 实现，下称"本仓库"）
> 结论口径：每条语义给出「源码路径:行号」证据 + 「本仓库对应实现 / 差距」。

---

## 0. 面板总体架构（证据链入口）

| JetBrains 组件 | 证据 | 职责 |
|---|---|---|
| `MainFrame` | `platform/vcs-log/impl/src/com/intellij/vcs/log/ui/frame/MainFrame.java:59-197` | 组装 toolbar + graph table + changes browser + details panel + diff preview，装导航历史 `MainFrame.java:191` |
| `VcsLogGraphTable` | `.../ui/table/VcsLogGraphTable.java:131-230` | JTable 子类，单 `GraphTableModel`，列模型 + cell renderer/controller 双层 |
| `GraphCommitCellRenderer` | `.../ui/render/GraphCommitCellRenderer.kt:51-158` | Commit 列的单元格渲染器：图谱 + refs 标签 + 消息文本同格绘制 |
| `VcsLogClassicFilterUi` | `.../ui/filter/VcsLogClassicFilterUi.kt:59-152` | 工具栏筛选体系（branch/user/date/path/text/graph options） |
| `CommitDetailsListPanel` | `.../ui/details/CommitDetailsListPanel.kt:40-199` | 多选提交详情（每个提交一个 panel + 分隔线） |

本仓库对应：`Editor/GitWindow.cs` 的 `BuildLogPage()`（`Editor/GitWindow.cs:2747-2785`）—— 左 `GraphTable` + 右（`ChangesTree` + `detailText`），无列模型、无 details panel 抽象。

---

## 1. 图谱列渲染与虚拟化机制（对照本仓库全量绘制硬伤）

### 1.1 JetBrains：JTable 的"按需单元格"虚拟化

1. **行数不落地为对象**：`GraphTableModel.getRowCount()` 直接返回 `visiblePack.visibleGraph.visibleCommitCount`（`.../ui/table/GraphTableModel.kt:46-48`）——只有计数，不物化行对象。本仓库 `GraphTable.SetData()` 把 `List<GitLogEntry>` 整表转成 `List<Label>` + `List<VisualElement>`（`Editor/GraphTable.cs:119-153`）。
2. **只渲染可见行**：Swing JTable 只对 viewport 内行调用 `getTableCellRendererComponent`；渲染器按行取 print elements（`GraphTableModel.kt:97-100 getPrintElements(row)` → `RowInfo.printElements`），未见过的数据不取。本仓库 `PaintGraph` 遍历 `printer.Rows` 全表画边与节点（`Editor/GraphTable.cs:247-310`），`graphColumn.style.height = printer.Rows * RowHeight` 全表高度（`Editor/GraphTable.cs:114`）。
3. **行级缓存**：`PrintElementGeneratorImpl` 用 `SLRUMap<Int, List<GraphElement>>(100, 200)` 缓存每行可见元素带（`.../graph/impl/print/PrintElementGeneratorImpl.kt:39, 246-268, 282`）。
4. **元数据预取窗口**：取某行 metadata 时连带预载 `UP_PRELOAD_COUNT=20 / DOWN_PRELOAD_COUNT=40`（`GraphTableModel.kt:126-137, 149-150`），并按需触发 `requestMore` 追加翻页（`GraphTableModel.kt:63-65`）。
5. **按需宽度估算**：`recommendedWidth` 只采样前 `SAMPLE_SIZE=20000` 个节点做加权均值+方差（`PrintElementGeneratorImpl.kt:53-124, 283-284`），不是全图统计。

**结论（性能差距）**：本仓库 `RowPrinter.Build` 一次性为**全部**行构建排序元素带与打印元素（`Editor/GraphEngine/RowPrinter.cs:91-143`），`SetData` 又一次性创建全部 Label/VisualElement，`PaintGraph` 每帧全表重画——O(N) 元素数 × 每次 repaint。JetBrains 是 O(可见行) 渲染 + 行级 LRU 缓存。大仓库（万级提交）下这是本仓库最重的性能硬伤；且 `Select()` 内 `graphColumn.MarkDirtyRepaint()`（`Editor/GraphTable.cs:193`）会触发整表重绘。

### 1.2 per-cell graphWidth（行内槽位口径）

- JetBrains 每行单独算图谱宽度：`GraphCommitCellUtil.getGraphWidth(table, printElements)`——取本行元素最大槽位（边取两端中点），`maxIndex++`，再与 `min(MAX_GRAPH_WIDTH=6, visibleGraph.recommendedWidth)` 取大，乘以 `elementWidth` 加 `graphTextGap`（`.../ui/render/GraphCommitCellUtil.kt:14-33`）。随后 `appendTextPadding(graphWidth)` 把消息文本推到图谱右侧（`GraphCommitCellRenderer.kt:230-246`；WIP 行同样 `GraphCommitCellRenderer.kt:341-346`）。
- 本仓库已移植同口径：`RowPrinter.RowWidth(r) = sortedElements[r].Count`（`Editor/GraphEngine/RowPrinter.cs:66-71`），`SetData` 用 `rowOffsets[r] = RowWidth(r)*LaneWidth + 2` 作为 `paddingLeft`（`Editor/GraphTable.cs:105-107, 126`），`graphWidthPx = LaneWidth*maxWidth + 8`（`Editor/GraphTable.cs:100-103`）。**语义一致**；差距是没有 `recommendedWidth` 下限（JetBrains 至少保留 6 槽位宽，图谱列不抖动），也没有"图谱列占位 vs 文本区"的列边界概念。

### 1.3 绘制几何参数

- `PaintParameters.java:9-43`：`ROW_HEIGHT=22`、`WIDTH_NODE=16`、`CIRCLE_RADIUS=4`、`THICK_LINE=1.5`、`SELECT_THICK_LINE=2.5`、`GRAPH_TEXT_GAP=2`，全部按行高缩放（`scaleWithRowHeight`）。
- 本仓库 `Editor/GraphTable.cs:16-18`：`RowHeight=22`、`LaneWidth=16`、`NodeRadius=4`；线宽 0.4/1.0（`Editor/GraphTable.cs:265`）、选中环 1.4（`Editor/GraphTable.cs:290-291`）。几何一致，线偏细、选中用"同色圆环"而非 JetBrains 的加粗重绘。
- 选中元素的绘制顺序：JetBrains 先把选中元素用 `MARK_COLOR`(黑) 画一遍，再用本色画（`SimpleGraphCellPainter.kt:39-57`）——即"选中=黑色描边+本色填充"。

### 1.4 其它列 / 行高机制（本仓库完全缺失）

- 列模型可增删/排序/隐藏：`VcsLogGraphTable.onColumnOrderSettingChanged()`（`VcsLogGraphTable.java:322-342`）、Root 列固定宽度且不可拖动（`VcsLogGraphTable.java:603-620`）、动态列宽按数据估算并封顶 300px / 1000 行（`VcsLogGraphTable.java:136-137, 484-551`）、Commit 列吃掉剩余宽度（`VcsLogGraphTable.java:499-506`）。
- 行高由渲染器决定：`getRowHeight() → myGraphCommitCellRenderer.getPreferredHeight`（`VcsLogGraphTable.java:887-895`），高度 = max(refs 高度, 字体高度+垂直 padding)（`GraphCommitCellRenderer.kt:289-311`）。
- 悬停行背景：`getStyle(... row == getHoveredRow(this))` 混入 `HOVERED_BACKGROUND`（`VcsLogGraphTable.java:814-821`）；本仓库无 hover 态。
- 行型态着色：`RowType.UNMATCHED` 置灰（`VcsLogGraphTable.java:773-777`）；current-branch 背景高亮（`.../ui/highlighters/CurrentBranchHighlighter.java:27-57`）；merge 提交前景置灰（`.../ui/highlighters/MergeCommitsHighlighter.java:20-27`）。本仓库只有"选中行蓝底"（`Editor/GraphTable.cs:233-244, 288-295`）。

---

## 2. 筛选体系（ToolbarSearchField + branch/user/date/path + breadcrumbs）

### 2.1 工具栏筛选器集合

`VcsLogClassicFilterUi` 一次构造 6 个 filter model：branch / user / date / structure(path) / text / parent（`.../ui/filter/VcsLogClassicFilterUi.kt:80-99`）；`createActionGroup()` 依序产生 branch、user、date、path、graph-options 五个工具条入口（`VcsLogClassicFilterUi.kt:148-152`）；任一 model 变化即 `filterConsumer.accept(getFilters())` 并广播 `onFiltersChanged`（`VcsLogClassicFilterUi.kt:93-99`）。过滤器集合 = branch + text + structure + date + user + parent（`VcsLogClassicFilterUi.kt:154-165`）。

**本仓库**：只有一个"分支筛选"下拉按钮（`Editor/GitWindow.cs:2577-2580, 2646-2660`），落盘 key `kf.gitui.graph.filter`（`Editor/GitWindow.cs:2551`，加载时校验合法性 `Editor/GitWindow.cs:2201-2210`），语义是单选/不选（"All branches / Current branch"，`Editor/GitWindow.cs:2674-2712`）。**user / date / path / text / regex / no-merges / graph-options 全部缺失**。分支面板内另有独立搜索框（`Editor/BranchesPanel.cs:51, 102-117`，空格分词全部命中），与 log 面板筛选是两套东西。

### 2.2 文本筛选（ToolbarSearchField 等价物）

- 字段 = `SearchFieldWithExtension(actions toolbar, SearchTextField)`（`VcsLogClassicFilterUi.kt:88-90`），空态提示 "hash / message / author"（`VcsLogClassicFilterUi.kt:228`）。
- 输入即筛：`DocumentAdapter.textChanged → applyFilter(false)`，受 registry `vcs.log.filter.text.on.the.fly` 控制（`VcsLogClassicFilterUi.kt:231-235, 284-286`）；回车入历史（`VcsLogClassicFilterUi.kt:230, 251-254`），历史 key `Vcs.Log.Text.Filter.History`（`VcsLogClassicFilterUi.kt:276`）。
- 一个字段同时产生 text + hash 两种过滤器：`setFilterText` 同时建 `fromPattern(text)` 与 `fromHash(text)`（`.../ui/filter/TextFilterModel.kt:95-102`）；regex / match-case 是 UI 属性，改变即重建过滤器（`TextFilterModel.kt:24-25, 28-38, 89-93`）。
- 字段内嵌动作按钮（regex / match case 切换，选中态换图标）：`VcsLogClassicFilterUi.kt:114-132, 287-311`；聚焦快捷键 `Vcs.Log.FocusTextFilter`（`.../ui/VcsLogActionIds.java:22`，`VcsLogClassicFilterUi.kt:280`）。
- 命中高亮：文本过滤器带 matching ranges 时对单元格做二次高亮（`GraphCommitCellRenderer.kt:265-272`）。
- **本仓库**：log 面板无搜索框（`Editor/GraphTable.cs` 无任何文本输入），消息文本是 `Label` 只读展示（`Editor/GraphTable.cs:134`）。

### 2.3 筛选器 chip 控件（FilterComponent）

- 形态 = 「名称标签 + 当前值标签 + 尾部箭头/关闭按钮」：`FilterComponent.initUi()`（`.../util/ui/FilterComponent.java:77-128`）；未选中显示 `All`，选中显示当前值；尾部图标在"未选中=ArrowDown / 选中=Close"间切换（`FilterComponent.java:130-145`）。
- 键盘：`Enter` / `Down` 开弹窗，`Delete`（= `ACTION_DELETE` 快捷键集）清除筛选（`FilterComponent.java:199-220`）；清除按钮 tooltip 带快捷键说明（`FilterComponent.java:136-141`）。
- 三种标签绘制模式：ALWAYS / NEVER / WHEN_VALUE_NOT_SET（`FilterComponent.java:79-84, 308-312`）。
- 无障碍：accessible role = POPUP_MENU，两个动作 show popup / clear（`FilterComponent.java:381-443`）。
- **本仓库**：分支筛选按钮只做"按钮+菜单"（`Editor/GitWindow.cs:2646-2660`），无 chip 值展示、无 Enter/Down/Delete 语义、无清除态。

### 2.4 branch / user / date / path 各自语义

**Branch**（`.../ui/filter/BranchFilterPopupComponent.java`）
- 多值弹窗 + speed search（`:94-96, 205-246`），值可为多个分支名或 `a..b` 区间语法（分隔符含 `..`，`:84-91`）。
- 收藏星标：点击列表行内的星标图标即 `toggle()` 收藏，不改变筛选（`:156-202, 218-229`）。
- 最近使用的筛选组合（`getRecentValuesFromSettings`，`:106-108, 124-132`）；`PredefinedValueAction` 选中后 `rememberValuesInSettings`（`MultipleValueFilterPopupComponent.java:146-150, 50-56`）。
- 可用值受"可见 root"约束（`:116-122`）。

**User**（`.../ui/filter/UserFilterPopupComponent.java`）
- 特殊值 `me`（当前用户）置顶（`:51-53, 60, 100-103`）；候选用户从 `logData.getAllUsers()` 收集并按姓名排序去重（`:105-114`）；speed-search 列表与静态列表合并（`:73-79`）。

**Date**（`.../ui/filter/DateFilterPopupComponent.java`）
- 快捷项"最近一天 / 最近一周"（`:52-64）+ "Select…" 对话框选 after/before 区间（`:81-112`）；文案区分 since / until / 区间三段（`:29-45`）。

**Path / Structure**（`.../ui/filter/StructureFilterPopupComponent.java`）
- 三个入口：Edit folders（多行文本编辑，`:406-448）、Select folders（目录树勾选，`:372-404）、Recent（历史结构筛选，`:207-209, 460-501）。
- Root 可见性切换：普通点击勾选/取消，Ctrl/Cmd 点击 = 仅看该 root（`:312-370`）；结构筛选存在时 root 勾选禁用（`:367-369`）。
- 文案：单个路径全显，多个路径显示"第一个 + N"（`:130-149`）；tooltip 列出前 10 项 + "..."（`:182-194`）。
- 相对路径基于所有 root 的公共祖先计算（`:263-277`）。

**Graph options**（`.../ui/filter/VcsLogGraphOptionsChooserGroup.java`）
- 排序类型（含 Bek）+ LinearBek / FirstParent 选项 + No merges（`:50-75）；非默认选项时图标加角标（`:86-92`）。

### 2.5 空态与面包屑（breadcrumbs）

- 空态文案分级：无筛选且无提交 → "no commits" + 提交动作链接；有筛选无结果 → "no commits matching" + **Reset filters** 链接；加载错误 → 错误信息 + refresh 链接（`.../ui/frame/VcsLogMainGraphTable.java:50-87`，`VcsLogFilterUiEx.java:51-54`，`VcsLogUiUtil.java:151-153`）。
- **面包屑：VcsLog 面板没有 breadcrumbs 组件**。检索 `D:\.cache\rebased-src` 全仓，breadcrumbs 只存在于编辑器/diff（`platform/platform-impl/src/com/intellij/xml/breadcrumbs/BreadcrumbsPanel.java` 等）。Git Log 的"当前位置表达"完全由工具栏 filter chip 的当前值标签承担。任务描述中的 "breadcrumbs" 在本面板语境下应理解为 **filter chip 的当前值/汇总文本**，而非独立面包屑控件。
- 本仓库：仅有 `graphStatus` 单行状态文本（`Editor/GitWindow.cs:2450-2453`），无空态分级、无 reset-filters 链接、无 chip 值汇总。

---

## 3. refs 标签（VcsLogLabelPainter 类型着色与 groupForTable 分组）

### 3.1 分组：`groupForTable`

`VcsLogLabelPainter.customizePainter` 先调 `refManager.groupForTable(references, isCompact, showTagNames)` 得到 `List<RefGroup>`（`.../ui/render/VcsLogLabelPainter.kt:17-25`）。

Git 实现 `GitRefManager.groupForTable`（`plugins/git4idea/backend/src/log/GitRefManager.kt:93-132`）：
1. 按 `labelsComparator` 排序：HEAD > CURRENT_BRANCH > master/main > origin/master > LOCAL_BRANCH > REMOTE_BRANCH > TAG > OTHER（`GitRefManager.kt:190-217, 232-259`）。
2. 按 type 分组后取出 HEAD（`:99`）。
3. **tracked 合并**：本地分支与其 upstream 远程分支合并为一个组，组名 `"<remote> & <local>"`（`:296-332, 103-107`）。
4. **当前分支单独成组并置最前**（`:109-113`）。
5. `buildGroups`：非 compact 时 branch 逐个一组，tag 合并为一组（tag 名仅在 `showTagNames` 时显示）；compact 时全部并成一个组（`.../impl/SimpleRefGroup.kt:27-52`）。
6. detached HEAD 时，HEAD 组以 `DetachedHeadRefGroup`（带 warning 图标）插到最前（`:118-131`；`LabelPainter.java:191-200`）。

### 3.2 着色

- `SimpleRefGroup.getColors()`：按 ref type 取 `type.backgroundColor`，**同一组内同色 ref 出现 >1 次时颜色重复一次**（用于画双色标签图标）（`SimpleRefGroup.kt:18-23`）。
- ref type 颜色常量：HEAD / LOCAL_BRANCH / REMOTE_BRANCH / TAG / OTHER（`GitRefManager.kt:264-286`）。
- 图标 = 标签形状（tag shape），多色叠画：`LabelIcon.paintIcon`（classic 叠色 / new UI `TagPainter`），宽度 = `SIZE + 2*(labelsCount-1)` 缩放（`.../ui/render/LabelIcon.java:65-127`）。
- 文字色：new UI 用 `VersionControl.Log.Commit.Reference.foreground`，否则 `BranchPresentation.TEXT_COLOR`；选中时取表格基础前景（`GraphCommitCellRenderer.kt:220-228`）。
- 背景：非 compact 时标签有灰色圆角底（`BranchPresentation.getBranchPresentationBackground`），选中时无（`LabelPainter.java:305-317, 364-370`）。
- 名称截断：超长先按第一个 `/` 折成 `..rest`，再按可用宽度缩到 `MAX_LENGTH=22` + 省略号（`LabelPainter.java:319-332`）。
- 对齐与紧凑：`LABELS_LEFT_ALIGNED`（图谱左/右）、`COMPACT_REFERENCES_VIEW`、`SHOW_TAG_NAMES` 三个开关（`.../impl/CommonUiProperties.java:12-16`；动作 `AlignLabelsAction`/`CompactReferencesViewAction`/`ShowTagNamesAction`）。
- refs tooltip：鼠标在 refs 区显示 `TooltipReferencesPanel`（完整 ref 列表），detached head 区显示警告说明（`GraphCommitCellRenderer.kt:84-105`；`LabelPainter.java:440-450`）。
- 收藏：`isFavorite/setFavorite` 由 `GitRefManager` 委托 branch manager（`GitRefManager.kt:161-171`），筛选弹窗里可切换。

### 3.3 本仓库对应与差距

`Editor/GraphTable.cs:159-182 MakeRefChip`：圆角实心 chip + 白字，按 `RefType` 四色（Head 蓝 / Local 绿 / Remote 灰 / Tag 琥珀），HEAD 加粗。**差距**：无 `groupForTable`（无 tracked 合并、无当前分支优先、无 detached HEAD 组）、无多色标签图标、无名称截断、无 compact/left-align/tag-names 开关、无 refs tooltip、无收藏。

---

## 4. 长边（long edge）判定与箭头

### 4.1 判定与阈值

`PrintElementGeneratorImpl`（`.../graph/impl/print/PrintElementGeneratorImpl.kt`）：

- 常量：`LONG_EDGE_SIZE = 30`、`LONG_EDGE_PART_SIZE = 1`；显示长边时 `VERY_LONG_EDGE_SIZE = 1000` / `VERY_LONG_EDGE_PART_SIZE = 250`（`:277-281`）。构造参数随 `showLongEdges` 切换：`longEdgeSize / visiblePartSize / edgeWithArrowSize`（`:44-51`）——**注意 `edgeWithArrowSize` 恒为 `LONG_EDGE_SIZE`（显示长边时）或 `Integer.MAX_VALUE`（隐藏时）**。
- 可见性：`isEdgeVisibleInRow = (down - up < longEdgeSize) || attachmentDistance <= visiblePartSize`（`:242-244, 270-272`）——长边中部不绘制，但**泳道槽位保留**。
- 箭头：`getArrowType(normalEdge, row)`（`:214-235`）
  - `edgeSize >= longEdgeSize` 且 `upOffset == visiblePartSize` → 在 `up+1` 行画 **向下**箭头；
  - `downOffset == visiblePartSize` → 在 `down-1` 行画 **向上**箭头；
  - `edgeSize >= edgeWithArrowSize` 且 `upOffset == 1` / `downOffset == 1` → 端邻行箭头（这是"显示长边"模式：所有 ≥30 跨度的边都在两端各画一个箭头）。
- 特殊边 `DOTTED_ARROW_UP / DOTTED_ARROW_DOWN / NOT_LOAD_COMMIT` 单独产箭头（`GraphEdgeType.java:22-23`；`PrintElementGeneratorImpl.kt:192-212`；`.../elements/TerminalEdgePrintElement.java`）。
- 开关：`MainVcsLogUiProperties.SHOW_LONG_EDGES = "Graph.ShowLongEdges"`（`.../impl/MainVcsLogUiProperties.java:16`），动作 `ShowLongEdgesAction`，属性变化 → `actionController.setLongEdgesHidden(...)`（`.../ui/CommonVcsLogUiImpl.java:85-114`）。

### 4.2 箭头的交互（点击跳转 + tooltip）

- 命中：`GraphCellPainter.getElementUnderCursor` 先测节点（圆内）再测边（线段距离）（`SimpleGraphCellPainter.kt:59-77, 111-123`）。
- 点击：`performMouseClick → performGraphAction(MOUSE_CLICK)`（`.../ui/table/GraphCommitCellController.java:57-64, 93-105`）；`GraphAnswer.commitToJump` → `jumpToGraphRow(row, true)` 居中滚动并选中（`GraphCommitCellController.java:126-135`；`VcsLogGraphTable.java:626-658`）。
- 不可跳时（提交未加载）显示 balloon tooltip："Jump to <hash> / <subject> <author> <date> <time>"（`GraphCommitCellController.java:140-170`）。
- **点击图谱元素不改变行选中**：`shouldSelectCell` 命中 printElement 时返回 false，`changeSelection` 被拦下（`GraphCommitCellController.java:83-86`；`VcsLogGraphTable.java:1093-1127`）。

### 4.3 本仓库对应与差距

`Editor/GraphEngine/RowPrinter.cs`：`LongEdgeSize = 30`（`:36`）、`DecideLongEdge(span,row,up,down)` → ArrowDown(row==up+1) / ArrowUp(row==down-1) / Hidden（`:39-45`），与 JetBrains `visiblePartSize=1` 语义一致；长边只产箭头元素、中部不产绘制元素但槽位保留（`:121-138`）。`Editor/GraphTable.cs:254-263` 画两笔短线箭头并登记 14×14 命中区；`OnGraphClicked` 命中箭头即 `Select(target)` + `ArrowClicked`（`Editor/GraphTable.cs:77-89`）。差距：无 SHOW_LONG_EDGES 开关、无 `edgeWithArrowSize` 第二阈值（跨度 30..∞ 之外没有"邻端箭头"层级）、无箭头 tooltip、无边/节点几何命中（用矩形近似，`Editor/GraphTable.cs:50-55`）。

---

## 5. 提交详情面板（多父分组 "Changes to parent N" 与 DIFF_TO_PARENTS 数据模型）

### 5.1 数据模型：`changesToParents`

`VcsLogAsyncChangesTreeModel.createChangesState`（`.../ui/frame/VcsLogAsyncChangesTreeModel.kt:186-223`）：

- 单选一个提交时，**仅当 `parents.size > 1`** 才构建 `changesToParents: Map<CommitId, Set<Change>>`，键 = 第 i 个父的 `CommitId(parents[i], root)`，值 = `details.getChanges(i)`（即该提交相对第 i 个父的 diff）（`:205-210`）。
- 多选时不建 parent 分组，改为 `VcsLogUtil.collectChanges(details)` 合并（`:196-202`）。
- 上限保护：`maxSize > getShownChangesLimit()`（registry `vcs.log.max.changes.shown`）→ `ManyChanges` 状态，空态给"show anyway"链接（`:137-145`；`VcsLogUtil.java:332-354`；`VcsLogChangesTreeComponents.kt:85-91`）。

### 5.2 树构建：每父一个 Tag 节点

`buildTreeModelSync`（`VcsLogAsyncChangesTreeModel.kt:225-259`）：

- 顶部是普通 changes（`builder.setChanges(changes, null)`）。
- `showChangesFromParents && changesToParents 非空` 时：changes 为空 → 插 "no merge conflicts" 节点（`:245-247`）；否则对每个父插入 `TagChangesBrowserNode(ParentTag(hash, text))` 作为子树根，再 `insertChanges(changesFromParent, parentNode)`（`:248-256`）。
- 节点文本 = `"Changes to parent <shortHash> <subject(≤50)"`（`VcsLogChangesTreeComponents.kt:46-53`，bundle key `vcs.log.changes.changes.to.parent.node`）。
- 开关 `SHOW_CHANGES_FROM_PARENTS`（动作 `ShowChangesFromParentsAction`）：关闭时父分组不显示，空态文案给"Show changes to parents"链接（`VcsLogChangesTreeComponents.kt:96-101`）。
- 反向查询：给定 change 找它属于哪个父分组（`VcsLogChangesTreeComponents.kt:31-35`）。
- 受 path 筛选影响：`collectAffectedChanges` 同时作用于合并视图与各父分组（`:233-239, 296-313`）。

### 5.3 详情面板内容

`CommitDetailsPanel`（`.../ui/details/commit/CommitDetailsPanel.kt`）：消息（HTML，hash 链接可跳提交 `:203-235`）、hash+author+签名状态（`:321-378`）、branches 面板与 tags 面板（分支/非分支分开，`:122-134`；条数上限 registry `vcs.log.max.branches.shown` / `vcs.log.max.tags.shown`，`:81-82`）、root 颜色图标（多 root 时，`:380-438`）、containing branches 折叠面板（默认折叠成 "N branches" 链接，点击展开为文本区，`:237-319`）、外部状态工具条（签名/CI 等，`:66-79, 144-189`）。

多选：`CommitDetailsListPanel` 每个提交一个 panel，中间 1px 分隔线（`CommitDetailsListPanel.kt:107-127`）；超出上限时尾部追加 "showing N of M selected commits"（`:129-150`）。

异步加载：`FullCommitDetailsListPanel` + `ChangesLoadingController`（`SingleTaskController`，新请求取消旧任务，后台线程跑 git、EDT 回填，错误写入空态）（`.../ui/details/FullCommitDetailsListPanel.kt:37-152`）。

### 5.4 本仓库对应与差距

`Editor/GitWindow.cs:2456-2530 RenderChanges` 已实现同构语义：merge 时先 "Merged (all parents)" 节，再逐父 "Changes to parent {hash7}" 节（`:2512-2527`），空合并时提示 "✓ no merge conflicts"（`:2525`），root 提交全树 vs 空树（`:2505-2510`）；分节树由 `ChangesTree.SetFilesSectioned` 承载（`Editor/ChangesTree.cs:96-101, 182-189`），文案 key 见 `Editor/I18n/I18n.cs:40-42`。异步补载用 `Task.Run` + `SynchronizationContext` 回主线程，选中行已变则丢弃（`Editor/GitWindow.cs:2470-2489`）。

差距：
1. 无 `SHOW_CHANGES_FROM_PARENTS` 开关——本仓库始终显示父分组（JetBrains 默认关闭，走空态链接）。
2. 无 changes 数量上限/`ManyChanges` 保护（大 merge 会一次性渲染全部父 diff）。
3. 无多选详情（多选 = 多个 panel + 分隔线 + "N of M" 溢出标签）。
4. 详情内容仅 `detailText` 一段纯文本（`Editor/GitWindow.cs:2492`），无 hash/author/signature/root 色块/containing branches/branches vs tags 分栏，无 hash 链接跳转。
5. 无 path 筛选联动的 affected-changes 过滤（`ShowOnlyAffectedChangesAction`）。
6. 无 `git log --name-status` 之外的 combined diff 归一化（JetBrains `MergedChange` / `VcsStatusMerger`，`.../impl/VcsStatusMerger.kt:119-120`）。

---

## 6. 键盘导航与选中语义

### 6.1 JetBrains

- **选中拦截**：点击命中图谱元素（节点/边/箭头）时不改行选中（`GraphCommitCellController.java:83-86`；`VcsLogGraphTable.java:1093-1127`）。编辑中行被取消选中时移除编辑器（`VcsLogGraphTable.java:1096-1099`）。
- **跳转并居中**：`jumpToGraphRow(graphRow, focus)` → `scrollToRowIndex`；registry `vcs.log.table.show.centered` 开时把目标行滚到视口中央（含底部边界修正）（`VcsLogGraphTable.java:626-658`）。
- **Speed search**：`VcsLogSpeedSearch` 对**可见的元数据列**逐列匹配，命中后 `selectElement → jumpToGraphRow(row, true)`；受 registry `vcs.log.speedsearch` 控制（`.../ui/table/VcsLogSpeedSearch.java:23-73`；`.../ui/frame/VcsLogMainGraphTable.java:41-47`）。元素文本不整体取，而是按列比较（`VcsLogSpeedSearch.java:38-41`）。
- **复制**：`performCopy` 按可见列用空格连接、多行用 `\n`，上限 `MAX_SELECTED_COMMITS = 1000`（`VcsLogGraphTable.java:689-709`；`VcsLogUtil.java:83`）。
- **选区快照**：数据刷新后按 commit 恢复选中（`VcsLogGraphTable.java:304-307, 866-869`；图谱动作导致 `fireTableDataChanged` 后同样恢复（`GraphCommitCellController.java:101-119`）。
- **导航历史**：选中变化即 pushQueryPlace，可前进/后退回到某提交（`VcsLogUiUtil.java:115-123, 166-207`；`MainFrame.java:191`）。
- **焦点遍历顺序**：graph table → changes browser → diff preview → text filter（`MainFrame.java:269-279`）。
- **滚动副作用**：viewport 变化时刷新 Root 列可见行的 model 事件、重算 links、清空选区快照（`VcsLogGraphTable.java:828-844`）；链接解析只对可见行做（`VcsLogGraphTable.java:242-254`）。
- **列宽/列序键盘**：`ScrollingUtil.installActions(this, false)` 安装表格滚动快捷键（`VcsLogGraphTable.java:228`）；列序持久化且 Root 列不可移动（`VcsLogGraphTable.java:1141-1180`）。
- **Go to hash/ref**：弹窗内补全 ref（带 root 色点），回车异步跳转（`.../ui/actions/GoToHashOrRefPopup.java:57-134`）。
- **空态动作链接**（refresh / reset filters / commit）（`VcsLogMainGraphTable.java:50-87`）。

### 6.2 本仓库对应与差距

`Editor/GraphTable.cs`：仅有鼠标点击——图谱列点击先测箭头命中区，否则按 `pos.y / RowHeight` 选行（`Editor/GraphTable.cs:77-89`）；消息行点击选中并挂右键菜单（`Editor/GraphTable.cs:144-149`，弹出前先 `Select(row)`，与 JetBrains "右键先选中" 一致）；`RowSelected` 事件驱动详情（`Editor/GitWindow.cs:2758`）。

差距（全部缺失）：
1. 无键盘导航（上下键移动选中、Home/End、PageUp/Down），Unity IMGUI 内也未接 `Event.current` 键盘分支（全仓仅 `Editor/PromptDialog.cs:43` 用了一次 KeyDown）。
2. 无 speed search、无 Ctrl+C 复制、无 Ctrl/Shift 多选（`SelectionType.Single` 级语义都没有，`Editor/GraphTable.cs:184-195` 只支持单选）。
3. 无"点击图谱元素不改选中"的区分（本仓库点箭头会同时选中对端行——语义接近 JetBrains 的 jump，但缺少"仅跳转不改选中"的档位）。
4. 无选中恢复（刷新后选中丢失）、无导航历史、无 Go to hash/ref 弹窗。
5. 无焦点遍历策略与快捷键安装点。

---

## 7. 差距汇总矩阵（log 面板范围）

| # | 语义 | JetBrains 证据 | 本仓库状态 |
|---|---|---|---|
| 1 | 行级虚拟化 / 只渲染可见行 | `GraphTableModel.kt:46-48`；JTable renderer | **缺失**：全表建元素 + 全表 Label + 全表重绘（`GraphTable.cs:114, 119-153, 247-310`） |
| 2 | 行级 LRU 缓存 + 元数据预取窗口 | `PrintElementGeneratorImpl.kt:39,282`；`GraphTableModel.kt:126-137` | 缺失（`RowPrinter` 一次构建） |
| 3 | per-cell graphWidth + recommendedWidth 下限 | `GraphCommitCellUtil.kt:14-33` | **部分**：槽位口径已有（`RowPrinter.cs:66-71`），无 recommendedWidth |
| 4 | 列模型（Root/Commit/Author/Date/Hash…）、列序持久化、动态列宽 | `VcsLogGraphTable.java:322-342, 484-551, 603-620` | 缺失（单列） |
| 5 | hover 行 / UNMATCHED 灰 / current-branch 底 / merge 灰 | `VcsLogGraphTable.java:773-821`；highlighters | 缺失 |
| 6 | 筛选器 chip（名称+值+箭头/关闭，Enter/Down/Delete） | `FilterComponent.java:77-128, 199-220` | 缺失（只有一个按钮菜单） |
| 7 | 文本筛选（regex/match-case/历史/即输即筛/命中高亮） | `VcsLogClassicFilterUi.kt:223-311`；`TextFilterModel.kt` | 缺失 |
| 8 | user / date / path(root+structure) 筛选 | `UserFilterPopupComponent.java`；`DateFilterPopupComponent.java`；`StructureFilterPopupComponent.java` | 缺失 |
| 9 | branch 多选 + `a..b` 区间 + 收藏 + recent | `BranchFilterPopupComponent.java:84-132, 156-202` | 部分（单选/不选，无区间、无收藏、无 recent） |
| 10 | graph options（排序类型/LinearBek/FirstParent/No merges）+ 角标 | `VcsLogGraphOptionsChooserGroup.java:50-92` | 缺失 |
| 11 | 空态分级 + reset filters 链接 | `VcsLogMainGraphTable.java:50-87` | 部分（单行状态文本） |
| 12 | refs 分组（tracked 合并/当前分支优先/detached HEAD） | `GitRefManager.kt:93-132` | 缺失（扁平 chip 列表） |
| 13 | refs 多色标签图标 / 截断 / compact / 左对齐 / tooltip | `LabelIcon.java:65-127`；`LabelPainter.java:162-173, 319-332` | 缺失（实心 chip） |
| 14 | 长边开关 + 第二箭头阈值 + 箭头 tooltip | `PrintElementGeneratorImpl.kt:44-51, 214-235`；`GraphCommitCellController.java:140-170` | 部分（判定一致，无开关/无 tooltip） |
| 15 | 几何命中（节点圆/边线段） | `SimpleGraphCellPainter.kt:59-77, 111-123` | 部分（14×14 矩形近似） |
| 16 | Changes to parent N 数据模型与父分组树 | `VcsLogAsyncChangesTreeModel.kt:205-257`；`VcsLogChangesTreeComponents.kt:46-53` | **已实现**（`GitWindow.cs:2512-2527`；`ChangesTree.cs:96-101`） |
| 17 | SHOW_CHANGES_FROM_PARENTS 开关 / changes 上限 / 多选详情 | `VcsLogAsyncChangesTreeModel.kt:83-90, 137-145`；`CommitDetailsListPanel.kt:107-150` | 缺失 |
| 18 | 详情：hash+author+签名 / branches vs tags / containing branches / root 色 / hash 链接 | `CommitDetailsPanel.kt:56-115, 203-319` | 缺失（仅纯文本详情） |
| 19 | 键盘导航 / speed search / 复制 / 多选 | `VcsLogGraphTable.java:626-658, 689-709`；`VcsLogSpeedSearch.java` | 缺失 |
| 20 | 选中恢复 / 导航历史 / Go to hash or ref | `VcsLogGraphTable.java:304-307`；`VcsLogUiUtil.java:115-123`；`GoToHashOrRefPopup.java` | 缺失 |

---

## 8. 迁移可行性速评（供路线图排序）

| 优先级 | 项 | 可行性 | 工作量 | 依赖 |
|---|---|---|---|---|
| P0 | 图谱列虚拟化（窗口化 + 行级缓存） | 高（Unity UIElements `ScrollView` 可按 offset 回收/复用行；`RowPrinter` 已按行产出元素） | 大（重构 `GraphTable.SetData`/`PaintGraph` 为按可见区间构建） | 无 |
| P0 | 键盘导航 + speed search | 高（IMGUI/UIElements 均可接 KeyDown；`RowPrinter` 有行索引） | 中 | 虚拟化（大表下必须） |
| P1 | 文本筛选 + 筛选 chip 控件 | 高（纯 UI + `git log` 参数） | 中 | 需 `GitSession.LoadHistory` 支持筛选参数 |
| P1 | refs 分组（tracked/current-branch/detached） | 高（`GitSession` 已有 refs 与类型） | 中 | 无 |
| P1 | SHOW_CHANGES_FROM_PARENTS 开关 + changes 上限 | 高（已有分节树与异步加载） | 小 | 无 |
| P2 | user / date / path 筛选 | 中（date/path 需 `git log --since/--until/-- path`，path 需仓库根相对路径解析） | 中 | 文本筛选先行 |
| P2 | 详情面板增强（branches vs tags / containing branches / hash 链接） | 中（containing branches 需 `git branch --contains`） | 中 | 无 |
| P3 | 列模型 / hover / highlighter / 箭头 tooltip / 复制 / 多选 | 中 | 中-大 | 虚拟化先行 |

---

## 9. P0 首选方案与开关总则

### 9.1 P0 首选方案：把行虚拟化交给 UITK（messageColumn → MultiColumnListView）

§1.1 给出的「重构 `GraphTable.SetData`/`PaintGraph` 为按可见区间构建」只是**保底改法**。首选方案是把消息列换成 UITK 的列表控件，让引擎负责行回收与命中测试，图谱列退化为一个按可见区间绘制的 cell 渲染器：

```
messageColumn  → MultiColumnListView（itemsSource = List<GitLogEntry>，单 Column）
graphColumn    → 不再是全表 Painter2D 覆盖层，而是「按当前可见行区间」计算的绘制器
                  （scrollOffset → 首/末可见行 → 只画该区间的边与节点）
```

依据：

- **(a) 我方 Unity 2022.3.22f1 实测**：`MultiColumnListView` + `Columns`/`Column` 可用，见 `docs/M5-UNITY-UIELEMENTS-PROBE.md`（captain 侧 Unity 控件实测结论）。这正是本仓库此前缺的那块能力。
- **(b) JetBrains 侧同一思想**：`GraphTableModel.kt:46-48` 的 `getRowCount()` 只返回 `visibleCommitCount`、从不物化行对象；渲染由 Swing 的 viewport 驱动。也就是说"数据只提供计数、UI 只画可见区间"在 JetBrains 是既定架构，不是可选项。
- **(c) 优于手写 `scrollOffset` 分页的理由**：
  1. UITK 负责行元素回收、滚动偏移换算与指针命中，本仓库不必再维护一套自己的分页/裁剪状态机（当前 `Editor/GraphTable.cs:114` 的 `style.height = printer.Rows * RowHeight` 就是手写全量方案的直接症状）；
  2. `ChangesTree` 已证明 `TreeView` 在本仓库可用（`Editor/ChangesTree.cs:64-73`），列表控件路线在本仓库不是未知领域；
  3. 命中/选择事件由控件统一派发，键盘导航（§6 缺口）可以顺势挂到控件的 `selectedIndicesChanged` 与 `Event.current` 上，不必自己实现行索引→命中测试的全套逻辑。

保留不变的部分：`RowPrinter`（`Editor/GraphEngine/RowPrinter.cs`）的打印元素模型、长边判定（`:36-45`）、per-cell graphWidth 口径（`:66-71`）全部可以继续复用——它们本身就是"按行查询"的纯数据层，与上层用不用虚拟化无关。这也意味着本次改造的边界是 `GraphTable` 一个文件加 `GitWindow.BuildLogPage()` 的组装（`Editor/GitWindow.cs:2747-2761`），不动图谱引擎。

### 9.2 开关总则：做减法时必须保留可回退的开关

**总则**：凡本路线图中"先砍掉/先不显示某项能力"的条目，都必须同时落一个默认关闭（或默认开启）的布尔开关，使其可回退；不允许留下"只能改代码才能恢复"的减法。这不只是工程习惯，而是本仓库参照系（JetBrains 与 Rebased）用反复横跳换来的结论。

**可直接照搬的 JetBrains 模式**：

| 组成 | 证据 |
|---|---|
| 属性声明 | `platform/vcs-log/impl/src/com/intellij/vcs/log/impl/MainVcsLogUiProperties.java:16` — `SHOW_LONG_EDGES = new VcsLogUiProperty<>("Graph.ShowLongEdges")`；同文件另有 `SHOW_CHANGES_FROM_PARENTS` |
| 开关动作 | `.../ui/actions/ShowLongEdgesAction.java:13-16`、`.../ui/actions/ShowChangesFromParentsAction.java:23-27` — 均继承 `BooleanPropertyToggleAction`，只实现 `getProperty()`，十几行即可落地 |
| 属性变化 → 重算闭环 | `.../ui/CommonVcsLogUiImpl.java:85-114` — 监听 `SHOW_LONG_EDGES` 变化，与 `actionController.areLongEdgesHidden()` 比对后调用 `setLongEdgesHidden()`；`VcsLogAsyncChangesTreeModel.kt:83-90` 对 `SHOW_CHANGES_FROM_PARENTS` 是同一套路（setter 写属性 → 属性监听 → 重建树） |
| 开关未开时的空态引导 | `.../ui/frame/VcsLogChangesTreeComponents.kt:96-101` — 父分组关闭时不"消失"，而是在空态给出 "Show changes to parents" 链接，一键打开 |

即：**属性 + Toggle 动作 + 属性变化监听重算 + 空态引导链接**四件套，缺一件都会退化成"改代码才能恢复"的死减法。

**现实来源**：Rebased 在砍 IDE 功能时反复横跳——先禁用索引、后又重新启用；先砍 run configurations、后又补回——最终靠开关收场。同样的教训在本路线图中直接适用：

- `SHOW_LONG_EDGES`（§4 缺口）：长边中部不画是性能优化，必须可逆；JetBrains 用 `showLongEdges` 同时切 `longEdgeSize`/`visiblePartSize`/`edgeWithArrowSize` 三组阈值（`PrintElementGeneratorImpl.kt:44-51`），即开关同时决定几何口径，不是单纯显隐。
- `SHOW_CHANGES_FROM_PARENTS`（§5 缺口）：本仓库当前"始终显示父分组"（`Editor/GitWindow.cs:2512-2527`），补开关时应采用 JetBrains 的**默认关闭 + 空态链接**，而不是默认打开后让用户自己去设置里关。

**本仓库落地建议**：照 `kf.gitui.branches.paneVisible`（`Editor/GitWindow.cs:2549-2550`，`EditorPrefs` 持久化布尔）的既有形状加 `EditorPrefs` key，UI 侧沿用已有的按钮/菜单承载（`Editor/GitWindow.cs:2577-2580` 的工具条按钮模式），无需新建设置页。

---

*本清单所有行号均基于 `D:\.cache\rebased-src` 当前 checkout；本仓库行号基于 `E:\Users\30885\unity-git-bettergui` 当前工作区。*
