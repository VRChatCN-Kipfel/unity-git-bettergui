using System;
using System.Collections.Generic;
using System.Text;

namespace KF.GitUI
{
    /// <summary>diff 行类型（unified 语义）。</summary>
    public enum DiffLineKind
    {
        Context,   // 上下文行（" ")
        Old,       // 删除行（"-"）
        New,       // 新增行（"+"）
        HunkHeader // @@ 头（保留供调试/导航，不计入行对）
    }

    /// <summary>unified diff 中的一行（content 不含前缀字符）。</summary>
    public sealed class DiffLine
    {
        public DiffLineKind Kind;
        public string Content;
        /// <summary>该行在文件中的行号（Context/Old = 旧文件行号；New = 新文件行号；-1=无法确定）。</summary>
        public int LineNumber = -1;

        public bool IsChange => Kind == DiffLineKind.Old || Kind == DiffLineKind.New;

        public override string ToString()
        {
            char p = Kind == DiffLineKind.Old ? '-' : Kind == DiffLineKind.New ? '+' : ' ';
            return p + Content;
        }
    }

    /// <summary>单个 hunk：@@ -a,b +c,d @@ 及其中所有行。</summary>
    public sealed class DiffHunk
    {
        public int OldStart;
        public int OldCount;
        public int NewStart;
        public int NewCount;
        public List<DiffLine> Lines = new List<DiffLine>();
    }

    /// <summary>单个文件变更：diff --git 段。</summary>
    public sealed class DiffFile
    {
        public string OldPath = string.Empty; // a/ 侧（/dev/null 时为空）
        public string NewPath = string.Empty; // b/ 侧
        public bool IsNew;    // 新增文件（old=/dev/null）
        public bool IsDeleted; // 删除文件（new=/dev/null）
        public bool IsBinary; // Binary files ... differ
        public List<DiffHunk> Hunks = new List<DiffHunk>();
    }

    /// <summary>
    /// git unified diff 文本解析器（解析 git diff --no-ext-diff 输出）。
    /// 支持：diff --git 头 / index / --- / +++ / new|deleted file mode / rename from-to /
    /// /dev/null 标记 / @@ -l,c +l,c @@（c 省略=1）/ 行前缀 ' '-'+' / "\ No newline" 标记 / Binary 行。
    /// 不做词级处理；行对（Old↔New）消费由调用方负责（WordDiff 输入）。
    /// </summary>
    public static class UnifiedDiffParser
    {
        public static List<DiffFile> Parse(string output)
        {
            var files = new List<DiffFile>();
            if (string.IsNullOrEmpty(output)) return files;

            DiffFile cur = null;
            DiffHunk curHunk = null;
            int oldLineNo = -1, newLineNo = -1; // hunk 内游标（解析过的旧/新行计数）

            using (var reader = new System.IO.StringReader(output))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.StartsWith("diff --git ", StringComparison.Ordinal))
                    {
                        cur = new DiffFile();
                        files.Add(cur);
                        curHunk = null;
                        oldLineNo = newLineNo = -1;
                        continue;
                    }
                    if (cur == null) continue; // 头之前（索引/校验和等）忽略

                    // hunk 头（在任何文件头/行处理之前判定：curHunk 为 null 时也可能出现 @@）
                    if (line.StartsWith("@@ ", StringComparison.Ordinal))
                    {
                        curHunk = ParseHunkHeader(line);
                        if (curHunk != null)
                        {
                            cur.Hunks.Add(curHunk);
                            oldLineNo = curHunk.OldStart;
                            newLineNo = curHunk.NewStart;
                        }
                        continue;
                    }

                    if (curHunk == null)
                    {
                        if (line.StartsWith("--- ", StringComparison.Ordinal))
                        {
                            cur.OldPath = StripSidePrefix(line.Substring(4));
                            if (cur.OldPath == "/dev/null") { cur.IsNew = true; cur.OldPath = string.Empty; }
                        }
                        else if (line.StartsWith("+++ ", StringComparison.Ordinal))
                        {
                            cur.NewPath = StripSidePrefix(line.Substring(4));
                            if (cur.NewPath == "/dev/null") { cur.IsDeleted = true; cur.NewPath = string.Empty; }
                        }
                        else if (line.StartsWith("Binary files", StringComparison.Ordinal)
                                 || line.StartsWith("Binary file", StringComparison.Ordinal))
                        {
                            cur.IsBinary = true;
                        }
                        // index / new file mode / deleted file mode / rename from / rename to / similarity 直接忽略
                        continue;
                    }

