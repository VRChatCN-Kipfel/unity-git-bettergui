using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Unity.VersionControl.Git;

namespace KF.GitUI.Tests
{
    public static class UvcsHistorySmokeTest
    {
        public static void Run()
        {
            var parent = Path.GetDirectoryName(Environment.CurrentDirectory);
            var sandbox = Path.Combine(parent, "e2e-uvcs-history-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sandbox);
            try
            {
                VerifyImport(sandbox);
                UnityEngine.Debug.Log("[gitui-uvcs-history] ALL OK");
            }
            finally { FixtureUtil.DeleteDir(sandbox); }
        }

        private static void VerifyImport(string sandbox)
        {
            using var host = GitSession.Open(Environment.CurrentDirectory);
            var git = host.Platform.Environment.GitExecutablePath.ToString();
            using var source = RepoFixture.Create(Path.Combine(sandbox, "Fixture"), git);
            source.Require("config core.autocrlf false");
            source.Require("config core.hooksPath .git/hooks");
            source.WriteFile("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 2022.3.22f1\n");
            source.WriteFile(".gitignore", "/[Ll]ibrary/\n");
            var bytes = new byte[] { 0, 128, 255, 13, 10, 0 };
            Directory.CreateDirectory(Path.Combine(source.Dir, "Assets"));
            File.WriteAllBytes(Path.Combine(source.Dir, "Assets", "binary data.bytes"), bytes);
            source.Require("add -A");
            source.Require("commit -q -m Initial");
            source.Require("checkout -q -b work/art");
            if (!source.WriteAndCommit("Assets/Art.txt", "Art assets\n", "Art version")) throw new Exception(source.LastError);
            source.Require("tag -a release -m Release");
            source.Require("checkout -q main");
            if (!source.WriteAndCommit("Assets/Code.txt", "Code changes\n", "Code version")) throw new Exception(source.LastError);
            source.Require("merge -q --no-ff -m Merge work/art");
            source.Require("checkout -q -b no-project");
            source.Require("rm -q ProjectSettings/ProjectVersion.txt");
            source.Require("commit -q -m Remove-project-marker");
            source.Require("checkout -q main");

            var export = Path.Combine(sandbox, "项目 导出.fe.00");
            WriteExport(git, source.Dir, export);
            var inputDigest = HashFile(export);
            var target = Path.Combine(sandbox, "新工程");
            var identity = new GitUser("New Artist", "artist@example.invalid");
            var imported = UvcsHistoryImporter.Import(export, null, target, identity);
            if (imported.Branch != "main" || imported.CommitCount != 5)
                throw new Exception("Unexpected imported default branch or commit count.");
            using var session = GitSession.Open(target);
            var checkedOut = FixtureUtil.RunCliOut(git, "symbolic-ref --short HEAD", target)?.Trim();
            var headAndParents = FixtureUtil.RunCliOut(git, "rev-list --parents -1 HEAD", target)?.Trim().Split(' ');
            var artTip = FixtureUtil.RunCliOut(git, "rev-parse refs/heads/work/art", source.Dir)?.Trim();
            if (checkedOut != "main" || headAndParents?.Length != 3 || string.IsNullOrEmpty(artTip)
                || session.LoadConfiguredIdentity().Name != identity.Name
                || !session.LoadRefs().Any(reference => reference.DisplayName == "release" && reference.CommitId == artTip)
                || !File.ReadAllBytes(Path.Combine(target, "Assets", "binary data.bytes")).SequenceEqual(bytes))
                throw new Exception("The imported project lost the merge, identity, tag, or binary file.");
            var before = FixtureUtil.RunCliOut(git, "show-ref", source.Dir);
            if (before != FixtureUtil.RunCliOut(git, "show-ref", target))
                throw new Exception("Import did not retain the original ref targets and commit metadata.");

            var alternate = Path.Combine(sandbox, "Alternate");
            var selected = UvcsHistoryImporter.Import(export, "refs/heads/work/art", alternate, identity);
            if (selected.Branch != "work/art" || File.Exists(Path.Combine(alternate, "Assets", "Code.txt"))
                || !File.Exists(Path.Combine(alternate, "Assets", "Art.txt")))
                throw new Exception("The requested branch was not checked out.");

            ExpectFailure<IOException>(() => UvcsHistoryImporter.Import(export, null, target, identity));
            var missingBranch = Path.Combine(sandbox, "Missing branch");
            ExpectFailure<InvalidDataException>(() => UvcsHistoryImporter.Import(export, "missing", missingBranch, identity));
            var broken = Path.Combine(sandbox, "Broken.fe");
            File.WriteAllText(broken, "blob\nmark :1\ndata 40\npartial\n");
            var brokenTarget = Path.Combine(sandbox, "Broken target");
            ExpectFailure<InvalidDataException>(() => UvcsHistoryImporter.Import(broken, null, brokenTarget, identity));
            var noProjectTarget = Path.Combine(sandbox, "No project at branch root");
            ExpectFailure<InvalidDataException>(() => UvcsHistoryImporter.Import(export, "no-project", noProjectTarget, identity));
            var metadataOnly = Path.Combine(sandbox, "Metadata only.fe");
            File.WriteAllText(metadataOnly, "commit refs/heads/main\ncommitter Fixture <fixture@example.invalid> 1700000000 +0000\ndata 0\n\n"
                + "M 100644 inline ProjectSettings/ProjectVersion.txt\ndata 0\n\n");
            var metadataTarget = Path.Combine(sandbox, "Metadata-only target");
            var metadataError = ExpectFailure<InvalidDataException>(() => UvcsHistoryImporter.Import(metadataOnly, null, metadataTarget, identity));
            if (metadataError.Message != I18n.L(I18n.Keys.UvcsImportProjectVersionEmpty, "main"))
                throw new Exception("The metadata-only export did not produce the full export guidance.");
            if (Directory.Exists(missingBranch) || Directory.Exists(brokenTarget) || Directory.Exists(noProjectTarget) || Directory.Exists(metadataTarget)
                || Directory.EnumerateDirectories(sandbox, ".gitui-history-import-*").Any()
                || HashFile(export) != inputDigest || before != FixtureUtil.RunCliOut(git, "show-ref", source.Dir)
                || before != FixtureUtil.RunCliOut(git, "show-ref", target))
                throw new Exception("An import modified its source, replaced a destination or left a partial project.");
        }

        private static void WriteExport(string git, string cwd, string destination)
        {
            var info = new ProcessStartInfo(git, "fast-export --all")
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(info);
            var errors = process.StandardError.ReadToEndAsync();
            using (var stream = File.Create(destination)) process.StandardOutput.BaseStream.CopyTo(stream);
            process.WaitForExit();
            var error = errors.GetAwaiter().GetResult();
            if (process.ExitCode != 0) throw new Exception("Fixture fast-export failed: " + error);
        }

        private static string HashFile(string path)
        {
            using var file = File.OpenRead(path);
            using var hash = System.Security.Cryptography.SHA256.Create();
            return Convert.ToBase64String(hash.ComputeHash(file));
        }

        private static T ExpectFailure<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T error) { return error; }
            throw new Exception("Expected an import failure of type " + typeof(T).Name);
        }
    }
}
