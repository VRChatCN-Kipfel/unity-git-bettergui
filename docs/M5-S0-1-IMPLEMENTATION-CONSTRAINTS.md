# S0-1 实施约束 · captain 交叉校验记录（2026-10-12）

> 本文是 `docs/M5-UI-GAP-ANALYSIS.md` §2.1.1 的独立副本，供 S0-1 实施时直接取用。
> 起因：矩阵初稿的 P0 首选方案是「messageColumn → MultiColumnListView + graphColumn 降为
> cell 级渲染器」。该方案是整条路线图的核心支柱，故由 captain 派 log-researcher 从
> JetBrains 侧独立交叉校验，重点验证三个结构性问题。
>
> 结论：**方案成立**，但有三条必须遵守的实施约束 + 一条由此产生的列对齐决策。

---

## 校验问题 1：cell 渲染器能否拿到「可见行区间」？

**结论：不需要拿，也拿不到——JetBrains 是「渲染层自己算可见区间」，与 UITK 完全同构。**

证据：

- cell 渲染器入口签名只收 `row/column`，无任何 visibleRange 参数：
  `GraphCommitCellRenderer.kt:66-82`
  `getTableCellRendererComponentImpl(table, value, isSelected, hasFocus, row, column)`
- 可见区间由渲染层用 Swing viewport 自己算，三处调用：
  `VcsLogGraphTable.java:251 / 643 / 832`（`ScrollingUtil.getVisibleRows(this)`）
  `:828-844` `viewportSet` 挂 viewport change listener 拿区间
- 数据层唯一"感知区间"之处是**预取/追加翻页**，不是渲染：
  `GraphTableModel.kt:63-65`（行索引接近 `rowCount-1` 时触发 `requestMore`）
  `GraphTableModel.kt:126-137`（20/40 行 metadata 缓存预热）
- `SnapshotVisiblePackBuilder.java:35, 68-70` 的 `VISIBLE_RANGE=1000` 是快照/refs 模型
  取样范围，同样不是渲染区间。

**对我方的意义**：UITK 的 `MultiColumnListView` 内部自己算可见区间并只 `bindItem` 可见行，
与 JetBrains 同构。我方 cell 渲染器只需要 row index，**无需向数据层询问可见区间**。

---

## 校验问题 2：多列场景下，cell 如何知道自己是第几行？

**结论：bindItem 能拿到 index，且我方比 JetBrains 更省。**

JetBrains 的数据链（row index 一路显式传递，渲染器自身不持有行号）：

```
VcsLogColumn.kt:48            getValue(model, row)                    ← 数据入口
VcsLogDefaultColumn.kt:91-103 Commit.getValue(model, row)             ← 用 row 取数据
GraphCommitCell.kt:15-24      RealCommit(..., printElements, ...)     ← 组装 cell value
GraphCommitCellRenderer.kt:66-82  getTableCellRendererComponentImpl(..., row, column)
```

我方对应：

- Unity 2022.3 的 `bindItem` 签名是 `Action<VisualElement, int>`（element, index），
  index 即行号（本仓库已在用：`ChangesTree.cs:68-69 bindItem = BindRow`）
- `RowPrinter.GetNodesInRow(index) / GetEdgesInRow(index) / RowWidth(index)` 直接可取
- **比 JetBrains 省**：JetBrains 的 cell value 里塞的是 printElements 集合，
  我方直接用 index 查 `RowPrinter`，无需为每行构造 value 对象

---

## 校验问题 3：长边跨行绘制在 cell 级下会不会断续？

**结论：会断续，但这是 JetBrains 的既定设计，不是缺陷。**

证据：

- `PrintElementGeneratorImpl.kt:126-173`：每行只生成「本行节点 + 本行可见边」，
  长边中部**不生成绘制元素**
- `SimpleGraphCellPainter.kt:147-170`：只画 `rowCenter ± rowHeight`
  （`y1 = rowCenter`，`y2 = rowCenter ± rowHeight`）
- `PrintElementGeneratorImpl.kt:214-235`：跨行方向靠**两端箭头**表达
  （`LONG_EDGE_SIZE=30` 时只在 `up+1` 行画向下箭头、`down-1` 行画向上箭头，
  中部 28 行什么都不画）
- 这是"可读性换性能"的既定取舍，JetBrains 自己也这么干

**对我方的意义**：

- 我方 `GraphTable.cs:247-277` 从"本行中心画到邻行中心"，等价于 JetBrains的
  `y2 = rowCenter ± rowHeight`，**语义一致，迁移时保留即可**，不必追求视觉连续
- **但槽位连续性必须保留**：长边中部虽不画，槽位仍占位
  （`RowPrinter.cs:121-138` 注释已写明 Hidden 行"不产出绘制元素"但槽位保留），
  否则中间行泳道宽度会塌。这一点 `RowPrinter` 已正确处理，改造时**不得破坏**

---

## 由此产生的实施约束：列对齐

JetBrains 用 `appendTextPadding(graphWidth)`
（`GraphCommitCellRenderer.kt:238/242/345`）实现**每行不同的缩进**
（不存在的泳道不占宽，即 per-cell graphWidth）。

而 `MultiColumnListView` 的 `Column` 是**整列统一宽度**，做不到 per-row 缩进。
两条路：

| 方案 | 做法 | 代价 |
|---|---|---|
| (a) | 图谱列固定宽度 = 全表 `maxWidth`（`GraphTable.cs:103` 的 `graphWidthPx` 已有全局宽度概念） | 牺牲 per-cell 压缩效果，所有行文本被最宽行推右 |
| **(b) 建议** | **图谱与消息合并为同一 cell**（cell 内嵌 `Row` = 图谱 `VisualElement` + `Label`），`Column` 只作行容器 | 无明显代价 |

**选 (b) 的理由**：

1. 与 JetBrains"同格"理念一致（`GraphTable.cs:9-11` 类注释：
   「图谱与提交消息在"同一行"」）
2. `fixedItemHeight` 统一行高天然满足对齐
3. 顺带保留了 per-row 缩进能力（cell 内自己控制图谱 VisualElement 宽度即可）

---

## 附带发现：数据层窗口化是并行的第二个 P0

`WindowedVcsCommitsDataModel.kt:19-57` 是 JetBrains 对"只加载可见窗口数据、
避免全量入内存"的又一实现：

- `requestData(commits)` 按 CommitId 窗口请求
- `dataStore.keys.retainAll` 淘汰不在窗口内的数据

我方对应现状：`git log` 是一次性取全部
（`GitWindow.cs:2229 LoadHistory(200, ...)`，200 行硬上限）。

**判断**：只做 UI 虚拟化**不解决数据层全量**；但 200 行上限下 UI 虚拟化已能把卡顿
从"必现"降到"可接受"，**数据层窗口化可延后到 S4-8**（分页/无限滚动）。

---

## 汇总：S0-1 验收补充

在矩阵 S0-1 原有验收标准（`LoadHistory(2000)` 下常驻 VisualElement 与行数无关、
选中/滚动不触发全表重绘、`RowPrinter` 与引擎零改动）之外，追加：

1. cell 内嵌 `Row` = 图谱 `VisualElement` + 消息 `Label`，`Column` 只作行容器（方案 b）
2. 长边按「本行中心 → 邻行中心」绘制 + 两端箭头，中部不画但槽位保留
3. `RowPrinter` / `GraphLayout` / `EdgesInRow` / `PermanentLinearGraph` 零改动
4. `arrowHits` 改为按可见区间生成（与 P0-c 一并修复）
5. `Select` 只改旧/新两行样式，不触发全表 `MarkDirtyRepaint`
