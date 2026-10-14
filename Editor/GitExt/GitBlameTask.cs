using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI
{
    /// <summary>
    /// git blame 选项（S3-11 / 矩阵 B9）。对齐 git4idea GitAnnotationProvider 的两个开关：
    /// IgnoreWhitespace（-w）与 DetectInnerMoves（-M）。
    /// </summary>
    public enum GitBlameOptions
    {
        /// <summary>无附加选项（默认）。</summary>
        Default,
        /// <summary>-w：忽略空白差异（重构挪行/重排时不误判为改动）。</summary>
        IgnoreWhitespace,
        /// <summary>-M：检测文件内移动/复制的行。</summary>
        DetectMoves,
        /// <summary>-w -M：两者叠加。</summary>
        IgnoreWhitespaceAndMoves,
    }

    /// <summary>
    /// git blame 任务（自研，非子树内容）：blame --porcelain（机器可解析，M3-SOLUTION §1.1-11 实测格式）。
    /// porcelain 行：&lt;sha&gt; &lt;orig-line&gt; &lt;final-line&gt; &lt;group-lines&gt;，后随 author/summary/filename 等
    /// key-value 头，正文行以 \t 开头。
    /// </summary>
    public sealed class GitBlameTask : GitProcessTask<string>
    {
        public GitBlameTask(IPlatform platform, string path,
            GitBlameOptions options = GitBlameOptions.Default,
            CancellationToken token = default)
            : base(platform, "blame --porcelain " + BuildOptions(options) + Quote(path),
                  new StringOutputProcessor(), token)
        {
            Name = "git blame";
        }

        /// <summary>选项 → git flag 串（含尾随空格便于与路径拼接）。</summary>
        public static string BuildOptions(GitBlameOptions options)
        {
            switch (options)
            {
                case GitBlameOptions.IgnoreWhitespace: return "-w ";
                case GitBlameOptions.DetectMoves: return "-M ";
                case GitBlameOptions.IgnoreWhitespaceAndMoves: return "-w -M ";
                default: return string.Empty;
            }
        }

        private static string Quote(string s)
        {
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }
    }
}
