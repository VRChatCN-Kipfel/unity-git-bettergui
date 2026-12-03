using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Unity.VersionControl.Git;

namespace KF.GitUI
{
    /// <summary>将旧工程快照按指定顺序导入一个新仓库。</summary>
    public static class SnapshotHistoryImporter
    {
        private const string ProjectMarker = "ProjectSettings/ProjectVersion.txt";
        private const string ScratchPrefix = ".gitui-history-import-";
        private static readonly char[] InvalidNameCharacters = "<>:\"|?*\\".ToCharArray();
        private static readonly HashSet<string> GeneratedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Library", "Temp", "Obj", "Logs", "UserSettings", "MemoryCaptures", "Recordings",
        };

        public sealed class Preview
        {
            public string SourcePath { get; }
            public bool IsZip { get; }
            public string ProjectRootInZip { get; }
            public int Files { get; }
            public DateTimeOffset SourceDate { get; }

            internal Preview(string sourcePath, bool isZip, string projectRootInZip, int files, DateTimeOffset sourceDate)
            {
                SourcePath = sourcePath;
                IsZip = isZip;
                ProjectRootInZip = projectRootInZip;
                Files = files;
                SourceDate = sourceDate;
            }
        }

        public static Preview Inspect(string sourcePath)
        {
            return ReadSnapshot(Path.GetFullPath(sourcePath), null);
        }

        public static void Import(IReadOnlyList<string> oldestFirst, string destination, GitUser identity,
            SynchronizationContext uiContext = null, IProgress<int> completedVersions = null)
        {
            if (oldestFirst == null || oldestFirst.Count == 0)
                throw new ArgumentException("Choose at least one snapshot.", nameof(oldestFirst));
            if (!GitSession.IsValidCommitIdentity(identity))
                throw new ArgumentException("A valid Git identity is required.", nameof(identity));

            var target = new DirectoryInfo(destination);
            if (target.Exists || File.Exists(target.FullName)) throw new IOException("The destination already exists.");
            if (target.Parent == null || !target.Parent.Exists) throw new DirectoryNotFoundException("Choose an existing parent folder.");
            var sources = oldestFirst.Select(Path.GetFullPath).ToArray();
            foreach (var source in sources.Where(Directory.Exists))
                RequireDestinationOutsideSource(target, source);

            ImportVersions(target, sources.Length, identity, (index, worktree, _) =>
            {
                var source = sources[index];
                var preview = ReadSnapshot(source, worktree);
                var name = preview.IsZip ? Path.GetFileNameWithoutExtension(source) : new DirectoryInfo(source).Name;
                return new ImportedVersion("Import " + name.Replace('\r', ' ').Replace('\n', ' '), preview.SourceDate);
            }, uiContext, completedVersions);
        }

        internal readonly struct ImportedVersion
        {
            internal readonly string Subject;
            internal readonly DateTimeOffset Date;
            internal readonly string Body;
            internal readonly GitUser? Author;

            internal ImportedVersion(string subject, DateTimeOffset date, string body = null, GitUser? author = null)
            {
                Subject = subject;
                Date = date;
                Body = body;
                Author = author;
            }
        }

        internal static void ImportVersions(DirectoryInfo target, int count, GitUser identity,
            Func<int, string, string, ImportedVersion> materialize, SynchronizationContext uiContext,
            IProgress<int> completedVersions)
        {
            if (count <= 0) throw new ArgumentException("Choose a history that contains at least one version.", nameof(count));
            PublishNewProject(target, identity, uiContext, (session, worktree, source) =>
            {
                for (var index = 0; index < count; index++)
                {
                    ClearProjectFiles(worktree);
                    if (Directory.Exists(source)) DeleteDirectory(source);
                    var version = materialize(index, worktree, source);
                    Directory.CreateDirectory(Path.Combine(worktree, "Assets"));
                    GitSession.EnsureUnityIgnoreFile(worktree);
                    session.SaveImportedSnapshot(version.Subject, version.Date, version.Body, version.Author);
                    completedVersions?.Report(index + 1);
                }
                return count;
            });
        }

