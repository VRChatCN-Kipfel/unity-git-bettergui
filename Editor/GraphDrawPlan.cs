using System;
using System.Collections.Generic;
using UnityEngine;

namespace KF.GitUI
{
    /// <summary>
    /// 把 <see cref="GraphGeometry.Result"/> 翻译成一串**绘制指令**（纯数据）。
    ///
    /// 为什么要多这一层（作者 2026-10-16 定案）：
    ///  · `Painter2D` 是 UI 资源，只能在主线程调用、且 batchmode 下不跑渲染循环，
    ///    导致绘制路径（AnGenerate）在自动测试里**完全无法覆盖**；
    ///  · 抽成"指令列表"后，路径数 / 指令数 / 颜色分组 / 是否留下未闭合 Path
    ///    全部可以断言，而不必真的画出来。
    ///
    /// 指令与 Painter2D 的调用一一对应：
    ///   BeginPath + MoveTo/LineTo + Stroke/Fill
    /// </summary>
    public static class GraphDrawPlan
    {
        public enum Op
        {
            BeginPath,
            MoveTo,
            LineTo,
            CurveTo,
            Arc,
            Stroke,
            Fill,
            SetStrokeColor,
            SetFillColor,
            SetLineWidth,
        }

        /// <summary>一条绘制指令。</summary>
        public struct Cmd
        {
            public Op Op;
            /// <summary>坐标（MoveTo/LineTo/Arc 的圆心）。</summary>
            public Vector2 P;
            public Vector2 Control1, Control2;
            /// <summary>Arc 半径。</summary>
            public float Radius;
            public Color Color;
            public float Width;
            public override string ToString() => Op == Op.MoveTo || Op == Op.LineTo || Op == Op.Arc
                ? $"{Op}({P.x:F1},{P.y:F1})"
                : Op == Op.BeginPath || Op == Op.Stroke || Op == Op.Fill
                    ? Op.ToString()
                    : $"{Op}({Width:F2})";
        }

        /// <summary>构建好的绘制计划（复用容器）。</summary>
        public sealed class Plan
        {
            public readonly List<Cmd> Cmds = new List<Cmd>(512);

            /// <summary>Stroke 次数 = 实际 draw call 数（关键性能指标）。</summary>
            public int StrokeCount { get; private set; }
            /// <summary>Fill 次数。</summary>
            public int FillCount { get; private set; }
            /// <summary>颜色分组数（线段）。</summary>
            public int ColorGroupCount { get; private set; }

            public void Reset()
            {
                Cmds.Clear();
                StrokeCount = 0;
                FillCount = 0;
                ColorGroupCount = 0;
            }

            internal void Add(Cmd c)
            {
                Cmds.Add(c);
                if (c.Op == Op.Stroke) StrokeCount++;
                else if (c.Op == Op.Fill) FillCount++;
            }

            internal void NoteColorGroup() => ColorGroupCount++;
        }

