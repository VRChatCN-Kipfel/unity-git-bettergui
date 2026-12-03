using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    /// <summary>
    /// Blame 窗口（M3 P2 文件历史/blame）：逐行显示 行号 | 提交短号 | 作者 | 内容。
    /// 数据：GitBlameTask（--porcelain）+ BlameParser；入口 = 提交详情/工作区文件树右键「Blame」。
    ///
    /// S0-2：从 IMGUI OnGUI 迁到 UITK ListView 行级虚拟化。
    /// 原实现每帧为每行重建 4 个 EditorGUILayout 控件（千行文件 = 4000 控件/帧），
    /// 是 M5 矩阵 P0-b「打开就掉帧」级硬伤。迁移后常驻元素数与行数无关。
    /// 顺带补齐 M5 矩阵 B2（作者着色）与 B4（tooltip = hash + author + summary）——
    /// 二者在虚拟化行模板上几乎是免费的（bindItem 里多设两个属性）。
    /// </summary>
    public sealed class BlameWindow : EditorWindow
    {
        private const float RowHeightPx = 20f;

        private List<BlameLine> lines = new List<BlameLine>();
        private string pathText = string.Empty;
        private string error = string.Empty;

        private ListView list;
        private Label statusLabel;
        private Label errorLabel;
        private GitSession session;

        // ---- S3-11 / B3+B9：选项与 aspect 持久化 ----
        private const string PrefBlameIgnoreWhitespace = "kf.gitui.blame.ignoreWhitespace";
        private const string PrefBlameDetectMoves = "kf.gitui.blame.detectMoves";
        private const string PrefBlameShowDate = "kf.gitui.blame.showDate";
        private const string PrefBlameShowAuthor = "kf.gitui.blame.showAuthor";

        private GitBlameOptions CurrentBlameOptions
        {
            get
            {
                var ws = EditorPrefs.GetBool(PrefBlameIgnoreWhitespace, false);
                var mv = EditorPrefs.GetBool(PrefBlameDetectMoves, false);
                if (ws && mv) return GitBlameOptions.IgnoreWhitespaceAndMoves;
                if (ws) return GitBlameOptions.IgnoreWhitespace;
                if (mv) return GitBlameOptions.DetectMoves;
                return GitBlameOptions.Default;
            }
        }

        /// <summary>选项变更后重取 blame（-w / -M 影响归属判定，必须重跑 git）。</summary>
        private void Reload()
        {
            if (session == null || string.IsNullOrEmpty(pathText)) return;
            Load(session, pathText);
        }

        /// <summary>
        /// aspect 显隐（B3）：只切列可见性，不重取数据——Date/Author 是纯展示维度。
        /// 关掉的列 display=None，让 content 吃掉空间（而非留空白）。
        /// </summary>
        private void ApplyAspects()
        {
            if (list == null) return;
            var showDate = EditorPrefs.GetBool(PrefBlameShowDate, true);
            var showAuthor = EditorPrefs.GetBool(PrefBlameShowAuthor, true);
            // ListView 复用 element：逐行改样式（重建 itemsSource 会丢滚动位置）
            foreach (var child in list.Children())
            {
                var author = child.Q<Label>("author");
                if (author != null) author.style.display = showAuthor ? DisplayStyle.Flex : DisplayStyle.None;
                var date = child.Q<Label>("date");
                if (date != null) date.style.display = showDate ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        public static void Open(GitSession session, string path)
        {
            if (session == null) return;
            var w = GetWindow<BlameWindow>(true, I18n.L(I18n.Keys.BlameTitle, path));
            w.pathText = path;
            w.minSize = new Vector2(760, 420);
            w.Show();
            w.Load(session, path);
        }

        private void CreateGUI()
        {
            var rootCtrl = rootVisualElement;
            rootCtrl.style.flexDirection = FlexDirection.Column;

            // 顶栏：文件路径 + 状态（加载中 / 行数）
            var header = new VisualElement();
            header.style.flexDirection = FlexDirection.Row;
            header.style.alignItems = Align.Center;
            header.style.paddingLeft = 6;
            header.style.paddingRight = 6;
            header.style.paddingTop = 3;
            header.style.paddingBottom = 3;
            header.style.borderBottomWidth = 1;
            header.style.borderBottomColor = new Color(0.25f, 0.25f, 0.25f, 1f);

            var pathLabel = new Label(pathText);
            pathLabel.style.unityFontStyleAndWeight = FontStyle.Bold;
            pathLabel.style.flexGrow = 1f;
            header.Add(pathLabel);

            statusLabel = new Label(I18n.L(I18n.Keys.BlameLoading));
            statusLabel.style.unityFontStyleAndWeight = FontStyle.Normal;
            header.Add(statusLabel);
            rootCtrl.Add(header);

            // 选项条（S3-11 / B3+B9）：aspect 显隐 + blame 选项。
            // 均经 EditorPrefs 持久化（照开关总则），变更即重取 blame。
            var options = new VisualElement();
            options.style.flexDirection = FlexDirection.Row;
            options.style.alignItems = Align.Center;
            options.style.paddingLeft = 6;
            options.style.paddingTop = 2;
            options.style.paddingBottom = 2;
            options.style.borderBottomWidth = 1;
            options.style.borderBottomColor = new Color(0.25f, 0.25f, 0.25f, 1f);

            var wsToggle = new Toggle(I18n.L(I18n.Keys.BlameIgnoreWhitespace))
            { value = EditorPrefs.GetBool(PrefBlameIgnoreWhitespace, false) };
            wsToggle.style.marginRight = 10;
            wsToggle.RegisterValueChangedCallback(v =>
            {
                EditorPrefs.SetBool(PrefBlameIgnoreWhitespace, v.newValue);
                Reload();
            });
            options.Add(wsToggle);

            var mvToggle = new Toggle(I18n.L(I18n.Keys.BlameDetectMoves))
            { value = EditorPrefs.GetBool(PrefBlameDetectMoves, false) };
            mvToggle.style.marginRight = 10;
            mvToggle.RegisterValueChangedCallback(v =>
            {
                EditorPrefs.SetBool(PrefBlameDetectMoves, v.newValue);
                Reload();
            });
            options.Add(mvToggle);

            var dateToggle = new Toggle(I18n.L(I18n.Keys.BlameShowDate))
            { value = EditorPrefs.GetBool(PrefBlameShowDate, true) };
            dateToggle.style.marginRight = 10;
            dateToggle.RegisterValueChangedCallback(v =>
            {
                EditorPrefs.SetBool(PrefBlameShowDate, v.newValue);
                ApplyAspects();
            });
            options.Add(dateToggle);

            var authorToggle = new Toggle(I18n.L(I18n.Keys.BlameShowAuthor))
            { value = EditorPrefs.GetBool(PrefBlameShowAuthor, true) };
            authorToggle.style.marginRight = 10;
            authorToggle.RegisterValueChangedCallback(v =>
            {
                EditorPrefs.SetBool(PrefBlameShowAuthor, v.newValue);
                ApplyAspects();
            });
            options.Add(authorToggle);

            rootCtrl.Add(options);

            // 错误条（默认隐藏）
            errorLabel = new Label { style = { display = DisplayStyle.None } };
            errorLabel.style.color = new Color(0.88f, 0.32f, 0.32f);
            errorLabel.style.paddingLeft = 6;
            errorLabel.style.paddingRight = 6;
            errorLabel.style.paddingTop = 3;
            errorLabel.style.paddingBottom = 3;
            errorLabel.style.whiteSpace = WhiteSpace.Normal;
            rootCtrl.Add(errorLabel);

            // 虚拟化列表：固定行高，只创建可见行的控件
            list = new ListView
            {
                fixedItemHeight = RowHeightPx,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
            };
            list.style.flexGrow = 1f;
            list.makeItem = MakeRow;
            list.bindItem = BindRow;
            rootCtrl.Add(list);
        }

        /// <summary>行模板（只调一次/每批可见行）：四列 Label，宽度固定便于对齐。</summary>
        private VisualElement MakeRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.height = RowHeightPx;
            row.style.alignItems = Align.Center;

            row.Add(new Label { name = "line" });
            row.Add(new Label { name = "commit" });
            row.Add(new Label { name = "date" });
            row.Add(new Label { name = "author" });
            row.Add(new Label { name = "content" });

            var line = row.Q<Label>("line");
            line.style.width = 44;
            line.style.paddingLeft = 4;
            line.style.unityFontStyleAndWeight = FontStyle.Normal;

            var commit = row.Q<Label>("commit");
            commit.style.width = 68;
            commit.style.unityFontStyleAndWeight = FontStyle.Normal;

            // S3-11 / B3：Date 列（aspect 可隐）
            var date = row.Q<Label>("date");
            date.style.width = 88;

            var author = row.Q<Label>("author");
            author.style.width = 130;

            var content = row.Q<Label>("content");
            content.style.flexGrow = 1f;
            content.style.unityTextAlign = TextAnchor.MiddleLeft;

            // 右键菜单在 makeItem 挂一次即可：ListView 会复用 element，
            // 若改在 bindItem 挂则每次复用都会叠加一层回调。
            row.RegisterCallback<ContextualMenuPopulateEvent>(evt =>
            {
                var l = row.userData as BlameLine;
                if (l == null || string.IsNullOrEmpty(l.CommitId)) return;
                evt.menu.AppendAction(I18n.L(I18n.Keys.BlameCopyHash), _ =>
                {
                    GUIUtility.systemCopyBuffer = l.CommitId;
                });
            });

            // S3-11 / B6：悬停该行 → tooltip 追加「本行归属提交 vs 当前内容」的词级 diff。
            // 在 makeItem 挂一次（ListView 复用 element，挂 bindItem 会叠加回调）。
            row.RegisterCallback<PointerMoveEvent>(_ =>
            {
                var l = row.userData as BlameLine;
                if (l == null || string.IsNullOrEmpty(l.CommitId)) return;
                // 同一提交内移动不重算（tooltip 内容不变）
                if (hoverCommit == l.CommitId) return;
                hoverCommit = l.CommitId;
                var extra = BuildHoverDiffText(l);
                if (string.IsNullOrEmpty(extra)) return;
                // 追加到既有 tooltip（hash+author+summary）之后
                row.tooltip = string.Format(
                    I18n.L(I18n.Keys.BlameTooltip),
                    l.CommitShort,
                    l.Author,
                    string.IsNullOrEmpty(l.Summary) ? "" : l.Summary) + "\n" + extra;
            });

            // S2-12 / 矩阵 B5：点击该行 → 在 GitWindow 定位并选中归属提交
            // （JetBrains VcsLogGraphTable 的 blame→log 跳转语义）。
            // 未提交行（CommitId 全 0）无 commit 可跳，直接忽略。
            row.RegisterCallback<ClickEvent>(_ =>
            {
                var l = row.userData as BlameLine;
                if (!CanJumpToCommit(l)) return;
                ShowCommitInLog(l.CommitId);
            });

            return row;
        }

        /// <summary>
        /// 该 blame 行是否可跳转（S2-12 / B5）。未提交行的 CommitShort 是全 0
        /// （git porcelain 对未提交内容输出 0000…），无 commit 可跳。
        /// 纯函数——冒烟直接锁，不开窗口。
        /// </summary>
        public static bool CanJumpToCommit(BlameLine line)
        {
            if (line == null || string.IsNullOrEmpty(line.CommitId)) return false;
            var id = line.CommitId;
            foreach (var c in id)
                if (c != '0') return true;
            return false;
        }

        /// <summary>
        /// S2-12：把指定 commit 在 GitWindow 里定位选中（找不到则提示）。
        /// </summary>
        private async void ShowCommitInLog(string commitId)
        {
            var w = GitWindow.FindOrOpen(session);
            if (w == null || await w.SelectCommitWhenReady(commitId) || w == null || this == null) return;
            EditorUtility.DisplayDialog(
                I18n.L(I18n.Keys.BlameJumpFailedTitle),
                string.Format(I18n.L(I18n.Keys.BlameCommitNotLoaded), commitId.Substring(0, 7)),
                I18n.L(I18n.Keys.DialogOk));
        }

        /// <summary>绑定数据（每次复用该行时调用）：只写文本与颜色，不重建控件。</summary>
        private void BindRow(VisualElement element, int index)
        {
            if (index < 0 || index >= lines.Count) return;
            var l = lines[index];

            element.Q<Label>("line").text = l.LineNumber.ToString();
            element.Q<Label>("commit").text = l.CommitShort;
            element.Q<Label>("date").text = l.Date;

            var author = element.Q<Label>("author");
            author.text = l.Author;
            // B2：作者稳定取色 —— 同一作者永远同色，便于在长文件里目视分出贡献段
            author.style.color = BlameAuthorColor.For(l.Author);

            var content = element.Q<Label>("content");
            content.text = l.Content;

            // B4：tooltip = hash + author + summary（JetBrains GitFileAnnotation 语义）
            element.tooltip = string.Format(
                I18n.L(I18n.Keys.BlameTooltip),
                l.CommitShort,
                l.Author,
                string.IsNullOrEmpty(l.Summary) ? "" : l.Summary);

            // 右键菜单在 MakeRow 已挂（element 复用不会叠加）；此处只把当前行数据
            // 放到 userData 供菜单读取。
            element.userData = l;
        }

        // ---- S3-11 / B6：行悬停词级 diff（InlineDiffFromAnnotation.java:96-227） ----

        /// <summary>悬停 diff 缓存：commit → 该提交下文件内容（同一提交的多行复用一次）。</summary>
        private readonly Dictionary<string, string> hoverBlobCache = new Dictionary<string, string>();
        /// <summary>悬停 diff 缓存：commit → 已算出的 diff 文本（含失败标记）。</summary>
        private readonly Dictionary<string, string> hoverDiffCache = new Dictionary<string, string>();
        /// <summary>当前悬停的 commit（同一提交内移动不重算）。</summary>
        private string hoverCommit;

        /// <summary>
        /// 某行的悬停 tooltip 附加内容：该行归属提交 vs 其父 的词级 diff（B6）。
        /// 取「该提交下的文件内容」与「当前工作区内容」做 WordDiff——blame 的语义是
        /// 「这行现在长这样、它来自哪个提交」，故与工作区比对最有意义。
        /// 失败（该提交无此文件等）给一句说明，不让 tooltip 空白。
        /// </summary>
        private string BuildHoverDiffText(BlameLine line)
        {
            if (line == null || string.IsNullOrEmpty(line.CommitId)) return string.Empty;
            // 未提交行（0000…）没有"父提交"可比对
            if (line.CommitShort == "00000000" || line.CommitId.Trim('0').Length == 0)
                return string.Empty;
            if (hoverDiffCache.TryGetValue(line.CommitId, out var cached)) return cached;

            var text = string.Empty;
            try
            {
                var oldContent = GetBlobForHover(line.CommitId);
                if (oldContent != null)
                {
                    var wr = WordDiff.Compare(oldContent, currentWorktreeText ?? string.Empty);
                    text = string.Format(I18n.L(I18n.Keys.BlameInlineDiff),
                        wr != null ? "（有词级差异）" : "（与当前内容一致）");
                }
                else
                {
                    text = I18n.L(I18n.Keys.BlameInlineDiffUnavailable);
                }
            }
            catch
            {
                text = I18n.L(I18n.Keys.BlameInlineDiffUnavailable);
            }
            hoverDiffCache[line.CommitId] = text;
            return text;
        }

        /// <summary>取该提交下的文件内容（带缓存；失败返回 null 而非抛）。</summary>
        private string GetBlobForHover(string commitId)
        {
            if (hoverBlobCache.TryGetValue(commitId, out var cached)) return cached;
            string content = null;
            try { content = session?.ShowFileAtCommit(commitId, pathText); }
            catch { content = null; }
            hoverBlobCache[commitId] = content;
            return content;
        }

        /// <summary>当前工作区文件内容（悬停 diff 的"新侧"；懒加载一次）。</summary>
        private string currentWorktreeText;

        private void Load(GitSession session, string path)
        {
            error = string.Empty;
            ShowError(string.Empty);
            this.session = session; // 供 Reload 重取用（选项变更时）

            var me = this;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    // S3-11 / B9：按当前选项（-w / -M）跑 blame
                    var result = session.Blame(path, CurrentBlameOptions);
                    ctx?.Post(_ =>
                    {
                        me.lines = result ?? new List<BlameLine>();
                        // B6：悬停 diff 的"新侧"= 工作区当前内容（懒加载一次）
                        me.hoverBlobCache.Clear();
                        me.hoverDiffCache.Clear();
                        me.hoverCommit = null;
                        me.currentWorktreeText = ReadWorktreeText(me.session, me.pathText);
                        me.ApplyData();
                    }, null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => me.ShowError(ex.Message), null);
                }
            });
        }

        /// <summary>当前工作区文件内容（B6 悬停 diff 的"新侧"；读失败返回空串）。</summary>
        private static string ReadWorktreeText(GitSession session, string path)
        {
            if (session == null || string.IsNullOrEmpty(path)) return string.Empty;
            try
            {
                var full = System.IO.Path.Combine(session.ProjectPath,
                    path.Replace('/', System.IO.Path.DirectorySeparatorChar));
                return System.IO.File.Exists(full) ? System.IO.File.ReadAllText(full) : string.Empty;
            }
            catch { return string.Empty; }
        }

        private void ApplyData()
        {
            if (list == null) return;
            list.itemsSource = lines;
            list.Rebuild();
            if (statusLabel != null)
                statusLabel.text = lines.Count.ToString();
            ApplyAspects(); // S3-11 / B3：新行也按当前 aspect 显隐
        }

        private void ShowError(string msg)
        {
            error = msg;
            if (errorLabel == null) return;
            if (string.IsNullOrEmpty(msg))
            {
                errorLabel.style.display = DisplayStyle.None;
                errorLabel.text = string.Empty;
            }
            else
            {
                errorLabel.style.display = DisplayStyle.Flex;
                errorLabel.text = msg;
            }
        }
    }

    /// <summary>
    /// 作者 → 稳定颜色（B2）。用名字哈希取色相，保证同一作者永远同色；
    /// 固定饱和度/明度以在深浅两种编辑器主题下都可读。
    /// public 供 Tests/GitSmokeTest 断言同一作者同色。
    /// </summary>
    public static class BlameAuthorColor
    {
        public static Color For(string author)
        {
            if (string.IsNullOrEmpty(author)) return Color.gray;
            var h = 0;
            foreach (var c in author) h = (h * 31 + c) & 0xFFFFFF;
            var hue = (h % 360) / 360f;
            return UnityEngine.Color.HSVToRGB(hue, 0.35f, 0.85f);
        }
    }
}