        internal static T PublishNewProject<T>(DirectoryInfo target, GitUser identity, SynchronizationContext uiContext,
            Func<GitSession, string, string, T> prepare)
        {
            if (target.Exists || File.Exists(target.FullName)) throw new IOException("The destination already exists.");
            if (target.Parent == null || !target.Parent.Exists) throw new DirectoryNotFoundException("Choose an existing parent folder.");
            if (!GitSession.IsValidCommitIdentity(identity))
                throw new ArgumentException("A valid Git identity is required.", nameof(identity));

            var scratch = Path.Combine(target.Parent.FullName, ScratchPrefix + Guid.NewGuid().ToString("N"));
            var worktree = Path.Combine(scratch, "Project");
            var source = Path.Combine(scratch, "Source");
            try
            {
                Directory.CreateDirectory(worktree);
                T result;
                using (var session = GitSession.CreateSnapshotRepository(worktree, uiContext))
                {
                    session.SaveCommitIdentity(identity);
                    result = prepare(session, worktree, source);
                }
                if (Directory.Exists(source)) DeleteDirectory(source);
                Directory.Move(worktree, target.FullName);
                return result;
            }
            finally
            {
                if (Directory.Exists(scratch)) DeleteDirectory(scratch);
            }
        }

        internal static bool IsUnityProjectDirectory(string path)
        {
            return File.Exists(Path.Combine(path, "ProjectSettings", "ProjectVersion.txt"))
                && Directory.Exists(Path.Combine(path, "Assets"));
        }

        internal static void CopyProjectFiles(string source, string destination)
        {
            RejectLink(File.GetAttributes(source));
            ReadProjectDirectory(source, destination, string.Empty);
        }

