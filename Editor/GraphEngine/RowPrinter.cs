using System.Collections.Generic;

namespace KF.GitUI
{
    /// <summary>
    /// 行内打印元素（移植 JetBrains PrintElementGeneratorImpl + GraphElementComparatorByLayoutIndex 思路，自研）。
    /// 每行元素带 = [本行节点] + [E(r) 在途边]，按泳道比较器统一排序（跨泳道边可排到节点左侧）；
    /// 位置即槽位。打印元素：节点（head 标记）+ 边"本行槽位 → 邻行槽位"端点。
    /// 端点查找与 JetBrains 同：邻行元素按边匹配，找不到回退到端节点位置。
    /// </summary>
    public sealed class RowPrinter
    {
        public struct NodePrint { public int Position; public bool IsHead; }
        public struct EdgePrint
        {
            public int FromPosition;
            public int ToPosition;
            public bool IsDown;
            public int UpNode;
            public int DownNode;
            public RenderKind Kind;
            /// <summary>落点命中端节点时其行号（用于按泳道着色/拐角绘制）；-1 = 落点在在途边。</summary>
            public int NodeTargetRow;
        }

        /// <summary>边渲染种类（JetBrains long-edge 语义）。</summary>
        public enum RenderKind
        {
            Segment,   // 正常段（跨度 < LongEdgeSize）
            ArrowDown, // 长边上端下一行的向下箭头（只画箭头）
            ArrowUp,   // 长边下端上一行的向上箭头（只画箭头）
            Hidden     // 长边中部：不画（泳道位保留）
        }

        // JetBrains PrintElementGeneratorImpl：LONG_EDGE_SIZE=30 / LONG_EDGE_PART_SIZE=1
        public const int LongEdgeSize = 30;
        // 显示长边模式下的第二阈值（JetBrains VERY_LONG_EDGE_SIZE=1000 / PART=250）：
        // 跨度超过它时连两端箭头也不画，只保留泳道位
        public const int VeryLongEdgeSize = 1000;

        /// <summary>长边渲染判定（纯函数，冒烟可断言）。</summary>
        public static RenderKind DecideLongEdge(int span, int row, int up, int down)
        {
            return DecideLongEdge(span, row, up, down, true);
        }

        /// <summary>
        /// 带长边开关的判定（S3-3）。
        /// showLongEdges=false = 关模式：span 语义反转——跨度越大越要隐藏
        /// （连两端箭头也不画），只有短跨度边才画 Segment。
        /// </summary>
        public static RenderKind DecideLongEdge(int span, int row, int up, int down, bool showLongEdges)
        {
            if (span < LongEdgeSize) return RenderKind.Segment;
            if (!showLongEdges) return RenderKind.Hidden;
            if (row == up + 1) return RenderKind.ArrowDown;
            if (row == down - 1) return RenderKind.ArrowUp;
            return RenderKind.Hidden;
        }

        struct RowItem
        {
            public bool IsNode;
            public int Up;    // 边：上端；节点：-1
            public int Down;  // 边：下端
        }

        private readonly PermanentLinearGraph graph;
        private readonly GraphLayout layout;
        private readonly bool showLongEdges; // S3-3：关时长边全隐（含两端箭头）
        private readonly List<RowItem>[] sortedElements; // 每行排序后的元素带
        private readonly int[] nodePosition;             // 每行节点槽位
        private readonly List<NodePrint>[] nodes;
        private readonly List<EdgePrint>[] edges;

        public int Rows => sortedElements.Length;
        public IReadOnlyList<NodePrint> GetNodesInRow(int r) => nodes[r];
        public IReadOnlyList<EdgePrint> GetEdgesInRow(int r) => edges[r];
        public int RowElementCount(int r) => sortedElements[r].Count;

        /// <summary>
        /// 该行元素带长度（= 行内元素个数）。**注意：这是"元素个数"不是"绘制宽度"**——
        /// 槽位号可能不连续（合并后有空槽），且跨行边的 x2 指向邻行槽位、可能大于本行
        /// 槽位数。要算"本行 cell 需要多宽"必须用 <see cref="RowDrawWidth"/>。
        /// </summary>
        public int RowWidth(int r) => sortedElements[r].Count;

