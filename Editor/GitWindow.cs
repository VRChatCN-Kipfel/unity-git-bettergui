using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;

namespace KF.GitUI
{
    /// <summary>
    /// unity-git-bettergui 主窗口：三栏布局 + JetBrains 管线图谱。
    ///   左（图谱表格：图谱+提交消息同行同格，甬道对应）| 右：上（改动文件列表）+ 下（提交详情）
    /// 图谱管线：GitLogTask -> PermanentLinearGraph(CSR+隐式链) -> GraphLayout(head 栈式 DFS 泳道)
    ///   -> EdgesInRow(逐行在途边) -> RowPrinter(行内元素排序+打印元素) -> GraphTable 自绘。
    /// </summary>
    public class GitWindow : EditorWindow
    {
        private enum WorkspacePage { Changes, History, RepositoryTools }

        [SerializeField] private WorkspacePage activePage;
        private GitSession session;
        private List<GitLogEntry> logEntries = new List<GitLogEntry>();
        private GraphTable graphTable;
        private MultiColumnListView graphList; // S0-1：两列虚拟化列表（契约 (a)）
        /// <summary>图谱浮层（正式实现；几何走线程池，见 GraphOverlay）。</summary>
        private GraphOverlay overlay;
        /// <summary>开关：是否绘制图谱浮层（默认开；关掉只是不画图，消息列不受影响）。</summary>
        private const string PrefGraphOverlay = "kf.gitui.graph.overlay";
        private Label graphStatus;
        private ChangesTree changesTree;
        private Button showParentChangesButton;
        private Label detailText;
        private sealed class WorkspaceRead
        {
            public string Fingerprint;
            public GitStatus Status;
            public GitSession.ConflictSnapshot Conflicts;
            public string DetachedHead;
            public string SelectedPath;
            public (long Length, long WriteTicks) FileStamp;
            public long IndexStamp;
            public bool Requested;
        }

        private Task<WorkspaceRead> workspaceRead;
        private bool workspaceReadRequested;
        private bool wasRendered;
        private double nextWorkspaceRead;
        private string lastFingerprint;
        private string lastWorkspaceError;
        private string measuredWorkingPath;
        private (long Length, long WriteTicks) measuredFileStamp;
        private long measuredIndexStamp;

        [MenuItem("Window/Git/Git Better GUI")]
        public static void Open()
        {
            var w = GetWindow<GitWindow>();
            w.titleContent = new GUIContent(I18n.L(I18n.Keys.WindowTitle));
            w.minSize = new Vector2(900, 500);
            w.Show();
        }

        /// <summary>
        /// S2-12 / 矩阵 B5：BlameWindow 跳转用——聚焦已有的 GitWindow，
        /// 没有则开一个（不新建 session：OnEnable 会自己初始化）。
        /// </summary>
        public static GitWindow FindOrOpen(KF.GitUI.GitSession session)
        {
            var w = GetWindow<GitWindow>();
            w.titleContent = new GUIContent(I18n.L(I18n.Keys.WindowTitle));
            w.minSize = new Vector2(900, 500);
            w.Show();
            return w;
        }

        /// <summary>
        /// 一键 ignore 模板（M4 支柱四）。刻意独立于本窗口：它只碰项目根的 .gitignore，
        /// 不依赖 GitSession/仓库状态，因此 git 缺失或项目未初始化时同样可用。
        /// </summary>
        [MenuItem("Window/Git/Ignore Templates…")]
        public static void OpenIgnoreTemplates()
        {
            IgnoreTemplateWindow.Open();
        }

        /// <summary>
        /// 界面语言（M4 多语言贡献框架）。同样不依赖 GitSession：语言包只影响界面文案。
        /// 菜单路径本身受 Unity 限制无法本地化，窗口内文案可以。
        /// </summary>
        [MenuItem("Window/Git/Language…")]
        public static void OpenLanguage()
        {
            LanguageWindow.Open();
        }


        private void OnEnable()
        {
            if (navHistory == null) navHistory = new NavHistory(); // RebuildUI 不丢历史
            // 语言先于建界面：恢复已保存/系统语言，再按当前语言构建一遍
            I18n.InitFromPreferences();
            I18n.LanguageChanged += OnLanguageChanged;
            CommitDraftFinished += OnCommitDraftFinished;
            RebuildUI();
            EditorApplication.update += OnEditorUpdate;
            ReloadHistory();
        }

        /// <summary>按当前语言重建整个界面（首次启用与语言切换共用同一入口）。</summary>
        private void RebuildUI()
        {
            var summary = msgSummary?.value;
            var description = msgBody?.value;
            var author = authorField?.value;
            var needsIdentity = NeedsCommitIdentity;
            var identityName = commitIdentityName?.value;
            var identityEmail = commitIdentityEmail?.value;
            overlay?.Stop();
            StopSavedNoticePulse();
            rootVisualElement.Clear();
            rootVisualElement.Add(BuildLayout());
            graphTable.ContextActionProvider = ContextProvider;
            msgSummary.SetValueWithoutNotify(summary ?? string.Empty);
            msgBody.SetValueWithoutNotify(description ?? string.Empty);
            authorField.SetValueWithoutNotify(author ?? string.Empty);
            if (needsIdentity)
            {
                commitIdentityName.SetValueWithoutNotify(identityName ?? string.Empty);
                commitIdentityEmail.SetValueWithoutNotify(identityEmail ?? string.Empty);
                commitIdentityEditor.style.display = DisplayStyle.Flex;
            }
            UpdateCommitButton();
        }

        private void OnLanguageChanged()
        {
            if (this == null) return;
            var selected = GetSelectedHistoryCommit();
            RebuildUI();
            OpenRepository(selected);
            Repaint();
        }

        private IEnumerable<IGitContextAction> ContextProvider(int row)
        {
            return BuildCommitContextActions(session, logEntries, row, OnBranchesChanged, msg =>
            {
                ApplyTemplate(msg);
            }, ExportVersionZip);
        }

        // ---- Commit 页逻辑 ---- //

        /// <summary>M3 P1：提交模板/最近消息下拉（GenericMenu：会话最近消息 → git log 最近 → commit.template 文件）。</summary>
        private void ShowMessageTemplateMenu()
        {
            if (session == null || templateBtn == null) return;
            var gm = new GenericMenu();

            // 最近消息：会话内提交优先，git log 兜底
            var recents = new List<string>(sessionMessages);
            try
            {
                foreach (var m in session.RecentMessages(5))
                    if (!recents.Contains(m))
                        recents.Add(m);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] recent messages probe failed: " + ex.Message);
            }
            if (recents.Count > 0)
            {
                gm.AddDisabledItem(new GUIContent(I18n.L(I18n.Keys.CommitRecentMessages)));
                foreach (var m in recents)
                {
                    var msg = m;
                    var label = msg.Replace("\n", " ").Trim();
                    if (label.Length > 40) label = label.Substring(0, 40) + "…";
                    gm.AddItem(new GUIContent(I18n.L(I18n.Keys.CommitRecentMessages) + "/" + label),
                        false, () => ApplyTemplate(msg));
                }
                gm.AddSeparator("");
            }

