using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.VersionControl.Git;

namespace KF.GitUI
{
    /// <summary>
    /// 图谱表格（JetBrains GraphCommitCellRenderer 同格理念）：图谱与提交消息在"同一行"。
    /// 布局：单列 ScrollView 内容 = 横向 [图谱列(自绘全表) | 消息列(逐行 Label)]，共用滚动 -> 甬道对应。
    /// 绘制：整表一次绘制（painter2D 无裁剪断裂问题），几何按 SimpleGraphCellPainter：
    ///   边：行中心 → 邻行中心（同泳道垂直线 / 跨泳道斜线）；节点：车道中心实心圆。
    /// </summary>
    public sealed class GraphTable : VisualElement
    {
        public const float RowHeight = 22f;
        public const float LaneWidth = 16f;
        public const float NodeRadius = 4f;

        /// <summary>图谱列泳道数上限（L4 / S3-7；JetBrains MAX_GRAPH_WIDTH=6）。
        /// 无上限时一条超宽行会把所有行的消息列推右；超限行长边交给 printer 的
        /// VeryLongEdgeSize/DecideLongEdge 处理，不靠无限撑列。
        /// 每次读 EditorPrefs（改动即时生效，与其它 kf.gitui.* 开关同形状）。</summary>
        public static int MaxGraphLanes => EditorPrefs.GetInt(PrefMaxGraphLanes, 6);

        /// <summary>EditorPrefs 开关键（列宽泳道上限；默认 6）。</summary>
        public const string PrefMaxGraphLanes = "kf.gitui.graph.maxLanes";

        private RowPrinter printer;
        private List<GitLogEntry> log;
        private int selectedRow = -1;
        private int graphWidthPx;
        private readonly VisualElement graphColumn;
        private readonly VisualElement messageColumn;
        private readonly List<Label> messageLabels = new List<Label>();
        private readonly List<VisualElement> rowElements = new List<VisualElement>();

        /// <summary>行选中回调（参数 = 行号）。</summary>
        public event System.Action<int> RowSelected;

        /// <summary>提交语境右键动作源（图谱行右键；null = 无菜单）。弹出时先选中该行（JetBrains 语义）。</summary>
        public System.Func<int, System.Collections.Generic.IEnumerable<IGitContextAction>> ContextActionProvider;

        private static readonly IGitContextAction[] NoActions = new IGitContextAction[0];

        /// <summary>长边箭头命中（可点击，JetBrains 语义：点击 = 跳转到边的对端提交）。</summary>
        public struct ArrowHit
        {
            public Rect Area;
            public int TargetRow;
            /// <summary>命中区所属行（cell 模式下 Area 为行内相对坐标，
            /// 命中之判定需结合行号；旧全表路径下 Row 仍记录原行）。</summary>
            public int Row;
        }

        private readonly List<ArrowHit> arrowHits = new List<ArrowHit>();

        /// <summary>箭头被点击（参数 = 对端提交行号）。</summary>
        public event System.Action<int> ArrowClicked;

        /// <summary>箭头命中判定（纯函数，冒烟可断言）：命中返回目标行；未命中 -1。</summary>
        public static int HitTestArrow(IReadOnlyList<ArrowHit> hits, Vector2 pos)
        {
            for (var i = hits.Count - 1; i >= 0; i--)
                if (hits[i].Area.Contains(pos)) return hits[i].TargetRow;
            return -1;
        }

        public int SelectedRow => selectedRow;

        /// <summary>图谱列固定宽度（S0-1 / 契约 (a)：= 全表 maxRowWidth）。
        /// makeItem 需要它来给 cell 容器定宽——Virtualization 前 SetData 已跑过，故有值。</summary>
        public float GraphColumnWidthPx => graphWidthPx;

        /// <summary>命中区当前条目数（public 供 Tests/GitSmokeTest 断言泄漏回归）。
        /// 该值应在每次重绘后与「本次绘制的箭头数」相等，不随重绘次数增长。</summary>
        public int ArrowHitCount => arrowHits.Count;

        /// <summary>
        /// 重建命中区（不依赖绘制上下文，可被冒烟测试直接调用）。
        /// 生产路径由 PaintGraph 在每次重绘开头调用；测试用它验证
        /// 「命中区随重绘重建、不累积」这一生命周期，而不必依赖渲染循环时序
        /// （batchmode 下 MarkDirtyRepaint 只入调度队列，不会同步执行 generateVisualContent）。
        /// public 供 Tests/GitSmokeTest 调用。
        /// </summary>
        public void RebuildArrowHits()
        {
            RebuildArrowHits(0, printer?.Rows ?? 0);
        }

