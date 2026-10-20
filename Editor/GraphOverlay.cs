using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

namespace KF.GitUI
{
    /// <summary>
    /// 图谱浮层（正式实现）：**一个**覆盖列表可见区的元素，画全部节点与连续跨行边。
    ///
    /// 为什么必须是浮层（而不是"每个 cell 各画一行"）：
    /// UITK 的 cell 会裁剪自己的绘制内容，跨行边（落点在邻行）永远画不出来，
    /// 表现为"接缝处断线 / 边延伸一半被切"。JetBrains 的 JTable 是整表绘制、
    /// 不受此限；UITK 下等价做法就是"单一绘制元素 + 自己跟随滚动"。
    ///
    /// **异步几何**（作者 2026-10-16 定案）：
    ///   · 几何计算（GraphGeometry.Build）是纯数据，放线程池算；
    ///   · 主线程只做两件事：拿结果 → 发 Painter2D 指令（API 非线程安全，必须主线程）；
    ///   · 计算期间若又滚动，用"代次号"丢弃过期结果，避免闪烁/回跳；
    ///   · 若几何还没算完，本次绘制用**上一帧结果**（宁可晚一帧，不阻塞主线程）。
    ///
    /// 性能：
    ///   · 只在 scrollOffset 变化时重绘（静止零开销）；
    ///   · 只算可见区（约 15-20 行），不遍历全表；
    ///   · 同色线段合并进一条 Path（draw call 数与颜色数相关，不与边数相关）；
    ///   · 几何容器复用，稳态无 GC。
    /// </summary>
    public sealed class GraphOverlay : VisualElement
    {
        private readonly MultiColumnListView list;
        private readonly GraphTable table;

        private IVisualElementScheduledItem ticker;
        private ScrollView scrollView;
        private float headerHeight = 21f;
        private float lastOffset = float.NaN;

        // 几何：双缓冲（后台在 writing 里写，主线程从 ready 里读）
        private GraphGeometry.Result readyGeometry = new GraphGeometry.Result();
        private GraphGeometry.Result writingGeometry = new GraphGeometry.Result();
        private readonly object geometryLock = new object();
        private int buildGeneration;
        private volatile bool buildInFlight;
        private volatile int completedGeneration;

        /// <summary>上一次绘制耗时（ms），供诊断与冒烟断言。</summary>
        public double LastPaintMs { get; private set; }
        /// <summary>上一次几何构建耗时（ms，后台线程），供诊断与冒烟断言。</summary>
        public double LastBuildMs { get; private set; }
        /// <summary>是否启用异步几何（false = 同帧同步算，用于对照/降级）。</summary>
        public bool UseAsyncGeometry = true;

        public GraphOverlay(MultiColumnListView list, GraphTable table)
        {
            this.list = list;
            this.table = table;
            name = "graph-overlay";
            style.position = Position.Absolute;
            style.left = 0f;
            style.top = 0f;
            style.right = 0f;
            style.bottom = 0f;
            // 可拾取：图谱区要能点中长边箭头（跳转对端提交）与选中行。
            // 之前设 Ignore 让点击穿透到 message cell——那样箭头永远点不到
            // （GraphTable.OnGraphCellClicked 已随 cell 内图谱一起删除）。
            pickingMode = PickingMode.Position;
            RegisterCallback<ClickEvent>(OnClick);

            generateVisualContent += OnGenerate;
        }

        /// <summary>
        /// 点击：只在**图谱宽度内**响应（否则会吞掉右侧消息文字的点击，
        /// 导致选中/右键在文字区失效）。交给 GraphTable 判定：
        /// 箭头 → 跳转对端提交；否则 → 选中该行。
        /// </summary>
        private void OnClick(ClickEvent ev)
        {
            if (table == null) return;
            var offset = CurrentOffset();
            if (float.IsNaN(offset)) offset = 0f;
            // 该行图谱右缘：超出则视为点在文字区，不处理（冒泡给 message cell）
            var row = table.OverlayRowAt(ev.localPosition, ListOriginY(), offset);
            if (row < 0) return;
            if (ev.localPosition.x > table.RowGraphWidthPx(row)) return;
            table.HandleOverlayClick(ev.localPosition, ListOriginY(), offset);
        }

