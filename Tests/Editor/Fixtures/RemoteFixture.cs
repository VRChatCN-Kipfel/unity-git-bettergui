// 远端夹具：工作仓 + bare 远端 + origin 已配好并推过主分支。
// 原实现在测试主体里内联建仓 + bare init + remote add + push（tagpush/aheadbehind 各一份）。
using System;
using System.IO;

namespace KF.GitUI.Tests
{
    /// <summary>带 origin(bare) 的工作仓。</summary>
    public sealed class RemoteFixture : GitFixture
    {
        /// <summary>bare 远端路径。</summary>
        public string BareDir { get; private set; }

        /// <summary>主分支名（默认 main；老用例用 master）。</summary>
        public string Branch { get; private set; } = "main";

        /// <summary>
        /// 建工作仓 + bare 远端，配置 origin 并推送主分支。
        /// </summary>
        /// <param name="bareDirSibling">bare 仓路径（与工作仓并列；传 null 自动取 Dir + "-origin"）。</param>
        public static RemoteFixture Create(string dir, string gitExe, string branch = "main",
            string bareDirSibling = null)
        {
            var f = new RemoteFixture();
            f.Init(dir, gitExe);
            f.Branch = branch;
            f.BareDir = bareDirSibling ?? (dir + "-origin");

            // 工作仓
            f.Require("init -q -b " + branch);
            f.Require("config user.name smoke");
            f.Require("config user.email smoke@local");
            f.Require("config commit.gpgsign false");

            // bare 远端（cwd 须存在；init --bare 无 stdout，用 stderr 判成败）
            FixtureUtil.DeleteDir(f.BareDir);
            Directory.CreateDirectory(f.BareDir);
            f.TrackExtraDir(f.BareDir); // Dispose 时连带清掉
            if (!f.RunIn(f.BareDir, "init --bare"))
                throw new InvalidOperationException("bare init failed: " + f.LastError);
            return f;
        }

        /// <summary>在指定目录跑 git（不切 cwd；用于 bare 仓等异目录操作）。</summary>
        public bool RunIn(string cwd, string args)
        {
            FixtureUtil.RunCli(GitExe, args, cwd, out var err, out _);
            LastError = err;
            return string.IsNullOrEmpty(err);
        }

        /// <summary>seed 提交 + 配 origin + 推主分支（一步到位）。</summary>
        public RemoteFixture SeedAndPush(string fileRelPath, string content, string message)
        {
            WriteAndCommit(fileRelPath, content, message);
            Require("remote add origin \"" + BareDir.Replace("\\", "/") + "\"");
            Require("push -q -u origin " + Branch);
            return this;
        }
    }
}
