using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    /// <summary>
    /// 3-way 冲突视图（M3 核心验收：带冲突解决的真实 merge；M3-SOLUTION §3.4/D3 独立窗口）。
    /// 布局：上 = 冲突文件横向条（可点击切换）；中 = Ours | Theirs 两栏文本（词级高亮 + 行级底色）；
    /// 下 = [Accept Ours] [Accept Theirs]（整侧接受 = checkout --ours/--theirs + git add）。
    /// rebase 冲突（AnalyzeRebaseState）时 Ours/Theirs 语义对调，标题栏给出提示（§1.3 isReverseRoot）。
    /// </summary>
    public sealed class Merge3Window : EditorWindow
    {
        private GitSession session;
        private List<string> conflictPaths = new List<string>();
        private string currentPath;
        private bool loading;
        private string error = string.Empty;
        private bool rebaseMode;
        private Label oursLabel;
        private Label theirsLabel;
        private Label baseLabel;
        private Label headerLabel;
        private ListView fileList;
        private Dictionary<string, GitSession.ConflictBlobs> cache = new Dictionary<string, GitSession.ConflictBlobs>();
        private Action onResolved; // 冲突解决/中止后通知主窗口刷新（workingEntries 等）

        // ---- S2-7 逐块模式状态 ----
        private const string PrefBlockMode = "kf.gitui.merge3.blockMode";
        private bool blockMode;
        /// <summary>当前文件的冲突块解析结果（块模式；null = 未解析/非块模式）。</summary>
        private List<ConflictParser.Section> blockSections;
        /// <summary>每个冲突块的抉择（索引与 blockSections 中 Conflict 段一一对应；null = 未决）。</summary>
        private List<ConflictSide?> blockChoices;
        /// <summary>逐块抉择按钮容器（块模式才显示）。</summary>
        private VisualElement blockButtonsPanel;

        public static void Open(GitSession session)
        {
            Open(session, null);
        }

        public static void Open(GitSession session, Action onResolved)
        {
            if (session == null) return;
            var w = GetWindow<Merge3Window>(true, I18n.L(I18n.Keys.Merge3Title));
            w.session = session;
            w.onResolved = onResolved;
            w.Reload();
            w.Show();
            // S3-9 / M16：已开窗口再次触发时前置聚焦（JetBrains
            // MergeConflictResolveUtil.kt:62,127-132：用户点徽标应立即看到冲突窗）
            w.FocusToFront();
        }

        /// <summary>
        /// S3-9 / 矩阵 M16：窗口前置聚焦（再次触发冲突视图时）。
        /// EditorWindow.Focus() 已是平台能力，此处只包一层便于单测与日志。
        /// </summary>
        public void FocusToFront()
        {
            Focus();
        }

        /// <summary>
        /// S3-9 / 矩阵 M20：冲突路径按目录分组排序（同目录相邻，目录名字典序）。
        /// JetBrains GitConflictsPanel.kt:231-235 语义——扁平列表在大仓库里难以定位。
        /// 纯函数，冒烟可断言；不改动调用方拿到的顺序语义（仍是完整路径列表）。
        /// </summary>
        public static List<string> SortByDirectory(List<string> paths)
        {
            var result = new List<string>(paths ?? new List<string>());
            result.Sort(CompareByDirectory);
            return result;
        }

        private static int CompareByDirectory(string a, string b)
        {
            var da = ParentDir(a);
            var db = ParentDir(b);
            var byDir = string.CompareOrdinal(da, db);
            return byDir != 0 ? byDir : string.CompareOrdinal(a, b);
        }

        private static string ParentDir(string path)
        {
            if (string.IsNullOrEmpty(path)) return string.Empty;
            var norm = path.Replace('\\', '/');
            var idx = norm.LastIndexOf('/');
            return idx < 0 ? string.Empty : norm.Substring(0, idx);
        }

        /// <summary>
        /// S3-9 / 矩阵 M16：窗口前置聚焦（再次触发冲突视图时）。
        /// EditorWindow.Focus() 已是平台能力，此处只做防御性判空与日志。
        /// </summary>
        // ---- S3-9 / 矩阵 M18：冲突失效检测 ----
        private double lastStaleCheck;
        private bool staleNoticeShown;
        private const double StaleCheckIntervalSec = 3.0;

        /// <summary>
        /// M18：外部 git（命令行/其他客户端）解决了全部冲突时通知用户，
        /// 而非让窗口静默显示空列表——用户会以为自己的操作丢了。
        /// JetBrains GitMergeHandler.java:191-208 语义。
        /// 仅在仍有已知冲突时检查；检测到即停（只通知一次）。
        /// </summary>
        private void CheckConflictStaleness()
        {
            if (session == null || conflictPaths == null || conflictPaths.Count == 0) return;
            if (staleNoticeShown) return;
            var now = EditorApplication.timeSinceStartup;
            if (now - lastStaleCheck < StaleCheckIntervalSec) return;
            lastStaleCheck = now;
            try
            {
                var current = session.LoadConflictPaths();
                if (current != null && current.Count == 0)
                {
                    staleNoticeShown = true;
                    headerLabel.text = I18n.L(I18n.Keys.Merge3ConflictsGoneExternally);
                }
            }
            catch { /* 探测失败不打扰用户：下次再试 */ }
        }

        private void Reload()
        {
            conflictPaths = new List<string>();
            currentPath = null;
            cache.Clear();
            blockMode = EditorPrefs.GetBool(PrefBlockMode, false); // S2-7：沿用上次偏好
            blockSections = null;
            blockChoices = null;
            try
            {
                var st = session.LoadStatus();
                // 目录级检测：rebase 解决完冲突(0 unmerged)未 continue 时仍判 rebase 中（Continue 按钮不消失）
                rebaseMode = session.IsRebaseInProgressQuiet();
                conflictPaths = session.LoadConflictPaths();
                // S3-9 / M20：按目录分组排序（同目录相邻），大仓库冲突列表才可读
                conflictPaths = SortByDirectory(conflictPaths);
            }
            catch (Exception ex) { error = ex.Message; }
            BuildUI();
            if (conflictPaths.Count > 0)
                SelectFile(0);
        }

        private void OnEnable()
        {
            BuildUI();
        }

        /// <summary>每帧探测外部解决（S3-9 / M18）。间隔由 StaleCheckIntervalSec 控制，
        /// 不做无节流的全帧 git 调用。</summary>
        private void Update()
        {
            CheckConflictStaleness();
        }

        private void BuildUI()
        {
            rootVisualElement.Clear();
            error = string.Empty;

            headerLabel = new Label();
            headerLabel.style.paddingTop = 4;
            headerLabel.style.paddingLeft = 6;
            rootVisualElement.Add(headerLabel);

            if (conflictPaths.Count == 0)
            {
                // 全部解决（或本就无冲突）：仍保留操作条——merge/rebase 完成或中止前按钮不消失（用户要求）
                rootVisualElement.Add(new Label(I18n.L(I18n.Keys.Merge3AllResolved)));
                rootVisualElement.Add(BuildOperationBar());
                return;
            }

            // 文件条
            fileList = new ListView(conflictPaths, 22, () => new Label(), (el, i) =>
            {
                ((Label)el).text = conflictPaths[i];
                ((Label)el).style.paddingLeft = 4;
            });
            fileList.style.maxHeight = 90;
            fileList.selectionChanged += items =>
            {
                var first = items.FirstOrDefault() as string;
                if (first != null) SelectFile(conflictPaths.IndexOf(first));
            };
            rootVisualElement.Add(fileList);

            // Base | Ours | Theirs 三栏（S1-3：矩阵 U3。此前 blobs.Base 已加载但被 out _ 丢弃）
            var split = new TwoPaneSplitView(0, 180, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1f;
            oursLabel = new Label { name = "ours-label", enableRichText = true };
            theirsLabel = new Label { name = "theirs-label", enableRichText = true };
            baseLabel = new Label { name = "base-label", enableRichText = true };
            oursLabel.style.paddingTop = 4;
            oursLabel.style.paddingLeft = 4;
            oursLabel.style.paddingRight = 4;
            theirsLabel.style.paddingTop = 4;
            theirsLabel.style.paddingLeft = 4;
            theirsLabel.style.paddingRight = 4;
            baseLabel.style.paddingTop = 4;
            baseLabel.style.paddingLeft = 4;
            baseLabel.style.paddingRight = 4;
            oursLabel.style.whiteSpace = WhiteSpace.Normal;
            theirsLabel.style.whiteSpace = WhiteSpace.Normal;
            baseLabel.style.whiteSpace = WhiteSpace.Normal;
            // Base 是共同祖先参考，非待选终态：弱化其视觉权重（JetBrains 亦以次要样式呈现 base）
            baseLabel.style.color = new Color(0.62f, 0.62f, 0.62f, 1f);
            var basePane = WrapLabel("merge3-base-pane", baseLabel, I18n.L(I18n.Keys.Merge3Base));
            var oursPane = WrapLabel("merge3-ours-pane", oursLabel, rebaseMode ? I18n.L(I18n.Keys.Merge3Theirs) : I18n.L(I18n.Keys.Merge3Yours));
            var theirsPane = WrapLabel("merge3-theirs-pane", theirsLabel, rebaseMode ? I18n.L(I18n.Keys.Merge3Yours) : I18n.L(I18n.Keys.Merge3Theirs));
            split.Add(basePane);
            split.Add(oursPane);
            split.Add(theirsPane);
            rootVisualElement.Add(split);

            // S2-7：逐块抉择按钮面板（块模式才填充内容；始终创建以免切换时重建整个 UI）
            blockButtonsPanel = new VisualElement();
            blockButtonsPanel.name = "merge3-block-buttons";
            blockButtonsPanel.style.display = DisplayStyle.None;
            blockButtonsPanel.style.paddingLeft = 4;
            blockButtonsPanel.style.paddingRight = 4;
            rootVisualElement.Add(blockButtonsPanel);

            // 操作条（Accept/导航 + Abort/Continue；空态也保留以便反悔）
            rootVisualElement.Add(BuildOperationBar());
        }

        /// <summary>操作条：Accept Yours/Theirs + ‹› 导航 + Abort（merge/rebase 通吃）+ rebase 时 Continue。</summary>
        private VisualElement BuildOperationBar()
        {
            var ops = new VisualElement();
            ops.style.flexDirection = FlexDirection.Row;
            ops.style.paddingTop = 4;
            // 注意：rebase 时 Ours/Theirs 标签对调，按钮语义随标签（"Accept Ours" 操作对应当前侧）
            var acceptOurs = new Button(() => Accept(GitCheckoutSide.Ours)) { text = I18n.L(I18n.Keys.Merge3AcceptOurs) };
            var acceptTheirs = new Button(() => Accept(GitCheckoutSide.Theirs)) { text = I18n.L(I18n.Keys.Merge3AcceptTheirs) };
            var prev = new Button(() => Navigate(-1)) { text = "‹" };
            var next = new Button(() => Navigate(1)) { text = "›" };
            ops.Add(prev);
            ops.Add(next);
            ops.Add(acceptOurs);
            ops.Add(acceptTheirs);
            // S2-7：逐块模式开关（整侧接受是粗粒度，逐块才够细——JetBrains
            // MergeThreesideViewer.java:301-397 语义）。持久化用户偏好。
            var blockBtn = new Button(ToggleBlockMode) { text = I18n.L(I18n.Keys.Merge3BlockWriteBack) };
            blockBtn.name = "btn-block-mode";
            blockBtn.tooltip = I18n.L(I18n.Keys.Merge3BlockWriteBack);
            blockBtn.style.marginLeft = 8;
            ops.Add(blockBtn);
            var spacer = new Label("    ");
            ops.Add(spacer);
            // M3 冲突流程控制：Abort（merge/rebase 通吃）+ rebase 冲突可 Continue
            var abort = new Button(AbortOperation) { text = I18n.L(I18n.Keys.MergeAbort) };
            ops.Add(abort);
            if (rebaseMode)
            {
                var cont = new Button(ContinueRebase) { text = I18n.L(I18n.Keys.RebaseContinue) };
                ops.Add(cont);
            }
            return ops;
        }

        private void AbortOperation()
        {
            if (session == null) return;
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MergeAbort),
                    I18n.L(I18n.Keys.MergeAbortConfirm), I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                if (rebaseMode) session.RebaseAbort();
                else session.MergeAbort();
                onResolved?.Invoke();
                Close();
            }
            catch (Exception ex) { headerLabel.text = ex.Message; }
        }

        private void ContinueRebase()
        {
            if (session == null) return;
            try
            {
                session.RebaseContinue();
                onResolved?.Invoke();
                Close();
            }
            catch (Exception ex) { headerLabel.text = ex.Message; }
        }

        private static VisualElement WrapLabel(string name, Label label, string title)
        {
            var pane = new VisualElement();
            pane.name = name;
            var titleLabel = new Label(title);
            titleLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            titleLabel.style.paddingLeft = 4;
            label.style.flexGrow = 1f;
            pane.Add(titleLabel);
            pane.Add(label);
            return pane;
        }

        private void SelectFile(int index)
        {
            if (index < 0 || index >= conflictPaths.Count) return;
            currentPath = conflictPaths[index];
            loading = true;
            headerLabel.text = string.Format(I18n.L(I18n.Keys.Merge3File), currentPath)
                + (rebaseMode ? "   " + I18n.L(I18n.Keys.Merge3RebaseSwapNote) : "");
            if (fileList != null) fileList.SetSelectionWithoutNotify(new[] { index });

            var me = this;
            var sessionCopy = session;
            var pathCopy = currentPath;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    // S1-4：保留 hasOurs/hasTheirs（原先是 out _ 丢弃）——
                    // 删除侧冲突（对侧 stage 不存在）需要据此在 UI 呈现并用正确动作解决，
                    // 否则用户看到空侧还以为是自己那边内容为空。
                    var blobs = sessionCopy.LoadConflictBlobs(pathCopy, out var hasOurs, out var hasTheirs);
                    ctx?.Post(_ => me.ShowBlobs(pathCopy, blobs, hasOurs, hasTheirs), null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => { loading = false; error = ex.Message; headerLabel.text = error; }, null);
                }
            });
        }

        private void ShowBlobs(string path, GitSession.ConflictBlobs blobs)
        {
            ShowBlobs(path, blobs, true, true);
        }

        private void ShowBlobs(string path, GitSession.ConflictBlobs blobs, bool hasOurs, bool hasTheirs)
        {
            if (path != currentPath) return;
            cache[path] = blobs;
            loading = false;
            if (oursLabel == null || theirsLabel == null || baseLabel == null) return;

            // 词级高亮：对 ours↔theirs 行做逐行配对（DiffRows 风格）；两侧文本 + 行级底色由 label 样式承担
            oursLabel.text = BuildSideText(blobs.Ours ?? string.Empty, blobs.Theirs ?? string.Empty, sideIsOurs: true);
            theirsLabel.text = BuildSideText(blobs.Ours ?? string.Empty, blobs.Theirs ?? string.Empty, sideIsOurs: false);

            baseLabel.text = BuildBaseText(blobs.Base);

            // S2-7：逐块模式。冲突标记只存在于工作区文本，故此处读文件后解析。
            if (blockMode)
            {
                string worktree = null;
                try
                {
                    var full = System.IO.Path.Combine(session.ProjectPath,
                        path.Replace('/', System.IO.Path.DirectorySeparatorChar));
                    if (System.IO.File.Exists(full)) worktree = System.IO.File.ReadAllText(full);
                }
                catch { worktree = null; }
                BuildBlockView(worktree);
                return;
            }

            // S1-4：删除侧冲突（某侧 stage 不存在）不能只显示空文本，那会被误读为该侧内容为空
            var deletedNotice = new System.Text.StringBuilder();
            if (!hasOurs) deletedNotice.Append(I18n.L(I18n.Keys.Merge3SideDeletedOurs)).Append("  ");
            if (!hasTheirs) deletedNotice.Append(I18n.L(I18n.Keys.Merge3SideDeletedTheirs));
            if (deletedNotice.Length > 0)
                headerLabel.text = deletedNotice.ToString();
        }

        /// <summary>Base 栏文本：有共同祖先则原文呈现，无则占位提示（空白会被误读为「base 内容为空」）。</summary>
        public static string BuildBaseText(string baseContent)
        {
            return baseContent != null
                ? DiffRichText.BuildPlainLine(baseContent)
                : I18n.L(I18n.Keys.Merge3BaseEmpty);
        }

        /// <summary>把一侧文本按"与对侧的词级差异"染成 rich text：ours 侧染删除、theirs 侧染新增。</summary>
        private static string BuildSideText(string ours, string theirs, bool sideIsOurs)
        {
            var linesO = SplitLines(ours);
            var linesT = SplitLines(theirs);
            var sb = new System.Text.StringBuilder();
            var count = Math.Max(linesO.Count, linesT.Count);
            for (var i = 0; i < count; i++)
            {
                var lo = i < linesO.Count ? linesO[i] : string.Empty;
                var lt = i < linesT.Count ? linesT[i] : string.Empty;
                if (sideIsOurs)
                {
                    if (lo == lt) sb.Append(DiffRichText.BuildPlainLine(lo));
                    else
                    {
                        var wr = WordDiff.Compare(lo, lt);
                        sb.Append(wr != null
                            ? DiffRichText.BuildDeletedLine(wr.OldFragments, lo)
                            : DiffRichText.WrapDeleted(lo));
                    }
                }
                else
                {
                    if (lo == lt) sb.Append(DiffRichText.BuildPlainLine(lt));
                    else
                    {
                        var wr = WordDiff.Compare(lo, lt);
                        sb.Append(wr != null
                            ? DiffRichText.BuildAddedLine(wr.NewFragments, lt)
                            : DiffRichText.WrapAdded(lt));
                    }
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        private static List<string> SplitLines(string text)
        {
            return new List<string>(text.Split(new[] { "\r\n", "\n", "\r" },
                StringSplitOptions.None));
        }

        private void Navigate(int delta)
        {
            if (conflictPaths.Count == 0 || currentPath == null) return;
            var idx = conflictPaths.IndexOf(currentPath);
            SelectFile((idx + delta + conflictPaths.Count) % conflictPaths.Count);
        }

        /// <summary>S2-7：切换逐块模式（持久化偏好；切走后重解析当前文件）。</summary>
        private void ToggleBlockMode()
        {
            blockMode = !blockMode;
            EditorPrefs.SetBool(PrefBlockMode, blockMode);
            ReloadCurrentFile();
        }

        /// <summary>重新加载当前文件（模式切换 / 写回后刷新）。</summary>
        private void ReloadCurrentFile()
        {
            if (string.IsNullOrEmpty(currentPath))
            {
                BuildUI();
                return;
            }
            SelectFile(conflictPaths.IndexOf(currentPath));
        }

        /// <summary>
        /// S2-7：解析当前文件的冲突块并建 UI。
        /// 有冲突标记 → 逐块渲染（每块 Ours/Base/Theirs 三按钮 + 已选标记）；
        /// 无标记（如删除侧冲突，工作区内容无标记）→ 回落整侧文案，不让用户卡在空面板。
        /// </summary>
        private void BuildBlockView(string worktreeText)
        {
            blockSections = null;
            blockChoices = null;
            if (oursLabel == null || theirsLabel == null) return;

            if (string.IsNullOrEmpty(worktreeText) || !ConflictParser.HasConflict(worktreeText))
            {
                oursLabel.text = DiffRichText.BuildPlainLine(worktreeText ?? string.Empty);
                theirsLabel.text = string.Empty;
                baseLabel.text = string.Empty;
                headerLabel.text = I18n.L(I18n.Keys.Merge3BlockPending);
                if (blockButtonsPanel != null) blockButtonsPanel.style.display = DisplayStyle.None;
                return;
            }

            blockSections = ConflictParser.Parse(worktreeText);
            // null = 未决：若预填 Ours，进度条会显示"全部已决"，
            // 用户根本没看过的块也被当成决过了
            blockChoices = new List<ConflictSide?>();
            foreach (var sec in blockSections)
                blockChoices.Add(sec.Kind == ConflictSectionKind.Conflict ? (ConflictSide?)null : null);

            RenderBlocks();
            RenderBlockButtons();
            if (blockButtonsPanel != null) blockButtonsPanel.style.display = DisplayStyle.Flex;
        }

        /// <summary>S2-7：逐块抉择按钮面板（ChooseBlock 的唯一入口）。</summary>
        private void RenderBlockButtons()
        {
            if (blockSections == null || blockChoices == null || blockButtonsPanel == null) return;
            blockButtonsPanel.Clear();
            var blockIdx = 0;
            foreach (var sec in blockSections)
            {
                if (sec.Kind != ConflictSectionKind.Conflict) continue;
                var idx = blockIdx;
                blockIdx++;

                var row = new VisualElement();
                row.style.flexDirection = FlexDirection.Row;
                row.style.alignItems = Align.Center;
                row.style.paddingTop = 1;
                row.style.paddingBottom = 1;
                var title = new Label("block " + (blockIdx));
                title.style.width = 60;
                title.style.unityFontStyleAndWeight = FontStyle.Bold;
                row.Add(title);

                row.Add(MakeBlockButton(idx, ConflictSide.Ours, "Ours", sec.Ours.Count));
                if (sec.Base.Count > 0)
                    row.Add(MakeBlockButton(idx, ConflictSide.Base, "Base", sec.Base.Count));
                row.Add(MakeBlockButton(idx, ConflictSide.Theirs, "Theirs", sec.Theirs.Count));

                var state = new Label(blockChoices[idx].HasValue
                    ? "→ " + blockChoices[idx].Value
                    : I18n.L(I18n.Keys.Merge3BlockPending));
                state.style.color = new Color(0.6f, 0.6f, 0.65f, 1f);
                row.Add(state);
                blockButtonsPanel.Add(row);
            }
        }

        private Button MakeBlockButton(int index, ConflictSide side, string caption, int lineCount)
        {
            var btn = new Button(() => ChooseBlock(index, side))
            {
                text = caption + " (" + lineCount + ")",
            };
            btn.style.marginRight = 4;
            if (blockChoices != null && blockChoices[index].HasValue && blockChoices[index].Value == side)
                btn.style.unityFontStyleAndWeight = FontStyle.Bold;
            return btn;
        }

        private void RenderBlocks()
        {
            if (blockSections == null || blockChoices == null || oursLabel == null) return;
            var sb = new System.Text.StringBuilder();
            var blockIdx = 0;
            foreach (var sec in blockSections)
            {
                if (sec.Kind != ConflictSectionKind.Conflict)
                {
                    foreach (var l in sec.Lines) sb.Append(DiffRichText.BuildPlainLine(l)).Append('\n');
                    continue;
                }
                var chosen = blockChoices[blockIdx];
                blockIdx++;
                sb.Append("── block ").Append(blockIdx).Append(" → ")
                  .Append(chosen.HasValue ? chosen.Value.ToString() : I18n.L(I18n.Keys.Merge3BlockPending))
                  .Append(" ──\n");
                foreach (var l in sec.Ours) sb.Append(DiffRichText.BuildPlainLine("  ours   " + l)).Append('\n');
                foreach (var l in sec.Base) sb.Append(DiffRichText.BuildPlainLine("  base   " + l)).Append('\n');
                foreach (var l in sec.Theirs) sb.Append(DiffRichText.BuildPlainLine("  theirs " + l)).Append('\n');
            }
            oursLabel.text = sb.ToString();
            theirsLabel.text = string.Empty;
            baseLabel.text = string.Empty;

            // 进度只数真正决过的块（null = 未决）——若把默认值算作已决，
            // 进度会永远是满的，用户在写回前看不出还有块没看
            var decided = blockChoices.Count(c => c.HasValue);
            headerLabel.text = string.Format(I18n.L(I18n.Keys.Merge3BlockProgress),
                decided, blockChoices.Count);
        }

        /// <summary>S2-7：对第 index 个冲突块做抉择并重渲染。</summary>
        private void ChooseBlock(int index, ConflictSide side)
        {
            if (blockChoices == null || index < 0 || index >= blockChoices.Count) return;
            blockChoices[index] = side;
            RenderBlocks();
            RenderBlockButtons();
        }

        /// <summary>
        /// S2-7：写回解决结果 = Resolve（按块抉择） → 写工作区 → git add → 移出冲突列表。
        /// 未决的块按 Ours 处理（与 ConflictParser.Resolve 的缺省一致），
        /// 但会先弹确认列出未决块数——不让用户漏看任何一块。
        /// </summary>
        private void WriteBlockResolution()
        {
            if (session == null || string.IsNullOrEmpty(currentPath) || blockSections == null) return;
            var undecided = blockChoices.Count(c => !c.HasValue);
            if (undecided > 0 && !EditorUtility.DisplayDialog(I18n.L(I18n.Keys.Merge3BlockWriteBack),
                    string.Format(I18n.L(I18n.Keys.Merge3BlockUndecided), undecided),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                var full = System.IO.Path.Combine(session.ProjectPath,
                    currentPath.Replace('/', System.IO.Path.DirectorySeparatorChar));
                // Resolve 需要非空列表：未决块按 Ours 填入（与对话框告知一致）
                var filled = new List<ConflictSide>();
                foreach (var c in blockChoices) filled.Add(c ?? ConflictSide.Ours);
                var resolved = ConflictParser.Resolve(blockSections, filled);
                System.IO.File.WriteAllText(full, resolved);
                session.Stage(new[] { currentPath });
                conflictPaths.Remove(currentPath);
                cache.Remove(currentPath);
                currentPath = null;
                blockSections = null;
                blockChoices = null;
                if (conflictPaths.Count == 0)
                {
                    headerLabel.text = rebaseMode
                        ? I18n.L(I18n.Keys.Merge3AllResolvedRebase)
                        : I18n.L(I18n.Keys.Merge3AllResolvedMerge);
                    oursLabel.text = "";
                    theirsLabel.text = "";
                    onResolved?.Invoke();
                    BuildUI();
                    return;
                }
                SelectFile(0);
            }
            catch (Exception ex)
            {
                headerLabel.text = ex.Message;
            }
        }

        private void Accept(GitCheckoutSide side)
        {
            if (session == null || string.IsNullOrEmpty(currentPath)) return;
            try
            {
                // rebase 模式标签已对调（BuildUI），这里按实际语义传递：rebase 时按钮文字侧=Merge3Yours 对应的
                // 实际操作仍是 checkout --ours/--theirs（git 语义），标签对调只影响展示文案。
                session.AcceptConflictSide(currentPath, side);
                // 重新加载：该文件已解决 → 从列表移除
                conflictPaths.Remove(currentPath);
                cache.Remove(currentPath);
                currentPath = null;
                if (conflictPaths.Count == 0)
                {
                    // 全部解决 → 提示继续 merge/rebase 或完成；通知主窗口刷新（勾选树+状态）
                    headerLabel.text = rebaseMode
                        ? I18n.L(I18n.Keys.Merge3AllResolvedRebase)
                        : I18n.L(I18n.Keys.Merge3AllResolvedMerge);
                    oursLabel.text = "";
                    theirsLabel.text = "";
                    if (baseLabel != null) baseLabel.text = "";
                    onResolved?.Invoke();
                    return;
                }
                SelectFile(0);
            }
            catch (Exception ex)
            {
                headerLabel.text = ex.Message;
            }
        }
    }
}