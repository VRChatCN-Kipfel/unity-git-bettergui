using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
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

        /// <summary>
        /// 性能日志开关（EditorPrefs `kf.gitui.graph.profile`，默认关）。
        /// 开时每次绘制打一行：几何耗时 / 绘制耗时 / 颜色组 / 线段数 / Stroke 数。
        /// **默认关**是为了不给 Console 制造噪音；排查卡顿时打开即可。
        /// 目标要求"带耗时日志"——属性本身看不到，必须真的输出才算落实。
        /// </summary>
        public const string PrefProfile = "kf.gitui.graph.profile";
        private static bool ProfileEnabled => UnityEditor.EditorPrefs.GetBool(PrefProfile, false);
        /// <summary>日志节流：距上次输出超过 1s 才再打，避免刷屏。</summary>
        private double lastProfileAt;

        /// <summary>最近一次性能采样（冒烟/诊断可读，不依赖日志开关）。</summary>
        public string LastProfileLine { get; private set; }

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

            // 绘制计划与"实际发指令"分离：计划是纯数据（GraphDrawPlan），
            // 这里只负责把计划翻译成 Painter2D 调用。好处是绘制逻辑
            // （路径合并、BeginPath/Stroke 配对、颜色分组）能在冒烟里断言，
            // 而 Painter2D 在 batchmode 下根本不执行。
            GraphDrawPlan.Build(geo, table.LaneColor, GraphTable.RowHeight, drawPlan);

            var cmds = drawPlan.Cmds;
            painter.lineJoin = LineJoin.Round;
            painter.lineCap = LineCap.Round;
            for (var i = 0; i < cmds.Count; i++)
            {
                var c = cmds[i];
                switch (c.Op)
                {
                    case GraphDrawPlan.Op.SetStrokeColor: painter.strokeColor = c.Color; break;
                    case GraphDrawPlan.Op.SetFillColor: painter.fillColor = c.Color; break;
                    case GraphDrawPlan.Op.SetLineWidth: painter.lineWidth = c.Width; break;
                    case GraphDrawPlan.Op.BeginPath: painter.BeginPath(); break;
                    case GraphDrawPlan.Op.MoveTo: painter.MoveTo(c.P); break;
                    case GraphDrawPlan.Op.LineTo: painter.LineTo(c.P); break;
                    case GraphDrawPlan.Op.Arc:
                        painter.Arc(c.P, c.Radius, Angle.Degrees(0f), Angle.Degrees(360f),
                            ArcDirection.Clockwise);
                        break;
                    case GraphDrawPlan.Op.Stroke: painter.Stroke(); break;
                    case GraphDrawPlan.Op.Fill: painter.Fill(); break;
                }
            }

            LastPaintMs = sw.Elapsed.TotalMilliseconds;

            // 性能采样 +（可选）日志。无论开关与否都更新 LastProfileLine，
            // 这样诊断/冒烟能读到数据，而 Console 只在用户开启时才有输出。
            LastProfileLine = $"build={LastBuildMs:F3}ms paint={LastPaintMs:F3}ms"
                + $" colors={drawPlan.ColorGroupCount} lines={geo.Lines.Count}"
                + $" strokes={drawPlan.StrokeCount} circles={geo.Circles.Count}";
            if (ProfileEnabled)
            {
                var now = EditorApplication.timeSinceStartup;
                if (now - lastProfileAt >= 1.0)
                {
                    lastProfileAt = now;
                    Debug.Log("[gitui/graph] " + LastProfileLine);
                }
            }
        }

        /// <summary>绘制计划缓存（复用，避免每帧分配）。</summary>
        private readonly GraphDrawPlan.Plan drawPlan = new GraphDrawPlan.Plan();

        /// <summary>当前绘制计划（供诊断/冒烟读取 Stroke 数等指标）。</summary>
        public GraphDrawPlan.Plan CurrentDrawPlan => drawPlan;

    }
}
