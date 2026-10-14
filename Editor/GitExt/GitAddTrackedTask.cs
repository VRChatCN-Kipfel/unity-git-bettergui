using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.GitExt
{
    /// <summary>
    /// git add -u（自研，非子树内容）：仅暂存已跟踪文件的改动，
    /// 不含未跟踪文件。供 Commit All 用（S3-10 / 矩阵 C10）。
    ///
    /// 为何不用上游 GitAddTask 的无参构造：它写死 add -A，
    /// 会把未跟踪文件也纳入暂存——而 JetBrains 的 Commit All
    /// 语义是有意排除未跟踪文件（那应由用户在 Changes 区手动勾选）。
    /// </summary>
    public sealed class GitAddTrackedTask : GitProcessTask<string>
    {
        private const string TaskName = "git add -u";

        public GitAddTrackedTask(IPlatform platform, CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = TaskName;
        }

        public override string ProcessArguments => "add -u --renormalize";
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Staging tracked changes...";
    }
}
