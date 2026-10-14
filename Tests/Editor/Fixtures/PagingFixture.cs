// 分页夹具（P2-b）：建一个有 N 个线性提交的仓，用于验证「加载更早历史」。
// 原实现在测试主体里内联建 260 次提交（39 行样板），抽到此处。
using System;
using System.IO;

namespace KF.GitUI.Tests
{
    /// <summary>N 个线性提交的仓（每提交改一次 t.txt），用于分页断言。</summary>
    public sealed class PagingFixture : GitFixture
    {
        /// <summary>实际建成的提交数。</summary>
        public int CommitCount { get; private set; }

        /// <summary>建仓并提交 <paramref name="count"/> 次。</summary>
        public static PagingFixture Create(string dir, string gitExe, int count)
        {
            var f = new PagingFixture();
            f.Create(dir, gitExe);
            f.InitMain();
            for (var i = 1; i <= count; i++)
            {
                f.Write("t.txt", "line " + i + "\n");
                if (!f.CommitAll("p" + i))
                    throw new InvalidOperationException("PagingFixture commit failed: " + f.LastError);
            }
            f.CommitCount = count;
            return f;
        }
    }
}
