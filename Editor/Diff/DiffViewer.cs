using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    /// <summary>
    /// 内容级 Diff 查看器（M3 核心 UI，D2 决策：unified 单栏）。
    /// 输入：行模型列表（DiffRows.Build 产物）+ 窗口标题。纯统一视图：
    ///   · 文件头/hunk 头 = 灰底粗体；上下文 = 等宽正常；Old = 浅红底；New = 浅绿底
    ///   · 行级背景之上叠加词级 rich text 高亮（DiffRichText 已注入标签）
    ///   · gutter 显示行号（旧/新）
    ///   · 折叠长文件：DiffRows 构建时已把超限内容折叠
    /// M3 hunk 操作：worktreeMode（HEAD vs 工作区）下 Old/New 行右键 =
    /// Stage / Revert 该 hunk（GitApplyTask；patch 切片经 GitPatchBuilder）。
    /// 打开入口：由调用方先算好数据（后台线程）——窗口只做同步渲染。
    /// </summary>
    public sealed class DiffViewer : EditorWindow
    {
        private List<DiffRow> rows = new List<DiffRow>();
        private string windowTitle = string.Empty;
        private ScrollView scrollView;
        private GitSession session;
        private string diffOutput;
        /// <summary>hunk 操作用的 diff（--unified=0：相邻改动各自成 hunk，切片定位更稳）。
        /// 与 diffOutput（显示用，带上下文）分离：S1-2。为空时回退用 diffOutput。</summary>
        private string hunkDiffOutput;
        /// <summary>行级勾选/ApplyLines 用的 diff（带上下文；Stage=索引 vs 工作区，
        /// Unstage=--cached）。与 hunk 级操作的 U0 通道刻意分离：行级 patch 需要
        /// ' ' 上下文行才能被 git apply 定位（U0 无上下文 → apply 必失败）。</summary>
        private string lineDiffOutput;
        private bool worktreeMode;
        private bool stagedView;
        internal string currentFilePath; // S2-5：reloader 靠它定位要关闭的旧窗口
        private Action onWorktreeMutated; // 工作区被 hunk 操作改动后的回调（主窗口刷新删除树等）

        /// <summary>纯查看（两 ref 比较 / 提交详情）：无 hunk 操作。</summary>
        public static void Open(string title, List<DiffRow> rows)
        {
            Open(null, title, null, rows, false);
        }

        /// <summary>工作区视图（HEAD vs 工作区）：支持 hunk 级 Stage/Revert。</summary>
        public static void Open(GitSession session, string title, string diffOutput,
            List<DiffRow> rows, bool worktreeMode)
        {
            Open(session, title, diffOutput, rows, worktreeMode, null);
        }

        /// <summary>
        /// 已暂存视图（HEAD vs 索引，--cached）：支持 hunk 级 Unstage / Revert（S1-1）。
        /// 与工作区视图共用同一套 DiffRow 模型与 hunk 菜单，仅动作集不同。
        /// </summary>
        public static void OpenStaged(GitSession session, string title, string diffOutput,
            List<DiffRow> rows, Action onStagedMutated = null)
        {
            Open(session, title, diffOutput, rows, true, onStagedMutated, true, null, null);
        }

        /// <summary>工作区视图 + 操作成功回调（hunk stage/revert 后主窗口同步刷新工作区树）。</summary>
        public static void Open(GitSession session, string title, string diffOutput,
            List<DiffRow> rows, bool worktreeMode, Action onWorktreeMutated)
        {
            Open(session, title, diffOutput, rows, worktreeMode, onWorktreeMutated, false, null, null);
        }

        /// <summary>
        /// 工作区视图 + 忽略空白重取回调（S2-5：策略变更后由调用方用新 mode 重新采集 diff）。
        /// </summary>
        public static void Open(GitSession session, string title, string diffOutput,
            List<DiffRow> rows, bool worktreeMode, Action onWorktreeMutated,
            System.Action<GitDiffTask.WhitespaceMode> whitespaceReloader)
        {
            Open(session, title, diffOutput, rows, worktreeMode, onWorktreeMutated, false, null, whitespaceReloader);
        }

        /// <summary>内部完整入口：附加 staged 视图语义与单文件路径（供 hunk Unstage 定位文件）。</summary>
        private static void Open(GitSession session, string title, string diffOutput,
            List<DiffRow> rows, bool worktreeMode, Action onWorktreeMutated,
            bool stagedView, string filePath,
            System.Action<GitDiffTask.WhitespaceMode> whitespaceReloader)
        {
            // 每次 CreateInstance 新窗口：避免同 title 复用旧实例导致数据/状态残留（M3 人工测试：二次双击空白）
            var w = CreateInstance<DiffViewer>();
            // titleContent：窗口标题栏（CreateInstance 默认是类名，必须显式设；GetWindow 时代靠 GetWindow(title) 自动带）
            w.titleContent = new GUIContent(title);
            w.windowTitle = title;
            w.rows = rows ?? new List<DiffRow>();
            w.session = session;
            w.diffOutput = diffOutput;
            w.worktreeMode = worktreeMode;
            w.onWorktreeMutated = onWorktreeMutated;
            w.stagedView = stagedView;
            w.currentFilePath = filePath;
            w.whitespaceReloader = whitespaceReloader;
            // S4-3 / D3：采集三栏数据（HEAD vs 索引：stagedRows；索引 vs 工作区：localRows）。
            // 仅单文件场景：全量 diff 的三栏成本高（两次 git 进程 + 全文件行对齐），
            // 而 JetBrains 的三栏也是按文件打开的
            if (!string.IsNullOrEmpty(filePath) && session != null)
                w.CollectThreeWayData();
            // S1-2：hunk 操作用 U0 diff 单独采集。不改成 diffOutput 本身——
            // 显示需要上下文行（可读性 + HunkHasContext 靠 ' ' 前缀行判定），
            // 而 U0 无上下文。故双路：显示 U3、操作 U0。
            if (!string.IsNullOrEmpty(filePath) && session != null)
                w.CollectHunkDiff();
            // S4-1 / D13：行级勾选用带上下文 diff 单独采集（Unstage 的基准是 --cached，
            // 与 hunk 级操作同源；Stage/Revert 的基准是索引 vs 工作区）。
            if (!string.IsNullOrEmpty(filePath) && session != null)
                w.CollectLineDiff();
            w.Show();
            // 双保险：Show 触发 OnEnable（会 RebuildRows）；这里再显式重建一次——
            // 若 OnEnable 恰在赋值前触发（Unity 窗口创建时序不定，M3 实测"所有 diff 空"场景），保证 rows 已在。
            w.RebuildRows();
        }

        /// <summary>
        /// S1-2：后台采集 hunk 专用 diff（--unified=0）。
        /// 采集失败不阻断窗口——回退用 diffOutput（带上下文），hunk 操作仍可用。
        /// </summary>
        private void CollectHunkDiff()
        {
            var sessionCopy = session;
            var pathCopy = currentFilePath;
            var stagedCopy = stagedView;
            var me = this;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var u0 = stagedCopy
                        ? sessionCopy.RunCachedDiffForPathUnified0(pathCopy)
                        : sessionCopy.RunWorktreeDiffForPathUnified0(pathCopy);
                    ctx?.Post(_ => me.hunkDiffOutput = u0, null);
                }
                catch
                {
                    // 采集失败保持 null，HunkDiff 会回退到 diffOutput
                }
            });
        }

        /// <summary>
        /// S4-1 / D13：后台采集行级勾选用的**带上下文** diff（基准与 hunk 级操作一致：
        /// staged 视图取 --cached，工作区视图取索引 vs 工作区）。
        /// 不能复用 <see cref="hunkDiffOutput"/>：那是 U0，无 ' ' 上下文行，
        /// 行级 patch 会因无法定位而被 git apply 拒绝。
        /// </summary>
        private void CollectLineDiff()
        {
            var sessionCopy = session;
            var pathCopy = currentFilePath;
            var stagedCopy = stagedView;
            var me = this;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var lineDiff = stagedCopy
                        ? sessionCopy.RunCachedDiffForPath(pathCopy)
                        : sessionCopy.RunUnstagedDiffForPath(pathCopy);
                    ctx?.Post(_ => me.lineDiffOutput = lineDiff, null);
                }
                catch
                {
                    // 采集失败保持 null，LineDiff 会回退用 diffOutput
                }
            });
        }

        /// <summary>
        /// S4-3 / D3：采集三栏两个 diff 并合成 <see cref="threeWayRows"/>。
        /// 后台线程跑 git（同 CollectHunkDiff 的模式），失败留 null（三栏按钮不出现）。
        /// </summary>
        private void CollectThreeWayData()
        {
            var sessionCopy = session;
            var pathCopy = currentFilePath;
            var me = this;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var stagedDiff = sessionCopy.RunCachedDiffForPathUnified0(pathCopy); // HEAD vs 索引
                    var localDiff = sessionCopy.RunUnstagedDiffForPath(pathCopy);        // 索引 vs 工作区
                    var sRows = ParseRows(stagedDiff);
                    var lRows = ParseRows(localDiff);
                    var tw = ThreeWayRows.Build(sRows, lRows);
                    ctx?.Post(_ =>
                    {
                        // 数据回填后才建界面（Open 早于 OnEnable 调用本方法）：
                        // 此时 rootVisualElement 可能还没建，故只在已初始化后重建。
                        // 未初始化时 OnEnable 会读到已就绪的 threeWayRows，无需重建。
                        me.threeWayRows = tw.Count > 0 ? tw : null;
                        if (me.rootVisualElement.childCount > 0) me.RebuildRows();
                    }, null);
                }
                catch
                {
                    // 采集失败保持 null（三栏按钮不出现，退回 Unified/并排）
                }
            });
        }

        private static List<DiffRow> ParseRows(string diff)
        {
            if (string.IsNullOrEmpty(diff)) return null;
            var files = UnifiedDiffParser.Parse(diff);
            if (files == null || files.Count == 0) return null;
            return DiffRows.Build(new List<DiffFile> { files[0] });
        }

        /// <summary>hunk 操作用的 diff：优先 U0（无上下文、改动独立成 hunk），未采集到时回退显示用 diff。</summary>
        private string HunkDiff => string.IsNullOrEmpty(hunkDiffOutput) ? diffOutput : hunkDiffOutput;

        /// <summary>
        /// 行级勾选/ApplyLines 用的 diff（带上下文）。
        /// 采集失败时回退用显示用 diffOutput（同样是带上下文的，可兜底）——
        /// 关键是**勾选与切片必须读同一份文本**，否则 index 与切片基准错配。
        /// </summary>
        private string LineDiff => string.IsNullOrEmpty(lineDiffOutput) ? diffOutput : lineDiffOutput;

        private void OnEnable()
        {
            rootVisualElement.Clear();

            var titleLabel = new Label(windowTitle);
            titleLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            titleLabel.style.paddingTop = 4;
            titleLabel.style.paddingLeft = 6;
            rootVisualElement.Add(titleLabel);

            // S2-6：视图切换（Unified / Side-by-side）。EditorPrefs 持久化
            var viewBar = new VisualElement();
            viewBar.style.flexDirection = FlexDirection.Row;
            viewBar.style.paddingLeft = 6;
            viewBar.style.paddingBottom = 2;
            var unifiedBtn = new Button(() => ViewMode = DiffViewMode.Unified) { text = I18n.L(I18n.Keys.DiffViewUnified) };
            var sbsBtn = new Button(() => ViewMode = DiffViewMode.SideBySide) { text = I18n.L(I18n.Keys.DiffViewSideBySide) };
            unifiedBtn.style.marginRight = 4;
            sbsBtn.style.marginRight = 4;
            viewBar.Add(unifiedBtn);
            viewBar.Add(sbsBtn);
            // S4-3 / D3：三栏按钮仅在三侧 diff 都备齐时出现（否则给出空视图反而误导）
            if (threeWayRows != null && threeWayRows.Count > 0)
            {
                var twBtn = new Button(() => ViewMode = DiffViewMode.ThreeWay) { text = I18n.L(I18n.Keys.DiffViewThreeWay) };
                twBtn.style.marginRight = 4;
                twBtn.name = "btn-threeway";
                twBtn.tooltip = I18n.L(I18n.Keys.DiffViewThreeWay);
                viewBar.Add(twBtn);
            }

            // S2-5：忽略空白策略（EditorPrefs 持久化）。仅在有 diff 可重取时才有意义
            if (whitespaceReloader != null && rows != null && rows.Count > 0)
            {
                var wsLabel = new Label(I18n.L(I18n.Keys.DiffWhitespace));
                wsLabel.style.marginLeft = 8;
                wsLabel.style.marginRight = 2;
                viewBar.Add(wsLabel);
                var wsBtn = new Button(ShowWhitespaceMenu) { text = WhitespaceLabel(CurrentWhitespace) };
                wsBtn.name = "btn-whitespace";
                wsBtn.tooltip = I18n.L(I18n.Keys.DiffWhitespace);
                viewBar.Add(wsBtn);
            }
            rootVisualElement.Add(viewBar);

            // S4-1 / D13：行级 selective staging 操作栏（有勾选才出现）
            lineOpsBar = new VisualElement();
            lineOpsBar.style.flexDirection = FlexDirection.Row;
            lineOpsBar.style.paddingLeft = 6;
            lineOpsBar.style.paddingBottom = 2;
            lineOpsBar.style.display = DisplayStyle.None;
            lineCountLabel = new Label();
            lineCountLabel.style.marginRight = 6;
            lineCountLabel.style.color = new Color(0.6f, 0.75f, 0.9f, 1f);
            lineOpsBar.Add(lineCountLabel);
            var stageBtn = new Button(() => ApplySelectedLines(GitApplyMode.Stage))
            { text = I18n.L(I18n.Keys.DiffStageSelectedLines) };
            stageBtn.name = "btn-stage-lines";
            stageBtn.style.marginRight = 4;
            lineOpsBar.Add(stageBtn);
            var unstageBtn = new Button(() => ApplySelectedLines(GitApplyMode.Unstage))
            { text = I18n.L(I18n.Keys.DiffUnstageSelectedLines) };
            unstageBtn.name = "btn-unstage-lines";
            unstageBtn.style.marginRight = 4;
            lineOpsBar.Add(unstageBtn);
            var revertBtn = new Button(() => ApplySelectedLines(GitApplyMode.Revert))
            { text = I18n.L(I18n.Keys.DiffRevertSelectedLines) };
            revertBtn.name = "btn-revert-lines";
            revertBtn.style.marginRight = 4;
            lineOpsBar.Add(revertBtn);
            rootVisualElement.Add(lineOpsBar);

            scrollView = new ScrollView(ScrollViewMode.Vertical);
            scrollView.name = "diff-scroll";
            RebuildRows();
            rootVisualElement.Add(scrollView);

            // S2-4：变更行导航（Prev/Next change）。仅在有变更行时才有意义
            if (rows != null && rows.Exists(IsChangeRow))
                rootVisualElement.Add(BuildChangeNavBar());
        }

        /// <summary>视图模式（S2-6）：EditorPrefs 持久化，新建窗口沿用上次选择。</summary>
        private DiffViewMode ViewMode
        {
            get
            {
                var raw = EditorPrefs.GetString(PrefViewMode, nameof(DiffViewMode.Unified));
                return System.Enum.TryParse(raw, out DiffViewMode m) ? m : DiffViewMode.Unified;
            }
            set
            {
                EditorPrefs.SetString(PrefViewMode, value.ToString());
                RebuildRows();
            }
        }

        private const string PrefViewMode = "kf.gitui.diff.viewMode";

        /// <summary>忽略空白持久化键（S2-5，照开关总则：默认值明确）。</summary>
        private const string PrefWhitespace = "kf.gitui.diff.whitespace";

        /// <summary>当前忽略空白策略（EditorPrefs 持久化，坏值回落 Default）。</summary>
        private GitDiffTask.WhitespaceMode CurrentWhitespace
        {
            get
            {
                var raw = EditorPrefs.GetString(PrefWhitespace, nameof(GitDiffTask.WhitespaceMode.Default));
                return System.Enum.TryParse(raw, out GitDiffTask.WhitespaceMode m) ? m : GitDiffTask.WhitespaceMode.Default;
            }
            set => EditorPrefs.SetString(PrefWhitespace, value.ToString());
        }

        private static string WhitespaceLabel(GitDiffTask.WhitespaceMode mode)
        {
            switch (mode)
            {
                case GitDiffTask.WhitespaceMode.Trim: return I18n.L(I18n.Keys.DiffWsTrim);
                case GitDiffTask.WhitespaceMode.Ignore: return I18n.L(I18n.Keys.DiffWsIgnore);
                case GitDiffTask.WhitespaceMode.IgnoreBlankLines: return I18n.L(I18n.Keys.DiffWsIgnoreBlankLines);
                default: return I18n.L(I18n.Keys.DiffWsDefault);
            }
        }

        /// <summary>S2-5：忽略空白菜单（四选一；选后用新策略重取 diff）。</summary>
        private void ShowWhitespaceMenu()
        {
            var gm = new GenericMenu();
            foreach (var mode in new[]
            {
                GitDiffTask.WhitespaceMode.Default,
                GitDiffTask.WhitespaceMode.Trim,
                GitDiffTask.WhitespaceMode.Ignore,
                GitDiffTask.WhitespaceMode.IgnoreBlankLines,
            })
            {
                var m = mode;
                gm.AddItem(new GUIContent(WhitespaceLabel(m)), CurrentWhitespace == m, () =>
                {
                    CurrentWhitespace = m;
                    whitespaceReloader?.Invoke(m);
                });
            }
            var btn = rootVisualElement.Q<Button>("btn-whitespace");
            var pos = btn != null ? btn.worldBound.position : rootVisualElement.layout.position;
            gm.DropDown(new Rect(pos.x, pos.y + 20f, 0f, 0f));
        }

        /// <summary>
        /// S2-5：策略变更后重取 diff 的回调（由 OpenFileDiff 注入——它才知道
        /// 当前是哪个文件/哪条 diff 通道）。为空时工具条不显示下拉。
        /// </summary>
        private System.Action<GitDiffTask.WhitespaceMode> whitespaceReloader;

        /// <summary>S2-4：底部导航条 —— ‹ 变更 / 变更 ›，附当前位置（第 N 处）。</summary>
        private VisualElement BuildChangeNavBar()
        {
            var bar = new VisualElement();
            bar.name = "diff-nav";
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.alignItems = Align.Center;
            bar.style.paddingTop = 2;
            bar.style.paddingBottom = 2;
            bar.style.paddingLeft = 4;
            bar.style.borderTopWidth = 1;
            bar.style.borderTopColor = new Color(0.3f, 0.3f, 0.3f, 1f);

            var prev = new Button(() => NavigateChange(false)) { text = "‹ " + I18n.L(I18n.Keys.DiffPrevChange) };
            var next = new Button(() => NavigateChange(true)) { text = I18n.L(I18n.Keys.DiffNextChange) + " ›" };
            prev.style.marginRight = 4;
            next.style.marginRight = 8;
            bar.Add(prev);
            bar.Add(next);
            navLabel = new Label();
            bar.Add(navLabel);
            UpdateNavLabel();
            return bar;
        }

        private int currentRow = -1; // 最近一次导航落在的行（S2-4）
        private Label navLabel;

        /// <summary>S2-4：跳到上/下一个变更行并滚到可见区。</summary>
        private void NavigateChange(bool forward)
        {
            var target = FindChangeRow(rows, currentRow, forward);
            if (target < 0) return;
            currentRow = target;
            ScrollToRow(target);
            UpdateNavLabel();
        }

        private void UpdateNavLabel()
        {
            if (navLabel == null || rows == null) return;
            if (currentRow < 0)
            {
                navLabel.text = string.Empty;
                return;
            }
            // 第 N 处变更：数到当前行为止的变更行数
            var nth = 0;
            for (var i = 0; i <= currentRow && i < rows.Count; i++)
                if (IsChangeRow(rows[i])) nth++;
            navLabel.text = string.Format(I18n.L(I18n.Keys.DiffChangePosition), nth);
        }

        /// <summary>重建内容（Open 赋值后调用；OnEnable 首建时也走）。scrollView 未建时跳过（等 OnEnable）。</summary>
        public void RebuildRows()
        {
            if (scrollView == null) return;
            scrollView.Clear();

            if (rows == null || rows.Count == 0)
            {
                // 空 diff（文件无变更/已提交）→ 提示而非纯空白（M3 人工测试：双击已提交文件会得到空 rows）
                var empty = new Label(I18n.L(I18n.Keys.DiffNoChanges));
                empty.style.paddingLeft = 6;
                empty.style.paddingTop = 6;
                empty.style.color = new Color(0.55f, 0.55f, 0.6f, 1f);
                scrollView.Add(empty);
                return;
            }

            // S2-3：行级虚拟化。原实现 foreach 全量建元素，万行 diff = 4 万 VisualElement
            // （矩阵 P1-b）。改用 ListView + fixedItemHeight，常驻元素只与可见行数相关。
            if (ViewMode == DiffViewMode.SideBySide)
            {
                BuildSideBySide();
                return;
            }
            // S4-3 / D3：三栏（HEAD / 索引 / 工作区）。仅在两侧 diff 都备齐时才有意义
            if (ViewMode == DiffViewMode.ThreeWay && threeWayRows != null)
            {
                BuildThreeWay();
                return;
            }

            var list = new ListView(rows, RowHeightPx, MakeRow, BindRow)
            {
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.None,
            };
            list.style.flexGrow = 1f;
            scrollView.Add(list);
        }

        /// <summary>
        /// S2-6：并排视图。左右两个虚拟化 ListView（旧侧/新侧），
        /// 用 TwoPaneSplitView 分栏；两侧滚动同步（用户看一侧时另一侧跟随）。
        /// 单边行（纯删/纯增）在缺失侧显示空白占位，保持行对齐。
        /// </summary>
        private void BuildSideBySide()
        {
            sideBySideRows = SideBySideRows.Build(rows);
            if (sideBySideRows.Count == 0) return;

            var split = new TwoPaneSplitView(0, 200f, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1f;

            var oldList = MakeSideList(sideBySideRows, oldSide: true);
            var newList = MakeSideList(sideBySideRows, oldSide: false);
            split.Add(WrapSide(oldList, I18n.L(I18n.Keys.DiffSideOld)));
            split.Add(WrapSide(newList, I18n.L(I18n.Keys.DiffSideNew)));

            // 同步滚动：一侧滚另一侧跟（互相设值会用守卫防递归）
            oldList.Q<ScrollView>()?.RegisterCallback<WheelEvent>(_ => SyncScroll(oldList, newList));
            newList.Q<ScrollView>()?.RegisterCallback<WheelEvent>(_ => SyncScroll(newList, oldList));

            scrollView.Add(split);
        }

        private List<SideBySideRow> sideBySideRows;

        /// <summary>
        /// S4-3 / D3：三栏视图（HEAD / 索引 / 工作区；JetBrains ThreesideTextDiffViewerEx）。
        /// 三个虚拟化 ListView 横排，滚动同步。列宽均分（三栏无主次，JetBrains 亦均分）。
        /// Staged/Local 两列之间的"操作面"（TouchesStaged/TouchesLocal）留给 D15
        /// 的 gutter 图标——本轮先出视图骨架与数据通路。
        /// </summary>
        private void BuildThreeWay()
        {
            if (threeWayRows.Count == 0) return;
            // UITK 只有 TwoPaneSplitView（无三栏控件）→ 嵌套：外层横分，右侧内层再横分
            var outer = new TwoPaneSplitView(0, 200f, TwoPaneSplitViewOrientation.Horizontal);
            outer.style.flexGrow = 1f;
            var inner = new TwoPaneSplitView(0, 200f, TwoPaneSplitViewOrientation.Horizontal);
            inner.style.flexGrow = 1f;

            var headList = MakeThreeList(threeWayRows, 0);
            var stagedList = MakeThreeList(threeWayRows, 1);
            var localList = MakeThreeList(threeWayRows, 2);
            inner.Add(WrapSide(stagedList, I18n.L(I18n.Keys.DiffSideStaged)));
            inner.Add(WrapSide(localList, I18n.L(I18n.Keys.DiffSideLocal)));
            outer.Add(WrapSide(headList, I18n.L(I18n.Keys.DiffSideHead)));
            outer.Add(inner);

            // 三侧滚动同步（与并排视图同法：互相设 scrollOffset + 递归守卫）
            headList.Q<ScrollView>()?.RegisterCallback<WheelEvent>(_ => SyncScroll3(headList, stagedList, localList));
            stagedList.Q<ScrollView>()?.RegisterCallback<WheelEvent>(_ => SyncScroll3(stagedList, headList, localList));
            localList.Q<ScrollView>()?.RegisterCallback<WheelEvent>(_ => SyncScroll3(localList, headList, stagedList));

            scrollView.Add(outer);
        }

        private List<ThreeWayRow> threeWayRows;

        /// <summary>column = 0 HEAD / 1 Staged / 2 Local。</summary>
        private ListView MakeThreeList(List<ThreeWayRow> data, int column)
        {
            var list = new ListView(data, RowHeightPx, () => new Label(), (e, i) =>
            {
                var lbl = (Label)e;
                var text = column == 0 ? data[i].Head : column == 1 ? data[i].Staged : data[i].Local;
                lbl.text = text ?? string.Empty;
                // 与相邻列的差异决定底色（HEAD↔Staged 灰、Staged↔Local 兰）
                var dirty = column == 1
                    ? (data[i].TouchesStaged || data[i].TouchesLocal)
                    : column == 0 && data[i].TouchesStaged
                      || column == 2 && data[i].TouchesLocal;
                lbl.style.backgroundColor = dirty
                    ? new Color(0.28f, 0.42f, 0.62f, 0.28f)
                    : new Color(0, 0, 0, 0);
            })
            {
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.None,
            };
            list.style.flexGrow = 1f;
            return list;
        }

        private bool syncing3;

        private void SyncScroll3(ListView from, ListView a, ListView b)
        {
            if (syncing3) return;
            syncing3 = true;
            var sv = from.Q<ScrollView>();
            if (sv != null)
            {
                foreach (var other in new[] { a, b })
                {
                    var osv = other.Q<ScrollView>();
                    if (osv != null) osv.scrollOffset = sv.scrollOffset;
                }
            }
            syncing3 = false;
        }

        private VisualElement MakeSideList(List<SideBySideRow> data, bool oldSide)
        {
            var list = new ListView(data, RowHeightPx, () => new VisualElement(), (el, i) => BindSideRow(el, i, oldSide))
            {
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.None,
            };
            list.style.flexGrow = 1f;
            // ListView 自带内部 ScrollView；itemsSource 供虚拟化查询行数
            list.itemsSource = data;
            return list;
        }

        private void BindSideRow(VisualElement el, int index, bool oldSide)
        {
            if (index < 0 || index >= sideBySideRows.Count) return;
            var row = sideBySideRows[index];
            var text = oldSide ? row.OldText : row.NewText;
            var kind = oldSide ? DiffRowKind.Old : DiffRowKind.New;
            // 头行只在左栏全文呈现，右栏留空（避免重复占位破坏对齐）
            if (!oldSide && row.Kind != DiffRowKind.Context && row.Old == null) text = string.Empty;

            el.Clear();
            el.style.flexDirection = FlexDirection.Row;
            el.style.height = RowHeightPx;
            el.style.paddingLeft = 2;
            var gutter = new Label(oldSide ? GutterOf(row.Old) : GutterOf(row.New));
            gutter.style.width = 44;
            gutter.style.fontSize = 11;
            gutter.style.color = new Color(0.45f, 0.45f, 0.45f, 1f);
            gutter.style.unityTextAlign = TextAnchor.MiddleRight;
            gutter.style.paddingRight = 6;
            el.Add(gutter);
            var label = new Label(text) { name = "side-text" };
            label.style.fontSize = 12;
            label.style.flexGrow = 1f;
            label.style.flexShrink = 1f;
            label.style.whiteSpace = WhiteSpace.NoWrap;
            label.style.textOverflow = TextOverflow.Ellipsis;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            el.Add(label);
            // 底色与 unified 一致
            if (!string.IsNullOrEmpty(text))
                el.style.backgroundColor = SideBackground(kind, row.Kind, oldSide);
        }

        private static string GutterOf(DiffLine line) => line != null && line.LineNumber > 0 ? line.LineNumber.ToString() : string.Empty;

        private static Color SideBackground(DiffRowKind side, DiffRowKind kind, bool oldSide)
        {
            if (kind == DiffRowKind.FileHeader || kind == DiffRowKind.HunkHeader)
                return new Color(0.55f, 0.55f, 0.55f, 0.15f);
            return oldSide ? new Color(0.85f, 0.30f, 0.30f, 0.14f) : new Color(0.30f, 0.80f, 0.35f, 0.12f);
        }

        private VisualElement WrapSide(VisualElement content, string title)
        {
            var pane = new VisualElement();
            pane.style.flexDirection = FlexDirection.Column;
            var head = new Label(title);
            head.style.unityFontStyleAndWeight = FontStyle.Bold;
            head.style.paddingLeft = 4;
            pane.Add(head);
            pane.Add(content);
            return pane;
        }

        private bool syncingScroll;

        private void SyncScroll(VisualElement from, VisualElement to)
        {
            if (syncingScroll) return;
            var a = from.Q<ScrollView>();
            var b = to.Q<ScrollView>();
            if (a == null || b == null) return;
            syncingScroll = true;
            try { b.scrollOffset = a.scrollOffset; }
            finally { syncingScroll = false; }
        }

        /// <summary>
        /// S2-4：变更行导航的索引计算（纯函数，冒烟可断言）。
        /// 从 <paramref name="currentRow"/> 起向前/后找第一个变更行（Old/New = 真正的 +/- 行）。
        /// 找不到返回 -1（循环不绕回：绕回会让用户在大 diff 里迷路）。
        /// </summary>
        public static int FindChangeRow(List<DiffRow> rows, int currentRow, bool forward)
        {
            if (rows == null || rows.Count == 0) return -1;
            if (forward)
            {
                for (var i = currentRow + 1; i < rows.Count; i++)
                    if (IsChangeRow(rows[i])) return i;
            }
            else
            {
                for (var i = currentRow - 1; i >= 0; i--)
                    if (IsChangeRow(rows[i])) return i;
            }
            return -1;
        }

        private static bool IsChangeRow(DiffRow row)
        {
            return row != null && (row.Kind == DiffRowKind.Old || row.Kind == DiffRowKind.New);
        }

        /// <summary>
        /// 把指定行滚动到可见区（S2-4）。ListView 虚拟化下不能直接设 scrollToItem 的
        /// 子元素位置，用 ScrollView.scrollOffset 按行高换算——行高固定才能这样算
        /// （这也是 S2-3 必须先做的原因）。
        /// </summary>
        private void ScrollToRow(int row)
        {
            if (scrollView == null || row < 0) return;
            var target = row * RowHeightPx + RowHeightPx * 0.5f;   //  viewport 中部
            var viewport = scrollView.resolvedStyle.height;
            if (float.IsNaN(viewport) || viewport <= 0f) return;
            scrollView.scrollOffset = new Vector2(0f, System.Math.Max(0f, target - viewport * 0.5f));
        }

        /// <summary>ListView.makeItem：建行结构（只调一次/每批可见行）。</summary>
        private VisualElement MakeRow()
        {
            // 占位空行：BindRow 会用真实 DiffRow 重建内容
            return BuildRowElement(new DiffRow { Kind = DiffRowKind.Context, RichText = string.Empty });
        }

        /// <summary>ListView.bindItem：填数据 + 挂事件（每次复用该行时）。</summary>
        private void BindRow(VisualElement element, int index)
        {
            if (index < 0 || index >= rows.Count) return;
            var row = rows[index];

            // 重建内容：BuildRowElement 是静态纯函数（样式+三 Label），
            // 这里清空旧子节点再填，保证复用时不残留上一行的数据。
            element.Clear();
            var built = BuildRowElement(row);
            for (var i = 0; i < built.childCount; i++)
                element.Add(built[i]);

            if (worktreeMode && session != null
                && (row.Kind == DiffRowKind.Old || row.Kind == DiffRowKind.New))
            {
                var fileIndex = row.FileIndex;
                var hunkIndex = row.HunkIndex;
                var sessionCopy = session;
                var diffCopy = HunkDiff;
                GitContextMenu.Attach(element, () =>
                    BuildHunkActions(sessionCopy, diffCopy, fileIndex, hunkIndex,
                        () => { RefreshData(); onWorktreeMutated?.Invoke(); }, ShowError,
                        stagedView, currentFilePath));
                // S4-1 / D13：变更行 gutter 前加勾选框（选择性暂存入口）
                AttachLinePicker(element, row);
            }
            // S1-6：Fold 行可点击展开
            if (row.Kind == DiffRowKind.Fold)
            {
                var foldFileIndex = row.FileIndex;
                element.RegisterCallback<ClickEvent>(_ => ExpandFold(foldFileIndex));
            }
        }

        /// <summary>
        /// 展开被折叠的文件：以「不折叠」阈值重建该文件的行并替换当前显示（S1-6）。
        /// 数据来源是窗口已持有的 diffOutput，无需改动 Open 签名或调用方。
        /// </summary>
        private void ExpandFold(int fileIndex)
        {
            if (string.IsNullOrEmpty(diffOutput) || fileIndex < 0) return;
            List<DiffFile> files;
            try { files = UnifiedDiffParser.Parse(diffOutput); }
            catch (Exception ex) { ShowError(ex.Message); return; }
            if (files == null || fileIndex >= files.Count) return;

            var rebuilt = new List<DiffRow>();
            DiffRows.BuildFile(files[fileIndex], rebuilt, 0, fileIndex); // 0 = 不折叠
            if (rebuilt.Count == 0) return;

            // 用重建行替换 rows 中该文件的行区间（FileHeader 到下一个 FileHeader 之前）
            var start = rows.FindIndex(r => r.FileIndex == fileIndex && r.Kind == DiffRowKind.FileHeader);
            if (start < 0) start = rows.FindIndex(r => r.FileIndex == fileIndex);
            if (start < 0) return;
            var end = start + 1;
            while (end < rows.Count && rows[end].FileIndex == fileIndex) end++;
            // 另一文件的 FileHeader 会带新的 FileIndex，故区间正确；但同文件 Fold 行也是该 FileIndex
            rows.RemoveRange(start, end - start);
            rows.InsertRange(start, rebuilt);
            RebuildRows();
        }

        private void RefreshData()
        {
            // Repaint 失败不影响数据正确性（仅下一帧才刷新），但仍留日志防静默
            try { EditorWindow.focusedWindow?.Repaint(); }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] focused window repaint failed: " + ex.Message);
            }
        }

        private static void ShowError(string msg)
        {
            Debug.LogWarning("[gitui] hunk op: " + msg);
        }

        /// <summary>hunk 级操作菜单（静态可测）。
        /// 视图语义由 <paramref name="stagedView"/> 决定：
        ///   false = HEAD vs 工作区（未暂存改动）→ Stage / Revert；
        ///   true  = HEAD vs 索引（--cached，已暂存改动）→ Unstage / Revert。
        /// S1-1 之前 Unstage 无入口，而数据层 GitSession.UnstageHunk(path, hunkIndex)
        /// 早已实现（M5 矩阵 U1「已实现未接通」）——此处只补 UI 分支。
        /// 无上下文 hunk（整文件重写，git apply 无法定位）→ 禁用并提示（实测 lb1 2→10 行场景）。</summary>
        public static IEnumerable<IGitContextAction> BuildHunkActions(GitSession session,
            string diffOutput, int fileIndex, int hunkIndex, Action onMutated, Action<string> onError,
            bool stagedView = false, string filePath = null)
        {
            if (session == null) return new List<IGitContextAction>();

            var usable = GitPatchBuilder.HunkHasContext(diffOutput, fileIndex, hunkIndex);
            var actions = new List<IGitContextAction>();

            if (stagedView)
            {
                // Unstage：数据层按 path + hunkIndex 取 --cached diff 后反向 apply。
                // filePath 缺失时无法定位文件 → 禁用（而不是静默无动作）。
                var canUnstage = usable && !string.IsNullOrEmpty(filePath);
                actions.Add(new DelegateAction("hunk.unstage", I18n.L(I18n.Keys.DiffUnstageHunk),
                    () =>
                    {
                        try
                        {
                            session.UnstageHunk(filePath, hunkIndex);
                            onMutated?.Invoke();
                        }
                        catch (Exception ex) { onError?.Invoke(ex.Message); }
                    })
                {
                    Enabled = canUnstage,
                });
            }
            else
            {
                actions.Add(new DelegateAction("hunk.stage", I18n.L(I18n.Keys.DiffStageHunk),
                    () => RunHunk(session, diffOutput, fileIndex, hunkIndex, GitApplyMode.Stage, onMutated, onError))
                {
                    Enabled = usable,
                });
            }

            actions.Add(new DelegateAction("hunk.revert", I18n.L(I18n.Keys.DiffRevertHunk),
                () => RunHunk(session, diffOutput, fileIndex, hunkIndex, GitApplyMode.Revert, onMutated, onError))
            {
                Enabled = usable,
            });
            return actions;
        }

        private static void RunHunk(GitSession session, string diffOutput, int fileIndex,
            int hunkIndex, GitApplyMode mode, Action onMutated, Action<string> onError)
        {
            try
            {
                session.ApplyHunk(diffOutput, fileIndex, hunkIndex, mode);
                onMutated?.Invoke();
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
            }
        }

        /// <summary>
        /// S4-1 / D13：给变更行的行元素最左插一个勾选框。
        /// DiffRow 只有文件/hunk 序号与两侧行号，没有"hunk 内 index"——
        /// 故用 PatchLine 的行号反查：Old 行用 OldLineNo 找 Old 类行，
        /// New 行用 NewLineNo 找 New 类行（两者恰是同一处改动的两侧）。
        /// </summary>
        private void AttachLinePicker(VisualElement element, DiffRow row)
        {
            if (string.IsNullOrEmpty(LineDiff)) return;
            var wantOld = row.Kind == DiffRowKind.Old;
            var lineNo = wantOld ? row.OldLineNo : row.NewLineNo;
            if (lineNo <= 0) return;
            var lines = GitLinePatchBuilder.ParseHunkLines(LineDiff, row.FileIndex, row.HunkIndex);
            PatchLine target = null;
            foreach (var pl in lines)
            {
                if (wantOld && pl.Kind == PatchLineKind.Old && pl.OldLineNo == lineNo) { target = pl; break; }
                if (!wantOld && pl.Kind == PatchLineKind.New && pl.NewLineNo == lineNo) { target = pl; break; }
            }
            if (target == null) return;

            var cb = new Toggle();
            cb.style.width = 14;
            cb.style.height = 14;
            cb.style.marginRight = 3;
            cb.style.flexShrink = 0;
            cb.value = selectedLineIndices.Contains(target.Index);
            var idx = target.Index;
            cb.RegisterValueChangedCallback(ev => ToggleLineSelected(idx, ev.newValue));
            element.Insert(0, cb); // 最左：gutter 之前
        }

        /// <summary>
        /// S4-1 / D13 行级 selective staging 的用户勾选集（hunk 内行 Index，
        /// 由 GitLinePatchBuilder.ParseHunkLines 给出）。跨 hunk 不混淆——
        /// 每次重新采集（hunk 变动后旧的勾选无意义，直接清空）。
        /// </summary>
        private readonly System.Collections.Generic.HashSet<int> selectedLineIndices
            = new System.Collections.Generic.HashSet<int>();

        /// <summary>行勾选开关（S4-1；按 hunk 内 index 记，供 ApplySelectedLines 消费）。</summary>
        public void ToggleLineSelected(int lineIndex, bool on)
        {
            if (on) selectedLineIndices.Add(lineIndex);
            else selectedLineIndices.Remove(lineIndex);
            UpdateLineOpsBar();
        }

        /// <summary>清空勾选（diff 重载 / 视图切换时调）。</summary>
        public void ClearSelectedLines()
        {
            selectedLineIndices.Clear();
            UpdateLineOpsBar();
        }

        /// <summary>当前勾选的 hunk 内行 index 集合（只读副本）。</summary>
        public System.Collections.Generic.IReadOnlyCollection<int> SelectedLineIndices
            => new System.Collections.Generic.List<int>(selectedLineIndices);

        /// <summary>行级操作栏（勾选数 > 0 才出现）的可用态同步。</summary>
        private void UpdateLineOpsBar()
        {
            if (lineOpsBar == null) return;
            var any = selectedLineIndices.Count > 0;
            lineOpsBar.style.display = any ? DisplayStyle.Flex : DisplayStyle.None;
            if (lineCountLabel != null)
                lineCountLabel.text = any ? string.Format(I18n.L(I18n.Keys.DiffLineSelectHint), selectedLineIndices.Count) : string.Empty;
        }

        private VisualElement lineOpsBar;
        private Label lineCountLabel;

        /// <summary>
        /// S4-1 / D13：把勾选的行 apply 到索引 / 从索引撤销 / 从工作区撤销。
        /// diff 基准由 <see cref="CollectLineDiff"/> 决定（staged 视图=--cached，
        /// 工作区视图=索引 vs 工作区），勾选与切片共用同一份 <see cref="LineDiff"/>。
        /// </summary>
        private void ApplySelectedLines(GitApplyMode mode)
        {
            if (session == null || string.IsNullOrEmpty(currentFilePath)) return;
            if (selectedLineIndices.Count == 0) return;
            var sessionCopy = session;
            var picked = new System.Collections.Generic.List<int>(selectedLineIndices);
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    // 必须与勾选时读的是同一份 diff（LineDiff），否则行 index 与切片
                    // 基准错配；且必须是带上下文的 diff——U0 没有 ' ' 行可当上下文，
                    // 行级 patch 无法被 git apply 定位。
                    var diff = LineDiff;
                    // 勾选是按 hunk 记的；此处定位第一个含可勾选行的 hunk
                    var hunkIndexOfFirst = FirstHunkWithPickableLines(diff);
                    if (hunkIndexOfFirst < 0) throw new InvalidOperationException("no pickable line in the current diff");
                    sessionCopy.ApplyLines(diff, 0, hunkIndexOfFirst, picked, mode);
                    ctx?.Post(_ =>
                    {
                        ClearSelectedLines();
                        RefreshData();
                        onWorktreeMutated?.Invoke();
                    }, null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => ShowError(ex.Message), null);
                }
            });
        }

        /// <summary>找到第一个含可勾选（变更）行的 hunk 序号；没有返回 -1。</summary>
        private static int FirstHunkWithPickableLines(string diff)
        {
            if (string.IsNullOrEmpty(diff)) return -1;
            var files = UnifiedDiffParser.Parse(diff);
            if (files == null || files.Count == 0) return -1;
            for (var h = 0; h < files[0].Hunks.Count; h++)
            {
                var lines = GitLinePatchBuilder.ParseHunkLines(diff, 0, h);
                foreach (var l in lines)
                    if (l.Selectable) return h;
            }
            return -1;
        }

        /// <summary>diff 行高（S2-3：固定行高是 ListView 虚拟化的前提，与 JetBrains diff 一致）。</summary>
        public const float RowHeightPx = 18f;

        /// <summary>单行元素：gutter 行号 + 文本 Label。静态以便冒烟可构造断言（不依赖窗口实例）。
        /// 行高固定 + 文本不折行（WhiteSpace.NoWrap）：折行会让行高不定，
        /// 而 ListView.fixedItemHeight 虚拟化要求一致行高（S2-3）。超长行需横向滚动，
        /// 这与 JetBrains diff 视图的默认行为一致。</summary>
        public static VisualElement BuildRowElement(DiffRow row)
        {
            // S3-8 / D16：卡片态（Binary/Loading/Error/TooLarge）不走普通行布局——
            // 无 gutter、无 sign，整块底板 + 居中文字，JetBrains UnifiedDiffPanel 同形态
            if (IsCardKind(row.Kind))
                return BuildCardElement(row);

            var line = new VisualElement();
            line.style.flexDirection = FlexDirection.Row;
            line.style.height = RowHeightPx;
            line.style.paddingLeft = 2;
            line.style.paddingRight = 2;

            // gutter 双列（S3-8）：旧行号 | 新行号。新增行左空、删除行右空，
            // 用户据此判断该行属于哪一侧——原单列会把两侧行号混在同一位置。
            var (oldNo, newNo) = BuildGutterPair(row);
            var gutter = new VisualElement();
            gutter.style.flexDirection = FlexDirection.Row;
            gutter.style.flexShrink = 0;
            gutter.style.paddingRight = 8;
            var oldLabel = new Label(oldNo);
            oldLabel.style.width = 34;
            oldLabel.style.fontSize = 11;
            oldLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            oldLabel.style.color = new Color(0.45f, 0.45f, 0.45f, 1f);
            oldLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            gutter.Add(oldLabel);
            var newLabel = new Label(newNo);
            newLabel.style.width = 34;
            newLabel.style.fontSize = 11;
            newLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            newLabel.style.color = new Color(0.45f, 0.45f, 0.45f, 1f);
            newLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            gutter.Add(newLabel);
            line.Add(gutter); // 必须挂进行元素，否则 gutter 是孤儿节点（不渲染也不计入 childCount）

            var text = new Label(row.RichText);
            text.name = "diff-text";
            text.style.fontSize = 12;
            text.style.flexGrow = 1f;
            text.style.flexShrink = 1f;
            text.style.whiteSpace = WhiteSpace.NoWrap;
            text.style.textOverflow = TextOverflow.Ellipsis;
            text.style.unityTextAlign = TextAnchor.MiddleLeft;

            var sign = new Label(BuildSign(row));
            sign.style.fontSize = 12;
            sign.style.color = BuildSignColor(row);
            sign.style.paddingRight = 4;
            sign.style.flexShrink = 0;

            switch (row.Kind)
            {
                case DiffRowKind.FileHeader:
                case DiffRowKind.HunkHeader:
                    line.style.backgroundColor = new Color(0.55f, 0.55f, 0.55f, 0.15f);
                    break;
                case DiffRowKind.Old:
                    line.style.backgroundColor = new Color(0.85f, 0.30f, 0.30f, 0.14f);
                    break;
                case DiffRowKind.New:
                    line.style.backgroundColor = new Color(0.30f, 0.80f, 0.35f, 0.12f);
                    break;
                case DiffRowKind.Binary:
                    text.style.color = new Color(0.7f, 0.5f, 0.1f, 1f);
                    text.style.unityFontStyleAndWeight = FontStyle.Italic;
                    break;
                case DiffRowKind.Fold:
                    line.style.backgroundColor = new Color(0.5f, 0.5f, 0.5f, 0.08f);
                    text.style.unityFontStyleAndWeight = FontStyle.Italic;
                    text.style.color = new Color(0.5f, 0.5f, 0.6f, 1f);
                    break;
            }

            line.Add(gutter);
            line.Add(sign);
            line.Add(text);
            return line;
        }

        /// <summary>行首符号：删除 - / 新增 + / 其它空（JetBrains 直觉；用户反馈"只需行首标 -"）。</summary>
        private static string BuildSign(DiffRow row)
        {
            switch (row.Kind)
            {
                case DiffRowKind.Old: return "-";
                case DiffRowKind.New: return "+";
                default: return "";
            }
        }

        private static Color BuildSignColor(DiffRow row)
        {
            switch (row.Kind)
            {
                case DiffRowKind.Old: return new Color(0.82f, 0.25f, 0.25f);
                case DiffRowKind.New: return new Color(0.20f, 0.62f, 0.28f);
                default: return new Color(0.45f, 0.45f, 0.45f);
            }
        }

        /// <summary>
        /// gutter 双列行号（S3-8；JetBrains diff gutter 语义）。
        /// 返回 (旧行号, 新行号) 文本：无行号的一侧填空，而不是把单侧行号挪位——
        /// 否则用户看不出「这一行是新增还是删除」。
        /// </summary>
        public static (string OldNo, string NewNo) BuildGutterPair(DiffRow row)
        {
            switch (row.Kind)
            {
                case DiffRowKind.Context:
                    // 上下文两侧同源，任取其一；一侧缺失时用另一侧补齐，
                    // 不能左空右有——那会让上下文行看起来像单侧行。
                    var ctxOld = row.OldLineNo >= 0 ? row.OldLineNo.ToString()
                        : (row.NewLineNo >= 0 ? row.NewLineNo.ToString() : string.Empty);
                    var ctxNew = row.NewLineNo >= 0 ? row.NewLineNo.ToString() : ctxOld;
                    return (ctxOld, ctxNew);
                case DiffRowKind.Old:
                    return (row.OldLineNo >= 0 ? row.OldLineNo.ToString() : string.Empty, string.Empty);
                case DiffRowKind.New:
                    return (string.Empty, row.NewLineNo >= 0 ? row.NewLineNo.ToString() : string.Empty);
                default:
                    return (string.Empty, string.Empty);
            }
        }

        /// <summary>是否卡片态行型（S3-8 / D16）。Binary 入列——它此前只是斜体行，
        /// 与其他三种新材料态并列才统一。</summary>
        public static bool IsCardKind(DiffRowKind kind)
        {
            return kind == DiffRowKind.Binary
                || kind == DiffRowKind.Loading
                || kind == DiffRowKind.Error
                || kind == DiffRowKind.TooLarge;
        }

        /// <summary>卡片态元素：无 gutter/sign，整块底板 + 居中文字。高度与行高一致以维持虚拟化。</summary>
        private static VisualElement BuildCardElement(DiffRow row)
        {
            var card = new VisualElement();
            card.name = "diff-card";
            card.style.height = RowHeightPx;
            card.style.flexDirection = FlexDirection.Row;
            card.style.alignItems = Align.Center;
            card.style.justifyContent = Justify.Center;
            card.style.paddingLeft = 8;
            card.style.paddingRight = 8;
            card.style.backgroundColor = new Color(0.45f, 0.45f, 0.5f, 0.18f);
            card.style.borderTopWidth = 1;
            card.style.borderBottomWidth = 1;
            card.style.borderTopColor = new Color(0.4f, 0.4f, 0.45f, 0.5f);
            card.style.borderBottomColor = new Color(0.4f, 0.4f, 0.45f, 0.5f);

            // RichText 已存全文（DiffRows 对 Binary 即如此）时直接用，避免主文案重复拼接
            var cardText = string.IsNullOrEmpty(row.RichText)
                ? BuildCardText(row.Kind, null)
                : row.RichText;
            var text = new Label(cardText) { name = "diff-card-text" };
            text.style.fontSize = 12;
            text.style.whiteSpace = WhiteSpace.NoWrap;
            text.style.textOverflow = TextOverflow.Ellipsis;
            text.style.color = row.Kind == DiffRowKind.Error
                ? new Color(0.88f, 0.42f, 0.42f, 1f)
                : new Color(0.72f, 0.72f, 0.76f, 1f);
            card.Add(text);
            return card;
        }

        /// <summary>
        /// 卡片态文案（S3-8 / 矩阵 D16：JetBrains UnifiedDiffPanel.java:21-70）。
        /// RichText 非空时直接用（DiffRows 对 Binary 已存全文，不能重复拼）；
        /// 为空时按 kind 给默认主文案，detail 参数作为补充信息行。
        /// </summary>
        public static string BuildCardText(DiffRowKind kind, string detail)
        {
            string main;
            switch (kind)
            {
                case DiffRowKind.Binary: main = I18n.L(I18n.Keys.DiffBinary); break;
                case DiffRowKind.Error: main = I18n.L(I18n.Keys.DiffError); break;
                case DiffRowKind.Loading: main = I18n.L(I18n.Keys.DiffLoading); break;
                case DiffRowKind.TooLarge: main = I18n.L(I18n.Keys.DiffTooLarge); break;
                default: return null; // 非卡片型
            }
            return string.IsNullOrEmpty(detail) ? main : main + "\n" + detail;
        }

        private static string BuildGutter(DiffRow row)
        {
            switch (row.Kind)
            {
                case DiffRowKind.Context:
                    return row.OldLineNo >= 0 ? row.OldLineNo.ToString() : "";
                case DiffRowKind.Old:
                    return row.OldLineNo >= 0 ? row.OldLineNo.ToString() : "";
                case DiffRowKind.New:
                    return row.NewLineNo >= 0 ? row.NewLineNo.ToString() : "";
                default:
                    return "";
            }
        }
    }
}