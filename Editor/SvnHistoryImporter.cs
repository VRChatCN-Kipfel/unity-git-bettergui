using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI
{
    /// <summary>读取一个 SVN 工程路径的修订历史并迁入新 Git 工程。</summary>
    public static class SvnHistoryImporter
    {
        public sealed class Revision
        {
            public long Number { get; }
            public string Author { get; }
            public DateTimeOffset? Date { get; }
            public string Message { get; }

            internal Revision(long number, string author, DateTimeOffset? date, string message)
            {
                Number = number;
                Author = author;
                Date = date;
                Message = message;
            }
        }

        public sealed class Preview
        {
            internal string Client { get; }
            internal string WorkingCopy { get; }
            internal string RepositoryRoot { get; }
            public string ProjectUrl { get; }
            public long PegRevision { get; }
            public Guid RepositoryId { get; }
            public IReadOnlyList<Revision> Revisions { get; }
            internal DateTimeOffset InspectedAt { get; }

            internal Preview(string client, string workingCopy, string repositoryRoot, string projectUrl,
                long pegRevision, Guid repositoryId, Revision[] revisions)
            {
                Client = client;
                WorkingCopy = workingCopy;
                RepositoryRoot = repositoryRoot;
                ProjectUrl = projectUrl;
                PegRevision = pegRevision;
                RepositoryId = repositoryId;
                Revisions = Array.AsReadOnly(revisions);
                InspectedAt = DateTimeOffset.UtcNow;
            }

            internal string PegTarget => ProjectUrl + "@" + PegRevision.ToString(CultureInfo.InvariantCulture);
        }

        public static Preview Inspect(string source, string svnExecutable = "svn")
        {
            var input = SourceArgument(source);
            var info = ParseXml(Run(svnExecutable, "info", "--xml", "-r", "HEAD", "--", input));
            var entry = info.Root?.Element("entry");
            if ((string)entry?.Attribute("kind") != "dir")
                throw new InvalidDataException("Choose a versioned SVN project directory.");
            var url = (string)entry.Element("url");
            var peg = ReadRevisionNumber((string)entry.Attribute("revision"));
            if (string.IsNullOrWhiteSpace(url) || !Guid.TryParse((string)entry.Element("repository")?.Element("uuid"), out var repositoryId))
                throw new InvalidDataException("SVN did not report a project URL and repository ID.");

            var pegText = peg.ToString(CultureInfo.InvariantCulture);
            var log = ParseXml(Run(svnExecutable, "log", "--xml", "-r", "1:" + pegText, "--", url + "@" + pegText));
            var revisions = log.Root?.Elements("logentry").Select(ReadLogEntry).OrderBy(revision => revision.Number).ToArray();
            if (revisions == null || revisions.Length == 0)
                throw new InvalidDataException("The selected SVN project path has no readable history.");
            var workingCopy = Directory.Exists(source.Trim()) ? Path.GetFullPath(source.Trim()) : null;
            var repositoryRoot = (string)entry.Element("repository")?.Element("root");
            return new Preview(svnExecutable, workingCopy, repositoryRoot, url, peg, repositoryId, revisions);
        }

        public static void Import(Preview source, string destination, GitUser identity,
            SynchronizationContext uiContext = null, IProgress<int> completedVersions = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            var target = new DirectoryInfo(destination);
            if (source.WorkingCopy != null && Directory.Exists(source.WorkingCopy))
                SnapshotHistoryImporter.RequireDestinationOutsideSource(target, source.WorkingCopy);
            if (Uri.TryCreate(source.RepositoryRoot, UriKind.Absolute, out var repository) && repository.IsFile
                && Directory.Exists(repository.LocalPath))
                SnapshotHistoryImporter.RequireDestinationOutsideSource(target, repository.LocalPath);
            SnapshotHistoryImporter.ImportVersions(target, source.Revisions.Count, identity, (index, worktree, exportPath) =>
            {
                var revision = source.Revisions[index];
                var number = revision.Number.ToString(CultureInfo.InvariantCulture);
                Run(source.Client, "export", "--quiet", "--ignore-externals", "--ignore-keywords", "-r", number,
                    "--", source.PegTarget, exportPath);
                if (index == source.Revisions.Count - 1 && !SnapshotHistoryImporter.IsUnityProjectDirectory(exportPath))
                    throw new InvalidDataException("The latest selected SVN revision is not a Unity project root.");
                SnapshotHistoryImporter.CopyProjectFiles(exportPath, worktree);
                return ToImportedVersion(source, revision, number);
            }, uiContext, completedVersions);
        }

        private static SnapshotHistoryImporter.ImportedVersion ToImportedVersion(Preview source, Revision revision, string number)
        {
            var message = revision.Message.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
            var newline = message.IndexOf('\n');
            var subject = newline < 0 ? message : message.Substring(0, newline);
            var body = newline < 0 ? string.Empty : message.Substring(newline + 1).TrimStart('\n');
            if (string.IsNullOrWhiteSpace(subject)) subject = "Import SVN r" + number;

            var provenance = "SVN-Revision: " + number + "\nSVN-Repository: " + source.RepositoryId.ToString("D");
            var author = MapAuthor(revision.Author);
            if (!author.HasValue) provenance += "\nSVN-Author: (not recorded)";
            else if (author.Value.Name != revision.Author)
                provenance += "\nSVN-Author: " + revision.Author.Replace('\n', ' ').Replace('\r', ' ');
            if (!revision.Date.HasValue) provenance += "\nSVN-Date: (not recorded)";
            body = body.Length == 0 ? provenance : body + "\n\n" + provenance;
            return new SnapshotHistoryImporter.ImportedVersion(subject, revision.Date ?? source.InspectedAt, body, author);
        }

        private static GitUser? MapAuthor(string original)
        {
            if (string.IsNullOrWhiteSpace(original)) return null;
            var name = new string(original.Where(character => character != '<' && character != '>' && !char.IsControl(character))
                .ToArray()).Trim().Trim('"', '\\', '\'', '.', ',', ':', ';').Trim();
            if (name.Length == 0) name = "SVN author";
            using var hash = SHA256.Create();
            var key = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(original)), 0, 12).Replace("-", "").ToLowerInvariant();
            return new GitUser(name, key + "@svn-import.invalid");
        }

        private static Revision ReadLogEntry(XElement entry)
        {
            var number = ReadRevisionNumber((string)entry.Attribute("revision"));
            var author = (string)entry.Element("author");
            var dateText = (string)entry.Element("date");
            DateTimeOffset? date = null;
            if (!string.IsNullOrEmpty(dateText))
            {
                if (!DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
                    throw new InvalidDataException("SVN reported an invalid revision date.");
                date = parsed;
            }
            return new Revision(number, author, date, (string)entry.Element("msg") ?? string.Empty);
        }

        private static long ReadRevisionNumber(string text)
        {
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) || revision < 1)
                throw new InvalidDataException("SVN did not report a valid revision number.");
            return revision;
        }

        private static string SourceArgument(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) throw new ArgumentException("Choose an SVN working copy or URL.", nameof(source));
            var value = source.Trim();
            if (Directory.Exists(value)) return Path.GetFullPath(value) + "@";
            if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
                || !(url.Scheme == Uri.UriSchemeFile || url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps
                    || url.Scheme == "svn" || url.Scheme == "svn+ssh"))
                throw new ArgumentException("Choose an SVN working copy or a supported repository URL.", nameof(source));
            if (!string.IsNullOrEmpty(url.UserInfo) && (url.Scheme != "svn+ssh" || url.UserInfo.Contains(":")))
                throw new ArgumentException("Use the SVN client's configured authentication.", nameof(source));
            return url.AbsoluteUri + "@";
        }

        private static XDocument ParseXml(string text)
        {
            using var input = new StringReader(text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }

        private static string Run(string executable, params string[] arguments)
        {
            var windows = Path.DirectorySeparatorChar == '\\';
            var args = string.Join(" ", arguments.Take(1).Concat(new[] { "--non-interactive", "--no-auth-cache" })
                .Concat(arguments.Skip(1)).Select(argument => GitCommandLine.QuoteArgument(argument, windows)));
            var info = new ProcessStartInfo(executable, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            Process process;
            try { process = Process.Start(info); }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new InvalidOperationException("Could not start the SVN command-line client.", ex);
            }
            using (process)
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                var text = output.GetAwaiter().GetResult();
                var error = errors.GetAwaiter().GetResult().Trim();
                if (process.ExitCode != 0)
                    throw new InvalidOperationException("SVN " + arguments[0] + " failed" + (error.Length == 0 ? "." : "\n" + error));
                return text;
            }
        }
    }
}
