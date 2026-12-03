using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.VersionControl.Git;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    internal enum FileComparisonScope { Staged, Unstaged, NewFile }

    internal sealed class FileDiffPreview : VisualElement
    {
        private readonly Label fileName;
        private readonly Label scopeLabel;
        private readonly Label status;
        private readonly Button open;
        private readonly Button switchScope;
        private readonly Button resolve;
        private readonly Button saveFile;
        private readonly Button restoreAsset;
        private readonly ListView lines;
        private GitSession session;
        private ChangeItem selected;
        private FileComparisonScope scope;
        private readonly bool historical;
        private GitLogEntry historyCommit;
        private bool compareWorkingCopy;
        private CancellationTokenSource pending;
        private bool openWhenReady;

        internal FileDiffPreview(bool historical, Action<ChangeItem> resolveConflicts = null,
            Action<ChangeItem> saveHistoricalFile = null, Action<ChangeItem> restoreHistoricalAsset = null)
        {
            this.historical = historical;
            var role = historical ? "history" : "working";
            name = role + "-file-preview";
            style.flexGrow = 1;
            style.minHeight = 84;
            style.paddingLeft = 6;
            style.paddingRight = 6;
            style.paddingTop = 4;

            fileName = new Label { name = role + "-preview-path" };
            fileName.style.whiteSpace = WhiteSpace.Normal;
            fileName.style.unityFontStyleAndWeight = FontStyle.Bold;
            Add(fileName);
            var toolbar = new VisualElement();
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.flexWrap = Wrap.Wrap;
            toolbar.style.alignItems = Align.Center;
            scopeLabel = new Label { name = role + "-preview-scope" };
            scopeLabel.style.flexGrow = 1;
            toolbar.Add(scopeLabel);
            switchScope = new Button(ToggleScope) { name = role + "-preview-switch-scope" };
            toolbar.Add(switchScope);
            open = new Button(OpenComparison) { name = role + "-preview-open", text = I18n.L(I18n.Keys.ChangesPreviewOpen) };
            toolbar.Add(open);
            if (saveHistoricalFile != null)
            {
                saveFile = new Button(() => saveHistoricalFile(selected))
                {
                    name = role + "-preview-save-file",
                    tooltip = I18n.L(I18n.Keys.HistorySaveFileHint),
                };
                toolbar.Add(saveFile);
            }
            if (restoreHistoricalAsset != null)
            {
                restoreAsset = new Button(() => restoreHistoricalAsset(selected))
                {
                    name = "history-preview-restore-asset",
                    text = I18n.L(I18n.Keys.HistoryRestoreAsset),
                };
                toolbar.Add(restoreAsset);
            }
            resolve = new Button(() => resolveConflicts?.Invoke(selected)) { name = role + "-preview-resolve", text = I18n.L(I18n.Keys.ChangesPreviewResolve) };
            toolbar.Add(resolve);
            Add(toolbar);

            status = new Label { name = role + "-preview-status" };
            status.style.whiteSpace = WhiteSpace.Normal;
            Add(status);
            lines = new ListView(new List<DiffRow>(), DiffViewer.RowHeightPx, () => new VisualElement(), BindRow)
            {
                name = role + "-preview-lines",
                selectionType = SelectionType.None,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
            };
            lines.style.flexGrow = 1;
            Add(lines);
            RegisterCallback<DetachFromPanelEvent>(_ => pending?.Cancel());
            SetFile(null, null);
        }

        internal void SetFile(GitSession repository, ChangeItem item)
        {
            var previousPath = selected?.OpsPath ?? selected?.Path;
            var path = item?.OpsPath ?? item?.Path;
            var keepScope = repository == session && path == previousPath && scope == FileComparisonScope.Unstaged;
            session = repository;
            selected = item != null && !item.IsDirectory && !string.IsNullOrEmpty(path) ? item : null;
            var entry = selected?.Entry;
            scope = entry?.Untracked == true ? FileComparisonScope.NewFile
                : entry?.Staged == true && !(keepScope && HasBothScopes(entry.Value)) ? FileComparisonScope.Staged
                : FileComparisonScope.Unstaged;
            openWhenReady = false;
            UpdateContent();
        }

        internal void SetHistoricalFile(GitSession repository, GitLogEntry commit, ChangeItem item,
            bool openInWindow = false, bool? useWorkingCopy = null)
        {
            var path = item?.OpsPath ?? item?.Path;
            var sameFile = repository == session && commit.CommitID == historyCommit.CommitID
                && path == (selected?.OpsPath ?? selected?.Path) && item?.ComparisonParent == selected?.ComparisonParent;
            compareWorkingCopy = useWorkingCopy ?? (sameFile && compareWorkingCopy);
            session = repository;
            historyCommit = commit;
            selected = item != null && !item.IsDirectory && !string.IsNullOrEmpty(path) ? item : null;
            openWhenReady = openInWindow;
            UpdateContent();
        }

        internal static string HistoricalFileVersion(GitLogEntry commit, ChangeItem item)
        {
            if (item == null || item.IsDirectory || string.IsNullOrEmpty(commit.CommitID)) return null;
            if (!item.DeletedInHistory) return commit.CommitID;
            return item.ComparisonParent ?? (commit.Parents?.Count > 0 ? commit.Parents[0] : null);
        }

        internal void UpdateSaveFileAvailability(bool busy)
        {
            saveFile?.SetEnabled(!busy);
            restoreAsset?.SetEnabled(!busy);
        }

        private static bool HasBothScopes(GitStatusEntry entry)
        {
            return entry.Staged && entry.WorkTreeStatus != GitFileStatus.None;
        }

        private void ToggleScope()
        {
            if (historical) compareWorkingCopy = !compareWorkingCopy;
            else scope = scope == FileComparisonScope.Staged ? FileComparisonScope.Unstaged : FileComparisonScope.Staged;
            UpdateContent();
        }

        private string ScopeTitle(FileComparisonScope current)
        {
            switch (current)
            {
                case FileComparisonScope.Staged: return I18n.L(I18n.Keys.ChangesPreviewStaged);
                case FileComparisonScope.NewFile: return I18n.L(I18n.Keys.ChangesPreviewNew);
                default: return I18n.L(I18n.Keys.ChangesPreviewUnstaged);
            }
        }

        private async void UpdateContent()
        {
            pending?.Cancel();
            pending = null;
            var item = selected;
            var repository = session;
            var entry = historical ? null : item?.Entry;
            var path = item?.OpsPath ?? item?.Path;
            var current = scope;
            var commit = historyCommit;
            var source = historical ? HistoricalFileVersion(commit, item) : null;
            var againstWorkingCopy = historical && compareWorkingCopy && source != null;
            var parent = item?.ComparisonParent ?? ((commit.Parents?.Count ?? 0) > 0 ? commit.Parents[0] : null);
            var canCompare = repository != null && item != null && (historical
                ? !string.IsNullOrEmpty(commit.CommitID)
                : entry?.Ignored != true && entry?.Unmerged != true);
            fileName.text = path ?? "";
            fileName.style.display = path == null ? DisplayStyle.None : DisplayStyle.Flex;
            scopeLabel.text = canCompare ? ComparisonTitle(current, commit, parent, againstWorkingCopy ? source : null, item.DeletedInHistory) : "";
            var bothScopes = historical ? canCompare && source != null : canCompare && entry.HasValue && HasBothScopes(entry.Value);
            switchScope.style.display = bothScopes ? DisplayStyle.Flex : DisplayStyle.None;
            switchScope.text = historical
                ? I18n.L(againstWorkingCopy ? I18n.Keys.HistoryPreviewCommitChanges : I18n.Keys.HistoryPreviewCompareWorking)
                : ScopeTitle(current == FileComparisonScope.Staged ? FileComparisonScope.Unstaged : FileComparisonScope.Staged);
            resolve.style.display = entry?.Unmerged == true ? DisplayStyle.Flex : DisplayStyle.None;
            if (saveFile != null)
            {
                var deleted = item?.DeletedInHistory == true;
                saveFile.style.display = canCompare && source != null ? DisplayStyle.Flex : DisplayStyle.None;
                saveFile.text = I18n.L(deleted ? I18n.Keys.HistorySaveDeletedFileCopy : I18n.Keys.HistorySaveFileCopy);
            }
            if (restoreAsset != null)
            {
                var canRestore = source != null && HistoricalAssetRestore.CanOffer(repository, path);
                restoreAsset.style.display = canRestore ? DisplayStyle.Flex : DisplayStyle.None;
                restoreAsset.tooltip = canRestore ? I18n.L(I18n.Keys.HistoryRestoreAssetHint, ShortId(source)) : "";
            }
            open.style.display = DisplayStyle.None;
            SetRows(null);
            if (!canCompare)
            {
                SetStatus(entry?.Unmerged == true ? I18n.Keys.ChangesPreviewConflict
                    : entry?.Ignored == true ? I18n.Keys.ChangesPreviewIgnored
                    : historical ? I18n.Keys.HistoryPreviewSelectFile : I18n.Keys.ChangesPreviewSelectFile);
                return;
            }

            SetStatus(I18n.Keys.DiffLoading);
            var request = new CancellationTokenSource();
            pending = request;
            try
            {
                var original = item.Entry?.OriginalPath?.Replace('\\', '/');
                var result = await Task.Run(() =>
                {
                    request.Token.ThrowIfCancellationRequested();
                    if (againstWorkingCopy)
                    {
                        var comparison = repository.CompareHistoricalFileWithWorkingCopy(source, path, request.Token);
                        return (Rows: ParseRows(comparison.Diff, path), Missing: comparison.MissingWorkingFile);
                    }
                    var diff = historical
                        ? repository.ReadHistoryFileComparison(commit.CommitID, parent, path, original, request.Token)
                        : repository.ReadWorkingFileComparison(path, original, current, request.Token);
                    return (Rows: ParseRows(diff), Missing: false);
                }, request.Token);
                if (pending != request || request.IsCancellationRequested) return;
                SetRows(result.Rows);
                SetStatus(result.Missing ? I18n.Keys.HistoryPreviewWorkingMissing
                    : result.Rows.Count == 0 ? I18n.Keys.DiffNoChanges : null);
                var hasRows = result.Rows.Count > 0;
                open.style.display = hasRows ? DisplayStyle.Flex : DisplayStyle.None;
                if (openWhenReady && hasRows) OpenComparison();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (pending != request || request.IsCancellationRequested) return;
                SetStatus(I18n.Keys.DiffError);
                status.tooltip = ex.Message;
            }
            finally
            {
                if (pending == request) pending = null;
                request.Dispose();
            }
        }

        private string ComparisonTitle(FileComparisonScope current, GitLogEntry commit, string parent, string workingSource, bool deleted)
        {
            if (!historical) return ScopeTitle(current);
            if (workingSource != null)
                return I18n.L(deleted ? I18n.Keys.HistoryPreviewDeletedToWorking : I18n.Keys.HistoryPreviewToWorking, ShortId(workingSource));
            return parent == null ? I18n.L(I18n.Keys.HistoryPreviewFirstVersion, commit.ShortID)
                : I18n.L(I18n.Keys.HistoryPreviewToParent, ShortId(parent), commit.ShortID);
        }

        private static string ShortId(string revision) => revision.Substring(0, Math.Min(7, revision.Length));

        private static List<DiffRow> ParseRows(string diff, string repositoryPath = null)
        {
            var files = UnifiedDiffParser.Parse(diff);
            if (repositoryPath != null)
            {
                foreach (var file in files)
                {
                    file.OldPath = repositoryPath;
                    file.NewPath = repositoryPath;
                }
            }
            return DiffRows.Build(files, 0);
        }

        private void BindRow(VisualElement host, int index)
        {
            host.Clear();
            host.Add(DiffViewer.BuildRowElement((DiffRow)lines.itemsSource[index]));
        }

        private void SetRows(List<DiffRow> rows)
        {
            lines.itemsSource = rows ?? new List<DiffRow>();
            lines.style.display = rows != null && rows.Count > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            lines.Rebuild();
        }

        private void SetStatus(string key)
        {
            status.text = key == null ? "" : I18n.L(key);
            status.tooltip = "";
            status.style.display = key == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void OpenComparison()
        {
            if (selected == null || !(lines.itemsSource is List<DiffRow> rows) || rows.Count == 0) return;
            DiffViewer.Open(scopeLabel.text + " · " + (selected.OpsPath ?? selected.Path), rows);
        }
    }
}
