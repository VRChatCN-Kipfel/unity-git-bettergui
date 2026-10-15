using System;
using System.Collections.Generic;
using System.Threading;
using KF.GitUI.GitExt;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    /// <summary>Nested 面板的三段。</summary>
    public enum NestedSection
    {
        Stash,
        Submodule,
        Subtree,
    }

    /// <summary>
    /// Nested 面板的行数据（S4-5 / 矩阵 F2/F5/F7；设计文档 §3.2）。
    /// 刻意不复用 <see cref="ChangeItem"/>：后者是"文件路径 + 状态"语义，
    /// 而 stash 行没有路径、子模块行的 sha 也不是文件状态——硬塞会让
    /// ReadOnly/Checkable 两种 Mode 的逻辑都变脏。
    /// </summary>
    public sealed class NestedItem
    {
        /// <summary>所属段（决定 UI 归属与可用操作）。</summary>
        public NestedSection Section;

        /// <summary>行主文本（stash 行 = <c>stash@{n}</c>；子模块行 = path）。</summary>
        public string Title = string.Empty;

        /// <summary>副文本（stash = "branch: message"；子模块 = sha 短串）。</summary>
        public string Detail = string.Empty;

        /// <summary>stash 定位串（仅 Stash 段；<c>stash@{n}</c>）。</summary>
        public string StashRef;

        /// <summary>归属提交 hash（stash 段供 diff 预览用）。</summary>
        public string CommitId;

        /// <summary>子模块路径（仅 Submodule 段）。</summary>
        public string SubmodulePath;

        /// <summary>该行是否可执行操作（false = 例如"加载失败"提示行）。</summary>
        public bool Actionable = true;

        /// <summary>构造一个 stash 行（null 入参返回 null）。</summary>
        public static NestedItem FromStash(StashInfo stash)
        {
            if (stash == null) return null;
            var detail = string.IsNullOrEmpty(stash.Branch)
                ? (stash.Message ?? string.Empty)
                : stash.Branch + ": " + (stash.Message ?? string.Empty);
            return new NestedItem
            {
                Section = NestedSection.Stash,
                Title = stash.Ref,
                Detail = detail,
                StashRef = stash.Ref,
                CommitId = stash.Hash,
            };
        }

        /// <summary>构造一个子模块行（null 入参返回 null）。</summary>
        public static NestedItem FromSubmodule(SubmoduleInfo sm)
        {
            if (sm == null) return null;
            var sha = string.IsNullOrEmpty(sm.Sha)
                ? string.Empty
                : sm.Sha.Substring(0, Math.Min(8, sm.Sha.Length));
            return new NestedItem
            {
                Section = NestedSection.Submodule,
                Title = sm.Path ?? string.Empty,
                Detail = sha,
                SubmodulePath = sm.Path,
            };
        }
    }

    /// <summary>
    /// Nested 面板（S4-5 / 矩阵 F2+F5+F7）：左树三段（Stash / Submodules / Subtrees）、
    /// 右 diff 预览区。设计文档 §3.2；本批（批2）只落 Stash 段与外壳，
    /// Submodule 树中展开（③）与 Subtree 段由后续批次接入。
    /// </summary>
    public sealed class NestedPanel : VisualElement
    {
        /// <summary>选中行变化（供 GitWindow 更新右侧 diff 预览）。</summary>
        public event Action<NestedItem> ItemSelected;

        /// <summary>请求显示错误（主窗统一呈现）。</summary>
        public event Action<string> ErrorRaised;

        private readonly List<NestedItem> stashItems = new List<NestedItem>();
        private ListView stashList;
        private Label stashHint;
        private Button saveStashBtn;
        private Button applyBtn;
        private Button popBtn;
        private Button dropBtn;
        private Button clearBtn;

        /// <summary>右侧 diff 宿主（批3：选中 stash 后往里塞 DiffViewer）。</summary>
        private VisualElement diffHost;

        /// <summary>当前预览的 stash ref（避免重复加载同一行）。</summary>
        private string previewingRef;
        private GitSession session;

        /// <summary>绑会话（窗口 OnEnable 时调）。</summary>
        public void Bind(GitSession s) => session = s;

        public NestedPanel()
        {
            style.flexGrow = 1f;
            style.flexDirection = FlexDirection.Row;

            var left = new VisualElement();
            left.style.width = 320;
            left.style.flexDirection = FlexDirection.Column;

            // ---- Stash 段 ----
            var stashFold = new Foldout { text = I18n.L(I18n.Keys.NestedStashGroup) };
            stashFold.name = "nested-stash-fold";
            stashFold.value = true;

            var ops = new VisualElement();
            ops.style.flexDirection = FlexDirection.Row;
            ops.style.paddingLeft = 4;
            ops.style.paddingBottom = 2;
            saveStashBtn = new Button(OnSaveStash) { text = I18n.L(I18n.Keys.NestedActionSaveStash) };
            saveStashBtn.name = "btn-save-stash";
            saveStashBtn.style.fontSize = 11;
            ops.Add(saveStashBtn);
            stashFold.Add(ops);

            stashHint = new Label(I18n.L(I18n.Keys.NestedStashEmpty));
            stashHint.style.fontSize = 11;
            stashHint.style.color = new Color(0.6f, 0.65f, 0.7f, 1f);
            stashHint.style.paddingLeft = 4;
            stashFold.Add(stashHint);

            stashList = new ListView(stashItems, 34f, MakeStashRow, BindStashRow)
            {
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Single,
            };
            stashList.name = "nested-stash-list";
            stashList.style.flexGrow = 1f;
            stashList.selectionType = SelectionType.Single;
            stashFold.Add(stashList);

            var stashOps = new VisualElement();
            stashOps.style.flexDirection = FlexDirection.Row;
            stashOps.style.paddingLeft = 4;
            applyBtn = new Button(OnApply) { text = I18n.L(I18n.Keys.NestedActionApply) };
            popBtn = new Button(OnPop) { text = I18n.L(I18n.Keys.NestedActionPop) };
            dropBtn = new Button(OnDrop) { text = I18n.L(I18n.Keys.NestedActionDrop) };
            clearBtn = new Button(OnClear) { text = I18n.L(I18n.Keys.NestedActionClear) };
            foreach (var b in new[] { applyBtn, popBtn, dropBtn, clearBtn })
            {
                b.style.fontSize = 11;
                b.style.marginRight = 3;
                stashOps.Add(b);
            }
            stashFold.Add(stashOps);
            left.Add(stashFold);

            Add(left);

            // ---- 右侧 diff 预览（批3：stash 选中后经 DiffViewer.Open 显示）----
            diffHost = new VisualElement();
            diffHost.name = "nested-diff";
            diffHost.style.flexGrow = 1f;
            Add(diffHost);

            stashList.selectionChanged += OnStashSelectionChanged;
            UpdateStashButtons();
        }

        /// <summary>选中变化 → 加载该 stash 的 diff 到右侧（批3）。</summary>
        private void OnStashSelectionChanged(System.Collections.Generic.IEnumerable<object> _)
        {
            UpdateStashButtons();
            var it = SelectedStash();
            ItemSelected?.Invoke(it);
            if (it == null || !it.Actionable) { previewingRef = null; return; }
            if (it.StashRef == previewingRef) return; // 同一行不重载
            previewingRef = it.StashRef;
            LoadStashPreview(it);
        }

        /// <summary>后台取 stash diff → 主线程 DiffViewer.Open（批3）。</summary>
        private void LoadStashPreview(NestedItem item)
        {
            if (session == null || item == null) return;
            var sessionCopy = session;
            var refCopy = item.StashRef;
            var title = item.Title;
            if (!string.IsNullOrEmpty(item.Detail)) title += "  " + item.Detail;
            var ctx = SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                string diff = null;
                string error = null;
                try { diff = sessionCopy.ShowStashChanges(refCopy); }
                catch (Exception ex) { error = ex.Message; }
                ctx?.Post(_ =>
                {
                    if (refCopy != previewingRef) return; // 已切到别的行，丢弃过期结果
                    diffHost.Clear();
                    if (error != null)
                    {
                        var err = new Label(string.Format(I18n.L(I18n.Keys.NestedLoadFailed), error));
                        err.style.color = new Color(0.85f, 0.45f, 0.45f, 1f);
                        diffHost.Add(err);
                        return;
                    }
                    var rows = DiffRows.Build(UnifiedDiffParser.Parse(diff));
                    DiffViewer.Open(sessionCopy, title, diff, rows, false, null, null);
                }, null);
            });
        }

        // ---- Stash 行 ----

        private VisualElement MakeStashRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Column;
            row.style.height = 34f;
            row.style.paddingLeft = 4;
            row.style.paddingTop = 2;
            var title = new Label { name = "title" };
            title.style.fontSize = 12;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            row.Add(title);
            var detail = new Label { name = "detail" };
            detail.style.fontSize = 10;
            detail.style.color = new Color(0.62f, 0.66f, 0.72f, 1f);
            row.Add(detail);
            GitContextMenu.Attach(row, () => BuildStashRowActions(row.userData as NestedItem));
            return row;
        }

        private void BindStashRow(VisualElement el, int index)
        {
            if (index < 0 || index >= stashItems.Count) return;
            var it = stashItems[index];
            el.userData = it;
            el.Q<Label>("title").text = it.Title;
            el.Q<Label>("detail").text = it.Detail;
        }

        private IEnumerable<IGitContextAction> BuildStashRowActions(NestedItem item)
        {
            if (item == null || !item.Actionable) yield break;
            yield return new DelegateAction("nested.stash.apply", I18n.L(I18n.Keys.NestedActionApply), () => ApplyRef(item));
            yield return new DelegateAction("nested.stash.pop", I18n.L(I18n.Keys.NestedActionPop), () => PopRef(item));
            yield return new DelegateAction("nested.stash.drop", I18n.L(I18n.Keys.NestedActionDrop), () => DropRef(item));
        }

        // ---- 操作 ----

        private NestedItem SelectedStash() => stashList?.selectedItem as NestedItem;

        private void OnSaveStash()
        {
            if (session == null) return;
            var msg = PromptDialog.Show(I18n.L(I18n.Keys.NestedActionSaveStash),
                I18n.L(I18n.Keys.NestedActionSaveStash), string.Empty);
            if (msg == null) return; // 取消
            RunAsync(() => session.StashSave(msg), true);
        }

        private void OnApply()
        {
            var it = SelectedStash();
            if (it != null) ApplyRef(it);
        }

        private void OnPop()
        {
            var it = SelectedStash();
            if (it != null) PopRef(it);
        }

        private void OnDrop()
        {
            var it = SelectedStash();
            if (it != null) DropRef(it);
        }

        private void OnClear()
        {
            if (session == null) return;
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.NestedActionClear),
                    I18n.L(I18n.Keys.NestedActionClear), I18n.L(I18n.Keys.DialogOk),
                    I18n.L(I18n.Keys.DialogCancel)))
                return;
            RunAsync(() => session.StashClear(), true);
        }

        private void ApplyRef(NestedItem item) => RunAsync(() => session.StashApply(item.StashRef), true);

        private void PopRef(NestedItem item) => RunAsync(() => session.StashPop(item.StashRef), true);

        private void DropRef(NestedItem item)
        {
            if (session == null || item == null) return;
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.NestedActionDrop),
                    I18n.L(I18n.Keys.NestedActionDrop), I18n.L(I18n.Keys.DialogOk),
                    I18n.L(I18n.Keys.DialogCancel)))
                return;
            RunAsync(() => session.StashDrop(item.StashRef), true);
        }

        /// <summary>后台跑 git 操作 → 主线程刷列表；失败弹归因后的文案。</summary>
        private void RunAsync(Action op, bool refreshAfter)
        {
            var sessionCopy = session;
            if (sessionCopy == null) return;
            var ctx = SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    op();
                    if (refreshAfter)
                        ctx?.Post(_ => Refresh(), null);
                }
                catch (Exception ex)
                {
                    var kind = GitSession.ClassifyStashApplyFailure(ex.Message);
                    var msg = kind == null ? ex.Message : kind.Value.ToString();
                    ctx?.Post(_ => ErrorRaised?.Invoke(msg), null);
                }
            });
        }

        /// <summary>重载三段数据。</summary>
        public void Refresh()
        {
            if (session == null) return;
            var sessionCopy = session;
            var ctx = SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                List<StashInfo> stashes = null;
                string error = null;
                try { stashes = sessionCopy.StashList(); }
                catch (Exception ex) { error = ex.Message; }

                ctx?.Post(_ =>
                {
                    stashItems.Clear();
                    if (error != null)
                    {
                        stashItems.Add(new NestedItem
                        {
                            Section = NestedSection.Stash,
                            Title = string.Format(I18n.L(I18n.Keys.NestedLoadFailed), error),
                            Actionable = false,
                        });
                    }
                    else if (stashes != null)
                    {
                        foreach (var s in stashes) stashItems.Add(NestedItem.FromStash(s));
                    }
                    stashList.Rebuild();
                    stashList.SetSelectionWithoutNotify(new List<int>());
                    stashHint.style.display = stashItems.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                    UpdateStashButtons();
                }, null);
            });
        }

        private void UpdateStashButtons()
        {
            var hasSelection = SelectedStash() != null;
            var hasRows = stashItems.Count > 0 && stashItems[0].Actionable;
            applyBtn?.SetEnabled(hasSelection);
            popBtn?.SetEnabled(hasSelection);
            dropBtn?.SetEnabled(hasSelection);
            clearBtn?.SetEnabled(hasRows);
        }
    }
}
