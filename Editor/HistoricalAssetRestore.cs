using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace KF.GitUI
{
    internal sealed class HistoricalAssetRestore : IDisposable
    {
        private readonly string assetsRoot;
        private readonly string original;
        private readonly string stagedAsset;
        private readonly string stagedMeta;
        private byte[] metaDigest;

        internal string AssetPath { get; }
        internal string FullPath => original;
        internal string AssetGuid { get; private set; }

        private HistoricalAssetRestore(string root, string path, string assetPath)
        {
            assetsRoot = root;
            original = path;
            AssetPath = assetPath;
            var prefix = Path.Combine(Path.GetDirectoryName(path), ".gitui-restore-" + Guid.NewGuid().ToString("N"));
            stagedAsset = prefix + ".asset.tmp";
            stagedMeta = prefix + ".meta.tmp";
        }

        internal static bool CanOffer(GitSession session, string repositoryPath)
        {
            return TryFindAsset(session, repositoryPath, out _, out var full)
                && !File.Exists(full) && !Directory.Exists(full);
        }

        internal static HistoricalAssetRestore Prepare(GitSession session, string revision, string repositoryPath)
        {
            if (!TryFindAsset(session, repositoryPath, out var root, out var full))
                throw new InvalidOperationException(I18n.L(I18n.Keys.HistoryRestoreOutsideAssets));
            var projectRelative = Path.GetRelativePath(session.ProjectPath, full).Replace(Path.DirectorySeparatorChar, '/');
            var restore = new HistoricalAssetRestore(root, full, projectRelative);
            restore.CheckDestination();
            session.RequireHistoricalAssetPair(revision, repositoryPath);
            try
            {
                session.SaveHistoricalFileCopy(revision, repositoryPath, restore.stagedAsset);
                session.SaveHistoricalFileCopy(revision, repositoryPath + ".meta", restore.stagedMeta);
                if (IsLfsPointer(restore.stagedAsset))
                    throw new InvalidOperationException(I18n.L(I18n.Keys.HistoryRestoreLfs));
                var guidLine = File.ReadLines(restore.stagedMeta).FirstOrDefault(line => line.StartsWith("guid:", StringComparison.Ordinal));
                if (guidLine == null || !Guid.TryParseExact(guidLine.Substring(5).Trim(), "N", out var guid) || guid == Guid.Empty)
                    throw new InvalidOperationException(I18n.L(I18n.Keys.HistoryRestoreMissingMeta));
                restore.AssetGuid = guid.ToString("N");
                restore.metaDigest = HashFile(restore.stagedMeta);
                return restore;
            }
            catch
            {
                restore.Dispose();
                throw;
            }
        }

        internal void Publish()
        {
            CheckDestination();
            var metaPath = original + ".meta";
            var meta = ReadAttributes(metaPath);
            var createdMeta = !meta.HasValue;
            if (createdMeta) File.Move(stagedMeta, metaPath);
            else if ((meta.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                || !HashFile(metaPath).SequenceEqual(metaDigest))
                throw new IOException(I18n.L(I18n.Keys.HistoryRestoreMetaConflict));

            try { File.Move(stagedAsset, original); }
            catch
            {
                if (createdMeta && File.Exists(metaPath) && HashFile(metaPath).SequenceEqual(metaDigest)) File.Delete(metaPath);
                throw;
            }
        }

        private void CheckDestination()
        {
            for (var directory = Path.GetDirectoryName(original); ; directory = Path.GetDirectoryName(directory))
            {
                var attributes = ReadAttributes(directory);
                if (!attributes.HasValue || (attributes.Value & FileAttributes.Directory) == 0
                    || (attributes.Value & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(I18n.L(I18n.Keys.HistoryRestoreFolderUnavailable));
                if (directory.Length == assetsRoot.Length) break;
            }
            if (ReadAttributes(original).HasValue)
                throw new IOException(I18n.L(I18n.Keys.HistoryRestoreExistingAsset));
        }

        private static bool TryFindAsset(GitSession session, string repositoryPath, out string root, out string full)
        {
            root = full = null;
            if (session == null || string.IsNullOrEmpty(repositoryPath) || Path.IsPathRooted(repositoryPath)
                || repositoryPath.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) return false;
            var invalid = Path.GetInvalidFileNameChars();
            if (repositoryPath.Split('/').Any(segment => segment.Length == 0 || segment == "." || segment == ".."
                || segment.IndexOfAny(invalid) >= 0)) return false;
            var rootPath = Path.GetFullPath(Path.Combine(session.ProjectPath, "Assets"));
            var candidate = Path.GetFullPath(Path.Combine(session.Environment.RepositoryPath.ToString(), repositoryPath));
            var comparison = session.Environment.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!candidate.StartsWith(rootPath + Path.DirectorySeparatorChar, comparison)) return false;
            root = rootPath;
            full = candidate;
            return true;
        }

        private static FileAttributes? ReadAttributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static byte[] HashFile(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            return sha.ComputeHash(stream);
        }

        private static bool IsLfsPointer(string path)
        {
            var bytes = new byte[256];
            using var stream = File.OpenRead(path);
            var prefix = Encoding.UTF8.GetString(bytes, 0, stream.Read(bytes, 0, bytes.Length));
            return prefix.StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal)
                && prefix.Contains("\noid sha256:");
        }

        public void Dispose()
        {
            File.Delete(stagedAsset);
            File.Delete(stagedMeta);
        }
    }
}
