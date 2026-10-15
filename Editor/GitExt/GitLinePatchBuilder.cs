// 行级 patch 切片（矩阵 D13 / S4-1）：从一个 hunk 里挑指定行生成可 apply 的 patch。
// 这是 JetBrains selective staging 的数据层——UI 只负责告诉它"要哪些行"。
//
// 与 GitPatchBuilder.WriteHunkPatch 的分工：后者整块切（hunk 级），本类按行挑。
// 难点在 git apply 的定位要求：patch 必须带足够上下文，且 @@ 头计数要与实际行数一致
// （少了会 "corrupt patch" / "patch does not apply"）。
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace KF.GitUI
{
    /// <summary>hunk 内一行的归类。</summary>
    public enum PatchLineKind
    {
        Context,   // ' ' 前缀
        Old,       // '-' 前缀（删除行）
        New,       // '+' 前缀（新增行）
        Meta,      // "\ No newline at end of file" 等
    }

    /// <summary>hunk 内单行（含其在 hunk 内的下标，供 UI 勾选用）。</summary>
    public sealed class PatchLine
    {
        public int Index;          // 在 hunk 内的行下标（0 基，含上下文行）
        public PatchLineKind Kind;
        public string Text;        // 去掉前缀后的内容（Meta 行为原样）
        public string Raw;         // 原始行（含前缀）
        public int OldLineNo = -1; // 旧文件行号（Context/Old 有效）
        public int NewLineNo = -1; // 新文件行号（Context/New 有效）

        /// <summary>是否可被用户勾选（变更行；上下文行不可选——选了也没意义）。</summary>
        public bool Selectable => Kind == PatchLineKind.Old || Kind == PatchLineKind.New;
    }

    public static class GitLinePatchBuilder
    {
        /// <summary>默认向两侧各补的上下文行数（git apply 定位所需；与 WriteHunkPatch 的 2 一致）。</summary>
        public const int DefaultContext = 2;

        /// <summary>
        /// 解析 hunk 内全部行（供 UI 建勾选列表）。fileIndex/hunkIndex 语义同
        /// <see cref="GitPatchBuilder.WriteHunkPatch"/>。
        /// </summary>
        public static List<PatchLine> ParseHunkLines(string diffOutput, int fileIndex, int hunkIndex)
        {
            var result = new List<PatchLine>();
            if (string.IsNullOrEmpty(diffOutput)) return result;
            // Windows 上 git 输出可能是 CRLF：Raw 必须归一化为 LF，
            // 否则拼出的 patch 每行都带 \r → git apply 报 corrupt/does not apply
            // （与 GitPatchBuilder.NormalizeLf 同一处理）
            var blockLines = GitPatchBuilder.SplitFileBlocks(diffOutput);
            if (fileIndex < 0 || fileIndex >= blockLines.Count) return result;
            var lines = blockLines[fileIndex].Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

            var start = FindHunkLine(lines, hunkIndex);
            if (start < 0) return result;
            var end = FindHunkEnd(lines, start);

            var (oldStart, newStart) = ParseHunkStarts(lines[start]);
            var oldNo = oldStart;
            var newNo = newStart;
            for (var li = start + 1; li < end; li++)
            {
                var raw = lines[li];
                if (raw.Length == 0) continue;
                var kind = KindOf(raw);
                var pl = new PatchLine
                {
                    Index = li - (start + 1),
                    Kind = kind,
                    Raw = raw,
                    Text = kind == PatchLineKind.Meta ? raw : raw.Substring(1),
                };
                if (kind == PatchLineKind.Context) { pl.OldLineNo = oldNo++; pl.NewLineNo = newNo++; }
                else if (kind == PatchLineKind.Old) { pl.OldLineNo = oldNo++; }
                else if (kind == PatchLineKind.New) { pl.NewLineNo = newNo++; }
                result.Add(pl);
            }
            return result;
        }

        /// <summary>
        /// 从 hunk 里挑 <paramref name="wantedIndices"/>（ParseHunkLines 给出的 Index）
        /// 生成行级 patch 文本（不落盘；调用方可直接喂 git apply --cached）。
        /// 返回 null = 无有效行可挑（全是上下文或索引越界）。
        ///
        /// 勾选语义（JetBrains 的"行勾选"）：用户勾一行的意图是"这处改动"，
        /// 故 Old/New 自动配对——勾 -l3 会自动带上紧随的 +THREE（反之亦然）。
        /// 若调用方显式勾了配对行中的另一个，不会重复纳入（HashSet 天然去重）。
        ///
        /// 上下文策略：每个被挑中的变更行两侧各带最多 <paramref name="context"/> 条相邻
        /// 上下文行；遇到另一个变更行即止（不能把未勾选的差异带进 patch）。
        /// 挑中的行若原本不相邻，会在 patch 里形成多个 @@ 块（git 允许）。
        /// </summary>
        public static string BuildLinePatch(string diffOutput, int fileIndex, int hunkIndex,
            ICollection<int> wantedIndices, int context = DefaultContext)
        {
            if (string.IsNullOrEmpty(diffOutput) || wantedIndices == null || wantedIndices.Count == 0) return null;
            var all = ParseHunkLines(diffOutput, fileIndex, hunkIndex);
            if (all.Count == 0) return null;

            var wanted = new HashSet<int>();
            foreach (var i in wantedIndices) wanted.Add(i);
            // 只保留变更行（上下文行被"选中"时忽略——它不产生差异，选了也没法 apply）
            var realWanted = new HashSet<int>();
            foreach (var pl in all)
            {
                if (!wanted.Contains(pl.Index) || !pl.Selectable) continue;
                realWanted.Add(pl.Index);
                // Old/New 配对：勾一个就连带同一处改动的另一侧（前后都查）
                PairWith(all, pl, +1, realWanted);
                PairWith(all, pl, -1, realWanted);
            }
            if (realWanted.Count == 0) return null;

            // 需要输出的行 = 挑中的变更行 + 其两侧上下文（上下文也按"可输出的旧/新行"算）
            var keep = new HashSet<int>();
            foreach (var idx in realWanted)
            {
                keep.Add(idx);
                for (var c = 1; c <= context; c++)
                {
                    var before = idx - c;
                    if (before >= 0 && all[before].Kind == PatchLineKind.Context) keep.Add(before);
                    else break; // 遇到非上下文即止（不能跨变更行取上下文，那会引入额外差异）
                }
                for (var c = 1; c <= context; c++)
                {
                    var after = idx + c;
                    if (after < all.Count && all[after].Kind == PatchLineKind.Context) keep.Add(after);
                    else break;
                }
            }

            var kept = new List<PatchLine>();
            foreach (var pl in all) if (keep.Contains(pl.Index)) kept.Add(pl);

            // 按连续性切段：不连续处断开成新 @@ 块（git 允许一个 patch 有多个 @@）。
            // 连续性判定（三种都算连续）：
            //   1) 两侧行号都各自 +1（Context↔Context、Context↔Old、Context↔New）
            //   2) Old→New 配对跳转：New 行的 NewLineNo == Old 行的 OldLineNo
            //      （同一处改动的两侧，行号相同——这是 -l3/+THREE 不被切断的关键）
            //   3) 纯 Old→Old / New→New 的连续变更行（多行增删）
            var blocks = new List<List<PatchLine>>();
            var cur = new List<PatchLine>();
            foreach (var pl in kept)
            {
                if (cur.Count > 0)
                {
                    var prev = cur[cur.Count - 1];
                    // 连续性（任一成立即连续）：
                    //  1) 旧侧都编号且 OldLineNo 递增 1（Context→Old、Old→Old、Context→Context）
                    //  2) 新侧都编号且 NewLineNo 递增 1（Context→New、New→New）
                    //  3) Old→New 配对跳转：New 行的 NewLineNo == Old 行的 OldLineNo
                    //     （同一处改动的两侧行号相同——-l3/+THREE 不被切断的关键）
                    var oldStep = prev.OldLineNo >= 0 && pl.OldLineNo >= 0
                        && pl.OldLineNo == prev.OldLineNo + 1;
                    var newStep = prev.NewLineNo >= 0 && pl.NewLineNo >= 0
                        && pl.NewLineNo == prev.NewLineNo + 1;
                    var pairJump = prev.Kind == PatchLineKind.Old && pl.Kind == PatchLineKind.New
                        && pl.NewLineNo == prev.OldLineNo;
                    if (!(oldStep || newStep || pairJump))
                    {
                        blocks.Add(cur);
                        cur = new List<PatchLine>();
                    }
                }
                cur.Add(pl);
            }
            if (cur.Count > 0) blocks.Add(cur);
            if (blocks.Count == 0) return null;

            var sb = new StringBuilder();
            // 文件头（diff --git / index / --- / +++）从原 block 里原样带出
            var blockLines = GitPatchBuilder.SplitFileBlocks(diffOutput)[fileIndex]
                .Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var hunkStart = FindHunkLine(blockLines, hunkIndex);
            for (var li = 0; li < hunkStart; li++)
                sb.Append(blockLines[li]).Append('\n');

            foreach (var b in blocks)
            {
                var oldCount = 0;
                var newCount = 0;
                int? oldStart = null;
                int? newStart = null;
                foreach (var pl in b)
                {
                    if (pl.Kind == PatchLineKind.Context || pl.Kind == PatchLineKind.Old)
                    {
                        oldCount++;
                        if (oldStart == null && pl.OldLineNo > 0) oldStart = pl.OldLineNo;
                    }
                    if (pl.Kind == PatchLineKind.Context || pl.Kind == PatchLineKind.New)
                    {
                        newCount++;
                        if (newStart == null && pl.NewLineNo > 0) newStart = pl.NewLineNo;
                    }
                }
                // 纯新增块（无旧侧行）：git 要求 -0,0；纯删除块同理 +0,0
                if (oldStart == null) oldStart = 0;
                if (newStart == null) newStart = 0;
                sb.Append("@@ -").Append(oldStart.Value).Append(',').Append(oldCount)
                  .Append(" +").Append(newStart.Value).Append(',').Append(newCount).Append(" @@\n");
                foreach (var pl in b) sb.Append(pl.Raw).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>把 pl 在 direction 侧的相邻变更行纳入 wanted（Old↔New 配对，双向）。</summary>
        private static void PairWith(List<PatchLine> all, PatchLine pl, int direction, HashSet<int> wanted)
        {
            var j = pl.Index + direction;
            if (j < 0 || j >= all.Count) return;
            var other = all[j];
            var paired = (pl.Kind == PatchLineKind.Old && other.Kind == PatchLineKind.New)
                || (pl.Kind == PatchLineKind.New && other.Kind == PatchLineKind.Old);
            if (paired) wanted.Add(other.Index);
        }

        private static PatchLineKind KindOf(string raw)
        {
            if (raw.Length == 0) return PatchLineKind.Context;
            switch (raw[0])
            {
                case ' ': return PatchLineKind.Context;
                case '-': return PatchLineKind.Old;
                case '+': return PatchLineKind.New;
                default: return PatchLineKind.Meta;
            }
        }

        private static int FindHunkLine(string[] lines, int hunkIndex)
        {
            for (var li = 0; li < lines.Length; li++)
            {
                if (lines[li].StartsWith("@@ ", StringComparison.Ordinal))
                {
                    if (hunkIndex == 0) return li;
                    hunkIndex--;
                }
            }
            return -1;
        }

        private static int FindHunkEnd(string[] lines, int startLine)
        {
            for (var li = startLine + 1; li < lines.Length; li++)
                if (lines[li].StartsWith("@@ ", StringComparison.Ordinal))
                    return li;
            return lines.Length;
        }

        private static (int, int) ParseHunkStarts(string headerLine)
        {
            try
            {
                var parts = headerLine.Substring(3).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return (0, 0);
                var oldPart = parts[0].Substring(1);
                var newPart = parts[1].Substring(1);
                var oc = oldPart.IndexOf(',');
                var nc = newPart.IndexOf(',');
                var o = int.Parse(oc >= 0 ? oldPart.Substring(0, oc) : oldPart, CultureInfo.InvariantCulture);
                var n = int.Parse(nc >= 0 ? newPart.Substring(0, nc) : newPart, CultureInfo.InvariantCulture);
                return (o, n);
            }
            catch
            {
                return (0, 0);
            }
        }
    }
}
