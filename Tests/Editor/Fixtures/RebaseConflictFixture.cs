// rebase 冲突夹具：main 与 topic 改同一行 → rebase 必冲突。
// 原实现在测试主体里内联建仓（含二次 rebase/continue 的解决流程留在调用方）。
using System;
using System.IO;

namespace KF.GitUI.Tests
{
    /// <summary>main/topic 同行使 rebase 必然冲突的仓。</summary>
    public sealed class RebaseConflictFixture : GitFixture
    {
        /// <summary>文件名（默认 f.txt）。</summary>
        public string FileName { get; private set; }

        /// <summary>建仓：base → topic(topic-change) → main(main-change)，结束时停在 main。</summary>
        public static RebaseConflictFixture Create(string dir, string gitExe, string fileName = "f.txt")
        {
            var f = new RebaseConflictFixture();
            f.Init(dir, gitExe);
            f.FileName = fileName;
            f.Require("init -q -b main");
            f.Require("config user.name smoke");
            f.Require("config user.email smoke@local");
            f.Require("config commit.gpgsign false");
            f.Require("config core.autocrlf false");

            f.WriteAndCommit(fileName, "a\nb\nc\n", "base");
            // topic 改中间行
            f.NewBranch("topic");
            f.WriteAndCommit(fileName, "a\nTOPIC\nc\n", "topic-change");
            // 回 main 改同一行 → 与 topic 冲突
            f.Checkout("main");
            f.WriteAndCommit(fileName, "a\nMAIN\nc\n", "main-change");
            return f;
        }
    }
}
