using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Unity.VersionControl.Git;
using UnityEngine;

namespace KF.GitUI.Tests
{
    public static class SnapshotHistorySmokeTest
    {
        private const string ProjectVersion = "m_EditorVersion: 2022.3.22f1\n";

        public static void Run()
        {
            var parent = Path.GetDirectoryName(Environment.CurrentDirectory);
            var sandbox = Path.Combine(parent, "e2e-snapshot-history-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sandbox);
            try
            {
                VerifyImport(sandbox);
                Debug.Log("[gitui-snapshot-history] ALL OK");
            }
            finally
            {
                FixtureUtil.DeleteDir(sandbox);
            }
        }

        private static void VerifyImport(string sandbox)
        {
            var archivePath = Path.Combine(sandbox, "初版 备份.zip");
            using (var file = File.Create(archivePath))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "Backup/Game/ProjectSettings/ProjectVersion.txt", ProjectVersion);
                WriteEntry(archive, "Backup/Game/Assets/Story.txt", "First edition\n");
                WriteEntry(archive, "Backup/Game/Assets/Removed.asset", "Removed in the next version\n");
                WriteEntry(archive, "Backup/Game/Library/cache.bin", "Generated cache\n");
                WriteEntry(archive, "Backup/Game/.git/config", "Ignored Git metadata\n");
                WriteEntry(archive, "Backup/OtherFile.txt", "Outside the project\n");
            }
            File.SetLastWriteTimeUtc(archivePath, new DateTime(2022, 1, 23, 13, 10, 0, DateTimeKind.Utc));
            var directory = Path.Combine(sandbox, "第二版");
            WriteFile(directory, "ProjectSettings/ProjectVersion.txt", ProjectVersion);
            WriteFile(directory, "Assets/Story.txt", "Second edition\n");
            WriteFile(directory, "Assets/Library/Keep.txt", "Nested asset\n");
            WriteFile(directory, "Assets/New.asset", "Added in the second version\n");
            WriteFile(directory, ".gitignore", "# Original rule\n*.asset\n");
            WriteFile(directory, "UserSettings/local.txt", "Local file\n");
            WriteFile(directory, "Packages/.svn/entries", "Old SVN metadata\n");
            var sourceAsset = Path.Combine(directory, "Assets", "Story.txt");
            File.SetAttributes(sourceAsset, File.GetAttributes(sourceAsset) | FileAttributes.ReadOnly);
            Directory.SetLastWriteTimeUtc(directory, new DateTime(2021, 4, 5, 9, 0, 0, DateTimeKind.Utc));

            var zipPreview = SnapshotHistoryImporter.Inspect(archivePath);
            var directoryPreview = SnapshotHistoryImporter.Inspect(directory);
            if (!zipPreview.IsZip || zipPreview.ProjectRootInZip != "Backup/Game" || zipPreview.Files != 3
                || directoryPreview.IsZip || directoryPreview.Files != 5)
                throw new Exception("The ZIP and folder previews did not describe the imported files.");