        /// <summary>
        /// 按行区间重建命中区（S0-1 / 契约 §4 第 2 条：虚拟化后只生成可见行的命中区）。
        /// 全表重建仅保留给旧渲染路径与测试；cell 模式走 BuildGraphCell 内的
        /// EnsureArrowHits(row) 逐行按需生成。
        /// </summary>
        public void RebuildArrowHits(int fromRow, int toRow)
        {
            arrowHits.Clear();
            if (printer == null) return;
            var lo = Math.Max(0, fromRow);
            var hi = Math.Min(printer.Rows, toRow);
            for (var r = lo; r < hi; r++)
                AppendArrowHitsForRow(r);
        }

        /// <summary>把某一行的长边箭头命中区加入（坐标 = 行内相对，y 以行中心为 0）。</summary>
        private void AppendArrowHitsForRow(int r)
        {
            foreach (var e in printer.GetEdgesInRow(r))
            {
                if (e.Kind != RowPrinter.RenderKind.ArrowDown && e.Kind != RowPrinter.RenderKind.ArrowUp)
                    continue;
                var fromNode = e.IsDown ? e.UpNode : e.DownNode;
                var x1 = LaneWidth * (fromNode == r ? printer.GetNodePosition(r) : e.FromPosition) + LaneWidth / 2f;
                var y1 = RowHeight / 2f; // 行内相对坐标（cell 模式）
                var tgt = e.Kind == RowPrinter.RenderKind.ArrowDown ? e.DownNode : e.UpNode;
                arrowHits.Add(new ArrowHit { Area = new Rect(x1 - 7f, y1 - 7f, 14f, 14f), TargetRow = tgt, Row = r });
            }
        }

        /// <summary>
        /// 触发一次命中区重建（public 供 Tests/GitSmokeTest 断言命中区生命周期）。
        /// 生产路径不调用此方法：生产由 PaintGraph 开头调 RebuildArrowHits()。
        /// </summary>
        public void RepaintForTest() => RebuildArrowHits();

        public GraphTable()
        {
            style.flexDirection = FlexDirection.Row;
            graphColumn = new VisualElement();
            graphColumn.generateVisualContent += PaintGraph;
            // 图谱列 = 绝对定位覆盖层：不占布局宽度，行文本按"本行实际泳道"缩进（JetBrains per-cell graphWidth）
            graphColumn.style.position = Position.Absolute;
            graphColumn.style.left = 0f;
            graphColumn.style.top = 0f;
            graphColumn.RegisterCallback<ClickEvent>(OnGraphClicked);
            messageColumn = new VisualElement();
            messageColumn.style.flexGrow = 1f;
            messageColumn.style.flexDirection = FlexDirection.Column;
            Add(graphColumn);
            Add(messageColumn);
        }

        /// <summary>点击图谱列：先命中长边箭头（跳转对端提交），否则按行高选中该行。
        /// 旧渲染路径用（graphColumn 全表覆盖层）。</summary>
        private void OnGraphClicked(ClickEvent ev)
        {
            var pos = ev.localPosition;
            var arrowTarget = HitTestArrow(arrowHits, pos);
            if (arrowTarget >= 0)
            {
                Select(arrowTarget);
                ArrowClicked?.Invoke(arrowTarget);
                return;
            }
            var row = (int)(pos.y / RowHeight);
            if (row >= 0 && row < (log?.Count ?? 0)) Select(row);
        }

        /// <summary>
        /// cell 模式点击（S0-1）：该 cell 自己就是一行，坐标已是行内相对，
        /// 故先按行号生成本行命中区（虚拟化：只为可见行生成），再命中判定。
        /// </summary>
        private void OnGraphCellClicked(ClickEvent ev, int row)
        {
            if (row < 0 || row >= (log?.Count ?? 0)) return;
            // 只为这一行生成命中区（按需，不做全表）
            arrowHits.RemoveAll(h => h.Row == row);
            AppendArrowHitsForRow(row);
            var arrowTarget = HitTestArrow(arrowHits, ev.localPosition);
            if (arrowTarget >= 0)
            {
                Select(arrowTarget);
                ArrowClicked?.Invoke(arrowTarget);
                return;
            }
            Select(row);
        }

