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
        /// <summary>每泳道水平像素。**16 是 JetBrains 口径**（PaintParameters.WIDTH_NODE=16，
        /// 半径 4、行高 22 同比例缩放）。曾因"列太窄"加到 26，但那是折线造成的错觉
        /// （接缝处两行半格错位 1px）；折线修好后应回到 16，否则列过宽、
        /// 与 Rebased 观感不一致（作者 2026-10-16 GUI 验收指出）。</summary>
        public const float LaneWidth = 16f;
        public const float NodeRadius = 4f;
        /// <summary>图谱列右侧留白（JetBrains GRAPH_TEXT_GAP=2；含最右泳道箭头余量故略放）。</summary>
        public const int GraphColumnPaddingPx = 4;

        /// <summary>
        /// 图谱列泳道数上限（L4 / S3-7）。JetBrains 用 MAX_GRAPH_WIDTH=6，但那是配合
        /// 它的 collapsing 引擎（可见图泳道数天然有界）；我们没有 collapsing，
        /// 6 在真实的多分支仓里会把第 7 条以后的泳道画到列外被裁掉——作者 GUI 验收
        /// 在 80-commit fixture 上所见"边向右延伸后硬切断"。
        /// 故默认放宽到 12（16px/泳道 = 196px，仍属可接受），并配合 PaintRow 的
        /// 位置钳制作为安全网：无论上限多少，都不会画出列外。
        /// 每次读 EditorPrefs，用户可自行调（kf.gitui.graph.maxLanes）。
        /// </summary>
        public static int MaxGraphLanes => EditorPrefs.GetInt(PrefMaxGraphLanes, 12);

        /// <summary>EditorPrefs 开关键（列宽泳道上限；默认 12）。</summary>
        public const string PrefMaxGraphLanes = "kf.gitui.graph.maxLanes";

        /// <summary>实际用于布局的泳道上限（SetData 时按 MaxGraphLanes 定格）。
        /// PaintRow 用它钳制绘制位置，保证任何情况下都不画到列外。</summary>
        private int clampedLanes = 12;

        private RowPrinter printer;
        private List<GitLogEntry> log;
        private float[] rowOffsets;   // 每行消息缩进（= 本行节点右缘），SetData 算、bindCell 读
        private int selectedRow = -1;
        private int graphWidthPx;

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

        // S0-1 批3：构造器清空——GraphTable 不再自建 graphColumn/messageColumn
        // 子元素（旧渲染路径已删）。它现在只作数据/几何提供者，VisualElement
        // 基类保留（RowHeight 等常量与既有测试的用法不变）。
        public GraphTable()
        {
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
            //
            // 作者 2026-10-16 GUI 验收：LaneWidth 16（JetBrains 口径）、上限 12 泳道。
            // 超限的泳道**不撑列**，由 PaintRow 的位置钳制收进列内（见 clampedLanes）。
            clampedLanes = MaxGraphLanes < 1 ? 1 : MaxGraphLanes;
            if (maxWidth > clampedLanes) maxWidth = clampedLanes;
            graphWidthPx = (int)(LaneWidth * maxWidth) + GraphColumnPaddingPx;

            // 每行的消息缩进（= 本行节点右缘）：文字贴合节点用。提成字段是因为
            // PopulateMessageCell（bindCell 路径）要读它，而那是另一个方法。
            rowOffsets = new float[log.Count];
            for (var r = 0; r < printer.Rows; r++)
            {
                // 与列宽同一口径夹取：超上限的行其消息缩进也不得超过列宽
                var w = printer.RowWidth(r);
                if (w > clampedLanes) w = clampedLanes;
                rowOffsets[r] = w * LaneWidth + 2;
            }

            // 命中区的权威清空点在 PaintGraph 入口（每次重绘重建）。
            // 此处再清一次是为消除「SetData 之后、首次重绘之前」的时间窗：
            // 该窗口内若有代码读 arrowHits，不应看到上一批数据的残留。
            arrowHits.Clear();
            // S0-1 批3：旧渲染路径已整体移除（原 Clear/Add(graphColumn)/逐行物化
            // VisualElement + Label + PaintGraph 全表绘制）。GraphTable 现在只作
            // 数据/几何提供者：SetData 算 graphWidthPx / rowOffsets / 清命中区，
            // 行的创建与绘制由 MultiColumnListView 的 makeCell/bindCell 走
            // BuildGraphCell / BuildMessageCell 完成。
            // 契约 §3：旧路径彻底删除、不留回退开关（作者 2026-10-14 拍板）。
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

            // 文字贴合节点（作者 2026-10-16 GUI 验收要求，JetBrains per-cell graphWidth
            // 语义：cd4d494「图谱列紧凑化」的同格机制）。两列拆分后该机制一度失效
            // （rowOffsets 算了没人用），此处接回：消息文字按**本行节点右缘**缩进，
            // 于是文字紧贴各自节点，而非整列从图谱列右缘齐排。
            row.style.paddingLeft = RowOffsetPx(index);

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

        /// <summary>该行消息文字的缩进（px）= 本行节点右缘。越界/未 SetData 时 0。</summary>
        private float RowOffsetPx(int row)
        {
            if (rowOffsets == null || row < 0 || row >= rowOffsets.Length) return 0f;
            return rowOffsets[row];
        }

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
        /// 泳道号 → cell 内 x 坐标（行内相对）。**钳制到 [0, clampedLanes-1]**：
        /// 没有 collapsing 引擎时，泳道数可能超过列宽上限，若照原样计算就会画到
        /// 列外被 cell 裁掉——表现为"边向右延伸后硬切断"（作者 GUI 验收所见）。
        /// 钳制后超限泳道挤在最右一列，虽密集但不再是破线；
        /// 用户可提高 kf.gitui.graph.maxLanes 让它们展开。
        /// </summary>
        private float LaneX(int lanePos)
        {
            if (lanePos < 0) lanePos = 0;
            if (lanePos >= clampedLanes) lanePos = clampedLanes - 1;
            return LaneWidth * lanePos + LaneWidth / 2f;
        }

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
                var x1 = LaneX(fromNode == r ? printer.GetNodePosition(r) : e.FromPosition);
                var y1 = cy;
                if (e.Kind == RowPrinter.RenderKind.ArrowDown || e.Kind == RowPrinter.RenderKind.ArrowUp)
                {
                    painter.strokeColor = LaneColor(printer.LayoutIndex(e.UpNode));
                    // 箭头画在**线段中点**而非行中心：行中心正是节点圆的位置
                    // （半径 4），画在这里会被节点盖住——作者 GUI 验收所见
                    // "看不出折叠"的直接原因。JetBrains 同样是线段中点
                    // （paintLine 的 startArrow = ((x1+x2)/2, (y1+y2)/2)）。
                    // Arrow 边的 x2 用同一槽位（长边折叠后槽位不变），故中点 x = x1。
                    var arrowY = e.Kind == RowPrinter.RenderKind.ArrowDown
                        ? cy + RowHeight / 2f
                        : cy - RowHeight / 2f;
                    PaintArrow(painter, x1, arrowY, e.Kind == RowPrinter.RenderKind.ArrowDown);
                    continue;
                }
                var selected = (r == selectedRow || (e.IsDown ? e.DownNode == selectedRow : e.UpNode == selectedRow));
                painter.lineWidth = selected ? 1.0f : 0.4f;
                painter.strokeColor = LaneColor(printer.LayoutIndex(e.UpNode >= 0 ? e.UpNode : r));
                var x2 = LaneX(e.NodeTargetRow >= 0 ? printer.GetNodePosition(e.NodeTargetRow) : e.ToPosition);
                // 斜线过画半格：JetBrains SimpleGraphCellPainter.paintEdge 的
                // "paint non-vertical lines twice the size to make them dock with each other well"
                //   y2 = rowHeight + rowCenter   （Down）
                //   y2 = rowCenter - rowHeight   （Up）
                // 即斜线两端各探出半格，上下两行在接缝处**重叠**而非首尾相接——
                // 重叠不怕亚像素误差，视觉上必然连续；若只画到本行边界（旧做法），
                // 两行各画半格在接缝处差 1px 就出现折线（作者 GUI 验收所见锯齿）。
                // 竖线（x1 == x2）不探出：重叠会让竖线抖动，JetBrains 同样只画到边界。
                bool isVertical = Math.Abs(x1 - x2) < 0.001f;
                float y2;
                if (isVertical)
                    y2 = cy + (e.IsDown ? RowHeight / 2f : -RowHeight / 2f);
                else
                    y2 = cy + (e.IsDown ? RowHeight : -RowHeight);
                // 圆角线帽 + 抗锯齿：斜接处不出尖角（JetBrains 用 CAP_ROUND/JOIN_ROUND）
                painter.lineJoin = LineJoin.Round;
                painter.lineCap = LineCap.Round;
                painter.BeginPath();
                painter.MoveTo(new Vector2(x1, y1));
                painter.LineTo(new Vector2(x2, y2));
                painter.Stroke();
            }

            // 节点
            foreach (var n in printer.GetNodesInRow(r))
            {
                var x0 = LaneX(printer.GetNodePosition(r));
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
            RepaintAllCells();
        }

        /// <summary>清除 hover 高亮。</summary>
        public void ClearHover()
        {
            if (hoverRow < 0) return;
            hoverRow = -1;
            RepaintAllCells();
        }

        /// <summary>hover 背景色（比选中态更淡，选中优先）。</summary>
        public static readonly Color HoverBackground = new Color(0.35f, 0.42f, 0.52f, 0.30f);

        /// <summary>
        /// 通知宿主列表重绘可见行（S0-1 批3：旧路径的 graphColumn/messageColumn
        /// 已删，改由 GitWindow 注入的回调触发 MultiColumnListView.Rebuild()）。
        /// </summary>
        public Action RepaintRequested;

        private void RepaintAllCells() => RepaintRequested?.Invoke();

        public void Select(int row)
        {
            if (row < 0 || row >= (log?.Count ?? 0)) return;
            var previous = selectedRow;
            if (previous == row) return;
            selectedRow = row;

            // S0-1 后行由 MultiColumnListView 虚拟化创建（cell 在 bindCell 时读当前
            // selectedRow/hoverRow 上底色），故只请求列表重建可见行即可。
            // 旧实现遍历 rowElements 是 S0-1 前渲染路径，已随批3 删除。
            RepaintAllCells();
            RowSelected?.Invoke(row);
        }

        private Color LaneColor(int lane)
        {
            // 泳道 -> 色相（黄金角发散，任意 lane 数都区分）
            var hue = (lane * 0.61803398875f) % 1f;
            return UnityEngine.Color.HSVToRGB(hue, 0.72f, 0.88f);
        }

        /// <summary>
        /// 长边折叠处的箭头（JetBrains long-edge：中部不画，两端箭头指示方向）。
        /// 口径照 <c>SimpleGraphCellPainter.paintLine</c>：
        ///   · 大小 = ARROW_LENGTH * rowHeight（0.3 × 22 ≈ 6.6px），不是拍脑袋的 3.5/5
        ///   · 两笔短线从"箭头尖"张开，指向边的走向
        ///   · 线宽加粗到 1.2：折叠处长边只有这一个视觉标记，细了看不见
        ///     （作者 GUI 验收：折叠要"让人看得出是被折叠了"）
        /// 命中区由 RebuildArrowHits 生成（S0-3），点击可跳转对端提交（ArrowClicked）。
        /// </summary>
        private static void PaintArrow(Painter2D painter, float x, float y, bool down)
        {
            // 箭头尖在 (x, y)；两笔向斜上/斜下张开，长度 = 0.3 * RowHeight
            var len = ArrowLength;
            var half = len * 0.62f;   // 张开半宽（约 4px），视觉接近 JetBrains 的两笔角度
            painter.lineWidth = 1.2f;
            painter.BeginPath();
            if (down)
            {
                // 尖在下方：两笔从尖向左上/右上张开
                painter.MoveTo(new Vector2(x - half, y - len));
                painter.LineTo(new Vector2(x, y));
                painter.MoveTo(new Vector2(x + half, y - len));
                painter.LineTo(new Vector2(x, y));
            }
            else
            {
                // 尖在上方：两笔从尖向左下/右下张开
                painter.MoveTo(new Vector2(x - half, y + len));
                painter.LineTo(new Vector2(x, y));
                painter.MoveTo(new Vector2(x + half, y + len));
                painter.LineTo(new Vector2(x, y));
            }
            painter.Stroke();
        }

        /// <summary>箭头长度（JetBrains ARROW_LENGTH=0.3 × rowHeight）。</summary>
        private static float ArrowLength => 0.3f * RowHeight;

    }
}
