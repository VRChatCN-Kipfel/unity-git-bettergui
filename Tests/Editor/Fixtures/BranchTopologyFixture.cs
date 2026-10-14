// 分叉仓夹具：main/side 各有独立提交（base → side-only → main-only），
// 并暴露各提交 sha 便于断言（containing branches / ShowFileAtCommit 用）。
// 原实现在测试主体里内联建仓 + 三次 rev-parse。
using System;
using System.IO;

namespace KF.GitUI.Tests
{
    /// <summary>main 与 side 分叉、各有独有提交的仓。</summary>
    public sealed class BranchTopologyFixture : GitFixture
    {
        /// <summary>base 提交 sha（两分支共同祖先）。</summary>
        public string BaseSha { get; private set; }
        /// <summary>side 分支独有提交 sha。</summary>
        public string SideSha { get; private set; }
        /// <summary>main 分支独有提交 sha。</summary>
        public string MainSha { get; private set; }

        /// <summary>建仓：base → side(only-side) → main(only-main)，结束时停在 main。</summary>
        public static BranchTopologyFixture Create(string dir, string gitExe)
        {
            var f = new BranchTopologyFixture();
            f.Init(dir, gitExe);
            f.Require("init -q -b main");
            f.Require("config user.name smoke");
            f.Require("config user.email smoke@local");
            f.Require("config commit.gpgsign false");

            f.WriteAndCommit("a.txt", "v1\n", "base");
            // side 独有提交
            f.NewBranch("side");
            f.WriteAndCommit("b.txt", "only-side\n", "side-only");
            f.SideSha = f.RevParse("HEAD");
            // 回 main 再造一个独有提交
            f.Checkout("main");
            f.WriteAndCommit("c.txt", "only-main\n", "main-only");
            f.MainSha = f.RevParse("main");
            f.BaseSha = f.RevParse("main~1");
            if (string.IsNullOrEmpty(f.SideSha) || string.IsNullOrEmpty(f.MainSha) || string.IsNullOrEmpty(f.BaseSha))
                throw new InvalidOperationException("BranchTopologyFixture rev-parse failed: " + f.LastError);
            return f;
        }

        /// <summary>取任意 revision 的 sha（空 = 失败，stderr 见 LastError）。</summary>
        public string RevParse(string revision)
        {
            var outText = FixtureUtil.RunCliOut(GitExe, "rev-parse " + revision, Dir);
            return (outText ?? string.Empty).Trim();
        }
    }
}
