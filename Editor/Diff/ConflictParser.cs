using System.Collections.Generic;

namespace KF.GitUI
{
    /// <summary>单个冲突块的类型（S2-7：Merge3 逐块接受的前提）。</summary>
    public enum ConflictSectionKind
    {
        /// <summary>冲突交界之外的内容（两侧一致，无标记）。</summary>
        Normal,
        /// <summary>冲突块：含 ours / base / theirs 三段文本。</summary>
        Conflict,
        /// <summary>diff3 风格的 base 段（无 base 时为空）。</summary>
        Base,
    }

    /// <summary>
    /// 冲突文件解析为「普通段 + 冲突块」序列（S2-7，纯函数零 UI）。
    /// 支持两种输入形态：
    ///   1. 工作区文件内容（含 &lt;&lt;&lt;&lt;&lt;&lt;&lt; / ======= / &gt;&gt;&gt;&gt;&gt;&gt;&gt; 标记）
    ///   2. `git checkout --conflict=merge` 的两段式（无 base 标记）
    /// diff3 风格（`|||||||` 后的 base 段）也支持。
    /// 标记行本身不产内容——它们只用于分段。
    /// </summary>
    public static class ConflictParser
    {
        public const string OursMarker = "<<<<<<<";
        public const string BaseMarker = "|||||||";
        public const string SepMarker = "=======";
        public const string TheirsMarker = ">>>>>>>";

        public sealed class Section
        {
            public ConflictSectionKind Kind;
            public List<string> Lines = new List<string>();
            /// <summary>冲突块的 ours 侧行（Kind=Conflict 时有效）。</summary>
            public List<string> Ours = new List<string>();
            /// <summary>冲突块的 base 侧行（diff3；无 base 时为空列表）。</summary>
            public List<string> Base = new List<string>();
            /// <summary>冲突块的 theirs 侧行（Kind=Conflict 时有效）。</summary>
            public List<string> Theirs = new List<string>();
            /// <summary> ours/theirs 的标记后缀名（如 "HEAD" / "feature"）。</summary>
            public string OursLabel = string.Empty;
            public string TheirsLabel = string.Empty;
        }

        /// <summary>解析含冲突标记的文本。输入无标记时返回单个 Normal 段。</summary>
        public static List<Section> Parse(string text)
        {
            var result = new List<Section>();
            if (string.IsNullOrEmpty(text)) return result;

            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            // 末行若为空（结尾换行产生）则丢弃，避免多出一个空 Normal 行
            if (lines.Length > 0 && lines[lines.Length - 1].Length == 0)
                lines = lines[0..^1];

            var i = 0;
            while (i < lines.Length)
            {
                var line = lines[i];
                if (line.StartsWith(OursMarker, System.StringComparison.Ordinal))
                {
                    var sec = new Section { Kind = ConflictSectionKind.Conflict };
                    sec.OursLabel = line.Length > OursMarker.Length ? line.Substring(OursMarker.Length).Trim() : string.Empty;
                    i++;
                    // ours 段
                    while (i < lines.Length && !IsMarker(lines[i]))
                        sec.Ours.Add(lines[i++]);
                    // 可选 base 段（diff3）
                    if (i < lines.Length && lines[i].StartsWith(BaseMarker, System.StringComparison.Ordinal))
                    {
                        i++;
                        while (i < lines.Length && !IsMarker(lines[i]))
                            sec.Base.Add(lines[i++]);
                    }
                    // theirs 段（======= 之后）
                    if (i < lines.Length && lines[i].StartsWith(SepMarker, System.StringComparison.Ordinal)) i++;
                    while (i < lines.Length && !lines[i].StartsWith(TheirsMarker, System.StringComparison.Ordinal))
                        sec.Theirs.Add(lines[i++]);
                    if (i < lines.Length) // 跳过 >>>>>>>
                    {
                        var t = lines[i];
                        sec.TheirsLabel = t.Length > TheirsMarker.Length ? t.Substring(TheirsMarker.Length).Trim() : string.Empty;
                        i++;
                    }
                    result.Add(sec);
                    continue;
                }

                // 普通段：累积到下一个 &lt;&lt;&lt;&lt;&lt;&lt;&lt; 或结尾
                var normal = new Section { Kind = ConflictSectionKind.Normal };
                while (i < lines.Length && !lines[i].StartsWith(OursMarker, System.StringComparison.Ordinal))
                    normal.Lines.Add(lines[i++]);
                if (normal.Lines.Count > 0 || result.Count == 0)
                    result.Add(normal);
            }
            return result;
        }

        private static bool IsMarker(string line)
        {
            return line.StartsWith(BaseMarker, System.StringComparison.Ordinal)
                || line.StartsWith(SepMarker, System.StringComparison.Ordinal)
                || line.StartsWith(TheirsMarker, System.StringComparison.Ordinal);
        }

        /// <summary>文本是否含冲突标记（快速判定，避免全量解析）。</summary>
        public static bool HasConflict(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.Contains(OursMarker) && text.Contains(TheirsMarker);
        }

        /// <summary>
        /// 取解决后的整文件文本（S2-7：逐块 Accept 后写回工作区）。
        /// choices[i] 对应 Parse 结果中第 i 个 Conflict 段的取值：
        ///   Ours / Theirs / Base（diff3 有 base 时）。
        /// </summary>
        public static string Resolve(List<Section> sections, IReadOnlyList<ConflictSide> choices)
        {
            if (sections == null) return string.Empty;
            var sb = new System.Text.StringBuilder();
            var conflictIdx = 0;
            foreach (var s in sections)
            {
                switch (s.Kind)
                {
                    case ConflictSectionKind.Normal:
                        foreach (var l in s.Lines) sb.Append(l).Append('\n');
                        break;
                    case ConflictSectionKind.Conflict:
                    {
                        var choice = choices != null && conflictIdx < choices.Count
                            ? choices[conflictIdx]
                            : ConflictSide.Ours;
                        conflictIdx++;
                        List<string> picked;
                        switch (choice)
                        {
                            case ConflictSide.Theirs: picked = s.Theirs; break;
                            case ConflictSide.Base: picked = s.Base; break;
                            default: picked = s.Ours; break;
                        }
                        foreach (var l in picked) sb.Append(l).Append('\n');
                        break;
                    }
                }
            }
            return sb.ToString();
        }
    }

    /// <summary>冲突块的解决选项（S2-7）。</summary>
    public enum ConflictSide
    {
        Ours,
        Theirs,
        Base,
    }
}
