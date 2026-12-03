using System;
using System.Text;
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
        private readonly bool importingSnapshot;

        private SPath tempFile;

        public GitCommitTaskEx(IPlatform platform,
            string message, string body,
            bool amend = false, bool signoff = false, bool noVerify = false,
            string author = null, string authorDate = null,
            CancellationToken token = default, bool includeTrackedChanges = false, bool importingSnapshot = false)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token)
        {
            Guard.ArgumentNotNullOrWhiteSpace(message, "message");
            Name = "git commit";
            this.message = message;
            this.body = body ?? string.Empty;
            this.importingSnapshot = importingSnapshot;

            tempFile = SPath.GetTempFilename("GitCommitTaskEx");
            var windows = platform.Environment.IsWindows;
            var args = "-c i18n.commitencoding=utf8 -c core.abbrev=no -c color.ui=false";
            if (importingSnapshot) args += " -c core.hooksPath=" + (windows ? "NUL" : "/dev/null");
            args += " commit --file " + GitCommandLine.QuoteArgument(tempFile.ToString(), windows);
            if (importingSnapshot) args += " --allow-empty --no-gpg-sign --cleanup=verbatim";
            if (includeTrackedChanges) args += " --all";
            if (amend) args += " --amend";
            if (signoff) args += " --signoff";
            if (noVerify) args += " --no-verify";
            if (!string.IsNullOrWhiteSpace(author)) args += " --author=" + GitCommandLine.QuoteArgument(author, windows);
            if (!string.IsNullOrWhiteSpace(authorDate)) args += " --date=" + GitCommandLine.QuoteArgument(authorDate, windows);
            arguments = args;
        }

        protected override void RaiseOnStart()
        {
            base.RaiseOnStart();
            if (importingSnapshot)
                tempFile.WriteAllText(message + "\n" + (body.Length == 0 ? "" : "\n" + body + "\n"), new UTF8Encoding(false));
            else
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

    }
}