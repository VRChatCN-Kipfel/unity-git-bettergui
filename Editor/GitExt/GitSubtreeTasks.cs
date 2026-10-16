using System.Collections.Generic;
using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.GitExt
{
    /// <summary>
    /// 一条 git subtree 记录（自研，上游零支持——rebased 实证：IntelliJ 社区版
    /// plugins/ 全域搜 subtree 只命中 JGit TreeWalk.isSubtree，与 git subtree 无关）。
    /// </summary>
    public sealed class SubtreeInfo
    {
        /// <summary>引入该 subtree 的提交 hash。</summary>
        public string CommitId;

        /// <summary>仓内前缀路径（如 <c>vendor/child</c>）。</summary>
        public string Prefix = string.Empty;

        /// <summary>split 点（上游源仓对应提交；pull 时要用）。</summary>
        public string SplitHash = string.Empty;

        /// <summary>mainline（并入时的基点）。</summary>
        public string MainlineHash = string.Empty;

        /// <summary>提交主题（<c>Add 'x/' from commit 'y'</c> 之类）。</summary>
        public string Subject = string.Empty;
    }

    /// <summary>
    /// git log --grep=git-subtree-dir:（自研，非子树内容）：
    /// 列全部含 subtree 标记的提交（S4-5 批7 / 设计文档 §4.3）。
    ///
    /// 标记来源（实测 git 2.56.0.windows.2 的 <c>git subtree add/pull</c>）：
    /// 生成的提交 body 带三行——<c>git-subtree-dir: &lt;prefix&gt;</c>、
    /// <c>git-subtree-mainline: &lt;sha&gt;</c>、<c>git-subtree-split: &lt;sha&gt;</c>。
    /// 故用 body 正则逐提交解析，而不是一次 --grep 就够。
    /// </summary>
    public sealed class GitSubtreeLogTask : GitProcessListTask<SubtreeInfo>
    {
        public GitSubtreeLogTask(IPlatform platform, CancellationToken token = default)
            : base(platform, null, outputProcessor: new SubtreeLogOutputProcessor(), token: token)
        {
            Name = "git log (subtree markers)";
        }

        // %x00 记录分隔：body 内含换行，不能用行分隔；%x1f 字段分隔（都不进正常文本）
        public override string ProcessArguments =>
            "log --all --grep=git-subtree-dir: --format=%H%x1f%s%x1f%b%x00";
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Scanning subtree markers...";
    }

    /// <summary>
    /// subtree 标记记录解析：按 %x00 切记录、%x1f 切字段、再从 body 抓三行标记。
    /// 纯字符串（无 git 依赖），可直接单测。
    /// </summary>
    internal sealed class SubtreeLogOutputProcessor : BaseOutputListProcessor<SubtreeInfo>
    {
        protected override bool ProcessLine(string line, out SubtreeInfo result)
        {
            result = null;
            if (string.IsNullOrEmpty(line)) return false;

            var records = line.Split('\0');
            foreach (var record in records)
            {
                var r = record.TrimStart('\r', '\n');
                if (r.Length == 0) continue;

                // 三段：hash \x1f subject \x1f body
                var parts = r.Split('\u001f');
                if (parts.Length < 2) continue;
                var hash = parts[0].Trim();
                var subject = parts[1].Trim();
                var body = parts.Length >= 3 ? parts[2] : string.Empty;

                var dir = Field(body, "git-subtree-dir:");
                if (string.IsNullOrEmpty(dir)) continue;   // --grep 命中 subject 而非 body 的情形

                var info = new SubtreeInfo
                {
                    CommitId = hash,
                    Subject = subject,
                    Prefix = dir,
                    SplitHash = Field(body, "git-subtree-split:"),
                    MainlineHash = Field(body, "git-subtree-mainline:"),
                };
                if (result == null) result = info;         // 一行理论上一条；防御性取首条
            }
            return result != null;
        }

        private static string Field(string body, string key)
        {
            if (string.IsNullOrEmpty(body)) return string.Empty;
            foreach (var raw in body.Split('\n'))
            {
                var l = raw.TrimEnd('\r').Trim();
                if (!l.StartsWith(key, System.StringComparison.Ordinal)) continue;
                return l.Substring(key.Length).Trim();
            }
            return string.Empty;
        }
    }

    /// <summary>git subtree pull（自研；上游零支持）。</summary>
    public sealed class GitSubtreePullTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitSubtreePullTask(IPlatform platform, string prefix, string repoUrl,
            string branch = "main", bool squash = true, CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git subtree pull";
            var args = "subtree pull";
            if (squash) args += " --squash";
            args += " --prefix=" + Quote(prefix)
                  + " " + Quote(repoUrl)
                  + " " + Quote(branch);
            arguments = args;
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Pulling subtree...";

        internal static string Quote(string s) => "\"" + (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
