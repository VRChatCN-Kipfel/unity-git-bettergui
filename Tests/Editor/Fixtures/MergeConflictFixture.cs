// merge 冲突夹具：造一个「两侧改同一文件」或「一侧删一侧改」的冲突仓。
// 原实现在测试主体里内联 ~30 行建仓样板（merge3 与 conflict-delete 各一份）。
using System;
using System.IO;

namespace KF.GitUI.Tests
{
    /// <summary>冲突形态。</summary>
    public enum ConflictKind
    {
        /// <summary>两侧改同一文件的同一行（modify/modify → UU）。</summary>
        ModifyModify,
        /// <summary>一侧改内容、另一侧删文件（modify/delete → UD）。</summary>
        ModifyDelete,
    }

    /// <summary>造一个处于 merge 冲突状态的仓。</summary>
    public sealed class MergeConflictFixture : GitFixture
    {
        /// <summary>冲突文件名。</summary>
        public string FileName { get; private set; }

        /// <summary>建仓并 merge 到冲突状态。</summary>
        public static MergeConflictFixture Create(string dir, string gitExe,
            ConflictKind kind, string fileName = "c.txt")
        {
            var f = new MergeConflictFixture();
            f.Init(dir, gitExe);
            // 建仓阶段必须每步成功：git config 在非仓里也返回空 stderr（不报错），
            // 漏了 init 会一路静默到 GitSession.Open 才炸（已踩过一次）。
            f.Require("init -q -b main");
            f.Require("config user.name smoke");
            f.Require("config user.email smoke@local");
            f.Require("config commit.gpgsign false");
            f.Require("config core.autocrlf false");
            f.FileName = fileName;

            if (kind == ConflictKind.ModifyModify)
            {
                f.WriteAndCommit(fileName, "x\nshared\nz\n", "base");
                f.NewBranch("side");
                f.WriteAndCommit(fileName, "x\nSIDE\nz\n", "side-change");
                f.Checkout("main");
                f.WriteAndCommit(fileName, "x\nMAIN\nz\n", "main-change");
            }
            else // ModifyDelete：side 删文件，main 改内容
            {
                f.WriteAndCommit(fileName, "base\n", "base");
                f.NewBranch("side");
                f.Require("rm -q " + fileName);
                f.CommitAll("side-delete");
                f.Checkout("main");
                // 内容须与调用方断言一致（冒烟查 "main edit"）
                f.WriteAndCommit(fileName, "main edit\n", "main-edit");
            }
            return f;
        }

        /// <summary>merge side 到当前分支（预期产生冲突；git 以非零退出表示冲突，属预期）。</summary>
        public void MergeSideExpectConflict()
        {
            Run("merge side");
        }
    }
}