        public void SetData(List<GitLogEntry> commits, RowPrinter rowPrinter,
            Dictionary<string, List<GitSession.GitRefInfo>> refsByCommitMap = null)
        {
            log = commits;
            printer = rowPrinter;
            selectedRow = -1;
            refsByCommit = refsByCommitMap; // S0-1：cell 构建（BuildMessageCell）也要读分组 refs

            // 图谱列宽度/缩进 = "行内槽位"口径（JetBrains per-cell graphWidth：每行按需压缩，
            // 不存在的泳道不占宽；全局 lane 只用于排序/着色——即用户要求的"实时计算需要占据的泳道"）
            var maxWidth = 1;
            for (var r = 0; r < printer.Rows; r++)
                if (printer.RowWidth(r) > maxWidth) maxWidth = printer.RowWidth(r);
            // L4 / S3-7：列宽上限（JetBrains GraphCommitCellUtil.kt:14-33 的
            // min(MAX_GRAPH_WIDTH, recommendedWidth)）。没有上限时，一条有 14 个并行分支的
            // 宽行会把「所有行」的消息列推得极右——而绝大多数行只占 1-2 个泳道。
            // 超限的行靠 printer 的 VeryLongEdgeSize / DecideLongEdge 处理长边，不靠撑列。
            if (maxWidth > MaxGraphLanes) maxWidth = MaxGraphLanes;
            graphWidthPx = (int)(LaneWidth * maxWidth) + 8;

            var rowOffsets = new float[log.Count];
            for (var r = 0; r < printer.Rows; r++)
            {
                // 与列宽同一口径夹取：超上限的行其消息缩进也不得超过列宽
                var w = printer.RowWidth(r);
                if (w > MaxGraphLanes) w = MaxGraphLanes;
                rowOffsets[r] = w * LaneWidth + 2;
            }

            // 命中区的权威清空点在 PaintGraph 入口（每次重绘重建）。
            // 此处再清一次是为消除「SetData 之后、首次重绘之前」的时间窗：
            // 该窗口内若有代码读 arrowHits，不应看到上一批数据的残留。
            arrowHits.Clear();
            Clear();
            Add(graphColumn);
            Add(messageColumn);
            graphColumn.style.width = graphWidthPx;
            graphColumn.style.height = printer.Rows * RowHeight;
            messageColumn.Clear();
            messageLabels.Clear();
            rowElements.Clear();

            for (var r = 0; r < log.Count; r++)
            {
                // 行容器：refs 标签 + 消息（JetBrains GraphCommitCellRenderer 同格编排）
                var rowEl = new VisualElement();
                rowEl.style.flexDirection = FlexDirection.Row;
                rowEl.style.height = RowHeight;
                rowEl.style.alignItems = Align.Center;
                rowEl.style.paddingLeft = rowOffsets[r]; // 文本区从本行实际泳道尽头开始

                if (refsByCommitMap != null && refsByCommitMap.TryGetValue(log[r].CommitID, out var refs))
                {
                    // S3-1 / 矩阵 L14：按 Head→Tracked→Local→Remote→Tag 分组顺序绘制，
                    // 不再依赖 for-each-ref 的原始输出序（那会让 HEAD 埋在一堆分支里）
                    foreach (var g in RefGrouping.GroupForTable(refs))
                        foreach (var rf in g.Refs)
                            rowEl.Add(MakeRefChip(rf));
                }

                var label = new Label($"  {log[r].ShortID}  {log[r].Summary}");
                label.style.height = RowHeight;
                label.style.unityTextAlign = TextAnchor.MiddleLeft;
                label.style.fontSize = 12;
                label.style.flexGrow = 1f;
                label.tooltip = string.Format(I18n.L(I18n.Keys.GraphTooltipParents), string.Join(",", log[r].Parents))
                    + "\n" + string.Format(I18n.L(I18n.Keys.GraphTooltipFiles), log[r].Changes?.Count ?? 0);
                rowEl.Add(label);

                var row = r;
                rowEl.RegisterCallback<ClickEvent>(_ => Select(row));
                GitContextMenu.Attach(rowEl, () =>
                {
                    Select(row);
                    return ContextActionProvider?.Invoke(row) ?? NoActions;
                });
                messageLabels.Add(label);
                rowElements.Add(rowEl);
                messageColumn.Add(rowEl);
            }

            MarkDirtyRepaint();
        }

