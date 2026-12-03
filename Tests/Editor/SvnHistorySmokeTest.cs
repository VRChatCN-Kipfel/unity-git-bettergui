using System;
using System.IO;
using System.Linq;
using System.Text;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.IO;
using Unity.VersionControl.Git.Tasks;
using UnityEngine;

namespace KF.GitUI.Tests
{
    public static class SvnHistorySmokeTest
    {
        public static void Run()
        {
            var binaries = Environment.GetEnvironmentVariable("GITUI_SVN_TEST_BIN");
            if (string.IsNullOrWhiteSpace(binaries))
                throw new InvalidOperationException("Set GITUI_SVN_TEST_BIN to a directory containing svn and svnadmin.");
            var extension = Path.DirectorySeparatorChar == '\\' ? ".exe" : string.Empty;
            var svn = Path.Combine(binaries, "svn" + extension);
            var admin = Path.Combine(binaries, "svnadmin" + extension);
            var sandbox = Path.Combine(Path.GetDirectoryName(Environment.CurrentDirectory), "e2e-svn-history-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sandbox);
            try
            {
                VerifyHistory(sandbox, svn, admin);
                Debug.Log("[gitui-svn-history] ALL OK");
            }
            finally
            {
                FixtureUtil.DeleteDir(sandbox);
            }
        }

        private static void VerifyHistory(string sandbox, string svn, string admin)
        {
            var repositoryPath = Path.Combine(sandbox, "Repository");
            Require(sandbox, admin, "create", repositoryPath);
            var repoUrl = new Uri(repositoryPath).AbsoluteUri.TrimEnd('/');
            var oldUrl = repoUrl + "/Initial%20Project";
            var projectUrl = repoUrl + "/Main%20Project";
            var unrelated = repoUrl + "/Unrelated";
            var seed = Path.Combine(sandbox, "Seed");
            Directory.CreateDirectory(Path.Combine(seed, "Assets"));
            Directory.CreateDirectory(Path.Combine(seed, "ProjectSettings"));
            File.WriteAllText(Path.Combine(seed, "Assets", "Old.txt"), "First version\n");
            File.WriteAllText(Path.Combine(seed, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.22f1\n");
            RequireSvn(sandbox, svn, "import", "--username", "ArtistA", "-m", "Create project", seed, oldUrl);
            RequireSvn(sandbox, svn, "mkdir", "--username", "ArtistA", "-m", "Unrelated change", unrelated);
            RequireSvn(sandbox, svn, "move", "--username", "ArtistB", "-m", "Move project", oldUrl, projectUrl);

            var workingCopy = Path.Combine(sandbox, "Working@Copy");
            RequireSvn(sandbox, svn, "checkout", projectUrl, workingCopy);
            RequireSvn(sandbox, svn, "delete", Path.Combine(workingCopy, "Assets", "Old.txt") + "@");
            var asset = Path.Combine(workingCopy, "Assets", "New.txt");
            File.WriteAllText(asset, "Current version\n");
            RequireSvn(sandbox, svn, "add", asset + "@");
            var message = Path.Combine(sandbox, "message.txt");
            File.WriteAllText(message, "Update assets\n\n旧素材归档说明\n", new UTF8Encoding(false));
            RequireSvn(sandbox, svn, "commit", "--username", "ArtistC", "--encoding", "UTF-8", "--file", message, workingCopy + "@");

            var preview = SvnHistoryImporter.Inspect(workingCopy, svn);
            var fromUrl = SvnHistoryImporter.Inspect(projectUrl, svn);
            if (preview.PegRevision != 4 || preview.ProjectUrl != fromUrl.ProjectUrl
                || preview.RepositoryId != fromUrl.RepositoryId || preview.ProjectUrl != projectUrl
                || !preview.Revisions.Select(revision => revision.Number).SequenceEqual(new long[] { 1, 3, 4 })
                || preview.Revisions[2].Author != "ArtistC" || !preview.Revisions[2].Message.Contains("旧素材归档说明"))
                throw new Exception("The SVN preview did not preserve the selected project history and metadata.");

            // Later commits and uncommitted working-copy edits must not change the pinned plan.
            RequireSvn(sandbox, svn, "mkdir", "--username", "ArtistD", "-m", "After preview", projectUrl + "/Assets/AfterPreview");
            File.WriteAllText(asset, "Uncommitted local edit\n");
            var identity = new GitUser("Unity Migration Fixture", "migration@example.invalid");
            var target = Path.Combine(sandbox, "Imported project");
            var editorPath = SPath.CurrentDirectory;
            SvnHistoryImporter.Import(preview, target, identity);
            if (SPath.CurrentDirectory != editorPath)
                throw new Exception("Import changed the editor's shared repository path.");

            using var git = GitSession.Open(target);
            var history = git.LoadHistory(8);
            if (history.Count != 3 || history[0].Summary != "Update assets" || history[1].Summary != "Move project"
                || history[2].Summary != "Create project" || history[0].Parents.Single() != history[1].CommitID
                || history[1].Parents.Single() != history[2].CommitID || history[0].AuthorName != "ArtistC"
                || !history[0].AuthorEmail.EndsWith("@svn-import.invalid", StringComparison.Ordinal)
                || history[0].CommitName != identity.Name || history[0].Time.ToUnixTimeSeconds() != preview.Revisions[2].Date?.ToUnixTimeSeconds()
                || !history[0].Description.Contains("旧素材归档说明") || !history[0].Description.Contains("SVN-Revision: 4")
                || !history[2].Description.Contains("SVN-Revision: 1"))
                throw new Exception("The imported Git history did not preserve SVN revision order and metadata.");
            if (git.ShowFileAtCommit(history[2].CommitID, "Assets/Old.txt").Trim() != "First version"
                || !File.Exists(Path.Combine(target, "Assets", "New.txt"))
                || File.Exists(Path.Combine(target, "Assets", "Old.txt"))
                || Directory.Exists(Path.Combine(target, "Assets", "AfterPreview"))
                || File.ReadAllText(Path.Combine(target, "Assets", "New.txt")) != "Current version\n"
                || git.LoadStatus().Entries.Any(entry => !entry.Ignored)
                || File.ReadAllText(asset) != "Uncommitted local edit\n")
                throw new Exception("The imported project did not match the pinned revisions or changed its source.");

            var insideSource = Path.Combine(workingCopy, "Imported project");
            try
            {
                SvnHistoryImporter.Import(preview, insideSource, identity);
                throw new Exception("Import unexpectedly wrote into the SVN working copy.");
            }
            catch (IOException) { }
            if (Directory.Exists(insideSource)) throw new Exception("The SVN working copy was modified by import.");

            var invalid = SvnHistoryImporter.Inspect(unrelated, svn);
            var failedTarget = Path.Combine(sandbox, "Rejected project");
            try
            {
                SvnHistoryImporter.Import(invalid, failedTarget, identity);
                throw new Exception("An SVN directory without a Unity project was imported.");
            }
            catch (InvalidDataException) { }
            if (Directory.Exists(failedTarget) || Directory.EnumerateDirectories(sandbox, ".gitui-history-import-*").Any())
                throw new Exception("The failed SVN import published an incomplete project.");

            var gitExecutable = git.Platform.Environment.GitExecutablePath.ToString();
            Require(target, gitExecutable, "config", "--local", "commit.gpgsign", "false");
            Require(target, gitExecutable, "config", "--local", "core.hooksPath", ".git/hooks");
            File.WriteAllText(Path.Combine(target, "Assets", "New.txt"), "Continued in Git\n");
            git.Stage(new[] { "Assets/New.txt" });
            git.Commit("Continue after SVN migration", null, false, false, false);
            if (git.LoadHistory(1).Single().Parents.Single() != history[0].CommitID)
                throw new Exception("A normal Git commit did not continue the imported SVN history.");
        }

        private static void RequireSvn(string sandbox, string svn, params string[] arguments)
        {
            Require(sandbox, svn, arguments.Take(1).Concat(new[] { "--non-interactive", "--no-auth-cache", "--config-dir", Path.Combine(sandbox, "Config") })
                .Concat(arguments.Skip(1)).ToArray());
        }

        private static void Require(string sandbox, string executable, params string[] arguments)
        {
            var windows = Path.DirectorySeparatorChar == '\\';
            var command = string.Join(" ", arguments.Select(argument => GitCommandLine.QuoteArgument(argument, windows)));
            FixtureUtil.RunCli(executable, command, sandbox, out var error, out _);
            if (!string.IsNullOrEmpty(error)) throw new Exception(error);
        }
    }
}