        private static Preview ReadSnapshot(string source, string destination)
        {
            if (Directory.Exists(source))
            {
                if (!IsUnityProjectDirectory(source))
                    throw new InvalidDataException("The selected folder is not a Unity project root.");
                RejectLink(File.GetAttributes(source));
                var files = ReadProjectDirectory(source, destination, string.Empty);
                return new Preview(source, false, null, files, Directory.GetLastWriteTimeUtc(source));
            }

            if (!File.Exists(source) || !string.Equals(Path.GetExtension(source), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a ZIP file or a Unity project folder.");
            using var stream = File.OpenRead(source);
            using var archive = new ZipArchive(stream);
            var entries = archive.Entries
                .Where(entry => !entry.FullName.EndsWith("/", StringComparison.Ordinal)
                    && !entry.FullName.EndsWith("\\", StringComparison.Ordinal))
                .Select(entry => (Path: NormalizeZipPath(entry.FullName), Entry: entry)).ToList();
            var root = FindZipProjectRoot(entries.Select(entry => entry.Path));
            var filesInZip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (entryPath, entry) in entries)
            {
                if (!entryPath.StartsWith(root, StringComparison.Ordinal)) continue;
                var relative = entryPath.Substring(root.Length);
                if (ExcludeSnapshotPath(relative)) continue;
                ValidateArchivePath(relative);
                if (!filesInZip.Add(relative)) throw new InvalidDataException("The ZIP contains duplicate file paths.");
                if (((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new InvalidDataException("Symbolic links cannot be imported from ZIP files.");
                RejectLink((FileAttributes)(entry.ExternalAttributes & 0xFFFF));
                if (destination == null) continue;
                var output = PrepareFile(destination, relative);
                using (var input = entry.Open())
                using (var file = File.Open(output, FileMode.CreateNew, FileAccess.Write))
                {
                    input.CopyTo(file);
                    if (file.Length != entry.Length) throw new InvalidDataException("A ZIP entry length did not match its contents.");
                }
                File.SetLastWriteTimeUtc(output, entry.LastWriteTime.UtcDateTime);
            }
            return new Preview(source, true, root.TrimEnd('/'), filesInZip.Count, File.GetLastWriteTimeUtc(source));
        }

        private static int ReadProjectDirectory(string source, string destination, string relativeDirectory)
        {
            var count = 0;
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
            {
                var name = Path.GetFileName(entry);
                var relative = relativeDirectory.Length == 0 ? name : relativeDirectory + "/" + name;
                if (ExcludeSnapshotPath(relative)) continue;
                ValidateArchivePath(relative);
                var attributes = File.GetAttributes(entry);
                RejectLink(attributes);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    count += ReadProjectDirectory(entry, destination, relative);
                    continue;
                }
                if (destination != null)
                {
                    var output = PrepareFile(destination, relative);
                    File.Copy(entry, output);
                    MakeWritable(output);
                }
                count++;
            }
            return count;
        }

        private static string FindZipProjectRoot(IEnumerable<string> paths)
        {
            var roots = paths.Where(path => path == ProjectMarker || path.EndsWith("/" + ProjectMarker, StringComparison.Ordinal))
                .Select(path => path.Substring(0, path.Length - ProjectMarker.Length))
                .Where(root => !ExcludeSnapshotPath(root.TrimEnd('/')))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(root => root.Count(character => character == '/')).ToList();
            if (roots.Count == 0) throw new InvalidDataException("The ZIP does not contain Unity project settings.");
            if (roots.Count > 1 && roots[0].Count(character => character == '/') == roots[1].Count(character => character == '/'))
                throw new InvalidDataException("Choose a ZIP containing only one Unity project.");
            return roots[0];
        }

        private static bool ExcludeSnapshotPath(string path)
        {
            var segments = path.Split('/');
            if (GeneratedDirectories.Contains(segments[0]) || segments[0] == "__MACOSX") return true;
            foreach (var segment in segments)
            {
                if (string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, ".svn", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, ".plastic", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, ".DS_Store", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(segment, "Thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
                // NTFS may resolve this spelling to the repository's .git directory.
                if (segment.StartsWith("git~", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The snapshot contains a Windows Git directory alias.");
            }
            return false;
        }

        private static string NormalizeZipPath(string path)
        {
            var normalized = path.Replace('\\', '/').TrimEnd('/');
            ValidateArchivePath(normalized);
            return normalized;
        }

        private static void ValidateArchivePath(string path)
        {
            foreach (var part in path.Split('/'))
            {
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)
                    || part.IndexOfAny(InvalidNameCharacters) >= 0 || part.Any(char.IsControl))
                    throw new InvalidDataException("The snapshot contains a path that cannot be imported safely.");
                var deviceName = part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if (deviceName == "CON" || deviceName == "PRN" || deviceName == "AUX" || deviceName == "NUL"
                    || (deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.Ordinal)
                    || deviceName.StartsWith("LPT", StringComparison.Ordinal)) && char.IsDigit(deviceName[3])))
                    throw new InvalidDataException("The snapshot contains a reserved device name.");
            }
        }

        private static void RejectLink(FileAttributes attributes)
        {
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Symbolic links and Windows junctions cannot be imported as snapshot files.");
        }

        private static void RejectLinkedParents(DirectoryInfo directory)
        {
            for (var parent = directory; parent != null; parent = parent.Parent)
                RejectLink(parent.Attributes);
        }

        private static string PrepareFile(string destination, string relative)
        {
            var output = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            return output;
        }

        internal static void RequireDestinationOutsideSource(DirectoryInfo target, string source)
        {
            RejectLinkedParents(target.Parent);
            RejectLinkedParents(new DirectoryInfo(source));
            if (IsInside(target.FullName, source))
                throw new IOException("Choose a destination outside the source projects.");
        }

        private static bool IsInside(string path, string directory)
        {
            var prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return path.StartsWith(prefix, comparison);
        }

        private static void ClearProjectFiles(string root)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(root))
            {
                if (Path.GetFileName(path) == ".git") continue;
                DeleteEntry(path);
            }
        }

        private static void DeleteDirectory(string path)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                DeleteEntry(entry);
            Directory.Delete(path);
        }

        private static void DeleteEntry(string path)
        {
            var attributes = File.GetAttributes(path);
            var linked = (attributes & FileAttributes.ReparsePoint) != 0;
            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (linked) Directory.Delete(path);
                else DeleteDirectory(path);
                return;
            }
            if (!linked) MakeWritable(path);
            File.Delete(path);
        }

        private static void MakeWritable(string path)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }
}