        /// <summary>
        /// 该行**绘制所需**的槽位跨度（= 本行所有绘制元素涉及的最大槽位 + 1）。
        ///
        /// 为何不能直接用 <see cref="RowWidth"/>：同格方案下每行图谱宽度必须覆盖
        /// "本行要画的全部 x"，包括：
        ///   · 本行节点槽位
        ///   · 每条边的起点槽位（FromPosition）
        ///   · 每条边的终点槽位（ToPosition，**可能属于邻行**，比本行宽）
        ///   · 命中端节点时，NodeTargetRow 的节点槽位
        /// 只按本行元素个数算会让"跨行边的落点"落到宽度之外被裁掉——
        /// 表现为作者 GUI 验收所见的"跨行连接在接缝处断掉"。
        /// </summary>
        public int RowDrawWidth(int r)
        {
            var max = nodePosition[r];
            var rowEdges = edges[r];
            for (var i = 0; i < rowEdges.Count; i++)
            {
                var e = rowEdges[i];
                if (e.FromPosition > max) max = e.FromPosition;
                if (e.ToPosition > max) max = e.ToPosition;
                if (e.NodeTargetRow >= 0 && e.NodeTargetRow < nodePosition.Length
                    && nodePosition[e.NodeTargetRow] > max)
                    max = nodePosition[e.NodeTargetRow];
            }
            return max + 1;
        }
        public int LayoutIndex(int nodeIndex) => layout.GetLayoutIndex(nodeIndex);
        public int GetNodePosition(int r) => nodePosition[r];

        public static RowPrinter Build(PermanentLinearGraph graph, GraphLayout layout, EdgesInRow edgesInRow, HashSet<int> headNodes)
        {
            return Build(graph, layout, edgesInRow, headNodes, true);
        }

        /// <summary>带长边开关的构建（S3-3）。showLongEdges=false 时长边全隐（含两端箭头）。</summary>
        public static RowPrinter Build(PermanentLinearGraph graph, GraphLayout layout, EdgesInRow edgesInRow, HashSet<int> headNodes, bool showLongEdges)
        {
            return new RowPrinter(graph, layout, edgesInRow, headNodes, showLongEdges);
        }

        private RowPrinter(PermanentLinearGraph graph, GraphLayout layout, EdgesInRow edgesInRow, HashSet<int> headNodes)
            : this(graph, layout, edgesInRow, headNodes, true)
        {
        }

        private RowPrinter(PermanentLinearGraph graph, GraphLayout layout, EdgesInRow edgesInRow, HashSet<int> headNodes, bool showLongEdges)
        {
            this.graph = graph;
            this.layout = layout;
            var n = graph.NodesCount;
            sortedElements = new List<RowItem>[n];
            nodePosition = new int[n];
            nodes = new List<NodePrint>[n];
            edges = new List<EdgePrint>[n];
            var headSet = headNodes;

            for (var r = 0; r < n; r++)
            {
                // 1) 元素带（节点 + 在途边）统一排序
                var list = new List<RowItem>();
                list.Add(new RowItem { IsNode = true, Up = -1, Down = -1 });
                foreach (var e in edgesInRow.GetEdgesInRow(r))
                    list.Add(new RowItem { IsNode = false, Up = e.Up, Down = e.Down });
                list.Sort((a, b) => Compare(a, b, r));
                sortedElements[r] = list;

                var nodePos = 0;
                for (var i = 0; i < list.Count; i++)
                    if (list[i].IsNode) { nodePos = i; break; }
                nodePosition[r] = nodePos;
            }

            // 2) 打印元素（邻行元素带已全部就绪）
            for (var r = 0; r < n; r++)
            {
                var list = sortedElements[r];
                var nodePos = nodePosition[r];
                var rowNodes = new List<NodePrint> { new NodePrint { Position = nodePos, IsHead = headSet.Contains(r) } };
                var rowEdges = new List<EdgePrint>();

                // 1) 节点邻接边（短边走这里：画到相邻行）
                //    仅处理 span < LongEdgeSize 的邻接边——长边交给下面的折叠逻辑。
                //    旧版无条件为每个父/子产 Segment，导致长边（span>=30）被画成
                //    满线条（作者 GUI 验收所见"每行一排斜线"），因为它绕过了 span 判定；
                //    而下面的折叠循环对同一条边又产 Hidden，两份并存时 Segment 那份
                //    照样画出来。修：邻接路径只收短边，长边唯一入口是折叠路径。
                foreach (var p in graph.GetParentNodes(r))
                    if (System.Math.Abs(p - r) < LongEdgeSize)
                        AddEdgeToNeighbor(r, nodePos, p, isDown: true, rowEdges);
                foreach (var c in graph.GetChildNodes(r))
                    if (System.Math.Abs(c - r) < LongEdgeSize)
                        AddEdgeToNeighbor(r, nodePos, c, isDown: false, rowEdges);

                // 2) 在途边跨行延续（长边只在近端行画箭头，中部 Hidden 但泳道位保留）
                //    这是长边的**唯一**产出路径。
                for (var i = 0; i < list.Count; i++)
                {
                    if (list[i].IsNode) continue;
                    var ev = list[i];
                    var span = ev.Down - ev.Up;
                    if (span >= LongEdgeSize)
                    {
                        var kind = DecideLongEdge(span, r, ev.Up, ev.Down, showLongEdges);
                        if (kind == RenderKind.ArrowDown || kind == RenderKind.ArrowUp)
                            rowEdges.Add(new EdgePrint { FromPosition = i, ToPosition = -1, IsDown = kind == RenderKind.ArrowDown, UpNode = ev.Up, DownNode = ev.Down, Kind = kind });
                        // Hidden：本行不产出绘制元素
                    }
                    else
                    {
                        if (r + 1 < n) AddEdgeBetween(r, i, ev, r + 1, isDown: true, rowEdges);
                        if (r - 1 >= 0) AddEdgeBetween(r, i, ev, r - 1, isDown: false, rowEdges);
                    }
                }

                nodes[r] = rowNodes;
                edges[r] = rowEdges;
            }
        }

