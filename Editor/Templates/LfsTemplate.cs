using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KF.GitUI
{
    /// <summary>LFS 模板来源（与 ignore 模板同构：UserLocal ＞ ProjectShared ＞ BuiltIn）。</summary>
    public enum LfsTemplateSource
    {
        BuiltIn,        // 包内 Editor/Templates/BuiltIn（只读，随包升级）
        ProjectShared,  // 项目内 .gitui-lfs-templates（可提交，团队共享）
        UserLocal,      // UserSettings/GitBetterGui/LfsTemplates（不入版本控制，个人）
    }

    /// <summary>
    /// 一个 LFS 跟踪模板：正文即 <c>.gitattributes</c> 的一批 <c>pattern filter=lfs ...</c> 行。
    /// 形态照 GitIgnoreTemplate（同一套三来源/优先级/元数据约定），差异只在
    /// 文件后缀（<c>.gitattributes</c>）与用途（写 .gitattributes 而非 .gitignore）。
    /// </summary>
    public sealed class LfsTemplate
    {
        /// <summary>模板 id：文件名去掉 <c>.gitattributes</c> 后缀，小写 kebab-case。</summary>
        public string Id;

        public string NameZh;
        public string NameEn;
        public string DescriptionZh;
        public string DescriptionEn;
        public List<string> Tags = new List<string>();

        /// <summary>排序权重：越小越靠前。</summary>
        public int Order;

        /// <summary>模板正文（已归一化为 LF 换行，末尾恰好一个换行）。</summary>
        public string Content;

        public LfsTemplateSource Source;

        /// <summary>正文文件的物理路径。</summary>
        public string FilePath;

        /// <summary>显示名：元数据 en ＞ zh ＞ 由 id 派生。</summary>
        public string DisplayName
        {
            get
            {
                var picked = (NameEn ?? string.Empty).Trim();
                if (picked.Length == 0) picked = (NameZh ?? string.Empty).Trim();
                return picked.Length > 0 ? picked : DeriveName(Id);
            }
        }

        /// <summary>描述（可能为空串）。</summary>
        public string Description
        {
            get
            {
                var picked = (DescriptionEn ?? string.Empty).Trim();
                if (picked.Length == 0) picked = (DescriptionZh ?? string.Empty).Trim();
                return picked;
            }
        }

        /// <summary>跟踪模式条数（注释与空行不计）。</summary>
        public int PatternCount => LfsAttributesWriter.CountPatterns(Content);

        /// <summary>由 id 派生显示名：<c>unity-large-assets</c> → <c>Unity Large Assets</c>。</summary>
        public static string DeriveName(string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            var parts = id.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                var p = parts[i];
                parts[i] = p.Length == 1
                    ? p.ToUpperInvariant()
                    : char.ToUpperInvariant(p[0]) + p.Substring(1);
            }
            return string.Join(" ", parts);
        }

        /// <summary>模板 id 是否合法（与 ignore 模板同一规则：小写 kebab-case）。</summary>
        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (id[0] == '-' || id[id.Length - 1] == '-') return false;
            var prevDash = false;
            foreach (var c in id)
            {
                if (c == '-')
                {
                    if (prevDash) return false;
                    prevDash = true;
                    continue;
                }
                prevDash = false;
                if (!(c >= 'a' && c <= 'z') && !(c >= '0' && c <= '9')) return false;
            }
            return true;
        }

        /// <summary>
        /// 从 <c>&lt;id&gt;.gitattributes</c> 读入模板；同目录 <c>&lt;id&gt;.meta.json</c> 存在则解析元数据。
        /// 元数据损坏不致命（回退 id 派生名，模板仍可用）。
        /// </summary>
        public static LfsTemplate FromFile(string path, LfsTemplateSource source)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            var id = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(id) || id[0] == '.') return null;

            var t = new LfsTemplate
            {
                Id = id,
                Source = source,
                FilePath = path,
                Order = 1000,
                Content = LfsAttributesWriter.Normalize(File.ReadAllText(path)),
            };

            var metaPath = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, id + ".meta.json");
            if (File.Exists(metaPath))
            {
                try
                {
                    var meta = JsonUtility.FromJson<LfsTemplateMeta>(File.ReadAllText(metaPath));
                    if (meta != null && meta.name != null)
                    {
                        t.NameZh = meta.name.zh;
                        t.NameEn = meta.name.en;
                    }
                    if (meta != null && meta.description != null)
                    {
                        t.DescriptionZh = meta.description.zh;
                        t.DescriptionEn = meta.description.en;
                    }
                    if (meta != null && meta.tags != null) t.Tags = new List<string>(meta.tags);
                    if (meta != null && meta.order != 0) t.Order = meta.order;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[gitui] lfs template meta unreadable ({metaPath}): {ex.Message}");
                }
            }
            return t;
        }
    }

    /// <summary><c>&lt;id&gt;.meta.json</c> 的映射结构（字段全部可选）。</summary>
    [Serializable]
    internal sealed class LfsTemplateMeta
    {
        public LfsLocalizedText name;
        public LfsLocalizedText description;
        public string[] tags;
        public int order;
    }

    /// <summary>元数据里的双语文本；任一侧可缺。</summary>
    [Serializable]
    internal sealed class LfsLocalizedText
    {
        public string zh;
        public string en;
    }
}
