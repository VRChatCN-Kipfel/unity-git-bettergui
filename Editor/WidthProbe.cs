using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace KF.GitUI
{
    /// <summary>
    /// 一次性探针：把图谱列宽度的**运行时实际值**写进 D:\.cache\widthprobe.txt，
    /// 用于定位"改了 LaneWidth 但列仍窄 / 边折成锯齿"这类只能靠数值定位的问题。
    ///
    /// 自动跑：域重载后连续延迟执行，直到拿到有效数据（cell 实测宽 > 0）或试满 10 次。
    /// 也可手动：菜单 Width Probe → Run。
    /// 用完即删，不入库。
    /// </summary>
    public static class WidthProbe
    {
        [MenuItem("Width Probe/Run")]
        public static void Run()
        {
            Dump(quiet: false);
        }

        [InitializeOnLoadMethod]
        private static void AutoRunOnce()
        {
            // 多重保障：GitWindow 的 OnEnable 异步拉历史，太早跑会拿到未布局的窗口
            // （layout.width = 0）。故每帧重试，拿到有效数据即停。
            int tries = 0;
            void Tick()
            {
                tries++;
                bool ok = Dump(quiet: true);
                if (!ok && tries < 20)
                    EditorApplication.delayCall += Tick;
            }
            EditorApplication.delayCall += Tick;
        }

        /// <summary>转储宽度/几何实测值。返回 true = 已拿到有效数据。</summary>
        private static bool Dump(bool quiet)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[widthprobe] === 开始 ===");

            // 1) 常量口径
            sb.AppendLine("[widthprobe] GraphTable.LaneWidth = " + GraphTable.LaneWidth);
            sb.AppendLine("[widthprobe] GraphTable.GraphColumnPaddingPx = " + GraphTable.GraphColumnPaddingPx);
            sb.AppendLine("[widthprobe] GraphTable.RowHeight = " + GraphTable.RowHeight);
            sb.AppendLine("[widthprobe] GraphTable.MaxGraphLanes = " + GraphTable.MaxGraphLanes);
            sb.AppendLine("[widthprobe] EditorPrefs kf.gitui.graph.maxLanes = "
                + (EditorPrefs.HasKey("kf.gitui.graph.maxLanes")
                    ? EditorPrefs.GetInt("kf.gitui.graph.maxLanes").ToString()
                    : "(未设置，用默认)"));

            // 2) 打开 GitWindow，反射取其私有字段
            var wnd = EditorWindow.GetWindow<GitWindow>(false, "Git Better GUI", false);
            if (wnd == null)
            {
                sb.AppendLine("[widthprobe] GitWindow 打不开");
                Finish(sb, quiet, false);
                return false;
            }

            var t = typeof(GitWindow);
            var graphListField = t.GetField("graphList", BindingFlags.NonPublic | BindingFlags.Instance);
            var graphTableField = t.GetField("graphTable", BindingFlags.NonPublic | BindingFlags.Instance);

            var list = graphListField?.GetValue(wnd) as UnityEngine.UIElements.MultiColumnListView;
            var table = graphTableField?.GetValue(wnd) as GraphTable;

            sb.AppendLine("[widthprobe] graphList = " + (list == null ? "null" : "ok"));
            sb.AppendLine("[widthprobe] graphTable = " + (table == null ? "null" : "ok"));
            if (table != null)
            {
                sb.AppendLine("[widthprobe] graphTable.GraphColumnWidthPx = " + table.GraphColumnWidthPx);
                DumpEdgeGeometry(table, sb);
            }

            float cellW = 0f;
            if (list != null)
            {
                var cols = list.columns;
                sb.AppendLine("[widthprobe] Columns.Count = " + cols.Count);
                foreach (var c in cols)
                {
                    var w = c.width;
                    sb.AppendLine("[widthprobe]   Column name=" + c.name
                        + " title=" + c.title
                        + " stretchable=" + c.stretchable
                        + " width=" + (w.IsAuto() ? "Auto" : w.IsNone() ? "None" : w.value + "px")
                        + " minWidth=" + c.minWidth.value
                        + " maxWidth=" + c.maxWidth.value);
                }
                sb.AppendLine("[widthprobe] graphList.layout = " + list.layout);
                sb.AppendLine("[widthprobe] graphList.fixedItemHeight = " + list.fixedItemHeight);
                sb.AppendLine("[widthprobe] graphList.itemsSource count = "
                    + (list.itemsSource != null
                        ? (list.itemsSource as System.Collections.ICollection)?.Count.ToString() ?? "?"
                        : "null"));

                var probeCell = FindFirstCell(list, "graph-cell");
                if (probeCell != null)
                {
                    cellW = probeCell.layout.width;
                    sb.AppendLine("[widthprobe] first graph-cell layout = " + probeCell.layout);
                    sb.AppendLine("[widthprobe] first graph-cell resolvedStyle.width = "
                        + probeCell.resolvedStyle.width);
                    sb.AppendLine("[widthprobe] first graph-cell resolvedStyle.height = "
                        + probeCell.resolvedStyle.height);
                }
                else
                {
                    sb.AppendLine("[widthprobe] 未找到 graph-cell（无可见行或未布局）");
                }
                var header = FindFirstCell(list, "graph-col");
                if (header != null)
                    sb.AppendLine("[widthprobe] header(graph-col) layout.width = " + header.layout.width);
            }

            sb.AppendLine("[widthprobe] === 结束 ===");
            bool ok = list != null && list.layout.width > 1f && cellW > 1f;
            sb.AppendLine("[widthprobe] VALID = " + ok);
            Finish(sb, quiet, ok);
            return ok;
        }

        private static void Finish(System.Text.StringBuilder sb, bool quiet, bool ok)
        {
            if (quiet && !ok) return;
            Debug.Log(sb.ToString());
            File.WriteAllText(@"D:\.cache\widthprobe.txt", sb.ToString());
            Debug.Log("[widthprobe] 已写入 D:.cache\\widthprobe.txt");
        }

        /// <summary>把每行的边几何打出来（cell 模式下折线/跳位问题定位用）。</summary>
        private static void DumpEdgeGeometry(GraphTable table, System.Text.StringBuilder sb)
        {
            var printerField = typeof(GraphTable).GetField("printer", BindingFlags.NonPublic | BindingFlags.Instance);
            var printer = printerField?.GetValue(table);
            if (printer == null) { sb.AppendLine("[widthprobe] printer = null"); return; }

            var tp = printer.GetType();
            var rowsP = tp.GetProperty("Rows");
            var edgesM = tp.GetMethod("GetEdgesInRow");
            var posM = tp.GetMethod("GetNodePosition");
            var widthM = tp.GetMethod("RowWidth");
            if (rowsP == null || edgesM == null || posM == null || widthM == null)
            {
                sb.AppendLine("[widthprobe] RowPrinter 反射成员缺失");
                return;
            }
            int rows = (int)rowsP.GetValue(printer, null);
            sb.AppendLine("[widthprobe] printer.Rows = " + rows);
            int max = rows < 9 ? rows : 9;
            for (int r = 0; r < max; r++)
            {
                int pos = (int)posM.Invoke(printer, new object[] { r });
                int rw = (int)widthM.Invoke(printer, new object[] { r });
                sb.AppendLine("[widthprobe] row " + r + ": RowWidth=" + rw + " nodePos=" + pos);
                var edges = edgesM.Invoke(printer, new object[] { r }) as System.Collections.IEnumerable;
                if (edges == null) continue;
                foreach (var e in edges)
                {
                    var et = e.GetType();
                    sb.AppendLine("[widthprobe]    edge FromPos=" + et.GetProperty("FromPosition")?.GetValue(e, null)
                        + " ToPos=" + et.GetProperty("ToPosition")?.GetValue(e, null)
                        + " IsDown=" + et.GetProperty("IsDown")?.GetValue(e, null)
                        + " Up=" + et.GetProperty("UpNode")?.GetValue(e, null)
                        + " Down=" + et.GetProperty("DownNode")?.GetValue(e, null)
                        + " Kind=" + et.GetProperty("Kind")?.GetValue(e, null)
                        + " NodeTargetRow=" + et.GetProperty("NodeTargetRow")?.GetValue(e, null));
                }
            }
        }

        private static UnityEngine.UIElements.VisualElement FindFirstCell(
            UnityEngine.UIElements.VisualElement root, string name)
        {
            if (root == null) return null;
            if (root.name == name) return root;
            for (int i = 0; i < root.hierarchy.childCount; i++)
            {
                var hit = FindFirstCell(root.hierarchy[i], name);
                if (hit != null) return hit;
            }
            return null;
        }
    }
}
