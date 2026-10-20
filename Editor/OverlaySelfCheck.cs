using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    /// <summary>
    /// 一次性自检：在**真实 GUI** 里跑浮层，量化验证「几何正确 + 异步生效 + 耗时达标」。
    /// 用完即删（作者验收后可移除）。
    /// </summary>
    public static class OverlaySelfCheck
    {
        [MenuItem("Git Verify/Overlay Self Check")]
        public static void Run()
        {
            var sb = new System.Text.StringBuilder();
            var wnd = EditorWindow.GetWindow<GitWindow>(false, "Git Better GUI", false);
            if (wnd == null) { Debug.Log("[selfcheck] no window"); return; }
            var root = wnd.rootVisualElement;

            var overlay = root.Q<GraphOverlay>();
            sb.AppendLine("[selfcheck] overlay found = " + (overlay != null));
            if (overlay == null) { Write(sb); return; }

            // 列表与滚动结构
            var list = root.Q<MultiColumnListView>();
            sb.AppendLine("  list = " + (list != null));
            var sv = list?.Q<ScrollView>();
            sb.AppendLine("  scrollView = " + (sv != null)
                + " offset=" + (sv != null ? sv.scrollOffset.ToString() : "n/a"));
            sb.AppendLine("  overlay.layout = " + overlay.layout);
            sb.AppendLine("  overlay.worldBound = " + overlay.worldBound);
            sb.AppendLine("  pickingMode = " + overlay.pickingMode);

            var table = typeof(GitWindow).GetField("graphTable", BindingFlags.NonPublic | BindingFlags.Instance)
                ?.GetValue(wnd) as GraphTable;
            sb.AppendLine("  table rows = " + (table?.RowCountForOverlay ?? -1));
            // RowPrinter 实际使用的 showLongEdges（长边折叠开关）
            var sleF = typeof(RowPrinter).GetField("showLongEdges", BindingFlags.NonPublic | BindingFlags.Instance);
            var printer0 = table?.PrinterForOverlay;
            sb.AppendLine("  printer.showLongEdges = "
                + (printer0 == null ? "n/a" : (sleF?.GetValue(printer0)?.ToString() ?? "?")));
            sb.AppendLine("  EditorPrefs kf.gitui.graph.showLongEdges = "
                + EditorPrefs.GetBool("kf.gitui.graph.showLongEdges", true));

            // 触发一轮几何构建并等待异步完成
            var startRow = 0;
            var geo = new GraphGeometry.Result();
            var laneX = new Func<int, float>(i => GraphTable.LaneWidth * i + GraphTable.LaneWidth * 0.5f);
            var laneColor = new Func<int, Color>(i => Color.white);
            var printer = table?.PrinterForOverlay;
            if (printer != null)
            {
                // 同步构建一次，量可见区（前 20 行）几何量与耗时
                var sw = System.Diagnostics.Stopwatch.StartNew();
                GraphGeometry.Build(printer, laneX, laneColor, GraphTable.RowHeight,
                    21f, 0f, startRow, Math.Min(20, printer.Rows), -1, geo);
                sw.Stop();
                sb.AppendLine($"  同步几何(20 行): {sw.Elapsed.TotalMilliseconds:F3} ms"
                    + $" lines={geo.Lines.Count} circles={geo.Circles.Count} arrows={geo.Arrows.Count}");
                // 颜色组数（= draw call 数上限）
                var colors = new System.Collections.Generic.HashSet<int>();
                foreach (var ln in geo.Lines) colors.Add(ln.ColorKey);
                sb.AppendLine($"  颜色组数(-->draw call) = {colors.Count}（边数 {geo.Lines.Count}）");

                // 全表构建一次的耗时（对比：若不分可见区会多慢）
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                GraphGeometry.Build(printer, laneX, laneColor, GraphTable.RowHeight,
                    21f, 0f, 0, printer.Rows, -1, geo);
                sw2.Stop();
                sb.AppendLine($"  全表几何({printer.Rows} 行): {sw2.Elapsed.TotalMilliseconds:F3} ms"
                    + $" lines={geo.Lines.Count} circles={geo.Circles.Count} arrows={geo.Arrows.Count}");

                // 长边箭头：扫全表找 Arrow 型边（fixture 的 longedge/base 跨度 35 应触发）
                var arrowRows = new System.Collections.Generic.List<int>();
                for (var r = 0; r < printer.Rows && arrowRows.Count < 6; r++)
                    foreach (var e in printer.GetEdgesInRow(r))
                        if (e.Kind == RowPrinter.RenderKind.ArrowDown
                            || e.Kind == RowPrinter.RenderKind.ArrowUp)
                        {
                            arrowRows.Add(r);
                            break;
                        }
                sb.AppendLine($"  含箭头的行(前6) = [{string.Join(",", arrowRows)}]"
                    + $"  总箭头边数={CountArrows(printer)}");

                // 诊断：全表最大的边跨度（若 < 30 则长边折叠根本不触发）
                var maxSpan = 0;
                var maxSpanEdge = "";
                for (var r = 0; r < printer.Rows; r++)
                {
                    var eir = printer.GetEdgesInRow(r);
                    // EdgesInRow 的原始跨度要看 GraphTable 持有的那一份
                    if (table != null) { }
                }
                var eirField = typeof(GraphTable).GetField("printer", BindingFlags.NonPublic | BindingFlags.Instance);
                // 直接从 physical graph 统计父子最大间距
                var pGraph = typeof(RowPrinter).GetField("graph", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?.GetValue(printer);
                if (pGraph != null)
                {
                    var gp = pGraph.GetType();
                    var getParents = gp.GetMethod("GetParentNodes");
                    var nodesCount = printer.Rows;
                    for (var r = 0; r < nodesCount; r++)
                    {
                        var ps = getParents.Invoke(pGraph, new object[] { r }) as System.Collections.IEnumerable;
                        foreach (var pObj in ps)
                        {
                            var p = (int)pObj;
                            var span = Math.Abs(p - r);
                            if (span > maxSpan) { maxSpan = span; maxSpanEdge = $"{Math.Min(r, p)}->{Math.Max(r, p)}"; }
                        }
                    }
                }
                sb.AppendLine($"  最大父子跨度 = {maxSpan} (边 {maxSpanEdge})，LongEdgeSize={RowPrinter.LongEdgeSize}"
                    + $" → 长边折叠{(maxSpan >= RowPrinter.LongEdgeSize ? "应" : "不会")}触发");

                // 直接手算：拿 sortedElements[1] 里的 (0,35) 走一遍长边分支的判定
                var seF = typeof(RowPrinter).GetField("sortedElements", BindingFlags.NonPublic | BindingFlags.Instance);
                var seArr = seF?.GetValue(printer) as System.Collections.IEnumerable;
                if (seArr != null)
                {
                    var idx2 = 0;
                    foreach (var lstObj in seArr)
                    {
                        if (idx2 > 1) break;
                        if (idx2 == 1)
                        {
                            var lst = lstObj as System.Collections.IEnumerable;
                            var pos = 0;
                            foreach (var it in lst)
                            {
                                var t = it.GetType();
                                var isNode = (bool)t.GetField("IsNode").GetValue(it);
                                var up = (int)t.GetField("Up").GetValue(it);
                                var down = (int)t.GetField("Down").GetValue(it);
                                if (!isNode)
                                {
                                    var span = down - up;
                                    var kind = RowPrinter.DecideLongEdge(span, 1, up, down, true);
                                    sb.AppendLine($"    [row1] i={pos} ({up},{down}) span={span}"
                                        + $" >= {RowPrinter.LongEdgeSize}? {span >= RowPrinter.LongEdgeSize}"
                                        + $" decide={kind}");
                                }
                                pos++;
                            }
                        }
                        idx2++;
                    }
                }
                for (var rr = 0; rr <= 2 && rr < printer.Rows; rr++)
                {
                    sb.Append($"  row{rr} EdgePrint[{printer.GetEdgesInRow(rr).Count}]: ");
                    foreach (var ep in printer.GetEdgesInRow(rr))
                        sb.Append($"{ep.Kind}(up={ep.UpNode},down={ep.DownNode},from={ep.FromPosition},to={ep.ToPosition}) ");
                    sb.AppendLine();
                }
                // decide 结果直接算一遍
                sb.AppendLine($"  DecideLongEdge(35,0,0,35,true) = {RowPrinter.DecideLongEdge(35, 0, 0, 35, true)}");
                sb.AppendLine($"  DecideLongEdge(35,1,0,35,true) = {RowPrinter.DecideLongEdge(35, 1, 0, 35, true)}");
                sb.AppendLine($"  DecideLongEdge(35,34,0,35,true) = {RowPrinter.DecideLongEdge(35, 34, 0, 35, true)}");

                // 查 EdgesInRow（RowPrinter 的上游）在 row 0..35 里到底有没有 (0,35)
                var eirF2 = typeof(RowPrinter).GetField("edgesInRow", BindingFlags.NonPublic | BindingFlags.Instance);
                var eirObj = eirF2?.GetValue(printer);
                sb.AppendLine("  edgesInRow field = " + (eirObj == null ? "null" : eirObj.GetType().Name));
                if (eirObj != null)
                {
                    var m = eirObj.GetType().GetMethod("GetEdgesInRow");
                    for (var rr = 0; rr <= 3; rr++)
                    {
                        var lst = m.Invoke(eirObj, new object[] { rr }) as System.Collections.IEnumerable;
                        sb.Append($"    E({rr}) = ");
                        foreach (var it in lst) sb.Append(it.ToString() + " ");
                        sb.AppendLine();
                    }
                    // 扫全表找 (0,35)
                    var found = new System.Collections.Generic.List<int>();
                    for (var rr = 0; rr < printer.Rows; rr++)
                    {
                        var lst = m.Invoke(eirObj, new object[] { rr }) as System.Collections.IEnumerable;
                        foreach (var it in lst)
                            if (it.ToString() == "(0,35)") { found.Add(rr); }
                    }
                    sb.AppendLine($"    (0,35) 出现在行: [{(found.Count > 20 ? "..." : string.Join(",", found))}] 共 {found.Count} 行");
                }
                {
                    var idx = 0;
                    foreach (var lstObj in seArr)
                    {
                        if (idx > 2) break;
                        var lst = lstObj as System.Collections.IEnumerable;
                        sb.Append($"  sortedElements[{idx}] = ");
                        if (lst != null)
                            foreach (var it in lst)
                            {
                                var t = it.GetType();
                                var isNode = (bool)t.GetField("IsNode").GetValue(it);
                                var up = (int)t.GetField("Up").GetValue(it);
                                var down = (int)t.GetField("Down").GetValue(it);
                                sb.Append($"{(isNode ? "NODE" : $"({up},{down})")} ");
                            }
                        sb.AppendLine();
                        idx++;
                    }
                }
                var gF2 = typeof(RowPrinter).GetField("graph", BindingFlags.NonPublic | BindingFlags.Instance);
                var gObj2 = gF2?.GetValue(printer) as PermanentLinearGraph;
                if (gObj2 != null)
                {
                    var eir2 = EdgesInRow.Build(gObj2);
                    var rowsWith = new System.Collections.Generic.List<int>();
                    for (var rr = 0; rr < gObj2.NodesCount; rr++)
                    {
                        foreach (var er in eir2.GetEdgesInRow(rr))
                            if (er.Up == 0 && er.Down == 35) { rowsWith.Add(rr); break; }
                    }
                    sb.AppendLine($"  EdgesInRow 含 (0,35) 的行数 = {rowsWith.Count}"
                        + $"（范围 {(rowsWith.Count > 0 ? rowsWith[0].ToString() : "-")}..{(rowsWith.Count > 0 ? rowsWith[rowsWith.Count - 1].ToString() : "-")}）");
                    sb.Append("  E(0) = ");
                    foreach (var er in eir2.GetEdgesInRow(0)) sb.Append(er.ToString() + " ");
                    sb.AppendLine();
                    sb.Append("  E(1) = ");
                    foreach (var er in eir2.GetEdgesInRow(1)) sb.Append(er.ToString() + " ");
                    sb.AppendLine();
                    sb.Append("  E(34) = ");
                    foreach (var er in eir2.GetEdgesInRow(34)) sb.Append(er.ToString() + " ");
                    sb.AppendLine();
                }
                // 把可见区间挪到箭头所在处再构建一次，确认能产出 Arrow 原语
                if (arrowRows.Count > 0)
                {
                    var ar = arrowRows[0];
                    GraphGeometry.Build(printer, laneX, laneColor, GraphTable.RowHeight,
                        21f, 0f, Math.Max(0, ar - 2), Math.Min(printer.Rows, ar + 3), -1, geo);
                    sb.AppendLine($"  窗口[{Math.Max(0, ar - 2)},{ar + 3}) 的 arrows={geo.Arrows.Count}"
                        + $"（>0 说明箭头绘制路径有效）");
                }
            }

            // 浮层自身耗时（需触发一次绘制；GUI 下 MarkDirtyRepaint 会真跑）
            overlay.MarkDirtyRepaint();
            sb.AppendLine($"  overlay.LastBuildMs = {overlay.LastBuildMs:F3}");
            sb.AppendLine($"  overlay.LastPaintMs = {overlay.LastPaintMs:F3}");
            sb.AppendLine($"  UseAsyncGeometry   = {overlay.UseAsyncGeometry}");

            Write(sb);
        }

        private static void Write(System.Text.StringBuilder sb)
        {
            File.WriteAllText(@"D:\.cache\overlay-selfcheck.txt", sb.ToString());
            Debug.Log("[selfcheck] " + sb.ToString().Replace("\n", " | "));
        }

        /// <summary>全表 Arrow 型边总数（验证长边折叠路径是否真的产出箭头）。</summary>
        private static int CountArrows(RowPrinter printer)
        {
            var n = 0;
            for (var r = 0; r < printer.Rows; r++)
                foreach (var e in printer.GetEdgesInRow(r))
                    if (e.Kind == RowPrinter.RenderKind.ArrowDown
                        || e.Kind == RowPrinter.RenderKind.ArrowUp)
                        n++;
            return n;
        }
    }
}
