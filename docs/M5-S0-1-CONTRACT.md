# S0-1 实施契约 · GraphTable → MultiColumnListView 虚拟化

> 状态：**方案已由仓库作者拍板（2026-10-14），可开工**（本文档为协同会话的权威依据）
> 依据：docs/M5-UI-GAP-ANALYSIS.md §2.1、docs/M5-S0-1-IMPLEMENTATION-CONSTRAINTS.md
> 前置：S0-3（arrowHits 泄漏）已完成并提交；Unity 2022.3.22f1 的 MultiColumnListView API 已实测

## 1. 已实证的 API 事实（2026-10-12 探针，非猜测）

| 项 | 实测结果 |
|---|---|
| `MultiColumnListView` 基类 | `BaseListView` ⇒ `fixedItemHeight` / `itemsSource` / `selectedIndicesChanged` / `makeItem` / `bindItem` / `virtualizationMethod` 全部可用 |
| 构造签名 | `ctor()` 无参 **和** `ctor(Columns columns)` 两种 |
| `Columns` | `Add(Column)` / `Insert(int, Column)` / `Remove(Column)` 可用 |
| `Column` | `ctor()` 无参 |
| 成员 | `columns` / `fixedItemHeight` / `itemsSource` / `selectedIndicesChanged` 均 OK |
| 实例化 | `new MultiColumnListView(new Columns())` 实测成功 |

> 探针源码：`Editor/UIMultiColumnProbe.cs`（一次性，用完删除）。它纠正了本轮初版
> `new MultiColumnListView(null)` 的错误写法（该签名不存在）。

## 2. 方案选型（仓库作者 2026-10-14 拍板：**固定宽度图谱列**）

> 交叉校验阶段 captain 曾建议「单列合并 cell」（理由见下），但 2026-10-14 仓库作者
> 经四选项拍板**选定 (a) 固定宽度图谱列**——作者裁定权优先，本契约按 (a) 执行。

**采用 (a)：图谱列固定宽度（= 全表 maxWidth）+ 消息列，两个 Column。**

- 图谱列 cell 内仍按**行内相对坐标**绘制该行的节点 + 在途边（每行只占自己的宽度，
  不强行铺满列宽）；消息文本统一从图谱列右缘开始。
- 已知代价（作者知情接受）：所有行消息被最宽行推右，牺牲 per-cell 压缩。
- 收益：保留独立图谱列头（利于 S4-4 列模型的正统落地），结构比单列合并更直白。

曾被推荐的 (b)（记录备查）：图谱与消息合并为同一 cell（cell 内嵌 `Row` =
图谱 `VisualElement` + `Label`），`Column` 只作行容器。理由：JetBrains 用
`appendTextPadding(graphWidth)`（`GraphCommitCellRenderer.kt:238/242/345`）
实现**每行不同缩进**，而 `MultiColumnListView` 的 `Column` 是**整列统一宽度**，
(b) 可保留 per-row 缩进并与 JetBrains「同格」理念一致。作者权衡后仍选 (a)。

## 3. 改造边界

| 文件 | 改动 |
|---|---|
| `Editor/GraphTable.cs` | 保留为**数据/几何提供者**：`SetData(commits, printer, refs)` 原样保留；
  新增 `BuildGraphCell(int index)`（图谱列 cell：行内相对坐标绘制该行节点+在途边）与
  `BuildMessageCell(int index)`（消息 cell）；
  `Select(int row)` 的 cell 级实现（只改旧/新两行，S0-3 已具备该能力）；
  **彻底移除**旧手写渲染路径：`graphColumn`/`messageColumn`/`rowElements`/`messageLabels`
  全量字段与 `PaintGraph` 全表绘制（仓库作者 2026-10-14 拍板：不留回退开关，
  出问题用 git revert 回退） |
| `Editor/GitWindow.cs` | `BuildLogPage()` 改为创建 `MultiColumnListView`（两 Column：graph 固定宽 / message 弹性）：
  `makeItem` → 新建空 cell；`bindItem` → `graphTable.BuildGraphCell/BuildMessageCell(index)` 填入；
  `selectedIndicesChanged` → `graphTable.Select(index)` + `ShowCommitDetail(row)`；
  右键菜单挂到行上（JetBrains 语义：弹出时先选中该行） |

**不动**：`GraphEngine/`（PermanentLinearGraph / GraphLayout / EdgesInRow / RowPrinter）
四个纯数据/算法文件零改动——这是 M5-S0-1 的核心结论（改造边界 = GraphTable + GitWindow）。