            // 模板文件
            string template = null;
            try { template = session.LoadCommitTemplate(); }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] commit template probe failed: " + ex.Message);
            }
            if (string.IsNullOrEmpty(template))
            {
                gm.AddDisabledItem(new GUIContent(I18n.L(I18n.Keys.CommitUseTemplate)
                    + "  (" + I18n.L(I18n.Keys.CommitNoTemplate) + ")"));
            }
            else
            {
                gm.AddItem(new GUIContent(I18n.L(I18n.Keys.CommitUseTemplate)),
                    false, () => ApplyTemplate(template));
            }

            var menuRect = new Rect(templateBtn.worldBound.position, templateBtn.worldBound.size);
            gm.DropDown(menuRect);
        }

        /// <summary>把模板/最近消息填入 Commit 编辑器（summary/body 按首个空行切分；有值时仅替换非空部分？——直接整填）。</summary>
        private void ApplyTemplate(string message)
        {
            if (msgSummary == null || msgBody == null) return;
            var parts = message.Split(new[] { "\n\n" }, 2, StringSplitOptions.None);
            msgSummary.SetValueWithoutNotify(parts[0]);
            msgBody.SetValueWithoutNotify(parts.Length > 1 ? parts[1] : "");
            CommitDraftEdited();
        }

        /// <summary>已暂存区勾选：勾选（或取消勾选）已暂存文件 → 取消暂存（Unstage，JetBrains 直觉：勾选框=是否纳入提交）。</summary>
        private void OnStagedTreeToggle(ChangeItem item, bool staged)
        {
            UnstagePaths(item);
        }

        /// <summary>未暂存/未跟踪区勾选：勾选 → 暂存（add）；取消勾选无操作（它本就不在提交内）。</summary>
        private void OnUnstagedTreeToggle(ChangeItem item, bool staged)
        {
            if (!staged) return;
            StagePaths(item);
        }

        private void StagePaths(ChangeItem item)
        {
            var paths = new List<string>();
            if (item.IsDirectory)
            {
                foreach (var en in workingEntries)
                    if (!en.Staged && !en.Ignored && IsUnder(en.path, item.Path))
                        paths.Add(en.path);
            }
            else
            {
                paths.Add(item.OpsPath ?? item.Path);
            }
            if (paths.Count == 0) return;
            RunStatusOp(repository => repository.Stage(paths));
        }

        private void UnstagePaths(ChangeItem item)
        {
            var paths = new List<string>();
            if (item.IsDirectory)
            {
                foreach (var en in workingEntries)
                    if (en.Staged && IsUnder(en.path, item.Path))
                        paths.Add(en.path);
            }
            else
            {
                paths.Add(item.OpsPath ?? item.Path);
            }
            if (paths.Count == 0) return;
            RunStatusOp(repository => repository.Unstage(paths));
        }

        private Task queuedIndexOperation = Task.CompletedTask;
        private int pendingIndexOperations;
        private string keyboardSelectionPath;

        /// <summary>让连续勾选和拖放按发起次序更新同一个 Git 索引。</summary>
        private async void RunStatusOp(Action<GitSession> op)
        {
            var repository = session;
            if (repository == null) return;
            if (selectedWorkingTree?.TogglingWithKeyboard == true) keyboardSelectionPath = selectedWorkingPath;
            pendingIndexOperations++;
            UpdateCommitButton();
            var previous = queuedIndexOperation;
            var next = Task.Run(async () =>
            {
                await previous;
                try { op(repository); return null; }
                catch (Exception ex) { return ex.Message; }
            });
            queuedIndexOperation = next;
            var error = await next;
            pendingIndexOperations--;
            if (this == null || session == null) return;
            UpdateCommitButton();
            if (session == repository && error != null) SetCommitError(error);
            if (pendingIndexOperations == 0) RefreshWorkingStatus();
        }

        private void RefreshWorkingStatus()
        {
            if (session != null) workspaceReadRequested = true;
        }

        private void ApplyWorkingStatus(GitStatus status, bool refreshPreview)
        {
            var entries = status.Entries ?? new List<GitStatusEntry>();
            var changed = workingStatus.Entries == null || !SameWorkingEntries(workingEntries, entries);
            workingStatus = status;
            branchesPanel.SetRepositoryState(historyRefs, workingStatus);
            if (!changed)
            {
                keyboardSelectionPath = null;
                if (refreshPreview && selectedWorkingTree != null)
                    workingDiff.SetFile(session, selectedWorkingTree.SelectedItem);
                return;
            }

            workingEntries = entries;
            UpdateChangesTab();
            var conflicted = new List<GitStatusEntry>();
            var staged = new List<GitStatusEntry>();
            var unstaged = new List<GitStatusEntry>();
            var untracked = new List<GitStatusEntry>();
            var ignored = new List<GitStatusEntry>();
            foreach (var entry in entries)
            {
                if (entry.Unmerged) conflicted.Add(entry);
                else if (entry.Ignored) ignored.Add(entry);
                else if (entry.Untracked) untracked.Add(entry);
                else if (entry.Staged) staged.Add(entry);
                else unstaged.Add(entry);
            }

            var followKeyboardFocus = activePage == WorkspacePage.Changes && keyboardSelectionPath != null
                && keyboardSelectionPath == selectedWorkingPath
                && (rootVisualElement.focusController?.focusedElement == null || selectedWorkingTree?.ContainsKeyboardFocus == true);
            keyboardSelectionPath = null;
            applyingWorkingStatus = true;
            try
            {
                FillChangesTree(conflictedTree, conflicted, I18n.Keys.CommitNoConflicts);
                FillChangesTree(stagedTree, staged, I18n.Keys.CommitNothingSelectedHint);
                FillChangesTree(unstagedTree, unstaged, I18n.Keys.CommitNoChanges);
                FillChangesTree(untrackedTree, untracked, I18n.Keys.CommitNoUntracked);
                FillChangesTree(ignoredTree, ignored, I18n.Keys.CommitNoIgnored);
            }
            finally { applyingWorkingStatus = false; }
            RestoreWorkingFile(followKeyboardFocus);
            UpdateCommitButton();
        }

        private static bool SameWorkingEntries(List<GitStatusEntry> previous, List<GitStatusEntry> current)
        {
            if (previous.Count != current.Count) return false;
            for (var i = 0; i < current.Count; i++)
            {
                var a = previous[i];
                var b = current[i];
                if (a.path != b.path || a.originalPath != b.originalPath || a.indexStatus != b.indexStatus
                    || a.workTreeStatus != b.workTreeStatus) return false;
            }
            return true;
        }

        private FileDiffPreview workingDiff;
        private ChangesTree selectedWorkingTree;
        private string selectedWorkingPath;
        private bool applyingWorkingStatus;

        private static void FillChangesTree(ChangesTree tree, List<GitStatusEntry> entries, string emptyHint)
        {
            tree.ClearSelectionSilently();
            tree.SetFiles(ChangesTree.BuildFromEntries(entries));
            tree.FitWorkingGroup();
            tree.SetHint(entries.Count == 0 ? I18n.L(emptyHint) : "");
        }

        private IEnumerable<ChangesTree> WorkingTrees()
        {
            yield return conflictedTree;
            yield return stagedTree;
            yield return unstagedTree;
            yield return untrackedTree;
            yield return ignoredTree;
        }

        private void PreviewWorkingFile(ChangesTree source, ChangeItem item)
        {
            if (applyingWorkingStatus || item == null && source != selectedWorkingTree) return;
            selectedWorkingTree = item == null ? null : source;
            selectedWorkingPath = item != null && !item.IsDirectory ? item.OpsPath ?? item.Path : null;
            foreach (var tree in WorkingTrees())
                if (tree != source) tree.ClearSelectionSilently();
            workingDiff.SetFile(session, item);
        }

        private void RestoreWorkingFile(bool followKeyboardFocus)
        {
            if (selectedWorkingPath == null) return;
            foreach (var tree in WorkingTrees())
            {
                if (!tree.RestoreFileSelection(selectedWorkingPath)) continue;
                var moved = tree != selectedWorkingTree;
                selectedWorkingTree = tree;
                workingDiff.SetFile(session, tree.SelectedItem);
                if (moved && followKeyboardFocus) tree.FocusSelectedFile();
                return;
            }
            selectedWorkingPath = null;
            selectedWorkingTree = null;
            workingDiff.SetFile(session, null);
        }

        private void UpdateChangesTab()
        {
            var count = workingEntries.Count(entry => !entry.Ignored);
            tabCommit.text = count > 0 ? I18n.L(I18n.Keys.TabCommitCount, count) : I18n.L(I18n.Keys.TabCommit);
        }

        [Serializable]
        private sealed class CommitMessageDraft
        {
            public string Summary;
            public string Body;
            public string Revision;
        }

        private static readonly HashSet<string> PendingCommits = new HashSet<string>();
        private static event Action<string, string> CommitDraftFinished;
        private string commitDraftKey;
        private string commitDraftRecord;
        private Label commitDraftHint;
        private bool commitDraftRestored;
        private bool CommitIsPending => commitDraftKey != null && PendingCommits.Contains(commitDraftKey);

        private void BindCommitDraft(GitSession repository)
        {
            var paths = Path.GetFullPath(repository.ProjectPath) + "\n"
                + Path.GetFullPath(repository.Environment.RepositoryPath.ToString());
            if (repository.Environment.IsWindows) paths = paths.ToUpperInvariant();
            using var sha = System.Security.Cryptography.SHA256.Create();
            var digest = Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(paths)));
            var key = "kf.gitui.commitDraft." + digest;
            if (key != commitDraftKey)
            {
                commitDraftKey = key;
                commitDraftRecord = SessionState.GetString(key, "");
                var draft = string.IsNullOrEmpty(commitDraftRecord) ? null : JsonUtility.FromJson<CommitMessageDraft>(commitDraftRecord);
                msgSummary.SetValueWithoutNotify(draft?.Summary ?? "");
                msgBody.SetValueWithoutNotify(draft?.Body ?? "");
                commitDraftRestored = draft != null;
            }
            UpdateCommitDraftHint();
            UpdateCommitButton();
        }

        private void PersistCommitDraft()
        {
            if (commitDraftKey == null) return;
            var summary = msgSummary.value ?? "";
            var body = msgBody.value ?? "";
            if (summary.Length == 0 && body.Length == 0)
            {
                SessionState.EraseString(commitDraftKey);
                commitDraftRecord = "";
                return;
            }
            commitDraftRecord = JsonUtility.ToJson(new CommitMessageDraft
            {
                Summary = summary,
                Body = body,
                Revision = Guid.NewGuid().ToString("N"),
            });
            SessionState.SetString(commitDraftKey, commitDraftRecord);
        }

        private void CommitDraftEdited()
        {
            PersistCommitDraft();
            commitDraftRestored = false;
            UpdateCommitDraftHint();
            UpdateCommitButton();
        }

        private void UpdateCommitDraftHint()
        {
            commitDraftHint.style.display = commitDraftRestored ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OnCommitDraftFinished(string key, string consumedRecord)
        {
            if (key != commitDraftKey) return;
            if (consumedRecord != null && consumedRecord == commitDraftRecord)
            {
                commitDraftRecord = "";
                msgSummary.SetValueWithoutNotify("");
                msgBody.SetValueWithoutNotify("");
                commitDraftRestored = false;
                UpdateCommitDraftHint();
            }
            UpdateCommitButton();
        }

        private void UpdateCommitButton()
        {
            if (commitButton == null) return;
            var hasSummary = msgSummary != null && msgSummary.value.Trim().Length > 0;
            // 用户拍板（2026-10）：commit 按钮不在前端拦截——点击后实际校验是否需要变更。
            // 只要求有摘要（无摘要 git 会报 empty commit message；无暂存则点按钮时给出明确提示）。
            var pendingCommit = CommitIsPending;
            commitButton.SetEnabled(hasSummary && session != null && !pendingCommit && !detachedOperation && pendingIndexOperations == 0);
            commitButton.text = I18n.L(pendingCommit ? I18n.Keys.CommitInProgress
                : pendingIndexOperations > 0 ? I18n.Keys.CommitUpdatingSelection
                : NeedsCommitIdentity ? I18n.Keys.CommitIdentitySave : I18n.Keys.CommitButton);
        }

        private static bool UseCommandForCommit => Application.platform == RuntimePlatform.OSXEditor;

        private void SubmitDraftWithKeyboard(KeyDownEvent evt)
        {
            if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
            var modifier = UseCommandForCommit ? evt.commandKey && !evt.ctrlKey : evt.ctrlKey && !evt.commandKey;
            if (!modifier || evt.shiftKey || evt.altKey || activePage != WorkspacePage.Changes) return;
            if (!(evt.target is VisualElement target)) return;
            if (target != msgSummary && target != msgBody && !msgSummary.Contains(target) && !msgBody.Contains(target)) return;
            evt.PreventDefault();
            evt.StopImmediatePropagation();
            if (commitButton.enabledInHierarchy) CommitNow();
        }

        private bool NeedsCommitIdentity => commitIdentityEditor?.style.display.value == DisplayStyle.Flex;

        private async Task RequestCommitIdentity(GitSession committingSession)
        {
            var configured = default(GitUser);
            try
            {
                configured = await Task.Run(committingSession.LoadConfiguredIdentity);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] Could not prefill the repository identity: " + ex.GetType().Name);
            }
            if (this == null || session != committingSession) return;
            commitIdentityName.SetValueWithoutNotify(configured.Name ?? string.Empty);
            commitIdentityEmail.SetValueWithoutNotify(configured.Email);
            commitIdentityEditor.style.display = DisplayStyle.Flex;
            var nextField = string.IsNullOrWhiteSpace(configured.Name) ? commitIdentityName : commitIdentityEmail;
            nextField.schedule.Execute(() =>
            {
                nextField.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(nextField);
                nextField.Focus();
            });
        }

        private VisualElement commitIdentityEditor;
        private TextField commitIdentityName;
        private TextField commitIdentityEmail;

        private VisualElement BuildCommitIdentityEditor()
        {
            var panel = new VisualElement { name = "commit-identity" };
            panel.style.display = DisplayStyle.None;
            panel.style.marginTop = 8;
            var guidance = new Label(I18n.L(I18n.Keys.CommitIdentityDescription));
            guidance.style.whiteSpace = WhiteSpace.Normal;
            panel.Add(guidance);
            commitIdentityName = new TextField(I18n.L(I18n.Keys.CommitIdentityName)) { name = "commit-identity-name" };
            commitIdentityEmail = new TextField(I18n.L(I18n.Keys.CommitIdentityEmail)) { name = "commit-identity-email" };
            panel.Add(commitIdentityName);
            panel.Add(commitIdentityEmail);
            var cancel = new Button(() =>
            {
                panel.style.display = DisplayStyle.None;
                SetCommitError(null);
                UpdateCommitButton();
                commitButton.Focus();
            }) { text = I18n.L(I18n.Keys.DialogCancel) };
            cancel.style.alignSelf = Align.FlexEnd;
            panel.Add(cancel);
            return panel;
        }

        private string savedCommitSummary;
        private string savedCommitId;
        private VisualElement savedCommitPanel;
        private Label savedCommitMessage;
        private Button viewSavedCommit;
        private IVisualElementScheduledItem savedNoticePulse;

        private static Color SavedNoticeColor => EditorGUIUtility.isProSkin
            ? new Color(0.29f, 0.64f, 0.49f) : new Color(0.16f, 0.44f, 0.31f);

        private VisualElement BuildSavedCommitFeedback()
        {
            savedCommitPanel = new VisualElement { name = "commit-saved-feedback" };
            savedCommitPanel.style.marginTop = 8;
            savedCommitPanel.style.paddingLeft = 6;
            savedCommitPanel.style.borderLeftWidth = 3;
            savedCommitPanel.style.borderLeftColor = SavedNoticeColor;
            savedCommitMessage = new Label { name = "commit-saved-message" };
            savedCommitMessage.style.whiteSpace = WhiteSpace.Normal;
            savedCommitMessage.style.unityFontStyleAndWeight = FontStyle.Bold;
            savedCommitPanel.Add(savedCommitMessage);
            viewSavedCommit = new Button(ShowSavedCommit) { name = "commit-view-saved" };
            viewSavedCommit.style.alignSelf = Align.FlexStart;
            savedCommitPanel.Add(viewSavedCommit);
            UpdateSavedCommitFeedback();
            return savedCommitPanel;
        }

        private void UpdateSavedCommitFeedback()
        {
            savedCommitPanel.style.display = savedCommitSummary == null ? DisplayStyle.None : DisplayStyle.Flex;
            savedCommitMessage.text = savedCommitSummary == null ? "" : I18n.L(I18n.Keys.CommitSaved, savedCommitSummary);
            viewSavedCommit.text = savedCommitId == null ? I18n.L(I18n.Keys.TabLog) : I18n.L(I18n.Keys.CommitViewSaved);
        }

        private void StopSavedNoticePulse()
        {
            savedNoticePulse?.Pause();
            savedNoticePulse = null;
            if (savedCommitPanel != null) savedCommitPanel.style.borderLeftColor = SavedNoticeColor;
        }

        private void PulseSavedNotice()
        {
            StopSavedNoticePulse();
            var panel = savedCommitPanel;
            if (activePage != WorkspacePage.Changes || panel.panel == null) return;
            var restingColor = SavedNoticeColor;
            var highlight = EditorGUIUtility.isProSkin ? new Color(0.53f, 0.94f, 0.73f) : new Color(0.10f, 0.61f, 0.40f);
            panel.style.borderLeftColor = highlight;
            var start = EditorApplication.timeSinceStartup;
            savedNoticePulse = panel.schedule.Execute(() =>
            {
                var elapsed = (float)(EditorApplication.timeSinceStartup - start);
                panel.style.borderLeftColor = Color.Lerp(highlight, restingColor, Mathf.Clamp01(elapsed / 0.20f));
                if (elapsed >= 0.20f) StopSavedNoticePulse();
            }).Every(16);
        }

        private async void ShowSavedCommit()
        {
            var repository = session;
            if (repository == null) return;
            var commit = savedCommitId;
            if (commit == null)
            {
                ActivatePage(WorkspacePage.History);
                if (historyRequest == null) RefreshData();
                return;
            }

            if (await SelectCommitWhenReady(commit)) return;
            if (this == null || repository != session || savedCommitId != commit) return;
            if (graphFilterRevision != null) SetGraphFilter(null);
            else RefreshData();
            if (!await SelectCommitWhenReady(commit) && this != null && repository == session && savedCommitId == commit)
                SetCommitError(I18n.L(I18n.Keys.CommitSavedHistoryUnavailable));
        }

        private void SetCommitError(string message)
        {
            if (commitError == null) return;
            commitError.text = message ?? string.Empty;
        }

        private async void CommitNow()
        {
            var committingSession = session;
            if (committingSession == null || commitDraftKey == null || CommitIsPending || detachedOperation || pendingIndexOperations > 0) return;
            var enteredSummary = msgSummary.value;
            var summary = enteredSummary.Trim();
            if (summary.Length == 0) return;

            var body = msgBody.value ?? string.Empty;
            var amend = optAmend.value;
            var signoff = optSignoff.value;
            var noVerify = optNoVerify.value;
            var author = authorField?.value.Trim();
            var includeTrackedChanges = optCommitAll.value;
            var savingIdentity = NeedsCommitIdentity;
            var identity = default(GitUser);
            if (savingIdentity)
            {
                identity = new GitUser(commitIdentityName.value, commitIdentityEmail.value);
                if (!GitSession.IsValidCommitIdentity(identity))
                {
                    SetCommitError(I18n.L(I18n.Keys.CommitIdentityInvalid));
                    return;
                }
            }
            var focusAtSubmit = rootVisualElement.focusController?.focusedElement;
            var submittedWithButtonFocus = focusAtSubmit == commitButton;
            PersistCommitDraft();
            var draftKey = commitDraftKey;
            var submittedRecord = commitDraftRecord;
            PendingCommits.Add(draftKey);
            UpdateCommitButton();
            SetCommitError("");
            savedCommitSummary = null;
            savedCommitId = null;
            StopSavedNoticePulse();
            UpdateSavedCommitFeedback();

            (GitSession.CommitFailureKind? Failure, string CommitId) result;
            var saved = false;
            var consumedDraft = false;
            try
            {
                if (savingIdentity)
                {
                    await Task.Run(() => committingSession.SaveCommitIdentity(identity));
                    if (this == null || session != committingSession) return;
                    commitIdentityEditor.style.display = DisplayStyle.None;
                }
                result = await Task.Run(() =>
                {
                    var failure = committingSession.CommitWorkingChanges(summary, body, amend, signoff,
                        noVerify, author, includeTrackedChanges, out var commitId);
                    return (failure, commitId);
                });
                saved = !result.Failure.HasValue;
            }
            catch (Exception ex)
            {
                if (this == null || session != committingSession) return;
                var message = ex.Message;
                switch (GitSession.ClassifyCommitFailure(message))
                {
                    case GitSession.CommitFailureKind.Pinentry:
                        message += "\n" + I18n.L(I18n.Keys.CommitPinentryHint);
                        break;
                    case GitSession.CommitFailureKind.GpgSign:
                        message += "\n" + I18n.L(I18n.Keys.CommitGpgHint);
                        break;
                    case GitSession.CommitFailureKind.MissingIdentity:
                        await RequestCommitIdentity(committingSession);
                        if (savingIdentity && this != null && session == committingSession)
                            SetCommitError(message);
                        return;
                }
                SetCommitError(message);
                RefreshWorkingStatus();
                return;
            }
            finally
            {
                consumedDraft = saved && SessionState.GetString(draftKey, "") == submittedRecord;
                if (consumedDraft) SessionState.EraseString(draftKey);
                PendingCommits.Remove(draftKey);
                CommitDraftFinished?.Invoke(draftKey, consumedDraft ? submittedRecord : null);
            }

            if (this == null || session != committingSession) return;
            if (result.Failure.HasValue)
            {
                SetCommitError(I18n.L(result.Failure == GitSession.CommitFailureKind.ConflictInProgress
                    ? I18n.Keys.CommitConflictInProgress : I18n.Keys.CommitNothingStaged));
                RefreshWorkingStatus();
                return;
            }

            if (!sessionMessages.Contains(summary)) sessionMessages.Insert(0, summary);
            savedCommitSummary = summary;
            savedCommitId = result.CommitId;
            UpdateSavedCommitFeedback();
            PulseSavedNotice();

            var currentFocus = rootVisualElement.focusController?.focusedElement;
            if (consumedDraft && activePage == WorkspacePage.Changes
                && (currentFocus == focusAtSubmit || currentFocus == null && submittedWithButtonFocus))
                viewSavedCommit.Focus();
            UpdateCommitButton();
            RefreshWorkingStatus();
            RefreshData();
        }

        // ---- 文件/目录语境右键 ---- //

        private static bool IsUnder(string path, string dir)
        {
            return !string.IsNullOrEmpty(path) && path.Replace('\\', '/').StartsWith(dir + "/", StringComparison.Ordinal);
        }

        /// <summary>
        /// 文件/目录语境右键动作（JetBrains Git.Stage.Tree.Menu 裁剪版）：
        /// 文件 = Stage/Unstage（按当前暂存态）+ Revert(discard)/Open/Copy Path；
        /// 目录 = Stage All/Unstage All（递归）+ Revert(discard)/Open/Copy Path；
        /// readOnly（提交详情树）= 仅 Open/Copy Path。
        /// </summary>
        public static IEnumerable<IGitContextAction> BuildFileContextActions(GitSession session,
            ChangeItem item, IReadOnlyList<GitStatusEntry> entries, bool readOnly, Action onMutated)
        {
            if (item == null) yield break;

            var paths = new List<string>();
            if (item.IsDirectory)
            {
                if (entries != null)
                {
                    foreach (var en in entries)
                        if (!en.Ignored && IsUnder(en.path, item.Path))
                            paths.Add(en.path);
                }
            }
            else
            {
                paths.Add(item.OpsPath ?? item.Path);
            }

            if (!readOnly)
            {
                if (item.IsDirectory)
                {
                    var anyStaged = false;
                    var anyCanStage = false;
                    if (entries != null)
                    {
                        foreach (var en in entries)
                        {
                            if (en.Ignored || !IsUnder(en.path, item.Path)) continue;
                            if (en.Staged) anyStaged = true;
                            else if (en.WorkTreeStatus != GitFileStatus.None || en.Untracked) anyCanStage = true;
                        }
                    }
                    var dirPaths = paths;
                    yield return new DelegateAction("stage.all", I18n.L(I18n.Keys.MenuStageAll),
                        () => RunFlow(() => session?.Stage(dirPaths), onMutated)) { Enabled = anyCanStage };
                    yield return new DelegateAction("unstage.all", I18n.L(I18n.Keys.MenuUnstageAll),
                        () => RunFlow(() => session?.Unstage(dirPaths), onMutated)) { Enabled = anyStaged };
                }
                else
                {
                    var staged = item.IsStaged;
                    var single = paths;
                    if (!staged)
                        yield return new DelegateAction("stage", I18n.L(I18n.Keys.MenuStage),
                            () => RunFlow(() => session?.Stage(single), onMutated));
                    else
                        yield return new DelegateAction("unstage", I18n.L(I18n.Keys.MenuUnstage),
                            () => RunFlow(() => session?.Unstage(single), onMutated));
                }
                var discardPaths = paths;
                var display = item.IsDirectory
                    ? I18n.L(I18n.Keys.MenuDiscardCount, discardPaths.Count)
                    : (item.OpsPath ?? item.Path);
                yield return new DelegateAction("discard", I18n.L(I18n.Keys.MenuRevertFile),
                    () => PromptDiscard(session, discardPaths, display, onMutated));
                yield return GitContextSeparator.Instance;
            }

            yield return new DelegateAction("open", I18n.L(I18n.Keys.MenuOpen),
                () => OpenFile(session, item));
            yield return new DelegateAction("copy.path", I18n.L(I18n.Keys.MenuCopyPath),
                () => GUIUtility.systemCopyBuffer = (item.OpsPath ?? item.Path));
            // M3 P2：Blame（工作区文件；目录无意义；未跟踪文件 git blame 会 fatal "no such path in HEAD" → 禁用并提示）
            if (!readOnly && !item.IsDirectory && session != null)
            {
                var blamePath = item.OpsPath ?? item.Path;
                var untracked = item.Entry.HasValue && item.Entry.Value.Untracked;
                yield return new DelegateAction("blame", I18n.L(I18n.Keys.MenuBlame),
                    () => BlameWindow.Open(session, blamePath))
                {
                    Enabled = !untracked,
                };
            }
        }

        private static void RunFlow(Action op, Action onMutated)
        {
            try
            {
                op();
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void PromptDiscard(GitSession session, IReadOnlyList<string> paths, string display, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuRevertFile),
                    I18n.L(I18n.Keys.MenuDiscardConfirm, display),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            RunFlow(() => session?.Discard(paths), onMutated);
        }

        private static void CompareWithBranch(GitSession session, GitLogEntry e)
        {
            if (session == null) return;
            CompareWindow.Open(session, e.CommitID);
        }

        private FileDiffPreview historyDiff;
        private GitLogEntry displayedHistoryCommit;
        private string historyFilePath;
        private string historyFileParent;
        private int historyDetailsRequest;
        private bool populatingHistoryTree;

        private void OpenCommitFileDiff(ChangeItem item) => PreviewHistoryFile(item, openInWindow: true);

        private void PreviewHistoryFile(ChangeItem item, bool openInWindow = false, bool? useWorkingCopy = null)
        {
            if (populatingHistoryTree) return;
            historyFilePath = item != null && !item.IsDirectory ? item.OpsPath ?? item.Path : null;
            historyFileParent = historyFilePath == null ? null : item.ComparisonParent;
            historyDiff.SetHistoricalFile(session, displayedHistoryCommit, item, openInWindow, useWorkingCopy);
        }

        private void SetDisplayedHistoryCommit(GitLogEntry commit)
        {
            if (commit.CommitID != displayedHistoryCommit.CommitID)
            {
                historyFilePath = null;
                historyFileParent = null;
                historyDiff.SetHistoricalFile(session, commit, null);
            }
            displayedHistoryCommit = commit;
            historyDetailsRequest++;
        }

        private void PopulateHistoryTree(Action populate, bool restoreSelection = true)
        {
            populatingHistoryTree = true;
            try
            {
                changesTree.ClearSelectionSilently();
                populate();
            }
            finally { populatingHistoryTree = false; }
            if (restoreSelection) RestoreHistoryFile();
        }

        private void RestoreHistoryFile()
        {
            if (historyFilePath == null) return;
            if (changesTree.RestoreFileSelection(historyFilePath, historyFileParent))
                PreviewHistoryFile(changesTree.SelectedItem);
            else PreviewHistoryFile(null);
        }

        private string GetHistoricalFileVersion(ChangeItem item) => FileDiffPreview.HistoricalFileVersion(displayedHistoryCommit, item);

        private void CompareHistoryFileWithWorkingCopy(ChangeItem item)
        {
            var path = item.OpsPath ?? item.Path;
            if (changesTree.RestoreFileSelection(path, item.ComparisonParent))
                PreviewHistoryFile(changesTree.SelectedItem, useWorkingCopy: true);
        }

        private async void SaveHistoricalFile(ChangeItem item)
        {
            var source = session;
            var version = GetHistoricalFileVersion(item);
            if (source == null || exportingVersion || version == null) return;

            var path = item.OpsPath ?? item.Path;
            var name = Path.GetFileName(path);
            var extension = Path.GetExtension(name);
            var stem = Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrEmpty(stem))
            {
                stem = name;
                extension = "";
            }
            var title = I18n.L(item.DeletedInHistory ? I18n.Keys.HistorySaveDeletedFileCopy : I18n.Keys.HistorySaveFileCopy);
            var project = new DirectoryInfo(source.ProjectPath);
            var destination = EditorUtility.SaveFilePanel(title, project.Parent?.FullName ?? project.FullName,
                stem + "-" + version.Substring(0, Math.Min(7, version.Length)), extension.TrimStart('.'));
            if (string.IsNullOrEmpty(destination)) return;
            await SaveHistoricalFileTo(source, version, path, destination);
        }

        private Task SaveHistoricalFileTo(GitSession source, string version, string path, string destination)
        {
            return WriteHistoryExport(destination, () => source.SaveHistoricalFileCopy(version, path, destination),
                I18n.L(I18n.Keys.HistorySavingFile, Path.GetFileName(path)), singleFile: true);
        }

        private async void RestoreHistoricalAsset(ChangeItem item)
        {
            var source = session;
            var revision = GetHistoricalFileVersion(item);
            var path = item?.OpsPath ?? item?.Path;
            if (source == null || exportingVersion || revision == null || path == null) return;

            exportingVersion = true;
            exportedVersionPath = null;
            restoredAssetPath = null;
            versionExportMessage = I18n.L(I18n.Keys.HistoryRestoringAsset, Path.GetFileName(path), revision.Substring(0, 7));
            UpdateVersionExportControls();
            try
            {
                using var restore = await Task.Run(() => HistoricalAssetRestore.Prepare(source, revision, path));
                if (this == null || session != source) return;
                var existing = AssetDatabase.GUIDToAssetPath(restore.AssetGuid);
                var pathComparison = source.Environment.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!string.IsNullOrEmpty(existing) && !string.Equals(existing, restore.AssetPath, pathComparison))
                    throw new IOException(I18n.L(I18n.Keys.HistoryRestoreGuidConflict, existing));

                // Publish both files on the editor thread before Unity can refresh its asset database.
                restore.Publish();
                restoredAssetPath = restore.AssetPath;
                exportedVersionPath = restore.FullPath;
                versionExportMessage = I18n.L(I18n.Keys.HistoryRestoredAsset, restore.AssetPath);
            }
            catch (Exception ex)
            {
                versionExportMessage = I18n.L(I18n.Keys.HistoryRestoreFailed) + "\n" + ex.Message;
            }
            finally
            {
                exportingVersion = false;
                if (this != null) UpdateVersionExportControls();
            }
            if (this == null || session != source || restoredAssetPath == null) return;
            AssetDatabase.ImportAsset(restoredAssetPath);
            RefreshWorkingStatus();
            if (historyFilePath == path && GetHistoricalFileVersion(changesTree.SelectedItem) == revision)
                PreviewHistoryFile(changesTree.SelectedItem);
        }

        private IEnumerable<IGitContextAction> HistoryFileActions(ChangeItem item)
        {
            if (item == null) yield break;
            if (!item.IsDirectory)
            {
                yield return new DelegateAction("history.compare", I18n.L(I18n.Keys.ChangesPreviewOpen), () => OpenCommitFileDiff(item));
                yield return new DelegateAction("history.compareWorking", I18n.L(I18n.Keys.HistoryPreviewCompareWorking),
                    () => CompareHistoryFileWithWorkingCopy(item))
                {
                    Enabled = session != null && GetHistoricalFileVersion(item) != null,
                };
                var saveLabel = item.DeletedInHistory ? I18n.Keys.HistorySaveDeletedFileCopy : I18n.Keys.HistorySaveFileCopy;
                yield return new DelegateAction("history.saveFileCopy", I18n.L(saveLabel), () => SaveHistoricalFile(item))
                {
                    Enabled = !exportingVersion && GetHistoricalFileVersion(item) != null,
                };
                var path = item.OpsPath ?? item.Path;
                if (GetHistoricalFileVersion(item) != null && HistoricalAssetRestore.CanOffer(session, path))
                    yield return new DelegateAction("history.restoreAsset", I18n.L(I18n.Keys.HistoryRestoreAsset),
                        () => RestoreHistoricalAsset(item)) { Enabled = !exportingVersion };
                yield return new DelegateAction("history.openWorking", I18n.L(I18n.Keys.HistoryOpenWorkingFile), () => OpenFile(session, item))
                {
                    Enabled = session != null && File.Exists(Path.Combine(session.Environment.RepositoryPath.ToString(), path)),
                };
            }
            yield return new DelegateAction("copy.path", I18n.L(I18n.Keys.MenuCopyPath),
                () => GUIUtility.systemCopyBuffer = item.OpsPath ?? item.Path);
        }

        /// <summary>整文件新增视图（root 提交 / 未跟踪文件双击）：读工作区内容为全 New 行。</summary>
        private static List<DiffRow> BuildUntrackedRows(GitSession session, string path)
        {
            var full = System.IO.Path.Combine(session.ProjectPath, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            var lines = new List<string>();
            if (System.IO.File.Exists(full))
                lines = new List<string>(System.IO.File.ReadAllLines(full));
            var df = new DiffFile { OldPath = string.Empty, NewPath = path, IsNew = true };
            var hunk = new DiffHunk { OldStart = 0, OldCount = 0, NewStart = 1, NewCount = lines.Count };
            for (var i = 0; i < lines.Count; i++)
                hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.New, Content = lines[i], LineNumber = i + 1 });
            df.Hunks.Add(hunk);
            return DiffRows.Build(new List<DiffFile> { df }, 0);
        }

        /// <summary>M3：双击文件联动（ChangesTree.ItemChosen）——HEAD vs 工作区 单文件 diff → DiffViewer。</summary>
        private void OpenFileDiff(ChangeItem item) => OpenFileDiff(item, EditorPrefs.GetString(PrefDiffWhitespace, nameof(GitDiffTask.WhitespaceMode.Default)));

        /// <summary>忽略空白持久化键（S2-5，照开关总则：默认值明确）。</summary>
        private const string PrefDiffWhitespace = "kf.gitui.diff.whitespace";

        private void OpenFileDiff(ChangeItem item, string whitespaceRaw)
        {
            if (session == null || item == null || item.IsDirectory) return;
            var path = item.OpsPath ?? item.Path;
            var isUntracked = item.Entry.HasValue && item.Entry.Value.Untracked;
            var sessionCopy = session;
            var title = "HEAD vs " + path;
            var ctx = System.Threading.SynchronizationContext.Current;
            var mode = System.Enum.TryParse(whitespaceRaw, out GitDiffTask.WhitespaceMode m) ? m : GitDiffTask.WhitespaceMode.Default;

            // S2-5：策略变更后关闭旧窗口、用新策略重新打开（每次新建窗口是项目既有做法，
            // 避免就地刷新带来的 rows/diffOutput/hunkDiff 三处状态不一致）
            System.Action<GitDiffTask.WhitespaceMode> reloader = newMode =>
            {
                EditorPrefs.SetString(PrefDiffWhitespace, newMode.ToString());
                ctx?.Post(_ =>
                {
                    var existing = Resources.FindObjectsOfTypeAll<DiffViewer>()
                        .FirstOrDefault(w => w.currentFilePath == path && w.titleContent.text == title);
                    existing?.Close();
                    OpenFileDiff(item, newMode.ToString());
                }, null);
            };

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    List<DiffRow> rows;
                    string output;
                    if (isUntracked)
                    {
                        // 未跟踪文件：git diff 无输出 → 整文件"新增"视图（读工作区内容）
                        output = null;
                        rows = BuildUntrackedRows(sessionCopy, path);
                    }
                    else
                    {
                        // git diff HEAD -- path（工作区含未暂存+暂存合并视图；S2-5 起带忽略空白策略）
                        var task = GitDiffTask.WorktreeForPath(sessionCopy.Platform, "HEAD",
                                GitDiffTask.JoinPaths(new[] { path }), mode)
                            .Configure(sessionCopy.Platform.ProcessManager);
                        output = task.RunSynchronously();
                        rows = new List<DiffRow>();
                        if (task.Successful && !string.IsNullOrEmpty(output))
                            rows = DiffRows.Build(UnifiedDiffParser.Parse(output));
                    }
                    // worktreeMode=true：hunk 级 Stage/Revert 可用
                    ctx?.Post(_ => DiffViewer.Open(sessionCopy, title, output, rows, true, RefreshWorkingStatus, reloader), null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => Debug.LogWarning("[gitui] open diff failed: " + ex.Message), null);
                }
            });
        }

        private static void PromptCreateTag(GitSession session, GitLogEntry e, Action onMutated)
        {
            var name = PromptDialog.Show(I18n.L(I18n.Keys.MenuCreateTag),
                I18n.L(I18n.Keys.CreateTagPrompt), e.ShortID);
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                session.CreateTag(name.Trim(), e.CommitID, name.Trim());
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void OpenFile(GitSession session, ChangeItem item)
        {
            var opsPath = item.OpsPath ?? item.Path;
            if (string.IsNullOrEmpty(opsPath) || session == null) return;
            EditorUtility.OpenWithDefaultApp(Path.Combine(session.Environment.RepositoryPath.ToString(), opsPath));
        }

        private void OnBranchesChanged()
        {
            RefreshWorkingStatus();
            RefreshData();
        }

        /// <summary>
        /// 提交语境右键动作（JetBrains Git.Log.ContextMenu 裁剪版）：
        /// Copy Hash / Copy Summary | New Branch… / Compare with Branch… / Create Tag… | Reset…(软/混/硬) | Revert Commit…/Checkout…
        /// 静态可测：session/log 输入，onMutated 在变更成功后回调（窗口负责刷新）。
        /// </summary>
        public static IEnumerable<IGitContextAction> BuildCommitContextActions(GitSession session,
            List<GitLogEntry> log, int row, Action onMutated)
        {
            return BuildCommitContextActions(session, log, row, onMutated, null);
        }

        public static IEnumerable<IGitContextAction> BuildCommitContextActions(GitSession session,
            List<GitLogEntry> log, int row, Action onMutated, Action<string> onUncommittedMessage,
            Action<GitLogEntry> onVersionExport = null)
        {
            if (session == null || log == null || row < 0 || row >= log.Count) yield break;
            var e = log[row];

            yield return new DelegateAction("copy.hash", I18n.L(I18n.Keys.MenuCopyHash),
                () => GUIUtility.systemCopyBuffer = e.CommitID);
            yield return new DelegateAction("copy.summary", I18n.L(I18n.Keys.MenuCopySummary),
                () => GUIUtility.systemCopyBuffer = e.Summary);
            if (onVersionExport != null)
                yield return new DelegateAction("export.version.zip", I18n.L(I18n.Keys.ExportVersionZip),
                    () => onVersionExport(e));
            yield return GitContextSeparator.Instance;
            yield return new DelegateAction("new.branch", I18n.L(I18n.Keys.MenuNewBranch),
                () => PromptNewBranch(session, e, onMutated));
            yield return new DelegateAction("compare.branch", I18n.L(I18n.Keys.MenuCompareBranch),
                () => CompareWithBranch(session, e));
            yield return new DelegateAction("tag.create", I18n.L(I18n.Keys.MenuCreateTag),
                () => PromptCreateTag(session, e, onMutated));
            yield return GitContextSeparator.Instance;
            // M3：撤销提交（Uncommit，JetBrains 语义：仅 HEAD 提交启用）
            yield return new DelegateAction("uncommit", I18n.L(I18n.Keys.MenuUncommit),
                () => ConfirmUncommit(session, e, onMutated, onUncommittedMessage))
            {
                Enabled = row == 0, // 仅顶行（HEAD）可撤销；JetBrains isHeadCommit
            };
            yield return new DelegateAction("reset.soft", ResetPath(I18n.Keys.MenuResetSoft),
                () => ConfirmReset(session, e, GitResetMode.Soft, onMutated));
            yield return new DelegateAction("reset.mixed", ResetPath(I18n.Keys.MenuResetMixed),
                () => ConfirmReset(session, e, GitResetMode.Mixed, onMutated));
            yield return new DelegateAction("reset.hard", ResetPath(I18n.Keys.MenuResetHard),
                () => ConfirmReset(session, e, GitResetMode.Hard, onMutated));
            yield return GitContextSeparator.Instance;
            yield return new DelegateAction("revert", I18n.L(I18n.Keys.MenuRevert),
                () => ConfirmRevert(session, e, onMutated));
            yield return new DelegateAction("checkout", I18n.L(I18n.Keys.MenuCheckout),
                () => ConfirmCheckout(session, e, onMutated));
            // M3 P2：Cherry-Pick（冲突走 3-way；非 HEAD 分支右键场景任意行可挑）
            yield return new DelegateAction("cherrypick", I18n.L(I18n.Keys.MenuCherryPick, e.ShortID),
                () => ConfirmCherryPick(session, e, onMutated));
        }

        private GitLogEntry versionToExport;
        private bool exportingVersion;
        private string versionExportMessage;
        private string exportedVersionPath;
        private string restoredAssetPath;
        private bool exportedSingleFile;
        private Button exportVersionButton;
        private Label versionExportStatus;
        private Button revealVersionButton;

        private void SelectVersionForExport(GitLogEntry entry)
        {
            versionToExport = entry;
            UpdateVersionExportControls();
        }

        private void UpdateVersionExportControls()
        {
            exportVersionButton.style.display = string.IsNullOrEmpty(versionToExport.CommitID)
                ? DisplayStyle.None : DisplayStyle.Flex;
            exportVersionButton.SetEnabled(!exportingVersion);
            historyDiff?.UpdateSaveFileAvailability(exportingVersion);
            revealVersionButton.text = I18n.L(restoredAssetPath != null ? I18n.Keys.HistoryRevealRestoredAsset
                : exportedSingleFile ? I18n.Keys.HistoryRevealSavedFile : I18n.Keys.ExportVersionZipReveal);
            versionExportStatus.text = versionExportMessage ?? string.Empty;
            versionExportStatus.style.display = string.IsNullOrEmpty(versionExportMessage)
                ? DisplayStyle.None : DisplayStyle.Flex;
            revealVersionButton.style.display = string.IsNullOrEmpty(exportedVersionPath)
                ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private async void ExportVersionZip(GitLogEntry entry)
        {
            var exportingSession = session;
            if (exportingVersion || exportingSession == null || string.IsNullOrEmpty(entry.CommitID)) return;

            var project = new DirectoryInfo(exportingSession.ProjectPath);
            var destination = EditorUtility.SaveFilePanel(I18n.L(I18n.Keys.ExportVersionZip),
                project.Parent?.FullName ?? project.FullName, project.Name + "-" + entry.ShortID, "zip");
            if (string.IsNullOrEmpty(destination)) return;
            var replaceExisting = File.Exists(destination);
            await WriteHistoryExport(destination, () => exportingSession.ExportVersionZip(entry.CommitID, destination, replaceExisting),
                I18n.L(I18n.Keys.ExportVersionZipInProgress, entry.ShortID), singleFile: false);
        }

        private async Task WriteHistoryExport(string destination, Action write, string progressText, bool singleFile)
        {
            if (exportingVersion) return;
            exportingVersion = true;
            exportedVersionPath = null;
            restoredAssetPath = null;
            versionExportMessage = progressText;
            UpdateVersionExportControls();
            try
            {
                await Task.Run(write);
                exportedVersionPath = destination;
                exportedSingleFile = singleFile;
                var success = singleFile ? I18n.Keys.HistorySavedFile : I18n.Keys.ExportVersionZipDone;
                versionExportMessage = I18n.L(success, Path.GetFileName(destination));
            }
            catch (Exception ex)
            {
                var failure = singleFile ? I18n.Keys.HistorySaveFileFailed : I18n.Keys.ExportVersionZipFailed;
                var detail = singleFile && ex is IOException && File.Exists(destination)
                    ? I18n.L(I18n.Keys.HistorySaveChooseNewName) : ex.Message;
                versionExportMessage = I18n.L(failure) + "\n" + detail;
            }
            finally
            {
                exportingVersion = false;
                if (this != null) UpdateVersionExportControls();
            }
        }

        private VisualElement BuildVersionExportControls()
        {
            var controls = new VisualElement();
            controls.style.paddingTop = 4;
            controls.style.paddingLeft = 6;
            controls.style.paddingRight = 6;
            exportVersionButton = new Button(() => ExportVersionZip(versionToExport))
            {
                name = "export-version-zip",
                text = I18n.L(I18n.Keys.ExportVersionZip),
                tooltip = I18n.L(I18n.Keys.ExportVersionZipHint),
            };
            exportVersionButton.style.alignSelf = Align.FlexStart;
            controls.Add(exportVersionButton);
            versionExportStatus = new Label { name = "version-export-status" };
            versionExportStatus.style.whiteSpace = WhiteSpace.Normal;
            controls.Add(versionExportStatus);
            revealVersionButton = new Button(() =>
            {
                var asset = restoredAssetPath != null ? AssetDatabase.LoadMainAssetAtPath(restoredAssetPath) : null;
                if (asset != null) EditorGUIUtility.PingObject(asset);
                else if (!string.IsNullOrEmpty(exportedVersionPath)) EditorUtility.RevealInFinder(exportedVersionPath);
            })
            {
                name = "history-export-reveal",
                text = I18n.L(I18n.Keys.ExportVersionZipReveal),
            };
            revealVersionButton.style.alignSelf = Align.FlexStart;
            controls.Add(revealVersionButton);
            SelectVersionForExport(default);
            return controls;
        }

        private static void ConfirmCherryPick(GitSession session, GitLogEntry e, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuCherryPick, e.ShortID),
                    I18n.L(I18n.Keys.MenuCherryPickConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.CherryPick(e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmUncommit(GitSession session, GitLogEntry e, Action onMutated,
            Action<string> onUncommittedMessage)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuUncommit),
                    I18n.L(I18n.Keys.MenuUncommitConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                var message = session.Uncommit();
                onUncommittedMessage?.Invoke(message);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        /// <summary>DropdownMenu 子菜单路径："Reset…/Soft"（'/' 分段自动嵌套）。</summary>
        private static string ResetPath(string modeKey)
        {
            return I18n.L(I18n.Keys.MenuReset) + "/" + I18n.L(modeKey);
        }

        private static void PromptNewBranch(GitSession session, GitLogEntry e, Action onMutated)
        {
            var name = PromptDialog.Show(I18n.L(I18n.Keys.MenuNewBranch),
                I18n.L(I18n.Keys.MenuNewBranchPrompt, e.ShortID), "");
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                session.NewBranch(name.Trim(), e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmReset(GitSession session, GitLogEntry e, GitResetMode mode, Action onMutated)
        {
            var msg = I18n.L(I18n.Keys.MenuResetConfirm, e.ShortID, ModeText(mode));
            if (mode == GitResetMode.Hard)
                msg += "\n\n" + I18n.L(I18n.Keys.MenuResetHardWarn);
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuReset), msg,
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.ResetTo(e.CommitID, mode);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmRevert(GitSession session, GitLogEntry e, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuRevert),
                    I18n.L(I18n.Keys.MenuRevertConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.RevertCommit(e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmCheckout(GitSession session, GitLogEntry e, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuCheckout),
                    I18n.L(I18n.Keys.MenuCheckoutConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.Checkout(e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static string ModeText(GitResetMode m)
        {
            switch (m)
            {
                case GitResetMode.Soft: return I18n.L(I18n.Keys.MenuResetSoft);
                case GitResetMode.Mixed: return I18n.L(I18n.Keys.MenuResetMixed);
                case GitResetMode.Hard: return I18n.L(I18n.Keys.MenuResetHard);
                default: return m.ToString();
            }
        }

        private static void ErrorDialog(Exception ex)
        {
            Debug.LogWarning("[gitui] op failed: " + ex);
            EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuOpFailedTitle), ex.Message, I18n.L(I18n.Keys.DialogOk));
        }


        private void ReloadHistory() => OpenRepository();

        private void OpenRepository(string preferredCommit = null)
        {
            if (initializingProject)
            {
                ShowSetup(I18n.Keys.SetupTitle, I18n.L(I18n.Keys.SetupStarting));
                return;
            }

            historyRequest?.Cancel();
            historyRequest = null;
            historyRefresh = null;
            workspaceRead = null;
            workspaceReadRequested = false;
            session?.Dispose();
            session = null;
            try
            {
                session = GitSession.Open(GitIgnoreTemplateLibrary.ProjectRoot());
                BindCommitDraft(session);
                lastFingerprint = null;
                lastWorkspaceError = null;
                measuredWorkingPath = null;
                historyRefs = new List<GitSession.GitRefInfo>();
                workingStatus = default;
                stagedTree.SetHint(I18n.L(I18n.Keys.LoadingChanges));
                unstagedTree.SetHint(I18n.L(I18n.Keys.LoadingChanges));
                logEntries = new List<GitLogEntry>();
                historyHasMore = false;
                branchesPanel.Bind(session, OnBranchesChanged);
                nestedPanel.Bind(session);
                graphFilterRevision = EditorPrefs.GetString(PrefGraphFilter, string.Empty);
                if (graphFilterRevision.Length == 0) graphFilterRevision = null;
                UpdateFilterButton();
                setupPanel.style.display = DisplayStyle.None;
                repositoryContent.style.display = DisplayStyle.Flex;
                RefreshWorkingStatus();
                if (activePage == WorkspacePage.RepositoryTools) RefreshNested();
                historyRefresh = ReadHistoryAsync(preferredCommit: preferredCommit);
            }
            catch (GitSession.RepositoryNotFoundException)
            {
                ShowProjectSetup();
            }
            catch (GitSession.GitUnavailableException)
            {
                ShowSetup(I18n.Keys.SetupGitTitle, I18n.L(I18n.Keys.SetupGitDescription),
                    I18n.Keys.SetupInstallGit, () => Application.OpenURL("https://git-scm.com/downloads"), showRetry: true);
            }
            catch (Exception ex)
            {
                session?.Dispose();
                session = null;
                ShowSetup(I18n.Keys.SetupFailed, ex.Message, showRetry: true);
                Debug.LogWarning("[gitui] " + ex);
            }
        }

        private VisualElement repositoryContent;
        private VisualElement setupPanel;
        private Button firstVersionButton;
        private bool initializingProject;

        private void ShowSetup(string title, string description, string actionLabel = null, Action action = null,
            bool showRetry = false, bool showImport = false)
        {
            repositoryContent.style.display = DisplayStyle.None;
            setupPanel.Clear();
            setupPanel.style.display = DisplayStyle.Flex;

            var heading = new Label(I18n.L(title));
            heading.style.fontSize = 20;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            setupPanel.Add(heading);
            var detail = new Label(description);
            detail.style.whiteSpace = WhiteSpace.Normal;
            detail.style.marginTop = 6;
            detail.style.marginBottom = 12;
            setupPanel.Add(detail);

            var actions = new VisualElement();
            actions.style.flexDirection = FlexDirection.Row;
            if (action != null)
                actions.Add(new Button(action) { name = "setup-primary", text = I18n.L(actionLabel) });
            if (showImport) actions.Add(BuildImportHistoryButton());
            if (showRetry)
                actions.Add(new Button(ReloadHistory) { name = "setup-retry", text = I18n.L(I18n.Keys.SetupRetry) });
            setupPanel.Add(actions);
        }

        private void ShowProjectSetup(string error = null)
        {
            var description = I18n.L(I18n.Keys.SetupDescription);
            if (!string.IsNullOrEmpty(error)) description += "\n\n" + error;
            ShowSetup(I18n.Keys.SetupTitle, description, I18n.Keys.SetupStart, InitializeProject,
                showRetry: true, showImport: true);
        }

        private static Button BuildImportHistoryButton()
        {
            var button = new Button(HistoryImportWindow.Open)
            {
                name = "open-history-import",
                text = I18n.L(I18n.Keys.HistoryImportOpen),
            };
            button.style.flexShrink = 0;
            return button;
        }

        private async void InitializeProject()
        {
            if (initializingProject) return;
            var projectRoot = GitIgnoreTemplateLibrary.ProjectRoot();
            var uiContext = SynchronizationContext.Current;
            initializingProject = true;
            ShowSetup(I18n.Keys.SetupTitle, I18n.L(I18n.Keys.SetupStarting));
            try
            {
                await Task.Run(() => GitSession.InitializeUnityProject(projectRoot, uiContext));
            }
            catch (Exception ex)
            {
                if (this != null) ShowProjectSetup(ex.Message);
                return;
            }
            finally
            {
                initializingProject = false;
            }
            if (this != null)
            {
                activePage = WorkspacePage.Changes;
                RenderActivePage();
                ReloadHistory();
                if (session != null) PrefillFirstVersionTitle();
            }
        }

        private void ReviewFirstVersion()
        {
            ActivatePage(WorkspacePage.Changes);
            PrefillFirstVersionTitle();
        }

        private void PrefillFirstVersionTitle()
        {
            if (string.IsNullOrEmpty(commitDraftRecord) && string.IsNullOrWhiteSpace(msgSummary.value) && string.IsNullOrWhiteSpace(msgBody.value))
            {
                msgSummary.SetValueWithoutNotify(I18n.L(I18n.Keys.FirstVersionSummary));
                UpdateCommitButton();
            }
        }

        private const int HistoryPageSize = 200;
        private List<GitSession.GitRefInfo> historyRefs = new List<GitSession.GitRefInfo>();
        private GitStatus workingStatus;
        private bool historyHasMore;
        private int historyPage;
        private Button loadMoreBtn;
        private Button retryHistoryBtn;
        private CancellationTokenSource historyRequest;
        private Task<bool> historyRefresh;
        private string renderedHistoryFilter;
        private bool applyingHistory;

        private void RefreshData() => historyRefresh = ReadHistoryAsync();

        private void LoadMoreHistory()
        {
            if (historyRequest == null && historyHasMore && graphFilterRevision == renderedHistoryFilter)
                historyRefresh = ReadHistoryAsync(append: true);
        }

        private async Task<bool> ReadHistoryAsync(bool append = false, string preferredCommit = null)
        {
            var repository = session;
            if (repository == null) return false;
            historyRequest?.Cancel();
            var request = new CancellationTokenSource();
            historyRequest = request;
            var token = request.Token;
            var filter = graphFilterRevision;
            var pageNumber = append ? historyPage + 1 : 0;
            if (!append) repository.InvalidateRefs();
            graphStatus.text = I18n.L(I18n.Keys.GraphLoading);
            graphStatus.tooltip = "";
            retryHistoryBtn.style.display = DisplayStyle.None;
            UpdateLoadMoreButton();

            try
            {
                var result = await Task.Run(() =>
                {
                    var refs = repository.LoadRefs();
                    token.ThrowIfCancellationRequested();
                    var validFilter = filter != null && refs.Any(reference => GitSession.ToRevision(reference) == filter)
                        ? filter : null;
                    var page = repository.LoadHistoryPaged(HistoryPageSize, pageNumber, validFilter, token);
                    token.ThrowIfCancellationRequested();
                    return (Refs: refs, Page: page, Filter: validFilter);
                }, token);
                if (this == null || historyRequest != request || repository != session) return false;

                var selected = preferredCommit ?? GetSelectedHistoryCommit();
                graphFilterRevision = renderedHistoryFilter = result.Filter;
                UpdateFilterButton();
                historyRefs = result.Refs;
                historyHasMore = result.Page.HasMore;
                historyPage = pageNumber;
                logEntries = append ? logEntries.Concat(result.Page.Items).ToList() : result.Page.Items;
                applyingHistory = true;
                try
                {
                    BuildGraphPipeline();
                    if (selected != null && FindCommitRow(logEntries, selected) >= 0)
                        SelectCommitById(selected);
                    else
                    {
                        graphList.SetSelectionWithoutNotify(Array.Empty<int>());
                        ClearCommitDetail();
                    }
                }
                finally { applyingHistory = false; }
                branchesPanel.SetRepositoryState(historyRefs, workingStatus);
                if (activePage == WorkspacePage.Changes && firstVersionButton.style.display.value == DisplayStyle.Flex)
                    PrefillFirstVersionTitle();
                return true;
            }
            catch (Exception ex)
            {
                if (this == null || historyRequest != request || repository != session || token.IsCancellationRequested) return false;
                graphStatus.text = I18n.L(I18n.Keys.GraphLoadFailed);
                graphStatus.tooltip = ex.Message;
                retryHistoryBtn.style.display = DisplayStyle.Flex;
                Debug.LogWarning("[gitui] history load failed: " + ex.Message);
                return false;
            }
            finally
            {
                if (historyRequest == request)
                {
                    historyRequest = null;
                    if (this != null) UpdateLoadMoreButton();
                }
                request.Dispose();
            }
        }

        private string GetSelectedHistoryCommit()
        {
            var selectedRow = graphTable?.SelectedRow ?? -1;
            return selectedRow >= 0 && selectedRow < logEntries.Count ? logEntries[selectedRow].CommitID : null;
        }

        private void UpdateLoadMoreButton()
        {
            if (loadMoreBtn == null) return;
            var show = historyHasMore && graphFilterRevision == renderedHistoryFilter;
            loadMoreBtn.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            loadMoreBtn.SetEnabled(show && historyRequest == null);
        }

        private void OnEditorUpdate()
        {
            if (session == null) return;
            var rendered = rootVisualElement.panel != null;
            var now = EditorApplication.timeSinceStartup;
            if (rendered && !wasRendered) nextWorkspaceRead = now;
            wasRendered = rendered;

            // Explicit actions can request a refresh even while the dock tab is detached.
            if (workspaceRead?.IsCompleted == true && (rendered || workspaceReadRequested))
            {
                var completed = workspaceRead;
                workspaceRead = null;
                if (!workspaceReadRequested && pendingIndexOperations == 0 && !CommitIsPending && !detachedOperation)
                    ApplyWorkspaceRead(completed);
            }
            if (workspaceRead != null || pendingIndexOperations > 0 || CommitIsPending || detachedOperation) return;
            if (!workspaceReadRequested && (!rendered || now < nextWorkspaceRead)) return;

            var repository = session;
            var requested = workspaceReadRequested;
            var selectedPath = activePage == WorkspacePage.Changes ? selectedWorkingPath : null;
            workspaceReadRequested = false;
            nextWorkspaceRead = now + 3;
            workspaceRead = Task.Run(() =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var fingerprint = repository.GetFingerprint();
                var status = repository.LoadStatus(timeout.Token);
                return new WorkspaceRead
                {
                    Fingerprint = fingerprint,
                    Status = status,
                    Conflicts = repository.ReadConflictSnapshot(status),
                    DetachedHead = repository.ReadDetachedHead(),
                    SelectedPath = selectedPath,
                    FileStamp = selectedPath != null ? repository.ReadWorkingFileStamp(selectedPath) : default,
                    IndexStamp = selectedPath != null ? repository.ReadIndexStamp() : 0,
                    Requested = requested,
                };
            });
        }

        private void ApplyWorkspaceRead(Task<WorkspaceRead> completed)
        {
            if (completed.IsFaulted || completed.IsCanceled)
            {
                var error = completed.Exception?.GetBaseException().Message ?? I18n.L(I18n.Keys.LoadingChanges);
                if (error != lastWorkspaceError) Debug.LogWarning("[gitui] status refresh failed: " + error);
                if (workingStatus.Entries == null || activePage == WorkspacePage.Changes) SetCommitError(error);
                lastWorkspaceError = error;
                return;
            }

            var result = completed.Result;
            if (lastWorkspaceError != null && commitError.text == lastWorkspaceError) SetCommitError(null);
            lastWorkspaceError = null;
            var refsChanged = !string.IsNullOrEmpty(result.Fingerprint) && lastFingerprint != null && result.Fingerprint != lastFingerprint;
            if (!string.IsNullOrEmpty(result.Fingerprint)) lastFingerprint = result.Fingerprint;
            var previewChanged = result.SelectedPath != null && result.SelectedPath == selectedWorkingPath
                && (measuredWorkingPath != result.SelectedPath || measuredFileStamp != result.FileStamp
                    || measuredIndexStamp != result.IndexStamp || refsChanged);
            if (result.SelectedPath != null)
            {
                measuredWorkingPath = result.SelectedPath;
                measuredFileStamp = result.FileStamp;
                measuredIndexStamp = result.IndexStamp;
            }
            ApplyWorkingStatus(result.Status, result.Requested || previewChanged);
            ApplyConflictBadge(result.Conflicts.ConflictPaths, result.Conflicts.InMerge, result.Conflicts.InRebase);
            UpdateDetachedControls(result.Conflicts.InRebase || result.Conflicts.InMerge ? null : result.DetachedHead);
            if (refsChanged) RefreshData();
        }

        private VisualElement detachedControls;
        private Label detachedStatus;
        private Label detachedError;
        private Button detachedSwitch;
        private string detachedHead;
        private bool detachedOperation;

        private VisualElement BuildDetachedControls()
        {
            var controls = new VisualElement { name = "detached-head" };
            detachedControls = controls;
            controls.style.display = DisplayStyle.None;
            controls.style.paddingLeft = 6;
            controls.style.paddingRight = 6;
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.flexWrap = Wrap.Wrap;
            row.style.alignItems = Align.Center;
            detachedStatus = new Label { name = "detached-head-status" };
            detachedStatus.style.whiteSpace = WhiteSpace.Normal;
            detachedStatus.style.flexGrow = 1;
            row.Add(detachedStatus);
            row.Add(new Button(SaveDetachedBranch) { name = "detached-create-branch", text = I18n.L(I18n.Keys.DetachedSaveBranch) });
            detachedSwitch = new Button(ShowDetachedBranchMenu) { name = "detached-switch-branch", text = I18n.L(I18n.Keys.DetachedSwitchBranch) };
            row.Add(detachedSwitch);
            controls.Add(row);
            detachedError = new Label { name = "detached-head-error" };
            detachedError.style.whiteSpace = WhiteSpace.Normal;
            detachedError.style.color = new Color(0.9f, 0.45f, 0.4f);
            detachedError.style.display = DisplayStyle.None;
            controls.Add(detachedError);
            return controls;
        }

        private void UpdateDetachedControls(string head)
        {
            if (detachedHead != head) SetDetachedError(null);
            detachedHead = head;
            detachedControls.style.display = head == null ? DisplayStyle.None : DisplayStyle.Flex;
            detachedStatus.text = head == null ? "" : I18n.L(I18n.Keys.DetachedStatus, head.Substring(0, 7));
        }

        private void SetDetachedError(string message)
        {
            detachedError.text = message ?? "";
            detachedError.style.display = message == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void SaveDetachedBranch()
        {
            var head = detachedHead;
            if (head == null || detachedOperation) return;
            var branch = PromptDialog.Show(I18n.L(I18n.Keys.DetachedSaveBranch), I18n.L(I18n.Keys.DetachedBranchName), "");
            if (!string.IsNullOrWhiteSpace(branch))
                RunDetachedOperation(head, repository => repository.SaveDetachedHeadAsBranch(head, branch.Trim()));
        }

        private void ShowDetachedBranchMenu()
        {
            var head = detachedHead;
            if (head == null || detachedOperation) return;
            var menu = new GenericMenu();
            var branches = historyRefs.Where(reference => reference.Type == GitSession.RefType.Local).ToList();
            if (branches.Count == 0) menu.AddDisabledItem(new GUIContent(I18n.L(I18n.Keys.DetachedNoBranches)));
            foreach (var branch in branches)
                menu.AddItem(new GUIContent(branch.DisplayName.Replace("/", "∕")), false,
                    () => RunDetachedOperation(head, repository => repository.LeaveDetachedHead(head, branch.DisplayName)));
            var anchor = detachedSwitch.worldBound;
            menu.DropDown(new Rect(anchor.x, anchor.yMax, 0, 0));
        }

        private async void RunDetachedOperation(string head, Action<GitSession> action)
        {
            var repository = session;
            if (repository == null || detachedHead != head || detachedOperation || CommitIsPending || pendingIndexOperations > 0) return;
            detachedOperation = true;
            detachedControls.SetEnabled(false);
            SetDetachedError(null);
            UpdateCommitButton();
            try
            {
                await Task.Run(() => action(repository));
                if (this == null || session != repository) return;
                UpdateDetachedControls(null);
                OnBranchesChanged();
            }
            catch (Exception ex)
            {
                if (this != null && session == repository) SetDetachedError(ex.Message);
            }
            finally
            {
                detachedOperation = false;
                if (this != null)
                {
                    detachedControls.SetEnabled(true);
                    UpdateCommitButton();
                }
            }
        }

        /// <summary>冲突徽标按 merge/rebase 状态刷新（UI 部分，必须在主线程调用）。</summary>
        private void ApplyConflictBadge(List<string> paths, bool inMerge, bool inRebase)
        {
            if (conflictBadge == null) return;
            paths = paths ?? new List<string>();
            // 用户要求：merge/rebase 完成或中止前按钮不消失（含 0 冲突但 process 进行中）
            if (paths.Count > 0 || inMerge || inRebase)
            {
                var label = paths.Count == 0
                    ? I18n.L(inRebase ? I18n.Keys.Merge3RebaseReady : I18n.Keys.Merge3MergeReady)
                    : I18n.L(inRebase ? I18n.Keys.RebaseConflictHint
                        : inMerge ? I18n.Keys.MergeConflictHint : I18n.Keys.ConflictHint, paths.Count);
                conflictBadge.text = label;
                conflictBadge.style.display = DisplayStyle.Flex;
                // 0 冲突 = 已全部解决、等待 commit/continue → 绿色（在途可继续）；仍有冲突 → 红
                conflictBadge.style.backgroundColor = paths.Count > 0
                    ? new Color(0.85f, 0.30f, 0.30f, 1f)
                    : new Color(0.20f, 0.65f, 0.28f, 1f);
                conflictBadge.tooltip = paths.Count > 0 ? string.Join("\n", paths)
                    : inRebase ? I18n.L(I18n.Keys.RebaseInProgress) : I18n.L(I18n.Keys.MergeInProgress);
            }
            else
            {
                conflictBadge.style.display = DisplayStyle.None;
            }
        }

        private void OpenMerge3() => OpenMerge3(null);

        private void OpenMerge3(ChangeItem item)
        {
            var repository = session;
            if (repository == null) return;
            Merge3Window.Open(repository, item?.OpsPath ?? item?.Path, snapshot =>
            {
                if (this == null || session != repository) return;
                ApplyConflictBadge(snapshot.ConflictPaths, snapshot.InMerge, snapshot.InRebase);
                RefreshWorkingStatus();
            }, () => ReviewMergeCommit(repository));
        }

        private async void ReviewMergeCommit(GitSession repository)
        {
            if (this == null || session != repository) return;
            ActivatePage(WorkspacePage.Changes);
            var message = await Task.Run(repository.LoadMergeMessage);
            if (this == null || session != repository || activePage != WorkspacePage.Changes) return;
            if (!string.IsNullOrWhiteSpace(message) && string.IsNullOrWhiteSpace(msgSummary.value))
            {
                var parts = message.Replace("\r\n", "\n").Split(new[] { '\n' }, 2);
                msgSummary.SetValueWithoutNotify(parts[0].Trim());
                if (parts.Length == 2 && string.IsNullOrWhiteSpace(msgBody.value))
                {
                    // Git's merge message can contain commented conflict notes after the summary.
                    var description = parts[1].Split('\n').Where(line => !line.StartsWith("#", StringComparison.Ordinal));
                    msgBody.SetValueWithoutNotify(string.Join("\n", description).Trim());
                }
                CommitDraftEdited();
            }
            msgSummary.schedule.Execute(() =>
            {
                if (activePage != WorkspacePage.Changes) return;
                msgSummary.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(msgSummary);
                msgSummary.Focus();
            });
        }

        private void BuildGraphPipeline()
        {
            var commitIndex = new Dictionary<string, int>();
            for (var i = 0; i < logEntries.Count; i++) commitIndex[logEntries[i].CommitID] = i;

            var pGraph = PermanentLinearGraph.Build(logEntries, commitIndex);
            var layout = GraphLayout.Build(pGraph);
            var eir = EdgesInRow.Build(pGraph);
            var headSet = new HashSet<int>(layout.HeadNodes);
            // S3-3：长边显隐由用户开关决定（关时长边全隐，只留泳道位）
            var printer = RowPrinter.Build(pGraph, layout, eir, headSet, ShowLongEdges);

            var refsByCommit = new Dictionary<string, List<GitSession.GitRefInfo>>(StringComparer.Ordinal);
            foreach (var reference in historyRefs)
            {
                if (!refsByCommit.TryGetValue(reference.CommitId, out var list))
                    refsByCommit[reference.CommitId] = list = new List<GitSession.GitRefInfo>();
                list.Add(reference);
            }

            graphTable.SetData(logEntries, printer, refsByCommit);
            // S0-1：把数据源喂给虚拟化列表（itemsSource 变化会触发 makeItem/bindItem 重建可见行）
            if (graphList != null)
            {
                graphList.itemsSource = logEntries;
                graphList.Rebuild();
            }
            var hasNoVersions = logEntries.Count == 0 && graphFilterRevision == null && historyRefs.Count == 0;
            firstVersionButton.style.display = hasNoVersions ? DisplayStyle.Flex : DisplayStyle.None;
            graphStatus.text = logEntries.Count > 0
                ? I18n.L(I18n.Keys.GraphStatusFormat, logEntries.Count, historyRefs.Count)
                : I18n.L(hasNoVersions ? I18n.Keys.FirstVersionDescription : I18n.Keys.GraphEmpty);
        }

        /// <summary>
        /// 在已加载历史里定位 hash / 短 hash（S4-7，纯函数可断言）。
        /// 返回行号；找不到返回 -1。ref 名（分支/tag）请调用方先经
        /// <see cref="FindRevisionCommitId"/> 解析成 hash 再进来——refs 数据不在
        /// entries 里，且解析需要 git 上下文。
        /// </summary>
        public static int FindCommitRow(List<GitLogEntry> entries, string query)
        {
            if (entries == null || entries.Count == 0 || string.IsNullOrWhiteSpace(query)) return -1;
            var q = query.Trim();

            // 完整 hash 优先，其次短 hash 前缀（大小写不敏感：git hash 十六进制）
            for (var i = 0; i < entries.Count; i++)
            {
                var id = entries[i].CommitID;
                if (string.IsNullOrEmpty(id)) continue;
                if (string.Equals(id, q, StringComparison.OrdinalIgnoreCase)
                    || id.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>
        /// S4-7：Go to hash/ref 弹窗。输入可为完整/短 hash 或 ref 名（分支/tag）。
        /// ref 名先经 git 解析成 hash，再走 FindCommitRow 定位；加载历史里没有则提示。
        /// </summary>
        private void ShowGoToHashOrRef()
        {
            if (session == null || logEntries.Count == 0) return;
            var query = PromptDialog.Show(I18n.L(I18n.Keys.GoToHashOrRef),
                I18n.L(I18n.Keys.GoToHashPrompt), string.Empty);
            if (string.IsNullOrWhiteSpace(query)) return;
            query = query.Trim();

            var hash = query;
            // ref 名（非十六进制或本地查不到）→ 用 git rev-parse 解析（支持 HEAD~2 等）
            var looksLikeHash = System.Linq.Enumerable.All(query, c =>
                (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));
            if (!looksLikeHash || FindCommitRow(logEntries, query) < 0)
            {
                // ResolveRevision 对无效 revision 抛 InvalidOperationException（与 RunOp 同约定）——
                // 这里语义是"解析不了就当找不到"，故接住
                try { hash = session.ResolveRevision(query) ?? query; }
                catch (InvalidOperationException) { /* 落到下方 not-found 提示 */ }
            }

            var row = FindCommitRow(logEntries, hash);
            if (row < 0)
            {
                // 不在已加载历史里（可能在更早分页 / 根本不是本仓 ref）
                EditorUtility.DisplayDialog(I18n.L(I18n.Keys.GoToHashOrRef),
                    string.Format(I18n.L(I18n.Keys.GoToHashNotFound), query),
                    I18n.L(I18n.Keys.DialogOk));
                return;
            }
            graphTable.Select(row);
            graphList?.SetSelectionWithoutNotify(new[] { row });
            ShowCommitDetail(row);
        }

        /// <summary>
        /// speed search 匹配（S3-5 / 矩阵 L22；JetBrains VcsLogSpeedSearch.java:23-73 语义简化）。
        /// 输入累积字符，从 <paramref name="fromRow"/> 起（含）找第一个 commit 的
        /// **summary 或短 hash** 以该串开头（大小写不敏感）的行；找不到返回 -1。
        /// 不循环绕回（与 S2-4 导航一致：绕回会让用户迷路）。
        /// </summary>
        public static int SpeedSearchRow(List<GitLogEntry> entries, string pattern, int fromRow)
        {
            if (entries == null || entries.Count == 0 || string.IsNullOrEmpty(pattern)) return -1;
            var p = pattern.Trim();
            if (p.Length == 0) return -1;
            for (var i = System.Math.Max(0, fromRow); i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null) continue;
                if (!string.IsNullOrEmpty(e.Summary)
                    && e.Summary.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    return i;
                if (!string.IsNullOrEmpty(e.CommitID)
                    && e.CommitID.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>speed search 累积串（S3-5 / L22）。</summary>
        private string speedBuf = string.Empty;
        private double speedLastInput;
        private bool speedTimerHooked;
        /// <summary>超时（秒）：与 JetBrains VcsLogSpeedSearch 超时同量级。</summary>
        private const double SpeedSearchTimeout = 1.2;
        /// <summary>
        /// 导航历史栈（S3-6 / 矩阵 L23 后半；JetBrains VcsLogUiUtil.java:115-123 的 query place 栈）。
        /// 语义与浏览器一致：NavigateTo 压栈并清掉 forward 段；Back/Forward 移动游标但不压栈；
        /// 重复 NavigateTo 同一目标不压（避免"原地跳转"堆满栈）。
        /// 纯数据（string = commit id）→ 可冒烟断言，不碰 UI。
        /// </summary>
        public sealed class NavHistory
        {
            private readonly System.Collections.Generic.List<string> stack = new System.Collections.Generic.List<string>();
            private int cursor = -1;

            /// <summary>当前条目（栈空时 null）。</summary>
            public string Current => cursor >= 0 && cursor < stack.Count ? stack[cursor] : null;
            public bool CanBack => cursor > 0;
            public bool CanForward => cursor >= 0 && cursor < stack.Count - 1;

            /// <summary>跳转到新目标（压栈 + 清 forward 段）。</summary>
            public void NavigateTo(string commitId)
            {
                if (string.IsNullOrEmpty(commitId)) return;
                if (Current == commitId) return; // 原地跳转不压栈
                stack.RemoveRange(cursor + 1, stack.Count - cursor - 1);
                stack.Add(commitId);
                cursor = stack.Count - 1;
            }

            /// <summary>后退；返回新当前项（无法后退返回 null）。</summary>
            public string Back()
            {
                if (!CanBack) return null;
                cursor--;
                return Current;
            }

            /// <summary>前进；返回新当前项（无法前进返回 null）。</summary>
            public string Forward()
            {
                if (!CanForward) return null;
                cursor++;
                return Current;
            }
        }

        private NavHistory navHistory;
        private bool navRestoring;
        private Button navBackBtn;
        private Button navForwardBtn;

        /// <summary>后退到上一个查看过的提交（S3-6 / L23）。</summary>
        private void NavigateBack()
        {
            if (navHistory == null) return;
            var id = navHistory.Back();
            if (id == null) return;
            SelectCommitById(id);
            UpdateNavButtons();
        }

        /// <summary>前进（S3-6 / L23）。</summary>
        private void NavigateForward()
        {
            if (navHistory == null) return;
            var id = navHistory.Forward();
            if (id == null) return;
            SelectCommitById(id);
            UpdateNavButtons();
        }

        /// <summary>
        /// S2-12 / 矩阵 B5：外部（BlameWindow）调用——定位并选中指定 commit。
        /// 找不到返回 false（调用方提示"不在已加载历史里"）。
        /// </summary>
        public bool SelectCommit(string commitId)
        {
            if (string.IsNullOrEmpty(commitId)) return false;
            if (FindCommitRow(logEntries, commitId) < 0) return false;
            ActivatePage(WorkspacePage.History);
            SelectCommitById(commitId);
            return true;
        }

        internal async Task<bool> SelectCommitWhenReady(string commitId)
        {
            var repository = session;
            if (repository == null) return false;
            while (this != null && repository == session && historyRequest != null && historyRefresh != null)
                await historyRefresh;
            return this != null && repository == session && SelectCommit(commitId);
        }

        /// <summary>按 commit id 定位选中（导航用；找不到则不动）。</summary>
        private void SelectCommitById(string commitId)
        {
            var row = FindCommitRow(logEntries, commitId);
            if (row < 0) return;
            navRestoring = true;
            var alreadySelected = graphTable.SelectedRow == row;
            graphTable.Select(row);
            graphList?.SetSelectionWithoutNotify(new[] { row });
            if (activePage == WorkspacePage.History) graphList?.ScrollToItem(row);
            // 图谱改变选区时自行触发详情加载。
            if (alreadySelected) ShowCommitDetail(row);
            navRestoring = false;
            UpdateNavButtons();
        }

        /// <summary>同步前进/后退按钮可用态。</summary>
        private void UpdateNavButtons()
        {
            if (navHistory == null) return;
            navBackBtn?.SetEnabled(navHistory.CanBack);
            navForwardBtn?.SetEnabled(navHistory.CanForward);
        }

        private Label speedStatusLabel;

        /// <summary>speed search 超时清空（挂 EditorApplication.update，无输入 1.2s 后重置）。</summary>
        private void SpeedSearchTick()
        {
            if (speedBuf.Length == 0) return;
            if (EditorApplication.timeSinceStartup - speedLastInput < SpeedSearchTimeout) return;
            speedBuf = string.Empty;
            if (speedStatusLabel != null) speedStatusLabel.text = string.Empty;
        }

        /// <summary>
        /// 多选详情摘要（S3-6 / L19 前置；JetBrains VcsLogCommitSelection 语义简化）。
        /// 不逐 commit 展开（那样信息密度过低），给"选中数 + 各自 summary + 累计增删"，
        /// 并把文件树切空态提示"多选模式下不显示单 commit 文件"。
        /// </summary>
        /// <summary>
        /// 解析 git diff --shortstat 输出（S3-6 / L19 多选详情的累计增删）。
        /// 真实输出形如 " 3 files changed, 12 insertions(+), 5 deletions(-)"（字段可缺：
        /// 纯新增无 deletions 段；binary/deleted 只出 files 段）。按逗号分段后
        /// 每段是 "N &lt;word&gt;[extras]"，用 word 判定归属——实测过再写的判据
        /// （首版凭印象写成 "3 files" 实际是 "3 files changed"）。
        /// 返回 (files, insertions, deletions)；无法解析返回 (0,0,0)。纯函数。
        /// </summary>
        public static (int files, int insertions, int deletions) ParseShortStat(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return (0, 0, 0);
            var files = 0; var ins = 0; var del = 0;
            foreach (var raw in text.Split(','))
            {
                var p = raw.Trim();
                var sp = p.IndexOf(' ');
                if (sp <= 0) continue;
                if (!int.TryParse(p.Substring(0, sp), out var n)) continue;
                var word = p.Substring(sp + 1);
                if (word.StartsWith("file", StringComparison.Ordinal)) files = n;
                else if (word.StartsWith("insertion", StringComparison.Ordinal)) ins = n;
                else if (word.StartsWith("deletion", StringComparison.Ordinal)) del = n;
            }
            return (files, ins, del);
        }

        private void ClearCommitDetail()
        {
            SelectVersionForExport(default);
            SetDisplayedHistoryCommit(default);
            showParentChangesButton.style.display = DisplayStyle.None;
            PopulateHistoryTree(() => changesTree.SetFiles(null), restoreSelection: false);
            changesTree.SetHint(string.Empty);
            detailText.text = I18n.L(I18n.Keys.SelectACommit);
        }

        private void ShowMultiCommitDetail(System.Collections.Generic.IList<int> rows)
        {
            if (rows == null || rows.Count == 0) return;
            SelectVersionForExport(default);
            SetDisplayedHistoryCommit(default);
            showParentChangesButton.style.display = DisplayStyle.None;
            PopulateHistoryTree(() => changesTree.SetFiles(null), restoreSelection: false);
            changesTree.SetHint(I18n.L(I18n.Keys.MultiSelectHint));
            var sb = new System.Text.StringBuilder();
            sb.Append(I18n.L(I18n.Keys.MultiSelectTitle, rows.Count));
            sb.Append('\n');
            foreach (var r in rows)
            {
                if (r < 0 || r >= logEntries.Count) continue;
                var e = logEntries[r];
                sb.Append('\n').Append(e.ShortID).Append("  ").Append(e.Summary ?? string.Empty);
            }
            detailText.text = sb.ToString();
        }

        private void ShowCommitDetail(int row)
        {
            if (row < 0 || row >= logEntries.Count) return;
            // S3-6：记录导航历史（用户主动查看即入栈；RefreshData 恢复选中不该入栈，
            // 故用标志区分——正在恢复中不记录）
            if (!navRestoring && navHistory != null) navHistory.NavigateTo(logEntries[row].CommitID);
            var e = logEntries[row];
            var isMerge = (e.Parents?.Count ?? 0) > 1;
            showParentChangesButton.style.display = isMerge && !ShowChangesFromParents ? DisplayStyle.Flex : DisplayStyle.None;
            SelectVersionForExport(e);
            SetDisplayedHistoryCommit(e);
            var request = historyDetailsRequest;
            var selectedSession = session;
            changesTree.SetHint("");
            var changes = e.Changes;
            if (changes != null && changes.Count > 0 && (e.Parents?.Count ?? 0) <= 1)
            {
                PopulateHistoryTree(() => changesTree.SetFiles(ChangesTree.BuildFromEntries(changes)));
            }
            else
            {
                // merge/root：git log --name-status 不出 diff，按需补载
                // 异步（JetBrains FullCommitDetailsListPanel 后台加载语义）：先 "loading…"，
                // 后台跑 git（进程不阻塞主线程，含缓存），完成后回主线程渲染（选中已变则丢弃）。
                PopulateHistoryTree(() => changesTree.SetFiles(null), restoreSelection: false);
                changesTree.SetHint(I18n.L(I18n.Keys.LoadingChanges));
                var ctx = SynchronizationContext.Current;
                Task.Run(() =>
                {
                    try
                    {
                        var cc = selectedSession?.LoadChangesFor(e);
                        ctx?.Post(_ =>
                        {
                            if (this == null || request != historyDetailsRequest || selectedSession != session) return;
                            PopulateHistoryTree(() => RenderChanges(cc, e));
                        }, null);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[gitui] detail load failed: " + ex);
                    }
                });
            }

            // 先渲染不含 branches 的版本（立即可见），再异步补 containing branches
            // （git branch --contains 是一次进程调用，不应阻塞选中响应）
            detailText.text = BuildDetailText(e);
            if (selectedSession == null) return;
            var detailCtx = SynchronizationContext.Current;
            Task.Run(() =>
            {
                try
                {
                    var branches = selectedSession.BranchesContaining(e.CommitID);
                    detailCtx?.Post(_ =>
                    {
                        if (this == null || request != historyDetailsRequest || selectedSession != session) return;
                        detailText.text = BuildDetailText(e, branches);
                    }, null);
                }
                catch (Exception ex)
                {
                    // 取 branches 失败不该让详情空白：保留已渲染的无 branches 版本
                    Debug.LogWarning("[gitui] containing branches failed: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// 提交详情结构化文本（S3-4 / 矩阵 L20 第一部分；JetBrains
        /// CommitDetailsPanel.kt:56-115 语义的纯文本版）。此前详情只有
        /// "ShortID Summary\n\nDescription"，连 author 都不显示。
        /// 只放不依赖额外 git 调用的字段（hash/author/dates/refs）；
        /// containing branches 需 git branch --contains，待数据层补齐后再加。
        /// </summary>
        public static string BuildDetailText(GitLogEntry e, List<string> containingBranches = null)
        {
            // GitLogEntry 是 struct：default 即「空条目」，等价于调用方传 GitLogEntry.Default
            if (string.IsNullOrEmpty(e.CommitID)) return string.Empty;
            var sb = new System.Text.StringBuilder();
            sb.Append(I18n.L(I18n.Keys.DetailHash)).Append(": ").Append(e.ShortID).Append('\n');
            if (!string.IsNullOrEmpty(e.AuthorName))
            {
                sb.Append(I18n.L(I18n.Keys.DetailAuthor)).Append(": ");
                if (!string.IsNullOrEmpty(e.AuthorEmail))
                    sb.Append(e.AuthorName).Append(" <").Append(e.AuthorEmail).Append('>');
                else
                    sb.Append(e.AuthorName);
                sb.Append('\n');
            }
            // 提交者与作者不同时才显示（避免无意义重复行）
            if (!string.IsNullOrEmpty(e.CommitName)
                && !string.Equals(e.CommitName, e.AuthorName, System.StringComparison.Ordinal))
            {
                sb.Append(I18n.L(I18n.Keys.DetailCommitter)).Append(": ").Append(e.CommitName).Append('\n');
            }
            if (!string.IsNullOrEmpty(e.TimeString))
                sb.Append(I18n.L(I18n.Keys.DetailAuthoredDate)).Append(": ").Append(e.TimeString).Append('\n');
            if (!string.IsNullOrEmpty(e.CommitTimeString)
                && !string.Equals(e.CommitTimeString, e.TimeString, System.StringComparison.Ordinal))
            {
                sb.Append(I18n.L(I18n.Keys.DetailCommittedDate)).Append(": ").Append(e.CommitTimeString).Append('\n');
            }
            if (e.Parents != null && e.Parents.Count > 1)
                sb.Append(I18n.L(I18n.Keys.DetailParents)).Append(": ").Append(e.Parents.Count).Append('\n');
            // S3-4 / L20：containing branches（git branch --contains）。
            // 传 null = 调用方还没取到（不显示该行，别用「(none)」冒充"无分支包含"）；
            // 传空列表 = 真的没有分支包含它（如游离提交）。
            if (containingBranches != null)
            {
                sb.Append(I18n.L(I18n.Keys.DetailContainedIn)).Append(": ");
                sb.Append(containingBranches.Count > 0
                    ? string.Join(", ", containingBranches)
                    : I18n.L(I18n.Keys.DetailContainedNone));
                sb.Append('\n');
            }
            sb.Append('\n').Append(e.Summary ?? string.Empty);
            if (!string.IsNullOrEmpty(e.Description))
                sb.Append("\n\n").Append(e.Description);
            return sb.ToString();
        }

        /// <summary>渲染按需加载的变更（JetBrains 语义：合并视图在前 + 每父一组 "Changes to parent <hash>"）。</summary>
        private void RenderChanges(GitSession.CommitChanges extra, GitLogEntry e)
        {
            if (extra == null)
            {
                changesTree.SetFiles(null);
                changesTree.SetHint(I18n.L(I18n.Keys.NoChangesParsed));
                return;
            }
            var parents = e.Parents;
            if (parents == null || parents.Count == 0)
            {
                // root 提交：全树 vs 空树
                changesTree.SetFiles(ChangesTree.BuildFromDiffs(extra.Combined));
                changesTree.SetHint(I18n.L(I18n.Keys.RootCommitNote));
                return;
            }
            if (parents.Count > 1)
            {
                var sections = new List<(string, List<ChangeItem>)>();
                // 合并视图始终显示（它是"这次合并整体带来的变化"）
                if (extra.Combined.Count > 0)
                    sections.Add((I18n.L(I18n.Keys.SectionMerged), ChangesTree.BuildFromDiffs(extra.Combined)));

                // S3-2：per-parent 分组默认关闭（JetBrains MainVcsLogUiProperties.SHOW_CHANGES_FROM_PARENTS
                // 同为默认关）——合并提交的 per-parent 视图噪音大，多数人只想看合并视图。
                // 按开关总则：关掉时不给空白，而给可一键打开的空态引导。
                if (ShowChangesFromParents)
                {
                    for (var i = 0; i < extra.PerParent.Count && i < parents.Count; i++)
                    {
                        var parentShort = parents[i].Length >= 7 ? parents[i].Substring(0, 7) : parents[i];
                        var items = ChangesTree.BuildFromDiffs(extra.PerParent[i]);
                        foreach (var item in items) item.ComparisonParent = parents[i];
                        // 上限保护：rebase/octopus 合并可能产出巨量 per-parent 条目，
                        // 全渲染会让面板卡住（JetBrains 用 Registry vcs.log.max.changes.shown 同理）
                        if (items.Count > MaxChangesPerParent)
                        {
                            items = items.GetRange(0, MaxChangesPerParent);
                            sections.Add((string.Format(I18n.L(I18n.Keys.ChangesFromParentsLimit), items.Count) + " · "
                                + I18n.L(I18n.Keys.ChangesToParent, parentShort), items));
                            continue;
                        }
                        sections.Add((I18n.L(I18n.Keys.ChangesToParent, parentShort), items));
                    }
                    changesTree.SetFilesSectioned(sections);
                    changesTree.SetHint(extra.Combined.Count == 0 ? I18n.L(I18n.Keys.NoMergeConflicts) : "");
                    return;
                }

                changesTree.SetFilesSectioned(sections);
                changesTree.SetHint(extra.Combined.Count == 0 ? I18n.L(I18n.Keys.NoMergeConflicts) : "");
                return;
            }
            changesTree.SetFiles(null);
            changesTree.SetHint(I18n.L(I18n.Keys.NoChangesParsed));
        }

        private VisualElement pageLog;
        private VisualElement pageCommit;
        private VisualElement pageNested;   // S4-5 / F7：第 3 Tab（Stash/Submodule/Subtree）
        private NestedPanel nestedPanel;
        private Button tabLog;

        // ---- S3-2 SHOW_CHANGES_FROM_PARENTS（开关总则四件套）----
        private const string PrefShowChangesFromParents = "kf.gitui.changes.showFromParents";
        /// <summary>单父分区条目上限（防 octopus 合并把面板卡死）。</summary>
        /// <summary>单父分区条目上限（public 供 Tests/GitSmokeTest 断言；防 octopus 合并卡死面板）。</summary>
        public const int MaxChangesPerParent = 500;

        private bool ShowChangesFromParents
        {
            get => EditorPrefs.GetBool(PrefShowChangesFromParents, false); // JetBrains 同默认关
            set
            {
                EditorPrefs.SetBool(PrefShowChangesFromParents, value);
                // 闭环：属性变化 → 重算当前选中提交的详情（不用整窗 RebuildUI）
                if (logEntries.Count > 0 && graphTable != null)
                    ShowCommitDetail(graphTable.SelectedRow);
            }
        }

        // ---- S3-3 SHOW_LONG_EDGES（开关总则四件套）----
        private const string PrefShowLongEdges = "kf.gitui.graph.showLongEdges";

        private bool ShowLongEdges
        {
            get => EditorPrefs.GetBool(PrefShowLongEdges, true); // JetBrains 默认开
            set
            {
                EditorPrefs.SetBool(PrefShowLongEdges, value);
                // 闭环：图谱开关 → 需重建日志（RowPrinter 的渲染种类在构建期决定）
                RefreshData();
            }
        }
        // ---- 图谱浮层开关（开关总则：默认值明确 + UI 可改，不静默消失）----
        /// <summary>是否绘制图谱浮层（默认开）。关掉只是不画图谱，消息列照常。</summary>
        private bool ShowGraph
        {
            get => EditorPrefs.GetBool(PrefGraphOverlay, true);
            set
            {
                EditorPrefs.SetBool(PrefGraphOverlay, value);
                UpdateGraphOverlayVisibility();
            }
        }

        private Button tabCommit;
        private Button tabNested;           // S4-5 / F7：第 3 Tab 按钮
        private ChangesTree commitTree;
        private ChangesTree stagedTree;   // Commit 页：已暂存折叠区（JetBrains 直觉，用户拍板 2026-10）
        private ChangesTree unstagedTree; // Commit 页：未暂存折叠区
        private ChangesTree conflictedTree; // S2-11：冲突分区（merge/rebase 在途）
        private ChangesTree untrackedTree;  // S2-11：未跟踪分区
        private ChangesTree ignoredTree;   // S2-11：已忽略分区（.gitignore 命中，只读展示）
        private Foldout stagedFold;        // S4-2：拖放落点（已暂存分区）
        private Foldout unstagedFold;      // S4-2：拖放落点（未暂存分区）

        /// <summary>S4-2 拖放开关（EditorPrefs 持久化；默认开——拖放是 JetBrains 主交互之一）。</summary>
        private bool DragDropEnabled
        {
            get => EditorPrefs.GetBool(PrefCommitDragDrop, true);
            set => EditorPrefs.SetBool(PrefCommitDragDrop, value);
        }
        private const string PrefCommitDragDrop = "kf.gitui.commit.dragDrop";

        // ---- S4-2 拖放暂存（UITK 无内建 DnD，用 PointerDown/Move/Up 自搭） ----

        /// <summary>拖拽中的源分区（Other = 未在拖）。</summary>
        private CommitDropZone dragSource = CommitDropZone.Other;
        /// <summary>拖拽中的条目（源分区选中的那批）。</summary>
        private readonly List<ChangeItem> dragItems = new List<ChangeItem>();
        /// <summary>当前悬停的落点分区（Other = 无）。</summary>
        private CommitDropZone dragHover = CommitDropZone.Other;

        /// <summary>给分区 Foldout 挂落点高亮（悬停时描边 + PointerUp 收拖）。</summary>
        private void WireDropTarget(Foldout fold, CommitDropZone zone)
        {
            fold.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!DragDropEnabled || dragSource == CommitDropZone.Other) return;
                var intent = CommitDragDrop.Resolve(dragSource, zone);
                if (intent == DropIntent.Reject) return;
                if (dragHover == zone) return;
                dragHover = zone;
                fold.style.borderTopWidth = 2;
                fold.style.borderBottomWidth = 2;
                fold.style.borderLeftWidth = 2;
                fold.style.borderRightWidth = 2;
                var c = intent == DropIntent.Stage
                    ? new Color(0.35f, 0.75f, 0.45f, 1f)
                    : new Color(0.85f, 0.6f, 0.3f, 1f);
                fold.style.borderTopColor = c;
                fold.style.borderBottomColor = c;
                fold.style.borderLeftColor = c;
                fold.style.borderRightColor = c;
            });
            fold.RegisterCallback<PointerLeaveEvent>(_ => ClearDropHighlight(fold));
            fold.RegisterCallback<PointerUpEvent>(evt =>
            {
                var from = dragSource;
                var items = new List<ChangeItem>(dragItems);
                EndDrag(fold);
                if (!DragDropEnabled || items.Count == 0) return;
                var intent = CommitDragDrop.Resolve(from, zone);
                if (intent == DropIntent.Reject) return;
                ApplyDrop(intent, items);
                evt.StopPropagation();
            });
        }

        private void ClearDropHighlight(Foldout fold)
        {
            if (dragHover == CommitDropZone.Other) return;
            dragHover = CommitDropZone.Other;
            fold.style.borderTopWidth = 0;
            fold.style.borderBottomWidth = 0;
            fold.style.borderLeftWidth = 0;
            fold.style.borderRightWidth = 0;
        }

        /// <summary>结束拖拽（清源/条目/高亮）。</summary>
        private void EndDrag(VisualElement hovered)
        {
            dragSource = CommitDropZone.Other;
            dragItems.Clear();
            dragHover = CommitDropZone.Other;
            if (stagedFold != null) ClearDropHighlight(stagedFold);
            if (unstagedFold != null) ClearDropHighlight(unstagedFold);
        }

        /// <summary>从树行起拖：记录源分区与选中条目（PointerDown 在行元素上）。</summary>
        private void BeginDrag(CommitDropZone zone, ChangeItem item)
        {
            if (!DragDropEnabled || !CommitDragDrop.IsDraggableSource(zone) || item == null) return;
            dragSource = zone;
            dragItems.Clear();
            dragItems.Add(item);
        }

        /// <summary>执行拖放结果（stage / unstage）。</summary>
        private void ApplyDrop(DropIntent intent, List<ChangeItem> items)
        {
            var paths = CommitDragDrop.CollectPaths(items);
            if (paths.Count == 0) return;
            RunStatusOp(repository =>
            {
                if (intent == DropIntent.Stage) repository.Stage(paths);
                else repository.Unstage(paths);
            });
        }
        /// <summary>S4-4 / L5：图谱列模型（含持久化的可见性与宽度）。</summary>
        private System.Collections.Generic.IList<GraphColumnDef> graphColumnDefs;
        private TextField msgSummary;
        private TextField msgBody;
        private Toggle optAmend;
        private Toggle optSignoff;
        private Toggle optNoVerify;
        private Toggle optCommitAll; // S3-10 / C10：无 staged 时提交全部 tracked 改动
        private const string PrefCommitAll = "kf.gitui.commit.all";
        private TextField authorField;
        private Label authorMismatch;
        private Label commitError;
        private Button commitButton;
        private List<GitStatusEntry> workingEntries = new List<GitStatusEntry>();
        private BranchesPanel branchesPanel;
        private VisualElement branchesPane;
        private const string PrefBranchesPane = "kf.gitui.branches.paneVisible";
        private bool branchesPaneVisible = true;
        private const string PrefGraphFilter = "kf.gitui.graph.filter";
        private Button branchFilterBtn;
        private Button conflictBadge;
        private Button templateBtn;
        /// <summary>本会话内成功提交的消息（模板菜单「Recent messages」数据源之一；git log 兜底）。</summary>
        private readonly List<string> sessionMessages = new List<string>();
        private string graphFilterRevision; // null = 全部分支；否则为 ref（本地名 / refs/remotes/… / refs/tags/…）

        /// <summary>构建整窗 UI（public 供 Tests/GitSmokeTest 构造窗口断言布局；
        /// 生产路径由 OnEnable 调用）。</summary>
        public VisualElement BuildLayout()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;

            setupPanel = new VisualElement { name = "repository-setup" };
            setupPanel.style.display = DisplayStyle.None;
            setupPanel.style.alignSelf = Align.Center;
            setupPanel.style.width = Length.Percent(85);
            setupPanel.style.maxWidth = 540;
            setupPanel.style.marginTop = 48;
            root.Add(setupPanel);
            repositoryContent = new VisualElement { name = "repository-content" };
            repositoryContent.style.flexGrow = 1f;
            root.Add(repositoryContent);

            var toolbar = new VisualElement { name = "toolbar" };
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.alignItems = Align.Center;
            toolbar.style.flexWrap = Wrap.Wrap;
            toolbar.style.paddingTop = 3;
            toolbar.style.paddingBottom = 3;
            toolbar.style.paddingLeft = 6;
            toolbar.style.paddingRight = 6;
            tabCommit = BuildWorkspaceTab("tab-commit", I18n.Keys.TabCommit, WorkspacePage.Changes);
            tabLog = BuildWorkspaceTab("tab-log", I18n.Keys.TabLog, WorkspacePage.History);
            tabNested = BuildWorkspaceTab("tab-nested", I18n.Keys.TabNested, WorkspacePage.RepositoryTools);
            toolbar.Add(tabCommit);
            toolbar.Add(tabLog);
            toolbar.Add(tabNested);
            toolbar.Add(new VisualElement { style = { flexGrow = 1f } });

            conflictBadge = new Button(OpenMerge3) { name = "btn-conflicts" };
            conflictBadge.style.display = DisplayStyle.None;
            conflictBadge.style.backgroundColor = new Color(0.85f, 0.30f, 0.30f, 1f);
            conflictBadge.style.color = Color.white;
            toolbar.Add(conflictBadge);
            toolbar.Add(BuildImportHistoryButton());
            repositoryContent.Add(toolbar);
            repositoryContent.Add(BuildDetachedControls());

            // 主体：左 = 常驻分支面板（用户拍板保留在主窗口左侧，不弹窗）；右 = Log|Commit 页面
            var bodySplit = new TwoPaneSplitView(0, 176, TwoPaneSplitViewOrientation.Horizontal);
            bodySplit.name = "body-split";

            var branchesPaneEl = new VisualElement();
            branchesPane = branchesPaneEl;
            branchesPaneEl.name = "branches-pane";
            branchesPaneEl.style.flexDirection = FlexDirection.Column;
            branchesPaneVisible = EditorPrefs.GetBool(PrefBranchesPane, true);
            branchesPaneEl.style.display = branchesPaneVisible ? DisplayStyle.Flex : DisplayStyle.None;
            var title = new Label(I18n.L(I18n.Keys.BranchTitle));
            title.style.paddingTop = 2;
            title.style.paddingLeft = 6;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            branchesPaneEl.Add(title);
            branchesPanel = new BranchesPanel();
            branchesPaneEl.Add(branchesPanel);
            bodySplit.Add(branchesPaneEl);

            // 切换任务页时保留各页自己的选区和输入。
            var pagesHost = new VisualElement();
            pagesHost.name = "pages";
            pagesHost.style.flexGrow = 1f;
            pageLog = new VisualElement();
            pageLog.name = "page-log";
            pageLog.style.flexGrow = 1f;
            pageLog.Add(BuildHistoryToolbar());
            var logContent = BuildLogPage();
            logContent.style.flexGrow = 1f;
            pageLog.Add(logContent);
            pageCommit = BuildCommitPage();
            pageCommit.name = "page-commit";
            pagesHost.Add(pageLog);
            pagesHost.Add(pageCommit);
            // S4-5 / F7：第 3 页（常驻；D1——空态也要能 Save Stash）
            pageNested = BuildNestedPage();
            pageNested.name = "page-nested";
            pagesHost.Add(pageNested);
            bodySplit.Add(pagesHost);
            repositoryContent.Add(bodySplit);

            RenderActivePage();
            return root;
        }

        private void ToggleBranchesPane()
        {
            branchesPaneVisible = !branchesPaneVisible;
            EditorPrefs.SetBool(PrefBranchesPane, branchesPaneVisible);
            if (branchesPane != null)
                branchesPane.style.display = branchesPaneVisible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // ---- 图谱分支筛选（JetBrains Log branch filter；顶部下拉单选/不选） ----

        private void ShowBranchFilterMenu()
        {
            if (session == null || branchFilterBtn == null) return;
            var actions = BuildBranchFilterActions(historyRefs, graphFilterRevision,
                () => workingStatus.LocalBranch, SetGraphFilter, ToggleBranchesPane, branchesPaneVisible);
            var gm = new GenericMenu();
            foreach (var a in GitContextMenu.Filter(actions))
            {
                if (a is GitContextSeparator) { gm.AddSeparator(""); continue; }
                var act = a;
                gm.AddItem(new GUIContent(act.Text), act.Checked, () => act.Run());
            }
            var pos = branchFilterBtn.worldBound.position;
            gm.DropDown(new Rect(pos.x, pos.y + branchFilterBtn.worldBound.height, 0f, 0f));
        }

        /// <summary>顶部下拉动作集（静态可测）：All / Current / 各 ref（按 本地|远程|标签 分组）/ 面板开关；单选打勾。</summary>
        public static IEnumerable<IGitContextAction> BuildBranchFilterActions(
            List<GitSession.GitRefInfo> refs, string activeRevision,
            Func<string> currentBranchName, Action<string> apply, Action togglePanel, bool panelVisible)
        {
            var isAll = activeRevision == null;
            yield return new DelegateAction("filter.all", I18n.L(I18n.Keys.BranchFilterAll),
                () => apply(null)) { Checked = isAll };

            string cur = null;
            try { cur = currentBranchName?.Invoke(); }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] current branch probe failed: " + ex.Message);
            }
            if (!string.IsNullOrEmpty(cur))
                yield return new DelegateAction("filter.current", I18n.L(I18n.Keys.BranchFilterCurrent),
                    () => apply(cur)) { Checked = activeRevision == cur };

            yield return GitContextSeparator.Instance;

            var prevGroup = -1;
            foreach (var r in refs)
            {
                var group = r.Type == GitSession.RefType.Tag ? 2
                    : r.Type == GitSession.RefType.Remote ? 1 : 0;
                if (prevGroup != -1 && group != prevGroup)
                    yield return GitContextSeparator.Instance;
                prevGroup = group;

                var rev = GitSession.ToRevision(r);
                yield return new DelegateAction("filter.ref", r.DisplayName,
                    () => apply(rev)) { Checked = activeRevision == rev };
            }

            yield return GitContextSeparator.Instance;
            yield return new DelegateAction("panel.toggle", I18n.L(I18n.Keys.BranchShowPanel),
                () => togglePanel()) { Checked = panelVisible };
        }

        private static string ToRevision(GitSession.GitRefInfo r)
        {
            return GitSession.ToRevision(r);
        }

        /// <summary>
        /// S4-4 / L5：按列定义绑 cell 工厂。各列的 cell 构造都在 GraphTable 上
        /// （数据/几何提供者），此处只按 Id 分派。
        /// </summary>
        private void BindColumn(Column col, GraphColumnDef def)
        {
            switch (def.Id)
            {
                case GraphColumnId.Message:
                    // 浮层方案（作者 2026-10-16 定案）：cell 内**不含图谱**——
                    // 图谱由 GraphOverlay 在独立浮层上画（cell 会裁剪绘制内容，
                    // 跨行边在 cell 内画不出来）。cell 只负责 chips + 正文，
                    // 左侧留出图谱宽度（BindMessageCell 里设 paddingLeft）。
                    col.makeCell = () =>
                    {
                        var cell = new VisualElement { name = GraphTable.MessageCellName };
                        graphTable.AttachMessageCellHooks(cell);
                        return cell;
                    };
                    col.bindCell = (element, row) => graphTable.BindMessageCell(element, row);
                    break;
                default:
                    // Author / Date：纯文本 cell（转义后单 Label）
                    col.makeCell = () =>
                    {
                        var l = new Label { name = def.Id + "-cell" };
                        // 单行省略 + tooltip：万一列宽仍不够（窄屏/长作者名），
                        // 用户至少能 hover 看全，而不是文本被无声裁掉
                        l.style.textOverflow = TextOverflow.Ellipsis;
                        l.style.unityTextAlign = TextAnchor.MiddleLeft;
                        l.style.paddingLeft = 4;
                        return l;
                    };
                    col.bindCell = (element, row) =>
                    {
                        var lbl = (Label)element;
                        lbl.style.height = GraphTable.RowHeight;
                        graphTable.BindHistoryCell(lbl, row);
                        if (row < 0 || row >= logEntries.Count)
                        {
                            lbl.text = string.Empty;
                            lbl.tooltip = string.Empty;
                            return;
                        }
                        var e = logEntries[row];
                        lbl.text = def.Id == GraphColumnId.Author
                            ? (e.AuthorName ?? string.Empty)
                            : FormatGraphDate(e.Time);
                        lbl.tooltip = lbl.text;
                    };
                    break;
            }
        }

        /// <summary>图谱 Date 列格式（S4-4 / L5；本地时区，与详情面板一致）。</summary>
        /// <summary>
        /// 图谱 Date 列格式（S4-4 / L5）。本地时区——详情面板的 TimeString 是原始
        /// ISO 串（含时区后缀），而这一列是给人扫的，故转本地时间并去掉后缀。
        /// public + static 供冒烟跨 asmdef 直接断言（纯函数，无 UI 依赖）。
        /// </summary>
        public static string FormatGraphDate(DateTimeOffset time)
        {
            if (time == DateTimeOffset.MinValue) return string.Empty;
            return time.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        }

        /// <summary>
        /// S4-4 / L5：图谱列显隐与列宽，挂在 Window → Git → Columns 子树下
        /// （作者 GUI 验收：要"可展开的项"，且菜单项里不能弹 GenericMenu）。
        ///
        /// 为何不用 GenericMenu.ShowAsContext()：它依赖右键菜单的事件上下文，
        /// 从 MenuItem 点击进来时 Event.current 为空 → 静默无反应（实测）。
        /// 故改用 Unity 原生 MenuItem。
        ///
        /// 校验方法**恒 true**（有 PrefKey 即可点）：曾把"是否勾选"当"是否可用"，
        /// 结果默认隐藏的列校验返 false → 灰显 → 点不了 → 永远开不回来（死锁，
        /// 作者 GUI 验收所见）。勾选状态由 MenuItem 的 validate 的第二返回值表达
        /// —— Unity 的 MenuItem 校验方法只支持 bool（可用性），勾选需用
        /// MenuCommand + Menu.SetChecked，成本高于收益；故此处只用可用性，
        /// 列的当前显隐从列表本身即可看出（列在/不在）。
        /// </summary>
        [MenuItem("Window/Git/Columns/Author", true)]
        private static bool ColumnsAuthorValidate() => ColumnToggleable(GraphColumnId.Author);

        [MenuItem("Window/Git/Columns/Author")]
        private static void ColumnsAuthor() => ToggleColumn(GraphColumnId.Author);

        [MenuItem("Window/Git/Columns/Date", true)]
        private static bool ColumnsDateValidate() => ColumnToggleable(GraphColumnId.Date);

        [MenuItem("Window/Git/Columns/Date")]
        private static void ColumnsDate() => ToggleColumn(GraphColumnId.Date);

        /// <summary>列宽输入（每列一项；PromptDialog 在 MenuItem 上下文可正常工作）。</summary>
        [MenuItem("Window/Git/Columns/Set Author Width…")]
        private static void ColumnsSetAuthorWidth() =>
            GetWindow<GitWindow>(false, "Git Better GUI", false)?.ShowColumnWidthDialog(GraphColumnId.Author);

        [MenuItem("Window/Git/Columns/Set Date Width…")]
        private static void ColumnsSetDateWidth() =>
            GetWindow<GitWindow>(false, "Git Better GUI", false)?.ShowColumnWidthDialog(GraphColumnId.Date);

        /// <summary>取某列的定义（反射私有字段；窗口未开时为 null）。</summary>
        private static GraphColumnDef FindColumnDef(GraphColumnId id)
        {
            var wnd = GetWindow<GitWindow>(false, "Git Better GUI", false);
            var field = typeof(GitWindow).GetField("graphColumnDefs",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            var defs = field?.GetValue(wnd) as IList<GraphColumnDef>;
            if (defs == null) return null;
            foreach (var d in defs) if (d.Id == id) return d;
            return null;
        }

        /// <summary>该列可否切换（有 PrefKey = 可持久化 = 可切；graph/message 不可关）。</summary>
        private static bool ColumnToggleable(GraphColumnId id)
        {
            var d = FindColumnDef(id);
            return d != null && d.PrefKey != null;
        }

        private static void ToggleColumn(GraphColumnId id)
        {
            var d = FindColumnDef(id);
            if (d == null || d.PrefKey == null) return;
            d.Visible = !d.Visible;
            GraphColumnsModel.SaveVisible(d);
            GetWindow<GitWindow>(false, "Git Better GUI", false)?.RebuildGraphColumns();
        }

        /// <summary>列宽输入框（拖拽不可用时的替代入口）。</summary>
        public void ShowColumnWidthDialog(GraphColumnId id)
        {
            var def = graphColumnDefs?.FirstOrDefault(d => d.Id == id);
            if (def == null || def.PrefKey == null) return;
            var text = PromptDialog.Show(I18n.L(I18n.Keys.GraphColumnWidthItem, I18n.L(def.I18nKey)),
                I18n.L(I18n.Keys.GraphColumnWidthItem, I18n.L(def.I18nKey)),
                def.Width.ToString());
            if (string.IsNullOrEmpty(text)) return;
            int px;
            if (!int.TryParse(text.Trim(), out px)) return;
            if (px < def.MinWidth) px = def.MinWidth;
            if (px > 600) px = 600;
            def.Width = px;
            GraphColumnsModel.SaveWidth(def);
            RebuildGraphColumns();
        }

        /// <summary>
        /// S4-4 / L5：列显隐变化后重建列表列（数据源不变，只换 Columns）。
        /// public：Window → Git → Columns 子树的静态 MenuItem 要调它。
        /// </summary>
        public void RebuildGraphColumns()
        {
            if (graphList == null || graphColumnDefs == null) return;
            var parent = graphList.parent;
            if (parent == null) return;
            var index = parent.IndexOf(graphList);
            var selected = graphList.selectedIndices.ToArray();
            var columns = new Columns();
            foreach (var def in GraphColumnsModel.VisibleOnly(graphColumnDefs))
            {
                var col = new Column
                {
                    name = def.Id + "-col",
                    // Graph 列不给列头：列宽固定、不可拖、无排序，一个被截断的
                    // "Gr..." 纯属噪音（作者 GUI 验收指出可删）。Message/Author/Date
                    // 仍保留列头（它们有实际宽度且可显隐）。
                    title = def.I18nKey == null ? string.Empty : I18n.L(def.I18nKey),
                    stretchable = def.Stretchable,
                };
                // 宽度分配（作者 GUI 验收多轮实测，非猜测）：
                //   不设 width              → Author/Date 各只分到约 40px，文本被裁
                //   stretchable 列 Length(0) → 弹性列被挤成缝
                //   stretchable 列 Length.Auto() → **弹性列整列消失**
                // 结论：弹性列（message）完全不碰 width，让 UITK 按 stretchable 吃剩余；
                // 非弹性列（Author/Date）给死宽度。
                //
                // 注：同格方案下已无 Graph 列，不再需要"Graph 列不设 width"的特例
                // （它的宽度由行内图谱子元素自己决定）。
                if (!def.Stretchable)
                {
                    col.width = def.Width;
                    col.minWidth = def.MinWidth;
                    col.maxWidth = 600;
                }
                // 显式关掉列边界拖拽（Column.resizable 默认为 true，UITK 默认可拖）——
                // 作者 GUI 验收：自适应即可，拖动反而遮挡。
                col.resizable = false;
                BindColumn(col, def);
                columns.Add(col);
            }
            var fresh = new MultiColumnListView(columns)
            {
                fixedItemHeight = GraphTable.RowHeight,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.None,
            };
            fresh.name = "graph-list";
            fresh.style.flexGrow = 1f;
            overlay?.Stop();
            graphTable.ClearHover();
            graphList.RemoveFromHierarchy();
            graphList = fresh;
            parent.Insert(index, fresh);
            fresh.itemsSource = logEntries;
            fresh.SetSelectionWithoutNotify(selected);
            if (selected.Length > 0) fresh.ScrollToItem(selected[0]);
            WireGraphList();
            AttachHistoryOverlay();
            UpdateGraphOverlayVisibility();
        }

        /// <summary>
        /// graphList 的事件接线（S4-4 / L5 抽出的共用部分：列显隐重建时也要重接）。
        /// 含：选中同步、speed search、Ctrl+C 复制、hover 行背景。
        /// </summary>
        private void WireGraphList()
        {
            if (graphList == null) return;
            // 选中：同步 GraphTable 选中态（cell 级只改旧/新两行）+ 详情面板。
            // 多选时：GraphTable 仍只高亮"主选中"（首个，图谱渲染不便多高亮），
            // 详情面板改显多选摘要（L19 前置）
            graphList.selectedIndicesChanged += indices =>
            {
                if (applyingHistory) return;
                var list = indices as System.Collections.Generic.IList<int>
                    ?? new System.Collections.Generic.List<int>(indices);
                var first = list.Count > 0 ? list[0] : -1;
                if (first < 0)
                {
                    graphTable.Select(-1);
                    ClearCommitDetail();
                    return;
                }
                graphTable.Select(first);
                if (list.Count > 1) ShowMultiCommitDetail(list);
                else ShowCommitDetail(first);
            };
            // S3-5 / L22：speed search（JetBrains VcsLogSpeedSearch：聚焦列表后直接输入字符
            // 即跳到匹配 commit；1.2s 无输入则清空累积串——与 JetBrains 超时同量级）
            graphList.RegisterCallback<KeyDownEvent>(evt =>
            {
                // L22：Ctrl+C 复制选中 commit 的完整 hash（JetBrains VcsLogGraphTable.java:689-709）
                if (evt.keyCode == KeyCode.C && evt.ctrlKey)
                {
                    var sel = graphTable.SelectedRow;
                    if (sel >= 0 && sel < logEntries.Count)
                    {
                        var id = logEntries[sel].CommitID;
                        if (!string.IsNullOrEmpty(id))
                        {
                            GUIUtility.systemCopyBuffer = id;
                            if (speedStatusLabel != null)
                                speedStatusLabel.text = I18n.L(I18n.Keys.CopyHashDone);
                        }
                    }
                    evt.StopPropagation();
                    return;
                }
                if (evt.keyCode < KeyCode.A || evt.keyCode > KeyCode.Z) return;
                var ch = (char)(evt.keyCode - KeyCode.A + 'a');
                speedBuf += ch;
                speedLastInput = EditorApplication.timeSinceStartup;
                var row = SpeedSearchRow(logEntries, speedBuf, graphTable.SelectedRow + 1);
                if (row >= 0)
                {
                    graphTable.Select(row);
                    graphList.SetSelectionWithoutNotify(new[] { row });
                    ShowCommitDetail(row);
                }
                if (speedStatusLabel != null)
                    speedStatusLabel.text = string.Format(I18n.L(I18n.Keys.SpeedSearchHint), speedBuf);
                evt.StopPropagation();
            });
            // 超时清空：不占 Update（项目用轮询而非每帧），挂一次性 update
            if (!speedTimerHooked)
            {
                speedTimerHooked = true;
                EditorApplication.update += SpeedSearchTick;
            }
            WireHistoryHover(graphList);
        }

        private void WireHistoryHover(MultiColumnListView list)
        {
            var scroll = list.Q<ScrollView>();
            var viewport = scroll.contentViewport;
            var pointerInViewport = false;
            var pointer = Vector2.zero;
            void UpdateHover(VisualElement picked)
            {
                if (list != graphList) return;
                for (var cell = picked; cell != null && cell != viewport; cell = cell.parent)
                {
                    if (!cell.ClassListContains(GraphTable.HistoryCellClass) || !(cell.userData is int row)
                        || !viewport.Contains(cell)) continue;
                    graphTable.SetHoverRow(row);
                    return;
                }
                graphTable.ClearHover();
            }

            viewport.RegisterCallback<PointerMoveEvent>(evt =>
            {
                pointer = evt.position;
                pointerInViewport = viewport.worldBound.Contains(pointer);
                UpdateHover(pointerInViewport ? evt.target as VisualElement : null);
            });
            viewport.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                pointerInViewport = false;
                UpdateHover(null);
            });
            var refresh = viewport.schedule.Execute(() =>
                UpdateHover(pointerInViewport ? viewport.panel?.Pick(pointer) : null));
            refresh.Pause();
            scroll.verticalScroller.valueChanged += _ =>
            {
                if (pointerInViewport) refresh.ExecuteLater(0);
            };
        }
        private void SetGraphFilter(string revision)
        {
            graphFilterRevision = revision;
            EditorPrefs.SetString(PrefGraphFilter, revision ?? string.Empty);
            UpdateFilterButton();
            RefreshData();
        }

        private void UpdateFilterButton()
        {
            if (branchFilterBtn == null) return;
            branchFilterBtn.text = graphFilterRevision == null
                ? I18n.L(I18n.Keys.BranchFilterAll)
                : DisplayRevisionName(graphFilterRevision);
            branchFilterBtn.tooltip = I18n.L(I18n.Keys.BranchFilterAll);
        }

        /// <summary>
        /// S2-10：Author 输入与 git config user 不一致时给黄字提示（JetBrains
        /// GitRepositoryCommitter.kt:125 语义）。config 读失败则静默——不为提示阻断提交。
        /// </summary>
        private void UpdateAuthorMismatch()
        {
            if (authorMismatch == null || authorField == null) return;
            var typed = authorField.value;
            if (string.IsNullOrWhiteSpace(typed))
            {
                authorMismatch.style.display = DisplayStyle.None;
                return;
            }
            string cfg = null;
            try
            {
                if (session != null) cfg = session.GetConfigUser();
            }
            catch { cfg = null; }
            if (string.IsNullOrEmpty(cfg))
            {
                authorMismatch.style.display = DisplayStyle.None;
                return;
            }
            // 只比对 name 部分（邮箱常被人为改写；JetBrains 亦以 name 为主判据）
            var typedName = typed.Split('<')[0].Trim();
            var cfgName = cfg.Split('<')[0].Trim();
            authorMismatch.text = string.Equals(typedName, cfgName, StringComparison.Ordinal)
                ? string.Empty
                : string.Format(I18n.L(I18n.Keys.CommitAuthorMismatch), cfg);
            authorMismatch.style.display = authorMismatch.text.Length == 0
                ? DisplayStyle.None
                : DisplayStyle.Flex;
        }

        private static string DisplayRevisionName(string rev)
        {
            if (rev.StartsWith("refs/remotes/", StringComparison.Ordinal)) return rev.Substring("refs/remotes/".Length);
            if (rev.StartsWith("refs/tags/", StringComparison.Ordinal)) return rev.Substring("refs/tags/".Length);
            return rev;
        }

        private Button BuildWorkspaceTab(string name, string title, WorkspacePage page)
        {
            var button = new Button(() => ActivatePage(page)) { name = name, text = I18n.L(title) };
            button.style.borderBottomWidth = 2;
            return button;
        }

        private void ActivatePage(WorkspacePage page)
        {
            activePage = page;
            RenderActivePage();
            if (page == WorkspacePage.RepositoryTools) RefreshNested();
        }

        private void RenderActivePage()
        {
            var changes = activePage == WorkspacePage.Changes;
            var history = activePage == WorkspacePage.History;
            var tools = activePage == WorkspacePage.RepositoryTools;
            pageCommit.style.display = changes ? DisplayStyle.Flex : DisplayStyle.None;
            pageLog.style.display = history ? DisplayStyle.Flex : DisplayStyle.None;
            pageNested.style.display = tools ? DisplayStyle.Flex : DisplayStyle.None;
            if (!changes) StopSavedNoticePulse();
            StyleWorkspaceTab(tabCommit, changes);
            StyleWorkspaceTab(tabLog, history);
            StyleWorkspaceTab(tabNested, tools);
            UpdateChangesTab();
            UpdateGraphOverlayVisibility();
        }

        private static void StyleWorkspaceTab(Button button, bool active)
        {
            var accent = EditorGUIUtility.isProSkin ? new Color(0.40f, 0.66f, 1f) : new Color(0.13f, 0.38f, 0.72f);
            button.style.unityFontStyleAndWeight = active ? FontStyle.Bold : FontStyle.Normal;
            button.style.borderBottomColor = active ? accent : Color.clear;
        }

        private void AttachHistoryOverlay()
        {
            overlay = new GraphOverlay(graphList, graphTable);
            graphList.Q<ScrollView>().contentViewport.hierarchy.Add(overlay);
        }

        private void UpdateGraphOverlayVisibility()
        {
            if (overlay == null) return;
            var visible = ShowGraph && activePage == WorkspacePage.History;
            overlay.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (visible) overlay.Start();
            else overlay.Stop();
        }

        private VisualElement BuildHistoryToolbar()
        {
            var toolbar = new VisualElement { name = "history-toolbar" };
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.flexWrap = Wrap.Wrap;
            toolbar.style.alignItems = Align.Center;
            branchFilterBtn = new Button(ShowBranchFilterMenu) { name = "btn-branches", text = I18n.L(I18n.Keys.BranchFilterAll) };
            branchFilterBtn.tooltip = I18n.L(I18n.Keys.BranchFilterAll);
            toolbar.Add(branchFilterBtn);
            toolbar.Add(new Button(ShowGoToHashOrRef) { name = "btn-goto", text = I18n.L(I18n.Keys.GoToHashOrRef) });
            navBackBtn = new Button(NavigateBack) { name = "btn-nav-back", text = I18n.L(I18n.Keys.NavBack) };
            navForwardBtn = new Button(NavigateForward) { name = "btn-nav-forward", text = I18n.L(I18n.Keys.NavForward) };
            toolbar.Add(navBackBtn);
            toolbar.Add(navForwardBtn);
            UpdateNavButtons();
            toolbar.Add(new Button(ShowHistoryViewOptions) { name = "history-view-options", text = I18n.L(I18n.Keys.HistoryViewOptions) });
            return toolbar;
        }

        private void ShowHistoryViewOptions()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent(I18n.L(I18n.Keys.GraphShowGraph)), ShowGraph, () => ShowGraph = !ShowGraph);
            menu.AddItem(new GUIContent(I18n.L(I18n.Keys.GraphShowLongEdges)), ShowLongEdges, () => ShowLongEdges = !ShowLongEdges);
            menu.AddItem(new GUIContent(I18n.L(I18n.Keys.ChangesFromParentsShow)), ShowChangesFromParents,
                () => ShowChangesFromParents = !ShowChangesFromParents);
            menu.ShowAsContext();
        }

        /// <summary>
        /// S4-5 / F7：Nested 页（Stash / Submodules / Subtrees 三段 + diff 预览）。
        /// 批2 只落 Stash 段与外壳；Submodule 树中展开与 Subtree 段由后续批次接入。
        /// </summary>
        private VisualElement BuildNestedPage()
        {
            nestedPanel = new NestedPanel();
            nestedPanel.Bind(session);
            nestedPanel.ErrorRaised += msg => SetCommitError(msg);
            return nestedPanel;
        }

        /// <summary>切到 Nested Tab 时重载其数据。</summary>
        private void RefreshNested() => nestedPanel?.Refresh();

        private VisualElement BuildLogPage()
        {
            var outer = new TwoPaneSplitView(1, 300, TwoPaneSplitViewOrientation.Horizontal);
            outer.name = "outer-split";

            // 左：图谱表格（S0-1：MultiColumnListView 两列 —— 契约 (a) 固定宽度图谱列 + 消息列）
            var graphPane = new VisualElement();
            graphPane.style.minWidth = 220;
            graphStatus = new Label(I18n.L(I18n.Keys.GraphLoading)) { name = "history-status" };
            graphStatus.style.whiteSpace = WhiteSpace.NoWrap;
            graphStatus.style.overflow = Overflow.Hidden;
            graphStatus.style.textOverflow = TextOverflow.Ellipsis;
            graphStatus.style.marginLeft = 7;
            graphStatus.style.marginTop = 5;
            graphStatus.style.marginBottom = 4;
            graphStatus.style.fontSize = 11;
            graphStatus.style.opacity = 0.8f;
            graphPane.Add(graphStatus);
            retryHistoryBtn = new Button(RefreshData) { name = "history-retry", text = I18n.L(I18n.Keys.SetupRetry) };
            retryHistoryBtn.style.alignSelf = Align.FlexStart;
            retryHistoryBtn.style.display = DisplayStyle.None;
            graphPane.Add(retryHistoryBtn);
            firstVersionButton = new Button(ReviewFirstVersion)
            {
                name = "review-first-version",
                text = I18n.L(I18n.Keys.FirstVersionReview),
            };
            firstVersionButton.style.display = DisplayStyle.None;
            firstVersionButton.style.alignSelf = Align.FlexStart;
            graphPane.Add(firstVersionButton);
            // GraphTable 仍作数据/几何提供者（SetData/BuildGraphCell/BuildMessageCell/Select），
            // 不再作为 VisualElement 挂进 ScrollView——行由 MultiColumnListView 虚拟化创建
            graphTable = new GraphTable();
            graphTable.RowSelected += ShowCommitDetail;
            // 长边箭头点击跳转（作者 GUI 验收：折叠要"看得出 + 可点击跳转"）。
            // GraphTable.OnGraphCellClicked 命中箭头时会 Select(arrowTarget)，
            // 此处补两件它做不了的：把目标行滚进可见区 + 同步列表选中态。
            graphTable.ArrowClicked += row =>
            {
                if (row < 0 || row >= logEntries.Count) return;
                graphList?.ScrollToItem(row);
                graphList?.SetSelection(row);
                ShowCommitDetail(row);
            };
            graphTable.RowColorsChanged = (previous, current) =>
                graphList.Query<VisualElement>(className: GraphTable.HistoryCellClass).ForEach(cell =>
                {
                    if (cell.userData is int row && (row == previous || row == current))
                        graphTable.ApplyRowBackground(cell, row);
                });

            // S0-1 / 契约 (a)：图谱列固定宽 + 消息列弹性。
            // 注意 API 事实（2026-10-14 探针实证）：MultiColumnListView 自身**不接受**
            // makeItem/bindItem（赋值抛 UnityException "moved to ListView and TreeView"）——
            // 单元格工厂在 Column 上（makeCell/bindCell），外层只管 columns/选区。
            // 契约 §1「makeItem/bindItem 全部可用」的表述据此修正。
            // S4-4 / L5：列定义走 GraphColumnsModel（列可显隐、宽可记），
            // 只有可见列会进 Columns
            graphColumnDefs = GraphColumnsModel.BuildDefaults();
            GraphColumnsModel.LoadState(graphColumnDefs);
            var graphColumns = new Columns();
            foreach (var def in GraphColumnsModel.VisibleOnly(graphColumnDefs))
            {
                var col = new Column
                {
                    name = def.Id + "-col",
                    title = def.I18nKey == null ? string.Empty : I18n.L(def.I18nKey),
                    stretchable = def.Stretchable,
                };
                // 宽度分配见 RebuildGraphColumns 里的实测结论：
                // 弹性列不碰 width；非弹性列给死宽度。
                // （同格方案下已无 Graph 列，无需"Graph 不设 width"的特例。）
                if (!def.Stretchable)
                {
                    col.width = def.Width;
                    col.minWidth = def.MinWidth;
                    col.maxWidth = 600;
                }
                // 显式关掉列边界拖拽（Column.resizable 默认为 true，UITK 默认可拖）——
                // 作者 GUI 验收：自适应即可，拖动反而遮挡。
                col.resizable = false;
                BindColumn(col, def);
                graphColumns.Add(col);
            }

            graphList = new MultiColumnListView(graphColumns)
            {
                fixedItemHeight = GraphTable.RowHeight,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                // L22 / S3-6：多选是 L19 多选详情的前置。UITK ListView 原生支持
                // Ctrl 追加 / Shift 区间（键盘），此处只打开开关、语义由 selectedIndicesChanged 消费
                selectionType = SelectionType.Multiple,
                showAlternatingRowBackgrounds = AlternatingRowBackground.None,
            };
            graphList.name = "graph-list";
            graphList.style.flexGrow = 1f;

            WireGraphList();
            graphPane.Add(graphList);

            AttachHistoryOverlay();

            // S3-5：speed search 状态提示（输入中显示累积串）
            speedStatusLabel = new Label();
            speedStatusLabel.name = "speed-status";
            speedStatusLabel.style.color = new Color(0.5f, 0.7f, 0.9f, 1f);
            graphPane.Add(speedStatusLabel);
            // P2-b：加载更早历史（无更多时隐藏——不给无意义的常驻按钮）
            loadMoreBtn = new Button(LoadMoreHistory) { text = I18n.L(I18n.Keys.GraphLoadMore) };
            loadMoreBtn.name = "btn-load-more";
            loadMoreBtn.style.display = DisplayStyle.None;
            graphPane.Add(loadMoreBtn);
            outer.Add(graphPane);

            var inner = new TwoPaneSplitView(0, 165, TwoPaneSplitViewOrientation.Vertical);
            inner.name = "inner-split";
            changesTree = new ChangesTree(ChangesTree.Mode.ReadOnly) { name = "history-changes-tree" };
            changesTree.ContextActionProvider = HistoryFileActions;
            changesTree.SelectionChanged += item => PreviewHistoryFile(item);
            changesTree.ItemChosen += OpenCommitFileDiff;
            var changedFiles = new VisualElement();
            changedFiles.style.flexDirection = FlexDirection.Column;
            changedFiles.style.minHeight = 0;
            showParentChangesButton = new Button(() => ShowChangesFromParents = true)
            {
                name = "show-parent-changes",
                text = I18n.L(I18n.Keys.ChangesFromParentsShow),
            };
            showParentChangesButton.style.display = DisplayStyle.None;
            showParentChangesButton.style.alignSelf = Align.FlexStart;
            showParentChangesButton.style.marginLeft = 7;
            showParentChangesButton.style.marginTop = 5;
            changedFiles.Add(showParentChangesButton);
            changedFiles.Add(changesTree);
            inner.Add(changedFiles);
            historyDiff = new FileDiffPreview(historical: true, saveHistoricalFile: SaveHistoricalFile,
                restoreHistoricalAsset: RestoreHistoricalAsset);
            var detailScroll = new ScrollView(ScrollViewMode.Vertical);
            detailScroll.Add(BuildVersionExportControls());
            detailText = new Label(I18n.L(I18n.Keys.SelectACommit));
            detailText.style.whiteSpace = WhiteSpace.Normal;
            detailText.style.paddingLeft = 6;
            detailText.style.paddingRight = 6;
            detailText.style.paddingTop = 6;
            detailText.style.paddingBottom = 6;
            detailScroll.Add(detailText);
            detailScroll.style.minHeight = 70;
            var previewAndDetails = new TwoPaneSplitView(1, 108, TwoPaneSplitViewOrientation.Vertical)
            {
                name = "history-preview-split",
            };
            previewAndDetails.Add(historyDiff);
            previewAndDetails.Add(detailScroll);
            inner.Add(previewAndDetails);
            outer.Add(inner);

            return outer;
        }

        /// <summary>
        /// Commit 页（JetBrains Commit toolwindow 语义）：左 = 工作区勾选树（勾选=暂存）；
        /// 右 = 摘要/详情 + amend/signoff/no-verify + 提交按钮 + 错误条。
        /// </summary>
        private VisualElement BuildCommitPage()
        {
            var page = new VisualElement();
            page.name = "page-commit";
            page.style.flexGrow = 1f;

            var split = new TwoPaneSplitView(0, 330, TwoPaneSplitViewOrientation.Horizontal);
            split.name = "commit-split";

            var left = new ScrollView(ScrollViewMode.Vertical) { name = "working-groups-scroll" };
            left.style.flexGrow = 1f;
            left.style.minHeight = 0;
            var selectionHint = new Label(I18n.L(I18n.Keys.ChangesSelectionHint)) { name = "changes-selection-hint" };
            selectionHint.style.whiteSpace = WhiteSpace.Normal;
            selectionHint.style.marginLeft = 6;
            selectionHint.style.marginTop = 4;
            selectionHint.style.marginBottom = 5;
            left.Add(selectionHint);

            // 1) Conflicts（merge/rebase 在途的未解决条目）
            var conflictedFold = new Foldout { text = I18n.L(I18n.Keys.CommitConflictedGroup) };
            conflictedFold.name = "conflicted-fold";
            conflictedFold.value = true;
            conflictedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            conflictedTree.name = "conflicted-tree";
            conflictedTree.ToggleChanged += (item, staged) => OnUnstagedTreeToggle(item, staged);
            conflictedTree.ItemChosen += OpenFileDiff;
            conflictedTree.SelectionChanged += item => PreviewWorkingFile(conflictedTree, item);
            conflictedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            conflictedFold.Add(conflictedTree);
            left.Add(conflictedFold);

            // 2) Staged
            var stagedFold = new Foldout { text = I18n.L(I18n.Keys.CommitStagedGroup) };
            stagedFold.name = "staged-fold";
            this.stagedFold = stagedFold;
            stagedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            stagedTree.name = "commit-tree"; // 冒烟/既有代码兼容名
            stagedTree.ToggleChanged += (item, staged) => OnStagedTreeToggle(item, staged);
            stagedTree.RowDragStarted += it => BeginDrag(CommitDropZone.Staged, it);
            stagedTree.ItemChosen += OpenFileDiff;
            stagedTree.SelectionChanged += item => PreviewWorkingFile(stagedTree, item);
            stagedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            stagedFold.Add(stagedTree);
            left.Add(stagedFold);
            WireDropTarget(stagedFold, CommitDropZone.Staged);

            // 3) Changes（未暂存的已跟踪改动）
            var unstagedFold = new Foldout { text = I18n.L(I18n.Keys.CommitChangesGroup) };
            unstagedFold.name = "changes-fold";
            this.unstagedFold = unstagedFold;
            unstagedFold.value = true;
            unstagedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            unstagedTree.name = "unstaged-tree";
            unstagedTree.ToggleChanged += (item, staged) => OnUnstagedTreeToggle(item, staged);
            unstagedTree.RowDragStarted += it => BeginDrag(CommitDropZone.Changes, it);
            unstagedTree.ItemChosen += OpenFileDiff;
            unstagedTree.SelectionChanged += item => PreviewWorkingFile(unstagedTree, item);
            unstagedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            unstagedFold.Add(unstagedTree);
            left.Add(unstagedFold);
            WireDropTarget(unstagedFold, CommitDropZone.Changes);

            // 4) Untracked（从未纳入版本管理的文件）
            var untrackedFold = new Foldout { text = I18n.L(I18n.Keys.CommitUntrackedGroup) };
            untrackedFold.name = "untracked-fold";
            untrackedFold.value = true;
            untrackedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            untrackedTree.name = "untracked-tree";
            untrackedTree.ToggleChanged += (item, staged) => OnUnstagedTreeToggle(item, staged);
            untrackedTree.ItemChosen += OpenFileDiff;
            untrackedTree.SelectionChanged += item => PreviewWorkingFile(untrackedTree, item);
            untrackedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            untrackedFold.Add(untrackedTree);
            left.Add(untrackedFold);

            // 5) Ignored（.gitignore 命中；只读展示——ignored 文件不参与暂存/撤销，
            //    故 Mode.ReadOnly 且不接 ToggleChanged。默认折叠：它常很长且不是主流程）
            var ignoredFold = new Foldout { text = I18n.L(I18n.Keys.CommitIgnoredGroup) };
            ignoredFold.name = "ignored-fold";
            ignoredFold.value = false;
            ignoredTree = new ChangesTree(ChangesTree.Mode.ReadOnly);
            ignoredTree.name = "ignored-tree";
            ignoredTree.ItemChosen += OpenFileDiff;
            ignoredTree.SelectionChanged += item => PreviewWorkingFile(ignoredTree, item);
            ignoredTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            ignoredFold.Add(ignoredTree);
            left.Add(ignoredFold);

            split.Add(left);

            var editor = new VisualElement();
            editor.RegisterCallback<KeyDownEvent>(SubmitDraftWithKeyboard, TrickleDown.TrickleDown);
            editor.style.flexDirection = FlexDirection.Column;
            editor.style.flexGrow = 1f;
            editor.style.paddingLeft = 6;
            editor.style.paddingRight = 6;
            editor.style.paddingTop = 4;
            editor.style.paddingBottom = 4;

            editor.Add(new Label(I18n.L(I18n.Keys.CommitSummaryLabel)));
            msgSummary = new TextField();
            msgSummary.name = "msg-summary";
            msgSummary.RegisterValueChangedCallback(_ => CommitDraftEdited());
            editor.Add(msgSummary);
            commitDraftHint = new Label(I18n.L(I18n.Keys.CommitDraftRestored)) { name = "commit-draft-restored" };
            commitDraftHint.style.whiteSpace = WhiteSpace.Normal;
            UpdateCommitDraftHint();
            editor.Add(commitDraftHint);

            editor.Add(new Label(I18n.L(I18n.Keys.CommitBodyLabel)));
            msgBody = new TextField { name = "msg-body", multiline = true };
            msgBody.style.height = 110;
            msgBody.style.whiteSpace = WhiteSpace.Normal;
            msgBody.RegisterValueChangedCallback(_ => CommitDraftEdited());
            editor.Add(msgBody);

            var opts = new VisualElement { name = "commit-options" };
            opts.style.flexDirection = FlexDirection.Row;
            opts.style.flexWrap = Wrap.Wrap;
            opts.style.alignItems = Align.Center;
            opts.style.paddingTop = 2;
            opts.style.paddingBottom = 2;
            // M3 P1：模板/最近消息下拉
            templateBtn = new Button(ShowMessageTemplateMenu) { text = I18n.L(I18n.Keys.CommitTemplates) };
            templateBtn.style.marginRight = 8;
            opts.Add(templateBtn);
            optAmend = new Toggle { name = "commit-amend", text = I18n.L(I18n.Keys.CommitAmend) };
            optSignoff = new Toggle { name = "commit-signoff", text = I18n.L(I18n.Keys.CommitSignoff) };
            optNoVerify = new Toggle { name = "commit-no-verify", text = I18n.L(I18n.Keys.CommitNoVerify) };
            opts.Add(optAmend);
            opts.Add(optSignoff);
            opts.Add(optNoVerify);
            editor.Add(opts);

            // S3-10 / C10：Commit All 开关（无 staged 时允许直接提交全部 tracked 改动）。
            // JetBrains GitStageCommitPanel.kt:107-116 语义；偏好经 EditorPrefs 持久化。
            var commitAllRow = new VisualElement();
            commitAllRow.style.flexDirection = FlexDirection.Row;
            commitAllRow.style.alignItems = Align.Center;
            commitAllRow.style.paddingTop = 2;
            optCommitAll = new Toggle { text = I18n.L(I18n.Keys.CommitAllToggle) };
            optCommitAll.tooltip = I18n.L(I18n.Keys.CommitAllHint);
            optCommitAll.value = EditorPrefs.GetBool(PrefCommitAll, false);
            optCommitAll.RegisterValueChangedCallback(v =>
            {
                EditorPrefs.SetBool(PrefCommitAll, v.newValue);
                UpdateCommitButton();
            });
            commitAllRow.Add(optCommitAll);
            editor.Add(commitAllRow);

            // S4-2：拖放暂存开关（默认开；关掉后分区不接受拖放，仅勾选/右键仍可用）
            var dragRow = new VisualElement();
            dragRow.style.flexDirection = FlexDirection.Row;
            dragRow.style.alignItems = Align.Center;
            dragRow.style.paddingTop = 2;
            var optDrag = new Toggle { text = I18n.L(I18n.Keys.CommitDragToggle) };
            optDrag.name = "opt-dragdrop";
            optDrag.value = DragDropEnabled;
            optDrag.RegisterValueChangedCallback(v => DragDropEnabled = v.newValue);
            dragRow.Add(optDrag);
            editor.Add(dragRow);

            // S2-10：Author 覆盖（矩阵 C7/C8；JetBrains GitCommitOptions.kt:91 语义）
            var authorRow = new VisualElement();
            authorRow.style.flexDirection = FlexDirection.Row;
            authorRow.style.alignItems = Align.Center;
            authorRow.style.paddingTop = 2;
            var authorLabel = new Label(I18n.L(I18n.Keys.CommitAuthor));
            authorLabel.style.width = 90;
            authorRow.Add(authorLabel);
            authorField = new TextField();
            authorField.style.flexGrow = 1f;
            authorField.style.flexBasis = 0;
            authorField.style.minWidth = 0;
            authorField.tooltip = I18n.L(I18n.Keys.CommitAuthorHint);
            authorField.RegisterValueChangedCallback(_ => UpdateAuthorMismatch());
            authorRow.Add(authorField);
            editor.Add(authorRow);
            authorMismatch = new Label();
            authorMismatch.style.color = new Color(0.85f, 0.65f, 0.15f, 1f);
            authorMismatch.style.paddingLeft = 90;
            authorMismatch.style.display = DisplayStyle.None;
            authorMismatch.style.whiteSpace = WhiteSpace.Normal;
            editor.Add(authorMismatch);

            commitIdentityEditor = BuildCommitIdentityEditor();
            editor.Add(commitIdentityEditor);

            var btns = new VisualElement();
            btns.style.flexDirection = FlexDirection.Row;
            btns.style.paddingTop = 2;
            commitButton = new Button(CommitNow)
            {
                name = "commit-submit",
                text = I18n.L(I18n.Keys.CommitButton),
                tooltip = I18n.L(I18n.Keys.CommitKeyboardHint, UseCommandForCommit ? "⌘+Enter" : "Ctrl+Enter"),
            };
            commitButton.SetEnabled(false);
            var refreshBtn = new Button(RefreshWorkingStatus) { text = I18n.L(I18n.Keys.CommitRefresh) };
            btns.Add(commitButton);
            btns.Add(refreshBtn);

            commitError = new Label { name = "commit-error" };
            commitError.style.color = new Color(0.88f, 0.32f, 0.32f);
            commitError.style.whiteSpace = WhiteSpace.Normal;
            commitError.style.paddingTop = 4;
            workingDiff = new FileDiffPreview(historical: false, resolveConflicts: OpenMerge3);
            var draftScroll = new ScrollView(ScrollViewMode.Vertical) { name = "commit-draft" };
            draftScroll.style.minHeight = 100;
            draftScroll.contentContainer.style.width = Length.Percent(100);
            draftScroll.Add(editor);
            var reviewSplit = new TwoPaneSplitView(1, 215, TwoPaneSplitViewOrientation.Vertical) { name = "working-preview-split" };
            reviewSplit.style.flexGrow = 1f;
            reviewSplit.Add(workingDiff);
            reviewSplit.Add(draftScroll);
            var review = new VisualElement();
            review.style.flexGrow = 1f;
            review.Add(reviewSplit);
            review.Add(btns);
            review.Add(commitError);
            review.Add(BuildSavedCommitFeedback());
            split.Add(review);
            page.Add(split);
            return page;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorUpdate;
            StopSavedNoticePulse();
            I18n.LanguageChanged -= OnLanguageChanged;
            CommitDraftFinished -= OnCommitDraftFinished;
            commitDraftKey = null;
            historyRequest?.Cancel();
            historyRequest = null;
            workspaceRead = null;
            workspaceReadRequested = false;
            session?.Dispose();
            session = null;
        }
    }
}
