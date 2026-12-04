// 图谱表格列模型（矩阵 L5 / S4-4）：列定义 + 列序/列宽持久化。
// 原实现只有 graph + message 两列（硬编码在 GitWindow.BuildLogPage）。
// 抽出来是为了：列可显隐、顺序可调、宽度可记——三项都是 L5 的验收点。
using System;
using System.Collections.Generic;
using UnityEditor;

namespace KF.GitUI
{
    /// <summary>
    /// 列标识（顺序即默认列序）。
    /// 注意：**没有 Graph 项**——同格方案下图谱是 Message 列 cell 内的子元素，
    /// 不是独立列（见 GraphTable.AttachInlineGraph 的说明）。
    /// </summary>
    public enum GraphColumnId
    {
        Message,
        Author,
        Date,
    }

    /// <summary>一列的定义与运行时状态。</summary>
    public sealed class GraphColumnDef
    {
        public GraphColumnId Id;
        public string PrefKey;      // EditorPrefs 后缀（空 = 该列不可隐藏）
        public string I18nKey;      // 标题（每列都要有；null 会让列菜单崩，见 BuildDefaults 注释）
        public bool DefaultVisible = true;
        public bool Stretchable;    // true = 弹性吃剩余宽度（只应有一列）
        public int DefaultWidth;    // 非弹性列默认宽（px）
        public int MinWidth = 40;

        public bool Visible;
        public int Width;
    }

    /// <summary>
    /// 列模型：构建 Column 序列 + 持久化可见性/宽度。
    /// 开关形状照 kf.gitui.branches.paneVisible：每列一个 bool EditorPrefs，
    /// 默认值明确（DefaultVisible），用户关掉后不静默消失——列头仍在列菜单里能开回来。
    /// </summary>
    public static class GraphColumnsModel
    {
        private const string PrefPrefix = "kf.gitui.graph.col.";
        internal const int MaxWidth = 600;

        public static IList<GraphColumnDef> BuildDefaults()
        {
            // Visible 初始即 DefaultVisible：未 LoadState 的实例也应处于"默认可见性"，
            // 否则调用方忘了 LoadState 会得到全 false（静默无列）。
            var defs = new List<GraphColumnDef>
            {
                new GraphColumnDef
                {
                    // 同格方案（作者 2026-10-16 GUI 验收定案）：图谱不再独占一列，而是
                    // Message 列 cell 内的一个子元素，宽度按本行泳道数走。
                    // 故 GraphColumnId.Graph 已从列模型移除——它不再是"列"，
                    // 也就没有显隐/宽度可调（独立列曾导致"整列统一宽度与 per-row 缩进
                    // 冲突"和"列裁剪切断超宽行的边"两个问题）。
                    Id = GraphColumnId.Message, PrefKey = null, I18nKey = I18n.Keys.MessageColumnTitle,
                    DefaultVisible = true, Stretchable = true, DefaultWidth = 320, MinWidth = 80,
                },
                new GraphColumnDef
                {
                    // 作者 2026-10-16 GUI 验收定宽 50：只够放 "smoke" 这类短名，
                    // 长作者名走 ellipsis + tooltip（窄屏优先保证图谱与消息的空间）。
                    Id = GraphColumnId.Author, PrefKey = "author", I18nKey = I18n.Keys.AuthorColumnTitle,
                    DefaultVisible = false, Stretchable = false, DefaultWidth = 50, MinWidth = 40,
                },
                new GraphColumnDef
                {
                    // 作者 2026-10-16 GUI 验收定宽 120。注意：FormatGraphDate 出
                    // "yyyy-MM-dd HH:mm"（16 字符 ≈ 112px）+ 左 padding 4 ≈ 116px，
                    // 120 刚好贴边——极端情况下末尾被 ellipsis 截一个字符，
                    // 完整值在 tooltip 里。若要保证绝不截，需 >= 140。
                    Id = GraphColumnId.Date, PrefKey = "date", I18nKey = I18n.Keys.DateColumnTitle,
                    DefaultVisible = false, Stretchable = false, DefaultWidth = 120, MinWidth = 90,
                },
            };
            foreach (var d in defs)
            {
                d.Visible = d.DefaultVisible;
                d.Width = d.DefaultWidth;
            }
            return defs;
        }

        /// <summary>读持久化状态（可见性 + 宽度）填进 defs。</summary>
        public static void LoadState(IList<GraphColumnDef> defs)
        {
            foreach (var d in defs)
            {
                d.Visible = d.PrefKey == null
                    ? d.DefaultVisible
                    : EditorPrefs.GetBool(PrefPrefix + d.PrefKey, d.DefaultVisible);
                d.Width = d.PrefKey == null
                    ? d.DefaultWidth
                    : EditorPrefs.GetInt(PrefPrefix + d.PrefKey + ".width", d.DefaultWidth);
                d.Width = Math.Min(MaxWidth, Math.Max(d.MinWidth, d.Width));
            }
        }

        internal static GraphColumnDef LoadColumn(GraphColumnId id)
        {
            var defs = BuildDefaults();
            LoadState(defs);
            foreach (var def in defs)
                if (def.Id == id) return def;
            throw new ArgumentOutOfRangeException(nameof(id));
        }

        internal static void Reset()
        {
            foreach (var def in BuildDefaults())
            {
                if (def.PrefKey == null) continue;
                EditorPrefs.DeleteKey(PrefPrefix + def.PrefKey);
                EditorPrefs.DeleteKey(PrefPrefix + def.PrefKey + ".width");
            }
        }

        /// <summary>写回一列的可见性（列菜单调用）。</summary>
        public static void SaveVisible(GraphColumnDef def)
        {
            if (def?.PrefKey == null) return; // graph/message 不可隐藏
            EditorPrefs.SetBool(PrefPrefix + def.PrefKey, def.Visible);
        }

        /// <summary>
        /// 写回一列宽度。键名与 <see cref="LoadState"/>/<see cref="SaveVisible"/> 同源
        /// （都用 <c>PrefKey</c>）——早先版本此处误用 <c>def.Id</c>（枚举名，首字母大写），
        /// 于是同列存出两套键：<c>col.author</c> 与 <c>col.Author.width</c>。
        /// 宽度写不回去（读的是小写键），用户拖宽的列重开就丢。
        /// PrefKey 为 null 的列（graph/message）宽度由布局决定，不持久化。
        /// </summary>
        public static void SaveWidth(GraphColumnDef def)
        {
            if (def?.PrefKey == null) return;
            EditorPrefs.SetInt(PrefPrefix + def.PrefKey + ".width", def.Width);
        }

        /// <summary>只保留可见列（UI 构建用）。</summary>
        public static IList<GraphColumnDef> VisibleOnly(IList<GraphColumnDef> defs)
        {
            var r = new List<GraphColumnDef>();
            foreach (var d in defs) if (d.Visible) r.Add(d);
            return r;
        }
    }
}
