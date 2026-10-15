using System;
using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.IO;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI
{
    /// <summary>
    /// git commit 扩展任务（自研，非子树内容）：上游 GitCommitTask 仅 --file 消息文件，
    /// 这里补 --amend / --signoff / --no-verify / --author / --date
    /// （JetBrains GitCommitOptions + GitRepositoryCommitter 参数交集）。
    /// author/date 为空 = 不传该参数（分别回落到 git config 与当前时间）。
    /// </summary>
    public sealed class GitCommitTaskEx : GitProcessTask<string>
    {
        private readonly string message;
        private readonly string body;
        private readonly string arguments;

        private SPath tempFile;

        public GitCommitTaskEx(IPlatform platform,
            string message, string body,
            bool amend = false, bool signoff = false, bool noVerify = false,
            string author = null, string authorDate = null,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token)
        {
            Guard.ArgumentNotNullOrWhiteSpace(message, "message");
            Name = "git commit";
            this.message = message;
            this.body = body ?? string.Empty;

            tempFile = SPath.GetTempFilename("GitCommitTaskEx");
            var args = "-c i18n.commitencoding=utf8 commit --file \"{0}\"";
            if (amend) args += " --amend";
            if (signoff) args += " --signoff";
            if (noVerify) args += " --no-verify";
            // author/authorDate 来自 UI 文本框（用户可输入引号/反斜杠），
            // 必须转义后再拼进 args——否则构成 git 参数注入（与 GitAddTask/Quote 同一处理）
            if (!string.IsNullOrWhiteSpace(author)) args += " --author=" + Quote(author);
            if (!string.IsNullOrWhiteSpace(authorDate)) args += " --date=" + Quote(authorDate);
            arguments = string.Format(args, tempFile);
        }

        protected override void RaiseOnStart()
        {
            base.RaiseOnStart();
            tempFile.WriteAllLines(new[] { message, Environment.NewLine, body });
        }

        protected override void RaiseOnEnd()
        {
            tempFile.DeleteIfExists();
            base.RaiseOnEnd();
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Exclusive;
        public override string Message { get; set; } = "Committing...";

        /// <summary>包裹为带引号的 git 参数字面量（转义 \ 与 "）。</summary>
        private static string Quote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }
    }
}