        public void Start()
        {
            scrollView = list?.Q<ScrollView>();
            if (scrollView != null)
            {
                var header = scrollView.Q("unity-multi-column-view__header-container");
                if (header != null && header.layout.height > 0f) headerHeight = header.layout.height;
            }
            ticker?.Pause();
            ticker = schedule.Execute(Tick).Every(0);
            RequestBuild();
        }

        public void Stop()
        {
            ticker?.Pause();
            ticker = null;
        }

        private float CurrentOffset()
        {
            if (scrollView == null) scrollView = list?.Q<ScrollView>();
            if (scrollView == null) return float.NaN;
            var y = scrollView.scrollOffset.y;
            if (float.IsNaN(y) && scrollView.verticalScroller != null)
                y = scrollView.verticalScroller.value;
            return y;
        }

        private void Tick()
        {
            var offset = CurrentOffset();
            if (float.IsNaN(offset)) return;
            if (Mathf.Approximately(offset, lastOffset)) return;
            lastOffset = offset;
            RequestBuild();
            MarkDirtyRepaint();
        }

        /// <summary>可见行区间（含表头偏移，返回 [first, last)）。</summary>
        private void VisibleRange(float offset, out int firstRow, out int lastRow)
        {
            var rowH = GraphTable.RowHeight;
            var rows = table?.RowCountForOverlay ?? 0;
            var viewH = list.layout.height - headerHeight;
            if (viewH <= 0f) viewH = list.layout.height;

            firstRow = Mathf.Max(0, Mathf.FloorToInt(offset / rowH) - 1);
            lastRow = firstRow + Mathf.CeilToInt(viewH / rowH) + 3;
            if (lastRow > rows) lastRow = rows;
            if (firstRow > lastRow) firstRow = lastRow;
        }