        /// <summary>refs 标签 chip 名称显示上限（S3-1 / L15）。超出即截断，
        /// 完整名称放 tooltip——长分支名曾把消息文本挤出可视区。</summary>
        private const int RefChipMaxChars = 20;

        /// <summary>refs 标签 chip（JetBrains VcsLogLabelPainter 语义简化版）：类型着色、圆角、白字。
        /// S3-1 / L15：名称截断 + tooltip 给全名（截断后用户仍能看到完整分支名）。</summary>
        private static Label MakeRefChip(GitSession.GitRefInfo rf)
        {
            var full = rf.DisplayName ?? string.Empty;
            var shown = RefGrouping.TruncateName(full, RefChipMaxChars);
            var chip = new Label(shown);
            chip.style.fontSize = 10;
            chip.style.color = new Color(1f, 1f, 1f);
            chip.style.paddingLeft = 5;
            chip.style.paddingRight = 5;
            chip.style.paddingTop = 1;
            chip.style.paddingBottom = 1;
            chip.style.marginRight = 4;
            chip.style.borderTopLeftRadius = 3;
            chip.style.borderTopRightRadius = 3;
            chip.style.borderBottomLeftRadius = 3;
            chip.style.borderBottomRightRadius = 3;
            chip.style.unityTextAlign = TextAnchor.MiddleLeft;
            chip.style.flexShrink = 0;
            chip.style.unityFontStyleAndWeight = rf.Type == GitSession.RefType.Head ? FontStyle.Bold : FontStyle.Normal;
            switch (rf.Type)
            {
                case GitSession.RefType.Head: chip.style.backgroundColor = new Color(0.25f, 0.5f, 0.85f); break;
                case GitSession.RefType.Local: chip.style.backgroundColor = new Color(0.2f, 0.55f, 0.42f); break;
                case GitSession.RefType.Remote: chip.style.backgroundColor = new Color(0.42f, 0.42f, 0.45f); break;
                default: chip.style.backgroundColor = new Color(0.72f, 0.55f, 0.18f); break; // Tag
            }
            // tooltip：被截断时给全名 + 类型说明（否则用户看不到完整分支名）；
            // 未截断时 tooltip 留空——避免每个 chip 都挂一个冗余提示
            chip.tooltip = shown == full ? string.Empty : full + "   [" + RefTypeLabel(rf.Type) + "]";
            return chip;
        }

        private static string RefTypeLabel(GitSession.RefType t)
        {
            switch (t)
            {
                case GitSession.RefType.Head: return I18n.L(I18n.Keys.RefTypeHead);
                case GitSession.RefType.Local: return I18n.L(I18n.Keys.RefTypeLocal);
                case GitSession.RefType.Remote: return I18n.L(I18n.Keys.RefTypeRemote);
                default: return I18n.L(I18n.Keys.RefTypeTag);
            }
        }

        /// <summary>
        /// 图谱列 cell（S0-1 / 契约 (a) 方案）：绘制该行的节点 + 在途边，用**行内相对坐标**。
        /// 原 PaintGraph 用全表绝对坐标（r * RowHeight）；cell 内每行都是独立元素，
        /// y 从 0 起算。边仍画到邻行中心（y = ±RowHeight/2），故在视觉上与邻行衔接。
        /// </summary>
        public VisualElement BuildGraphCell(int index)
        {
            var cell = new VisualElement();
            cell.name = "graph-cell";
            cell.style.height = RowHeight;
            cell.style.width = graphWidthPx;
            cell.style.position = Position.Relative;
            // 数据填充与几何绘制分离：generateVisualContent 在每次复用/重绘时跑，
            // 读的是当前 index（闭包），故必须确保 index 不会因复用而变化——
            // 调用方（bindItem）每次都会新建 cell，不跨行复用，故闭包安全。
            var rowIndex = index;
            // L6/L7 / S3-7：行级底色（选中 > hover）。MultiColumnListView 没有"行根"元素，
            // 两列各是一个 cell，故两处都上底色才能拼出整行效果。
            ApplyRowBackground(cell, rowIndex);
            cell.generateVisualContent += mgc => PaintRow(mgc, rowIndex);
            cell.RegisterCallback<ClickEvent>(ev => OnGraphCellClicked(ev, rowIndex));
            return cell;
        }

