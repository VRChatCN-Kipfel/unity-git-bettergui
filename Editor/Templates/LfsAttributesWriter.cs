using System;
using System.IO;
using System.Text;

namespace KF.GitUI
{
    /// <summary>
    /// .gitattributes 读写工具（平行于 GitIgnoreWriter，LF + 无 BOM）。
    /// 只管"文件层面"：归一化 / 计数 / 追加。git 层面的 <c>lfs track</c>
    /// 由 GitLfsTrackTask 负责（F6-b 批次），二者不混。
    /// </summary>
    public static class LfsAttributesWriter
    {
        /// <summary>属性文件相对项目根的名字。</summary>
        public const string AttributesFileName = ".gitattributes";

        /// <summary>归一化：CRLF/CR → LF；空行收起；末尾恰好一个换行。</summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var lf = text.Replace("\r\n", "\n").Replace('\r', '\n');
            var lines = lf.Split('\n');
            var sb = new StringBuilder();
            foreach (var raw in lines)
            {
                var line = raw.TrimEnd();
                if (line.Length == 0) continue;         // 折叠空行（模板不靠空行分组）
                sb.Append(line).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>跟踪模式条数（注释 '#'/'!' 与空行不计）。</summary>
        public static int CountPatterns(string content)
        {
            if (string.IsNullOrEmpty(content)) return 0;
            var count = 0;
            foreach (var raw in content.Split('\n'))
            {
                var t = raw.Trim();
                if (t.Length == 0) continue;
                if (t[0] == '#' || t[0] == '!') continue;
                count++;
            }
            return count;
        }

        /// <summary>
        /// 把模板正文追加进目标 .gitattributes（幂等：已在文件中的行不重复追加）。
        /// 返回 (是否写盘, 追加条数, 错误)。错误非空即未写盘。
        /// </summary>
        public static bool AppendPatterns(string targetPath, string templateContent,
            out int appended, out string error)
        {
            appended = 0;
            error = null;
            if (string.IsNullOrEmpty(targetPath))
            {
                error = "target path is empty";
                return false;
            }
            var body = Normalize(templateContent ?? string.Empty);
            if (body.Length == 0)
            {
                error = "template has no pattern";
                return false;
            }

            try
            {
                var existing = File.Exists(targetPath)
                    ? Normalize(File.ReadAllText(targetPath))
                    : string.Empty;
                var existingSet = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                foreach (var raw in existing.Split('\n'))
                {
                    var t = raw.Trim();
                    if (t.Length > 0) existingSet.Add(t);
                }

                var sb = new StringBuilder();
                if (existing.Length > 0) sb.Append(existing); // Normalize 已保证末尾换行
                foreach (var raw in body.Split('\n'))
                {
                    var t = raw.Trim();
                    if (t.Length == 0) continue;
                    if (!existingSet.Add(t)) continue;      // 已存在 → 跳过（幂等）
                    sb.Append(t).Append('\n');
                    appended++;
                }
                if (appended == 0) return false;             // 什么都没加 → 不写盘

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath) ?? string.Empty);
                File.WriteAllText(targetPath, sb.ToString(), new UTF8Encoding(false));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
