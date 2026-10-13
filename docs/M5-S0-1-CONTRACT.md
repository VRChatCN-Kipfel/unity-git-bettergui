# S0-1 实施契约 · GraphTable → MultiColumnListView 虚拟化

> 状态：**待仓库作者拍板**（2026-10-12）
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

## 2. 方案选型（已在交叉校验中定案）

**采用「单列方案」**：图谱 + 消息合并为同一个 cell，Column 只作行容器。

理由（M5-S0-1 §由此产生的实施约束）：

- JetBrains 用 `appendTextPadding(graphWidth)`（`GraphCommitCellRenderer.kt:238/242/345`）
  实现**每行不同缩进**；而 `MultiColumnListView` 的 `Column` 是**整列统一宽度**，
  做不到 per-row 缩进。
- 若拆成「图谱列 + 消息列」两列，图谱列只能取全表 `maxWidth`，牺牲 per-cell 压缩
  （所有行文本被最宽行推右）。
- 合并为单 cell 后，cell 内部自带 `Row` = 图谱 `VisualElement` + `Label`，
  天然保留 per-row 缩进能力，且 `fixedItemHeight` 统一行高天然对齐。
- 与 JetBrains「同格」理念一致（`GraphTable.cs:9-11` 类注释）。

## 3. 改造边界

| 文件 | 改动 |
|---|---|
| `Editor/GraphTable.cs` | 保留为**数据/几何提供者**：`SetData(commits, printer, refs)` 原样保留；
  新增 `BuildCell(int index)` 返回一个 cell `VisualElement`（图谱列 + 消息 Label）；
  新增 `Select(int row)` 的 cell 级实现（只改旧/新两行，S0-3 已具备该能力）；
  移除 `graphColumn`/`messageColumn`/`rowElements`/`messageLabels` 全量字段 |
| `Editor/GitWindow.cs` | `BuildLogPage()` 改为创建 `MultiColumnListView`：
  `makeItem` → 新建空 cell；`bindItem` → `graphTable.BuildCell(index)` 填入内容并绑定行号；
  `selectedIndicesChanged` → `graphTable.Select(index)` + `ShowCommitDetail(row)`；
  右键菜单挂到 cell 上（JetBrains 语义：弹出时先选中该行） |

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

## 5. 验收标准（M5 矩阵 S0-1）

1. `LoadHistory(2000)` 下常驻 VisualElement 与行数无关（≤ ~60）
2. 选中/滚动不触发全表重绘（S0-3 已具备「只改旧/新两行」）
3. `RowPrinter` 与引擎零改动
4. `arrowHits` 按可见区间生成
5. 冒烟测试 exit 0，且既有断言全部保持通过

## 6. 我担心的风险（如实呈报）

| 风险 | 说明 | 缓解 |
|---|---|---|
| `bindItem` 里重建 cell 的开销 | 每行滚动都新建 VisualElement + Label，若无复用则虚拟化收益打折 | UITK 的 `BaseVerticalCollectionView` 会复用 `makeItem` 产出的元素；应把"建结构"放 `makeItem`、"填数据"放 `bindItem` |
| 图谱自绘在 cell 内的坐标 | 原 `PaintGraph` 用全表绝对坐标（`r * RowHeight`）；cell 内需改为**行内相对坐标**（`y = 0`） | 抽出 `PaintRow(mgc, rowIndex)`，只画该行的节点 + 在途边 |
| 右键菜单绑定到 cell | 原来挂在 `rowEl` 上；虚拟化后 cell 复用，需在 `bindItem` 重新绑定 | 与数据填充同处处理 |
| 冒烟测试对 `graphTable` 的依赖 | 既有断言大量用 `GraphTable.SetData(...)` / `Select(...)` / `ArrowHitCount` | **API 保持不变**，只改内部实现——这是契约的核心约束 |

## 7. 工作量与其他

- 估计：L（8-13 人日），与矩阵一致
- 提交：一个独立提交（`refactor(graph): GraphTable 迁移至 MultiColumnListView 行级虚拟化`）
- 开关总则不适用：本项是性能地基改造，不涉及「先不显示/先简化」

## 8. 待你拍板的点

1. **是否现在开工 S0-1**？还是先把 S0-2（BlameWindow 迁 UITK，M 级 3-4 人日、风险更低）做掉？
2. **探针文件 `Editor/UIMultiColumnProbe.cs`** 是否随本次提交，还是删掉只留结论？
3. **S0-3 提交正在等 GPG 弹窗**（`GpgWindowsHello` 已弹出），需要你按一下。