        /// <summary>
        /// 生成绘制计划。**纯函数**（仅写 plan），可在任意线程或测试中调用。
        /// </summary>
        /// <param name="geo">几何结果。</param>
        /// <param name="laneColor">泳道 → 颜色（与绘制时一致）。</param>
        /// <param name="rowHeight">行高（箭头尺寸依赖它）。</param>
        /// <param name="plan">输出（会先 Reset）。</param>
        public static void Build(GraphGeometry.Result geo, Func<int, Color> laneColor,
            float rowHeight, Plan plan)
        {
            if (plan == null) return;
            plan.Reset();
            if (geo == null || laneColor == null) return;

            // ---- 1) 线段：按颜色分组，同色合并成一条 Path（draw call 与颜色数相关）----
            var byColor = new Dictionary<int, List<GraphGeometry.Line>>();
            for (var i = 0; i < geo.Lines.Count; i++)
            {
                var ln = geo.Lines[i];
                List<GraphGeometry.Line> bucket;
                if (!byColor.TryGetValue(ln.ColorKey, out bucket))
                {
                    bucket = new List<GraphGeometry.Line>(16);
                    byColor[ln.ColorKey] = bucket;
                    plan.NoteColorGroup();
                }
                bucket.Add(ln);
            }

            foreach (var kv in byColor)
            {
                // 未选中：细线，一次 BeginPath + 多次 MoveTo/LineTo + 一次 Stroke
                var anyPlain = false;
                for (var i = 0; i < kv.Value.Count; i++) if (!kv.Value[i].Selected) { anyPlain = true; break; }
                if (anyPlain)
                {
                    plan.Add(new Cmd { Op = Op.SetStrokeColor, Color = laneColor(kv.Key) });
                    plan.Add(new Cmd { Op = Op.SetLineWidth, Width = 1.5f });
                    plan.Add(new Cmd { Op = Op.BeginPath });
                    for (var i = 0; i < kv.Value.Count; i++)
                    {
                        var ln = kv.Value[i];
                        if (ln.Selected) continue;
                        AddTrack(plan, ln);
                    }
                    plan.Add(new Cmd { Op = Op.Stroke });
                }

                // 选中：加粗。**注意必须先判有无再 BeginPath**——
                // 旧实现无条件 BeginPath 后用 if(anySelected) 才 Stroke，
                // 无选中线时会留下一个未闭合 Path 污染后续绘制。
                var anySel = false;
                for (var i = 0; i < kv.Value.Count; i++) if (kv.Value[i].Selected) { anySel = true; break; }
                if (anySel)
                {
                    plan.Add(new Cmd { Op = Op.SetStrokeColor, Color = laneColor(kv.Key) });
                    plan.Add(new Cmd { Op = Op.SetLineWidth, Width = 2.2f });
                    plan.Add(new Cmd { Op = Op.BeginPath });
                    for (var i = 0; i < kv.Value.Count; i++)
                    {
                        var ln = kv.Value[i];
                        if (!ln.Selected) continue;
                        AddTrack(plan, ln);
                    }
                    plan.Add(new Cmd { Op = Op.Stroke });
                }
            }

            // ---- 2) 箭头（严格照 JetBrains SimpleGraphCellPainter.paintLine）----
            //
            // 上游做法：paintLine(x1,y1,x2,y2, startArrowX,startArrowY, hasArrow,...)
            //   竖线（x1==x2）：startArrow = (x1, y2)          ← 箭头尖在**线段终点**
            //   斜线          ：startArrow = ((x1+x2)/2,(y1+y2)/2) ← 箭头尖在**线段中点**
            // 两笔 = rotate(x1, y1, startArrow, ±角度, ARROW_LENGTH * rowHeight)
            //   rotate 把 (x1 - 尖) 归一化后乘 ARROW_LENGTH*rowHeight，再旋转 ±θ。
            //   θ = acos(sqrt(ARROW_ANGLE_COS2=0.7)) ≈ 33.2°；ARROW_LENGTH = 0.3。
            //
            // 我旧实现是"固定 half=len*0.62 画两笔、方向写死"，和上游完全不同：
            // 角度不对、方向也不随线段实际走向（斜线时箭头会歪掉）。
            for (var i = 0; i < geo.Arrows.Count; i++)
            {
                var a = geo.Arrows[i];
                plan.Add(new Cmd { Op = Op.SetStrokeColor, Color = laneColor(a.ColorKey) });
                plan.Add(new Cmd { Op = Op.SetLineWidth, Width = 1.2f });

                // 箭头尖（a.X, a.Y 已由 GraphGeometry 按"线段中点"算好）；
                // 两笔的**指向端**是线段起点 (a.SrcX, a.SrcY)（靠近节点那一侧）。
                var tipX = a.X;
                var tipY = a.Y;
                var srcX = a.SrcX;
                var srcY = a.SrcY;

                var len = ArrowLength * rowHeight;
                var cosTheta = Mathf.Sqrt(ArrowAngleCos2);
                var sinTheta = Mathf.Sqrt(1f - ArrowAngleCos2);

                var p1 = RotateAround(srcX, srcY, tipX, tipY, cosTheta, sinTheta, len);
                var p2 = RotateAround(srcX, srcY, tipX, tipY, cosTheta, -sinTheta, len);

                plan.Add(new Cmd { Op = Op.BeginPath });
                plan.Add(new Cmd { Op = Op.MoveTo, P = new Vector2(tipX, tipY) });
                plan.Add(new Cmd { Op = Op.LineTo, P = p1 });
                plan.Add(new Cmd { Op = Op.MoveTo, P = new Vector2(tipX, tipY) });
                plan.Add(new Cmd { Op = Op.LineTo, P = p2 });
                plan.Add(new Cmd { Op = Op.Stroke });
            }

            // ---- 3) 节点（压在最上层）----
            for (var i = 0; i < geo.Circles.Count; i++)
            {
                var c = geo.Circles[i];
                if (c.Ring)
                {
                    plan.Add(new Cmd { Op = Op.SetStrokeColor, Color = c.Color });
                    plan.Add(new Cmd { Op = Op.SetLineWidth, Width = 1.4f });
                    plan.Add(new Cmd { Op = Op.BeginPath });
                    plan.Add(new Cmd { Op = Op.Arc, P = new Vector2(c.X, c.Y), Radius = c.Radius + 2.5f });
                    plan.Add(new Cmd { Op = Op.Stroke });
                }
                plan.Add(new Cmd { Op = Op.SetFillColor, Color = c.Color });
                plan.Add(new Cmd { Op = Op.BeginPath });
                plan.Add(new Cmd { Op = Op.Arc, P = new Vector2(c.X, c.Y), Radius = c.Radius });
                plan.Add(new Cmd { Op = Op.Fill });

                if (c.HeadDot)
                {
                    plan.Add(new Cmd { Op = Op.SetFillColor, Color = Color.white });
                    plan.Add(new Cmd { Op = Op.BeginPath });
                    plan.Add(new Cmd { Op = Op.Arc, P = new Vector2(c.X, c.Y), Radius = 1.8f });
                    plan.Add(new Cmd { Op = Op.Fill });
                }
            }
        }

