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
            row.Add(new Label { name = "author" });
            row.Add(new Label { name = "content" });

            var line = row.Q<Label>("line");
            line.style.width = 44;
            line.style.paddingLeft = 4;
            line.style.unityFontStyleAndWeight = FontStyle.Normal;

            var commit = row.Q<Label>("commit");
            commit.style.width = 68;
            commit.style.unityFontStyleAndWeight = FontStyle.Normal;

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

            return row;
        }

        /// <summary>绑定数据（每次复用该行时调用）：只写文本与颜色，不重建控件。</summary>
        private void BindRow(VisualElement element, int index)
        {
            if (index < 0 || index >= lines.Count) return;
            var l = lines[index];

            element.Q<Label>("line").text = l.LineNumber.ToString();
            element.Q<Label>("commit").text = l.CommitShort;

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

        private void Load(GitSession session, string path)
        {
            error = string.Empty;
            ShowError(string.Empty);

            var me = this;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var result = session.Blame(path);
                    ctx?.Post(_ =>
                    {
                        me.lines = result ?? new List<BlameLine>();
                        me.ApplyData();
                    }, null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => me.ShowError(ex.Message), null);
                }
            });
        }

        private void ApplyData()
        {
            if (list == null) return;
            list.itemsSource = lines;
            list.Rebuild();
            if (statusLabel != null)
                statusLabel.text = lines.Count.ToString();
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
    /// </summary>
    internal static class BlameAuthorColor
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
