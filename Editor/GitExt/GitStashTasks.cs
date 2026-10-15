using System.Collections.Generic;
using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;
namespace KF.GitUI.GitExt
{
    /// <summary>
    /// 一条 stash 记录（对应上游 <c>StashInfo</c>，字段经 rebased 源码核对）。
    /// </summary>
    public sealed class StashInfo
    {
        /// <summary>stash 定位串（<c>stash@{n}</c>）。</summary>
        public string Ref;
        /// <summary>stash commit 的完整 hash。</summary>
        public string Hash;
        /// <summary>父 hash 列表（顺序如 git 输出：第 0 个是 base，其后是 index/untracked）。</summary>
        public List<string> Parents = new List<string>();
        /// <summary>作者时间（unix 秒）。</summary>
        public long AuthorTimeUnix;
        /// <summary>分支名（null = 该 stash 不是在分支上创建的，如 detached）。</summary>
        public string Branch;
        /// <summary>用户消息（分支前缀已剥掉）。</summary>
        public string Message;

        /// <summary>除 base 之外的父（index / untracked），供 diff 预览用。</summary>
        public List<string> NonBaseParents
        {
            get
            {
                var r = new List<string>();
                for (var i = 1; i < Parents.Count; i++) r.Add(Parents[i]);
                return r;
            }
        }
    }

    /// <summary>
    /// git stash list --pretty=format:...（自研，非子树内容）：
    /// 列全部 stash（矩阵 F2 数据层）。上游无对应任务。
    ///
    /// 输出格式选择依据（rebased <c>loadStashStack</c> 实证）：
    /// 上游用 HASH/PARENTS/AUTHOR_TIME/SHORT_REF_LOG_SELECTOR/SUBJECT 五个 option 冒号拼接，
    /// 且 <c>split(':', limit = size + 1)</c>——因为 SUBJECT 自身含冒号（"On main: msg"）。
    /// </summary>
    public sealed class GitStashListTask : GitProcessListTask<StashInfo>
    {
        public GitStashListTask(IPlatform platform,
            IGitObjectFactory gitObjectFactory,
            CancellationToken token = default)
            : base(platform, null,
                  outputProcessor: new StashListOutputProcessor(gitObjectFactory), token: token)
        {
            Name = "git stash list";
        }

        public override string ProcessArguments =>
            "stash list --pretty=format:%H:%P:%at:%gd:%s";
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Listing stashes...";
    }

    /// <summary>git stash push 的可选参数（对应上游 createStashHandler）。</summary>
    public sealed class GitStashPushOptions
    {
        /// <summary>保留索引（--keep-index）。</summary>
        public bool KeepIndex;
        /// <summary>连未跟踪文件一起存（--include-untracked）。</summary>
        public bool IncludeUntracked;
        /// <summary>消息（空 = 不传 -m，让 git 用默认 "WIP on branch:"）。</summary>
        public string Message;
    }