        private static void AddTrack(Plan plan, GraphGeometry.Line line)
        {
            var end = new Vector2(line.X2, line.Y2);
            plan.Add(new Cmd { Op = Op.MoveTo, P = new Vector2(line.X1, line.Y1) });
            if (Mathf.Approximately(line.X1, line.X2))
            {
                plan.Add(new Cmd { Op = Op.LineTo, P = end });
                return;
            }
            var run = (line.Y2 - line.Y1) * 0.46f;
            plan.Add(new Cmd
            {
                Op = Op.CurveTo, P = end,
                Control1 = new Vector2(line.X1, line.Y1 + run),
                Control2 = new Vector2(line.X2, line.Y2 - run),
            });
        }

        /// <summary>箭头长度系数（JetBrains <c>ARROW_LENGTH = 0.3</c>，乘 rowHeight）。</summary>
        public const float ArrowLength = 0.3f;
        /// <summary>箭头两笔夹角的 cos²（JetBrains <c>ARROW_ANGLE_COS2 = 0.7</c>）。</summary>
        public const float ArrowAngleCos2 = 0.7f;

        /// <summary>
        /// 移植 JetBrains <c>SimpleGraphCellPainter.rotate</c>：
        /// 把 (x,y) 相对 (centerX,centerY) 的向量缩放到 arrowLength 后旋转 (cos,sin)，
        /// 再平移到 center。用于计算箭头两笔的**指向端**。
        /// </summary>
        /// <returns>旋转后的点。</returns>
        private static Vector2 RotateAround(float x, float y,
            float centerX, float centerY, float cos, float sin, float arrowLength)
        {
            var tx = x - centerX;
            var ty = y - centerY;
            var d = Mathf.Sqrt(tx * tx + ty * ty);
            if (d <= 0.0001f) return new Vector2(centerX, centerY);   // 退化保护：避免除零
            var scaleX = arrowLength * tx / d;
            var scaleY = arrowLength * ty / d;
            var rotX = scaleX * cos - scaleY * sin;
            var rotY = scaleX * sin + scaleY * cos;
            return new Vector2(rotX + centerX, rotY + centerY);
        }

        /// <summary>
        /// 结构不变量检查（供冒烟断言）：每个 BeginPath 都必须以 Stroke/Fill 收尾，
        /// 不允许留下未闭合路径。返回问题描述，null = 正常。
        /// </summary>
        public static string Validate(Plan plan)
        {
            if (plan == null) return "plan is null";
            var open = false;
            for (var i = 0; i < plan.Cmds.Count; i++)
            {
                var op = plan.Cmds[i].Op;
                if (op == Op.BeginPath)
                {
                    if (open) return $"指令 {i}: 上一个 BeginPath 未闭合";
                    open = true;
                }
                else if (op == Op.Stroke || op == Op.Fill)
                {
                    if (!open) return $"指令 {i}: {op} 之前没有 BeginPath";
                    open = false;
                }
            }
            return open ? "末尾遗留未闭合的 BeginPath" : null;
        }
    }
}
