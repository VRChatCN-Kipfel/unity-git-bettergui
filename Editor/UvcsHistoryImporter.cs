using System;
using System.IO;
using System.Threading;
using Unity.VersionControl.Git;

namespace KF.GitUI
{
    public static class UvcsHistoryImporter
    {
        public static (string Branch, int CommitCount) Import(string exportPath, string requestedBranch,
            string destination, GitUser identity, SynchronizationContext uiContext = null)
        {
            using var source = File.OpenRead(exportPath);
            if (source.Length == 0) throw new InvalidDataException("The export file is empty.");
            return SnapshotHistoryImporter.PublishNewProject(new DirectoryInfo(destination), identity, uiContext,
                (session, worktree, _) =>
                {
                    var result = session.ImportFastExport(source, requestedBranch);
                    var projectVersion = new FileInfo(Path.Combine(worktree, "ProjectSettings", "ProjectVersion.txt"));
                    if (!projectVersion.Exists)
                        throw new InvalidDataException(I18n.L(I18n.Keys.UvcsImportProjectMissing, result.Branch));
                    if (projectVersion.Length == 0)
                        throw new InvalidDataException(I18n.L(I18n.Keys.UvcsImportProjectVersionEmpty, result.Branch));
                    Directory.CreateDirectory(Path.Combine(worktree, "Assets"));
                    return result;
                });
        }
    }
}