        /// <summary>
        /// L7 / S3-7 行型态底色决策（纯函数可断言；JetBrains VcsLogGraphTable.java:773-777
        /// + MergeCommitsHighlighter / CurrentBranchHighlighter 语义合并而来的三态）。
        /// 优先级：选中 > hover > merge 灰 > 当前分支底 > 无色。
        /// UNMATCHED 灰：JetBrains 是「搜索未命中」语义；本项目无日志内搜索（用 Go to hash
        /// 精确定位，不需要筛后置灰），故不实现该项——不塞一个永不触发的死态。
        /// </summary>
        public static Color RowTintBackground(bool isSelected, bool isHover,
            bool isMerge, bool isCurrentBranch)
        {
            if (isSelected) return new Color(0.25f, 0.45f, 0.75f, 0.55f);
            if (isHover) return HoverBackground;
            if (isMerge) return new Color(0.45f, 0.45f, 0.47f, 0.22f);
            if (isCurrentBranch) return new Color(0.30f, 0.40f, 0.30f, 0.20f);
            return Color.clear;
        }

        /// <summary>
        /// 给 cell 上行级底色（L6 hover / L7 行型态；选中态优先）。
        /// S0-1 前行由 rowElements 统一涂色，现在行是虚拟化的，故每个 cell 自己判。
        /// </summary>
        private void ApplyRowBackground(VisualElement cell, int row)
        {
            if (row < 0 || row >= (log?.Count ?? 0)) return;
            var e = log[row];
            var isMerge = e.parents != null && e.parents.Count > 1;
            // 当前分支底：JetBrains CurrentBranchHighlighter 也是按 "本行 refs 含 Head" 判
            // （拿 DisplayName 需要 branch 名，而 GraphTable 只消费 SetData 传入的
            // log/refs，不持有 session——故用 Head 类型这个等价的更强信号）
            var isCurrentBranch = refsByCommit != null
                && refsByCommit.TryGetValue(e.CommitID, out var refs)
                && System.Linq.Enumerable.Any(refs, r => r.Type == GitSession.RefType.Head);
            cell.style.backgroundColor = RowTintBackground(row == selectedRow, row == hoverRow,
                isMerge, isCurrentBranch);
        }

        /// <summary>
        /// 消息列 cell（S0-1）：refs 分组 chip + "ShortID Summary"。
        /// 与原 SetData 内的行构建逻辑同源，抽出来供 MultiColumnListView 的
        /// message Column 逐行调用。
        /// </summary>
        public VisualElement BuildMessageCell(int index)
        {
            var row = new VisualElement();
            PopulateMessageCell(row, index);
            return row;
        }

        /// <summary>
        /// bindCell 用：就地填充**已创建**的消息 cell。
        /// 与 <see cref="BuildMessageCell"/> 同源，差别只在复用既有元素——虚拟化下
        /// cell 会被跨行复用，"新建元素再拷子元素"的做法会丢掉 wrapper 的 flex 样式。
        /// </summary>
        public void BindMessageCell(VisualElement element, int index)
        {
            PopulateMessageCell(element, index);
        }

        private void PopulateMessageCell(VisualElement row, int index)
        {
            // 复用先清：清掉上一行的 chip/label。清的是子元素，挂在 row 自身的
            // 事件回调（点击/右键）不受影响——它们由 AttachMessageCellHooks 在
            // makeCell 阶段一次性挂好（反复挂会叠加 manipulator）。
            row.Clear();
            row.style.flexDirection = FlexDirection.Row;
            row.style.height = RowHeight;
            row.style.alignItems = Align.Center;
            ApplyRowBackground(row, index);
            if (index < 0 || index >= (log?.Count ?? 0)) return;
            var e = log[index];

            if (refsByCommit != null && refsByCommit.TryGetValue(e.CommitID, out var refs))
            {
                // S3-1 / L14：Head→Tracked→Local→Remote→Tag 分组顺序
                foreach (var g in RefGrouping.GroupForTable(refs))
                    foreach (var rf in g.Refs)
                        row.Add(MakeRefChip(rf));
            }

            var label = new Label($"  {e.ShortID}  {e.Summary}");
            label.style.height = RowHeight;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            label.style.fontSize = 12;
            label.style.flexGrow = 1f;
            label.tooltip = string.Format(I18n.L(I18n.Keys.GraphTooltipParents), string.Join(",", e.Parents))
                + "\n" + string.Format(I18n.L(I18n.Keys.GraphTooltipFiles), e.Changes?.Count ?? 0);
            row.Add(label);
        }