## 4. 必须一并处理的三件事

1. **长边视觉断续是 JetBrains 既定设计**，不是缺陷。
   `PrintElementGeneratorImpl.kt:126-173` 每行只生成本行节点 + 本行在途边，
   中部不画，靠两端箭头表方向。**cell 级绘制下同样断续，无需追求连续**。
   但**槽位连续性必须保留**（`RowPrinter.cs:121-138` Hidden 行不产出绘制元素但槽位保留），
   否则中间行泳道宽度会塌。
2. **`arrowHits` 生命周期**：S0-3 已把命中区生成抽为 `RebuildArrowHits()`。
   虚拟化后命中区应按**可见行区间**生成（`printer.GetEdgesInRow(r)` 只遍历可见行），
   与 M5-S0-1 验收第 4 条一致。
3. **键盘导航**：`MultiColumnListView.selectedIndicesChanged` 天然支持 ↑↓，
   比原 `GraphTable` 全鼠标（`GraphTable.cs:77-89`）是净增益（对应矩阵 L21）。

## 5. 验收标准（M5 矩阵 S0-1 + 作者 2026-10-14 补充）

1. `LoadHistory(2000)` 下常驻 VisualElement 与行数无关（≤ ~60）
2. 选中/滚动不触发全表重绘（S0-3 已具备「只改旧/新两行」）
3. `RowPrinter` 与引擎零改动
4. `arrowHits` 按可见区间生成
5. 冒烟测试 exit 0，且既有断言全部保持通过
6. **视觉交互式验收**（作者 2026-10-14 拍板）：落库 + 冒烟全绿后，由仓库作者在
   编辑器里人肉过一遍（M3 惯例）；batchmode 覆盖不到视觉渲染，发现问题即时修复

## 6. 我担心的风险（如实呈报）

| 风险 | 说明 | 缓解 |
|---|---|---|
| `bindItem` 里重建 cell 的开销 | 每行滚动都新建 VisualElement + Label，若无复用则虚拟化收益打折 | UITK 的 `BaseVerticalCollectionView` 会复用 `makeItem` 产出的元素；应把"建结构"放 `makeItem`、"填数据"放 `bindItem` |
| 图谱自绘在 cell 内的坐标 | 原 `PaintGraph` 用全表绝对坐标（`r * RowHeight`）；cell 内需改为**行内相对坐标**（`y = 0`） | 抽出 `PaintRow(mgc, rowIndex)`，只画该行的节点 + 在途边 |
| 右键菜单绑定到 cell | 原来挂在 `rowEl` 上；虚拟化后 cell 复用，需在 `bindItem` 重新绑定 | 与数据填充同处处理 |
| 冒烟测试对 `graphTable` 的依赖 | 既有断言大量用 `GraphTable.SetData(...)` / `Select(...)` / `ArrowHitCount` | **API 保持不变**，只改内部实现——这是契约的核心约束 |

## 7. 工作量与其他

- 估计：L（8-13 人日），与矩阵一致
- 提交：按本项目既定惯例**分批普通提交**（如：改造主体 + 冒烟断言 + 旧路径删除各自成批），
  不做一次性大提交；禁止 amend/改写历史
- 探针文件 `UIMultiColumnProbe.cs` 已于 2026-10-12 用完删除，不涉及
- 开关总则不适用于渲染路径本身（作者拍板不留回退开关，见 §3）；
  S0-1 若带出任何「先不显示/先简化」的子项，仍按总则落开关 + 空态引导

## 8. 拍板记录（2026-10-14，仓库作者经四选项拍板；取代 2026-10-12 旧版待办）

| 决策点 | 结论 | 备注 |
|---|---|---|
| 图谱排布 | **(a) 固定宽度图谱列 + 消息列** | 否决了交叉校验建议的单列合并 cell；作者知情接受"消息被最宽行推右"的代价 |
| 旧渲染路径 | **彻底删除**，不留 EditorPrefs 回退开关 | 出问题 git revert；与 S3-12 死代码清理精神一致 |
| 开工时机 | **现在开工** | 剩余小项（S3-11、S3-4 containing branches、S2-11 Ignored 档）可随时插队 |
| 视觉验收 | **落库 + 冒烟全绿后，作者人肉过一遍** | M3 惯例；发现问题即时修 |

> 旧版 §8 的三项待办（S0-2 先后、探针去留、S0-3 等 GPG）均已成为既成事实，作废。
> 技术细节（API 形状、bindItem 结构、cell 内部布局、冒烟断言设计）属实施者职责，
> 无需再次拍板。
