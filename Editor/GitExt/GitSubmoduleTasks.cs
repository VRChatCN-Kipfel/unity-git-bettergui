using System.Collections.Generic;
using System.Threading;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.GitExt
{
    /// <summary>子模块状态（<c>git submodule status</c> 输出前缀字符）。</summary>
    public enum SubmoduleState
    {
        /// <summary>空格前缀：已初始化，检出 sha 与记录一致。</summary>
        Clean,
        /// <summary><c>+</c>：已检出但与记录的 sha 不符。</summary>
        ShaMismatch,
        /// <summary><c>-</c>：未初始化。</summary>
        Uninitialized,
        /// <summary><c>U</c>：合并冲突。</summary>
        Conflict,
        /// <summary>解析不出前缀（容错）。</summary>
        Unknown,
    }

    /// <summary>
    /// 一条子模块记录：<c>.gitmodules</c> 的 path/url + <c>git submodule status</c> 的状态。
    /// 上游 <c>GitSubmoduleInfo</c> 只有 path/url（rebased 实证：社区版无子模块管理面板），
    /// 状态字段是本项目自加——Nested 面板需要它决定"能否展开"。
    /// </summary>
    public sealed class SubmoduleInfo
    {
        /// <summary>仓库内相对路径（如 <c>libs/child</c>）。</summary>
        public string Path;
        /// <summary><c>.gitmodules</c> 里的 url。</summary>
        public string Url;
        /// <summary>gitlink 记录的 sha（status 输出第二列）。</summary>
        public string Sha;
        /// <summary>describe 段（形如 <c>heads/main</c>；未初始化时 git 不输出）。</summary>
        public string Describe;
        /// <summary>状态（由前缀字符判定）。</summary>
        public SubmoduleState State = SubmoduleState.Unknown;

        /// <summary>是否已初始化（决定 Nested 面板里能否展开）。</summary>
        public bool Initialized =>
            State == SubmoduleState.Clean || State == SubmoduleState.ShaMismatch;
    }

    /// <summary>
    /// git submodule status（自研，非子树内容）：列全部子模块及状态。
    /// 输出形态（实测 git 2.56）：
    /// <c>[prefix]&lt;sha&gt; &lt;path&gt; (&lt;describe&gt;)</c>，
    /// prefix 空格/+/-/U 分别对应 clean / sha 不符 / 未初始化 / 冲突；
    /// **未初始化时 describe 段缺失**（不能假设有括号）。
    /// </summary>
    public sealed class GitSubmoduleStatusTask : GitProcessListTask<SubmoduleInfo>
    {
        private readonly string arguments;

        /// <param name="recursive">是否递归列嵌套子模块（--recursive）。</param>
        public GitSubmoduleStatusTask(IPlatform platform, bool recursive = false,
            CancellationToken token = default)
            : base(platform, null, outputProcessor: new SubmoduleStatusOutputProcessor(), token: token)
        {
            Name = "git submodule status";
            arguments = recursive ? "submodule status --recursive" : "submodule status";
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Listing submodules...";
    }

    /// <summary>submodule status 行解析（纯字符串，无 git 对象依赖）。</summary>
    internal sealed class SubmoduleStatusOutputProcessor : BaseOutputListProcessor<SubmoduleInfo>
    {
        protected override bool ProcessLine(string line, out SubmoduleInfo result)
        {
            result = null;
            if (string.IsNullOrWhiteSpace(line)) return false;
            var l = line.TrimEnd('\r', '\n');

            var state = SubmoduleState.Unknown;
            var body = l;
            if (l.Length > 0)
            {
                switch (l[0])
                {
                    case ' ': state = SubmoduleState.Clean; body = l.Substring(1); break;
                    case '+': state = SubmoduleState.ShaMismatch; body = l.Substring(1); break;
                    case '-': state = SubmoduleState.Uninitialized; body = l.Substring(1); break;
                    case 'U': state = SubmoduleState.Conflict; body = l.Substring(1); break;
                }
            }

            // body 形如 "<sha> <path> (describe)" 或 "<sha> <path>"（未初始化无 describe）
            var firstSpace = body.IndexOf(' ');
            if (firstSpace <= 0) return false;
            var sha = body.Substring(0, firstSpace);
            var rest = body.Substring(firstSpace + 1).Trim();

            var describe = string.Empty;
            var open = rest.LastIndexOf(" (", System.StringComparison.Ordinal);
            if (open >= 0 && rest.EndsWith(")", System.StringComparison.Ordinal))
            {
                describe = rest.Substring(open + 2, rest.Length - open - 3);
                rest = rest.Substring(0, open).TrimEnd();
            }

            result = new SubmoduleInfo
            {
                Sha = sha,
                Path = rest,
                Describe = describe,
                State = state,
            };
            return true;
        }
    }

    /// <summary>git submodule update（自研）。</summary>
    public sealed class GitSubmoduleUpdateTask : GitProcessTask<string>
    {
        private readonly string arguments;

        /// <param name="doInit">--init：把未初始化的子模块也拉起来。</param>
        /// <param name="recursive">--recursive。</param>
        /// <param name="paths">限定路径（空 = 全部）。</param>
        public GitSubmoduleUpdateTask(IPlatform platform, bool doInit = false, bool recursive = false,
            IEnumerable<string> paths = null, CancellationToken token = default)
            : base(platform, null, outputProcessor: new StringOutputProcessor(), token: token)
        {
            Name = "git submodule update";
            var args = "submodule update";
            if (doInit) args += " --init";
            if (recursive) args += " --recursive";
            if (paths != null)
            {
                foreach (var p in paths)
                {
                    if (string.IsNullOrEmpty(p)) continue;
                    args += " -- \"" + p.Replace("\\", "/").Replace("\"", "\\\"") + "\"";
                }
            }
            arguments = args;
        }

        public override string ProcessArguments => arguments;
        public override TaskAffinity Affinity { get; set; } = TaskAffinity.Concurrent;
        public override string Message { get; set; } = "Updating submodules...";
    }

    /// <summary>
    /// <c>.gitmodules</c> 解析（纯函数，不开进程）。
    /// 只支持 git-config 子集：<c>[submodule "name"]</c> 段 + <c>path=</c> / <c>url=</c> 两键。
    /// 注释（<c>#</c>）/<c>;</c> 与空行跳过；段内tab 缩进由 git 写出。
    /// </summary>
    public static class GitModulesParser
    {
        /// <summary>解析 .gitmodules 文本 → path/url 列表（顺序按文件出现序）。</summary>
        public static List<SubmoduleInfo> Parse(string text)
        {
            var result = new List<SubmoduleInfo>();
            if (string.IsNullOrEmpty(text)) return result;

            SubmoduleInfo current = null;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var t = line.Trim();
                if (t.Length == 0) continue;
                if (t[0] == '#' || t[0] == ';') continue;

                if (t.StartsWith("[", System.StringComparison.Ordinal))
                {
                    // 换段：上一段若完整（有 path）先入列。git 也可能写 [branch] 等扩展段，
                    // 那些不算 submodule（current 保持 null）。
                    if (current != null)
                    {
                        if (!string.IsNullOrEmpty(current.Path)) result.Add(current);
                        current = null;
                    }
                    if (t.StartsWith("[submodule ", System.StringComparison.Ordinal)) current = new SubmoduleInfo();
                    continue;
                }
                if (current == null) continue;

                var eq = t.IndexOf('=');
                if (eq < 0) continue;
                var key = t.Substring(0, eq).Trim();
                var val = t.Substring(eq + 1).Trim();
                if (val.Length >= 2 && val[0] == '"' && val[val.Length - 1] == '"')
                    val = val.Substring(1, val.Length - 2);

                if (key == "path") current.Path = val;
                else if (key == "url") current.Url = val;
            }
            // 收尾：最后一段
            if (current != null && !string.IsNullOrEmpty(current.Path)) result.Add(current);
            return result;
        }
    }
}
