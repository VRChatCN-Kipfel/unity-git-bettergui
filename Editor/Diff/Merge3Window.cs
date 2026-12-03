using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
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
        private string error = string.Empty;
        private bool rebaseMode;
        private bool mergeMode;
        private bool busy;
        private bool fileReady;
        private int fileRequest;
        private Button acceptOurs;
        private Button acceptTheirs;
        private Button blockModeButton;
        private Action onReviewMerge;
        private Label oursLabel;
        private Label theirsLabel;
        private Label baseLabel;
        private Label headerLabel;
        private ListView fileList;
        private Action<GitSession.ConflictSnapshot> onStateChanged;

        // ---- S2-7 逐块模式状态 ----
        private const string PrefBlockMode = "kf.gitui.merge3.blockMode";
        private bool blockMode;
        /// <summary>当前文件的冲突块解析结果（块模式；null = 未解析/非块模式）。</summary>
        private List<ConflictParser.Section> blockSections;
        /// <summary>每个冲突块的抉择（索引与 blockSections 中 Conflict 段一一对应；null = 未决）。</summary>
        private List<ConflictSide?> blockChoices;
        private string blockInput;
        /// <summary>逐块抉择按钮容器（块模式才显示）。</summary>
        private VisualElement blockButtonsPanel;

        public static void Open(GitSession session)
        {
            Open(session, null);
        }

        public static void Open(GitSession session, Action onResolved)
        {
            Open(session, null, _ => onResolved?.Invoke(), null);
        }

        internal static void Open(GitSession session, string preferredPath,
            Action<GitSession.ConflictSnapshot> onStateChanged, Action onReviewMerge)
        {
            if (session == null) return;
            var window = GetWindow<Merge3Window>(true, I18n.L(I18n.Keys.Merge3Title));
            window.minSize = new Vector2(740, 420);
            window.Show();
            window.FocusToFront();
            if (window.busy) return;
            var previousPath = window.session == session ? window.currentPath : null;
            window.session = session;
            window.onStateChanged = onStateChanged;
            window.onReviewMerge = onReviewMerge;
            window.blockMode = EditorPrefs.GetBool(PrefBlockMode, false);
            window.Reload(preferredPath ?? previousPath);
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

        private double lastStaleCheck;
        private bool polling;

        private void Reload(string preferredPath) => RunResolution(null, preferredPath);

        private void ApplySnapshot(GitSession.ConflictSnapshot snapshot, string preferredPath, int nextIndex)
        {
            conflictPaths = SortByDirectory(snapshot.ConflictPaths);
            mergeMode = snapshot.InMerge;
            rebaseMode = snapshot.InRebase;
            currentPath = null;
            fileReady = false;
            BuildUI();
            if (conflictPaths.Count == 0) return;

            var preferred = preferredPath?.Replace('\\', '/');
            var index = preferred == null ? -1 : conflictPaths.FindIndex(path => path.Replace('\\', '/') == preferred);
            SelectFile(index >= 0 ? index : Math.Min(nextIndex, conflictPaths.Count - 1));
        }

        private void ShowError(string message)
        {
            error = message;
            headerLabel.text = message;
        }

        private void OnEnable() => BuildUI();

        private async void Update()
        {
            if (session == null || busy || polling || !mergeMode && !rebaseMode && conflictPaths.Count == 0) return;
            var now = EditorApplication.timeSinceStartup;
            if (now - lastStaleCheck < 3) return;
            lastStaleCheck = now;
            var repository = session;
            var request = fileRequest;
            polling = true;
            try
            {
                var snapshot = await Task.Run(repository.LoadConflictSnapshot);
                if (this == null || repository != session || busy || request != fileRequest) return;
                if (snapshot.InMerge == mergeMode && snapshot.InRebase == rebaseMode
                    && SortByDirectory(snapshot.ConflictPaths).SequenceEqual(conflictPaths)) return;
                ApplySnapshot(snapshot, currentPath, 0);
                onStateChanged?.Invoke(snapshot);
            }
            catch (Exception ex)
            {
                if (this != null && repository == session && !busy && request == fileRequest) ShowError(ex.Message);
            }
            finally { polling = false; }
        }

        private void BuildUI()
        {
            rootVisualElement.Clear();
            headerLabel = new Label { name = "merge3-header" };
            headerLabel.style.whiteSpace = WhiteSpace.Normal;
            headerLabel.style.paddingTop = 4;
            headerLabel.style.paddingLeft = 6;
            rootVisualElement.Add(headerLabel);

            if (conflictPaths.Count == 0)
            {
                // 全部解决（或本就无冲突）：仍保留操作条——merge/rebase 完成或中止前按钮不消失（用户要求）
                headerLabel.text = error.Length > 0 ? error : I18n.L(rebaseMode ? I18n.Keys.Merge3AllResolvedRebase
                    : mergeMode ? I18n.Keys.Merge3AllResolvedMerge : I18n.Keys.Merge3NoConflicts);
                rootVisualElement.Add(BuildOperationBar());
                return;
            }

            // 文件条
            fileList = new ListView(conflictPaths, 22, () => new Label(), (el, i) =>
            {
                ((Label)el).text = conflictPaths[i];
                ((Label)el).style.paddingLeft = 4;
            });
            fileList.name = "merge3-files";
            fileList.style.height = Math.Min(88, conflictPaths.Count * 22);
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
            var alternatives = new TwoPaneSplitView(0, 260, TwoPaneSplitViewOrientation.Horizontal) { name = "merge3-alternatives" };
            alternatives.Add(oursPane);
            alternatives.Add(theirsPane);
            split.Add(alternatives);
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

        private VisualElement BuildOperationBar()
        {
            var ops = new VisualElement { name = "merge3-operations" };
            ops.style.flexDirection = FlexDirection.Row;
            ops.style.flexWrap = Wrap.Wrap;
            ops.style.alignItems = Align.Center;
            ops.style.paddingTop = 4;
            if (conflictPaths.Count > 0)
            {
                var previous = new Button(() => Navigate(-1)) { name = "merge3-previous", text = "‹", tooltip = I18n.L(I18n.Keys.NavBack) };
                var next = new Button(() => Navigate(1)) { name = "merge3-next", text = "›", tooltip = I18n.L(I18n.Keys.NavForward) };
                previous.SetEnabled(conflictPaths.Count > 1);
                next.SetEnabled(conflictPaths.Count > 1);
                ops.Add(previous);
                ops.Add(next);
                acceptOurs = new Button(() => Accept(GitCheckoutSide.Ours)) { name = "merge3-accept-ours" };
                acceptTheirs = new Button(() => Accept(GitCheckoutSide.Theirs)) { name = "merge3-accept-theirs" };
                ops.Add(acceptOurs);
                ops.Add(acceptTheirs);
                blockModeButton = new Button(ToggleBlockMode) { name = "btn-block-mode" };
                ops.Add(blockModeButton);
                UpdateFileActions();
            }

            ops.Add(new VisualElement { style = { flexGrow = 1 } });
            ops.Add(new Button(() => Reload(currentPath)) { name = "merge3-refresh", text = I18n.L(I18n.Keys.CommitRefresh) });
            if (mergeMode || rebaseMode)
                ops.Add(new Button(AbortOperation) { name = "merge3-abort", text = I18n.L(I18n.Keys.MergeAbort) });
            if (conflictPaths.Count == 0 && rebaseMode)
                ops.Add(new Button(ContinueRebase) { name = "merge3-continue-rebase", text = I18n.L(I18n.Keys.RebaseContinue) });
            if (conflictPaths.Count == 0 && mergeMode && onReviewMerge != null)
                ops.Add(new Button(() => { onReviewMerge(); Close(); })
                {
                    name = "merge3-review-commit",
                    text = I18n.L(I18n.Keys.Merge3ReviewCommit),
                });
            return ops;
        }

        private void UpdateFileActions(bool hasOurs = true, bool hasTheirs = true)
        {
            acceptOurs.text = hasOurs ? I18n.L(rebaseMode ? I18n.Keys.Merge3AcceptTheirs : I18n.Keys.Merge3AcceptOurs)
                : I18n.L(I18n.Keys.Merge3KeepDeletion, SideTitle(ConflictSide.Ours));
            acceptTheirs.text = hasTheirs ? I18n.L(rebaseMode ? I18n.Keys.Merge3AcceptOurs : I18n.Keys.Merge3AcceptTheirs)
                : I18n.L(I18n.Keys.Merge3KeepDeletion, SideTitle(ConflictSide.Theirs));
            acceptOurs.SetEnabled(fileReady);
            acceptTheirs.SetEnabled(fileReady);
            blockModeButton.text = I18n.L(blockMode ? I18n.Keys.Merge3WholeFile : I18n.Keys.Merge3ChooseBlocks);
            blockModeButton.SetEnabled(fileReady);
        }

        private string SideTitle(ConflictSide side)
        {
            if (side == ConflictSide.Base) return I18n.L(I18n.Keys.Merge3Base);
            var yours = (side == ConflictSide.Ours) != rebaseMode;
            return I18n.L(yours ? I18n.Keys.Merge3Yours : I18n.Keys.Merge3Theirs);
        }

        private void AbortOperation()
        {
            if (session == null || busy || !mergeMode && !rebaseMode) return;
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MergeAbort),
                    I18n.L(I18n.Keys.MergeAbortConfirm), I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            var rebase = rebaseMode;
            RunResolution(repository =>
            {
                if (rebase) repository.RebaseAbort();
                else repository.MergeAbort();
            }, closeWhenComplete: true);
        }

        private void ContinueRebase()
        {
            if (!rebaseMode || conflictPaths.Count != 0) return;
            RunResolution(repository => repository.RebaseContinue(), closeWhenComplete: true);
        }

        private async void RunResolution(Action<GitSession> operation, string preferredPath = null, bool closeWhenComplete = false)
        {
            var repository = session;
            if (repository == null || busy) return;
            var nextIndex = Math.Max(0, conflictPaths.IndexOf(currentPath));
            var previousPath = currentPath;
            busy = true;
            fileRequest++;
            rootVisualElement.SetEnabled(false);
            headerLabel.text = I18n.L(operation == null ? I18n.Keys.Merge3Reading : I18n.Keys.Merge3Applying);
            try
            {
                var result = await Task.Run(() =>
                {
                    string failure = null;
                    try { operation?.Invoke(repository); }
                    catch (Exception ex) { failure = ex.Message; }
                    return (Snapshot: repository.LoadConflictSnapshot(), Failure: failure);
                });
                if (this == null || session != repository) return;
                onStateChanged?.Invoke(result.Snapshot);
                if (closeWhenComplete && result.Failure == null && result.Snapshot.ConflictPaths.Count == 0
                    && !result.Snapshot.InMerge && !result.Snapshot.InRebase)
                {
                    Close();
                    return;
                }
                error = result.Failure ?? "";
                ApplySnapshot(result.Snapshot, result.Failure == null ? preferredPath : previousPath, nextIndex);
                if (result.Failure != null) ShowError(result.Failure);
            }
            catch (Exception ex)
            {
                if (this != null && session == repository) ShowError(ex.Message);
            }
            finally
            {
                if (this != null && session == repository)
                {
                    busy = false;
                    rootVisualElement.SetEnabled(true);
                }
            }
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
            var content = new ScrollView(ScrollViewMode.Vertical);
            content.style.flexGrow = 1;
            content.Add(label);
            pane.Add(content);
            return pane;
        }

        private async void SelectFile(int index)
        {
            if (index < 0 || index >= conflictPaths.Count || session == null) return;
            var path = conflictPaths[index];
            currentPath = path;
            fileReady = false;
            UpdateFileActions();
            blockSections = null;
            blockChoices = null;
            blockButtonsPanel.style.display = DisplayStyle.None;
            oursLabel.text = theirsLabel.text = baseLabel.text = "";
            var heading = I18n.L(I18n.Keys.Merge3FilePosition, index + 1, conflictPaths.Count, path);
            headerLabel.text = heading + " · " + I18n.L(I18n.Keys.Merge3Reading);
            fileList.SetSelectionWithoutNotify(new[] { index });
            var request = ++fileRequest;
            var repository = session;
            var readBlocks = blockMode;
            try
            {
                var data = await Task.Run(() =>
                {
                    var blobs = repository.LoadConflictBlobs(path, out var hasOurs, out var hasTheirs);
                    var fullPath = Path.Combine(repository.Environment.RepositoryPath.ToString(), path);
                    var worktree = readBlocks && File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;
                    return (Blobs: blobs, HasOurs: hasOurs, HasTheirs: hasTheirs, Worktree: worktree);
                });
                if (this == null || request != fileRequest || repository != session) return;
                if (!data.HasOurs && !data.HasTheirs)
                {
                    ShowError(I18n.L(I18n.Keys.Merge3ConflictsGoneExternally));
                    return;
                }
                fileReady = true;
                UpdateFileActions(data.HasOurs, data.HasTheirs);
                var ours = data.Blobs.Ours ?? "";
                var theirs = data.Blobs.Theirs ?? "";
                oursLabel.text = BuildSideText(ours, theirs, sideIsOurs: true);
                theirsLabel.text = BuildSideText(ours, theirs, sideIsOurs: false);
                baseLabel.text = BuildBaseText(data.Blobs.Base);
                headerLabel.text = error.Length == 0 ? heading : error;
                if (!data.HasOurs) headerLabel.text += " · " + I18n.L(rebaseMode ? I18n.Keys.Merge3SideDeletedTheirs : I18n.Keys.Merge3SideDeletedOurs);
                if (!data.HasTheirs) headerLabel.text += " · " + I18n.L(rebaseMode ? I18n.Keys.Merge3SideDeletedOurs : I18n.Keys.Merge3SideDeletedTheirs);
                    if (blockMode && ConflictParser.HasConflict(data.Worktree)) BuildBlockView(data.Worktree);
            }
            catch (Exception ex)
            {
                if (this != null && request == fileRequest && repository == session) ShowError(ex.Message);
            }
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

            blockInput = worktreeText;
            blockSections = ConflictParser.Parse(worktreeText);
            // null = 未决：若预填 Ours，进度条会显示"全部已决"，
            // 用户根本没看过的块也被当成决过了
            blockChoices = blockSections.Where(section => section.Kind == ConflictSectionKind.Conflict)
                .Select(_ => (ConflictSide?)null).ToList();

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

                row.Add(MakeBlockButton(idx, ConflictSide.Ours, SideTitle(ConflictSide.Ours), sec.Ours.Count));
                if (sec.Base.Count > 0)
                    row.Add(MakeBlockButton(idx, ConflictSide.Base, SideTitle(ConflictSide.Base), sec.Base.Count));
                row.Add(MakeBlockButton(idx, ConflictSide.Theirs, SideTitle(ConflictSide.Theirs), sec.Theirs.Count));

                var state = new Label(blockChoices[idx].HasValue
                    ? "→ " + SideTitle(blockChoices[idx].Value)
                    : I18n.L(I18n.Keys.Merge3BlockPending));
                state.style.color = new Color(0.6f, 0.6f, 0.65f, 1f);
                row.Add(state);
                blockButtonsPanel.Add(row);
            }
            var write = new Button(WriteBlockResolution) { name = "merge3-write-blocks", text = I18n.L(I18n.Keys.Merge3BlockWriteBack) };
            write.SetEnabled(blockChoices.All(choice => choice.HasValue));
            blockButtonsPanel.Add(write);
        }

        private Button MakeBlockButton(int index, ConflictSide side, string caption, int lineCount)
        {
            var btn = new Button(() => ChooseBlock(index, side))
            {
                name = "merge3-block-" + index + "-" + side,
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
                  .Append(chosen.HasValue ? SideTitle(chosen.Value) : I18n.L(I18n.Keys.Merge3BlockPending))
                  .Append(" ──\n");
                foreach (var l in sec.Ours) sb.Append(DiffRichText.BuildPlainLine("  " + SideTitle(ConflictSide.Ours) + "   " + l)).Append('\n');
                foreach (var l in sec.Base) sb.Append(DiffRichText.BuildPlainLine("  " + SideTitle(ConflictSide.Base) + "   " + l)).Append('\n');
                foreach (var l in sec.Theirs) sb.Append(DiffRichText.BuildPlainLine("  " + SideTitle(ConflictSide.Theirs) + "   " + l)).Append('\n');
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

        private void WriteBlockResolution()
        {
            if (busy || !fileReady || blockSections == null || blockChoices.Any(choice => !choice.HasValue)) return;
            var path = currentPath;
            var original = blockInput;
            var changedMessage = I18n.L(I18n.Keys.Merge3BlockChanged);
            var resolved = ConflictParser.Resolve(blockSections, blockChoices.Select(choice => choice.Value).ToList());
            RunResolution(repository =>
            {
                var fullPath = Path.Combine(repository.Environment.RepositoryPath.ToString(), path);
                if (!File.Exists(fullPath) || File.ReadAllText(fullPath) != original)
                    throw new InvalidOperationException(changedMessage);
                File.WriteAllText(fullPath, resolved);
                repository.StageConflictResolution(path);
            });
        }

        private void Accept(GitCheckoutSide side)
        {
            if (busy || !fileReady || string.IsNullOrEmpty(currentPath)) return;
            var path = currentPath;
            RunResolution(repository => repository.AcceptConflictSide(path, side));
        }
    }
}