        private void AddEdgeToNeighbor(int sourceRow, int fromPosition, int neighborNode, bool isDown, List<EdgePrint> into)
        {
            var targetRow = isDown ? sourceRow + 1 : sourceRow - 1;
            if (targetRow < 0 || targetRow >= sortedElements.Length) return;
            // 邻行按边查找；找不到回退到端节点槽位
            //   DOWN 边 (sourceRow -> neighborNode)；UP 边 (neighborNode -> sourceRow)
            var ev = isDown ? new RowItem { Up = sourceRow, Down = neighborNode }
                            : new RowItem { Up = neighborNode, Down = sourceRow };
            var to = FindEdgePosition(targetRow, ev);
            var nodeTarget = -1;
            if (to == -1)
            {
                to = NodePositionInRow(targetRow, neighborNode);
                if (to != -1) nodeTarget = neighborNode; // 命中端节点：按该节点泳道定位
            }
            if (to != -1)
                into.Add(new EdgePrint { FromPosition = fromPosition, ToPosition = to, IsDown = isDown, UpNode = ev.Up, DownNode = ev.Down, Kind = RenderKind.Segment, NodeTargetRow = nodeTarget });
        }

        private void AddEdgeBetween(int sourceRow, int fromPosition, RowItem ev, int targetRow, bool isDown, List<EdgePrint> into)
        {
            if (targetRow < 0 || targetRow >= sortedElements.Length) return;
            var to = FindEdgePosition(targetRow, ev);
            var nodeTarget = -1;
            if (to == -1)
            {
                var nodeIdx = isDown ? ev.Down : ev.Up;
                to = NodePositionInRow(targetRow, nodeIdx);
                if (to != -1) nodeTarget = nodeIdx; // 命中端节点
            }
            if (to != -1)
                into.Add(new EdgePrint { FromPosition = fromPosition, ToPosition = to, IsDown = isDown, UpNode = ev.Up, DownNode = ev.Down, Kind = RenderKind.Segment, NodeTargetRow = nodeTarget });
        }

        private int FindEdgePosition(int row, RowItem ev)
        {
            var list = sortedElements[row];
            for (var i = 0; i < list.Count; i++)
                if (!list[i].IsNode && list[i].Up == ev.Up && list[i].Down == ev.Down) return i;
            return -1;
        }

        private int NodePositionInRow(int row, int nodeIndex)
        {
            // 仅当目标行就是该节点所在行：节点槽位
            return nodeIndex == row ? nodePosition[row] : -1;
        }

        // ---- GraphElementComparatorByLayoutIndex 移植 ----
        private int LI(int nodeIndex) => layout.GetLayoutIndex(nodeIndex);

        private int CompareEdgeVsNode(RowItem edge, int nodeIndex)
        {
            var upLI = LI(edge.Up);
            var downLI = LI(edge.Down);
            var nodeLI = LI(nodeIndex);
            var maxEdgeLI = upLI > downLI ? upLI : downLI;
            if (maxEdgeLI != nodeLI) return maxEdgeLI - nodeLI;
            return edge.Up - nodeIndex;
        }

        private int CompareEdgeVsEdge(RowItem a, RowItem b)
        {
            if (a.Up == b.Up)
                return a.Down < b.Down ? -CompareEdgeVsNode(b, a.Down) : CompareEdgeVsNode(a, b.Down);
            if (a.Up < b.Up) return CompareEdgeVsNode(a, b.Up);
            return -CompareEdgeVsNode(b, a.Up);
        }

        private int Compare(RowItem a, RowItem b, int row)
        {
            if (a.IsNode && b.IsNode) return 0;
            if (a.IsNode) return -CompareEdgeVsNode(b, row); // 节点 = 本行节点
            if (b.IsNode) return CompareEdgeVsNode(a, row);
            return CompareEdgeVsEdge(a, b);
        }
    }
}