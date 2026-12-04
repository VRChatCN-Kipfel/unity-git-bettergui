using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    /// <summary>
    /// 一键 ignore 模板窗口（M4 支柱四）：左列模板（内置 / 项目 / 本地三类来源），右侧为
    /// <b>写入结果预览</b>（对当前项目 .gitignore 真实计算），底部选写入模式并落盘。
    ///
    /// 默认模式是**合并**（只追加缺失规则、保留既有内容），覆盖模式先备份为 .gitignore.bak。
    /// 另提供"把当前 .gitignore 导出为项目共享模板"，让贡献者把现成清单变成可提 PR 的模板。
    /// </summary>
    public sealed class IgnoreTemplateWindow : EditorWindow
    {
        private List<GitIgnoreTemplate> templates = new List<GitIgnoreTemplate>();
        private int selectedIndex = -1;
        private bool overwriteMode;
        private string status = string.Empty;
        private bool statusIsError;

        private ListView listView;
        private TextField previewField;
        private Label summaryLabel;
        private Label statusLabel;
        private Button writeButton;
        private bool contributionExpanded;

        public static void Open()
        {
            var w = GetWindow<IgnoreTemplateWindow>();
            w.minSize = new Vector2(680, 420);
            w.Show();
        }

        private void OnEnable()
        {
            I18n.InitFromPreferences();
            I18n.LanguageChanged += BuildUI;
            Reload();
        }

        private void OnDisable() => I18n.LanguageChanged -= BuildUI;

        private void Reload()
        {
            try
            {
                templates = GitIgnoreTemplateLibrary.LoadAll();
                status = string.Empty;
                statusIsError = false;
            }
            catch (Exception ex)
            {
                templates = new List<GitIgnoreTemplate>();
                status = I18n.L(I18n.Keys.IgnoreTemplatesError, ex.Message);
                statusIsError = true;
            }

            selectedIndex = templates.Count == 0 ? -1 : Mathf.Clamp(selectedIndex, 0, templates.Count - 1);
            BuildUI();
        }

        private GitIgnoreTemplate Selected
        {
            get
            {
                if (selectedIndex < 0 || selectedIndex >= templates.Count) return null;
                return templates[selectedIndex];
            }
        }

        private void BuildUI()
        {
            rootVisualElement.Clear();
            titleContent = new GUIContent(I18n.L(I18n.Keys.IgnoreTemplatesTitle));
            rootVisualElement.style.paddingTop = 6;
            rootVisualElement.style.paddingLeft = 6;
            rootVisualElement.style.paddingRight = 6;

            var split = new TwoPaneSplitView(0, 240, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1f;

            // 左：模板列表（显示名 + 来源）
            listView = new ListView(templates, 20, () => new Label(), (el, i) =>
            {
                var label = (Label)el;
                var t = templates[i];
                label.text = t.DisplayName + "  ·  " + t.SourceLabel;
                label.style.paddingLeft = 4;
                label.tooltip = string.IsNullOrEmpty(t.Description)
                    ? t.Id + "  (" + t.RuleCount + ")"
                    : t.Description + "\n" + t.Id + "  (" + t.RuleCount + ")";
            });
            listView.name = "ignore-template-list";
            listView.SetSelectionWithoutNotify(selectedIndex < 0 ? Array.Empty<int>() : new[] { selectedIndex });
            listView.selectionChanged += items =>
            {
                foreach (var item in items)
                {
                    var t = item as GitIgnoreTemplate;
                    if (t == null) continue;
                    selectedIndex = templates.IndexOf(t);
                    break;
                }
                RefreshPreview();
            };
            var listPane = new VisualElement();
            listPane.name = "templates-list-pane";
            listPane.style.flexDirection = FlexDirection.Column;
            var listTitle = new Label(I18n.L(I18n.Keys.IgnoreTemplatesList));
            listTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            listTitle.style.paddingLeft = 4;
            listTitle.style.paddingTop = 2;
            listPane.Add(listTitle);
            listView.style.flexGrow = 1f;
            listPane.Add(listView);
            split.Add(listPane);

            // 右：结果预览
            var previewPane = new VisualElement();
            previewPane.name = "templates-preview-pane";
            previewPane.style.flexDirection = FlexDirection.Column;

            summaryLabel = new Label();
            summaryLabel.style.paddingLeft = 4;
            summaryLabel.style.paddingTop = 2;
            summaryLabel.style.paddingBottom = 2;
            summaryLabel.style.whiteSpace = WhiteSpace.Normal;
            previewPane.Add(summaryLabel);

            previewField = new TextField(I18n.L(I18n.Keys.IgnoreTemplatesPreview))
            {
                multiline = true,
                isReadOnly = true
            };
            previewField.name = "templates-preview";
            previewField.style.flexGrow = 1f;
            previewField.style.whiteSpace = WhiteSpace.Normal;
            previewPane.Add(previewField);
            split.Add(previewPane);

            rootVisualElement.Add(split);

            rootVisualElement.Add(BuildBottomBar());

            statusLabel = new Label(status);
            statusLabel.style.paddingLeft = 6;
            statusLabel.style.paddingBottom = 4;
            statusLabel.style.whiteSpace = WhiteSpace.Normal;
            if (statusIsError) statusLabel.style.color = new Color(0.85f, 0.30f, 0.30f, 1f);
            rootVisualElement.Add(statusLabel);
            RefreshPreview();
        }

        private VisualElement BuildBottomBar()
        {
            var area = new VisualElement { name = "templates-actions" };
            var bar = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
            bar.style.marginTop = 4;
            bar.style.marginBottom = 4;
            area.Add(bar);

            var modes = new List<string>
            {
                I18n.L(I18n.Keys.IgnoreTemplatesModeMerge),
                I18n.L(I18n.Keys.IgnoreTemplatesModeOverwrite)
            };
            var modePopup = new PopupField<string>(I18n.L(I18n.Keys.IgnoreTemplatesMode), modes,
                overwriteMode ? 1 : 0);
            modePopup.name = "templates-mode";
            modePopup.style.minWidth = 280;
            modePopup.labelElement.style.minWidth = 72;
            modePopup.RegisterValueChangedCallback(evt =>
            {
                overwriteMode = evt.newValue == modes[1];
                RefreshPreview();
            });
            bar.Add(modePopup);

            writeButton = new Button(DoWrite) { name = "btn-templates-write", text = I18n.L(I18n.Keys.IgnoreTemplatesWrite) };
            bar.Add(writeButton);

            var contribution = new Foldout
            {
                name = "template-contribution",
                text = I18n.L(I18n.Keys.TemplateContribution),
                value = contributionExpanded,
            };
            contribution.RegisterValueChangedCallback(evt => contributionExpanded = evt.newValue);
            var hint = new Label(I18n.L(I18n.Keys.IgnoreTemplatesHint));
            hint.style.whiteSpace = WhiteSpace.Normal;
            contribution.Add(hint);
            var directories = new Label(I18n.L(I18n.Keys.IgnoreTemplatesDirectories,
                GitIgnoreTemplateLibrary.BuiltInDirectory(), GitIgnoreTemplateLibrary.ProjectSharedDirName));
            directories.style.whiteSpace = WhiteSpace.Normal;
            contribution.Add(directories);
            var tools = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            tools.Add(new Button(DoExport) { name = "btn-templates-export", text = I18n.L(I18n.Keys.IgnoreTemplatesExport) });
            tools.Add(new Button(OpenProjectSharedFolder) { name = "btn-templates-folder", text = I18n.L(I18n.Keys.IgnoreTemplatesOpenFolder) });
            tools.Add(new Button(Reload) { name = "btn-templates-rescan", text = I18n.L(I18n.Keys.IgnoreTemplatesRescan) });
            contribution.Add(tools);
            area.Add(contribution);
            return area;
        }

        /// <summary>对当前项目 .gitignore 真实计算写入结果（不落盘）。</summary>
        private void RefreshPreview()
        {
            if (previewField == null || summaryLabel == null) return;

            writeButton.SetEnabled(false);
            var t = Selected;
            if (t == null)
            {
                previewField.value = string.Empty;
                summaryLabel.text = I18n.L(I18n.Keys.IgnoreTemplatesEmpty);
                return;
            }

            try
            {
                var path = GitIgnoreTemplateLibrary.GitIgnorePath();
                var existing = File.Exists(path) ? File.ReadAllText(path) : null;
                var plan = overwriteMode
                    ? GitIgnoreWriter.Overwrite(existing, t.Content)
                    : GitIgnoreWriter.Merge(existing, t.Content);

                previewField.value = plan.Result;
                writeButton.SetEnabled(!plan.NothingToAdd);

                if (plan.Created)
                    summaryLabel.text = I18n.L(I18n.Keys.IgnoreTemplatesWillCreate, t.RuleCount);
                else if (overwriteMode)
                    summaryLabel.text = I18n.L(I18n.Keys.IgnoreTemplatesWillOverwrite, t.RuleCount);
                else if (plan.NothingToAdd)
                    summaryLabel.text = I18n.L(I18n.Keys.IgnoreTemplatesUpToDate, t.DisplayName, plan.SkippedRules);
                else
                    summaryLabel.text = I18n.L(I18n.Keys.IgnoreTemplatesSummary, plan.AddedRules, plan.SkippedRules);
            }
            catch (Exception ex)
            {
                previewField.value = string.Empty;
                summaryLabel.text = I18n.L(I18n.Keys.IgnoreTemplatesError, ex.Message);
            }

            if (statusLabel != null) statusLabel.text = status;
        }

        private void DoWrite()
        {
            var t = Selected;
            if (t == null) return;

            try
            {
                var path = GitIgnoreTemplateLibrary.GitIgnorePath();
                var result = GitIgnoreWriter.Write(path, t.Content, overwriteMode);

                if (result.Overwritten)
                    status = I18n.L(I18n.Keys.IgnoreTemplatesOverwritten, t.DisplayName, result.AddedRules, result.BackupPath);
                else if (result.Created)
                    status = I18n.L(I18n.Keys.IgnoreTemplatesCreated, t.DisplayName, result.AddedRules);
                else if (result.NothingToAdd)
                    status = I18n.L(I18n.Keys.IgnoreTemplatesUpToDate, t.DisplayName, result.SkippedRules);
                else
                    status = I18n.L(I18n.Keys.IgnoreTemplatesMerged, t.DisplayName, result.AddedRules, result.SkippedRules);

                statusIsError = false;
                AssetDatabase.Refresh();
            }
            catch (Exception ex)
            {
                status = I18n.L(I18n.Keys.IgnoreTemplatesError, ex.Message);
                statusIsError = true;
                Debug.LogError("[gitui] ignore template write failed: " + ex);
            }

            BuildUI();
            RefreshPreview();
            Repaint();
        }

        private void DoExport()
        {
            var suggested = Selected != null && GitIgnoreTemplate.IsValidId(Selected.Id)
                ? Selected.Id
                : "project-ignore";

            var id = PromptDialog.Show(
                I18n.L(I18n.Keys.IgnoreTemplatesExport),
                I18n.L(I18n.Keys.IgnoreTemplatesExportPrompt),
                suggested);
            if (id == null) return; // 取消

            id = id.Trim();
            string exported;
            string error;
            if (GitIgnoreTemplateLibrary.ExportProjectGitIgnore(id, out exported, out error))
            {
                status = I18n.L(I18n.Keys.IgnoreTemplatesExported, exported);
                statusIsError = false;
                Debug.Log("[gitui] " + status);
            }
            else
            {
                status = error;
                statusIsError = true;
            }

            BuildUI();
            RefreshPreview();
            Repaint();
        }

        private void OpenProjectSharedFolder()
        {
            try
            {
                var dir = GitIgnoreTemplateLibrary.ProjectSharedDirectory();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                EditorUtility.RevealInFinder(dir);
            }
            catch (Exception ex)
            {
                status = I18n.L(I18n.Keys.IgnoreTemplatesError, ex.Message);
                statusIsError = true;
                if (statusLabel != null) statusLabel.text = status;
            }
        }
    }
}
