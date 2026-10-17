using System.Collections.Generic;

namespace KF.GitUI
{
    /// <summary>
    /// 逐行边集合（移植 JetBrains EdgesInRowGenerator 的增量语义，自研 C#，MVP 全量预计算）。
    ///
    /// E(r) = "穿过 row r 与 row r+1 边界、方向向下"的边集合。
    /// 递推式与上游 oneDownStep 逐行对应（PermanentLinearGraphImpl.getAdjacentEdges）：
    ///   E(r+1) = E(r) ∪ AdjDown(r) ∖ AdjUp(r+1)
    /// 其中
    ///   AdjDown(r) = getAdjacentEdges(r, NORMAL_DOWN)：只含"从 r 起、另一端在下方"的边
    ///                = 长边中对端 > r 的那些 + simple 下行边 (r, r+1)
    ///   AdjUp(r+1) = getAdjacentEdges(r+1, NORMAL_UP)：只含"另一端在上方"的边
    ///                = 长边中对端 < r+1 的那些 + simple 上行边 (r, r+1)
    ///
    /// 两个关键口径（旧版弄错，GUI 验收实测「302 条边无一箭头」的根因之一）：
    ///  1. **只收向下穿过边界的边**。旧版把 GetParentNodes(r) 全塞进去（含向上的），
    ///     集合语义从根上不同 → RowPrinter 的 span = Down - Up 常为负 → 永远达不到
    ///     LongEdgeSize → 长边折叠与箭头全部失效。
    ///  2. **Up &lt; Down 规范化**。上游 GraphEdge.createNormalEdge 即 Math.min/Math.max
    ///     （PermanentLinearGraphImpl L55-56 同样），是上游定义而非我拍脑袋。
    ///
    /// simple 链边本就要进集合（上游 getAdjacentEdges L44-45/L59 显式包含）；
    /// 我们的 GetParentNodes/GetChildNodes 已含隐式链父子，故无需另加。
    /// </summary>
    public sealed class EdgesInRow
    {
        private readonly List<List<GraphEdgeRef>> rows; // rows[r] = E(r)，边 (up,down)

        public readonly struct GraphEdgeRef
        {
            public readonly int Up;
            public readonly int Down;
            public GraphEdgeRef(int up, int down) { Up = up; Down = down; }
            public override string ToString() => $"({Up},{Down})";
        }

        public IReadOnlyList<GraphEdgeRef> GetEdgesInRow(int rowIndex) => rows[rowIndex];

        public static EdgesInRow Build(PermanentLinearGraph graph)
        {
            var n = graph.NodesCount;
            var rows = new List<List<GraphEdgeRef>>(n);
            var current = new List<GraphEdgeRef>();
            // 无序键 (min,max)：同一条边可能从两个方向加入，用无序键才能正确去重/移除。
            var currentSet = new HashSet<(int, int)>();

            for (var r = 0; r < n; r++)
            {
                // ---- AdjDown(r)：从 r 起、另一端在**下方**（NORMAL_DOWN）----
                // 必须在快照**之前**加：JetBrains 的 getEdgesInRow(r) 是
                // neighborU(r) ∪ neighborD(r)，其中 U 块从块起点一路 oneDownStep 走到 r，
                // 每步都是"先 add 当前行 AdjDown 再前进"——故 r 行当下起的边就在 E(r) 里。
                // 旧版先快照后加 → 边晚一轮出现（row0 空、row1 才有 (0,1)），
                // 且整体错位后移除侧也对不上，集合只增不减（实测边从 row1 留到 row5）。
                foreach (var p in graph.GetParentNodes(r))
                {
                    if (p <= r) continue;              // 只收向下的（父在下方）
                    var key = (r, p);
                    if (currentSet.Add(key))
                        current.Add(new GraphEdgeRef(key.Item1, key.Item2));
                }

                rows.Add(new List<GraphEdgeRef>(current)); // E(r) 快照（含 r 行新起的边）

                // ---- AdjUp(r+1)：另一端在**上方**（NORMAL_UP），从集合移除 ----
                // 键必须规范化 (min,max)：加侧统一 (r,p) 且 r<p，移除侧若照字面写
                // (r+1,c)（此时 r+1>c）会匹配不上——曾因此边只增不减（实测 (0,1)
                // 从 row0 一路留到 row5，集合语义退化成"所有历史边"）。
                if (r + 1 < n)
                {
                    foreach (var p in graph.GetParentNodes(r + 1))
                    {
                        if (p >= r + 1) continue;      // 父在上方
                        var key = (p, r + 1);          // p < r+1，已规范
                        if (currentSet.Remove(key))
                            current.RemoveAll(e => e.Up == key.Item1 && e.Down == key.Item2);
                    }
                    foreach (var c in graph.GetChildNodes(r + 1))
                    {
                        if (c >= r + 1) continue;      // 子在上方
                        var key = (c, r + 1);          // 规范成 min,max：c < r+1
                        if (currentSet.Remove(key))
                            current.RemoveAll(e => e.Up == key.Item1 && e.Down == key.Item2);
                    }
                    if (graph.IsSimpleNode(r))
                    {
                        var key = (r, r + 1);
                        if (currentSet.Remove(key))
                            current.RemoveAll(e => e.Up == key.Item1 && e.Down == key.Item2);
                    }
                }
            }

            return new EdgesInRow(rows);
        }

        private EdgesInRow(List<List<GraphEdgeRef>> rows) { this.rows = rows; }
    }
}