                    // hunk 体内
                    if (curHunk == null) continue;

                    if (line.StartsWith("\\", StringComparison.Ordinal))
                    {
                        // "\ No newline at end of file"：把上一行的 LineNumber 标记为文件尾（无后继换行）。
                        if (curHunk.Lines.Count > 0)
                            curHunk.Lines[curHunk.Lines.Count - 1].LineNumber = -2; // -2 = 无尾换行
                        continue;
                    }

                    var kind = line.Length > 0 ? line[0] : ' ';
                    var content = line.Length > 1 ? line.Substring(1) : string.Empty;
                    DiffLine dl;
                    switch (kind)
                    {
                        case '-':
                            dl = new DiffLine { Kind = DiffLineKind.Old, Content = content, LineNumber = oldLineNo };
                            oldLineNo++;
                            break;
                        case '+':
                            dl = new DiffLine { Kind = DiffLineKind.New, Content = content, LineNumber = newLineNo };
                            newLineNo++;
                            break;
                        default:
                            dl = new DiffLine { Kind = DiffLineKind.Context, Content = content, LineNumber = oldLineNo };
                            oldLineNo++;
                            newLineNo++;
                            break;
                    }
                    curHunk.Lines.Add(dl);
                }
            }
            return files;
        }

        /// <summary>解析 @@ -l,c +l,c @@；返回 null 表示格式异常（容错跳过）。</summary>
        public static DiffHunk ParseHunkHeader(string line)
        {
            try
            {
                // @@ -12,3 +5,1 @@ optional section heading
                var parts = line.Substring(3).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) return null;
                var oldPart = parts[0].Substring(1); // 去 '-'
                var newPart = parts[1].Substring(1); // 去 '+'
                int oldStart = 1, oldCount = 1;
                int newStart = 1, newCount = 1;
                var comma = oldPart.IndexOf(',');
                if (comma >= 0)
                {
                    oldStart = ParseRangeStart(oldPart, comma);
                    oldCount = ParseRangeCount(oldPart, comma);
                }
                else { oldStart = ParseRangeStart(oldPart, -1); }
                comma = newPart.IndexOf(',');
                if (comma >= 0)
                {
                    newStart = ParseRangeStart(newPart, comma);
                    newCount = ParseRangeCount(newPart, comma);
                }
                else { newStart = ParseRangeStart(newPart, -1); }

                return new DiffHunk
                {
                    OldStart = oldStart, OldCount = oldCount,
                    NewStart = newStart, NewCount = newCount
                };
            }
            catch
            {
                return null;
            }
        }

        private static int ParseRangeStart(string s, int commaIndex)
        {
            if (commaIndex >= 0) s = s.Substring(0, commaIndex);
            return int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static int ParseRangeCount(string s, int commaIndex)
        {
            // 注意 0 计数：new 侧 "+,0" 表示删除整个文件内容
            var tail = s.Substring(commaIndex + 1);
            return int.Parse(tail, System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>剥 git diff 的 a//b/ 侧前缀（---/+++ 行）。/dev/null 保持原样。</summary>
        private static string StripSidePrefix(string p)
        {
            if (string.IsNullOrEmpty(p)) return p;
            p = UnquotePath(p);
            if (p.Length > 2 && (p[0] == 'a' || p[0] == 'b') && p[1] == '/')
                return p.Substring(2);
            return p;
        }

        /// <summary>去统一 diff 路径的引号（git 对含特殊字符路径加双引号 + C 风格转义）。</summary>
        private static string UnquotePath(string p)
        {
            if (string.IsNullOrEmpty(p)) return p;
            if (p.Length >= 2 && p[0] == '"' && p[p.Length - 1] == '"')
            {
                var sb = new StringBuilder();
                var inner = p.Substring(1, p.Length - 2);
                for (var i = 0; i < inner.Length; i++)
                {
                    if (inner[i] == '\\' && i + 1 < inner.Length)
                    {
                        i++;
                        char c = inner[i];
                        switch (c)
                        {
                            case 'n': sb.Append('\n'); break;
                            case 't': sb.Append('\t'); break;
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            default: sb.Append(c); break;
                        }
                    }
                    else sb.Append(inner[i]);
                }
                return sb.ToString();
            }
            return p;
        }
    }

    /// <summary>
    /// hunk 内变更行配对（词级高亮输入）：把 Old 行与 New 行按出现顺序一一配对。
    /// 语义（unified 默认）：同一 hunk 内 "-" 与 "+" 行的【第 i 个 "--" 与第 i 个 "+"】配对。
    /// 数量不等时剩余行单独输出（无配对；渲染时整行染色）。
    /// 注意：git 对"替换"输出为若干 - 行后跟若干 + 行，配对按序即可；对纯增/纯删（无对侧行）正确降级。
    /// </summary>
    /// <summary>diff 视图模式（S2-6：unified 单栏 / side-by-side 并排；S4-3：三栏）。</summary>
    public enum DiffViewMode
    {
        Unified,
        SideBySide,
        ThreeWay,
    }

    /// <summary>
    /// 并排视图的一行：左=旧侧（可为 null=纯新增），右=新侧（可为 null=纯删除）。
    /// 上下文行两侧同内容（Old/New 均非 null 且 HasPair）。
    /// 头行（文件/hunk）左置、右侧 null——它们不属于对齐语义（S2-6）。
    /// </summary>
    public sealed class SideBySideRow
    {
        public DiffRowKind Kind;
        public DiffLine Old;
        public DiffLine New;
        public string OldText = string.Empty;   // 已转义 rich text（Old 非空时有效）
        public string NewText = string.Empty;
        public int HunkIndex = -1;
        public int FileIndex = -1;
        public string FilePath = string.Empty;
    }

    /// <summary>
    /// 三栏 diff 的一行（D3 / S4-3；JetBrains ThreesideTextDiffViewerEx）。
    /// 三列：Head=提交版、Staged=索引版、Local=工作区版。
    /// 内容字段用原始文本（非 RichText）——三栏不做词级高亮（JetBrains 三栏也不做），
    /// rizione 由 DiffViewer 统一转义。三侧 null 表示该版本在此处无对应行。
    /// </summary>
    public sealed class ThreeWayRow
    {
        public DiffRowKind Kind;
        /// <summary>HEAD 版内容（null = 该行在 HEAD 里不存在）。</summary>
        public string Head;
        /// <summary>索引版内容（null = 不存在）。</summary>
        public string Staged;
        /// <summary>工作区版内容（null = 不存在）。</summary>
        public string Local;
        public int HeadLineNo = -1;
        public int StagedLineNo = -1;
        public int LocalLineNo = -1;
        public int HunkIndex = -1;
        public int FileIndex = -1;
        public string FilePath = string.Empty;

        /// <summary>HEAD 与索引是否不同（该行走"暂存/取消暂存"操作面）。</summary>
        public bool TouchesStaged => Head != null && Staged != null && !string.Equals(Head, Staged, System.StringComparison.Ordinal);
        /// <summary>索引与工作区是否不同（该行走"暂存/撤销"操作面）。</summary>
        public bool TouchesLocal => Staged != null && Local != null && !string.Equals(Staged, Local, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// unified <see cref="DiffRow"/> 序列 → 三栏行序列（D3，纯函数，零 UI）。
    ///
    /// 坐标系（关键，勿混）：
    ///   <paramref name="stagedRows"/> 的 OldLineNo = HEAD 行号，NewLineNo = 索引行号
    ///   <paramref name="localRows"/>  的 OldLineNo = 索引行号，NewLineNo = 工作区行号
    /// 即：HEAD→索引 的差异由 stagedRows 表达，索引→工作区 的差异由 localRows 表达。
    ///
    /// 行对齐以 **索引行号** 为公共轴（两个 diff 唯一共享的坐标系）。
    /// 某侧无改动时该侧取相邻版本的同一内容（故"未暂存改动"时
    /// Head == Staged，"未本地改动"时 Staged == Local）——这既是视觉需要，
    /// 也是判断 TouchesStaged/TouchesLocal 的前提。
    /// </summary>
    public static class ThreeWayRows
    {
        public static List<ThreeWayRow> Build(List<DiffRow> stagedRows, List<DiffRow> localRows)
        {
            var result = new List<ThreeWayRow>();
            if (stagedRows == null && localRows == null) return result;

            // 1) stagedRows：HEAD 行号 → 行；索引行号 → 行
            var stagedByOld = Map(stagedRows, useNew: false);
            var stagedByNew = Map(stagedRows, useNew: true);
            // 2) localRows：索引行号 → 行；工作区行号 → 行
            var localByOld = Map(localRows, useNew: false);
            var localByNew = Map(localRows, useNew: true);

            // 3) 公共轴 = 两个 diff 各自的新侧行号（都落在"索引坐标系"）
            var axis = new SortedSet<int>(stagedByNew.Keys);
            axis.UnionWith(localByOld.Keys);

            foreach (var idx in axis)
            {
                stagedByNew.TryGetValue(idx, out var sNew);
                localByOld.TryGetValue(idx, out var lOld);
                localByNew.TryGetValue(idx, out var lNew);
                stagedByOld.TryGetValue(idx, out var sOld);

                var row = new ThreeWayRow { Kind = DiffRowKind.Context };
                // 索引侧：staged diff 的新侧优先；否则 local diff 的旧侧（未暂存改动时索引=HEAD）
                if (sNew != null) { row.Staged = Content(sNew); row.StagedLineNo = idx; }
                else if (lOld != null) { row.Staged = Content(lOld); row.StagedLineNo = lOld.OldLineNo; }
                // HEAD 侧：staged diff 的旧侧；
                if (sOld != null) { row.Head = Content(sOld); row.HeadLineNo = sOld.OldLineNo; }
                else if (lOld != null) { row.Head = Content(lOld); row.HeadLineNo = lOld.OldLineNo; }
                // 工作区侧：local diff 的新侧；无 local diff / 该行未涉及 local 改动时，
                // 工作区内容 = 索引内容（本地列与索引列重合——这正是"无未暂存改动"的体现）
                if (lNew != null) { row.Local = Content(lNew); row.LocalLineNo = lNew.NewLineNo; }
                else if (row.Staged != null) { row.Local = row.Staged; row.LocalLineNo = row.StagedLineNo; }

                if (row.Head == null && row.Staged == null && row.Local == null) continue;
                result.Add(row);
            }
            return result;
        }

        /// <summary>按行号索引 diff 行（useNew=false 取 OldLineNo，否则 NewLineNo）。</summary>
        private static SortedDictionary<int, DiffRow> Map(List<DiffRow> rows, bool useNew)
        {
            var map = new SortedDictionary<int, DiffRow>();
            if (rows == null) return map;
            foreach (var r in rows)
            {
                var no = useNew ? r.NewLineNo : r.OldLineNo;
                if (no > 0) map[no] = r;
            }
            return map;
        }

        /// <summary>取该行的纯文本内容（剥掉 RichText 的转义/词级标签代价高，这里只取行文本）。</summary>
        private static string Content(DiffRow r)
        {
            // DiffRow 只有 RichText（已转义 + 词级标签）。三栏不比对标签，
            // 只比对本行文本是否变化，故用 RichText 作为"内容指纹"是够的
            // （同一行的两侧标签差异恰是词级改动的体现，正是我们要的"不同"判定）。
            return r.RichText;
        }
    }

    public static class SideBySideRows
    {
        /// <summary>
        /// unified <see cref="DiffRow"/> 序列 → 并排行序列（S2-6，纯函数，零 UI）。
        /// 算法：按 hunk 分组 old/new 行，组内用 HunkLinePairing.Pair 的顺序语义回填
        /// （olds/news 按出现序同序配对，数量不等时末尾单边行对侧为 null）。
        /// 上下文/头/折叠行逐行平移（头行右置空）。
        /// </summary>
        public static List<SideBySideRow> Build(List<DiffRow> unifiedRows)
        {
            var result = new List<SideBySideRow>();
            if (unifiedRows == null) return result;

            // 就地配对：遇 Old 行先按 hunk 挂起，遇 New 行时若同 hunk 有挂起的 Old
            // 则与之配成一行产出；单边行在挂起清空点（遇到非变更行 / 连续 Old / 结束时）
            // 各自单独产出。diff 原文序通常是先 - 后 +，但纯增/纯删时只有单侧行。
            var pendingOld = new Dictionary<int, DiffRow>();
            foreach (var r in unifiedRows)
            {
                if (r.Kind == DiffRowKind.Old)
                {
                    // 一个 Old 挂起点只存一个；若已有挂起（连续多个 - 行），先把旧的单独产出
                    if (pendingOld.TryGetValue(r.HunkIndex, out var prev) && prev != null)
                        result.Add(MakeSingle(prev, DiffRowKind.Old, prev.OldLineNo));
                    pendingOld[r.HunkIndex] = r;
                    continue;
                }
                if (r.Kind == DiffRowKind.New)
                {
                    if (pendingOld.TryGetValue(r.HunkIndex, out var oldRow) && oldRow != null)
                    {
                        result.Add(MakePair(oldRow, r));
                        pendingOld[r.HunkIndex] = null;
                    }
                    else
                    {
                        result.Add(MakeSingle(r, DiffRowKind.New, r.NewLineNo));
                    }
                    continue;
                }
                // 遇到非变更行：该 hunk 的挂起 Old 已无对侧，先单独产出。
                // 用 Keys 快照：循环内要给 pendingOld 赋值，直接遍历会抛
                // 「Collection was modified」
                foreach (var key in new List<int>(pendingOld.Keys))
                {
                    var pending = pendingOld[key];
                    if (pending != null)
                    {
                        result.Add(MakeSingle(pending, DiffRowKind.Old, pending.OldLineNo));
                        pendingOld[key] = null;
                    }
                }

                result.Add(new SideBySideRow
                {
                    Kind = r.Kind,
                    OldText = r.RichText,
                    NewText = r.Kind == DiffRowKind.Context ? r.RichText : string.Empty,
                    Old = r.Kind == DiffRowKind.Context
                        ? new DiffLine { Kind = DiffLineKind.Context, Content = r.RichText, LineNumber = r.OldLineNo } : null,
                    New = r.Kind == DiffRowKind.Context
                        ? new DiffLine { Kind = DiffLineKind.Context, Content = r.RichText, LineNumber = r.NewLineNo } : null,
                    HunkIndex = r.HunkIndex, FileIndex = r.FileIndex, FilePath = r.FilePath,
                });
            }

            // 文末兜底：仍有挂起的 Old（diff 以纯删除结尾）→ 单独产出
            foreach (var kv in pendingOld)
            {
                if (kv.Value != null)
                    result.Add(MakeSingle(kv.Value, DiffRowKind.Old, kv.Value.OldLineNo));
            }
            return result;
        }

        private static SideBySideRow MakePair(DiffRow oldRow, DiffRow newRow)
        {
            return new SideBySideRow
            {
                Kind = DiffRowKind.New,   // 两侧齐备 = 变更行（供导航/底色）
                Old = new DiffLine { Kind = DiffLineKind.Old, Content = oldRow.RichText, LineNumber = oldRow.OldLineNo },
                New = new DiffLine { Kind = DiffLineKind.New, Content = newRow.RichText, LineNumber = newRow.NewLineNo },
                OldText = oldRow.RichText,
                NewText = newRow.RichText,
                HunkIndex = oldRow.HunkIndex, FileIndex = oldRow.FileIndex, FilePath = oldRow.FilePath,
            };
        }

        private static SideBySideRow MakeSingle(DiffRow row, DiffRowKind kind, int lineNo)
        {
            var isOld = kind == DiffRowKind.Old;
            return new SideBySideRow
            {
                Kind = kind,
                Old = isOld ? new DiffLine { Kind = DiffLineKind.Old, Content = row.RichText, LineNumber = lineNo } : null,
                New = !isOld ? new DiffLine { Kind = DiffLineKind.New, Content = row.RichText, LineNumber = lineNo } : null,
                OldText = isOld ? row.RichText : string.Empty,
                NewText = !isOld ? row.RichText : string.Empty,
                HunkIndex = row.HunkIndex, FileIndex = row.FileIndex, FilePath = row.FilePath,
            };
        }
    }

    public static class HunkLinePairing
    {
        public sealed class LinePair
        {
            public DiffLine Old; // 可为 null（纯新增）
            public DiffLine New; // 可为 null（纯删除）
            public bool HasPair => Old != null && New != null;
        }

        public static List<LinePair> Pair(DiffHunk hunk)
        {
            var result = new List<LinePair>();
            if (hunk == null) return result;

            // 提取 -/+ 行序列（保持顺序）
            var olds = new List<DiffLine>();
            var news = new List<DiffLine>();
            foreach (var l in hunk.Lines)
            {
                if (l.Kind == DiffLineKind.Old) olds.Add(l);
                else if (l.Kind == DiffLineKind.New) news.Add(l);
            }

            int n = Math.Max(olds.Count, news.Count);
            for (var i = 0; i < n; i++)
                result.Add(new LinePair
                {
                    Old = i < olds.Count ? olds[i] : null,
                    New = i < news.Count ? news[i] : null
                });
            return result;
        }

        /// <summary>纯配对（去掉无对侧的单边行）：供词级高亮（只处理 HasPair）。</summary>
        public static List<LinePair> PairAligned(DiffHunk hunk)
        {
            var all = Pair(hunk);
            var aligned = new List<LinePair>();
            foreach (var p in all)
                if (p.HasPair)
                    aligned.Add(p);
            return aligned;
        }
    }
}