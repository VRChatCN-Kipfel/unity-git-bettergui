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

                    // 长边折叠行。**照 JetBrains paintLine：先画线，再画箭头**——
                    // paintLine 里 `g2.draw(Line2D(x1,y1,x2,y2))` 在画箭头之前无条件执行，
                    // hasArrow 只决定"是否再补两笔"。旧实现只产 Arrow、不产 Line，
                    // 于是箭头悬在半空没有线托着（作者 GUI 所见"箭头错位"）。
                    //
                    // 箭头尖位置（paintEdge L156-168）：
                    //   竖线（from==to）→ (x1, y2)              尖在**线段终点**
                    //   斜线           → ((x1+x2)/2,(y1+y2)/2) 尖在**线段中点**
                    if (e.Kind == RowPrinter.RenderKind.ArrowDown
                        || e.Kind == RowPrinter.RenderKind.ArrowUp)
                    {
                        var down = e.Kind == RowPrinter.RenderKind.ArrowDown;
                        var laneXpos = laneX(e.FromPosition);
                        var arrowVertical = Mathf.Abs(x1 - laneXpos) < 0.001f;
                        // 线段终点 y：与普通边相同的"过画半格"口径
                        var y2 = down ? cy + rowHeight : cy - rowHeight;

                        // ① 线段本体（不可省——箭头要长在线上）
                        result.Lines.Add(new Line
                        {
                            X1 = x1, Y1 = cy,
                            X2 = arrowVertical ? x1 : laneXpos, Y2 = y2,
                            ColorKey = printer.LayoutIndex(e.UpNode >= 0 ? e.UpNode : r),
                            Selected = (r == selectedRow),
                        });

                        // ② 箭头：竖线尖在线段终点、斜线尖在线段中点
                        var tipX = arrowVertical ? x1 : (x1 + laneXpos) * 0.5f;
                        var tipY = arrowVertical
                            ? (down ? cy + rowHeight * 0.5f : cy - rowHeight * 0.5f)
                            : (y2 + cy) * 0.5f;
                        result.Arrows.Add(new Arrow
                        {
                            X = tipX,
                            Y = tipY,
                            SrcX = x1,
                            SrcY = cy,
                            Down = down,
                            ColorKey = printer.LayoutIndex(e.UpNode),
                        });
                        continue;
                    }

                    var selected = (r == selectedRow
                        || (e.IsDown ? e.DownNode == selectedRow : e.UpNode == selectedRow));
                    var x2 = laneX(e.NodeTargetRow >= 0
                        ? printer.GetNodePosition(e.NodeTargetRow)
                        : e.ToPosition);

                    // 斜线过画半格（JetBrains "paint non-vertical lines twice the size"）：
                    // 两端各探出半格，上下行在接缝处**重叠**而非首尾相接，视觉必然连续。
                    // 竖线只画到边界（重叠会抖动）。
                    var isVertical = Math.Abs(x1 - x2) < 0.001f;
                    float cy2;
                    if (isVertical)
                        cy2 = cy + (e.IsDown ? rowHeight * 0.5f : -rowHeight * 0.5f);
                    else
                        cy2 = cy + (e.IsDown ? rowHeight : -rowHeight);

                    result.Lines.Add(new Line
                    {
                        X1 = x1, Y1 = cy1, X2 = x2, Y2 = cy2,
                        ColorKey = printer.LayoutIndex(e.UpNode >= 0 ? e.UpNode : r),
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