        /// <summary>
        /// makeCell 用：给图谱 cell 挂**一次性**绘制回调与点击，行号从 userData 读。
        /// 绘制回调必须在 makeCell 挂且只挂一次——cell 会跨行复用，若在 bindCell 里
        /// <c>+=</c> 会随滚动无限累积（既泄漏又每帧重复绘制）。
        /// </summary>
        public void AttachGraphCellHooks(VisualElement cell)
        {
            cell.generateVisualContent += mgc => PaintRow(mgc, CellRow(cell));
            cell.RegisterCallback<ClickEvent>(ev => OnGraphCellClicked(ev, CellRow(cell)));
        }

        /// <summary>
        /// makeCell 用：给消息 cell 挂**一次性**事件（点击选中 + 右键菜单）。
        /// 同理不可在 bindCell 反复挂——<c>GitContextMenu.Attach</c> 每次都
        /// <c>AddManipulator</c>，重复调用会让一次右键弹出多套相同菜单项。
        /// </summary>
        public void AttachMessageCellHooks(VisualElement cell)
        {
            cell.RegisterCallback<ClickEvent>(_ => Select(CellRow(cell)));
            GitContextMenu.Attach(cell, () =>
            {
                var row = CellRow(cell);
                Select(row);   // JetBrains 语义：右键弹出前先选中该行
                return ContextActionProvider?.Invoke(row) ?? NoActions;
            });
        }

        /// <summary>从 cell 的 userData 读行号（bindCell 每次更新它）。</summary>
        private static int CellRow(VisualElement cell) => cell.userData is int r ? r : -1;

        /// <summary>
        /// bindCell 用：就地配置**已创建**的图谱 cell。
        /// 之所以不能像初版那样"把 <see cref="BuildGraphCell"/> 的返回值拷子元素进来"：
        /// 那个返回元素自身**没有任何子元素**——它靠自己的 generateVisualContent 自绘，
        /// 拷子元素等于把绘制回调一并丢弃，结果是图谱列整列空白
        /// （本次视觉验收发现的根因）。
        /// </summary>
        public void BindGraphCell(VisualElement element, int index)
        {
            element.userData = index;
            element.style.width = graphWidthPx;
            element.style.height = RowHeight;
            ApplyRowBackground(element, index);
            element.MarkDirtyRepaint();
        }

        private Dictionary<string, List<GitSession.GitRefInfo>> refsByCommit;

