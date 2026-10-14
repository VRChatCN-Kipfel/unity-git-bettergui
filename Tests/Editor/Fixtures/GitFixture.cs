// 冒烟测试夹具基建（从 Editor/GitWindow.cs 拆出，2026-10-14）。
// 每个夹具负责「建一个特定形状的 git 仓」，断言留在测试主体里。
// 抽取动机：测试主体 2790 行中大部分是 git init/commit 样板，
// 抽走后只剩断言，夹具也可被多个测试复用。
using System;
using System.IO;
using UnityEngine;

namespace KF.GitUI.Tests
{
    /// <summary>git 仓夹具基类：负责建仓/清理，提供 RunCli 便捷方法。</summary>
    public abstract class GitFixture : System.IDisposable
    {
        /// <summary>仓路径（调用方负责在使用完后 Dispose）。</summary>
        public string Dir { get; protected set; }

        /// <summary>git 可执行路径（宿主工程环境）。</summary>
        protected string GitExe { get; private set; }

        /// <summary>初始化仓路径与 git 可执行路径（幂等：由子类 Create 调）。</summary>
        protected void Init(string dir, string gitExe)
        {
            Dir = dir;
            GitExe = gitExe;
            FixtureUtil.DeleteDir(dir);
            System.IO.Directory.CreateDirectory(dir);
        }

        /// <summary>git init -b main + 关 gpgsign（测试仓不签名）。</summary>
        protected void InitMain()
        {
            Run("init -q -b main");
            Run("config user.name smoke");
            Run("config user.email smoke@local");
            Run("config commit.gpgsign false");
        }

        /// <summary>跑一条 git 命令；失败时返回 false（stderr 可从 LastError 读）。</summary>
        protected bool Run(string args)
        {
            FixtureUtil.RunCli(GitExe, args, Dir, out var err, out _);
            LastError = err;
            return string.IsNullOrEmpty(err);
        }

        /// <summary>
        /// 跑一条 git 命令，失败即抛（建仓阶段用）。
        /// 为何需要：git config 在非仓目录也返回空 stderr（"成功"），
        /// 若建仓漏了 init，错误会一路静默到 GitSession.Open 才暴露，
        /// 且报的是"不是 git 仓"这种离现场很远的消息。
        /// </summary>
        public void Require(string args)
        {
            if (!Run(args))
                throw new System.InvalidOperationException(
                    "fixture git command failed: git " + args + "\n  cwd=" + Dir + "\n  stderr=" + LastError);
        }

        /// <summary>最近一次 git 调用的 stderr（失败诊断用；public 供调用方自建命令后读）。</summary>
        public string LastError { get; protected set; } = string.Empty;

        /// <summary>写文件（相对仓路径）。</summary>
        protected void Write(string relPath, string content)
        {
            var full = Path.Combine(Dir, relPath.Replace('/', Path.DirectorySeparatorChar));
            var parent = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(parent)) System.IO.Directory.CreateDirectory(parent);
            File.WriteAllText(full, content);
        }

        /// <summary>提交全部改动（git add -A + commit -q -m）。</summary>
        protected bool CommitAll(string message)
        {
            Run("add -A");
            return Run("commit -q -m " + Quote(message));
        }

        /// <summary>写文件并提交（public：所有夹具建仓都要用）。</summary>
        public bool WriteAndCommit(string relPath, string content, string message)
        {
            Write(relPath, content);
            return CommitAll(message);
        }

        /// <summary>新建并切到分支（git checkout -b）。</summary>
        public bool NewBranch(string name)
        {
            return Run("checkout -q -b " + name);
        }

        /// <summary>切到既有分支。</summary>
        public bool Checkout(string name)
        {
            return Run("checkout -q " + name);
        }

        /// <summary>写文件（public：调用方在 seed 提交后继续造工作区改动）。</summary>
        public void WriteFile(string relPath, string content) => Write(relPath, content);

        protected static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        /// <summary>额外要清理的路径（如 RemoteFixture 的 bare 仓）。子类在 Create 里追加。</summary>
        private readonly System.Collections.Generic.List<string> extraDirs = new System.Collections.Generic.List<string>();

        /// <summary>登记一个额外清理路径。</summary>
        protected void TrackExtraDir(string dir)
        {
            if (!string.IsNullOrEmpty(dir)) extraDirs.Add(dir);
        }

        public void Dispose()
        {
            foreach (var d in extraDirs) FixtureUtil.DeleteDir(d);
            if (!string.IsNullOrEmpty(Dir)) FixtureUtil.DeleteDir(Dir);
        }
    }

    /// <summary>夹具公共工具（删除/跑命令；与 GitSmokeTest 内同名方法同实现）。</summary>
    public static class FixtureUtil
    {
        /// <summary>前台跑 git；error=stderr（失败含退出码），output=stdout。</summary>
        public static void RunCli(string exe, string args, string cwd, out string error, out string output)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
            {
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            var outp = p.StandardOutput.ReadToEnd();
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            error = err.Trim();
            if (p.ExitCode != 0)
                error = (error.Length > 0 ? error : outp.Trim()) + $" (exit {p.ExitCode})";
            output = outp;
        }

        /// <summary>只取 stdout（失败返回 null）。</summary>
        public static string RunCliOut(string exe, string args, string cwd)
        {
            RunCli(exe, args, cwd, out var err, out var outp);
            return string.IsNullOrEmpty(err) ? outp : null;
        }

        /// <summary>
        /// 递归删除。git 松散对象文件带只读属性，Directory.Delete 会拒绝 → 先清属性；
        /// 本机 EDR/杀软可能短暂持有新文件句柄（UnauthorizedAccess），带重试。
        /// </summary>
        public static void DeleteDir(string dir)
        {
            if (!System.IO.Directory.Exists(dir)) return;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    foreach (var f in System.IO.Directory.GetFiles(dir, "*", System.IO.SearchOption.AllDirectories))
                    {
                        try { System.IO.File.SetAttributes(f, System.IO.FileAttributes.Normal); } catch { }
                    }
                    foreach (var d in System.IO.Directory.GetDirectories(dir, "*", System.IO.SearchOption.AllDirectories))
                    {
                        try { System.IO.File.SetAttributes(d, System.IO.FileAttributes.Normal); } catch { }
                    }
                    System.IO.Directory.Delete(dir, true);
                    return;
                }
                catch (UnauthorizedAccessException)
                {
                    System.Threading.Thread.Sleep(750);
                }
            }
            throw new UnauthorizedAccessException("DeleteDir retries exhausted: " + dir);
        }
    }
}
