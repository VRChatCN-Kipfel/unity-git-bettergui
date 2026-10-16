using System.Collections.Generic;
using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.GitExt
{
    /// <summary>子目录 status 的一行（path + 两类标志；够 UI 展开用）。</summary>
    public sealed class DirStatusEntry
    {
        /// <summary>相对该子目录的路径。</summary>
        public string Path;

        /// <summary>是否已暂存（X 列非空格且非 ?）。</summary>
        public bool Staged;

        /// <summary>是否未跟踪（?? 前缀）。</summary>
        public bool Untracked;

        /// <summary>是否冲突（U 前缀任一列）。</summary>
        public bool Unmerged;
    }

    /// <summary>
    /// 在指定子目录跑 <c>git status --porcelain</c>（S4-5 批6：子模块树中展开的懒加载数据源）。
    ///
    /// 为何用 <c>-C &lt;dir&gt;</c> 而不是给 task 指定 workingDirectory：上游
    /// <see cref="GitProcessTask"/> 的构造器只有 (platform, arguments) 一种入口，
    /// cwd 由 <c>platform.ProcessManager.GitProcessEnvironment</c> 定，**没有
    /// workingDirectory 参数**。而 <c>-C</c> 是 git 的顶层参数（放在子命令前），
    /// 对子目录场景等效且改写 args 即可（实测 <c>git -C libs/child status</c> 正常）。
    ///
    /// 为何自研输出解析而不用上游 <c>GitStatusOutputProcessor</c>：那个类是子树
    /// asmdef 的 internal，自研 asmdef 访问不到；且我们只要 path + 三个标志，
    /// 不需要完整的 GitStatusEntry（含 fullPath/projectPath 等字段）。
    /// </summary>
    public sealed class GitStatusInDirTask : GitProcessListTask<DirStatusEntry>
    {
        private readonly string arguments;

        public GitStatusInDirTask(IPlatform platform, string directory,
            CancellationToken token = default)
            : base(platform, null,
                  outputProcessor: new DirStatusOutputProcessor(), token: token)
        {
            Name = "git status (in dir)";
            // -u：含未跟踪（子模块里新增文件也是用户要看的）
            arguments = "-C " + Quote(directory) + " -c i18n.logoutputencoding=utf8"
                + " -c core.quotepath=false --no-optional-locks status -u --porcelain";
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Listing changes in submodule...";

        internal static string Quote(string s) => "\"" + s.Replace("\\", "/").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>porcelain 行解析：前两列状态 + 路径（重命名 <c>old -&gt; new</c> 取 new）。</summary>
    internal sealed class DirStatusOutputProcessor : BaseOutputListProcessor<DirStatusEntry>
    {
        protected override bool ProcessLine(string line, out DirStatusEntry result)
        {
            result = null;
            if (string.IsNullOrEmpty(line)) return false;
            var l = line.TrimEnd('\r', '\n');
            if (l.Length < 4) return false;

            var x = l[0];
            var y = l[1];
            if (x != ' ' && x != '?' && x != '!' && x != 'M' && x != 'A' && x != 'D'
                && x != 'R' && x != 'C' && x != 'U' && x != 'T')
                return false;

            var path = l.Substring(3);
            // rename/copy: "old -> new" —— 取新路径（用户要操作的是新路径）
            var arrow = path.IndexOf(" -> ", System.StringComparison.Ordinal);
            if (arrow >= 0) path = path.Substring(arrow + 4);

            result = new DirStatusEntry
            {
                Path = path,
                Untracked = x == '?' && y == '?',
                Unmerged = x == 'U' || y == 'U',
                Staged = x != ' ' && x != '?' && !(x == 'U' || y == 'U'),
            };
            return true;
        }
    }
}

