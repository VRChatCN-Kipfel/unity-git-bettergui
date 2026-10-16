using System;
using System.Collections.Generic;
using System.IO;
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

        /// <summary>副文本（stash = "branch: message"；子模块行 = sha 短串）。</summary>
        public string Detail = string.Empty;

        /// <summary>stash 定位串（仅 Stash 段；<c>stash@{n}</c>）。</summary>
        public string StashRef;

        /// <summary>归属提交 hash（stash 段供 diff 预览用）。</summary>
        public string CommitId;

        /// <summary>子模块路径（仅 Submodule 段）。</summary>
        public string SubmodulePath;

        /// <summary>subtree 前缀（仅 Subtree 段；如 <c>vendor/child</c>）。</summary>
        public string SubtreePrefix;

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
    /// 右 diff 预览区。设计文档 §3.2。批2 落外壳与 Stash 段，批3 接 stash diff 预览，
    /// 批6 落 Submodule 段与树中展开（③），Subtree 段由批7 接入。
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

        private readonly List<NestedItem> submoduleItems = new List<NestedItem>();
        private ListView submoduleList;
        private Label submoduleHint;

        private readonly List<NestedItem> treeItems = new List<NestedItem>();
        private ListView treeList;
        private Label treeHint;

        /// <summary>右侧 diff 宿主（批3：选中 stash 后往里塞 DiffViewer）。</summary>
        private VisualElement diffHost;

        /// <summary>当前预览的 stash ref（避免重复加载同一行）。</summary>
        private string previewingRef;
        private GitSession session;

        /// <summary>展开深度（D3：默认 4，0 = 无限）。EditorPrefs 持久化。</summary>
        private int ExpandDepth
        {
            get => EditorPrefs.GetInt(PrefExpandDepth, DefaultExpandDepth);
            set => EditorPrefs.SetInt(PrefExpandDepth, value);
        }

        private const string PrefExpandDepth = "kf.gitui.nested.expandDepth";
        private const int DefaultExpandDepth = 4;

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

            // ---- Submodules 段（批6：树中展开 ③）----
            var subFold = new Foldout { text = I18n.L(I18n.Keys.NestedSubmoduleGroup) };
            subFold.name = "nested-submodule-fold";
            subFold.value = true;

            var subOps = new VisualElement();
            subOps.style.flexDirection = FlexDirection.Row;
            subOps.style.paddingLeft = 4;
            subOps.style.paddingBottom = 2;
            var subUpdateBtn = new Button(OnSubmoduleUpdate) { text = I18n.L(I18n.Keys.NestedActionUpdate) };
            subUpdateBtn.name = "btn-submodule-update";
            subUpdateBtn.style.fontSize = 11;
            subOps.Add(subUpdateBtn);
            subFold.Add(subOps);

            // D3：展开深度开关（真递归懒加载的保险丝；软链/相对路径可能造成视觉死循环）
            var depthRow = new VisualElement();
            depthRow.style.flexDirection = FlexDirection.Row;
            depthRow.style.alignItems = Align.Center;
            depthRow.style.paddingLeft = 4;
            var depthLabel = new Label(I18n.L(I18n.Keys.NestedExpandDepth));
            depthLabel.style.fontSize = 11;
            depthRow.Add(depthLabel);
            var depthField = new IntegerField { value = ExpandDepth };
            depthField.name = "nested-expand-depth";
            depthField.style.width = 44;
            depthField.style.fontSize = 11;
            depthField.RegisterValueChangedCallback(ev =>
            {
                ExpandDepth = ev.newValue < 0 ? 0 : ev.newValue;
            });
            depthRow.Add(depthField);
            subFold.Add(depthRow);

            submoduleHint = new Label(I18n.L(I18n.Keys.NestedSubmoduleEmpty));
            submoduleHint.style.fontSize = 11;
            submoduleHint.style.color = new Color(0.6f, 0.65f, 0.7f, 1f);
            submoduleHint.style.paddingLeft = 4;
            subFold.Add(submoduleHint);

            submoduleList = new ListView(submoduleItems, 34f, MakeSubmoduleRow, BindSubmoduleRow)
            {
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Single,
            };
            submoduleList.name = "nested-submodule-list";
            submoduleList.style.flexGrow = 1f;
            subFold.Add(submoduleList);

            left.Add(subFold);

            left.Add(subFold);

            // ---- Subtrees 段（批7；上游零支持）----
            var treeFold = new Foldout { text = I18n.L(I18n.Keys.NestedSubtreeGroup) };
            treeFold.name = "nested-subtree-fold";
            treeFold.value = true;

            var treeOps = new VisualElement();
            treeOps.style.flexDirection = FlexDirection.Row;
            treeOps.style.paddingLeft = 4;
            treeOps.style.paddingBottom = 2;
            var treePullBtn = new Button(OnSubtreePull) { text = I18n.L(I18n.Keys.NestedActionPull) };
            treePullBtn.name = "btn-subtree-pull";
            treePullBtn.style.fontSize = 11;
            treeOps.Add(treePullBtn);
            treeFold.Add(treeOps);

            treeHint = new Label(I18n.L(I18n.Keys.NestedSubtreeEmpty));
            treeHint.style.fontSize = 11;
            treeHint.style.color = new Color(0.6f, 0.65f, 0.7f, 1f);
            treeHint.style.paddingLeft = 4;
            treeFold.Add(treeHint);

            treeList = new ListView(treeItems, 34f, MakeTreeRow, BindTreeRow)
            {
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Single,
            };
            treeList.name = "nested-subtree-list";
            treeList.style.flexGrow = 1f;
            treeFold.Add(treeList);

            left.Add(treeFold);

            Add(left);

            // ---- 右侧 diff 预览（批3：stash 选中后经 DiffViewer.Open 显示）----
            diffHost = new VisualElement();
            diffHost.name = "nested-diff";
            diffHost.style.flexGrow = 1f;
            Add(diffHost);

            stashList.selectionChanged += OnStashSelectionChanged;
            submoduleList.selectionChanged += OnSubmoduleSelectionChanged;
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

                // 子模块段（批6）
                List<SubmoduleInfo> subs = null;
                string subError = null;
                try { subs = sessionCopy.SubmoduleStatus(); }
                catch (Exception ex) { subError = ex.Message; }
                ctx?.Post(_ =>
                {
                    submoduleItems.Clear();
                    if (subError != null)
                    {
                        submoduleItems.Add(new NestedItem
                        {
                            Section = NestedSection.Submodule,
                            Title = string.Format(I18n.L(I18n.Keys.NestedLoadFailed), subError),
                            Actionable = false,
                        });
                    }
                    else if (subs != null)
                    {
                        foreach (var sm in subs) submoduleItems.Add(NestedItem.FromSubmodule(sm));
                    }
                    submoduleList.Rebuild();
                    submoduleList.SetSelectionWithoutNotify(new List<int>());
                    submoduleHint.style.display = submoduleItems.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                }, null);
            });

            // 子树段（批7）：独立任务，与上面两段并行回填
            LoadSubtrees();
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

        // ---- Submodule 段（批6）----

        private VisualElement MakeSubmoduleRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Column;
            row.style.height = 34f;
            row.style.paddingLeft = 4;
            row.style.paddingTop = 2;
            var title = new Label { name = "title" };
            title.style.fontSize = 12;
            row.Add(title);
            var detail = new Label { name = "detail" };
            detail.style.fontSize = 10;
            detail.style.color = new Color(0.62f, 0.66f, 0.72f, 1f);
            row.Add(detail);
            GitContextMenu.Attach(row, () => BuildSubmoduleRowActions(row.userData as NestedItem));
            return row;
        }

        private void BindSubmoduleRow(VisualElement el, int index)
        {
            if (index < 0 || index >= submoduleItems.Count) return;
            var it = submoduleItems[index];
            el.userData = it;
            el.Q<Label>("title").text = it.Title;
            el.Q<Label>("detail").text = it.Detail;
        }

        private IEnumerable<IGitContextAction> BuildSubmoduleRowActions(NestedItem item)
        {
            if (item == null || !item.Actionable || string.IsNullOrEmpty(item.SubmodulePath)) yield break;
            var path = item.SubmodulePath;
            yield return new DelegateAction("nested.submodule.update", I18n.L(I18n.Keys.NestedActionUpdate),
                () => RunAsync(() => session.SubmoduleUpdate(doInit: true, paths: new[] { path }), true));
        }

        private void OnSubmoduleUpdate()
        {
            if (session == null) return;
            RunAsync(() => session.SubmoduleUpdate(doInit: true), true);
        }

        /// <summary>子模块行选中 → 触发懒加载展开（批6）。</summary>
        private void OnSubmoduleSelectionChanged(System.Collections.Generic.IEnumerable<object> _)
        {
            var idx = submoduleList.selectedIndex;
            if (idx < 0 || idx >= submoduleItems.Count) return;
            var it = submoduleItems[idx];
            if (it.Section != NestedSection.Submodule || string.IsNullOrEmpty(it.SubmodulePath)) return;
            ExpandSubmodule(it, 1);
        }

        /// <summary>
        /// 展开某个子模块行（③树中展开）：懒加载该子仓内的改动列表。
        /// 深度上限由 <see cref="ExpandDepth"/> 控制（0 = 无限）；目录不是仓时
        /// 显示"未初始化"提示行而不是空白（不得静默）。
        /// </summary>
        private void ExpandSubmodule(NestedItem item, int depth)
        {
            if (item == null || string.IsNullOrEmpty(item.SubmodulePath)) return;
            var limit = ExpandDepth;
            if (limit != 0 && depth > limit)
            {
                item.Detail = I18n.L(I18n.Keys.NestedExpandDepthReached);
                submoduleList.Rebuild();
                return;
            }

            var sessionCopy = session;
            if (sessionCopy == null) return;
            var subDir = Path.Combine(sessionCopy.ProjectPath,
                item.SubmodulePath.Replace('/', Path.DirectorySeparatorChar));
            var ctx = SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                List<DirStatusEntry> entries = null;
                string error = null;
                try { entries = sessionCopy.StatusInDir(subDir); }
                catch (Exception ex) { error = ex.Message; }

                ctx?.Post(_ =>
                {
                    item.Detail = error != null
                        ? I18n.L(I18n.Keys.NestedSubmoduleNotRepo)
                        : entries.Count + " change(s)";
                    if (error == null)
                    {
                        foreach (var e in entries)
                        {
                            submoduleItems.Add(new NestedItem
                            {
                                Section = NestedSection.Submodule,
                                Title = "    " + e.Path,
                                Detail = e.Untracked ? "untracked" : (e.Staged ? "staged" : "modified"),
                                Actionable = false, // 批6 只做展示
                            });
                        }
                    }
                    submoduleList.Rebuild();
                }, null);
            });
        }

        // ---- Subtrees 段（批7）----

        private VisualElement MakeTreeRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Column;
            row.style.height = 34f;
            row.style.paddingLeft = 4;
            row.style.paddingTop = 2;
            var title = new Label { name = "title" };
            title.style.fontSize = 12;
            row.Add(title);
            var detail = new Label { name = "detail" };
            detail.style.fontSize = 10;
            detail.style.color = new Color(0.62f, 0.66f, 0.72f, 1f);
            row.Add(detail);
            GitContextMenu.Attach(row, () => BuildTreeRowActions(row.userData as NestedItem));
            return row;
        }

        private void BindTreeRow(VisualElement el, int index)
        {
            if (index < 0 || index >= treeItems.Count) return;
            var it = treeItems[index];
            el.userData = it;
            el.Q<Label>("title").text = it.Title;
            el.Q<Label>("detail").text = it.Detail;
        }

        private IEnumerable<IGitContextAction> BuildTreeRowActions(NestedItem item)
        {
            if (item == null || !item.Actionable || string.IsNullOrEmpty(item.SubtreePrefix)) yield break;
            // 注意：git 的 subtree 标记不含源仓 URL（实测），故不给 "Copy URL" 动作——
            // 没有可靠的 URL 可复制。Pull 由 PromptDialog 向用户询问 URL。
            var prefix = item.SubtreePrefix;
            yield return new DelegateAction("nested.subtree.pull", I18n.L(I18n.Keys.NestedActionPull),
                () => PullSubtree(prefix));
        }

        /// <summary>对指定 prefix 执行 pull（URL 由用户输入，见 PullSubtree 说明）。</summary>
        private void PullSubtree(string prefix)
        {
            if (session == null || string.IsNullOrEmpty(prefix)) return;
            var url = PromptDialog.Show(I18n.L(I18n.Keys.NestedActionPull),
                I18n.L(I18n.Keys.NestedSubtreeGroup) + ": " + prefix, string.Empty);
            if (string.IsNullOrEmpty(url)) return;
            RunAsync(() => session.SubtreePull(prefix, url), true);
        }

        /// <summary>当前选中的 subtree 行（无选中返回 null）。</summary>
        private NestedItem SelectedTree()
        {
            var idx = treeList.selectedIndex;
            if (idx < 0 || idx >= treeItems.Count) return null;
            return treeItems[idx];
        }

        /// <summary>Pull 按钮：对选中行执行（URL 由 <see cref="PullSubtree"/> 询问）。</summary>
        private void OnSubtreePull()
        {
            var it = SelectedTree();
            if (it == null) return;
            PullSubtree(it.SubtreePrefix);
        }

        /// <summary>后台拉 subtree 标记 → 主线程回填（批7）。</summary>
        private void LoadSubtrees()
        {
            if (session == null) return;
            var sessionCopy = session;
            var ctx = SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                List<KF.GitUI.GitExt.SubtreeInfo> subtrees = null;
                string error = null;
                try { subtrees = sessionCopy.SubtreeList(); }
                catch (Exception ex) { error = ex.Message; }
                ctx?.Post(_ =>
                {
                    treeItems.Clear();
                    if (error != null)
                    {
                        treeItems.Add(new NestedItem
                        {
                            Section = NestedSection.Subtree,
                            Title = string.Format(I18n.L(I18n.Keys.NestedLoadFailed), error),
                            Actionable = false,
                        });
                    }
                    else
                    {
                        foreach (var st in subtrees)
                        {
                            treeItems.Add(new NestedItem
                            {
                                Section = NestedSection.Subtree,
                                Title = st.Prefix,
                                Detail = st.SplitHash.Length > 8 ? st.SplitHash.Substring(0, 8) : st.SplitHash,
                                SubtreePrefix = st.Prefix,
                                Actionable = !string.IsNullOrEmpty(st.SplitHash),
                            });
                        }
                    }
                    treeList.Rebuild();
                    treeList.SetSelectionWithoutNotify(new List<int>());
                    treeHint.style.display = treeItems.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                }, null);
            });
        }

    }
}
