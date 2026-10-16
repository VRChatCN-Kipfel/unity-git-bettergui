using System.Collections.Generic;
using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.GitExt
{
    /// <summary>
    /// git lfs track &lt;pattern&gt;（自研，非子树内容）：加一条跟踪模式（写 .gitattributes）。
    /// 上游零 LFS 实现（rebased 实证：git4idea 搜 Lfs/LFS 0 命中）。
    ///
    /// 为何不用批8 的 LfsAttributesWriter.AppendPatterns 直接写文件：那绕过了
    /// git-lfs 自身的格式与去重逻辑；lfs track 是 git 侧的正道（且能处理
    /// "该模式已存在"的回执）。二者并存是有意的——模板批量下发走文件层（快、
    /// 可离线合并），单条 track 走 git 层。
    /// </summary>
    public sealed class GitLfsTrackTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitLfsTrackTask(IPlatform platform, string pattern,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git lfs track";
            arguments = "lfs track " + Quote(pattern);
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Tracking pattern in LFS...";

        internal static string Quote(string s) => "\"" + (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>git lfs untrack &lt;pattern&gt;（自研）：移除一条跟踪模式。</summary>
    public sealed class GitLfsUntrackTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitLfsUntrackTask(IPlatform platform, string pattern,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git lfs untrack";
            arguments = "lfs untrack " + Quote(pattern);
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Untracking pattern in LFS...";

        internal static string Quote(string s) => "\"" + (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>
    /// 一条被 LFS 跟踪的文件（<c>git lfs ls-files</c> 的一行）。
    /// 形态：<c>&lt;sha&gt; * &lt;path&gt;</c>（* = 完整检出；- = 指针文件未替换）。
    /// </summary>
    public sealed class LfsFileEntry
    {
        /// <summary>LFS 对象的 oid（sha256 前 64 位）。</summary>
        public string Oid = string.Empty;

        /// <summary>仓内相对路径。</summary>
        public string Path = string.Empty;

        /// <summary>是否完整检出（* 为是，- 为指针文件）。</summary>
        public bool FullyCheckedOut;
    }

    /// <summary>
    /// git lfs ls-files --long（自研）：列被 LFS 跟踪的文件。
    /// 用 <c>--long</c> 是为了拿到**完整 oid**：默认输出只给 10 位短串
    /// （实测 <c>74f81fe167 * art.psd</c>），而完整 oid 才能做标识/去重。
    /// </summary>
    public sealed class GitLfsLsFilesTask : GitProcessListTask<LfsFileEntry>
    {
        public GitLfsLsFilesTask(IPlatform platform, CancellationToken token = default)
            : base(platform, null, outputProcessor: new LfsLsFilesOutputProcessor(), token: token)
        {
            Name = "git lfs ls-files";
        }

        public override string ProcessArguments => "lfs ls-files --long";
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Listing LFS files...";
    }

    /// <summary>ls-files 行解析：<c>&lt;oid&gt; * &lt;path&gt;</c>（path 可含空格，故 split 限 3 段）。</summary>
    internal sealed class LfsLsFilesOutputProcessor : BaseOutputListProcessor<LfsFileEntry>
    {
        protected override bool ProcessLine(string line, out LfsFileEntry result)
        {
            result = null;
            if (string.IsNullOrEmpty(line)) return false;
            var l = line.TrimEnd('\r', '\n');
            var parts = l.Split(new[] { ' ' }, 3);
            if (parts.Length < 3) return false;
            result = new LfsFileEntry
            {
                Oid = parts[0],
                FullyCheckedOut = parts[1] == "*",
                Path = parts[2],
            };
            return true;
        }
    }
}
