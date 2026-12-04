using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    public sealed partial class HistoryImportWindow
    {
        private SvnHistoryImporter.Preview svnPreview;
        private TextField svnSource;
        private TextField svnClient;
        private TextField svnMessage;
        private Label svnRange;
        private Button svnInspect;
        private ListView svnRevisions;
        private Foldout svnAuth;
        private Label svnSshHint;
        private TextField svnUsername;
        private TextField svnPassword;

        private VisualElement BuildSvnPanel()
        {
            var sourceValue = svnSource?.value ?? string.Empty;
            var clientValue = svnClient?.value ?? string.Empty;
            var selected = svnRevisions?.selectedIndex ?? -1;
            var panel = new VisualElement { name = "history-svn-panel" };
            panel.style.flexGrow = 1f;
            panel.style.marginBottom = 8;

            var guidance = new Label(I18n.L(I18n.Keys.SvnImportDetails));
            guidance.style.whiteSpace = WhiteSpace.Normal;
            guidance.style.marginBottom = 6;
            panel.Add(guidance);

            var sourceRow = ButtonRow();
            svnSource = new TextField(I18n.L(I18n.Keys.SvnImportSource)) { name = "svn-source", value = sourceValue };
            FitPathField(svnSource);
            sourceRow.Add(svnSource);
            sourceRow.Add(new Button(ChooseSvnWorkingCopy)
            {
                name = "svn-choose-working-copy",
                text = I18n.L(I18n.Keys.SvnImportWorkingCopy),
            });
            panel.Add(sourceRow);

            var clientRow = ButtonRow();
            svnClient = new TextField(I18n.L(I18n.Keys.SvnImportClient))
            {
                name = "svn-client",
                value = clientValue,
                tooltip = I18n.L(I18n.Keys.SvnImportClientHint),
            };
            FitPathField(svnClient);
            clientRow.Add(svnClient);
            clientRow.Add(new Button(ChooseSvnClient) { text = I18n.L(I18n.Keys.SvnImportChooseClient) });
            svnInspect = new Button(ReadSvnRevisions) { name = "svn-inspect", text = I18n.L(I18n.Keys.SvnImportInspect) };
            clientRow.Add(svnInspect);
            panel.Add(clientRow);
            panel.Add(BuildSvnAuthentication());
            svnSshHint = new Label(I18n.L(I18n.Keys.SvnImportSshHint)) { name = "svn-ssh-hint" };
            svnSshHint.style.whiteSpace = WhiteSpace.Normal;
            panel.Add(svnSshHint);
            UpdateSvnAuthenticationMode();

            svnRange = new Label { name = "svn-revision-range" };
            svnRange.style.whiteSpace = WhiteSpace.Normal;
            svnRange.style.marginTop = 4;
            panel.Add(svnRange);
            svnRevisions = new ListView(Array.Empty<SvnHistoryImporter.Revision>(), 42, MakeSnapshotRow, BindSvnRow)
            {
                name = "svn-revisions",
                selectionType = SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly,
            };
            svnRevisions.style.flexGrow = 1f;
            svnRevisions.style.minHeight = 84;
            panel.Add(svnRevisions);
            svnMessage = new TextField(I18n.L(I18n.Keys.SvnImportMessage))
            {
                name = "svn-revision-message",
                isReadOnly = true,
                multiline = true,
            };
            svnMessage.style.height = 50;
            svnMessage.style.marginTop = 4;
            panel.Add(svnMessage);

            svnSource.RegisterValueChangedCallback(_ => ClearSvnSource());
            svnClient.RegisterValueChangedCallback(_ => ClearSvnSource());
            svnRevisions.selectionChanged += _ => RefreshSvnMessage();
            ShowSvnPreview(selected);
            return panel;
        }

        private Foldout BuildSvnAuthentication()
        {
            svnAuth = new Foldout
            {
                name = "svn-authentication",
                text = I18n.L(I18n.Keys.SvnImportAuthentication),
                value = svnAuth?.value ?? false,
            };
            var hint = new Label(I18n.L(I18n.Keys.SvnImportAuthHint));
            hint.style.whiteSpace = WhiteSpace.Normal;
            svnAuth.Add(hint);
            svnUsername = new TextField(I18n.L(I18n.Keys.SvnImportUsername))
            {
                name = "svn-username",
                value = svnUsername?.value ?? string.Empty,
            };
            svnPassword = new TextField(I18n.L(I18n.Keys.SvnImportPassword))
            {
                name = "svn-password",
                isPasswordField = true,
                value = svnPassword?.value ?? string.Empty,
            };
            svnUsername.RegisterValueChangedCallback(_ => ClearSvnPreview());
            svnPassword.RegisterValueChangedCallback(_ => ClearSvnPreview());
            svnAuth.Add(svnUsername);
            svnAuth.Add(svnPassword);
            return svnAuth;
        }

        private bool TryReadSvnCredentials(out SvnHistoryImporter.Credentials credentials)
        {
            credentials = null;
            if (SvnHistoryImporter.IsSshSource(svnSource.value)) return true;
            var username = svnUsername.value;
            var password = svnPassword.value;
            var hasUser = !string.IsNullOrWhiteSpace(username);
            var hasPassword = !string.IsNullOrEmpty(password);
            if (!hasUser && !hasPassword) return true;
            if (hasUser && hasPassword)
            {
                try
                {
                    credentials = new SvnHistoryImporter.Credentials(username, password);
                    return true;
                }
                catch (ArgumentException ex)
                {
                    ShowStatus(ex.Message, true);
                    return false;
                }
            }
            svnAuth.value = true;
            ShowStatus(I18n.L(I18n.Keys.SvnImportAuthRequired), true);
            (hasUser ? svnPassword : svnUsername).Focus();
            return false;
        }

        private void UpdateSvnAuthenticationMode()
        {
            var ssh = SvnHistoryImporter.IsSshSource(svnSource.value);
            svnAuth.style.display = ssh ? DisplayStyle.None : DisplayStyle.Flex;
            svnSshHint.style.display = ssh ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void ClearSvnSource()
        {
            UpdateSvnAuthenticationMode();
            svnUsername.SetValueWithoutNotify(string.Empty);
            svnPassword.SetValueWithoutNotify(string.Empty);
            ClearSvnPreview();
        }

        private void ShowSvnAuthenticationFailure()
        {
            svnPreview = null;
            ShowSvnPreview(-1);
            var ssh = SvnHistoryImporter.IsSshSource(svnSource.value);
            if (!ssh) svnAuth.value = true;
            ShowStatus(I18n.L(ssh ? I18n.Keys.SvnImportSshFailed : I18n.Keys.SvnImportAuthFailed), true);
        }

        private void ChooseSvnWorkingCopy()
        {
            var folder = EditorUtility.OpenFolderPanel(I18n.L(I18n.Keys.SvnImportWorkingCopy), GitIgnoreTemplateLibrary.ProjectRoot(), "");
            if (!string.IsNullOrEmpty(folder)) svnSource.value = folder;
        }

        private void ChooseSvnClient()
        {
            var extension = Path.DirectorySeparatorChar == '\\' ? "exe" : "";
            var path = EditorUtility.OpenFilePanel(I18n.L(I18n.Keys.SvnImportChooseClient), GitIgnoreTemplateLibrary.ProjectRoot(), extension);
            if (!string.IsNullOrEmpty(path)) svnClient.value = path;
        }

        private void ClearSvnPreview()
        {
            svnPreview = null;
            ShowSvnPreview(-1);
            ShowStatus(null);
            UpdateControls();
        }

        private async void ReadSvnRevisions()
        {
            var source = svnSource.value.Trim();
            if (Busy || source.Length == 0 || !TryReadSvnCredentials(out var credentials)) return;
            var client = svnClient.value.Trim();
            if (client.Length == 0) client = "svn";

            inspecting = true;
            svnPreview = null;
            ShowSvnPreview(-1);
            ShowStatus(I18n.L(I18n.Keys.SvnImportInspecting));
            UpdateControls();
            try
            {
                var preview = await Task.Run(() => SvnHistoryImporter.Inspect(source, client, credentials));
                if (this == null) return;
                svnPreview = preview;
                ShowSvnPreview(preview.Revisions.Count - 1);
                ShowStatus(null);
            }
            catch (SvnHistoryImporter.AuthenticationException)
            {
                if (this != null) ShowSvnAuthenticationFailure();
            }
            catch (Exception ex)
            {
                if (this != null) ShowStatus(I18n.L(I18n.Keys.SvnImportInspectFailed) + "\n" + ex.Message, true);
            }
            finally
            {
                inspecting = false;
                if (this != null) UpdateControls();
            }
        }

        private void ShowSvnPreview(int selected)
        {
            var revisions = svnPreview?.Revisions.ToArray() ?? Array.Empty<SvnHistoryImporter.Revision>();
            var count = revisions.Length;
            svnRange.text = count > 0 ? I18n.L(I18n.Keys.SvnImportRevisionRange, count, revisions[0].Number,
                revisions[count - 1].Number, svnPreview.PegRevision) : string.Empty;
            svnRange.tooltip = svnPreview?.ProjectUrl;
            svnRange.style.display = count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            svnRevisions.itemsSource = revisions;
            svnRevisions.Rebuild();
            if (selected >= 0 && selected < count)
            {
                svnRevisions.SetSelectionWithoutNotify(new[] { selected });
                svnRevisions.ScrollToItem(selected);
            }
            else svnRevisions.ClearSelection();
            RefreshSvnMessage();
        }

        private void BindSvnRow(VisualElement row, int index)
        {
            var revision = (SvnHistoryImporter.Revision)svnRevisions.itemsSource[index];
            var author = string.IsNullOrWhiteSpace(revision.Author) ? I18n.L(I18n.Keys.SvnImportNoAuthor) : revision.Author;
            var date = revision.Date?.ToLocalTime().ToString("g") ?? I18n.L(I18n.Keys.SvnImportNoDate);
            row.Q<Label>("snapshot-name").text = "r" + revision.Number + " · " + author + " · " + date;
            var message = SourcedMessage(revision);
            var end = message.IndexOfAny(new[] { '\r', '\n' });
            row.Q<Label>("snapshot-details").text = end < 0 ? message : message.Substring(0, end);
            row.tooltip = message;
        }

        private void RefreshSvnMessage()
        {
            var index = svnRevisions.selectedIndex;
            var count = svnRevisions.itemsSource.Count;
            var hasSelection = index >= 0 && index < count;
            svnMessage.SetValueWithoutNotify(hasSelection ? SourcedMessage((SvnHistoryImporter.Revision)svnRevisions.itemsSource[index]) : "");
            svnMessage.style.display = hasSelection ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private static string SourcedMessage(SvnHistoryImporter.Revision revision)
        {
            return string.IsNullOrWhiteSpace(revision.Message) ? I18n.L(I18n.Keys.SvnImportNoMessage) : revision.Message.Trim();
        }
    }
}
