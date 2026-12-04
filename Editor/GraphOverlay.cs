using System;
using System.Diagnostics;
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
    /// 滚动、图谱数据、选中行或布局变化时，只为可见行计算几何。
    /// 线程池写入备用缓冲，主线程在完成后提交结果和重绘。计算期间有更新时，
    /// 丢弃过期结果并处理最后一次视图变化。没有待处理变化时暂停调度。
    /// </summary>
    public sealed class GraphOverlay : VisualElement
    {
        private readonly MultiColumnListView list;
        private readonly GraphTable table;

        private IVisualElementScheduledItem ticker;
        private ScrollView scrollView;
        private VisualElement viewport;
        private bool running;
        private bool needsBuild;
        private Task<double> activeBuild;

        private GraphGeometry.Result readyGeometry = new GraphGeometry.Result();
        private GraphGeometry.Result writingGeometry = new GraphGeometry.Result();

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
            // **必须 Ignore**：浮层铺满整个可见区，若设 PickingMode.Position
            // 会把 WheelEvent 一并吞掉 → **列表滚轮完全失灵**（作者 GUI 实测）。
            // 上一版只给 ClickEvent 加了"在图谱宽度内才响应"的守卫，滚轮没有任何
            // 守卫，所以滚不动。改为完全不拾取：点击交给本就覆盖整行的 message cell
            //（cell 的 paddingLeft 区域也在其命中范围内），由它转发图谱区点击。
            pickingMode = PickingMode.Ignore;

            generateVisualContent += OnGenerate;
        }

        public void Start()
        {
            if (list == null || table == null) return;
            if (!running)
            {
                running = true;
                list.RegisterCallback<GeometryChangedEvent>(OnLayoutChanged);
                table.OverlayGeometryChanged += RequestBuild;
            }
            ObserveScrollView();
            RequestBuild();
        }

        public void Stop()
        {
            if (!running) return;
            running = false;
            needsBuild = false;
            list.UnregisterCallback<GeometryChangedEvent>(OnLayoutChanged);
            table.OverlayGeometryChanged -= RequestBuild;
            UnobserveScrollView();
            ticker?.Pause();
            readyGeometry.Clear();
        }

        private void ObserveScrollView()
        {
            var current = list.Q<ScrollView>();
            if (current == scrollView) return;
            UnobserveScrollView();
            scrollView = current;
            viewport = current?.contentViewport;
            if (current == null) return;
            current.verticalScroller.valueChanged += OnScrollChanged;
            current.horizontalScroller.valueChanged += OnScrollChanged;
            viewport.RegisterCallback<GeometryChangedEvent>(OnLayoutChanged);
        }

        private void UnobserveScrollView()
        {
            if (scrollView != null)
            {
                scrollView.verticalScroller.valueChanged -= OnScrollChanged;
                scrollView.horizontalScroller.valueChanged -= OnScrollChanged;
            }
            viewport?.UnregisterCallback<GeometryChangedEvent>(OnLayoutChanged);
            scrollView = null;
            viewport = null;
        }

        private void OnScrollChanged(float value) => RequestBuild();

        private void OnLayoutChanged(GeometryChangedEvent evt)
        {
            ObserveScrollView();
            RequestBuild();
        }

        private void RequestBuild()
        {
            if (!running) return;
            needsBuild = true;
            if (ticker == null) ticker = schedule.Execute(Tick).Every(0);
            else if (!ticker.isActive) ticker.Resume();
        }

        private void Tick()
        {
            if (activeBuild != null)
            {
                if (!activeBuild.IsCompleted) return;
                if (activeBuild.IsFaulted)
                    Debug.LogWarning("[gitui] graph geometry build failed: " + activeBuild.Exception.GetBaseException().Message);
                else if (!needsBuild)
                    PublishGeometry(activeBuild.Result);
                activeBuild = null;
            }

            if (needsBuild)
            {
                needsBuild = false;
                BuildVisibleGeometry();
            }
            if (!needsBuild && activeBuild == null) ticker.Pause();
        }

        private void BuildVisibleGeometry()
        {
            var printer = table.PrinterForOverlay;
            var first = int.MaxValue;
            var last = -1;
            var anchor = Rect.zero;
            if (printer != null && viewport != null)
            {
                var visible = viewport.worldBound;
                list.Query<VisualElement>(GraphTable.MessageCellName).ForEach(cell =>
                {
                    if (!(cell.userData is int row) || row < 0 || row >= printer.Rows) return;
                    var bounds = cell.worldBound;
                    if (!visible.Overlaps(bounds) || bounds.height <= 0f) return;
                    if (row < first) { first = row; anchor = bounds; }
                    last = Math.Max(last, row);
                });
            }
            if (last < 0)
            {
                readyGeometry.Clear();
                MarkDirtyRepaint();
                return;
            }

            var rowHeight = GraphTable.RowHeight;
            var position = this.WorldToLocal(new Vector2(anchor.xMin, anchor.center.y));
            var originY = position.y - (first + 0.5f) * rowHeight;
            var firstRow = Math.Max(0, first - 1);
            var lastRow = Math.Min(printer.Rows, last + 2);
            var gutterLaneX = table.LaneXForOverlay;
            float LaneX(int lane) => position.x + gutterLaneX(lane);
            var laneColor = (Func<int, Color>)table.LaneColor;
            var selected = table.SelectedRow;
            var destination = writingGeometry;

            double Build()
            {
                var elapsed = Stopwatch.StartNew();
                GraphGeometry.Build(printer, LaneX, laneColor, rowHeight, originY, 0f, firstRow, lastRow, selected, destination);
                return elapsed.Elapsed.TotalMilliseconds;
            }

            if (UseAsyncGeometry) activeBuild = Task.Run(Build);
            else PublishGeometry(Build());
        }

        private void PublishGeometry(double buildMs)
        {
            LastBuildMs = buildMs;
            var previous = readyGeometry;
            readyGeometry = writingGeometry;
            writingGeometry = previous;
            MarkDirtyRepaint();
        }

        private void OnGenerate(MeshGenerationContext mgc)
        {
            var painter = mgc.painter2D;
            if (painter == null) return;

            var sw = Stopwatch.StartNew();

            var geo = readyGeometry;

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
                    case GraphDrawPlan.Op.CurveTo: painter.BezierCurveTo(c.Control1, c.Control2, c.P); break;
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
