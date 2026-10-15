using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace KF.GitUI
{
    /// <summary>
    /// LFS 跟踪模板库：三来源发现 + 按 id 归并（与 GitIgnoreTemplateLibrary 同构，
    /// 差别只在目录名与文件后缀——.gitattributes 而非 .gitignore）。
    ///
    /// 发现约定：
    ///   1. 包内 <c>Editor/Templates/BuiltIn/&lt;id&gt;.gitattributes</c>（+ 可选 <c>&lt;id&gt;.meta.json</c>）
    ///   2. 项目内 <c>.gitui-lfs-templates/</c>
    ///   3. 用户本地 <c>UserSettings/GitBetterGui/LfsTemplates/</c>
    /// </summary>
    public static class LfsTemplateLibrary
    {
        public const string PackageName = "com.kf.gitui";
        public const string BuiltInRelativeDir = "Editor/Templates/BuiltIn";
        public const string ProjectSharedDirName = ".gitui-lfs-templates";
        public const string UserLocalRelativeDir = "UserSettings/GitBetterGui/LfsTemplates";
        public const string AttributesFileName = ".gitattributes";

        /// <summary>Unity 工程根（Assets 的父目录）。</summary>
        public static string ProjectRoot() => GitIgnoreTemplateLibrary.ProjectRoot();

        /// <summary>包内内置模板目录。</summary>
        public static string BuiltInDirectory()
        {
            try
            {
                var pkg = UnityEditor.PackageManager.PackageInfo
                    .FindForAssembly(typeof(LfsTemplateLibrary).Assembly);
                if (pkg != null && !string.IsNullOrEmpty(pkg.resolvedPath))
                    return Path.Combine(pkg.resolvedPath, ToNative(BuiltInRelativeDir));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] lfs package path probe failed: " + ex.Message);
            }
            return Path.GetFullPath(Path.Combine("Packages", PackageName, ToNative(BuiltInRelativeDir)));
        }

        public static string ProjectSharedDirectory() =>
            Path.Combine(ProjectRoot(), ProjectSharedDirName);

        public static string UserLocalDirectory() =>
            Path.Combine(ProjectRoot(), ToNative(UserLocalRelativeDir));

        /// <summary>项目根 .gitattributes 的完整路径。</summary>
        public static string AttributesPath() =>
            Path.Combine(ProjectRoot(), AttributesFileName);

        /// <summary>全部可用模板：三来源归并 + 排序（Order 升序 → 显示名 → id）。</summary>
        public static List<LfsTemplate> LoadAll()
        {
            var merged = MergeById(
                LoadFromDirectory(BuiltInDirectory(), LfsTemplateSource.BuiltIn),
                LoadFromDirectory(ProjectSharedDirectory(), LfsTemplateSource.ProjectShared),
                LoadFromDirectory(UserLocalDirectory(), LfsTemplateSource.UserLocal));

            merged.Sort((a, b) =>
            {
                var byOrder = a.Order.CompareTo(b.Order);
                if (byOrder != 0) return byOrder;
                var byName = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
                if (byName != 0) return byName;
                return string.Compare(a.Id, b.Id, StringComparison.Ordinal);
            });
            return merged;
        }

        /// <summary>扫描单个目录；目录不存在或读失败时返回空列表（不抛）。</summary>
        public static List<LfsTemplate> LoadFromDirectory(string dir, LfsTemplateSource source)
        {
            var list = new List<LfsTemplate>();
            if (string.IsNullOrEmpty(dir)) return list;
            try
            {
                if (!Directory.Exists(dir)) return list;
                foreach (var path in Directory.GetFiles(dir, "*" + AttributesFileName))
                {
                    var template = LfsTemplate.FromFile(path, source);
                    if (template != null) list.Add(template);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[gitui] lfs template scan failed ({dir}): {ex.Message}");
            }
            return list;
        }

        /// <summary>按 id 归并多层（后者覆盖前者），保持首次出现顺序。</summary>
        public static List<LfsTemplate> MergeById(params List<LfsTemplate>[] layers)
        {
            var order = new List<string>();
            var byId = new Dictionary<string, LfsTemplate>(StringComparer.Ordinal);
            if (layers != null)
            {
                foreach (var layer in layers)
                {
                    if (layer == null) continue;
                    foreach (var t in layer)
                    {
                        if (t == null || string.IsNullOrEmpty(t.Id)) continue;
                        if (!byId.ContainsKey(t.Id)) order.Add(t.Id);
                        byId[t.Id] = t;
                    }
                }
            }
            var result = new List<LfsTemplate>(order.Count);
            foreach (var id in order) result.Add(byId[id]);
            return result;
        }

        /// <summary>把某个模板追加进项目 .gitattributes（幂等）。</summary>
        public static bool ApplyTemplate(string id, out int appended, out string error)
        {
            appended = 0;
            error = null;
            foreach (var t in LoadAll())
            {
                if (t.Id != id) continue;
                return LfsAttributesWriter.AppendPatterns(AttributesPath(), t.Content, out appended, out error);
            }
            error = "template not found: " + id;
            return false;
        }

        private static string ToNative(string relative) =>
            relative.Replace('/', Path.DirectorySeparatorChar);
    }
}
