using System;
using System.Collections.Generic;
using UnityEngine;

namespace KF.GitUI
{
    /// <summary>
    /// 图谱的**纯几何**构建器：把 RowPrinter 的行/边信息压成一组绘制原语。
    ///
    /// 设计要点（作者 2026-10-16 定案"浮层 + 异步"）：
    ///  1. **零 UI 依赖**：只产出坐标与颜色，不碰 Painter2D / VisualElement。
    ///     因此可在线程池里跑（GraphOverlay 就是这么用的），也可被冒烟直接断言。
    ///  2. **只算可见区**：输入 firstRow/lastRow，不遍历全表（2000 行仓也只算 20 行）。
    ///  3. **按颜色分组**：同色线段合并进同一条 Path，减少 Stroke 次数
    ///     （每帧 draw call 是主要开销，不是坐标计算）。
    ///  4. **不做分配复用之外的优化**：复用调用方传入的 List，避免每帧 GC。
    ///
    /// 坐标系：**浮层局部坐标**（y=0 = 列表顶边、已含 headerHeight 偏移，由调用方给）。
    /// </summary>
    public static class GraphGeometry
    {
        /// <summary>一条直线段（浮层局部坐标）。</summary>
        public struct Line
        {
            public float X1, Y1, X2, Y2;
            /// <summary>所属颜色组（= 泳道色索引，见 Builder 里的 colorKey）。</summary>
            public int ColorKey;
            /// <summary>true = 该边与选中行相邻，用加粗线宽。</summary>
            public bool Selected;
        }

        /// <summary>一个节点圆。</summary>
        public struct Circle
        {
            public float X, Y, Radius;
            public Color Color;
            /// <summary>选中行的节点：外面加一圈同色圆环。</summary>
            public bool Ring;
            /// <summary>HEAD 节点：圆心再加一个白点。</summary>
            public bool HeadDot;
        }

        /// <summary>
        /// 一个箭头。语义照 JetBrains <c>SimpleGraphCellPainter.paintLine</c>：
        ///   (X, Y)     = **箭头尖**（竖线在线段终点、斜线在线段中点）
        ///   (SrcX,SrcY)= 两笔的**指向端**（线段起点，即靠近节点那一侧）
        /// 两笔 = 把 (Src - 尖) 归一化后按 ±θ 旋转，θ = acos(sqrt(0.7))。
        /// </summary>
        public struct Arrow
        {
            public float X, Y;
            public float SrcX, SrcY;
            public bool Down;
            public int ColorKey;
        }

        /// <summary>构建结果（复用同一实例，避免每帧新建）。</summary>
        public sealed class Result
        {
            public readonly List<Line> Lines = new List<Line>(256);
            public readonly List<Circle> Circles = new List<Circle>(64);
            public readonly List<Arrow> Arrows = new List<Arrow>(32);

            public void Clear()
            {
                Lines.Clear();
                Circles.Clear();
                Arrows.Clear();
            }
        }

