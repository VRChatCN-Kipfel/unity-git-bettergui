using System.Collections.Generic;
using System.Linq;

namespace KF.GitUI
{
    /// <summary>refs 在日志表格里的分组顺序（S3-1 / 矩阵 L14：JetBrains log/GitRefManager.kt:93-132）。</summary>
    public enum RefGroup
    {
        /// <summary>当前 HEAD / 当前分支。</summary>
        Head,
        /// <summary>当前分支的 tracked 分支（本地 + 对应 remote 合并显示）。</summary>
        Tracked,
        /// <summary>其他本地分支。</summary>
        Local,
        /// <summary>远程分支。</summary>
        Remote,
        /// <summary>标签。</summary>
        Tag,
    }

    /// <summary>
    /// refs 分组与排序（S3-1，纯函数零 UI）。
    /// JetBrains groupForTable（GitRefManager.kt:93-132）语义：
    /// HEAD/当前分支优先 → 当前分支的 tracked → 其他本地 → 远程 → 标签；
    /// 同组内按名称字典序；detached HEAD 时自己成组。
    /// </summary>
    public static class RefGrouping
    {
        public sealed class Grouped
        {
            public RefGroup Group;
            public List<GitSession.GitRefInfo> Refs = new List<GitSession.GitRefInfo>();
        }

        /// <summary>把一个提交上的 refs 分成有序组（只含非空组，顺序即显示顺序）。</summary>
        public static List<Grouped> GroupForTable(IReadOnlyList<GitSession.GitRefInfo> refs)
        {
            var result = new List<Grouped>();
            if (refs == null || refs.Count == 0) return result;

            foreach (var g in new[]
            {
                RefGroup.Head, RefGroup.Tracked, RefGroup.Local, RefGroup.Remote, RefGroup.Tag,
            })
            {
                var list = refs.Where(r => GroupOf(r) == g)
                    .OrderBy(r => r.DisplayName ?? string.Empty, System.StringComparer.Ordinal)
                    .ToList();
                if (list.Count > 0) result.Add(new Grouped { Group = g, Refs = list });
            }
            return result;
        }

        /// <summary>
        /// 单个 ref 的归属组。tracked = 带 Upstream 且不是 remote 本身
        /// （JetBrains 把「本地分支 + 其上游」视为一组便于阅读）。
        /// </summary>
        public static RefGroup GroupOf(GitSession.GitRefInfo r)
        {
            if (r == null) return RefGroup.Tag;
            if (r.Type == GitSession.RefType.Head || r.IsCurrentHead) return RefGroup.Head;
            if (r.Type == GitSession.RefType.Tag) return RefGroup.Tag;
            if (r.Type == GitSession.RefType.Remote) return RefGroup.Remote;
            if (!string.IsNullOrEmpty(r.Upstream)) return RefGroup.Tracked;
            return RefGroup.Local;
        }

        /// <summary>
        /// 名称截断（S3-1 / 矩阵 L15：JetBrains LabelPainter.java:162-173）。
        /// 超过 <paramref name="maxChars"/> 时保留头部尾部各若干字符，中间以省略号代替；
        /// 截断后追加 "…" 以便用户辨识。完整名称仍应放在 tooltip 上（由调用方负责）。
        /// </summary>
        public static string TruncateName(string name, int maxChars)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            if (maxChars < 3) return name;
            if (name.Length <= maxChars) return name;
            // 头部留得多、尾部留得少：分支名差异常在尾部（feature/xxx-A vs -B）
            var headLen = maxChars - 4;
            var tailLen = 3;
            while (headLen + tailLen + 1 > maxChars && tailLen > 1) tailLen--;
            var head = name.Substring(0, headLen);
            var tail = name.Substring(name.Length - tailLen);
            return head + "…" + tail;
        }
    }
}
