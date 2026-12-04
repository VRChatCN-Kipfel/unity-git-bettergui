using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    /// <summary>
    /// 界面语言窗口（M4 多语言贡献框架）：列出可用语言包与**覆盖率**，一键切换，
    /// 并能导出"语言骨架"给贡献者填空。
    ///
    /// 与 ignore 模板窗口同构，但语言包是键级单元：允许部分翻译（未提供的键回退英文），
    /// 覆盖率与"被丢弃的键"（占位符不一致）都明示给用户，不做静默兜底。
    /// </summary>
    public sealed class LanguageWindow : EditorWindow
    {
        private sealed class Choice
        {
            public string Lang;          // null = 英文基线
            public string Label;
            public LanguagePack Pack;    // null = 英文基线
        }

        private List<Choice> choices = new List<Choice>();
        private int selectedIndex;
        private string status = string.Empty;
        private bool statusIsError;

        private ListView listView;
        private Label detailLabel;
        private Label statusLabel;
        private Button applyButton;

        public static void Open()
        {
            var w = GetWindow<LanguageWindow>();
            w.minSize = new Vector2(660, 380);
            w.Show();
        }

        private void OnEnable()
        {
            I18n.InitFromPreferences();
            Reload();
        }

        private void Rescan() => Reload();

        private void Reload(bool clearStatus = true)
        {
            try
            {
                choices = new List<Choice>
                {
                    new Choice
                    {
                        Lang = null,
                        Label = I18n.L(I18n.Keys.LanguageEnglish),
                        Pack = null
                    }
                };

                foreach (var pack in LanguagePackLibrary.LoadAll())
                    choices.Add(new Choice { Lang = pack.Lang, Label = pack.DisplayName, Pack = pack });

                // 选中项跟随当前语言（英文基线时选第一项）
                selectedIndex = 0;
                var current = I18n.CurrentLanguage;
                if (!string.IsNullOrEmpty(current))
                {
                    for (var i = 0; i < choices.Count; i++)
                    {
                        if (choices[i].Lang == current) { selectedIndex = i; break; }
                    }
                }

                if (clearStatus)
                {
                    status = string.Empty;
                    statusIsError = false;
                }
            }
            catch (Exception ex)
            {
                choices = new List<Choice>();
                status = I18n.L(I18n.Keys.LanguageError, ex.Message);
                statusIsError = true;
            }

            BuildUI();
        }

        private Choice Selected
        {
            get
            {
                if (selectedIndex < 0 || selectedIndex >= choices.Count) return null;
                return choices[selectedIndex];
            }
        }

        private void BuildUI()
        {
            var contributionExpanded = rootVisualElement.Q<Foldout>("language-contribution")?.value ?? false;
            rootVisualElement.Clear();
            titleContent = new GUIContent(I18n.L(I18n.Keys.LanguageTitle));

            var current = choices.Find(choice => choice.Lang == I18n.CurrentLanguage)?.Label
                ?? I18n.L(I18n.Keys.LanguageEnglish);
            var heading = new Label(I18n.L(I18n.Keys.LanguageCurrent, current)) { name = "language-current" };
            heading.style.fontSize = 15;
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.marginLeft = 8;
            heading.style.marginTop = 8;
            heading.style.marginBottom = 8;
            rootVisualElement.Add(heading);

            var split = new TwoPaneSplitView(0, 260, TwoPaneSplitViewOrientation.Horizontal);
            split.style.flexGrow = 1f;

            var listPane = new VisualElement();
            listPane.style.flexDirection = FlexDirection.Column;
            var listTitle = new Label(I18n.L(I18n.Keys.LanguageList));
            listTitle.style.unityFontStyleAndWeight = FontStyle.Bold;
            listTitle.style.paddingLeft = 4;
            listTitle.style.paddingTop = 2;
            listPane.Add(listTitle);

            listView = new ListView(choices, 20, () => new Label(), (el, i) =>
            {
                var label = (Label)el;
                var choice = choices[i];
                label.text = choice.Pack == null
                    ? choice.Label
                    : choice.Label + "  ·  " + choice.Pack.CoverageText;
                label.style.paddingLeft = 4;
                label.tooltip = choice.Pack == null ? null : choice.Pack.FilePath;
            });
            if (selectedIndex < choices.Count) listView.selectedIndex = selectedIndex;
            listView.selectionChanged += items =>
            {
                foreach (var item in items)
                {
                    var choice = item as Choice;
                    if (choice == null) continue;
                    selectedIndex = choices.IndexOf(choice);
                    break;
                }
                RefreshDetail();
            };
            listView.style.flexGrow = 1f;
            listPane.Add(listView);

            if (choices.Count <= 1 && string.IsNullOrEmpty(status))
                listPane.Add(new Label(I18n.L(I18n.Keys.LanguageNone)));

            split.Add(listPane);

            var detailPane = new VisualElement();
            detailPane.style.flexDirection = FlexDirection.Column;
            detailLabel = new Label();
            detailLabel.style.whiteSpace = WhiteSpace.Normal;
            detailLabel.style.paddingTop = 4;
            detailLabel.style.paddingLeft = 6;
            detailLabel.style.paddingRight = 6;
            detailPane.Add(detailLabel);
            split.Add(detailPane);

            rootVisualElement.Add(split);

            rootVisualElement.Add(BuildBottomBar(contributionExpanded));

            statusLabel = new Label(status);
            statusLabel.style.paddingLeft = 6;
            statusLabel.style.paddingBottom = 4;
            statusLabel.style.whiteSpace = WhiteSpace.Normal;
            if (statusIsError) statusLabel.style.color = new Color(0.85f, 0.30f, 0.30f, 1f);
            rootVisualElement.Add(statusLabel);

            RefreshDetail();
        }

        private VisualElement BuildBottomBar(bool contributionExpanded)
        {
            var area = new VisualElement { name = "language-actions" };
            area.style.paddingLeft = 6;
            area.style.paddingRight = 6;
            applyButton = new Button(DoApply) { name = "btn-language-apply", text = I18n.L(I18n.Keys.LanguageApply) };
            applyButton.style.alignSelf = Align.FlexStart;
            applyButton.style.marginBottom = 5;
            area.Add(applyButton);

            var contribution = new Foldout
            {
                name = "language-contribution",
                text = I18n.L(I18n.Keys.LanguageContribution),
                value = contributionExpanded,
            };
            var hint = new Label(I18n.L(I18n.Keys.LanguageHint));
            hint.style.whiteSpace = WhiteSpace.Normal;
            contribution.Add(hint);
            var tools = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap } };
            tools.Add(new Button(DoExportSkeleton) { name = "btn-language-export", text = I18n.L(I18n.Keys.LanguageExport) });
            tools.Add(new Button(OpenProjectFolder) { name = "btn-language-folder", text = I18n.L(I18n.Keys.LanguageOpenFolder) });
            tools.Add(new Button(Rescan) { name = "btn-language-rescan", text = I18n.L(I18n.Keys.LanguageRescan) });
            contribution.Add(tools);
            area.Add(contribution);
            return area;
        }

        private void RefreshDetail()
        {
            if (detailLabel == null) return;

            var choice = Selected;
            applyButton.SetEnabled(choice != null && choice.Lang != I18n.CurrentLanguage);
            if (choice == null)
            {
                detailLabel.text = I18n.L(I18n.Keys.LanguageNone);
                return;
            }

            if (choice.Pack == null)
            {
                detailLabel.text = I18n.L(I18n.Keys.LanguageEnglish) + "\n"
                    + I18n.L(I18n.Keys.LanguageCoverage, I18n.KeyCount, I18n.KeyCount) + "\n"
                    + I18n.L(I18n.Keys.LanguageFallbackNote);
                return;
            }

            var pack = choice.Pack;
            var text = choice.Label + "\n"
                + I18n.L(I18n.Keys.LanguageCoverage, pack.Coverage, I18n.KeyCount) + "\n"
                + I18n.L(I18n.Keys.LanguageFallbackNote);

            if (pack.Maintainers != null && pack.Maintainers.Count > 0)
                text += "\n" + I18n.L(I18n.Keys.LanguageMaintainers, string.Join(", ", pack.Maintainers.ToArray()));
            if (pack.UnknownKeys.Count > 0)
                text += "\n" + I18n.L(I18n.Keys.LanguageUnknownKeys, pack.UnknownKeys.Count);
            if (pack.InvalidKeys.Count > 0)
                text += "\n" + I18n.L(I18n.Keys.LanguageInvalidKeys, pack.InvalidKeys.Count);
            if (!string.IsNullOrEmpty(pack.Error))
                text += "\n" + I18n.L(I18n.Keys.LanguageError, pack.Error);
            if (!string.IsNullOrEmpty(pack.FilePath))
                text += "\n" + pack.FilePath;

            detailLabel.text = text;
        }

        private void DoApply()
        {
            var choice = Selected;
            if (choice == null) return;

            try
            {
                I18n.SetLanguage(choice.Lang);
                status = choice.Lang == null
                    ? I18n.L(I18n.Keys.LanguageAppliedEnglish)
                    : I18n.L(I18n.Keys.LanguageApplied, choice.Lang);
                statusIsError = false;
            }
            catch (Exception ex)
            {
                status = I18n.L(I18n.Keys.LanguageError, ex.Message);
                statusIsError = true;
            }

            Reload(clearStatus: false);
        }

        private void DoExportSkeleton()
        {
            var suggested = "zh-CN";
            var choice = Selected;
            if (choice != null && !string.IsNullOrEmpty(choice.Lang)) suggested = choice.Lang;

            var lang = PromptDialog.Show(
                I18n.L(I18n.Keys.LanguageExport),
                I18n.L(I18n.Keys.LanguageExportPrompt),
                suggested);
            if (lang == null) return;

            string packPath;
            string metaPath;
            string error;
            if (LanguagePackLibrary.ExportSkeleton(lang.Trim(), LanguagePackLibrary.ProjectSharedDirectory(),
                    out packPath, out metaPath, out error))
            {
                status = I18n.L(I18n.Keys.LanguageExportDone, packPath);
                statusIsError = false;
                AssetDatabase.Refresh();
            }
            else
            {
                status = error;
                statusIsError = true;
            }

            Reload(clearStatus: false);
        }

        private void OpenProjectFolder()
        {
            try
            {
                var dir = LanguagePackLibrary.ProjectSharedDirectory();
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                EditorUtility.RevealInFinder(dir);
            }
            catch (Exception ex)
            {
                status = I18n.L(I18n.Keys.LanguageError, ex.Message);
                statusIsError = true;
                if (statusLabel != null) statusLabel.text = status;
            }
        }
    }
}