        /// <summary>
        /// 构建可见区几何。**纯函数**（除写入 result 外无副作用），可后台线程调用。
        /// </summary>
        /// <param name="printer">行/边数据源。</param>
        /// <param name="laneX">槽位 → x 的函数（调用方给，含钳制逻辑）。</param>
        /// <param name="laneColor">泳道索引 → 颜色的函数。</param>
        /// <param name="rowHeight">行高。</param>
        /// <param name="originY">可见区第一个像素对应的浮层 y（= listTop + headerHeight）。</param>
        /// <param name="scrollOffset">当前滚动位移。</param>
        /// <param name="firstRow">可见第一行。</param>
        /// <param name="lastRow">可见末行（不含）。</param>
        /// <param name="selectedRow">选中行号（-1 = 无）。</param>
        /// <param name="result">输出容器（复用）。</param>
        public static void Build(
            RowPrinter printer,
            Func<int, float> laneX,
            Func<int, Color> laneColor,
            float rowHeight,
            float originY,
            float scrollOffset,
            int firstRow,
            int lastRow,
            int selectedRow,
            Result result)
        {
            if (result == null) return;
            result.Clear();
            if (printer == null) return;

            if (firstRow < 0) firstRow = 0;
            if (lastRow > printer.Rows) lastRow = printer.Rows;

            // 行中心 y（浮层局部坐标）。斜线要过画半格，故可能与邻行的绘制重叠。
            Func<int, float> rowCenterY = r =>
                originY + r * rowHeight - scrollOffset + rowHeight * 0.5f;

            for (var r = firstRow; r < lastRow; r++)
            {
                var cy = rowCenterY(r);

                // ---- 边（先画，节点压上）----
                var edges = printer.GetEdgesInRow(r);
                for (var i = 0; i < edges.Count; i++)
                {
                    var e = edges[i];
                    var fromNode = e.IsDown ? e.UpNode : e.DownNode;
                    var x1 = laneX(fromNode == r ? printer.GetNodePosition(r) : e.FromPosition);
                    var cy1 = cy;

                    // 折叠长边的箭头 = JetBrains 的 **TerminalEdgePrintElement**。
                    // 照 SimpleGraphCellPainter.paintEdge（L158-169）：
                    //   if (from == to) {                       // 竖线
                    //     arrowGap = if (isTerminal) circleRadius/2 + 1 else 0
                    //     y2 = if (isDown) rowHeight - arrowGap else arrowGap
                    //     paintLine(x1, y1, x1, y2, x1, y2, ...)   // 尖 = (x1, y2)
                    //   } else { assert(!isTerminal) ... }        // Terminal 必为竖线
                    //
                    // 也就是说：**箭头画在"边自己的泳道"上，是竖直的一段短线**，
                    // 不是从节点斜着连过去。我此前把它当一般斜线处理（从节点斜画、
                    // 箭头放中点），结果线会越过箭头伸到前面——作者 GUI 所指"线突出到
                    // 箭头前面"。
                    if (e.Kind == RowPrinter.RenderKind.ArrowDown
                        || e.Kind == RowPrinter.RenderKind.ArrowUp)
                    {
                        var down = e.Kind == RowPrinter.RenderKind.ArrowDown;
                        // 箭头的 x = **边自己的槽位**（不是节点槽位）
                        var arrowX = laneX(e.FromPosition);
                        // arrowGap = circleRadius/2 + 1（与 upstream TerminalEdgePrintElement 同式）
                        var arrowGap = GraphTable.NodeRadius * 0.5f + 1f;
                        var y2tip = down ? cy + rowHeight * 0.5f - arrowGap : cy - rowHeight * 0.5f + arrowGap;
                        // 竖直线段：从行中心到箭头尖（**不越过尖**，所以不会"突出"）
                        result.Lines.Add(new Line
                        {
                            X1 = arrowX, Y1 = cy,
                            X2 = arrowX, Y2 = y2tip,
                            ColorKey = printer.LayoutIndex(e.UpNode >= 0 ? e.UpNode : r),
                            Selected = (r == selectedRow),
                        });
                        // 箭头尖就在线段终点；两笔指向线段起点（行中心那侧）
                        result.Arrows.Add(new Arrow
                        {
                            X = arrowX, Y = y2tip,
                            SrcX = arrowX, SrcY = cy,
                            Down = down,
                            ColorKey = printer.LayoutIndex(e.UpNode),
                        });
                        continue;
                    }

                    var shortEdge = e.DownNode - e.UpNode < RowPrinter.LongEdgeSize;
                    // Adjacent row descriptors both describe a short edge segment. Draw it once.
                    if (shortEdge && !e.IsDown && r > firstRow) continue;
                    var selected = r == selectedRow || e.UpNode == selectedRow || e.DownNode == selectedRow;
                    var x2 = laneX(e.NodeTargetRow >= 0
                        ? printer.GetNodePosition(e.NodeTargetRow)
                        : e.ToPosition);

                    var isVertical = Math.Abs(x1 - x2) < 0.001f;
                    var distance = !shortEdge && isVertical ? rowHeight * 0.5f : rowHeight;
                    var cy2 = cy + (e.IsDown ? distance : -distance);
                    var colorKey = printer.LayoutIndex(e.UpNode >= 0 ? e.UpNode : r);
                    if (shortEdge && e.DownNode >= 0)
                        colorKey = Math.Max(colorKey, printer.LayoutIndex(e.DownNode));

                    result.Lines.Add(new Line
                    {
                        X1 = x1, Y1 = cy1, X2 = x2, Y2 = cy2,
                        ColorKey = colorKey,
                        Selected = selected,
                    });
                }

                // ---- 节点 ----
                var nodes = printer.GetNodesInRow(r);
                for (var i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    result.Circles.Add(new Circle
                    {
                        X = laneX(printer.GetNodePosition(r)),
                        Y = cy,
                        Radius = GraphTable.NodeRadius,
                        Color = laneColor(printer.LayoutIndex(r)),
                        Ring = r == selectedRow,
                        HeadDot = n.IsHead,
                    });
                }
            }
        }
    }
}