        /// <summary>
        /// 单行图谱绘制（S0-1）：行内相对坐标，只画该行的节点 + 在途边。
        /// 与 PaintGraph 的区别仅在坐标系（y=0 为行中心），几何/配色/箭头逻辑完全一致。
        /// </summary>
        private void PaintRow(MeshGenerationContext mgc, int r)
        {
            var painter = mgc.painter2D;
            if (painter == null || printer == null || r < 0 || r >= printer.Rows) return;

            var cy = RowHeight / 2f; // 行中心（相对坐标）

            // 边（先画，节点压上）
            foreach (var e in printer.GetEdgesInRow(r))
            {
                var fromNode = e.IsDown ? e.UpNode : e.DownNode;
                var x1 = LaneWidth * (fromNode == r ? printer.GetNodePosition(r) : e.FromPosition) + LaneWidth / 2f;
                var y1 = cy;
                if (e.Kind == RowPrinter.RenderKind.ArrowDown || e.Kind == RowPrinter.RenderKind.ArrowUp)
                {
                    painter.strokeColor = LaneColor(printer.LayoutIndex(e.UpNode));
                    PaintArrow(painter, x1, y1, e.Kind == RowPrinter.RenderKind.ArrowDown);
                    continue;
                }
                var selected = (r == selectedRow || (e.IsDown ? e.DownNode == selectedRow : e.UpNode == selectedRow));
                painter.lineWidth = selected ? 1.0f : 0.4f;
                painter.strokeColor = LaneColor(printer.LayoutIndex(e.UpNode >= 0 ? e.UpNode : r));
                var x2 = LaneWidth * (e.NodeTargetRow >= 0 ? printer.GetNodePosition(e.NodeTargetRow) : e.ToPosition) + LaneWidth / 2f;
                var y2 = cy + (e.IsDown ? RowHeight / 2f : -RowHeight / 2f); // 邻行中心
                painter.BeginPath();
                painter.MoveTo(new Vector2(x1, y1));
                painter.LineTo(new Vector2(x2, y2));
                painter.Stroke();
            }

            // 节点
            foreach (var n in printer.GetNodesInRow(r))
            {
                var x0 = LaneWidth * printer.GetNodePosition(r) + LaneWidth / 2f;
                var y0 = cy;
                var color = LaneColor(printer.LayoutIndex(r));
                if (r == selectedRow)
                {
                    // 选中：同色圆环套在点外（无黑边）
                    painter.lineWidth = 1.4f;
                    painter.strokeColor = color;
                    painter.BeginPath();
                    painter.Arc(new Vector2(x0, y0), NodeRadius + 2.5f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Stroke();
                }
                painter.fillColor = color;
                painter.BeginPath();
                painter.Arc(new Vector2(x0, y0), NodeRadius, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                painter.Fill();

                if (n.IsHead)
                {
                    painter.fillColor = Color.white;
                    painter.BeginPath();
                    painter.Arc(new Vector2(x0, y0), 1.8f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Fill();
                }
            }
        }

        /// <summary>hover 行（L6 / S3-7；-1 = 无）。S0-1 后行由 MultiColumnListView
        /// 虚拟化创建，故此处仅记录状态，实际背景色由 BuildGraphCell 应用。</summary>
        private int hoverRow = -1;

        /// <summary>当前 hover 行（-1 = 无）。</summary>
        public int HoverRow => hoverRow;

        /// <summary>设置 hover 行（行变化才触发重绘）。</summary>
        public void SetHoverRow(int row)
        {
            if (row < 0 || row >= (log?.Count ?? 0)) { ClearHover(); return; }
            if (hoverRow == row) return;
            hoverRow = row;
            graphColumn?.MarkDirtyRepaint();
        }

        /// <summary>清除 hover 高亮。</summary>
        public void ClearHover()
        {
            if (hoverRow < 0) return;
            hoverRow = -1;
            graphColumn?.MarkDirtyRepaint();
        }

        /// <summary>hover 背景色（比选中态更淡，选中优先）。</summary>
        public static readonly Color HoverBackground = new Color(0.35f, 0.42f, 0.52f, 0.30f);

        public void Select(int row)
        {
            if (row < 0 || row >= (log?.Count ?? 0)) return;
            var previous = selectedRow;
            if (previous == row) return;
            selectedRow = row;

            // S0-1 后行由 MultiColumnListView 虚拟化创建（cell 在 bindCell 时新建，
            // 并通过 ApplyRowBackground 读当前 selectedRow/hoverRow 上底色），
            // 故这里只需重绘两列；旧实现遍历 rowElements 是 S0-1 前渲染路径，已失效。
            graphColumn?.MarkDirtyRepaint();
            messageColumn?.MarkDirtyRepaint();
            RowSelected?.Invoke(row);
        }

        private Color LaneColor(int lane)
        {
            // 泳道 -> 色相（黄金角发散，任意 lane 数都区分）
            var hue = (lane * 0.61803398875f) % 1f;
            return UnityEngine.Color.HSVToRGB(hue, 0.72f, 0.88f);
        }

        /// <summary>长边端点箭头（两笔短线指向，指示边的走向）。</summary>
        private static void PaintArrow(Painter2D painter, float x, float y, bool down)
        {
            painter.lineWidth = 1.0f;
            if (down)
            {
                painter.BeginPath();
                painter.MoveTo(new Vector2(x - 3.5f, y));
                painter.LineTo(new Vector2(x, y + 5f));
                painter.MoveTo(new Vector2(x + 3.5f, y));
                painter.LineTo(new Vector2(x, y + 5f));
            }
            else
            {
                painter.BeginPath();
                painter.MoveTo(new Vector2(x - 3.5f, y));
                painter.LineTo(new Vector2(x, y - 5f));
                painter.MoveTo(new Vector2(x + 3.5f, y));
                painter.LineTo(new Vector2(x, y - 5f));
            }
            painter.Stroke();
        }

        private void PaintGraph(MeshGenerationContext mgc)
        {
            var painter = mgc.painter2D;
            if (painter == null || printer == null) return;

            // 0) 命中区随每次重绘整体重建。
            //    根因：命中区原在 PaintGraph 内联 Add，而 Clear 只在 SetData 调一次；
            //    重绘（MarkDirtyRepaint / 样式失效 / 滚动）每次都会走到这里，
            //    导致命中区无限累积 → 内存单调增长 + HitTestArrow 遍历退化。
            //    命中区是「本次绘制几何」的派生状态，不属于跨重绘的持久状态，
            //    故正确生命周期 = 每次重绘清空后按可见内容重建。
            RebuildArrowHits();

            // 1) 选中行背景（贯通图谱列，与右侧消息蓝条连成一条）
            if (selectedRow >= 0)
            {
                var sy = selectedRow * RowHeight;
                painter.fillColor = new Color(0.23f, 0.42f, 0.72f, 0.35f);
                painter.BeginPath();
                painter.MoveTo(new Vector2(0f, sy));
                painter.LineTo(new Vector2(graphWidthPx, sy));
                painter.LineTo(new Vector2(graphWidthPx, sy + RowHeight));
                painter.LineTo(new Vector2(0f, sy + RowHeight));
                painter.ClosePath();
                painter.Fill();
            }

            // 1) 边（先画，节点压上）。统一"行内槽位"列口径：节点行起点=节点带内槽位、在途边=行内槽位
            for (var r = 0; r < printer.Rows; r++)
            {
                foreach (var e in printer.GetEdgesInRow(r))
                {
                    var fromNode = e.IsDown ? e.UpNode : e.DownNode;
                    var x1 = LaneWidth * (fromNode == r ? printer.GetNodePosition(r) : e.FromPosition) + LaneWidth / 2f;
                    var y1 = r * RowHeight + RowHeight / 2f;
                    if (e.Kind == RowPrinter.RenderKind.ArrowDown || e.Kind == RowPrinter.RenderKind.ArrowUp)
                    {
                        // 长边端点箭头（JetBrains long-edge：中部不画，两端箭头指示方向；同色=所属泳道色）
                        // 命中区已由方法开头的 RebuildArrowHits() 统一生成，此处只负责绘制。
                        painter.strokeColor = LaneColor(printer.LayoutIndex(e.UpNode));
                        PaintArrow(painter, x1, y1, e.Kind == RowPrinter.RenderKind.ArrowDown);
                        continue;
                    }
                    var selected = (r == selectedRow || (e.IsDown ? e.DownNode == selectedRow : e.UpNode == selectedRow));
                    painter.lineWidth = selected ? 1.0f : 0.4f;
                    painter.strokeColor = LaneColor(printer.LayoutIndex(e.UpNode >= 0 ? e.UpNode : r));
                    // 落点：命中端节点 -> 该节点在邻行的带内槽位（跨泳道即出现拐角）；否则按邻行槽位
                    var x2 = LaneWidth * (e.NodeTargetRow >= 0 ? printer.GetNodePosition(e.NodeTargetRow) : e.ToPosition) + LaneWidth / 2f;
                    var y2 = (e.IsDown ? (r + 1) : (r - 1)) * RowHeight + RowHeight / 2f;
                    if (y2 < -RowHeight || y2 > printer.Rows * RowHeight + RowHeight) continue;

                    painter.BeginPath();
                    painter.MoveTo(new Vector2(x1, y1));
                    painter.LineTo(new Vector2(x2, y2));
                    painter.Stroke();
                }
            }

            // 2) 节点
            for (var r = 0; r < printer.Rows; r++)
            {
                foreach (var n in printer.GetNodesInRow(r))
                {
                    var x0 = LaneWidth * printer.GetNodePosition(r) + LaneWidth / 2f; // 节点画在行内槽位（压缩列口径）
                    var y0 = r * RowHeight + RowHeight / 2f;
                    var color = LaneColor(printer.LayoutIndex(r));
                    if (r == selectedRow)
                    {
                        // 选中：节点本体不动，用同色圆环套在点外（无黑边，JetBrains 观感）
                        painter.lineWidth = 1.4f;
                        painter.strokeColor = color;
                        painter.BeginPath();
                        painter.Arc(new Vector2(x0, y0), NodeRadius + 2.5f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                        painter.Stroke();
                    }
                    painter.fillColor = color;
                    painter.BeginPath();
                    painter.Arc(new Vector2(x0, y0), NodeRadius, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                    painter.Fill();

                    // head：加白色内点（OUTLINE_AND_FILL 语义)
                    if (n.IsHead)
                    {
                        painter.fillColor = Color.white;
                        painter.BeginPath();
                        painter.Arc(new Vector2(x0, y0), 1.8f, Angle.Degrees(0f), Angle.Degrees(360f), ArcDirection.Clockwise);
                        painter.Fill();
                    }
                }
            }
        }
    }
}