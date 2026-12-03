using System;
using System.IO;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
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

        public static void RunRemoteAuthentication()
        {
            var binaries = Environment.GetEnvironmentVariable("GITUI_SVN_TEST_BIN");
            if (string.IsNullOrWhiteSpace(binaries))
                throw new InvalidOperationException("Set GITUI_SVN_TEST_BIN to a directory containing svn, svnadmin and svnserve.");
            var extension = Path.DirectorySeparatorChar == '\\' ? ".exe" : string.Empty;
            var svn = Path.Combine(binaries, "svn" + extension);
            var admin = Path.Combine(binaries, "svnadmin" + extension);
            var server = Path.Combine(binaries, "svnserve" + extension);
            var sandbox = Path.Combine(Path.GetDirectoryName(Environment.CurrentDirectory), "e2e-svn-auth-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sandbox);
            try
            {
                VerifyRemoteAuthentication(sandbox, svn, admin, server);
                UnityEngine.Debug.Log("[gitui-svn-auth] ALL OK");
            }
            finally { FixtureUtil.DeleteDir(sandbox); }
        }

        private static void VerifyRemoteAuthentication(string sandbox, string svn, string admin, string server)
        {
            var repository = Path.Combine(sandbox, "Repository");
            Require(sandbox, admin, "create", repository);
            var localUrl = new Uri(repository).AbsoluteUri.TrimEnd('/') + "/Game";
            var seed = Path.Combine(sandbox, "Seed");
            Directory.CreateDirectory(Path.Combine(seed, "Assets"));
            Directory.CreateDirectory(Path.Combine(seed, "ProjectSettings"));
            File.WriteAllText(Path.Combine(seed, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.22f1\n");
            File.WriteAllText(Path.Combine(seed, "Assets", "Scene.txt"), "Remote source\n");
            RequireSvn(sandbox, svn, "import", "--username", "FixtureAuthor", "-m", "Publish project", seed, localUrl);
            RequireSvn(sandbox, svn, "mkdir", "--username", "FixtureAuthor", "-m", "Add art folder", localUrl + "/Assets/Art");

            const string user = "FixtureReader";
            var password = "合成密码 " + Guid.NewGuid().ToString("N");
            var conf = Path.Combine(repository, "conf");
            File.WriteAllText(Path.Combine(conf, "svnserve.conf"), "[general]\nanon-access = none\nauth-access = read\npassword-db = passwd\nrealm = "
                + Guid.NewGuid().ToString("N") + "\n");
            File.WriteAllText(Path.Combine(conf, "passwd"), "[users]\n" + user + " = " + password + "\n");
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var windows = Path.DirectorySeparatorChar == '\\';
            var command = "--daemon --foreground --listen-host 127.0.0.1 --listen-port " + port + " --root "
                + GitCommandLine.QuoteArgument(repository, windows);
            using var process = Process.Start(new ProcessStartInfo(server, command) { UseShellExecute = false, CreateNoWindow = true });
            try
            {
                WaitForServer(process, port);
                var url = "svn://127.0.0.1:" + port + "/Game";
                ExpectAuthenticationFailure(() => SvnHistoryImporter.Inspect(url, svn), password);
                var wrong = new SvnHistoryImporter.Credentials(user, "incorrect fixture password");
                ExpectAuthenticationFailure(() => SvnHistoryImporter.Inspect(url, svn, wrong), wrongPassword: "incorrect fixture password");
                var credentials = new SvnHistoryImporter.Credentials(user, password);
                var preview = SvnHistoryImporter.Inspect(url, svn, credentials);
                if (preview.ProjectUrl != url || preview.PegRevision != 2 || preview.Revisions.Count != 2)
                    throw new Exception("Authenticated SVN history did not match the remote project.");
                ExpectAuthenticationFailure(() => SvnHistoryImporter.Inspect(url, svn), password);

                var destination = Path.Combine(sandbox, "Remote project");
                var identity = new GitUser("Migration Fixture", "reader@example.invalid");
                ExpectAuthenticationFailure(() => SvnHistoryImporter.Import(preview, destination, identity, credentials: wrong),
                    wrongPassword: "incorrect fixture password");
                if (Directory.Exists(destination) || Directory.EnumerateDirectories(sandbox, ".gitui-history-import-*").Any())
                    throw new Exception("A remote authentication failure left a partial project.");
                SvnHistoryImporter.Import(preview, destination, identity, credentials: credentials);
                using var git = GitSession.Open(destination);
                if (git.LoadHistory(4).Count != 2 || File.ReadAllText(Path.Combine(destination, "Assets", "Scene.txt")) != "Remote source\n")
                    throw new Exception("The authenticated export did not create the expected Git project.");
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                process.WaitForExit();
            }
        }

        private static void WaitForServer(Process process, int port)
        {
            var timer = Stopwatch.StartNew();
            while (!process.HasExited && timer.Elapsed < TimeSpan.FromSeconds(5))
            {
                using var client = new TcpClient(AddressFamily.InterNetwork);
                try { client.Connect(IPAddress.Loopback, port); return; }
                catch (SocketException) { Thread.Sleep(40); }
            }
            throw new InvalidOperationException("The isolated SVN server could not start.");
        }

        private static void ExpectAuthenticationFailure(Action action, string wrongPassword)
        {
            try { action(); }
            catch (InvalidOperationException ex)
            {
                if (ex.Message != I18n.L(I18n.Keys.SvnImportAuthFailed) || ex.Message.Contains(wrongPassword))
                    throw new Exception("The SVN authentication failure was not explained safely.");
                return;
            }
            throw new Exception("An authenticated SVN operation unexpectedly succeeded without valid credentials.");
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
