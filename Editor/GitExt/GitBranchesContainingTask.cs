using System.Collections.Generic;
using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.GitExt
{
    /// <summary>
    /// git branch --contains &lt;commit&gt; --format=...（自研，非子树内容）：
    /// 列出包含指定提交的所有分支（S3-4 / 矩阵 L20「containing branches」）。
    /// 上游无对应任务（GitBranchListTask 只做全量列表），且此处要的是
    /// 「按 commit 反查分支」这一不同语义。
    /// </summary>
    public sealed class GitBranchesContainingTask : GitProcessTask<string>
    {
        private readonly string arguments;

        /// <param name="commitId">要反查的提交 hash。</param>
        public GitBranchesContainingTask(IPlatform platform, string commitId,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git branch --contains";
            // %(refname:short) 给可读分支名；--list 抑制非分支 ref（tag 也可能包含该提交，
            // 但 L20 只要 branches）。输出一行一个，空结果 = 无分支包含它。
            arguments = "branch --contains \"" + (commitId ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"")
                + "\" --format=%(refname:short)";
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Listing containing branches...";
    }
}
