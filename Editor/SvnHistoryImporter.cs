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
        public sealed class Credentials
        {
            internal string Username { get; }
            internal string Password { get; }

            public Credentials(string username, string password)
            {
                if (string.IsNullOrWhiteSpace(username) || username.Any(char.IsControl))
                    throw new ArgumentException("Enter an SVN username.", nameof(username));
                if (string.IsNullOrEmpty(password) || password.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                    throw new ArgumentException("Enter an SVN password that fits on one line.", nameof(password));
                Username = username.Trim();
                Password = password;
            }
        }

        internal sealed class AuthenticationException : InvalidOperationException
        {
            internal AuthenticationException() : base(I18n.L(I18n.Keys.SvnImportAuthFailed)) { }
        }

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

        public static Preview Inspect(string source, string svnExecutable = "svn", Credentials credentials = null)
        {
            var input = SourceArgument(source);
            var workingCopy = Directory.Exists(source.Trim()) ? Path.GetFullPath(source.Trim()) : null;
            Uri credentialOrigin = null;
            if (credentials != null)
            {
                var remote = workingCopy == null ? source.Trim()
                    : Run(svnExecutable, null, "info", "--show-item", "url", "--", input).Trim();
                credentialOrigin = RequirePasswordUrl(remote);
                input = SourceArgument(remote);
            }
            var info = ParseXml(Run(svnExecutable, credentials, "info", "--xml", "-r", "HEAD", "--", input));
            var entry = info.Root?.Element("entry");
            if ((string)entry?.Attribute("kind") != "dir")
                throw new InvalidDataException("Choose a versioned SVN project directory.");
            var url = (string)entry.Element("url");
            var peg = ReadRevisionNumber((string)entry.Attribute("revision"));
            if (string.IsNullOrWhiteSpace(url) || !Guid.TryParse((string)entry.Element("repository")?.Element("uuid"), out var repositoryId))
                throw new InvalidDataException("SVN did not report a project URL and repository ID.");

            var pegText = peg.ToString(CultureInfo.InvariantCulture);
            if (credentialOrigin != null)
            {
                var canonical = RequirePasswordUrl(url);
                if (canonical.Scheme != credentialOrigin.Scheme || canonical.Host != credentialOrigin.Host
                    || canonical.Port != credentialOrigin.Port)
                    throw new InvalidOperationException(I18n.L(I18n.Keys.SvnImportAuthRedirect));
            }
            var log = ParseXml(Run(svnExecutable, credentials, "log", "--xml", "-r", "1:" + pegText, "--", url + "@" + pegText));
            var revisions = log.Root?.Elements("logentry").Select(ReadLogEntry).OrderBy(revision => revision.Number).ToArray();
            if (revisions == null || revisions.Length == 0)
                throw new InvalidDataException("The selected SVN project path has no readable history.");
            var repositoryRoot = (string)entry.Element("repository")?.Element("root");
            return new Preview(svnExecutable, workingCopy, repositoryRoot, url, peg, repositoryId, revisions);
        }

        public static void Import(Preview source, string destination, GitUser identity,
            SynchronizationContext uiContext = null, IProgress<int> completedVersions = null, Credentials credentials = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (credentials != null) RequirePasswordUrl(source.ProjectUrl);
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
                Run(source.Client, credentials, "export", "--quiet", "--ignore-externals", "--ignore-keywords", "-r", number,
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

        internal static bool IsSshSource(string source) => source?.TrimStart().StartsWith("svn+ssh://", StringComparison.OrdinalIgnoreCase) == true;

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

        private static Uri RequirePasswordUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != "svn"))
                throw new ArgumentException(I18n.L(I18n.Keys.SvnImportAuthScheme));
            return uri;
        }

        private static string Run(string executable, Credentials credentials, params string[] arguments)
        {
            var windows = Path.DirectorySeparatorChar == '\\';
            var options = new List<string> { arguments[0], "--non-interactive", "--no-auth-cache" };
            if (credentials != null)
                options.AddRange(new[] { "--username", credentials.Username, "--password-from-stdin" });
            options.AddRange(arguments.Skip(1));
            var args = string.Join(" ", options.Select(argument => GitCommandLine.QuoteArgument(argument, windows)));
            var info = new ProcessStartInfo(executable, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = credentials != null,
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
                IOException inputError = null;
                if (credentials != null)
                {
                    // SVN accepts EOF as the delimiter. Windows builds expect CRLF when given a line ending.
                    var bytes = Encoding.UTF8.GetBytes(credentials.Password);
                    try
                    {
                        using var input = process.StandardInput.BaseStream;
                        input.Write(bytes, 0, bytes.Length);
                    }
                    catch (IOException ex) { inputError = ex; }
                    finally { Array.Clear(bytes, 0, bytes.Length); }
                }
                process.WaitForExit();
                var text = output.GetAwaiter().GetResult();
                var error = errors.GetAwaiter().GetResult().Trim();
                if (process.ExitCode != 0)
                {
                    var safeError = credentials == null ? error : error.Replace(credentials.Password, "••••");
                    if (error.StartsWith("svn: E230001:", StringComparison.Ordinal) || error.Contains("\nsvn: E230001:"))
                        throw new InvalidOperationException(I18n.L(I18n.Keys.SvnImportCertificateFailed) + "\n" + safeError);
                    if (error.StartsWith("svn: E175013:", StringComparison.Ordinal) || error.Contains("\nsvn: E175013:"))
                        throw new InvalidOperationException(I18n.L(I18n.Keys.SvnImportAccessDenied) + "\n" + safeError);
                    if (error.Contains("E210002:") && arguments.Any(IsSshSource))
                        throw new InvalidOperationException(I18n.L(I18n.Keys.SvnImportSshFailed) + "\n" + safeError);
                    if (error.Contains("E170001:") || error.Contains("E215004:")) throw new AuthenticationException();
                    if (credentials != null && error.Contains("password-from-stdin") && error.Contains("invalid option"))
                        throw new InvalidOperationException(I18n.L(I18n.Keys.SvnImportAuthClient));
                    throw new InvalidOperationException("SVN " + arguments[0] + " failed" + (safeError.Length == 0 ? "." : "\n" + safeError));
                }
                if (inputError != null) throw new IOException("Could not pass the password to SVN.", inputError);
                return text;
            }
        }
    }
}
