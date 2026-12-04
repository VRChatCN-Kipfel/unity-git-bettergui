using System;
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

        /// <summary>
        /// 长边渲染判定（纯函数，冒烟可断言）。**照搬 JetBrains** 而不是自己发明。
        /// </summary>
        public static RenderKind DecideLongEdge(int span, int row, int up, int down)
        {
            return DecideLongEdge(span, row, up, down, true);
        }

        /// <summary>
        /// 带长边开关的判定。**语义严格照搬 JetBrains
        /// PrintElementGeneratorImpl.getArrowType / isEdgeVisibleInRow**：
        ///
        /// JetBrains 用三个参数控制，而不是"开/关"：
        ///   showLongEdges=true  → longEdgeSize=1000, visiblePartSize=250, edgeWithArrowSize=30
        ///   showLongEdges=false → longEdgeSize=30,   visiblePartSize=1,   edgeWithArrowSize=MAX
        ///
        /// 于是：
        ///  · **开**：跨度 ≥ 30 的边在两端各画箭头（中段隐藏）——"折叠"
        ///  · **关**：只有紧贴端点 **1 行**的线段可见（跨度≥30 才算长边），
        ///    且**不画箭头**——不是全隐！
        ///
        /// 旧实现把"关"当成全部 Hidden，导致长边连同端点线段一起消失，
        /// 画面上只剩断在半空的线（作者 GUI 验收反复指出的问题之一）。
        /// </summary>
        public static RenderKind DecideLongEdge(int span, int row, int up, int down, bool showLongEdges)
        {
            // 两个模式下各自的三个阈值（与 PrintElementGeneratorImpl 构造器一一对应）
            var longEdgeSize = showLongEdges ? 1000 : LongEdgeSize;      // 30
            var visiblePartSize = showLongEdges ? 250 : 1;
            var edgeWithArrowSize = showLongEdges ? LongEdgeSize : int.MaxValue;

            var upOffset = row - up;
            var downOffset = down - row;

            // ---- 1) 第一段箭头（getArrowType 第一块）：跨度 ≥ longEdgeSize 时，
            //        端点内 visiblePartSize 行处画箭头 ----
            if (span >= longEdgeSize)
            {
                if (upOffset == visiblePartSize) return RenderKind.ArrowDown;
                if (downOffset == visiblePartSize) return RenderKind.ArrowUp;
            }

            // ---- 2) 第二段箭头（getArrowType 第二块）：跨度 ≥ edgeWithArrowSize 时，
            //        紧贴端点 1 行处画箭头。开模式（30）由这里产出近端箭头 ----
            if (span >= edgeWithArrowSize)
            {
                if (upOffset == 1) return RenderKind.ArrowDown;
                if (downOffset == 1) return RenderKind.ArrowUp;
            }

            // ---- 3) 可见性（isEdgeVisibleInRow）：
            //        down-up < longEdgeSize || 到任一端距离 <= visiblePartSize ----
            var visible = span < longEdgeSize
                || upOffset <= visiblePartSize
                || downOffset <= visiblePartSize;
            return visible ? RenderKind.Segment : RenderKind.Hidden;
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
        /// <summary>构造时传入的逐行在途边（RecommendedWidth 的数据源）。</summary>
        private readonly EdgesInRow edgesInRowField;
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
        /// 该行**绘制所需**的槽位跨度（供列宽/缩进用）。
        ///
        /// 口径严格照 JetBrains <c>GraphCommitCellUtil.getGraphWidth</c>：
        ///   maxIndex = max(positionInCurrentRow)
        ///   边：maxIndex = max(maxIndex, (positionInCurrentRow + positionInOtherRow) / 2)
        ///   maxIndex++ （**必须 +1**，给最右泳道留出半格，否则节点贴边被裁）
        ///
        /// 关键：边的邻行落点按**平均值**计入，而不是直接取邻行槽位。
        /// 直接取 max 会被邻行的宽槽位撑大——列宽虚胖、文字被推右（作者 GUI 实测）。
        /// 取平均值后，斜线只在其**中点**占用宽度，这正是上游的意图。
        /// </summary>
        public int RowDrawWidth(int r)
        {
            var maxIndex = (double)nodePosition[r];
            var rowEdges = edges[r];
            for (var i = 0; i < rowEdges.Count; i++)
            {
                var e = rowEdges[i];
                if (e.FromPosition > maxIndex) maxIndex = e.FromPosition;
                // 只有真正有落点（to 有效）的边才按中点计入
                if (e.ToPosition >= 0)
                {
                    var mid = (e.FromPosition + e.ToPosition) / 2.0;
                    if (mid > maxIndex) maxIndex = mid;
                }
            }
            return (int)(maxIndex + 1);
        }

        /// <summary>
        /// 全表推荐宽度（JetBrains <c>PrintElementGeneratorImpl.calculateRecommendedWidth</c>）。
        /// 用途：**仅作下限**，让极窄的行不至于比典型行还窄。
        ///
        /// 上游算法：对每行统计"在途边数 + 两端箭头数"取 max，再用递增权重
        /// （K=0.1）求加权平均 + 加权标准差。
        ///
        /// 实现要点：数据源用 <see cref="EdgesInRow"/>（已验证为"穿过行边界的在途边"，
        /// 与上游 getAdjacentEdges 的 NORMAL_DOWN/UP 语义一致），**不要**自己用
        /// GetParentNodes 做增量维护——那样按"父在下方"判断方向，边永不终止，
        /// 集合会无限累积（实测 80 行累积出 56，远超真实值 5）。
        /// </summary>
        public int RecommendedWidth()
        {
            var n = graph.NodesCount;
            if (n == 0) return 0;
            if (n == 1) return 1;

            const int SampleSize = 20000;
            const double K = 0.1;
            var sample = n < SampleSize ? n : SampleSize;

            var sum = 0.0;
            var sumSquares = 0.0;
            var prevEdges = 0;

            for (var i = 0; i < sample; i++)
            {
                // 本行在途边数（E(r) = 穿过 r/r+1 边界的边，与上游 NORMAL_DOWN/UP 同源）
                var rowEdges = edgesInRowField.GetEdgesInRow(i);
                var newEdgesCount = rowEdges.Count;

                // 两端箭头数：对 E(r) 里每条"够长"的边，按 DecideLongEdge 判断本行是否是箭头行。
                // 注意不能读 edges[i]——RecommendedWidth 可能在构造期被调用，那时 edges 尚未填充。
                var upArrows = 0;
                var downArrows = 0;
                for (var k = 0; k < rowEdges.Count; k++)
                {
                    var e = rowEdges[k];
                    var span = e.Down - e.Up;
                    var kind = DecideLongEdge(span, i, e.Up, e.Down, showLongEdges);
                    if (kind == RenderKind.ArrowDown) downArrows++;
                    else if (kind == RenderKind.ArrowUp) upArrows++;
                }

                var width = Math.Max(prevEdges + upArrows, newEdgesCount + downArrows);
                var weight = sample > 1
                    ? 2.0 / (sample * (K + 1)) * (1 + (K - 1) * i / (sample - 1))
                    : 1.0;
                sum += width * weight;
                sumSquares += (double)width * width * weight;
                prevEdges = newEdgesCount;
            }

            var avg = sum;
            var dev = Math.Sqrt(Math.Max(0.0, sumSquares - avg * avg));
            return (int)Math.Round(avg + dev);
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
            this.edgesInRowField = edgesInRow;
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
                {
                    // A short edge shares its endpoint's slot. Reserving both creates a phantom lane.
                    if (e.Down - e.Up < LongEdgeSize && (r == e.Up || r == e.Down)) continue;
                    list.Add(new RowItem { IsNode = false, Up = e.Up, Down = e.Down });
                }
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
                        {
                            // 折叠处：只画箭头（位置取线段中点，避开节点圆）
                            rowEdges.Add(new EdgePrint
                            {
                                FromPosition = i, ToPosition = -1,
                                IsDown = kind == RenderKind.ArrowDown,
                                UpNode = ev.Up, DownNode = ev.Down, Kind = kind,
                            });
                        }
                        else if (kind == RenderKind.Segment)
                        {
                            // 关模式下紧贴端点的可见线段（JetBrains visiblePartSize 语义）：
                            // 必须真的画出来，否则长边两端连节点都接不上（旧实现漏了这支，
                            // 导致画面上只剩断在半空的线）。
                            if (r + 1 < n) AddEdgeBetween(r, i, ev, r + 1, isDown: true, rowEdges);
                            if (r - 1 >= 0) AddEdgeBetween(r, i, ev, r - 1, isDown: false, rowEdges);
                        }
                        // Hidden：本行不产出绘制元素
                    }
                    else
                    {
                        // **节点自己的邻接边不在本循环画**：它已由上面的
                        // AddEdgeToNeighbor（节点路径）产出。若这里再画一遍，
                        // 同一条边会以两种起点槽位各画一次——节点路径用**节点槽位**，
                        // 本循环用**边自己的槽位**，两者不同时就是一条多余的斜线。
                        // 作者 GUI 实测：主干每一行都多出一条红斜线，正是这个重复
                        //（row1 的 EdgePrint 同时含 from=0 to=0 与 from=1 to=0，同为边 (1,2)）。
                        if (ev.Up == r || ev.Down == r) continue;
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
            //   DOWN 边 (sourceRow -> neighborNode)；UP 边 (neighborNode -> sourceRow)
            var ev = isDown ? new RowItem { Up = sourceRow, Down = neighborNode }
                            : new RowItem { Up = neighborNode, Down = sourceRow };

            // **端点节点优先**：若邻行正是该边端点节点所在的行，落点必须用**节点槽位**。
            // 否则会用"边在邻行的在途槽位"——而邻行自己那一半是从**节点**起画的，
            // 两个半段起点不同 → 接缝处错位成斜线。
            // 作者 GUI 实测：主干每行一条红斜线，根因就是这里
            //（row0 用 tgt=1 的节点槽位 0，row1 却用 FindEdgePosition 得到 1 → (8,33)->(24,11) 斜线）。
            // 仅当邻居是本行紧邻行时才命中（远距离父子走下面的在途槽位查找，
            // 以保证与中间各行的在途位置一致）。
            var nodePosHere = NodePositionInRow(targetRow, neighborNode);
            if (nodePosHere != -1)
            {
                into.Add(new EdgePrint
                {
                    FromPosition = fromPosition, ToPosition = nodePosHere, IsDown = isDown,
                    UpNode = ev.Up, DownNode = ev.Down, Kind = RenderKind.Segment,
                    NodeTargetRow = neighborNode,
                });
                return;
            }

            // 邻行不是端节点所在行：按边查找其在途槽位
            var to = FindEdgePosition(targetRow, ev);
            if (to != -1)
                into.Add(new EdgePrint
                {
                    FromPosition = fromPosition, ToPosition = to, IsDown = isDown,
                    UpNode = ev.Up, DownNode = ev.Down, Kind = RenderKind.Segment,
                    NodeTargetRow = -1,
                });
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

        /// <summary>
        /// 该边在目标行里**实际被画到**的槽位。
        ///
        /// 关键：当目标行正是这条边的**端点节点**所在行时，必须返回**节点槽位**——
        /// 因为绘制端就在那里（GraphGeometry 对 fromNode == r 的边强制用节点槽位，
        /// AddEdgeToNeighbor 也从节点槽位起画）。若此处仍返回"边自己的槽位"，
        /// 两个口径不一致：邻行会画出一小截连到空槽位的线头（多余的线），
        /// 且两半段在接缝处对不上。
        /// 实测：row35 从节点槽位 1 画边 (35,37)，而 row36 回看时得到边槽位 0 → 多出线头。
        /// </summary>
        private int FindEdgePosition(int row, RowItem ev)
        {
            // 目标行是边的端点节点行 → 用节点槽位（与绘制口径一致）
            if (ev.Up == row || ev.Down == row) return nodePosition[row];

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