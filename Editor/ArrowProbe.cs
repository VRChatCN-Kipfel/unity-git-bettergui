using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace KF.GitUI
{
    /// <summary>一次性探针：统计长边箭头产出。用完删。</summary>
    public static class ArrowProbe
    {
        [MenuItem("Arrow Probe/Run")]
        public static void Run()
        {
            var sb = new System.Text.StringBuilder();
            var wnd = EditorWindow.GetWindow<GitWindow>(false, "Git Better GUI", false);
            if (wnd == null) { Debug.Log("[arrowprobe] GitWindow null"); return; }

            var t = typeof(GitWindow);
            var tableF = t.GetField("graphTable", BindingFlags.NonPublic | BindingFlags.Instance);
            var table = tableF?.GetValue(wnd) as GraphTable;
            if (table == null) { Debug.Log("[arrowprobe] graphTable null"); return; }

            var printerF = typeof(GraphTable).GetField("printer", BindingFlags.NonPublic | BindingFlags.Instance);
            var printer = printerF?.GetValue(table);
            if (printer == null) { Debug.Log("[arrowprobe] printer null"); return; }

            var pt = printer.GetType();
            int rows = (int)pt.GetProperty("Rows").GetValue(printer, null);
            var edgesM = pt.GetMethod("GetEdgesInRow");
            var posM = pt.GetMethod("GetNodePosition");
            var widthM = pt.GetMethod("RowWidth");

            int total = 0, arrowDown = 0, arrowUp = 0, segment = 0;
            var kindProp = typeof(RowPrinter).GetNestedType("EdgePrint", BindingFlags.Public | BindingFlags.NonPublic);
            sb.AppendLine($"[arrowprobe] rows={rows}");
            // dump 前 6 行的 EdgesInRow 原始内容 + RowWidth + nodePos，定位"节点位置越界"
            var eirF = typeof(RowPrinter).GetField("edgesInRow", BindingFlags.NonPublic | BindingFlags.Instance);
            if (eirF != null && eirF.GetValue(printer) is EdgesInRow eir2)
            {
                for (int r = 0; r < 6 && r < rows; r++)
                {
                    var es = eir2.GetEdgesInRow(r);
                    sb.Append($"[arrowprobe]   row {r}: RowWidth={widthM.Invoke(printer, new object[] { r })} nodePos={posM.Invoke(printer, new object[] { r })} edges=[");
                    foreach (var e in es) sb.Append(e.ToString());
                    sb.AppendLine("]");
                }
            }
            for (int r = 0; r < rows; r++)
            {
                var edges = edgesM.Invoke(printer, new object[] { r }) as System.Collections.IEnumerable;
                foreach (var e in edges)
                {
                    var et = e.GetType();
                    var kind = et.GetProperty("Kind")?.GetValue(e, null);
                    total++;
                    var ks = kind?.ToString() ?? "?";
                    if (ks.Contains("ArrowDown")) arrowDown++;
                    else if (ks.Contains("ArrowUp")) arrowUp++;
                    else segment++;
                }
            }
            sb.AppendLine($"[arrowprobe] edges total={total} ArrowDown={arrowDown} ArrowUp={arrowUp} Segment={segment}");
            sb.AppendLine($"[arrowprobe] RenderKind values: {string.Join(",", Enum.GetNames(typeof(RowPrinter.RenderKind)))}");

            // 打几行样例，看 Arrow 边的槽位/方向
            int shown = 0;
            for (int r = 0; r < rows && shown < 8; r++)
            {
                var edges = edgesM.Invoke(printer, new object[] { r }) as System.Collections.IEnumerable;
                foreach (var e in edges)
                {
                    var et = e.GetType();
                    var kind = et.GetProperty("Kind")?.GetValue(e, null)?.ToString() ?? "?";
                    if (!kind.Contains("Arrow")) continue;
                    sb.AppendLine($"[arrowprobe]   row {r}: Kind={kind} FromPos={et.GetProperty("FromPosition")?.GetValue(e, null)} ToPos={et.GetProperty("ToPosition")?.GetValue(e, null)} IsDown={et.GetProperty("IsDown")?.GetValue(e, null)} Up={et.GetProperty("UpNode")?.GetValue(e, null)} Down={et.GetProperty("DownNode")?.GetValue(e, null)}");
                    shown++;
                }
            }
            File.WriteAllText(@"D:\.cache\arrowprobe.txt", sb.ToString());
            Debug.Log("[arrowprobe] " + sb.ToString().Replace("\n", " | "));
        }
    }
}
