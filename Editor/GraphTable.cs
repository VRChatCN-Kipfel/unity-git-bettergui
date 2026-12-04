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
        /// <summary>
        /// 每行宽度 = maxIndex * LaneWidth + GraphTextGapPx，对应 JetBrains
        /// GraphCommitCellUtil.getGraphWidth 的 `maxIndex * WIDTH_NODE + GRAPH_TEXT_GAP`。
        /// 注意 upstream GRAPH_TEXT_GAP = **2**（PaintParameters.java:13），不是 4。
        /// </summary>
        public const int GraphTextGapPx = 2;

        /// <summary>
        /// 图谱列泳道数上限。**6 = JetBrains MAX_GRAPH_WIDTH**（GraphCommitCellUtil.kt:14）。
        ///
        /// 此前我把它放宽到 12，理由是没有 collapsing 引擎、6 会把宽行画到列外。
        /// 但那是**列宽模型错了**导致的症状：当时用"邻行落点直接取 max"，宽度虚胖/溢出。
        /// 现在按上游口径实现（边的邻行落点按**中点**计入 + recommendedWidth 下限），
        /// 6 足以容纳绝大多数行，列宽也不会失控——回到上游值。
        /// 超限的行由 LaneX 钳制进列内（安全网），用户仍可自行调大
        /// （kf.gitui.graph.maxLanes）。
        /// </summary>
        public static int MaxGraphLanes => EditorPrefs.GetInt(PrefMaxGraphLanes, 6);

        /// <summary>EditorPrefs 开关键（列宽泳道上限；默认 6 = JetBrains）。</summary>
        public const string PrefMaxGraphLanes = "kf.gitui.graph.maxLanes";

        /// <summary>实际用于布局的泳道上限（SetData 时按 MaxGraphLanes 定格）。
        /// PaintRow 用它钳制绘制位置，保证任何情况下都不画到列外。</summary>
        private int clampedLanes = 12;

        private RowPrinter printer;
        private List<GitLogEntry> log;
        private float[] rowOffsets;   // 每行图谱宽度（= 本行节点右缘 + 间距），SetData 算、bindCell 读
        private int selectedRow = -1;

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

        internal const string HistoryCellClass = "gitui-history-cell";
        internal const string MessageCellName = "message-cell";
        private const float GutterInset = 7f;
        private float historyGutterWidth = GutterInset + LaneWidth;

        public float RowGraphWidthPx(int row) => RowOffsetPx(row);

        // ---- 以下访问器仅供 GraphOverlay / GraphGeometry（浮层方案）使用 ----

        /// <summary>总行数（浮层用）。</summary>
        public int RowCountForOverlay => printer?.Rows ?? 0;

        /// <summary>该行节点槽位（浮层探针用；越界返回 -1）。</summary>
        public int NodeSlotForOverlay(int row)
        {
            if (printer == null || row < 0 || row >= printer.Rows) return -1;
            return printer.GetNodePosition(row);
        }

        /// <summary>行/边数据源（浮层几何构建用）。</summary>
        public RowPrinter PrinterForOverlay => printer;

        /// <summary>槽位 → x（含钳制；作为 GraphGeometry 的回调传入）。</summary>
        public Func<int, float> LaneXForOverlay
        {
            get
            {
                var lanes = clampedLanes;
                return position => GutterInset + LaneX(position, lanes);
            }
        }

        internal event Action OverlayGeometryChanged;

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

        /// <summary>
        /// 把某一行的长边箭头命中区加入。
        ///
        /// **必须与 GraphGeometry 的绘制位置逐项一致**（否则"看得见却点不中"）：
        /// 折叠箭头 = JetBrains TerminalEdgePrintElement，画成**竖直线段**，
        ///   x  = 边自己的泳道槽位（LaneX(e.FromPosition)，不是节点槽位）
        ///   y  = cy ± (rowH/2 - arrowGap)，arrowGap = NodeRadius/2 + 1
        /// 旧实现用节点槽位算 x、用行中心±半格算 y，两处都偏 → 点不中。
        /// </summary>
        private void AppendArrowHitsForRow(int r)
        {
            var cy = RowHeight * 0.5f;
            foreach (var e in printer.GetEdgesInRow(r))
            {
                if (e.Kind != RowPrinter.RenderKind.ArrowDown && e.Kind != RowPrinter.RenderKind.ArrowUp)
                    continue;
                var down = e.Kind == RowPrinter.RenderKind.ArrowDown;
                var arrowX = LaneX(e.FromPosition);              // 边自己的槽位
                var arrowGap = NodeRadius * 0.5f + 1f;
                var tipY = down ? cy + RowHeight * 0.5f - arrowGap : cy - RowHeight * 0.5f + arrowGap;
                var tgt = down ? e.DownNode : e.UpNode;
                // 命中区略放大（14px）容错：箭头本身只有 ~6.6px
                arrowHits.Add(new ArrowHit
                {
                    Area = new Rect(arrowX - 7f, tipY - 7f, 14f, 14f),
                    TargetRow = tgt,
                    Row = r,
                });
            }
        }

        /// <summary>浮层坐标 → 行号（越界返回 -1）。供 GraphOverlay 判断点击落在哪一行。</summary>
        public int OverlayRowAt(Vector2 localPos, float originY, float scrollOffset)
        => RowAtContentY(localPos.y - originY + scrollOffset);

        /// <summary>
        /// 内容坐标 y（相对内容顶部）→ 行号，越界返回 -1。
        /// 注意必须**先判负再取整**：C# 的 (int) 对负数截断向零，
        /// rel = -16 时 (int)(-16f / 22f) = 0 —— 会把表头区误判成第 0 行
        /// （点击表头就选中第一行，冒烟 40z7 实测抓到）。
        /// </summary>
        private int RowAtContentY(float rel)
        {
            var total = log?.Count ?? 0;
            if (total == 0 || rel < 0f) return -1;
            var row = (int)(rel / RowHeight);
            return row < total ? row : -1;
        }

        /// <summary>
        /// 浮层点击入口（GraphOverlay 调用）：把浮层局部坐标换算成「行号 + 行内 y」，
        /// 先判是否点中长边箭头（命中则跳转对端提交），否则选中该行。
        /// </summary>
        /// <param name="localPos">浮层局部坐标（y=0 为列表顶边，已含表头偏移）。</param>
        /// <param name="originY">可见区第一行中心在浮层坐标系中的 y。</param>
        /// <param name="scrollOffset">当前滚动位移。</param>
        public void HandleOverlayClick(Vector2 localPos, float originY, float scrollOffset)
        {
            var rel = localPos.y - originY + scrollOffset;   // 相对内容顶部的像素
            var row = RowAtContentY(rel);                    // 统一走带负值守卫的换算
            if (row < 0) return;

            // **用内容坐标（content y）做命中，而不是行内相对坐标**：
            // 长边箭头的尖正好落在行边界（cy ± rowH/2 = 0 或 RowHeight），
            // 用行内 [0,RowHeight) 划分会把边界上的箭头归给相邻行，导致
            // "箭头看得见却点不中"。这里把命中区统一换算到内容坐标，跨行也能命中。
            // 候选行：本行 + 上下各一行（箭头可能属于相邻行的边）。
            var candLo = Math.Max(0, row - 1);
            var candHi = Math.Min(RowCountForOverlay - 1, row + 1);
            for (var hr = candLo; hr <= candHi; hr++)
            {
                arrowHits.RemoveAll(h => h.Row == hr);
                AppendArrowHitsForRow(hr);
            }

            var contentPos = new Vector2(localPos.x, rel);
            var best = -1;
            var bestDist = float.MaxValue;
            for (var i = 0; i < arrowHits.Count; i++)
            {
                var h = arrowHits[i];
                // Area 存的是行内坐标；换算到内容坐标就是 + h.Row * RowHeight
                var area = new Rect(h.Area.x, h.Area.y + h.Row * RowHeight, h.Area.width, h.Area.height);
                if (!area.Contains(contentPos)) continue;
                var d = Math.Abs(area.center.y - contentPos.y);
                if (d < bestDist) { bestDist = d; best = h.TargetRow; }
            }
            if (best >= 0)
            {
                Select(best);
                ArrowClicked?.Invoke(best);
                return;
            }
            Select(row);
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



        public void SetData(List<GitLogEntry> commits, RowPrinter rowPrinter,
            Dictionary<string, List<GitSession.GitRefInfo>> refsByCommitMap = null)
        {
            log = commits;
            printer = rowPrinter;
            selectedRow = -1;
            hoverRow = -1;
            refsByCommit = refsByCommitMap; // S0-1：cell 构建（BuildMessageCell）也要读分组 refs

            // 每行图谱宽度 = "行内槽位"口径（JetBrains per-cell graphWidth：每行按需压缩，
            // 不存在的泳道不占宽；全局 lane 只用于排序/着色）。
            //
            // 同格方案（作者 2026-10-16 GUI 验收最终定案）下**没有"列宽"**了——
            // 图谱是 message cell 内的子元素，宽度按本行泳道数走、消息紧跟其后。
            // 这消除了旧独立列的两个顽疾：整列统一宽度与 per-row 缩进冲突、
            // 列裁剪把超宽行的边切掉（表现为"边延伸一半就断"）。
            clampedLanes = MaxGraphLanes < 1 ? 1 : MaxGraphLanes;

            rowOffsets = new float[log.Count];
            var widest = 1;
            for (var r = 0; r < printer.Rows; r++)
            {
                // 宽度 = 本行自身槽位跨度 * LaneWidth + GraphTextGap。
                // **不套 recommendedWidth 下限**：上游那个值是给"统一列宽"用的，
                // 我们的方案是 per-row 自适应，把下限套到每行会让窄行右侧空出大片
                // （实测单泳道行右边空 42px，作者 GUI 直接看出"间隔好宽"）。
                // 只有本行自身需要的宽度才算数——这正是 per-row 的意义。
                var w = printer.RowDrawWidth(r);
                if (w < 1) w = 1;
                if (w > clampedLanes) w = clampedLanes;
                rowOffsets[r] = w * LaneWidth + GraphTextGapPx;
                widest = Math.Max(widest, w);
            }
            historyGutterWidth = GutterInset + widest * LaneWidth + 6f;

            // 命中区的权威清空点在 PaintRow 入口（每次重绘重建）。
            // 此处再清一次是为消除「SetData 之后、首次重绘之前」的时间窗：
            // 该窗口内若有代码读 arrowHits，不应看到上一批数据的残留。
            arrowHits.Clear();
            // 数据/几何提供者：SetData 算 rowOffsets / 清命中区；行的创建与绘制由
            // MultiColumnListView 的 makeCell/bindCell 走 AttachInlineGraph /
            // BindMessageCell 完成（图谱与消息同格）。
            MarkDirtyRepaint();
            OverlayGeometryChanged?.Invoke();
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
                case GitSession.RefType.Head: chip.style.backgroundColor = (Color)new Color32(49, 94, 148, 255); break;
                case GitSession.RefType.Local: chip.style.backgroundColor = (Color)new Color32(38, 103, 85, 255); break;
                case GitSession.RefType.Remote: chip.style.backgroundColor = (Color)new Color32(77, 85, 100, 255); break;
                default: chip.style.backgroundColor = (Color)new Color32(124, 86, 44, 255); break;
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
        internal void BindHistoryCell(VisualElement cell, int row)
        {
            cell.AddToClassList(HistoryCellClass);
            if (row < 0 || row >= (log?.Count ?? 0))
            {
                cell.userData = null;
                cell.style.backgroundColor = Color.clear;
                return;
            }
            cell.userData = row;
            ApplyRowBackground(cell, row);
        }

        internal void ApplyRowBackground(VisualElement cell, int row)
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
        /// 消息 cell（浮层方案，作者 2026-10-16 定案）：**左侧留出图谱区**，正文与 chips 排在其右。
        /// 图谱本身在 GraphOverlay 浮层里画（cell 会裁剪自己的绘制内容，
        /// 跨行边在 cell 内画不出来——实测接缝断线）。
        /// 供测试构造独立样本。
        /// </summary>
        public VisualElement BuildMessageCell(int index)
        {
            var row = new VisualElement();
            BindMessageCell(row, index);
            return row;
        }

        /// <summary>
        /// bindCell 用：就地填充**已创建**的消息 cell。
        /// 浮层方案下 cell 内**不再有图谱元素**（图谱由 GraphOverlay 画），
        /// 只负责：左侧留出图谱宽度 + chips + 正文。
        /// </summary>
        public void BindMessageCell(VisualElement element, int index)
        {
            PopulateMessageCell(element, index);
            OverlayGeometryChanged?.Invoke();
        }

        private void PopulateMessageCell(VisualElement row, int index)
        {
            row.Clear();
            row.style.flexDirection = FlexDirection.Row;
            row.style.height = RowHeight;
            row.style.alignItems = Align.Center;
            BindHistoryCell(row, index);
            row.style.paddingLeft = historyGutterWidth;
            row.style.paddingRight = 6;
            row.style.overflow = Overflow.Hidden;
            if (index < 0 || index >= (log?.Count ?? 0)) return;
            var e = log[index];

            var brief = new VisualElement();
            brief.style.flexDirection = FlexDirection.Row;
            brief.style.alignItems = Align.Center;
            brief.style.flexGrow = 1;
            brief.style.minWidth = 0;
            var hash = new Label(e.ShortID) { name = "commit-short-id" };
            hash.style.width = 63;
            hash.style.flexShrink = 0;
            hash.style.fontSize = 11;
            hash.style.opacity = 0.78f;
            brief.Add(hash);

            var label = new Label(e.Summary) { name = "commit-summary" };
            label.style.fontSize = 12;
            label.style.flexGrow = 1f;
            label.style.minWidth = 0;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            label.tooltip = e.Summary + "\n" + string.Format(I18n.L(I18n.Keys.GraphTooltipFiles), e.Changes?.Count ?? 0);
            brief.Add(label);
            row.Add(brief);

            if (refsByCommit == null || !refsByCommit.TryGetValue(e.CommitID, out var refs)) return;
            var chips = new VisualElement { name = "commit-refs" };
            chips.style.flexDirection = FlexDirection.Row;
            chips.style.flexShrink = 0;
            chips.style.maxWidth = Length.Percent(34);
            chips.style.overflow = Overflow.Hidden;
            chips.style.marginLeft = 5;
            foreach (var group in RefGrouping.GroupForTable(refs))
                foreach (var reference in group.Refs)
                    chips.Add(MakeRefChip(reference));
            row.Add(chips);
        }

        /// <summary>
        /// <summary>
        /// makeCell 用：给消息 cell 挂**一次性**事件（点击选中 + 右键菜单）。
        /// 同理不可在 bindCell 反复挂——<c>GitContextMenu.Attach</c> 每次都
        /// <c>AddManipulator</c>，重复调用会让一次右键弹出多套相同菜单项。
        /// </summary>
        public void AttachMessageCellHooks(VisualElement cell)
        {
            cell.RegisterCallback<ClickEvent>(ev =>
            {
                var row = CellRow(cell);
                if (row < 0) return;
                // 左侧图谱区（cell 的 paddingLeft 范围内）先做箭头命中：
                // 浮层是 PickingMode.Ignore（它铺满可见区，一旦拾取就会吞掉
                // WheelEvent 导致滚轮失灵），所以图谱区的点击由本 cell 转发。
                var local = cell.WorldToLocal(ev.position);
                if (local.x < historyGutterWidth && HandleRowGraphClick(new Vector2(local.x - GutterInset, local.y), row))
                    return;
                Select(row);
            });
            GitContextMenu.Attach(cell, () =>
            {
                var row = CellRow(cell);
                Select(row);   // JetBrains 语义：右键弹出前先选中该行
                return ContextActionProvider?.Invoke(row) ?? NoActions;
            });
        }

        /// <summary>
        /// 图谱区点击（行内相对坐标）：命中长边箭头则跳转对端提交并返回 true，
        /// 否则返回 false（由调用方走普通选中）。
        ///
        /// **必须在内容坐标里判定**：箭头尖正好落在行边界（y = 0 或 RowHeight），
        /// 用行内 [0,RowHeight) 划分会把边界上的箭头归给相邻行，导致
        /// "箭头看得见却点不中"。故把本行坐标换算成内容坐标（+ row*RowHeight），
        /// 并在**本行 ±1** 范围内生成命中区，取最近的一个。
        /// </summary>
        private bool HandleRowGraphClick(Vector2 rowLocal, int row)
        {
            var contentPos = new Vector2(rowLocal.x, rowLocal.y + row * RowHeight);
            var total = printer?.Rows ?? 0;
            var lo = Math.Max(0, row - 1);
            var hi = Math.Min(total - 1, row + 1);
            for (var hr = lo; hr <= hi; hr++)
            {
                arrowHits.RemoveAll(h => h.Row == hr);
                AppendArrowHitsForRow(hr);
            }
            var best = -1;
            var bestDist = float.MaxValue;
            for (var i = 0; i < arrowHits.Count; i++)
            {
                var h = arrowHits[i];
                var area = new Rect(h.Area.x, h.Area.y + h.Row * RowHeight, h.Area.width, h.Area.height);
                if (!area.Contains(contentPos)) continue;
                var d = Math.Abs(area.center.y - contentPos.y);
                if (d < bestDist) { bestDist = d; best = h.TargetRow; }
            }
            if (best < 0) return false;
            Select(best);
            ArrowClicked?.Invoke(best);
            return true;
        }

        /// <summary>从 cell 的 userData 读行号（bindCell 每次更新它）。</summary>
        private static int CellRow(VisualElement cell) => cell.userData is int r ? r : -1;

        /// <summary>该行图谱宽度（px）= 本行节点右缘 + 文本间距。越界/未 SetData 时 0。</summary>
        private float RowOffsetPx(int row)
        {
            if (rowOffsets == null || row < 0 || row >= rowOffsets.Length) return 0f;
            return rowOffsets[row];
        }

        private Dictionary<string, List<GitSession.GitRefInfo>> refsByCommit;

        /// <summary>
        /// 泳道号 → 图谱区 x 坐标（行内相对）。**钳制到 [0, clampedLanes-1]**：
        /// 没有 collapsing 引擎时泳道数可能超过上限，超出时若不钳制会画到
        /// 图谱区之外被裁掉。钳制后超限泳道挤在最右一格。
        /// public：GraphGeometry 的 laneX 回调要用（纯几何构建器不持有 GraphTable）。
        /// </summary>
        public float LaneX(int lanePos) => LaneX(lanePos, clampedLanes);

        private static float LaneX(int lanePos, int lanes) => LaneWidth * Mathf.Clamp(lanePos, 0, lanes - 1) + LaneWidth / 2f;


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
            var previous = hoverRow;
            hoverRow = row;
            RepaintRows(previous, row);
        }

        /// <summary>清除 hover 高亮。</summary>
        public void ClearHover()
        {
            if (hoverRow < 0) return;
            var previous = hoverRow;
            hoverRow = -1;
            RepaintRows(previous, -1);
        }

        /// <summary>hover 背景色（比选中态更淡，选中优先）。</summary>
        public static readonly Color HoverBackground = new Color(0.35f, 0.42f, 0.52f, 0.30f);

        internal Action<int, int> RowColorsChanged;

        private void RepaintRows(int previous, int current) => RowColorsChanged?.Invoke(previous, current);

        public void Select(int row)
        {
            if (row < -1 || row >= (log?.Count ?? 0)) return;
            var previous = selectedRow;
            if (previous == row) return;
            selectedRow = row;

            RepaintRows(previous, row);
            OverlayGeometryChanged?.Invoke();
            if (row >= 0) RowSelected?.Invoke(row);
        }

        private static readonly Color[] LaneColors =
        {
            new Color32(96, 164, 244, 255), new Color32(81, 194, 160, 255),
            new Color32(230, 165, 86, 255), new Color32(185, 137, 229, 255),
            new Color32(224, 121, 151, 255), new Color32(134, 186, 88, 255),
        };

        public Color LaneColor(int lane) => LaneColors[Math.Max(0, lane) % LaneColors.Length];



    }
}
