using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.GitExt
{
    /// <summary>
    /// git rev-parse &lt;revision&gt;（自研，非子树内容）：把任意 revision
    /// （hash / 短 hash / 分支 / tag / HEAD~2 …）解析成完整 commit id。
    /// S4-7 Go to hash/ref 用——上游 FindRevisionCommitId 只认 ref 名。
    /// </summary>
    public sealed class GitRevParseTask : GitProcessTask<string>
    {
        public GitRevParseTask(IPlatform platform, string revision,
            CancellationToken token = default)
            : base(platform, "rev-parse " + Quote(revision), new StringOutputProcessor(), token)
        {
            Name = "git rev-parse";
        }

        private static string Quote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }
    }
}