    /// <summary>
    /// git stash push（自研）。注意：**不支持 pathspec 形态**——上游用
    /// <c>--pathspec-from-file=-</c> 经 stdin 喂路径，而本项目的 task 框架没有
    /// stdin 写入钩子（NativeProcessTask 只有构造器，StandardInput 在同步 Run 期间
    /// 拿不到写入时机）。故只做全量 stash；按文件 stash 由调用方在上层自行组合。
    /// </summary>
    public sealed class GitStashPushTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitStashPushTask(IPlatform platform, GitStashPushOptions options,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git stash push";
            var args = "stash push";
            if (options != null)
            {
                if (options.KeepIndex) args += " --keep-index";
                if (options.IncludeUntracked) args += " --include-untracked";
                var msg = (options.Message ?? string.Empty).Trim();
                if (msg.Length > 0) args += " --message " + Quote(msg);
            }
            arguments = args;
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Stashing changes...";

        internal static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>git stash apply [--index] &lt;ref&gt;。</summary>
    public sealed class GitStashApplyTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitStashApplyTask(IPlatform platform, string stashRef, bool reinstateIndex = false,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git stash apply";
            var args = "stash apply";
            if (reinstateIndex) args += " --index";
            args += " " + Quote(stashRef);
            arguments = args;
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Applying stash...";

        internal static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>git stash pop [--index] &lt;ref&gt;。</summary>
    public sealed class GitStashPopTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitStashPopTask(IPlatform platform, string stashRef, bool reinstateIndex = false,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git stash pop";
            var args = "stash pop";
            if (reinstateIndex) args += " --index";
            args += " " + Quote(stashRef);
            arguments = args;
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Popping stash...";

        internal static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>git stash drop &lt;ref&gt;（调用方负责确认对话框）。</summary>
    public sealed class GitStashDropTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitStashDropTask(IPlatform platform, string stashRef,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git stash drop";
            arguments = "stash drop " + Quote(stashRef);
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Dropping stash...";

        internal static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>git stash clear（清空全部，调用方负责确认对话框）。</summary>
    public sealed class GitStashClearTask : GitProcessTask<string>
    {
        public GitStashClearTask(IPlatform platform, CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git stash clear";
        }

        public override string ProcessArguments => "stash clear";
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Clearing stashes...";
    }

    /// <summary>git stash branch &lt;name&gt; &lt;ref&gt;（上游 "Unstash as…" 的分支形态）。</summary>
    public sealed class GitStashBranchTask : GitProcessTask<string>
    {
        private readonly string arguments;

        public GitStashBranchTask(IPlatform platform, string branchName, string stashRef,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git stash branch";
            arguments = "stash branch " + Quote(branchName) + " " + Quote(stashRef);
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Creating branch from stash...";

        internal static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>
    /// git stash show -p [--include-untracked] &lt;ref&gt;（S4-5 批3：stash diff 预览）。
    /// 为何不用 <c>git diff stash@{n}^ stash@{n}</c>：stash commit 的结构是
    /// <c>[base, index, untracked?]</c>，<c>^</c> 取的是 base（= 当时的 HEAD），
    /// 对它做 diff 只覆盖已跟踪改动；而未跟踪文件在第三个父上——实测两者输出不同。
    /// </summary>
    public sealed class GitStashShowTask : GitProcessTask<string>
    {
        private readonly string arguments;

        /// <param name="includeUntracked">是否含未跟踪文件（默认 true——用户要看的是
        /// "这个 stash 到底存了什么"）。</param>
        public GitStashShowTask(IPlatform platform, string stashRef, bool includeUntracked = true,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git stash show";
            var args = "stash show -p";
            if (includeUntracked) args += " --include-untracked";
            args += " " + Quote(stashRef);
            arguments = args;
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Loading stash changes...";

        internal static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>
    /// stash list 输出处理器：每行一份 StashInfo。
    /// 纯字符串解析（与上游 <c>loadStashStack</c> 的 split 语义一致），不碰 git 对象工厂。
    /// </summary>
    internal sealed class StashListOutputProcessor : BaseOutputListProcessor<StashInfo>
    {
        private readonly IGitObjectFactory gitObjectFactory;

        public StashListOutputProcessor(IGitObjectFactory gitObjectFactory)
        {
            this.gitObjectFactory = gitObjectFactory;
        }

        protected override bool ProcessLine(string line, out StashInfo result)
        {
            result = null;
            if (string.IsNullOrEmpty(line)) return false;
            // limit = 5：第 5 段（subject）自身可含冒号，不能再切
            var parts = line.Split(new[] { ':' }, 5);
            if (parts.Length < 5) return false;

            var info = new StashInfo
            {
                Hash = parts[0],
                AuthorTimeUnix = 0,
                Ref = parts[3],
            };
            long at;
            if (long.TryParse(parts[2], out at)) info.AuthorTimeUnix = at;

            var parents = parts[1].Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            info.Parents.AddRange(parents);

            // subject 拆 branch/message：新 git 是 "On main: msg"，老 git 是 "WIP on main: msg"。
            // 分支只会出现在这两种前缀里，其余整个算用户消息（对应上游 branch == null 的情形）。
            var subject = parts[4];
            var parsed = SplitBranchPrefix(subject);
            info.Branch = parsed.Item1;
            info.Message = parsed.Item2;
            result = info;
            return true;
        }

        /// <summary>
        /// 从 subject 拆出 (branch, message)；无分支前缀返回 (null, 原串)。
        /// 前缀两种形状都要吃（实测 git 2.56 出 "On main: x"，老版是 "WIP on main: x"）。
        /// </summary>
        internal static System.Tuple<string, string> SplitBranchPrefix(string subject)
        {
            if (string.IsNullOrEmpty(subject)) return System.Tuple.Create<string, string>(null, string.Empty);
            var markers = new[] { "On ", "WIP on " };
            foreach (var m in markers)
            {
                if (!subject.StartsWith(m, System.StringComparison.Ordinal)) continue;
                var rest = subject.Substring(m.Length);
                var colon = rest.IndexOf(':');
                if (colon <= 0) continue;                    // "On main" 之后没有冒号 → 不是标准前缀
                var branch = rest.Substring(0, colon);
                var message = rest.Substring(colon + 1).TrimStart();
                // detached HEAD 时 git 写 "On (no branch): msg"——那不是可用分支名
                if (branch == "(no branch)") branch = null;
                return System.Tuple.Create(branch, message);
            }
            return System.Tuple.Create<string, string>(null, subject.Trim());
        }
    }
}
