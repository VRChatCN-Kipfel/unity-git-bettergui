using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.VersionControl.Git;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    public sealed partial class HistoryImportWindow : EditorWindow
    {
        internal enum HistorySource { Snapshots, Subversion, UnityVersionControl }

        private HistorySource currentSource;
        private VisualElement snapshotPanel;
        private VisualElement svnPanel;
        private Button snapshotTab;
        private Button svnTab;
        private Label identityHint;
        private VisualElement uvcsPanel;
        private Button uvcsTab;
        private TextField uvcsExport;
        private TextField uvcsBranch;

        private bool IsUvcsSource => currentSource == HistorySource.UnityVersionControl;

        private readonly List<SnapshotHistoryImporter.Preview> snapshots = new List<SnapshotHistoryImporter.Preview>();
        private bool inspecting;
        private bool importing;
        private int versionsWritten;
        private string resultPath;
        private string statusText;
        private bool statusIsError;

        private VisualElement form;
        private ListView sources;
        private Label emptyHint;
        private VisualElement dropFeedback;
        private TextField destination;
        private TextField identityName;
        private TextField identityEmail;
        private Button moveEarlier;
        private Button moveLater;
        private Button remove;
        private Button import;
        private Button reveal;
        private VisualElement resultRow;
        private TextField resultLocation;
        private HelpBox status;
        private ScrollView statusScroll;
        private ProgressBar progress;

        private bool Busy => inspecting || importing;

        public static void Open() => ShowImporter();

        internal static void Open(HistorySource source) => ShowImporter().SelectSource(source);

        private static HistoryImportWindow ShowImporter()
        {
            var window = GetWindow<HistoryImportWindow>();
            window.minSize = new Vector2(660, 470);
            window.Show();
            return window;
        }

        private void OnEnable()
        {
            I18n.InitFromPreferences();
            I18n.LanguageChanged += BuildUI;
            BuildUI();
            rootVisualElement.RegisterCallback<DragExitedEvent>(OnDragExited, TrickleDown.TrickleDown);
            PrefillIdentity();
        }

        private void OnDisable()
        {
            I18n.LanguageChanged -= BuildUI;
            rootVisualElement.UnregisterCallback<DragExitedEvent>(OnDragExited, TrickleDown.TrickleDown);
        }

        private void BuildUI()
        {
            var selection = sources?.selectedIndex ?? -1;
            var targetValue = destination?.value ?? SuggestedDestination(null);
            var nameValue = identityName?.value ?? string.Empty;
            var emailValue = identityEmail?.value ?? string.Empty;

            titleContent = new GUIContent(I18n.L(I18n.Keys.HistoryImportTitle));
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = 12;
            root.style.paddingRight = 12;
            root.style.paddingTop = 10;
            root.style.paddingBottom = 10;

            form = new VisualElement();
            form.style.flexGrow = 1f;
            root.Add(form);
            var modes = ButtonRow();
            modes.style.marginBottom = 8;
            modes.style.flexWrap = Wrap.Wrap;
            snapshotTab = new Button(() => SelectSource(HistorySource.Snapshots))
            {
                name = "history-source-snapshots",
                text = I18n.L(I18n.Keys.HistoryImportSnapshots),
            };
            svnTab = new Button(() => SelectSource(HistorySource.Subversion))
            {
                name = "history-source-svn",
                text = I18n.L(I18n.Keys.HistoryImportSvn),
            };
            modes.Add(snapshotTab);
            modes.Add(svnTab);
            uvcsTab = new Button(() => SelectSource(HistorySource.UnityVersionControl))
            {
                name = "history-source-uvcs",
                text = I18n.L(I18n.Keys.HistoryImportUvcs),
            };
            modes.Add(uvcsTab);
            form.Add(modes);

            snapshotPanel = new VisualElement { name = "history-snapshot-panel" };
            snapshotPanel.style.flexGrow = 1f;
            var order = new Label(I18n.L(I18n.Keys.HistoryImportOrder));
            order.style.whiteSpace = WhiteSpace.Normal;
            order.style.marginBottom = 6;
            snapshotPanel.Add(order);

            var tools = ButtonRow();
            tools.Add(new Button(AddZip) { name = "import-add-zip", text = I18n.L(I18n.Keys.HistoryImportAddZip) });
            tools.Add(new Button(AddFolder) { name = "import-add-folder", text = I18n.L(I18n.Keys.HistoryImportAddFolder) });
            tools.Add(new VisualElement { style = { flexGrow = 1f } });
            moveEarlier = new Button(() => MoveSelected(-1)) { name = "import-earlier", text = I18n.L(I18n.Keys.HistoryImportEarlier) };
            moveLater = new Button(() => MoveSelected(1)) { name = "import-later", text = I18n.L(I18n.Keys.HistoryImportLater) };
            remove = new Button(RemoveSelected) { name = "import-remove", text = I18n.L(I18n.Keys.HistoryImportRemove) };
            tools.Add(moveEarlier);
            tools.Add(moveLater);
            tools.Add(remove);
            snapshotPanel.Add(tools);

            var listArea = new VisualElement { name = "import-drop-zone" };
            listArea.style.flexGrow = 1f;
            listArea.style.minHeight = 120;
            listArea.style.marginTop = 6;
            listArea.style.marginBottom = 8;
            sources = new ListView(snapshots, 42, MakeSnapshotRow, BindSnapshotRow)
            {
                name = "import-sources",
                selectionType = SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
            };
            sources.style.flexGrow = 1f;
            listArea.Add(sources);
            emptyHint = new Label(I18n.L(I18n.Keys.HistoryImportEmpty));
            emptyHint.pickingMode = PickingMode.Ignore;
            emptyHint.style.position = Position.Absolute;
            emptyHint.style.top = 20;
            emptyHint.style.left = 10;
            listArea.Add(emptyHint);
            dropFeedback = BuildDropFeedback();
            listArea.Add(dropFeedback);
            listArea.RegisterCallback<DragUpdatedEvent>(OnDragUpdated, TrickleDown.TrickleDown);
            listArea.RegisterCallback<DragPerformEvent>(OnDragPerformed, TrickleDown.TrickleDown);
            listArea.RegisterCallback<DragLeaveEvent>(evt =>
            {
                if (evt.target == listArea) SetDropFeedback(false);
            });
            snapshotPanel.Add(listArea);
            form.Add(snapshotPanel);
            svnPanel = BuildSvnPanel();
            form.Add(svnPanel);
            uvcsPanel = BuildUvcsPanel();
            form.Add(uvcsPanel);

            var output = ButtonRow();
            destination = new TextField(I18n.L(I18n.Keys.HistoryImportDestination)) { name = "import-destination", value = targetValue };
            FitPathField(destination);
            output.Add(destination);
            var chooseParent = new Button(ChooseParent)
            {
                name = "import-choose-parent",
                text = I18n.L(I18n.Keys.HistoryImportChooseParent),
            };
            chooseParent.style.flexShrink = 0;
            output.Add(chooseParent);
            form.Add(output);

            identityName = new TextField(I18n.L(I18n.Keys.CommitIdentityName)) { name = "import-name", value = nameValue };
            identityEmail = new TextField(I18n.L(I18n.Keys.CommitIdentityEmail)) { name = "import-email", value = emailValue };
            form.Add(identityName);
            form.Add(identityEmail);
            identityHint = new Label();
            identityHint.style.whiteSpace = WhiteSpace.Normal;
            form.Add(identityHint);

            var actions = ButtonRow();
            actions.style.justifyContent = Justify.FlexEnd;
            import = new Button(ImportHistory) { name = "import-submit", text = I18n.L(I18n.Keys.HistoryImportConfirm) };
            actions.Add(import);
            form.Add(actions);

            progress = new ProgressBar { name = "import-progress", lowValue = 0 };
            status = new HelpBox(statusText ?? string.Empty, statusIsError ? HelpBoxMessageType.Error : HelpBoxMessageType.Info)
            {
                name = "import-status",
            };
            statusScroll = new ScrollView { name = "import-status-scroll" };
            statusScroll.style.maxHeight = 72;
            statusScroll.Add(status);
            reveal = new Button(() => EditorUtility.RevealInFinder(resultPath))
            {
                name = "import-reveal",
                text = I18n.L(I18n.Keys.HistoryImportReveal),
            };
            reveal.style.flexShrink = 0;
            resultLocation = new TextField(I18n.L(I18n.Keys.HistoryImportResultLocation))
            {
                name = "import-result-path",
                isReadOnly = true,
            };
            FitPathField(resultLocation);
            resultRow = ButtonRow();
            resultRow.Add(resultLocation);
            resultRow.Add(reveal);
            root.Add(progress);
            root.Add(statusScroll);
            root.Add(resultRow);

            if (selection >= 0 && selection < snapshots.Count)
                sources.SetSelectionWithoutNotify(new[] { selection });
            sources.selectionChanged += _ => UpdateControls();
            destination.RegisterValueChangedCallback(_ => UpdateControls());
            UpdateControls();
        }

        private VisualElement BuildUvcsPanel()
        {
            var panel = new VisualElement { name = "history-uvcs-panel" };
            panel.style.flexGrow = 1;
            panel.style.marginBottom = 8;
            var guide = new Label(I18n.L(I18n.Keys.UvcsImportDetails));
            guide.style.whiteSpace = WhiteSpace.Normal;
            panel.Add(guide);
            var docs = new Button(() => Application.OpenURL("https://docs.unity.com/en-us/unity-version-control/uvcs-cli/fastexport"))
            {
                text = I18n.L(I18n.Keys.UvcsImportDocs),
            };
            docs.style.alignSelf = Align.FlexStart;
            panel.Add(docs);

            var row = ButtonRow();
            uvcsExport = new TextField(I18n.L(I18n.Keys.UvcsImportSource))
            {
                name = "uvcs-export",
                value = uvcsExport?.value ?? string.Empty,
            };
            FitPathField(uvcsExport);
            uvcsExport.RegisterValueChangedCallback(_ => { ShowStatus(null); UpdateControls(); });
            row.Add(uvcsExport);
            row.Add(new Button(() =>
            {
                var path = EditorUtility.OpenFilePanel(I18n.L(I18n.Keys.UvcsImportBrowse), GitIgnoreTemplateLibrary.ProjectRoot(), "");
                if (!string.IsNullOrEmpty(path)) uvcsExport.value = path;
            }) { text = I18n.L(I18n.Keys.UvcsImportBrowse) });
            panel.Add(row);
            uvcsBranch = new TextField(I18n.L(I18n.Keys.UvcsImportBranch))
            {
                name = "uvcs-branch",
                value = uvcsBranch?.value ?? string.Empty,
            };
            panel.Add(uvcsBranch);
            return panel;
        }

        private static void FitPathField(TextField field)
        {
            field.style.flexGrow = 1;
            field.style.flexBasis = 0;
            field.style.minWidth = 0;
        }

        private static VisualElement ButtonRow()
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            return row;
        }

        private static VisualElement MakeSnapshotRow()
        {
            var row = new VisualElement();
            row.style.paddingLeft = 6;
            row.style.justifyContent = Justify.Center;
            var name = new Label { name = "snapshot-name" };
            name.style.unityFontStyleAndWeight = FontStyle.Bold;
            name.style.overflow = Overflow.Hidden;
            name.style.textOverflow = TextOverflow.Ellipsis;
            row.Add(name);
            var details = new Label { name = "snapshot-details" };
            details.style.fontSize = 11;
            details.style.overflow = Overflow.Hidden;
            details.style.textOverflow = TextOverflow.Ellipsis;
            row.Add(details);
            return row;
        }

        private void BindSnapshotRow(VisualElement row, int index)
        {
            var snapshot = snapshots[index];
            var name = snapshot.IsZip ? Path.GetFileName(snapshot.SourcePath) : new DirectoryInfo(snapshot.SourcePath).Name;
            row.Q<Label>("snapshot-name").text = (index + 1) + ". " + name;
            var details = I18n.L(I18n.Keys.HistoryImportRowDetails, snapshot.Files, snapshot.SourceDate.ToLocalTime().ToString("g"));
            if (!string.IsNullOrEmpty(snapshot.ProjectRootInZip))
                details += " · " + I18n.L(I18n.Keys.HistoryImportZipRoot, snapshot.ProjectRootInZip);
            row.Q<Label>("snapshot-details").text = details;
            row.tooltip = snapshot.SourcePath + "\n" + details;
        }

        private static string SuggestedDestination(string parent)
        {
            var current = new DirectoryInfo(GitIgnoreTemplateLibrary.ProjectRoot());
            if (parent == null)
            {
                var outside = current.Parent;
                for (var directory = current; directory != null; directory = directory.Parent)
                {
                    var git = Path.Combine(directory.FullName, ".git");
                    if (Directory.Exists(git) || File.Exists(git)) outside = directory.Parent;
                }
                parent = outside?.FullName ?? current.FullName;
            }
            var basePath = parent;
            var name = current.Name + "-imported";
            var candidate = Path.Combine(basePath, name);
            for (var number = 2; Directory.Exists(candidate) || File.Exists(candidate); number++)
                candidate = Path.Combine(basePath, name + "-" + number);
            return candidate;
        }

        private async void PrefillIdentity()
        {
            var project = GitIgnoreTemplateLibrary.ProjectRoot();
            var uiContext = SynchronizationContext.Current;
            GitUser identity;
            try
            {
                identity = await Task.Run(() => GitSession.ReadProjectIdentity(project, uiContext));
            }
            catch (GitSession.GitUnavailableException)
            {
                if (this != null && !Busy) ShowStatus(I18n.L(I18n.Keys.HistoryImportMissingGit), true);
                return;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] Could not prefill import identity: " + ex.GetType().Name);
                return;
            }
            if (this == null) return;
            if (string.IsNullOrWhiteSpace(identityName.value)) identityName.SetValueWithoutNotify(identity.Name ?? string.Empty);
            if (string.IsNullOrWhiteSpace(identityEmail.value)) identityEmail.SetValueWithoutNotify(identity.Email);
        }

        private void AddZip()
        {
            var file = EditorUtility.OpenFilePanel(I18n.L(I18n.Keys.HistoryImportAddZip), GitIgnoreTemplateLibrary.ProjectRoot(), "zip");
            if (!string.IsNullOrEmpty(file)) AddSources(new[] { file });
        }

        private void AddFolder()
        {
            var folder = EditorUtility.OpenFolderPanel(I18n.L(I18n.Keys.HistoryImportAddFolder), GitIgnoreTemplateLibrary.ProjectRoot(), "");
            if (!string.IsNullOrEmpty(folder)) AddSources(new[] { folder });
        }

        private void ChooseParent()
        {
            var folder = EditorUtility.OpenFolderPanel(I18n.L(I18n.Keys.HistoryImportChooseParent), GitIgnoreTemplateLibrary.ProjectRoot(), "");
            if (!string.IsNullOrEmpty(folder)) destination.value = SuggestedDestination(folder);
        }

        private static VisualElement BuildDropFeedback()
        {
            var highlight = new VisualElement { name = "import-drop-feedback", pickingMode = PickingMode.Ignore };
            highlight.StretchToParentSize();
            highlight.style.display = DisplayStyle.None;
            highlight.style.borderTopWidth = 2;
            highlight.style.borderRightWidth = 2;
            highlight.style.borderBottomWidth = 2;
            highlight.style.borderLeftWidth = 2;
            var accent = new Color(0.32f, 0.63f, 1f);
            highlight.style.borderTopColor = accent;
            highlight.style.borderRightColor = accent;
            highlight.style.borderBottomColor = accent;
            highlight.style.borderLeftColor = accent;
            highlight.style.justifyContent = Justify.FlexEnd;
            highlight.style.alignItems = Align.Center;
            var hint = new Label(I18n.L(I18n.Keys.HistoryImportDropReady)) { pickingMode = PickingMode.Ignore };
            hint.style.backgroundColor = accent;
            hint.style.color = new Color(0.05f, 0.12f, 0.20f);
            hint.style.paddingLeft = 10;
            hint.style.paddingRight = 10;
            hint.style.paddingTop = 4;
            hint.style.paddingBottom = 4;
            highlight.Add(hint);
            return highlight;
        }

        private void SetDropFeedback(bool active) => dropFeedback.style.display = active ? DisplayStyle.Flex : DisplayStyle.None;

        private void OnDragExited(DragExitedEvent evt) => SetDropFeedback(false);

        private void OnDragUpdated(DragUpdatedEvent evt)
        {
            var canInspect = !Busy && DragAndDrop.paths.Length > 0;
            SetDropFeedback(canInspect);
            if (!canInspect) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            evt.StopPropagation();
        }

        private void OnDragPerformed(DragPerformEvent evt)
        {
            SetDropFeedback(false);
            if (Busy || DragAndDrop.paths.Length == 0) return;
            var paths = DragAndDrop.paths.ToArray();
            DragAndDrop.AcceptDrag();
            evt.StopPropagation();
            AddSources(paths);
        }

        private async void AddSources(string[] paths)
        {
            if (Busy || paths.Length == 0) return;
            inspecting = true;
            ShowStatus(I18n.L(I18n.Keys.HistoryImportInspecting));
            UpdateControls();
            try
            {
                var batch = await Task.Run(() => InspectSources(paths));
                if (this == null) return;
                var firstAdded = snapshots.Count;
                snapshots.AddRange(batch.Valid);
                sources.Rebuild();
                if (batch.Valid.Count > 0)
                {
                    sources.SetSelection(firstAdded);
                    sources.ScrollToItem(firstAdded);
                }
                if (batch.Errors.Count == 0) ShowStatus(null);
                else
                {
                    var summary = batch.Valid.Count == 0 ? I18n.L(I18n.Keys.HistoryImportInspectFailed)
                        : I18n.L(I18n.Keys.HistoryImportInspectPartial, batch.Valid.Count, batch.Errors.Count);
                    ShowStatus(summary + "\n" + string.Join("\n", batch.Errors), true);
                }
            }
            finally
            {
                inspecting = false;
                if (this != null) UpdateControls();
            }
        }

        private static (List<SnapshotHistoryImporter.Preview> Valid, List<string> Errors) InspectSources(string[] paths)
        {
            var valid = new List<SnapshotHistoryImporter.Preview>();
            var errors = new List<string>();
            foreach (var path in paths)
            {
                try { valid.Add(SnapshotHistoryImporter.Inspect(path)); }
                catch (Exception ex) { errors.Add(path + "\n" + ex.Message); }
            }
            return (valid, errors);
        }

        private void MoveSelected(int direction)
        {
            var index = sources.selectedIndex;
            var next = index + direction;
            if (Busy || index < 0 || next < 0 || next >= snapshots.Count) return;
            var selected = snapshots[index];
            snapshots.RemoveAt(index);
            snapshots.Insert(next, selected);
            sources.Rebuild();
            sources.SetSelection(next);
            sources.ScrollToItem(next);
            UpdateControls();
        }

        private void RemoveSelected()
        {
            var index = sources.selectedIndex;
            if (Busy || index < 0 || index >= snapshots.Count) return;
            snapshots.RemoveAt(index);
            sources.Rebuild();
            if (snapshots.Count == 0) sources.ClearSelection();
            else sources.SetSelection(Math.Min(index, snapshots.Count - 1));
            UpdateControls();
        }

        private int VersionCount => currentSource == HistorySource.Subversion
            ? svnPreview?.Revisions.Count ?? 0
            : snapshots.Count;

        private void SelectSource(HistorySource source)
        {
            if (Busy || currentSource == source) return;
            currentSource = source;
            SetDropFeedback(false);
            ShowStatus(null);
            UpdateControls();
        }

        private async void ImportHistory()
        {
            var versionCount = VersionCount;
            var fromUvcs = IsUvcsSource;
            var exportPath = fromUvcs ? uvcsExport.value?.Trim() : null;
            var branch = fromUvcs ? uvcsBranch.value : null;
            if (Busy || (fromUvcs ? string.IsNullOrWhiteSpace(exportPath) : versionCount == 0)) return;
            var target = destination.value?.Trim();
            if (string.IsNullOrEmpty(target) || !Path.IsPathRooted(target))
            {
                ShowStatus(I18n.L(I18n.Keys.HistoryImportDestinationRequired), true);
                destination.Focus();
                return;
            }
            if (Directory.Exists(target) || File.Exists(target))
            {
                ShowStatus(I18n.L(I18n.Keys.HistoryImportDestinationOccupied), true);
                destination.Focus();
                return;
            }
            var identity = new GitUser(identityName.value, identityEmail.value);
            if (!GitSession.IsValidCommitIdentity(identity))
            {
                ShowStatus(I18n.L(I18n.Keys.CommitIdentityInvalid), true);
                (string.IsNullOrWhiteSpace(identity.Name) ? identityName : identityEmail).Focus();
                return;
            }

            var svn = currentSource == HistorySource.Subversion ? svnPreview : null;
            SvnHistoryImporter.Credentials svnCredentials = null;
            if (svn != null && !TryReadSvnCredentials(out svnCredentials)) return;
            var orderedPaths = svn == null && !fromUvcs ? snapshots.Select(snapshot => snapshot.SourcePath).ToArray() : null;
            var uiContext = SynchronizationContext.Current;
            importing = true;
            versionsWritten = 0;
            resultPath = null;
            ShowStatus(fromUvcs ? I18n.L(I18n.Keys.UvcsImportWorking) : null);
            UpdateControls();
            var completed = new Progress<int>(count =>
            {
                if (this == null || !importing) return;
                versionsWritten = count;
                UpdateProgress();
            });
            try
            {
                string message;
                if (fromUvcs)
                {
                    var result = await Task.Run(() => UvcsHistoryImporter.Import(exportPath, branch, target, identity, uiContext));
                    message = I18n.L(I18n.Keys.UvcsImportDone, result.CommitCount, result.Branch);
                }
                else
                {
                    await Task.Run(() =>
                    {
                        if (svn == null) SnapshotHistoryImporter.Import(orderedPaths, target, identity, uiContext, completed);
                        else SvnHistoryImporter.Import(svn, target, identity, uiContext, completed, svnCredentials);
                    });
                    message = I18n.L(I18n.Keys.HistoryImportDone, versionCount);
                }
                if (this == null) return;
                resultPath = Path.GetFullPath(target);
                ShowStatus(message);
            }
            catch (GitSession.GitUnavailableException)
            {
                if (this != null) ShowStatus(I18n.L(I18n.Keys.HistoryImportMissingGit), true);
            }
            catch (SvnHistoryImporter.AuthenticationException)
            {
                if (this != null) ShowSvnAuthenticationFailure();
            }
            catch (Exception ex)
            {
                if (this != null) ShowStatus(I18n.L(I18n.Keys.HistoryImportFailed) + "\n" + ex.Message, true);
            }
            finally
            {
                importing = false;
                if (this != null) UpdateControls();
            }
        }

        private void ShowStatus(string text, bool error = false)
        {
            statusText = text;
            statusIsError = error;
            status.text = text ?? string.Empty;
            status.messageType = error ? HelpBoxMessageType.Error : HelpBoxMessageType.Info;
            statusScroll.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void UpdateProgress()
        {
            progress.style.display = importing && !IsUvcsSource ? DisplayStyle.Flex : DisplayStyle.None;
            var versionCount = VersionCount;
            progress.highValue = Math.Max(1, versionCount);
            progress.value = versionsWritten;
            progress.title = I18n.L(I18n.Keys.HistoryImportProgress, versionsWritten, versionCount);
        }

        private void UpdateControls()
        {
            var index = sources.selectedIndex;
            form.SetEnabled(!Busy);
            var showSvn = currentSource == HistorySource.Subversion;
            var showSnapshots = currentSource == HistorySource.Snapshots;
            snapshotPanel.style.display = showSnapshots ? DisplayStyle.Flex : DisplayStyle.None;
            svnPanel.style.display = showSvn ? DisplayStyle.Flex : DisplayStyle.None;
            uvcsPanel.style.display = IsUvcsSource ? DisplayStyle.Flex : DisplayStyle.None;
            snapshotTab.style.unityFontStyleAndWeight = showSnapshots ? FontStyle.Bold : FontStyle.Normal;
            svnTab.style.unityFontStyleAndWeight = showSvn ? FontStyle.Bold : FontStyle.Normal;
            uvcsTab.style.unityFontStyleAndWeight = IsUvcsSource ? FontStyle.Bold : FontStyle.Normal;
            identityHint.text = I18n.L(IsUvcsSource ? I18n.Keys.UvcsImportIdentityHint
                : showSvn ? I18n.Keys.SvnImportIdentityHint : I18n.Keys.HistoryImportIdentityHint);
            svnInspect.SetEnabled(!string.IsNullOrWhiteSpace(svnSource.value));
            emptyHint.style.display = snapshots.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            sources.style.display = snapshots.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            moveEarlier.SetEnabled(index > 0);
            moveLater.SetEnabled(index >= 0 && index < snapshots.Count - 1);
            remove.SetEnabled(index >= 0);
            var hasSource = IsUvcsSource ? !string.IsNullOrWhiteSpace(uvcsExport.value) : VersionCount > 0;
            import.SetEnabled(hasSource && !string.IsNullOrWhiteSpace(destination.value));
            resultRow.style.display = resultPath == null ? DisplayStyle.None : DisplayStyle.Flex;
            reveal.style.display = resultRow.style.display;
            resultLocation.SetValueWithoutNotify(resultPath ?? string.Empty);
            resultLocation.tooltip = resultPath;
            ShowStatus(statusText, statusIsError);
            UpdateProgress();
        }
    }
}
