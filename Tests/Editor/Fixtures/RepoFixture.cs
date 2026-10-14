// 基础仓夹具：init + 关签名 + 身份配置（冒烟测试里重复 20+ 次的 4 行样板）。
// 只负责「建一个干净可提交的仓」；具体形状（提交数、分支、冲突）由子类或调用方继续加。
using System;
using System.IO;

namespace KF.GitUI.Tests
{
    /// <summary>干净的空仓（main 分支 + 测试身份 + 关 gpg 签名）。</summary>
    public sealed class RepoFixture : GitFixture
    {
        /// <summary>分支名（默认 main；老夹具用 master 的传 "master"）。</summary>
        public string Branch { get; private set; } = "main";

        /// <summary>建一个干净空仓。</summary>
        public static RepoFixture Create(string dir, string gitExe, string branch = "main")
        {
            var f = new RepoFixture();
            f.Init(dir, gitExe);
            f.Branch = branch;
            f.Run("init -q -b " + branch);
            f.Run("config user.name smoke");
            f.Run("config user.email smoke@local");
            // 测试仓不签名：宿主机的 commit.gpgsign=true 会让每次提交弹 pinentry
            f.Run("config commit.gpgsign false");
            return f;
        }

        /// <summary>写文件（public：调用方在 seed 提交后继续造工作区改动）。</summary>
        public void WriteFile(string relPath, string content) => Write(relPath, content);

        /// <summary>写文件并提交（一步到位）。</summary>
        public bool WriteAndCommit(string relPath, string content, string message)
        {
            Write(relPath, content);
            return CommitAll(message);
        }

        /// <summary>切分支（git checkout -b）。</summary>
        public bool NewBranch(string name)
        {
            return Run("checkout -q -b " + name);
        }

        /// <summary>切到既有分支。</summary>
        public bool Checkout(string name)
        {
            return Run("checkout -q " + name);
        }
    }
}