            var archiveBytes = File.ReadAllBytes(archivePath);
            var destination = Path.Combine(sandbox, "导入结果");
            var identity = new GitUser("Unity Snapshot Test", "snapshot@example.invalid");
            // A caller's repository override must not affect the imported project.
            var originalGitDir = Environment.GetEnvironmentVariable("GIT_DIR");
            try
            {
                Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(sandbox, "caller.git"));
                SnapshotHistoryImporter.Import(new[] { archivePath, directory, directory }, destination, identity);
            }
            finally
            {
                Environment.SetEnvironmentVariable("GIT_DIR", originalGitDir);
            }
            if (Directory.Exists(Path.Combine(sandbox, "caller.git")))
                throw new Exception("The import initialized a repository configured by the caller.");
            using var repository = GitSession.Open(destination);
            var history = repository.LoadHistory(10);
            if (history.Count != 3 || history[0].Summary != "Import 第二版" || history[1].Summary != "Import 第二版"
                || history[2].Summary != "Import 初版 备份" || history[0].Parents.Single() != history[1].CommitID
                || history[1].Parents.Single() != history[2].CommitID)
                throw new Exception("Import did not respect the requested order or retain an unchanged snapshot.");
            if (history[2].Time.ToUniversalTime() != zipPreview.SourceDate.ToUniversalTime()
                || history[1].Time.ToUniversalTime() != directoryPreview.SourceDate.ToUniversalTime())
                throw new Exception("Snapshot source times were not retained.");
            if (repository.ShowFileAtCommit(history[2].CommitID, "Assets/Story.txt").Trim() != "First edition"
                || repository.ShowFileAtCommit(history[2].CommitID, "Assets/Removed.asset").Trim() != "Removed in the next version"
                || File.Exists(Path.Combine(destination, "Assets", "Removed.asset"))
                || !File.Exists(Path.Combine(destination, "Assets", "Library", "Keep.txt"))
                || File.ReadAllText(Path.Combine(destination, ".gitignore")) != "# Original rule\n*.asset\n"
                || File.ReadAllText(Path.Combine(destination, "Assets", "Story.txt")) != "Second edition\n"
                || Directory.Exists(Path.Combine(destination, "UserSettings"))
                || repository.ShowFileAtCommit(history[0].CommitID, "Assets/New.asset").Trim() != "Added in the second version"
                || repository.LoadStatus().Entries.Any(entry => !entry.Ignored))
                throw new Exception("The imported repository did not preserve project additions, deletions and snapshot files.");
            if (!archiveBytes.SequenceEqual(File.ReadAllBytes(archivePath))
                || File.ReadAllText(sourceAsset) != "Second edition\n"
                || (File.GetAttributes(sourceAsset) & FileAttributes.ReadOnly) == 0)
                throw new Exception("Import changed its source files.");

            var importedAsset = Path.Combine(destination, "Assets", "Story.txt");
            if ((File.GetAttributes(importedAsset) & FileAttributes.ReadOnly) != 0)
                throw new Exception("The imported project must remain editable.");
            var git = repository.Platform.Environment.GitExecutablePath.ToString();
            FixtureUtil.RunCli(git, "config commit.gpgsign false", destination, out var signError, out _);
            FixtureUtil.RunCli(git, "config core.hooksPath .git/hooks", destination, out var hooksError, out _);
            if (!string.IsNullOrEmpty(signError) || !string.IsNullOrEmpty(hooksError))
                throw new Exception("Could not prepare the new repository for a follow-up commit.");
            File.WriteAllText(importedAsset, "Continued work\n");
            repository.Stage(new[] { "Assets/Story.txt" });
            repository.Commit("Continue working", null, false, false, false);
            if (repository.LoadHistory(1).Single().Parents.Single() != history[0].CommitID)
                throw new Exception("The imported history cannot be continued normally.");

            var invalidArchive = Path.Combine(sandbox, "invalid.zip");
            using (var file = File.Create(invalidArchive))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "ProjectSettings/ProjectVersion.txt", ProjectVersion);
                WriteEntry(archive, "Assets/../../non-project.txt", "This path must be rejected\n");
            }
            var failedDestination = Path.Combine(sandbox, "Failed Project");
            try
            {
                SnapshotHistoryImporter.Import(new[] { directory, invalidArchive }, failedDestination, identity);
                throw new Exception("An invalid ZIP entry was accepted.");
            }
            catch (InvalidDataException) { }
            if (Directory.Exists(failedDestination) || File.Exists(Path.Combine(sandbox, "non-project.txt"))
                || Directory.EnumerateDirectories(sandbox, ".gitui-history-import-*").Any())
                throw new Exception("A failed import published a project or left a staging folder.");
        }

        private static void WriteEntry(ZipArchive archive, string path, string contents)
        {
            using var writer = new StreamWriter(archive.CreateEntry(path).Open(), new System.Text.UTF8Encoding(false));
            writer.Write(contents);
        }

        private static void WriteFile(string root, string path, string contents)
        {
            var file = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, contents);
        }
    }
}