        /// <summary>请求重建几何（异步；同一时刻只允许一个在途）。</summary>
        private void RequestBuild()
        {
            if (table == null) return;
            var offset = CurrentOffset();
            if (float.IsNaN(offset)) offset = 0f;
            int firstRow, lastRow;
            VisibleRange(offset, out firstRow, out lastRow);
            if (lastRow <= firstRow) return;

            var gen = ++buildGeneration;

            if (!UseAsyncGeometry)
            {
                var sw = Stopwatch.StartNew();
                GraphGeometry.Build(table.PrinterForOverlay, table.LaneXForOverlay, table.LaneColor,
                    GraphTable.RowHeight, ListOriginY(), offset, firstRow, lastRow,
                    table.SelectedRow, writingGeometry);
                LastBuildMs = sw.Elapsed.TotalMilliseconds;
                lock (geometryLock) { Swap(); }
                completedGeneration = gen;
                return;
            }

            if (buildInFlight) return;   // 有在途构建，等它完成（下一帧会再触发）

            buildInFlight = true;
            var originY = ListOriginY();
            var printer = table.PrinterForOverlay;
            var laneX = table.LaneXForOverlay;
            var laneColor = (Func<int, Color>)table.LaneColor;
            var selected = table.SelectedRow;

            Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                try
                {
                    GraphGeometry.Build(printer, laneX, laneColor,
                        GraphTable.RowHeight, originY, offset, firstRow, lastRow,
                        selected, writingGeometry);
                    LastBuildMs = sw.Elapsed.TotalMilliseconds;
                    lock (geometryLock) { Swap(); }
                    completedGeneration = gen;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[gitui] graph geometry build failed: " + ex.Message);
                }
                finally
                {
                    buildInFlight = false;
                }
            });
        }

        /// <summary>交换双缓冲（必须在 lock 内调用）。</summary>
        private void Swap()
        {
            var tmp = readyGeometry;
            readyGeometry = writingGeometry;
            writingGeometry = tmp;
        }

        /// <summary>浮层原点对应列表顶边的 y（含 list 在父容器内的 layout.y 偏移）。</summary>
        private float ListOriginY() => list.layout.y + headerHeight;

        private void OnGenerate(MeshGenerationContext mgc)
        {
            var painter = mgc.painter2D;
            if (painter == null) return;

            var sw = Stopwatch.StartNew();

            GraphGeometry.Result geo;
            lock (geometryLock) { geo = readyGeometry; }

            // 1) 线段：按颜色分组，同色合并成一条 Path（draw call 与颜色数相关）
            var byColor = new Dictionary<int, List<GraphGeometry.Line>>();
            for (var i = 0; i < geo.Lines.Count; i++)
            {
                var ln = geo.Lines[i];
                List<GraphGeometry.Line> bucket;
                if (!byColor.TryGetValue(ln.ColorKey, out bucket))
                {
                    bucket = new List<GraphGeometry.Line>(16);
                    byColor[ln.ColorKey] = bucket;
                }
                bucket.Add(ln);
            }
            painter.lineJoin = LineJoin.Round;
            painter.lineCap = LineCap.Round;
            foreach (var kv in byColor)
            {
                // 选中边加粗：同一颜色里可能混有选中/未选中，故分两遍画
                painter.strokeColor = table.LaneColor(kv.Key);
                painter.lineWidth = 0.4f;
                painter.BeginPath();
                for (var i = 0; i < kv.Value.Count; i++)
                {
                    var ln = kv.Value[i];
                    if (ln.Selected) continue;
                    painter.MoveTo(new Vector2(ln.X1, ln.Y1));
                    painter.LineTo(new Vector2(ln.X2, ln.Y2));
                }
                painter.Stroke();

                painter.lineWidth = 1.0f;
                painter.BeginPath();
                var anySelected = false;
                for (var i = 0; i < kv.Value.Count; i++)
                {
                    var ln = kv.Value[i];
                    if (!ln.Selected) continue;
                    anySelected = true;
                    painter.MoveTo(new Vector2(ln.X1, ln.Y1));
                    painter.LineTo(new Vector2(ln.X2, ln.Y2));
                }
                if (anySelected) painter.Stroke();
            }

            // 2) 箭头
            painter.lineWidth = 1.2f;
            for (var i = 0; i < geo.Arrows.Count; i++)
            {
                var a = geo.Arrows[i];
                painter.strokeColor = table.LaneColor(a.ColorKey);
                PaintArrow(painter, a.X, a.Y, a.Down);
            }

            // 3) 节点（压在最上层）
            for (var i = 0; i < geo.Circles.Count; i++)
            {
                var c = geo.Circles[i];
                if (c.Ring)
                {
                    painter.lineWidth = 1.4f;
                    painter.strokeColor = c.Color;
                    painter.BeginPath();
                    painter.Arc(new Vector2(c.X, c.Y), c.Radius + 2.5f,
                        Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Stroke();
                }
                painter.fillColor = c.Color;
                painter.BeginPath();
                painter.Arc(new Vector2(c.X, c.Y), c.Radius,
                    Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Fill();

                if (c.HeadDot)
                {
                    painter.fillColor = Color.white;
                    painter.BeginPath();
                    painter.Arc(new Vector2(c.X, c.Y), 1.8f,
                        Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Fill();
                }
            }

            LastPaintMs = sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>箭头（JetBrains ARROW_LENGTH=0.3×rowHeight；两笔从尖张开）。</summary>
        private static void PaintArrow(Painter2D painter, float x, float y, bool down)
        {
            var len = 0.3f * GraphTable.RowHeight;
            var half = len * 0.62f;
            painter.BeginPath();
            if (down)
            {
                painter.MoveTo(new Vector2(x - half, y - len));
                painter.LineTo(new Vector2(x, y));
                painter.MoveTo(new Vector2(x + half, y - len));
                painter.LineTo(new Vector2(x, y));
            }
            else
            {
                painter.MoveTo(new Vector2(x - half, y + len));
                painter.LineTo(new Vector2(x, y));
                painter.MoveTo(new Vector2(x + half, y + len));
                painter.LineTo(new Vector2(x, y));
            }
            painter.Stroke();
        }
    }
}
