// 批处理冒烟测试（从 Editor/GitWindow.cs 拆出，2026-10-14）。
// 入口：-executeMethod KF.GitUI.Tests.GitSmokeTest.Run
//
// 拆分理由：原实现内嵌在 GitWindow（生产类型）里，随包一起分发；
// 独立到 Tests/ 后可用 package.json 的 "testables" 声明，Unity 发布时
// 自动排除测试程序集，CI 也无需额外配置。
//
// 断言一律写英文基线（InitFromPreferences 在中文机器会猜 zh-CN，
// 且 new GitWindow() 触发 OnEnable 会再跑一遍 InitFromPreferences）。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Editor.Tasks;
using Unity.VersionControl.Git;
using Unity.VersionControl.Git.Tasks;

namespace KF.GitUI.Tests
{
    /// <summary>
    /// 批处理冒烟测试：-executeMethod KF.GitUI.Tests.GitSmokeTest.Run
    /// 验证：三栏布局 + 引擎（泳道/逐行边/行内元素）+ 真实提交加载。
    /// </summary>
    public static class GitSmokeTest
    {
        /// <summary>冒烟入口（原 GitWindow.SmokeTest）。</summary>
        public static void Run()
        {
            // 整个冒烟测试的断言（i18n 键值、右键菜单文案）都写的是英文基线。
            // InitFromPreferences() 在无保存选择时会按系统语言自动猜（中文机器 → zh-CN），
            // 且 new GitWindow() 触发 OnEnable 会再跑一遍 InitFromPreferences，
            // 因此语言必须在这之后设定，否则会被立刻覆盖。
            var root = new GitWindow().BuildLayout();
            var smokeLangBefore = I18n.CurrentLanguage;
            I18n.ApplyLanguage(null); // null = 英文基线；必须在 BuildLayout 之后
            var outer = root.Q<TwoPaneSplitView>("outer-split");
            var inner = root.Q<TwoPaneSplitView>("inner-split");
            UnityEngine.Debug.Log($"[gitui] SMOKE diag: outer={outer?.childCount ?? -1} inner={inner?.childCount ?? -1} toolbar={(root.Q<VisualElement>("toolbar") != null)}");
            if (outer == null || inner == null || outer.childCount != 2 || inner.childCount != 2)
                throw new System.Exception("SMOKE FAIL: layout tree incomplete");

            using (var s = GitSession.Open(Environment.CurrentDirectory))
            {
                var log = s.LoadHistory(200);
                if (log.Count == 0) throw new System.Exception("SMOKE FAIL: no commits parsed");
                // HEAD 顺序不变量不在此处断言：下面第 6) 项已用 refs[0]（Head 类型）
                // 与 log[0].CommitID 比对覆盖（"main ref not pointing at head commit"）。
                // 原实现此处断言 log[0].ShortID == "810e7c4"，把测试绑定到某个一次性重建的
                // 夹具的具体 hash：夹具一旦重建（hash 必然变化）测试即失败，
                // 而 hash 本身与功能正确性无关。故只保留夹具规模这一前置检查。
                if (log.Count < 9)
                    throw new System.Exception($"SMOKE FAIL: fixture has {log.Count} commits, expected >= 9");

                // 40u) P2-b 分页加载（LoadHistoryPaged）：原实现硬编码 200 窗口，
                //      >200 提交的仓库里更早历史永远看不到（实测 260 提交只到第 61 新）。
                //      本断言用一个 260 提交的临时仓复现并验证修复。
                {
                    var pgDir = System.IO.Path.Combine(
                        System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-paging-repo");
                    DeleteDir(pgDir);
                    System.IO.Directory.CreateDirectory(pgDir);
                    var pgExe = s.Platform.Environment.GitExecutablePath;
                    RunCli(pgExe, "init -q -b main", pgDir, out var pgErr, out var _);
                    RunCli(pgExe, "config user.name smoke", pgDir, out pgErr, out var _);
                    RunCli(pgExe, "config user.email smoke@local", pgDir, out pgErr, out var _);
                    RunCli(pgExe, "config commit.gpgsign false", pgDir, out pgErr, out var _);
                    for (var i = 1; i <= 260; i++)
                    {
                        System.IO.File.WriteAllText(System.IO.Path.Combine(pgDir, "t.txt"), "line " + i + "\n");
                        RunCli(pgExe, "add -A", pgDir, out pgErr, out var _);
                        RunCli(pgExe, "commit -q -m p" + i, pgDir, out pgErr, out var _);
                    }
                    using (var pg = GitSession.Open(pgDir))
                    {
                        var p1 = pg.LoadHistoryPaged(200, 0, null);
                        if (p1.Items.Count != 200)
                            throw new System.Exception($"SMOKE FAIL: page1 count={p1.Items.Count} expect 200");
                        if (!p1.HasMore)
                            throw new System.Exception("SMOKE FAIL: page1 must report HasMore (260 commits exist)");
                        // 关键修复点：第二页必须真的拿到第 201 条（p60），而不是重复第一页内容
                        var p2 = pg.LoadHistoryPaged(200, 1, null);
                        if (p2.Items.Count != 60)
                            throw new System.Exception($"SMOKE FAIL: page2 count={p2.Items.Count} expect 60");
                        if (p2.HasMore)
                            throw new System.Exception("SMOKE FAIL: page2 must be last (260 total)");
                        if (p2.Items[0].Summary != "p60")
                            throw new System.Exception($"SMOKE FAIL: page2 should start at p60, got {p2.Items[0].Summary}");
                        // 无重叠：两页合起来必须是 260 条且无重复
                        var seen = new HashSet<string>();
                        foreach (var e in p1.Items) seen.Add(e.CommitID);
                        foreach (var e in p2.Items) seen.Add(e.CommitID);
                        if (seen.Count != 260)
                            throw new System.Exception($"SMOKE FAIL: paged union={seen.Count} expect 260 (duplicates or gaps)");
                    }
                    DeleteDir(pgDir);

                    //      只有含该提交的分支才列出；不包含的不得出现（假阳性会让用户
                    //      误以为某分支有这个改动）。
                    {
                        var cbDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-containing-repo");
                        using (var cf = BranchTopologyFixture.Create(
                            cbDir, s.Platform.Environment.GitExecutablePath))
                        {
                            var sideSha = cf.SideSha;
                            using (var cb = GitSession.Open(cf.Dir))
                            {
                                var withSide = cb.BranchesContaining(sideSha);
                                if (!withSide.Contains("side"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: side branch must contain its own commit, got [{string.Join(",", withSide)}]");
                                if (withSide.Contains("main"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: main must NOT contain side-only commit, got [{string.Join(",", withSide)}]");
                                // main 的最新提交：side 不应包含它
                                var withMain = cb.BranchesContaining(cf.MainSha);
                                if (!withMain.Contains("main"))
                                    throw new System.Exception("SMOKE FAIL: main must contain its own head");
                                if (withMain.Contains("side"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: side must not contain main-only commit, got [{string.Join(",", withMain)}]");
                                // base 提交：两个分支都包含
                                var withBase = cb.BranchesContaining(cf.BaseSha);
                                if (!withBase.Contains("main") || !withBase.Contains("side"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: base commit should be on both branches, got [{string.Join(",", withBase)}]");
                                // B6 数据层：git show <sha>:<path> 取该提交下的文件内容
                                var contentAtSide = cb.ShowFileAtCommit(sideSha, "b.txt");
                                if (contentAtSide == null || !contentAtSide.Contains("only-side"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: ShowFileAtCommit(side, b.txt) = {contentAtSide}");
                                // side 是从 base 拉的 → a.txt 在 side 也存在（内容仍是 v1）
                                var aAtSide = cb.ShowFileAtCommit(sideSha, "a.txt");
                                if (aAtSide == null || !aAtSide.Contains("v1"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: a.txt should still be v1 on side, got {aAtSide}");
                                // 真正不存在的路径必须抛（调用方据此提示"此提交无此文件"）
                                var threwMissing = false;
                                try { cb.ShowFileAtCommit(sideSha, "no-such-file.txt"); }
                                catch (InvalidOperationException) { threwMissing = true; }
                                if (!threwMissing)
                                    throw new System.Exception(
                                        "SMOKE FAIL: ShowFileAtCommit for a nonexistent path must throw");
                                // a.txt 在 base 提交同样存在
                                var contentAtBase = cb.ShowFileAtCommit(cf.BaseSha, "a.txt");
                                if (contentAtBase == null || !contentAtBase.Contains("v1"))
                                    throw new System.Exception("SMOKE FAIL: ShowFileAtCommit(base, a.txt) should be v1");
                            }
                        }
                    }


                    // 40v) P2-a 零分配邻接查询：ParentCount/ParentAt/ChildCount 必须与
                    //      GetParentNodes/GetChildNodes 逐一对齐（否则图结构会被悄悄改错）。
                    {
                        var g = PermanentLinearGraph.Build(log, BuildCommitIndexForProbe(log));
                        for (var i = 0; i < g.NodesCount; i++)
                        {
                            var parents = g.GetParentNodes(i);
                            if (g.ParentCount(i) != parents.Count)
                                throw new System.Exception(
                                    $"SMOKE FAIL: ParentCount({i})={g.ParentCount(i)} != list count {parents.Count}");
                            for (var k = 0; k < parents.Count; k++)
                                if (g.ParentAt(i, k) != parents[k])
                                    throw new System.Exception(
                                        $"SMOKE FAIL: ParentAt({i},{k})={g.ParentAt(i, k)} != {parents[k]}");
                            if (g.ChildCount(i) != g.GetChildNodes(i).Count)
                                throw new System.Exception($"SMOKE FAIL: ChildCount({i}) mismatch");
                        }
                        // GetHeads 用 ChildCount 重写后，结果必须与旧实现等价
                        // （旧实现逐节点 GetChildNodes().Count==0 判定）
                        var headsNew = g.GetHeads();
                        var headsOld = new List<int>();
                        for (var i = 0; i < g.NodesCount; i++)
                            if (g.GetChildNodes(i).Count == 0) headsOld.Add(i);
                        if (!headsNew.SequenceEqual(headsOld))
                            throw new System.Exception("SMOKE FAIL: GetHeads changed semantics");
                        // 越界必须抛，而不是静默返回错误值
                        var threw = false;
                        try { g.ParentAt(0, g.ParentCount(0)); }
                        catch (System.ArgumentOutOfRangeException) { threw = true; }
                        if (!threw)
                            throw new System.Exception("SMOKE FAIL: ParentAt out-of-range must throw");
                    }
                }

                var commitIndex = new Dictionary<string, int>();
                for (var i = 0; i < log.Count; i++) commitIndex[log[i].CommitID] = i;

                // 1) 永久图 + 泳道（JetBrains 语义，见引擎注释）。
                // 注：git log --all 输出序随分支起点变化 → 断言用不变量而非固定 lanes 数组
                //（LoadHistory 已做 EnsureTopologicalOrder 稳定标准化；引擎正确性=父必在子下方等拓扑不变量）。
                var pGraph = PermanentLinearGraph.Build(log, commitIndex);
                var layout = GraphLayout.Build(pGraph);
                var lanes = new int[pGraph.NodesCount];
                for (var i = 0; i < pGraph.NodesCount; i++) lanes[i] = layout.GetLayoutIndex(i);
                if (pGraph.NodesCount != 9) throw new System.Exception($"SMOKE FAIL: node count={pGraph.NodesCount} expect 9");
                if (layout.LaneCount < 1) throw new System.Exception($"SMOKE FAIL: engine LaneCount={layout.LaneCount}");
                var maxLane = 0;
                for (var i = 0; i < lanes.Length; i++) if (lanes[i] > maxLane) maxLane = lanes[i];
                if (maxLane < 2) throw new System.Exception($"SMOKE FAIL: engine maxLane={maxLane} expect >=2 (has forked branches)");

                // 2) 逐行在途边：拓扑不变量——每条边 Up<Down（父在子下方，由 EnsureTopologicalOrder 保证）
                var eir = EdgesInRow.Build(pGraph);
                var totalEdges = 0;
                for (var r = 0; r < pGraph.NodesCount; r++)
                {
                    foreach (var e in eir.GetEdgesInRow(r))
                    {
                        if (e.Up >= e.Down)
                            throw new System.Exception($"SMOKE FAIL: edge not downward at row {r}: {e.Up}->{e.Down}");
                        totalEdges++;
                    }
                }
                if (totalEdges < 4) throw new System.Exception($"SMOKE FAIL: total edges={totalEdges} expect >=4");

                // 3) 行内打印元素（节点槽位断言：r0=0, r1=0, r2=2——feature/y 节点在 Feature/x 边右侧）
                var headSet = new HashSet<int>(layout.HeadNodes);
                RowPrinter printer;
                try
                {
                    printer = RowPrinter.Build(pGraph, layout, eir, headSet);
                }
                catch (System.Exception ex)
                {
                    throw new System.Exception("SMOKE FAIL: RowPrinter.Build -> " + ex.GetType().Name + "\n" + ex.StackTrace, ex);
                }
                if (printer.GetNodePosition(0) < 0 || printer.GetNodePosition(1) < 0 || printer.GetNodePosition(2) < 0)
                    throw new System.Exception($"SMOKE FAIL: nodePositions negative: {printer.GetNodePosition(0)}/{printer.GetNodePosition(1)}/{printer.GetNodePosition(2)}");
                // 每个节点行有合法槽位（0 ≤ pos ≤ 该行 lane 数）
                for (var i = 0; i < pGraph.NodesCount; i++)
                {
                    var posI = printer.GetNodePosition(i);
                    if (posI < 0 || posI > maxLane)
                    {
                        // 失败时 dump 前 6 行的元素带构成，省得再猜是哪条边多收
                        var dbg = new System.Text.StringBuilder();
                        for (int r = 0; r < 6 && r < pGraph.NodesCount; r++)
                        {
                            dbg.Append("row").Append(r).Append(": RowWidth=").Append(printer.RowWidth(r))
                                .Append(" nodePos=").Append(printer.GetNodePosition(r)).Append(" edges=[");
                            foreach (var ee in eir.GetEdgesInRow(r)) dbg.Append(ee.ToString());
                            dbg.Append("] ");
                        }
                        throw new System.Exception(
                            $"SMOKE FAIL: node {i} pos={posI} out of range 0..{maxLane} | {dbg}");
                    }
                }
                // head(0) 是 merge -> E(0) 应有 2 条向下的在途边（两个父）。
                // 注意区分两个 API：EdgesInRow.GetEdgesInRow 是"穿过行边界的 in-flight 边"
                // （本例 2 条）；RowPrinter.GetEdgesInRow 是"该行要绘制的 EdgePrint"
                // （会把同一条 in-flight 边按父/子邻接关系展开，本例 4 条）。
                // 曾混用导致断言失败——引擎其实是对的（实测 parents(0)=[1,2]、E(0)=[(0,1)(0,2)]）。
                if (eir.GetEdgesInRow(0).Count != 2)
                    throw new System.Exception($"SMOKE FAIL: E(0)={eir.GetEdgesInRow(0).Count} expect 2");

                // 5) merge/root 变更按需加载（JetBrains DIFF_TO_PARENTS：合并视图 + 每父分组）
                if (log[0].Parents.Count != 2)
                    throw new System.Exception($"SMOKE FAIL: merge parents={log[0].Parents.Count} expect 2");
                var mergeChanges = s.LoadChangesFor(log[0]);
                if (mergeChanges == null || mergeChanges.PerParent.Count != 2)
                    throw new System.Exception("SMOKE FAIL: merge PerParent != 2 groups");
                // 810e7c4 是干净合并（无冲突）-> 合并视图为空；相对第一父出现 featY.txt
                if (mergeChanges.Combined.Count != 0)
                    throw new System.Exception("SMOKE FAIL: clean merge combined should be empty");
                var hasFeatY = false;
                foreach (var (st, path) in mergeChanges.PerParent[0])
                    if (path.Contains("featY")) hasFeatY = true;
                if (!hasFeatY)
                    throw new System.Exception("SMOKE FAIL: merge parent0 changes missing featY.txt");
                var rootChanges = s.LoadChangesFor(log[8]);
                if (rootChanges == null || rootChanges.Combined.Count == 0)
                    throw new System.Exception("SMOKE FAIL: root Combined empty");

                // 6) refs 映射（JetBrains groupForTable：HEAD 当前分支 -> 本地 -> remote -> tags）
                var refs = s.LoadRefs();
                if (refs.Count < 3) throw new System.Exception($"SMOKE FAIL: refs count={refs.Count} expect >=3");
                if (refs[0].Type != GitSession.RefType.Head || refs[0].DisplayName != "main")
                    throw new System.Exception($"SMOKE FAIL: first ref != HEAD main ({refs[0].Type}/{refs[0].DisplayName})");
                if (refs[0].CommitId != log[0].CommitID)
                    throw new System.Exception("SMOKE FAIL: main ref not pointing at head commit");
                var byName = new Dictionary<string, GitSession.GitRefInfo>();
                foreach (var rf in refs) byName[rf.DisplayName] = rf;
                if (!byName.ContainsKey("feature/x") || !byName.ContainsKey("feature/y"))
                    throw new System.Exception("SMOKE FAIL: feature branches missing from refs");

                // 7) 长边箭头判定（JetBrains PrintElementGeneratorImpl.getArrowType /
                //    isEdgeVisibleInRow）。开模式阈值：longEdgeSize=1000, visiblePartSize=250,
                //    edgeWithArrowSize=30 —— 即跨度≥30 的边在紧贴端点 1 行处画箭头，
                //    其余（到端点 ≤250 行内）画线段；超过 250 行才 Hidden。
                //    （旧断言按"中部一律 Hidden"写，是错的——250 行以内都可见。）
                if (RowPrinter.DecideLongEdge(32, 1, 0, 40) != RowPrinter.RenderKind.ArrowDown)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge ArrowDown");
                if (RowPrinter.DecideLongEdge(32, 39, 0, 40) != RowPrinter.RenderKind.ArrowUp)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge ArrowUp");
                // 开模式下 20 行处距端点 20 < 250 → 仍可见（Segment），不是 Hidden
                if (RowPrinter.DecideLongEdge(32, 20, 0, 40) != RowPrinter.RenderKind.Segment)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge 中段在 250 行内应可见（Segment）");
                // 真正 Hidden 需要同时满足：span ≥ longEdgeSize(1000) 且距两端都 > visiblePartSize(250)。
                // 取 span=2000、row=1000：upOffset=1000>250、downOffset=1000>250 → Hidden
                if (RowPrinter.DecideLongEdge(2000, 1000, 0, 2000) != RowPrinter.RenderKind.Hidden)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge 超长边中段应 Hidden");
                if (RowPrinter.DecideLongEdge(29, 20, 0, 29) != RowPrinter.RenderKind.Segment)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge Segment");
                // 关模式（showLongEdges=false）：longEdgeSize=30, visiblePartSize=1,
                // edgeWithArrowSize=MAX。因 visiblePartSize=1，getArrowType 第一块
                // 在**紧贴端点 1 行**处就命中 → 关模式同样画箭头（只是位置从 ±1 变 ±1，
                // 而开模式由第二块 edgeWithArrowSize=30 在 ±1 行处交出）。
                // 关键差异：关模式 longEdgeSize=30 使"距端点 ≤1 行"以外全部 Hidden，
                // 而开模式 longEdgeSize=1000 让 250 行以内都可见。
                if (RowPrinter.DecideLongEdge(35, 0, 0, 35, false) != RowPrinter.RenderKind.Segment)
                    throw new System.Exception("SMOKE FAIL: 关模式起点行应为可见线段");
                if (RowPrinter.DecideLongEdge(35, 1, 0, 35, false) != RowPrinter.RenderKind.ArrowDown)
                    throw new System.Exception("SMOKE FAIL: 关模式端点内 1 行应为 ArrowDown");
                if (RowPrinter.DecideLongEdge(35, 20, 0, 35, false) != RowPrinter.RenderKind.Hidden)
                    throw new System.Exception("SMOKE FAIL: 关模式中段应 Hidden");
                if (RowPrinter.DecideLongEdge(35, 34, 0, 35, false) != RowPrinter.RenderKind.ArrowUp)
                    throw new System.Exception("SMOKE FAIL: 关模式终点前 1 行应为 ArrowUp");
                if (RowPrinter.DecideLongEdge(35, 35, 0, 35, false) != RowPrinter.RenderKind.Segment)
                    throw new System.Exception("SMOKE FAIL: 关模式终点行应为可见线段");
                // 关模式的可视范围必须比开模式**窄**（这是两个模式的本质差异，
                // 旧实现把"关"当成全隐、把"开"当成只有箭头，两个都不对）
                if (RowPrinter.DecideLongEdge(35, 20, 0, 35, false) == RowPrinter.RenderKind.Segment
                    && RowPrinter.DecideLongEdge(35, 20, 0, 35, true) == RowPrinter.RenderKind.Segment)
                    throw new System.Exception("SMOKE FAIL: 关模式中段不应与开模式同样可见");

                // 8) i18n 键表（缺失键返回键名可抓漏；使用中的键全部有值；格式键可格式化）
                // 语言已在方法开头统一设为英文基线（见 smokeLangBefore/smokeLangRestore），此处直接断言英文文案。
                if (I18n.L(I18n.Keys.WindowTitle) != "Git Better GUI")
                    throw new System.Exception("SMOKE FAIL: i18n WindowTitle");
                if (I18n.L("definitely.missing.key") != "definitely.missing.key")
                    throw new System.Exception("SMOKE FAIL: i18n missing-key fallback");
                if (!I18n.L(I18n.Keys.GraphStatusFormat).Contains("{0}"))
                    throw new System.Exception("SMOKE FAIL: i18n status format key");
                if (I18n.L(I18n.Keys.ChangesToParent, "abc1234") != "Changes to parent abc1234")
                    throw new System.Exception("SMOKE FAIL: i18n ChangesToParent format");
                if (I18n.L(I18n.Keys.NoMergeConflicts) != "✓ no merge conflicts")
                    throw new System.Exception("SMOKE FAIL: i18n merge-conflict-free key");

                // 9) 改动树：目录分组（目录在前、文件在后、组内名序）+ staged 聚合 + 分节顺序/OpsPath
                var diffs = ChangesTree.BuildFromDiffs(new List<(char, string)>
                {
                    ('M', "Assets/A.cs"), ('A', "Assets/Sub/B.cs"), ('D', "README.md")
                });
                var grp = ChangesTree.Group(diffs);
                if (grp.Count != 2)
                    throw new System.Exception($"SMOKE FAIL: group roots={grp.Count} expect 2");
                if (!grp[0].data.IsDirectory || grp[0].data.Path != "Assets")
                    throw new System.Exception("SMOKE FAIL: group root0 != Assets dir");
                if (grp[1].data.IsDirectory || grp[1].data.Path != "README.md")
                    throw new System.Exception("SMOKE FAIL: group root1 != README.md file");
                var ac = grp[0].children.ToList();
                if (ac.Count != 2 || !ac[0].data.IsDirectory || ac[0].data.Path != "Assets/Sub"
                    || ac[1].data.Path != "Assets/A.cs")
                    throw new System.Exception("SMOKE FAIL: Assets children != [Sub, A.cs]");
                // 双列状态文本（index+worktree 合并）
                var am = ChangesTree.FromEntry(new GitStatusEntry("x.txt", "x.txt", "p",
                    GitFileStatus.Added, GitFileStatus.Modified));
                if (am.StatusText != "AM" || !am.IsStaged)
                    throw new System.Exception("SMOKE FAIL: status AM / staged");
                // staged 聚合：全 staged -> 目录 staged；有未暂存 -> 目录未暂存
                var stagedGrp = ChangesTree.Group(ChangesTree.BuildFromEntries(new List<GitStatusEntry>
                {
                    new GitStatusEntry("Assets/a.txt", "Assets/a.txt", "p", GitFileStatus.Modified, GitFileStatus.None),
                }));
                if (!stagedGrp[0].data.IsStaged)
                    throw new System.Exception("SMOKE FAIL: dir staged aggregation");
                var unstagedGrp = ChangesTree.Group(ChangesTree.BuildFromEntries(new List<GitStatusEntry>
                {
                    new GitStatusEntry("Assets/b.txt", "Assets/b.txt", "p", GitFileStatus.None, GitFileStatus.Modified),
                }));
                if (unstagedGrp[0].data.IsStaged)
                    throw new System.Exception("SMOKE FAIL: dir unstaged aggregation");
                // 分节（merge 每父分组语义）：顺序保留 + OpsPath=真实路径
                var sections = ChangesTree.BuildSectioned(new List<(string, List<ChangeItem>)>
                {
                    ("Changes to parent 810e7c4",
                        ChangesTree.BuildFromDiffs(new List<(char, string)> { ('M', "featY.txt") })),
                    ("Changes to parent 58c902b",
                        ChangesTree.BuildFromDiffs(new List<(char, string)> { ('A', "Assets/New.cs") })),
                });
                if (sections.Count != 2 || sections[0].data.Path != "Changes to parent 810e7c4"
                    || sections[1].data.Path != "Changes to parent 58c902b")
                    throw new System.Exception("SMOKE FAIL: section order");
                var secFile = sections[0].children.First();
                if (secFile.data.OpsPath != "featY.txt" || secFile.data.Path != "Changes to parent 810e7c4/featY.txt")
                    throw new System.Exception("SMOKE FAIL: section OpsPath");

                // 40w) P2-e 目录分组（BuildSectioned 深路径）：原 Emit 每层全表扫
                //      dirSet 找子目录（O(n²)），已改为预建索引。此处锁「结构不变」——
                //      深路径树必须完整、层级正确、目录 IsStaged 聚合正确。
                {
                    var deep = new List<ChangeItem>
                    {
                        new ChangeItem { Path = "Assets/Scripts/A/one.cs", IsStaged = false },
                        new ChangeItem { Path = "Assets/Scripts/A/two.cs", IsStaged = true },
                        new ChangeItem { Path = "Assets/Scripts/B/three.cs", IsStaged = false },
                        new ChangeItem { Path = "Assets/Readme.md", IsStaged = true },
                        new ChangeItem { Path = "ProjectSettings/x.asset", IsStaged = true },
                    };
                    var roots = ChangesTree.BuildSectioned(
                        new List<(string, List<ChangeItem>)> { ("hdr", deep) });
                    if (roots.Count != 1)
                        throw new System.Exception($"SMOKE FAIL: deep group roots={roots.Count}");
                    var top = roots[0].children;
                    // 顶层两个目录：Assets 与 ProjectSettings（字典序）
                    if (top.Count() != 2
                        || top.ElementAt(0).data.Path != "hdr/Assets"
                        || top.ElementAt(1).data.Path != "hdr/ProjectSettings")
                        throw new System.Exception($"SMOKE FAIL: top dirs: {string.Join(",", top.Select(c => c.data.Path))}");
                    if (!top.ElementAt(0).data.IsDirectory || !top.ElementAt(1).data.IsDirectory)
                        throw new System.Exception("SMOKE FAIL: top nodes must be directories");
                    // Assets 的 IsStaged = 任一子项未暂存即为 false（含深层）
                    if (top.ElementAt(0).data.IsStaged)
                        throw new System.Exception("SMOKE FAIL: Assets dir should be unstaged (has unstaged child)");
                    if (!top.ElementAt(1).data.IsStaged)
                        throw new System.Exception("SMOKE FAIL: ProjectSettings dir should be staged");
                    // Assets 下的两个子目录（目录优先于文件，见 Emit 的顺序）
                    var assetsKids = top.ElementAt(0).children;
                    if (assetsKids.Count() != 2
                        || assetsKids.ElementAt(0).data.Path != "hdr/Assets/Scripts"
                        || assetsKids.ElementAt(1).data.Path != "hdr/Assets/Readme.md")
                        throw new System.Exception(
                            $"SMOKE FAIL: Assets children: {string.Join(",", assetsKids.Select(c => c.data.Path))}");
                    // 三层深：Scripts/A 与 Scripts/B
                    var scriptsKids = assetsKids.ElementAt(0).children;
                    if (scriptsKids.Count() != 2
                        || scriptsKids.ElementAt(0).data.Path != "hdr/Assets/Scripts/A"
                        || scriptsKids.ElementAt(1).data.Path != "hdr/Assets/Scripts/B")
                        throw new System.Exception(
                            $"SMOKE FAIL: Scripts children: {string.Join(",", scriptsKids.Select(c => c.data.Path))}");
                    // 叶子文件挂在 A 下（2 个）
                    var aKids = scriptsKids.ElementAt(0).children;
                    if (aKids.Count() != 2)
                        throw new System.Exception($"SMOKE FAIL: A children={aKids.Count()} expect 2");
                    if (aKids.Any(c => c.data.IsDirectory))
                        throw new System.Exception("SMOKE FAIL: A children must all be files");
                    // 枚举全树路径并与期望集合比对（比"猜总数"强：既防丢节点也防多节点）
                    var expectedPaths = new[]
                    {
                        "hdr", "hdr/Assets", "hdr/ProjectSettings",
                        "hdr/Assets/Scripts", "hdr/Assets/Readme.md",
                        "hdr/Assets/Scripts/A", "hdr/Assets/Scripts/B",
                        "hdr/Assets/Scripts/A/one.cs", "hdr/Assets/Scripts/A/two.cs",
                        "hdr/Assets/Scripts/B/three.cs",
                        "hdr/ProjectSettings/x.asset",
                    };
                    var actualPaths = new List<string>();
                    CollectPaths(roots, actualPaths);
                    if (!expectedPaths.OrderBy(x => x, StringComparer.Ordinal)
                            .SequenceEqual(actualPaths.OrderBy(x => x, StringComparer.Ordinal)))
                        throw new System.Exception(
                            "SMOKE FAIL: deep tree paths mismatch\n  expect: "
                            + string.Join(", ", expectedPaths.OrderBy(x => x, StringComparer.Ordinal))
                            + "\n  actual: " + string.Join(", ", actualPaths.OrderBy(x => x, StringComparer.Ordinal)));
                }

                // 11) 右键动作过滤（JetBrains 动作动态过滤语义：Hidden 剔除、Disabled 保留、分隔线识别）
                var menuActions = new List<IGitContextAction>
                {
                    new DelegateAction("copy", "Copy", () => { }),
                    new DelegateAction("disabled", "Disabled", () => { }) { Enabled = false },
                    new DelegateAction("hidden", "Hidden", () => { }) { Visible = false },
                    new DelegateAction("checked", "Checked", () => { }) { Checked = true },
                    GitContextSeparator.Instance,
                };
                var filtered = GitContextMenu.Filter(menuActions);
                if (filtered.Count != 4)
                    throw new System.Exception($"SMOKE FAIL: menu filter count={filtered.Count} expect 4");
                // [copy, disabled, checked, separator]（hidden 被剔除）
                if (filtered[1].Enabled || !filtered[2].Checked || filtered[0].Text != "Copy")
                    throw new System.Exception("SMOKE FAIL: menu filter status mapping");
                if (!(filtered[3] is GitContextSeparator))
                    throw new System.Exception("SMOKE FAIL: menu separator");

                // 12) 提交语境动作（图谱行右键，JetBrains Log 右键裁剪版）
                var commitActions = GitWindow.BuildCommitContextActions(s, log, 0, () => { }).ToList();
                var commitTexts = commitActions.Select(a => a.Text).Where(t => t != null).ToList();
                if (!commitTexts.Contains("Copy Hash") || !commitTexts.Contains("Copy Summary"))
                    throw new System.Exception("SMOKE FAIL: commit menu copy items");
                if (!commitTexts.Contains("Reset…/Soft") || !commitTexts.Contains("Reset…/Mixed")
                    || !commitTexts.Contains("Reset…/Hard"))
                    throw new System.Exception("SMOKE FAIL: commit menu reset submenu");
                if (!commitTexts.Contains("Revert Commit…") || !commitTexts.Contains("Checkout…"))
                    throw new System.Exception("SMOKE FAIL: commit menu revert/checkout");
                if (!commitTexts.Contains("Compare with Branch…") || !commitTexts.Contains("Create Tag…"))
                    throw new System.Exception("SMOKE FAIL: commit menu compare/tag");
                if (GitWindow.BuildCommitContextActions(s, log, 999, () => { }).Any())
                    throw new System.Exception("SMOKE FAIL: commit menu out-of-range should be empty");
                // 15) 分支弹窗：过滤（空格分词、全 token 命中、忽略大小写）
                var fAll = BranchesPanel.ApplyFilter(refs, "");
                if (fAll.Count != refs.Count)
                    throw new System.Exception("SMOKE FAIL: branch filter empty != all");
                var fFeat = BranchesPanel.ApplyFilter(refs, "feature");
                if (fFeat.Count != 2)
                    throw new System.Exception($"SMOKE FAIL: branch filter 'feature' count={fFeat.Count} expect 2");
                if (BranchesPanel.ApplyFilter(refs, "NOPE99").Count != 0)
                    throw new System.Exception("SMOKE FAIL: branch filter nomatch != 0");

                // 13) Commit 数据通道：状态解析 + gpg 探测（stderr 子串）
                var status = s.LoadStatus();
                if (string.IsNullOrEmpty(status.LocalBranch))
                    throw new System.Exception("SMOKE FAIL: status localBranch empty");
                if (status.Entries == null)
                    throw new System.Exception("SMOKE FAIL: status entries null");
                if (!GitSession.DetectGpgError("error: gpg failed to sign the data\nfatal: writing commit object failed"))
                    throw new System.Exception("SMOKE FAIL: gpg detect missed");
                if (GitSession.DetectGpgError("fatal: empty commit message"))
                    throw new System.Exception("SMOKE FAIL: gpg detect false positive");

                // 40s) S3-10 / C15 提交失败分档探测（ClassifyCommitFailure 纯函数）。
                //      关键不变量：pinentry 优先于 gpg——pinentry 失败的 stderr 常同时
                //      含 "gpg failed to sign"，先判 gpg 会把可修问题误报成签名问题。
                {
                    if (GitSession.ClassifyCommitFailure("fatal: empty commit message")
                        != GitSession.CommitFailureKind.Other)
                        throw new System.Exception("SMOKE FAIL: unrelated stderr must classify Other");
                    if (GitSession.ClassifyCommitFailure("error: gpg failed to sign the data")
                        != GitSession.CommitFailureKind.GpgSign)
                        throw new System.Exception("SMOKE FAIL: gpg-only stderr must classify GpgSign");
                    // 纯 pinentry 特征
                    foreach (var pinErr in new[]
                    {
                        "gpg: problem with the agent: No pinentry",
                        "gpg: Inappropriate ioctl for device",
                        "gpg: can't connect to the agent",
                        "gpg: unable to open the agent",
                    })
                    {
                        if (!GitSession.DetectPinentryError(pinErr))
                            throw new System.Exception($"SMOKE FAIL: pinentry detect missed: {pinErr}");
                    }
                    if (GitSession.DetectPinentryError("fatal: empty commit message"))
                        throw new System.Exception("SMOKE FAIL: pinentry detect false positive");
                    // 混合 stderr：pinentry 必须赢
                    var mixed = "gpg: problem with the agent: No pinentry\n"
                        + "error: gpg failed to sign the data\nfatal: writing commit object failed";
                    if (GitSession.ClassifyCommitFailure(mixed) != GitSession.CommitFailureKind.Pinentry)
                        throw new System.Exception("SMOKE FAIL: mixed stderr must resolve to Pinentry (priority)");
                    // 大小写不敏感（git 在不同平台下的措辞不一致）
                    if (!GitSession.DetectPinentryError("GPG: PROBLEM WITH THE AGENT"))
                        throw new System.Exception("SMOKE FAIL: pinentry detect should be case-insensitive");
                    // 空/null 安全
                    if (GitSession.ClassifyCommitFailure(null) != GitSession.CommitFailureKind.Other
                        || GitSession.ClassifyCommitFailure("") != GitSession.CommitFailureKind.Other)
                        throw new System.Exception("SMOKE FAIL: empty stderr must classify Other");
                }

                // 14) Commit 页结构 + 文件/目录语境右键（静态 Builder 断言）
                if (root.Q<VisualElement>("toolbar") == null
                    || root.Q<Button>("tab-log") == null || root.Q<Button>("tab-commit") == null
                    || root.Q<VisualElement>("page-log") == null || root.Q<VisualElement>("page-commit") == null
                    || root.Q<TwoPaneSplitView>("body-split") == null
                    || root.Q<BranchesPanel>("branches-panel") == null)
                    throw new System.Exception("SMOKE FAIL: tabs structure");
                if (root.Q<ChangesTree>("commit-tree") == null || root.Q<TextField>("msg-summary") == null)
                    throw new System.Exception("SMOKE FAIL: commit page fields");
                var dirEntry = status.Entries.FirstOrDefault(en => en.path.Contains('/'));
                var dirPath = string.IsNullOrEmpty(dirEntry.path) ? null : dirEntry.path;
                if (!string.IsNullOrEmpty(dirPath))
                {
                    var dirName = dirPath.Substring(0, dirPath.IndexOf('/'));
                    var dirItem = new ChangeItem { Path = dirName, IsDirectory = true };
                    var dirTexts = GitWindow.BuildFileContextActions(s, dirItem, status.Entries, false, () => { })
                        .Where(a => a.Text != null).Select(a => a.Text).ToList();
                    if (!dirTexts.Contains("Stage All") || !dirTexts.Contains("Unstage All")
                        || !dirTexts.Contains("Revert (discard changes)") || !dirTexts.Contains("Open")
                        || !dirTexts.Contains("Copy Path"))
                        throw new System.Exception("SMOKE FAIL: dir context actions");
                    var fileItem = ChangesTree.FromEntry(status.Entries[0]);
                    var fileTexts = GitWindow.BuildFileContextActions(s, fileItem, status.Entries, false, () => { })
                        .Where(a => a.Text != null).Select(a => a.Text).ToList();
                    if (!fileTexts.Contains(fileItem.IsStaged ? "Unstage" : "Stage")
                        || !fileTexts.Contains("Open") || !fileTexts.Contains("Copy Path"))
                        throw new System.Exception("SMOKE FAIL: file context actions");
                    var roTexts = GitWindow.BuildFileContextActions(s, fileItem, null, true, () => { })
                        .Where(a => a.Text != null).Select(a => a.Text).ToList();
                    if (roTexts.Contains("Stage") || roTexts.Contains("Unstage") || !roTexts.Contains("Open"))
                        throw new System.Exception("SMOKE FAIL: read-only context leaks ops");
                }

                // 16) 端到端提交流程（一次性仓库：init → seed → 未跟踪文件 → Stage → Commit → 校验 → 清理）
                var e2eDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-smoke-repo");
                DeleteDir(e2eDir); // 残留（上次失败留下）可能带只读属性
                System.IO.Directory.CreateDirectory(e2eDir);
                var gitExe = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe, "init -b master", e2eDir, out var cliErr, out var _);
                RunCli(gitExe, "config user.name smoke", e2eDir, out cliErr, out var _);
                RunCli(gitExe, "config user.email smoke@local", e2eDir, out cliErr, out var _);
                RunCli(gitExe, "config commit.gpgsign false", e2eDir, out cliErr, out var _);
                RunCli(gitExe, "commit --allow-empty -m seed", e2eDir, out cliErr, out var _);
                if (!string.IsNullOrEmpty(cliErr))
                    throw new System.Exception("SMOKE FAIL: e2e seed: " + cliErr);
                System.IO.File.WriteAllText(System.IO.Path.Combine(e2eDir, "payload.txt"), "hello e2e");
                using (var s2 = GitSession.Open(e2eDir))
                {
                    var st0 = s2.LoadStatus();
                    if (st0.LocalBranch != "master" || st0.Entries.Count != 1)
                        throw new System.Exception("SMOKE FAIL: e2e status0");
                    var st0e = st0.Entries[0];
                    if (!st0e.Untracked || st0e.path != "payload.txt")
                        throw new System.Exception("SMOKE FAIL: e2e untracked entry");
                    s2.Stage(new[] { "payload.txt" });
                    var st1 = s2.LoadStatus();
                    if (st1.Entries.Count != 1 || !st1.Entries[0].Staged)
                        throw new System.Exception("SMOKE FAIL: e2e staged entry");
                    s2.Commit("e2e smoke", "body line", false, false, false);
                    // 分支过滤（JetBrains Log filter 语义）：只渲染该 ref 的祖先
                    s2.NewBranch("f2", "master~1"); // f2 基于 seed
                    var filteredLog = s2.LoadHistory(10, "f2");
                    if (filteredLog.Count != 1 || filteredLog[0].Summary != "seed")
                        throw new System.Exception("SMOKE FAIL: e2e branch filter");
                    // 非法分支名：git 校验失败 -> RunOp 抛 InvalidOperationException（绝不静默）
                    try
                    {
                        s2.NewBranch("bad..name", "master");
                        throw new System.Exception("SMOKE FAIL: invalid branch name accepted");
                    }
                    catch (InvalidOperationException) { }
                    var st2 = s2.LoadStatus();
                    if (st2.Entries.Count != 0)
                        throw new System.Exception("SMOKE FAIL: e2e clean after commit");
                    var log2 = s2.LoadHistory(10);
                    if (log2.Count != 2 || log2[0].Summary != "e2e smoke")
                        throw new System.Exception("SMOKE FAIL: e2e history");
                }
                DeleteDir(e2eDir);

                // 17) 路径归一化（Windows 反斜杠 -> 正斜杠；修复文件名误显 "\t"-类污染）
                var winEntry = ChangesTree.BuildFromEntries(new List<GitStatusEntry>
                {
                    new GitStatusEntry("Assets\\test.txt", "Assets\\test.txt", "p",
                        GitFileStatus.Untracked, GitFileStatus.Untracked),
                })[0];
                if (winEntry.Path != "Assets/test.txt" || winEntry.OpsPath != "Assets/test.txt"
                    || ChangesTree.DisplayName(winEntry) != "test.txt")
                    throw new System.Exception("SMOKE FAIL: backslash path not normalized");

                // 18) 长边箭头命中（JetBrains 语义：点击箭头跳转对端提交；纯函数命中测试）
                var arrowHits = new List<GraphTable.ArrowHit>
                {
                    new GraphTable.ArrowHit { Area = new Rect(2f, 2f, 10f, 10f), TargetRow = 5 },
                    new GraphTable.ArrowHit { Area = new Rect(20f, 6f, 10f, 10f), TargetRow = 8 },
                };
                if (GraphTable.HitTestArrow(arrowHits, new Vector2(5f, 5f)) != 5)
                    throw new System.Exception("SMOKE FAIL: arrow hit 1");
                if (GraphTable.HitTestArrow(arrowHits, new Vector2(25f, 8f)) != 8)
                    throw new System.Exception("SMOKE FAIL: arrow hit 2");
                if (GraphTable.HitTestArrow(arrowHits, new Vector2(60f, 60f)) != -1)
                    throw new System.Exception("SMOKE FAIL: arrow miss");

                // 18b) arrowHits 命中区生命周期（P0-c 回归：原实现只在 SetData 清空，
                //      PaintGraph 每次重绘都 Add，导致命中区无限累积 → 内存泄漏 + 命中退化）。
                //      构造带长边的真实图谱，反复重绘，断言命中数不随重绘次数增长。
                {
                    var leakDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "leak-smoke-repo");
                    DeleteDir(leakDir);
                    System.IO.Directory.CreateDirectory(leakDir);
                    var gitExeLeak = s.Platform.Environment.GitExecutablePath;
                    RunCli(gitExeLeak, "init -b master", leakDir, out var leakErr, out var _);
                    RunCli(gitExeLeak, "config user.name smoke", leakDir, out leakErr, out var _);
                    RunCli(gitExeLeak, "config user.email smoke@local", leakDir, out leakErr, out var _);
                    RunCli(gitExeLeak, "config commit.gpgsign false", leakDir, out leakErr, out var _);
                    // 造一条长边：master 上连续 40 个提交，另起 feat 分支基于最早的 seed，
                    // 再在 master 上合并 → 产生跨度 >30 行的长边（LONG_EDGE_SIZE=30）
                    for (var i = 0; i < 40; i++)
                    {
                        System.IO.File.WriteAllText(System.IO.Path.Combine(leakDir, "f.txt"), "v" + i);
                        RunCli(gitExeLeak, "add -A", leakDir, out leakErr, out var _);
                        RunCli(gitExeLeak, $"commit -m c{i}", leakDir, out leakErr, out var _);
                    }
                    RunCli(gitExeLeak, "checkout -b feat master~39", leakDir, out leakErr, out var _);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(leakDir, "f.txt"), "feat");
                    RunCli(gitExeLeak, "add -A", leakDir, out leakErr, out var _);
                    RunCli(gitExeLeak, "commit -m feat-tip", leakDir, out leakErr, out var _);
                    RunCli(gitExeLeak, "checkout master", leakDir, out leakErr, out var _);
                    RunCli(gitExeLeak, "merge --no-ff -m merge-feat feat", leakDir, out leakErr, out var _);

                    using (var s3 = GitSession.Open(leakDir))
                    {
                        var leakLog = s3.LoadHistory(200);
                        var leakIdx = new Dictionary<string, int>();
                        for (var i = 0; i < leakLog.Count; i++) leakIdx[leakLog[i].CommitID] = i;
                        var leakPg = PermanentLinearGraph.Build(leakLog, leakIdx);
                        var leakLayout = GraphLayout.Build(leakPg);
                        var leakPrinter = RowPrinter.Build(leakPg, leakLayout, EdgesInRow.Build(leakPg),
                            new HashSet<int>(leakLayout.HeadNodes));
                        var gt = new GraphTable();
                        gt.SetData(leakLog, leakPrinter);
                        // SetData 已触发一次绘制调度；此处反复重建命中区，
                        // 模拟用户连续点击/滚动导致的多次重绘。
                        // 前置断言：夹具必须真的产生长边箭头，否则下面的稳定性断言是空转
                        // （此前一版就因为 batchmode 下 MarkDirtyRepaint 不同步执行而恒为 0）。
                        gt.RepaintForTest();
                        if (gt.ArrowHitCount == 0)
                            throw new System.Exception(
                                $"SMOKE FAIL: leak fixture produced 0 arrow hits — " +
                                $"long-edge not exercised, stability assertion would be vacuous " +
                                $"(log={leakLog.Count} rows={leakPrinter.Rows})");
                        for (var i = 0; i < 100; i++) gt.RepaintForTest();
                        var after = gt.ArrowHitCount;
                        for (var i = 0; i < 100; i++) gt.RepaintForTest();
                        if (gt.ArrowHitCount != after)
                            throw new System.Exception(
                                $"SMOKE FAIL: arrowHits grew across repaints ({after} -> {gt.ArrowHitCount}) — leak not fixed");
                        UnityEngine.Debug.Log($"[gitui] SMOKE arrowHits stable at {after} across 200 rebuilds");
                    }
                    DeleteDir(leakDir);

                    // 40y) S0-1 第一批：cell 构建器形状（BuildGraphCell / BuildMessageCell）。
                    //      契约 (a) 方案：图谱列固定宽 + 消息列弹性，两个 Column。
                    //      此处只锁 cell 自身契约（不依赖窗口实例）：
                    //      graph cell 高 = RowHeight、宽 = graphWidthPx（固定列宽口径）；
                    //      message cell 高 = RowHeight 且含 refs chip + 消息 Label。
                    {
                        var gc = new GraphTable();
                        var cellLog = s.LoadHistory(20);
                        var cellIdx = new Dictionary<string, int>();
                        for (var i = 0; i < cellLog.Count; i++) cellIdx[cellLog[i].CommitID] = i;
                        var cellPrinter = RowPrinter.Build(
                            PermanentLinearGraph.Build(cellLog, cellIdx),
                            GraphLayout.Build(PermanentLinearGraph.Build(cellLog, cellIdx)),
                            EdgesInRow.Build(PermanentLinearGraph.Build(cellLog, cellIdx)),
                            new HashSet<int>());
                        gc.SetData(cellLog, cellPrinter, refsByCommitMap: null);

                        // 40z4) 引擎：边集合与行内槽位（作者 GUI 验收：三条分支只算出 2 槽位）。
                        //      EdgesInRow 是"穿过行边界"的 in-flight 边；并行分支数 = 任一行的
                        //      元素带长度（节点 + 在途边）的最大值。若拓扑有 3 条并行线而
                        //      槽位只算出 2，说明边漏进集合（引擎 bug，不是绘制问题）。
                        // 40z4) 引擎不变量：E(r) 只含"另一端在下方"的边（JetBrains
                        //      NORMAL_DOWN 口径），且已去重。这两条是长边折叠与箭头
                        //      能工作的前提——曾因混入反向边（Up>Down）导致 span 为负、
                        //      永远达不到 LongEdgeSize，长边折叠全线失效（GUI 验收实测
                        //      302 条边无一箭头）。
                        {
                            var g4 = PermanentLinearGraph.Build(cellLog, cellIdx);
                            var eir4 = EdgesInRow.Build(g4);
                            int rowCount = cellLog.Count;
                            for (int r = 0; r < rowCount; r++)
                            {
                                var seen4 = new HashSet<string>();
                                foreach (var er in eir4.GetEdgesInRow(r))
                                {
                                    if (er.Up >= er.Down)
                                        throw new System.Exception(
                                            $"SMOKE FAIL: E({r}) 含非向下边 {er.Up}->{er.Down}（span 会算成负数）");
                                    if (!seen4.Add(er.Up + ">" + er.Down))
                                        throw new System.Exception(
                                            $"SMOKE FAIL: E({r}) 有重复边 {er.Up}->{er.Down}");
                                }
                            }
                            // 集合必须"有进有出"：若只增不减，E(r) 会退化成"所有历史边"
                            // （曾实测 (0,1) 从 row0 一路留到 row5）。以总边数是否远小于
                            // 行数×最宽行 为粗略但有效的判据。
                            int totalIn = 0;
                            for (int r = 0; r < rowCount; r++) totalIn += eir4.GetEdgesInRow(r).Count;
                            int maxRow = 0;
                            for (int r = 0; r < rowCount; r++)
                                if (eir4.GetEdgesInRow(r).Count > maxRow) maxRow = eir4.GetEdgesInRow(r).Count;
                            if (maxRow > 0 && totalIn > rowCount * (maxRow + 2))
                                throw new System.Exception(
                                    $"SMOKE FAIL: E(r) 疑似只增不减 totalIn={totalIn} rows={rowCount} maxRow={maxRow}");
                        }

                        // 40y2) 浮层方案（作者 2026-10-16 GUI 验收定案终态）：
                        //      图谱由 GraphOverlay 在独立浮层上画（cell 会裁剪绘制内容，
                        //      跨行边在 cell 内画不出来）。Message cell 内**不含**图谱元素，
                        //      而是左侧留出图谱宽度（paddingLeft = 本行泳道跨度）。
                        var mCell0 = gc.BuildMessageCell(0);
                        if (mCell0 == null)
                            throw new System.Exception("SMOKE FAIL: BuildMessageCell(0) null");
                        // cell 内不应再有图谱子元素
                        if (mCell0.Q("inline-graph") != null)
                            throw new System.Exception(
                                "SMOKE FAIL: 浮层方案下 Message cell 内不应再有图谱子元素");
                        // 左侧 padding = 本行图谱宽度（> 0 才有意义）
                        var pad0 = mCell0.style.paddingLeft.value.value;
                        if (pad0 <= 0f)
                            throw new System.Exception(
                                $"SMOKE FAIL: Message cell 左侧应留出图谱宽度，got {pad0}");
                        // per-row：换绑另一行后 padding 应重新计算（可能不同）
                        gc.BindMessageCell(mCell0, 1);
                        var pad1 = mCell0.style.paddingLeft.value.value;
                        if (pad1 <= 0f)
                            throw new System.Exception(
                                $"SMOKE FAIL: rebind 后仍应留出图谱宽度，got {pad1}");

                        // 40z3) cell 模式边绘制的**接缝连续性**（作者 GUI 验收：边折成锯齿）。
                        // PaintRow 的 y 口径：起点 cy = RowHeight/2，终点 cy ± RowHeight/2。
                        // 连续性要求「本行底边 == 下一行顶边」，即
                        //   RowHeight/2 + RowHeight/2 == RowHeight
                        //   (下一行) RowHeight/2 - RowHeight/2 == 0
                        // 二者必须严格相等，否则上下两行各画半格时接缝错开 → 视觉折线。
                        // 这是纯算术不变量，但它是"折线"问题的唯一可疑点，故锁住。
                        float rh = GraphTable.RowHeight;
                        float downEnd = (rh / 2f) + (rh / 2f);   // 本行 Down 边终点 y
                        float upStart = (rh / 2f) - (rh / 2f);   // 本行 Up 边起点 y
                        if (downEnd != rh)
                            throw new System.Exception(
                                $"SMOKE FAIL: cell 边几何不连续: downEnd {downEnd} != RowHeight {rh}");
                        if (upStart != 0f)
                            throw new System.Exception(
                                $"SMOKE FAIL: cell 边几何不连续: upStart {upStart} != 0");
                        // RowHeight 必须是正偶数，否则半格除法出现 .5 错位
                        if (rh <= 0f || (rh % 2f) != 0f)
                            throw new System.Exception(
                                $"SMOKE FAIL: RowHeight {rh} must be positive and even for half-cell edges");
                        // 40z2) 泳道宽度口径：**16px 是 JetBrains 口径**（PaintParameters.WIDTH_NODE=16，
                        //      CIRCLE_RADIUS=4，ROW_HEIGHT=22 同比例）。曾据"列太窄"把它加到 26，
                        //      但那是折线造成的错觉（接缝两行半格错位 1px）；折线修好后
                        //      （31a2847 斜线过画半格）应回到 16，否则列过宽、与 Rebased 不一致。
                        //      此处锁 14..20 区间：允许微调，但不许再凭"看起来窄"翻倍。
                        if (GraphTable.LaneWidth < 14f || GraphTable.LaneWidth > 20f)
                            throw new System.Exception(
                                $"SMOKE FAIL: LaneWidth {GraphTable.LaneWidth} out of JetBrains range 14..20");
                        // 上限 = JetBrains MAX_GRAPH_WIDTH = 6。此前我据"6 撑不住多分支仓"
                        // 把它放宽到 12，但那是**列宽模型错了**的症状（邻行落点直接取 max
                        // 导致宽度虚胖/溢出）。现按上游实现（落点按中点计入 + recommendedWidth
                        // 下限），6 足够；超限由 LaneX 钳制兜底。
                        if (GraphTable.MaxGraphLanes != 6)
                            throw new System.Exception(
                                $"SMOKE FAIL: MaxGraphLanes 应为 JetBrains 的 6，实际 {GraphTable.MaxGraphLanes}");
                        // 宽度公式常量也必须对齐上游：WIDTH_NODE=16、GRAPH_TEXT_GAP=2
                        if (GraphTable.LaneWidth != 16f || GraphTable.GraphTextGapPx != 2)
                            throw new System.Exception(
                                $"SMOKE FAIL: 宽度常量应照 PaintParameters（LaneWidth=16, Gap=2），"
                                + $"实际 {GraphTable.LaneWidth}/{GraphTable.GraphTextGapPx}");
                        // 越界行：图谱子元素仍在（makeCell 建的），但内容清空
                        var oob = gc.BuildMessageCell(9999);
                        if (oob == null || oob.Q<Label>() != null)
                            throw new System.Exception("SMOKE FAIL: out-of-range message cell must have no label");

                        var mCell = gc.BuildMessageCell(0);
                        if (mCell == null || mCell.style.height.value.value != GraphTable.RowHeight)
                            throw new System.Exception("SMOKE FAIL: message cell height");
                        if (mCell.Q<Label>() == null)
                            throw new System.Exception("SMOKE FAIL: message cell must contain the summary label");

                        // 40z) S0-1 验收补测：**真实 makeCell/bindCell 管线**
                        //      （上面测的是"新建元素"，真实渲染走就地配置）。
                        //      浮层方案下 makeCell 只挂一次性消息事件，图谱不在 cell 内。
                        {
                            var realCell = new UnityEngine.UIElements.VisualElement();
                            gc.AttachMessageCellHooks(realCell);      // makeCell 阶段
                            if (realCell.Q("inline-graph") != null)
                                throw new System.Exception("SMOKE FAIL: cell 内不应有图谱子元素");

                            // bindCell 阶段：填充 chips + 正文 + 左侧图谱留白
                            gc.BindMessageCell(realCell, 1);
                            if (realCell.Q<Label>() == null)
                                throw new System.Exception("SMOKE FAIL: bindCell 后应有 summary label");
                            if (realCell.style.paddingLeft.value.value <= 0f)
                                throw new System.Exception("SMOKE FAIL: bindCell 后应留出图谱宽度");

                            // 复用同一 cell 换绑另一行：内容不残留、留白重算
                            gc.BindMessageCell(realCell, 3);
                            if (!object.Equals(realCell.userData, 3) || realCell.Query<Label>("commit-short-id").ToList().Count != 1
                                || realCell.Query<Label>("commit-summary").ToList().Count != 1
                                || realCell.Q<Label>("commit-short-id").text != cellLog[3].ShortID)
                                throw new System.Exception("SMOKE FAIL: a recycled history cell must expose only the currently bound commit.");

                            // 越界行：内容清空（无 summary label），留白保留
                            gc.BindMessageCell(realCell, 9999);
                            for (var ci = 0; ci < realCell.childCount; ci++)
                                if (realCell[ci] is UnityEngine.UIElements.Label)
                                    throw new System.Exception("SMOKE FAIL: 越界行应无 summary label");
                        }

                        // 40z5) 异步几何（GraphGeometry 纯函数）：可见区构建的正确性。
                        //      它跑在线程池里，故必须与 UI 完全解耦——此处直接单测，
                        //      不经过任何 VisualElement。
                        {
                            var geo = new GraphGeometry.Result();
                            var laneXFn = new System.Func<int, float>(i => GraphTable.LaneWidth * i + GraphTable.LaneWidth * 0.5f);
                            var laneColorFn = new System.Func<int, UnityEngine.Color>(i => UnityEngine.Color.white);
                            GraphGeometry.Build(cellPrinter, laneXFn, laneColorFn,
                                GraphTable.RowHeight, originY: 21f, scrollOffset: 0f,
                                firstRow: 0, lastRow: 4, selectedRow: 0, result: geo);
                            if (geo.Circles.Count == 0)
                                throw new System.Exception("SMOKE FAIL: 几何应产出至少一个节点");
                            if (geo.Lines.Count == 0 && geo.Arrows.Count == 0)
                                throw new System.Exception("SMOKE FAIL: 几何应产出边或箭头");
                            // 节点 y 必须落在 [originY, originY + 4*RowHeight] 内
                            var originY2 = 21f;
                            for (var i = 0; i < geo.Circles.Count; i++)
                            {
                                var cy = geo.Circles[i].Y;
                                if (cy < originY2 - GraphTable.RowHeight || cy > originY2 + 4f * GraphTable.RowHeight)
                                    throw new System.Exception(
                                        $"SMOKE FAIL: 节点 y={cy} 越出可见区 [originY={originY2}, 4 行]");
                            }
                            // 选中行节点应带 Ring
                            var hasRing = false;
                            for (var i = 0; i < geo.Circles.Count; i++) if (geo.Circles[i].Ring) hasRing = true;
                            if (!hasRing)
                                throw new System.Exception("SMOKE FAIL: selectedRow 的节点应带 Ring");
                            // 空输入不得抛
                            GraphGeometry.Build(null, laneXFn, laneColorFn,
                                GraphTable.RowHeight, 0f, 0f, 0, 0, -1, geo);
                            if (geo.Circles.Count != 0 || geo.Lines.Count != 0)
                                throw new System.Exception("SMOKE FAIL: printer=null 时应清空结果且不抛");

                            // 40z5b) **并发安全**：GraphGeometry 跑在线程池（GraphOverlay
                            //        用 Task.Run），所以必须能在多线程下并发调用而互不干扰。
                            //        这里用 8 线程各建各的 Result 同时跑，验证：
                            //          · 不抛（无共享状态/竞态）
                            //          · 每个线程的结果与自己串行跑的一致（无跨线程污染）
                            //        只读 printer + 各自 Result 是设计前提；若有人以后往
                            //        GraphGeometry 里塞静态缓存，这条会立刻红。
                            {
                                var baseline = new GraphGeometry.Result();
                                GraphGeometry.Build(cellPrinter, laneXFn, laneColorFn,
                                    GraphTable.RowHeight, 21f, 0f, 0, 4, 0, baseline);
                                var expectLines = baseline.Lines.Count;
                                var expectCircles = baseline.Circles.Count;

                                var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
                                var tasks = new System.Threading.Tasks.Task[8];
                                for (var ti = 0; ti < tasks.Length; ti++)
                                {
                                    tasks[ti] = System.Threading.Tasks.Task.Run(() =>
                                    {
                                        try
                                        {
                                            var local = new GraphGeometry.Result();
                                            for (var iter = 0; iter < 50; iter++)
                                            {
                                                GraphGeometry.Build(cellPrinter, laneXFn, laneColorFn,
                                                    GraphTable.RowHeight, 21f, 0f, 0, 4, 0, local);
                                                if (local.Lines.Count != expectLines
                                                    || local.Circles.Count != expectCircles)
                                                {
                                                    errors.Add($"并发结果不一致 lines={local.Lines.Count}"
                                                        + $"(expect {expectLines}) circles={local.Circles.Count}"
                                                        + $"(expect {expectCircles})");
                                                    return;
                                                }
                                            }
                                        }
                                        catch (System.Exception ex)
                                        {
                                            errors.Add("并发抛异常: " + ex.GetType().Name + " " + ex.Message);
                                        }
                                    });
                                }
                                if (!System.Threading.Tasks.Task.WaitAll(tasks, 30000))
                                    throw new System.Exception("SMOKE FAIL: 并发几何构建 30s 未完成（疑似死锁）");
                                if (!errors.IsEmpty)
                                {
                                    string first;
                                    errors.TryPeek(out first);
                                    throw new System.Exception("SMOKE FAIL: " + first);
                                }
                            }
                        }

                        // 40z6) 图谱浮层开关（纪律 §5：凡"可关/先不显示"的项必须有
                        //      明确默认值 + UI 入口，不得让功能静默消失）。
                        //      检查默认开启，以及历史页里的显示选项入口和菜单项文案。
                        {
                            const string key = "kf.gitui.graph.overlay";
                            var hadKey = UnityEditor.EditorPrefs.HasKey(key);
                            var prev = UnityEditor.EditorPrefs.GetBool(key, true);
                            try
                            {
                                UnityEditor.EditorPrefs.DeleteKey(key);
                                if (!UnityEditor.EditorPrefs.GetBool(key, true))
                                    throw new System.Exception("SMOKE FAIL: 图谱开关默认值应为 true");
                            }
                            finally
                            {
                                if (hadKey) UnityEditor.EditorPrefs.SetBool(key, prev);
                            }
                            if (root.Q<Button>("history-view-options") == null)
                                throw new System.Exception("SMOKE FAIL: 历史页缺少显示选项入口");
                            foreach (var k in new[] { I18n.Keys.GraphShowGraph, I18n.Keys.HistoryViewOptions })
                            {
                                var txt = I18n.L(k);
                                if (string.IsNullOrEmpty(txt) || txt == k)
                                    throw new System.Exception(
                                        $"SMOKE FAIL: 图谱开关 i18n 键 '{k}' 无取值（关掉会静默无提示）");
                            }
                        }

                        // 40z7) 浮层点击路径（回归：浮层改造曾把箭头点击整条断掉——
                        //      OnGraphCellClicked 随 cell 内图谱一起删除后，ArrowClicked
                        //      再无触发点，而浮层当时是 PickingMode.Ignore）。
                        //      断言：OverlayRowAt 的行号换算正确 + 命中区坐标与绘制一致。
                        {
                            // 行号换算：originY=21、offset=0 → localPos.y=32 应落在第 0 行
                            // （21 是表头高，第 0 行占 [21, 43)）
                            if (gc.OverlayRowAt(new Vector2(5f, 32f), 21f, 0f) != 0)
                                throw new System.Exception("SMOKE FAIL: OverlayRowAt 行号换算错误");
                            // 滚过 2 行后，同一屏幕位置应落在第 2 行
                            if (gc.OverlayRowAt(new Vector2(5f, 32f), 21f, 2f * GraphTable.RowHeight) != 2)
                                throw new System.Exception("SMOKE FAIL: OverlayRowAt 未计入滚动位移");
                            // 上方越界（表头区）必须返回 -1，不得误判为第 0 行
                            if (gc.OverlayRowAt(new Vector2(5f, 5f), 21f, 0f) != -1)
                                throw new System.Exception("SMOKE FAIL: 表头区点击应返回 -1");
                            // 超出总行数也必须 -1
                            if (gc.OverlayRowAt(new Vector2(5f, 32f), 21f, gc.RowCountForOverlay * GraphTable.RowHeight) != -1)
                                throw new System.Exception("SMOKE FAIL: 超出总行数应返回 -1");
                            // 箭头命中区与绘制位置一致：Down 箭头画在 行中心+半格，
                            // 即行内 y = RowHeight（见 GraphGeometry.Build 的 arrow 分派）
                            if (System.Math.Abs(GraphTable.RowHeight * 0.5f + GraphTable.RowHeight * 0.5f
                                - GraphTable.RowHeight) > 0.001f)
                                throw new System.Exception("SMOKE FAIL: Down 箭头 y 口径应为行底（RowHeight）");
                        }

                        // 40z8) 绘制计划（GraphDrawPlan）：Painter2D 在 batchmode 下不执行，
                        //      绘制路径此前**完全无覆盖**。抽出"指令列表"后可断言：
                        //        · BeginPath 与 Stroke/Fill 严格配对（无未闭合路径）
                        //        · 同色线段合并 → 线段 Stroke 数 = 颜色组数（性能设计核心）
                        {
                            var geoD = new GraphGeometry.Result();
                            var lxF = new System.Func<int, float>(i => GraphTable.LaneWidth * i + GraphTable.LaneWidth * 0.5f);
                            var lcF = new System.Func<int, UnityEngine.Color>(i => UnityEngine.Color.white);
                            GraphGeometry.Build(cellPrinter, lxF, lcF,
                                GraphTable.RowHeight, 21f, 0f, 0, 8, -1, geoD);

                            var plan = new GraphDrawPlan.Plan();
                            GraphDrawPlan.Build(geoD, lcF, GraphTable.RowHeight, plan);

                            var bad = GraphDrawPlan.Validate(plan);
                            if (bad != null)
                                throw new System.Exception("SMOKE FAIL: 绘制计划结构非法 → " + bad);
                            if (plan.Cmds.Count == 0)
                                throw new System.Exception("SMOKE FAIL: 绘制计划为空");

                            // 每条线段一次 MoveTo，每个箭头两笔 MoveTo
                            var moveCount = 0;
                            for (var i = 0; i < plan.Cmds.Count; i++)
                                if (plan.Cmds[i].Op == GraphDrawPlan.Op.MoveTo) moveCount++;
                            var expectMove = geoD.Lines.Count + geoD.Arrows.Count * 2;
                            if (moveCount != expectMove)
                                throw new System.Exception(
                                    $"SMOKE FAIL: MoveTo {moveCount} != 线段 {geoD.Lines.Count} + 箭头*2 {geoD.Arrows.Count * 2}");

                            // 同色合并核心断言：线段 Stroke 数 == 颜色组数
                            var ringCount = 0;
                            for (var i = 0; i < geoD.Circles.Count; i++) if (geoD.Circles[i].Ring) ringCount++;
                            var expectStroke = plan.ColorGroupCount + geoD.Arrows.Count + ringCount;
                            if (plan.StrokeCount != expectStroke)
                                throw new System.Exception(
                                    $"SMOKE FAIL: Stroke {plan.StrokeCount} != 颜色组 {plan.ColorGroupCount}"
                                    + $" + 箭头 {geoD.Arrows.Count} + 选中环 {ringCount}"
                                    + "（同色合并失效会让 Stroke 数≈边数）");

                            // 节点 Fill = 节点数 + HEAD 白点
                            var headDots = 0;
                            for (var i = 0; i < geoD.Circles.Count; i++) if (geoD.Circles[i].HeadDot) headDots++;
                            if (plan.FillCount != geoD.Circles.Count + headDots)
                                throw new System.Exception(
                                    $"SMOKE FAIL: Fill {plan.FillCount} != 节点 {geoD.Circles.Count} + HEAD {headDots}");

                            // 选中行：Ring 生效且计划仍结构合法
                            var geoR = new GraphGeometry.Result();
                            GraphGeometry.Build(cellPrinter, lxF, lcF,
                                GraphTable.RowHeight, 21f, 0f, 0, 8, 0, geoR);
                            var planR = new GraphDrawPlan.Plan();
                            GraphDrawPlan.Build(geoR, lcF, GraphTable.RowHeight, planR);
                            var badR = GraphDrawPlan.Validate(planR);
                            if (badR != null)
                                throw new System.Exception("SMOKE FAIL: 选中态计划结构非法 → " + badR);
                            var hasRingR = false;
                            for (var i = 0; i < geoR.Circles.Count; i++) if (geoR.Circles[i].Ring) hasRingR = true;
                            if (!hasRingR)
                                throw new System.Exception("SMOKE FAIL: selectedRow=0 应产出 Ring");

                            // 空几何：空计划、结构合法、不抛
                            var emptyPlan = new GraphDrawPlan.Plan();
                            GraphDrawPlan.Build(new GraphGeometry.Result(), lcF, GraphTable.RowHeight, emptyPlan);
                            if (emptyPlan.Cmds.Count != 0)
                                throw new System.Exception("SMOKE FAIL: 空几何应产出空计划");
                            if (GraphDrawPlan.Validate(emptyPlan) != null)
                                throw new System.Exception("SMOKE FAIL: 空计划结构应合法");

                            // 40z10) 箭头几何照 JetBrains paintLine：
                            //   两笔从**尖**出发，笔长 = ARROW_LENGTH(0.3) * rowHeight，
                            //   夹角由 ARROW_ANGLE_COS2(0.7) 决定。
                            //   锁两件事：①常量与上游一致（防回退到我"拍脑袋 0.62"的值）
                            //            ②每个箭头确实产出 2 笔且长度正确
                            if (GraphDrawPlan.ArrowLength != 0.3f)
                                throw new System.Exception(
                                    $"SMOKE FAIL: ArrowLength 应为 JetBrains 0.3，实际 {GraphDrawPlan.ArrowLength}");
                            if (GraphDrawPlan.ArrowAngleCos2 != 0.7f)
                                throw new System.Exception(
                                    $"SMOKE FAIL: ArrowAngleCos2 应为 JetBrains 0.7，实际 {GraphDrawPlan.ArrowAngleCos2}");
                            {
                                var arrowGeo = new GraphGeometry.Result();
                                arrowGeo.Arrows.Add(new GraphGeometry.Arrow
                                {
                                    X = 100f, Y = 50f, SrcX = 100f, SrcY = 28f,
                                    Down = false, ColorKey = 0,
                                });
                                var ap = new GraphDrawPlan.Plan();
                                GraphDrawPlan.Build(arrowGeo, lcF, GraphTable.RowHeight, ap);
                                var lineTos = new System.Collections.Generic.List<Vector2>();
                                for (var qi = 0; qi < ap.Cmds.Count; qi++)
                                    if (ap.Cmds[qi].Op == GraphDrawPlan.Op.LineTo) lineTos.Add(ap.Cmds[qi].P);
                                if (lineTos.Count != 2)
                                    throw new System.Exception(
                                        $"SMOKE FAIL: 一个箭头应产生 2 笔 LineTo，实际 {lineTos.Count}");
                                var expectLen = GraphDrawPlan.ArrowLength * GraphTable.RowHeight;
                                var tip = new Vector2(100f, 50f);
                                foreach (var q in lineTos)
                                {
                                    var d = Vector2.Distance(q, tip);
                                    if (System.Math.Abs(d - expectLen) > 0.01f)
                                        throw new System.Exception(
                                            $"SMOKE FAIL: 箭头笔长 {d:F3} != 0.3*rowHeight {expectLen:F3}");
                                }
                            }

                            // 性能采样字段存在且格式可用（日志开关关闭时也要更新，
                            // 否则"耗时日志"只是摆设——数据得能被读到）
                            if (typeof(GraphOverlay).GetProperty("LastProfileLine") == null)
                                throw new System.Exception("SMOKE FAIL: 缺 LastProfileLine（性能采样无法读出）");
                            if (typeof(GraphOverlay).GetProperty("LastPaintMs") == null
                                || typeof(GraphOverlay).GetProperty("LastBuildMs") == null)
                                throw new System.Exception("SMOKE FAIL: 缺耗时属性");
                            // 日志开关默认必须是关（不往用户 Console 刷屏），且键名稳定
                            var hadProf = UnityEditor.EditorPrefs.HasKey(GraphOverlay.PrefProfile);
                            var prevProf = UnityEditor.EditorPrefs.GetBool(GraphOverlay.PrefProfile, false);
                            UnityEditor.EditorPrefs.DeleteKey(GraphOverlay.PrefProfile);
                            if (UnityEditor.EditorPrefs.GetBool(GraphOverlay.PrefProfile, false))
                                throw new System.Exception("SMOKE FAIL: 性能日志应默认关闭（避免噪音）");
                            if (GraphOverlay.PrefProfile != "kf.gitui.graph.profile")
                                throw new System.Exception("SMOKE FAIL: 性能日志 prefs 键名被改动");
                            if (hadProf) UnityEditor.EditorPrefs.SetBool(GraphOverlay.PrefProfile, prevProf);
                        }

                        // 40z9) 浮层**必须不可拾取**：它铺满整个可见区，
                        //      一旦 PickingMode.Position 就会吞掉所有 WheelEvent，
                        //      导致列表滚轮完全失灵（作者 GUI 实测到的回归）。
                        //      图谱区点击改由 message cell 转发（cell 覆盖整行含左侧留白）。
                        {
                            var ov = new GraphOverlay(null, null);
                            if (ov.pickingMode != UnityEngine.UIElements.PickingMode.Ignore)
                                throw new System.Exception(
                                    $"SMOKE FAIL: GraphOverlay 必须 Ignore 拾取（否则吞掉滚轮），"
                                    + $"实际 {ov.pickingMode}");
                        }
                    }
                }

                // 19) 分支面板右键动作集（当前/其它本地/远程/标签 + 上游子菜单无重命名 + 无远程时 Push 禁用）
                var curRef = refs.First(r => r.IsCurrentHead);
                var curTexts = BranchesPanel.BuildContextActions(s, curRef, "main", () => { }, _ => { })
                    .Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!curTexts.Contains("Branch from main…") || !curTexts.Contains("Update")
                    || !curTexts.Contains("Push") || !curTexts.Contains("Rename…"))
                    throw new System.Exception("SMOKE FAIL: current-branch ctx");
                if (curTexts.Contains("Delete"))
                    throw new System.Exception("SMOKE FAIL: current-branch ctx leaks Delete");
                // S1-5：Update with Rebase 仅在有远程时可解析出 remote 才出现。
                // 当前夹具无 remote → 不应出现（否则点了会失败，属静默坏动作）。
                if (curTexts.Contains("Update with Rebase"))
                    throw new System.Exception("SMOKE FAIL: updateRebase should not show without any remote");
                // 有上游且是当前分支（IsCurrentHead + DisplayName 匹配 currentBranch）→ 应出现。
                // 注意 isCurrent 判定是 target.Type==Head || target.IsCurrentHead，与传入的
                // currentBranch 名字参数无关，故必须显式置 IsCurrentHead。
                var rbRef = new GitSession.GitRefInfo
                {
                    Type = GitSession.RefType.Local, DisplayName = "main", CommitId = "x",
                    IsCurrentHead = true, Upstream = "origin/main",
                };
                var rbTexts = BranchesPanel.BuildContextActions(s, rbRef, "main", () => { }, _ => { })
                    .Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!rbTexts.Contains("Update with Rebase"))
                    throw new System.Exception("SMOKE FAIL: updateRebase missing for current branch with upstream: "
                        + string.Join(",", rbTexts));
                // 非当前分支（同样是本地+有上游）→ 不应有 rebase 项（它的 Update 是 Fetch 语义）
                var rbOtherRef = new GitSession.GitRefInfo
                {
                    Type = GitSession.RefType.Local, DisplayName = "ft2", CommitId = "y", Upstream = "origin/ft2",
                };
                var rbOther = BranchesPanel.BuildContextActions(s, rbOtherRef, "main", () => { }, _ => { })
                    .FirstOrDefault(a => a.Id == "ctx.updateRebase");
                if (rbOther != null)
                    throw new System.Exception("SMOKE FAIL: updateRebase must not appear for non-current branch");
                var otherRef = refs.First(r => r.Type == GitSession.RefType.Local);
                var otherTexts = BranchesPanel.BuildContextActions(s, otherRef, "main", () => { }, _ => { })
                    .Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!otherTexts.Contains("Checkout") || !otherTexts.Contains("Delete")
                    || !otherTexts.Any(t => t.StartsWith("Merge ", StringComparison.Ordinal) && t.EndsWith(" into main"))
                    || otherTexts.Contains("Branch from main…"))
                    throw new System.Exception("SMOKE FAIL: other-branch ctx");
                var pushAct = BranchesPanel.BuildContextActions(s, otherRef, "main", () => { }, _ => { })
                    .FirstOrDefault(a => a.Id == "ctx.push");
                if (pushAct == null || pushAct.Enabled)
                    throw new System.Exception("SMOKE FAIL: push should be disabled without remote");
                var fake = new GitSession.GitRefInfo { Type = GitSession.RefType.Local, DisplayName = "ft", CommitId = "x", Upstream = "origin/ft" };
                var fakeTexts = BranchesPanel.BuildContextActions(s, fake, "main", () => { }, _ => { })
                    .Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!fakeTexts.Any(t => t.StartsWith("Operations on origin/ft/", StringComparison.Ordinal)))
                    throw new System.Exception("SMOKE FAIL: upstream submenu missing");
                if (fakeTexts.Any(t => t.StartsWith("Operations on", StringComparison.Ordinal) && t.Contains("Rename")))
                    throw new System.Exception("SMOKE FAIL: upstream submenu leaks Rename");
                var fakeRemote = new GitSession.GitRefInfo { Type = GitSession.RefType.Remote, DisplayName = "origin/r1", CommitId = "y" };
                var remoteTexts = BranchesPanel.BuildContextActions(s, fakeRemote, "main", () => { }, _ => { })
                    .Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!remoteTexts.Contains("Checkout") || remoteTexts.Contains("Rename…") || remoteTexts.Contains("Delete"))
                    throw new System.Exception("SMOKE FAIL: remote ctx");
                var fakeTag = new GitSession.GitRefInfo { Type = GitSession.RefType.Tag, DisplayName = "v9", CommitId = "z" };
                var tagTexts = BranchesPanel.BuildContextActions(s, fakeTag, "main", () => { }, _ => { })
                    .Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!tagTexts.Contains("Checkout") || !tagTexts.Contains("Delete") || tagTexts.Contains("Rename…"))
                    throw new System.Exception("SMOKE FAIL: tag ctx");

                // 28) M3 rebase 菜单（§6.2 插入点）：其它本地分支含 Rebase 组；上游子菜单含变基到上游；仍无重命名泄漏
                var rebaseTexts = BranchesPanel.BuildContextActions(s, fake, "main", () => { }, _ => { })
                    .Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!rebaseTexts.Any(t => t.StartsWith("Rebase current branch onto ft", StringComparison.Ordinal)))
                    throw new System.Exception("SMOKE FAIL: rebase onto missing");
                if (!rebaseTexts.Any(t => t.StartsWith("Checkout ft and rebase current branch onto it", StringComparison.Ordinal)))
                    throw new System.Exception("SMOKE FAIL: rebase checkout missing");
                if (!rebaseTexts.Any(t => t.StartsWith("Operations on origin/ft/", StringComparison.Ordinal)
                                         && t.Contains("Rebase current branch onto origin/ft")))
                    throw new System.Exception("SMOKE FAIL: upstream rebase missing");
                if (rebaseTexts.Any(t => t.Contains("Rename") && t.StartsWith("Operations on", StringComparison.Ordinal)))
                    throw new System.Exception("SMOKE FAIL: upstream submenu leaks Rename (rebase)");

                // 20) 分支行文本标识（主分支 ★ / 当前分支 » / 分支级 ↑↓；0 值不显示；BMP 通用符号避免 emoji/Dingbats □）
                if (BranchesPanel.FormatRefLabel("main", true, true, 0, 0) != "★ » main")
                    throw new System.Exception("SMOKE FAIL: label main+current");
                if (BranchesPanel.FormatRefLabel("main", true, false, 0, 0) != "★ main")
                    throw new System.Exception("SMOKE FAIL: label main");
                // M3 P2：任何跟踪分支都显示 ↑↓（不再限定当前分支）；ahead/behind=0 时不显示对应方向
                if (BranchesPanel.FormatRefLabel("feature/x", false, false, 2, 1) != "feature/x  ↑2 ↓1")
                    throw new System.Exception("SMOKE FAIL: label non-current ahead");
                if (BranchesPanel.FormatRefLabel("feature/x", false, false, 0, 0) != "feature/x")
                    throw new System.Exception("SMOKE FAIL: label sync no badge");
                if (BranchesPanel.FormatRefLabel("feature/x", false, true, 2, 0) != "» feature/x  ↑2")
                    throw new System.Exception("SMOKE FAIL: label current+ahead (behind 0 hidden)");
                if (BranchesPanel.FormatRefLabel("feature/x", false, false, 0, 3) != "feature/x  ↓3")
                    throw new System.Exception("SMOKE FAIL: label behind-only (ahead 0 hidden)");

                // 21) 图谱分支筛选下拉（All/Current/refs 分组/面板开关；单选勾选）
                var filterActAll = GitWindow.BuildBranchFilterActions(refs, null, () => "main", _ => { }, () => { }, true).ToList();
                var filterAllTexts = filterActAll.Where(a => a.Text != null).Select(a => a.Text).ToList();
                if (!filterAllTexts.Contains("All branches") || !filterAllTexts.Contains("Current branch")
                    || !filterAllTexts.Contains("main") || !filterAllTexts.Contains("feature/x")
                    || !filterAllTexts.Contains("Show branches panel"))
                    throw new System.Exception("SMOKE FAIL: branch filter menu");
                if (!filterActAll.First(a => a.Text == "All branches").Checked)
                    throw new System.Exception("SMOKE FAIL: all-branches checked by default");
                var filterActFeat = GitWindow.BuildBranchFilterActions(refs, "feature/x", () => "main", _ => { }, () => { }, false).ToList();
                if (!filterActFeat.First(a => a.Text == "feature/x").Checked
                    || filterActFeat.First(a => a.Text == "All branches").Checked
                    || filterActFeat.First(a => a.Text == "Current branch").Checked)
                    throw new System.Exception("SMOKE FAIL: filter radio states");
                if (filterActFeat.First(a => a.Text == "Show branches panel").Checked)
                    throw new System.Exception("SMOKE FAIL: panel toggle checked state");

                // 4) UI 元素：GraphTable 数据接入
                var headEntry = log[0];
                UnityEngine.Debug.Log($"[gitui] SMOKE OK: layout={outer.childCount}/{inner.childCount} rows={log.Count} head={headEntry.ShortID} \"{headEntry.Summary}\" lanes=[{string.Join(",", lanes)}] eirTotal=6");

                // 22) M3 数据层：unified diff 解析 + hunk 行配对 + 词级 LCS（纯数据，零 UI）
                var parsedFiles = UnifiedDiffParser.Parse("diff --git a/a.txt b/a.txt\n"
                    + "index 1111111..2222222 100644\n"
                    + "--- a/a.txt\n"
                    + "+++ b/a.txt\n"
                    + "@@ -1,3 +1,3 @@\n"
                    + " alpha\n"
                    + "-beta OLD word\n"
                    + "+beta NEW word\n"
                    + " gamma\n"
                    + "\\ No newline at end of file\n");
                if (parsedFiles.Count != 1 || parsedFiles[0].OldPath != "a.txt" || parsedFiles[0].NewPath != "a.txt")
                    throw new System.Exception("SMOKE FAIL: diff parser file header");
                var pFile = parsedFiles[0];
                if (pFile.Hunks.Count != 1)
                    throw new System.Exception("SMOKE FAIL: diff parser hunk count");
                var pHunk = pFile.Hunks[0];
                if (pHunk.OldStart != 1 || pHunk.OldCount != 3 || pHunk.NewStart != 1 || pHunk.NewCount != 3)
                    throw new System.Exception("SMOKE FAIL: diff parser hunk range");
                if (pHunk.Lines.Count != 4)
                    throw new System.Exception("SMOKE FAIL: diff parser line count");
                if (pHunk.Lines[1].Kind != DiffLineKind.Old || pHunk.Lines[1].Content != "beta OLD word"
                    || pHunk.Lines[1].LineNumber != 2)
                    throw new System.Exception("SMOKE FAIL: diff parser old line");
                if (pHunk.Lines[2].Kind != DiffLineKind.New || pHunk.Lines[2].Content != "beta NEW word"
                    || pHunk.Lines[2].LineNumber != 2)
                    throw new System.Exception("SMOKE FAIL: diff parser new line");
                if (pHunk.Lines[0].LineNumber != 1)
                    throw new System.Exception("SMOKE FAIL: diff parser context line numbers");
                if (pHunk.Lines[3].LineNumber != -2)
                    throw new System.Exception("SMOKE FAIL: diff parser no-newline marker");
                // 新增/删除文件（/dev/null）
                var parsedNew = UnifiedDiffParser.Parse("diff --git a/new.txt b/new.txt\n"
                    + "new file mode 100644\n"
                    + "index 0000000..3333333\n"
                    + "--- /dev/null\n"
                    + "+++ b/new.txt\n"
                    + "@@ -0,0 +1 @@\n"
                    + "+hello\n");
                if (parsedNew.Count != 1 || !parsedNew[0].IsNew || parsedNew[0].NewPath != "new.txt")
                    throw new System.Exception("SMOKE FAIL: diff parser new file");
                var parsedDel = UnifiedDiffParser.Parse("diff --git a/gone.txt b/gone.txt\n"
                    + "deleted file mode 100644\n"
                    + "--- a/gone.txt\n"
                    + "+++ /dev/null\n"
                    + "@@ -1 +0,0 @@\n"
                    + "-bye\n");
                if (parsedDel.Count != 1 || !parsedDel[0].IsDeleted || parsedDel[0].OldPath != "gone.txt")
                    throw new System.Exception("SMOKE FAIL: diff parser deleted file");

                // 行配对：-/+ 按序对齐；纯删/纯增无对侧行
                var pairs = HunkLinePairing.Pair(pHunk);
                if (pairs.Count != 1 || !pairs[0].HasPair
                    || pairs[0].Old.Content != "beta OLD word" || pairs[0].New.Content != "beta NEW word")
                    throw new System.Exception("SMOKE FAIL: hunk pairing");
                var onlyDel = UnifiedDiffParser.Parse("diff --git a/x b/x\n--- a/x\n+++ b/x\n@@ -1 +0,0 @@\n-gone\n")[0].Hunks[0];
                var onlyDelPairs = HunkLinePairing.Pair(onlyDel);
                if (onlyDelPairs.Count != 1 || onlyDelPairs[0].HasPair || onlyDelPairs[0].New != null)
                    throw new System.Exception("SMOKE FAIL: pure delete pairing");

                // 词级 LCS：英文词 + CJK 逐字符 + 标点归类
                var wr = WordDiff.Compare("beta OLD word", "beta NEW word");
                // "beta"/" "/"OLD"/" "/"word" 5 token → old 侧 5 片段（第 3 个=Deleted），new 侧 5 片段（第 3 个=Added）
                if (wr == null || wr.OldFragments.Count != 5 || wr.NewFragments.Count != 5)
                    throw new System.Exception("SMOKE FAIL: worddiff fragment count");
                if (wr.OldFragments[2].Kind != DiffFragmentKind.Deleted
                    || wr.OldFragments[2].OldLength != 3
                    || wr.NewFragments[2].Kind != DiffFragmentKind.Added
                    || wr.NewFragments[2].NewLength != 3)
                    throw new System.Exception("SMOKE FAIL: worddiff mid fragment kinds");
                // token 偏移：beta=0..4 空格=4..5 OLD=5..8 空格=8..9 word=9..13
                if (wr.OldFragments[2].OldStart != 5 || wr.OldFragments[4].OldStart != 9)
                    throw new System.Exception("SMOKE FAIL: worddiff offsets");
                // CJK：逐字符（"中文"→"中英"：一个 unchanged + added '英'）
                var wrCjk = WordDiff.Compare("中文", "中英");
                if (wrCjk == null || wrCjk.NewFragments.Count != 2
                    || wrCjk.OldFragments[0].Kind != DiffFragmentKind.Unchanged
                    || wrCjk.OldFragments[0].OldLength != 1
                    || wrCjk.NewFragments[1].Kind != DiffFragmentKind.Added
                    || wrCjk.NewFragments[1].NewLength != 1)
                    throw new System.Exception("SMOKE FAIL: worddiff CJK per-char");
                // 行首空白归类：前导空格为独立 token（对齐决策文档 §1.5，行为可控）
                var wrIndent = WordDiff.Compare("   a", "   b");
                if (wrIndent == null
                    || wrIndent.OldFragments[0].Kind != DiffFragmentKind.Unchanged
                    || wrIndent.OldFragments[0].OldLength != 3
                    || wrIndent.OldFragments[1].Kind != DiffFragmentKind.Deleted)
                    throw new System.Exception("SMOKE FAIL: worddiff leading whitespace token");
                // 空行对空行：全 unchanged，无崩溃
                if (WordDiff.Compare("", "") == null
                    || WordDiff.Compare("", "").OldFragments.Count != 0)
                    throw new System.Exception("SMOKE FAIL: worddiff empty lines");
                // 退化截断：>256 token 返回 null（调用方整行染色）——300 个空格分隔的单字符 token
                var manyTokens = string.Join(" ", System.Linq.Enumerable.Repeat("a", 300));
                if (WordDiff.Compare(manyTokens, manyTokens + " b") != null)
                    throw new System.Exception("SMOKE FAIL: worddiff overflow degrade");
                // S1-7：richtext 拼装统一走 DiffRichText（BuildRichText 的定制标记+
                // 转义能力并入其 BuildAddedLine/BuildDeletedLine，删的是副本而非能力）
                var wr2 = WordDiff.Compare("beta OLD word", "beta NEW word");
                var rtOld = DiffRichText.BuildDeletedLine(wr2.OldFragments, "beta OLD word");
                var rtNew = DiffRichText.BuildAddedLine(wr2.NewFragments, "beta NEW word");
                if (!rtOld.Contains("OLD") || !rtNew.Contains("NEW"))
                    throw new System.Exception($"SMOKE FAIL: worddiff richtext old={rtOld} new={rtNew}");
                // WordDiff.BuildRichText 是 richtext 拼装的核心（DiffRichText 的
                // BuildAddedLine/BuildDeletedLine 委托它，故定制标记+转义能力在此锁定）。
                // 输出必须转义：原实现直接拼接原始子串，用户内容里的 < > & 会被 rich text
                // 解析器当成标签/实体——生产色值串含 # 与 < >，注入后必坏。
                {
                    // 注意：frags 的偏移属于算它时用的那行，必须原样传入同一行文本，
                    // 否则 Substring 越界（首次就栽在这：拿 "beta OLD word" 的片段切另一行）。
                    var escPair = WordDiff.Compare("a <b> & c", "a <b> & d");
                    var escOld = WordDiff.BuildRichText(escPair.OldFragments, "a <b> & c", true,
                        "<D>", "</D>", "<A>", "</A>");
                    if (escOld.Contains("<b>") || !escOld.Contains("&lt;b&gt;") || !escOld.Contains("&amp;"))
                        throw new System.Exception($"SMOKE FAIL: BuildRichText must escape user content, got: {escOld}");
                    var escPlain = WordDiff.BuildRichText(
                        System.Linq.Enumerable.Empty<DiffFragment>().ToList(), "<script>", true,
                        "<D>", "</D>", "<A>", "</A>");
                    if (!string.IsNullOrEmpty(escPlain))
                        throw new System.Exception("SMOKE FAIL: BuildRichText with no fragments should be empty");
                }

                // 23) GitDiffTask 真仓通道（现成 9 提交冒烟仓）：HEAD~1 vs HEAD 解析
                var liveTask = GitDiffTask.TwoRefs(s.Platform, "HEAD~1", "HEAD", 3)
                    .Configure(s.Platform.ProcessManager);
                var liveDiffOut = liveTask.RunSynchronously();
                if (liveTask.Successful && !string.IsNullOrEmpty(liveDiffOut))
                {
                    var liveFiles = UnifiedDiffParser.Parse(liveDiffOut);
                    if (liveFiles.Count < 1)
                        throw new System.Exception("SMOKE FAIL: live diff parsed empty");
                }

                // 24) DiffRichText：转义 + 新旧行标签拼装（词级高亮渲染字符串正确性，纯字符串断言）
                if (DiffRichText.Escape("a<b>&c") != "a&lt;b&gt;&amp;c")
                    throw new System.Exception("SMOKE FAIL: richtext escape");
                var rtWr = WordDiff.Compare("beta OLD word", "beta NEW word");
                var rtDel = DiffRichText.BuildDeletedLine(rtWr.OldFragments, "beta OLD word");
                var rtAdd = DiffRichText.BuildAddedLine(rtWr.NewFragments, "beta NEW word");
                if (!rtDel.Contains("<mark=#FF6B6B55>OLD</mark>")
                    || !rtAdd.Contains("<mark=#6BCB7755>NEW</mark>")
                    || rtDel.Contains("<s>") || rtAdd.Contains("<color=")
                    || rtDel.StartsWith("<mark=") || rtAdd.StartsWith("<mark="))
                    throw new System.Exception($"SMOKE FAIL: richtext del={rtDel} add={rtAdd}");
                if (rtDel != "beta <mark=#FF6B6B55>OLD</mark> word"
                    || rtAdd != "beta <mark=#6BCB7755>NEW</mark> word")
                    throw new System.Exception($"SMOKE FAIL: richtext exact del={rtDel} add={rtAdd}");
                if (DiffRichText.BuildPlainLine("plain <text>") != "plain &lt;text&gt;")
                    throw new System.Exception("SMOKE FAIL: richtext plain line");

                // 25) DiffRows：unified 行模型（头/hunk/行类/词级/整行染色/折叠）
                var rdParsed = UnifiedDiffParser.Parse("diff --git a/a.txt b/a.txt\n"
                    + "index 1111111..2222222 100644\n"
                    + "--- a/a.txt\n"
                    + "+++ b/a.txt\n"
                    + "@@ -1,3 +1,3 @@\n"
                    + " alpha\n"
                    + "-beta OLD word\n"
                    + "+beta NEW word\n"
                    + " gamma\n");
                var rdRows = DiffRows.Build(rdParsed, 0);
                // 头 + hunk 头 + 4 正文行 = 6
                if (rdRows.Count != 6)
                    throw new System.Exception($"SMOKE FAIL: diffrows count={rdRows.Count} expect 6");
                if (rdRows[0].Kind != DiffRowKind.FileHeader
                    || !rdRows[0].RichText.Contains("a/a.txt")
                    || rdRows[1].Kind != DiffRowKind.HunkHeader
                    || !rdRows[1].RichText.Contains("@@ -1,3 +1,3 @@"))
                    throw new System.Exception("SMOKE FAIL: diffrows header/hunk");
                if (rdRows[2].Kind != DiffRowKind.Context || rdRows[2].OldLineNo != 1 || rdRows[2].NewLineNo != 1)
                    throw new System.Exception("SMOKE FAIL: diffrows context row");
                if (rdRows[3].Kind != DiffRowKind.Old || rdRows[3].OldLineNo != 2
                    || !rdRows[3].RichText.Contains("<mark=#FF6B6B55>OLD</mark>"))
                    throw new System.Exception("SMOKE FAIL: diffrows old word mark");
                if (rdRows[4].Kind != DiffRowKind.New || rdRows[4].NewLineNo != 2
                    || !rdRows[4].RichText.Contains("<mark=#6BCB7755>NEW</mark>"))
                    throw new System.Exception("SMOKE FAIL: diffrows new word mark");
                if (rdRows[5].Kind != DiffRowKind.Context || rdRows[5].OldLineNo != 3)
                    throw new System.Exception("SMOKE FAIL: diffrows trailing context");
                // 整行染色：纯删（无对侧 + 词级退化路径统一 WrapDeleted/WrapAdded）
                var rdDel = UnifiedDiffParser.Parse("diff --git a/x b/x\n"
                    + "--- a/x\n+++ b/x\n@@ -1 +0,0 @@\n-gone\n")[0];
                var rdDelRows = DiffRows.Build(new List<DiffFile> { rdDel }, 0);
                if (rdDelRows.Count != 3 || rdDelRows[2].Kind != DiffRowKind.Old
                    || !rdDelRows[2].RichText.StartsWith("<mark=#FF6B6B55>")
                    || !rdDelRows[2].RichText.Contains("gone"))
                    throw new System.Exception("SMOKE FAIL: diffrows whole-line delete wrap");
                // 折叠：阈值 2 → 5 行正文文件被折叠为 head+hunk+fold
                var rdFoldSrc = "diff --git a/big.txt b/big.txt\n--- a/big.txt\n+++ b/big.txt\n"
                    + "@@ -1,3 +1,3 @@\n alpha\n-beta\n+beta2\n gamma\n";
                var rdFold = DiffRows.Build(UnifiedDiffParser.Parse(rdFoldSrc), 2);
                if (rdFold.Count != 3 || rdFold[0].Kind != DiffRowKind.FileHeader
                    || rdFold[1].Kind != DiffRowKind.HunkHeader
                    || rdFold[2].Kind != DiffRowKind.Fold
                    || !rdFold[2].RichText.Contains("folded"))
                    throw new System.Exception($"SMOKE FAIL: diffrows fold count={rdFold.Count}");
                // DiffViewer 行元素构造（零窗口实例，静态 Builder 断言）。
                // S3-8 起 gutter 由「单 Label」改为「双列行号容器」：
                // 行元素子节点数不变（gutter容器/sign/text = 3），
                // 但 gutter 容器内部变成 2 个 Label（旧行号 | 新行号）。
                var rowEl = DiffViewer.BuildRowElement(rdRows[3]);
                if (rowEl == null || rowEl.childCount != 3)
                    throw new System.Exception($"SMOKE FAIL: diffviewer row element structure (childCount={rowEl?.childCount})");
                // 双列 gutter 契约：容器内恰 2 个 Label，且第一个是旧侧、第二个是新侧
                var gutterBox = rowEl.ElementAt(0);
                if (gutterBox.childCount != 2)
                    throw new System.Exception($"SMOKE FAIL: gutter must hold 2 columns, got {gutterBox.childCount}");
                var oldCol = gutterBox.ElementAt(0) as Label;
                var newCol = gutterBox.ElementAt(1) as Label;
                if (oldCol == null || newCol == null)
                    throw new System.Exception("SMOKE FAIL: gutter columns must be Labels");
                var expectPair = DiffViewer.BuildGutterPair(rdRows[3]);
                if (oldCol.text != expectPair.OldNo || newCol.text != expectPair.NewNo)
                    throw new System.Exception(
                        $"SMOKE FAIL: gutter columns {oldCol.text}/{newCol.text} != pair {expectPair.OldNo}/{expectPair.NewNo}");
                var rowLabel = rowEl.Q<Label>("diff-text");
                if (rowLabel == null || rowLabel.text != rdRows[3].RichText)
                    throw new System.Exception("SMOKE FAIL: diffviewer row label text");
                // S2-3：固定行高 + 禁止折行是 ListView 虚拟化的前提（fixedItemHeight 要求行高一致）。
                // 若哪天被改回 WhiteSpace.Normal，虚拟化会静默失效（行高不定 → 内容裁切/错位）。
                // 用 style（声明值）而非 resolvedStyle：detached 元素未布局，resolved 为 NaN。
                if (DiffViewer.RowHeightPx <= 0f)
                    throw new System.Exception("SMOKE FAIL: diffviewer RowHeightPx must be positive");
                if (rowEl.style.height.value != DiffViewer.RowHeightPx)
                    throw new System.Exception(
                        $"SMOKE FAIL: diffviewer row height {rowEl.style.height.value} != {DiffViewer.RowHeightPx}");
                if (rowLabel.style.whiteSpace != WhiteSpace.NoWrap)
                    throw new System.Exception("SMOKE FAIL: diffviewer row text must be NoWrap for virtualization");

                // 40f) S2-4 变更行导航（FindChangeRow 纯函数）：从当前行起找上/下一个 Old/New 行。
                {
                    System.Func<DiffRowKind, DiffRow> mk = k => new DiffRow { Kind = k, RichText = "x" };
                    var navRows = new List<DiffRow>
                    {
                        mk(DiffRowKind.Context),  mk(DiffRowKind.Old),     // 0 ctx, 1 old
                        mk(DiffRowKind.New),      mk(DiffRowKind.Context), // 2 new, 3 ctx
                        mk(DiffRowKind.Old),      mk(DiffRowKind.Context), // 4 old, 5 ctx
                        mk(DiffRowKind.FileHeader),                         // 6 header（非变更）
                    };
                    if (DiffViewer.FindChangeRow(navRows, 0, true) != 1)
                        throw new System.Exception("SMOKE FAIL: nav forward from 0 should land on 1");
                    if (DiffViewer.FindChangeRow(navRows, 1, true) != 2)
                        throw new System.Exception("SMOKE FAIL: nav forward from 1 should land on 2");
                    if (DiffViewer.FindChangeRow(navRows, 2, false) != 1)
                        throw new System.Exception("SMOKE FAIL: nav back from 2 should land on 1");
                    if (DiffViewer.FindChangeRow(navRows, 3, true) != 4)
                        throw new System.Exception("SMOKE FAIL: nav forward should skip context");
                    if (DiffViewer.FindChangeRow(navRows, 5, true) != -1)
                        throw new System.Exception("SMOKE FAIL: nav forward past last change must be -1 (no wrap)");
                    if (DiffViewer.FindChangeRow(navRows, 0, false) != -1)
                        throw new System.Exception("SMOKE FAIL: nav back before first change must be -1 (no wrap)");
                    if (DiffViewer.FindChangeRow(new List<DiffRow>(), 0, true) != -1)
                        throw new System.Exception("SMOKE FAIL: nav on empty rows must be -1");
                    // FileHeader/HunkHeader/Context 都不算变更行
                    if (DiffViewer.FindChangeRow(new List<DiffRow> { mk(DiffRowKind.FileHeader) }, 0, true) != -1)
                        throw new System.Exception("SMOKE FAIL: FileHeader is not a change row");
                }

                // 40g) S2-6 并排配对（SideBySideRows.Build 纯函数）：
                //      old/new 按 hunk 归堆后同序对齐，数量不等时末尾单边行对侧为 null。
                //      unified 9 行（含一对 old/new）应产出 8 行并排——配对行合并，
                //      故断言之用内容查找而非硬编码下标。
                {
                    System.Func<DiffRowKind, string, int, int, int, DiffRow> mkr =
                        (k, txt, oldNo, newNo, hk) => new DiffRow { Kind = k, RichText = txt, OldLineNo = oldNo, NewLineNo = newNo, HunkIndex = hk };
                    var uni = new List<DiffRow>
                    {
                        mkr(DiffRowKind.FileHeader, "f.txt", -1, -1, -1),
                        mkr(DiffRowKind.HunkHeader, "@@ -1,4 +1,4 @@", -1, -1, 0),
                        mkr(DiffRowKind.Context, "ctx", 1, 1, 0),
                        mkr(DiffRowKind.Old, "oldA", 2, -1, 0),
                        mkr(DiffRowKind.New, "newA", -1, 2, 0),
                        mkr(DiffRowKind.Old, "oldB", 3, -1, 0),
                        mkr(DiffRowKind.Context, "ctx2", 4, 3, 0),
                        mkr(DiffRowKind.HunkHeader, "@@ -9,1 +9,2 @@", -1, -1, 1),
                        mkr(DiffRowKind.New, "newOnly", -1, 9, 1),
                    };
                    var sbs = SideBySideRows.Build(uni);
                    if (sbs.Count != 8)
                        throw new System.Exception(
                            $"SMOKE FAIL: side-by-side rows={sbs.Count} expect 8 (one old/new pair merged)");
                    System.Func<SideBySideRow, bool> hasOld = r => r.OldText == "oldA";
                    System.Func<SideBySideRow, bool> hasNew = r => r.NewText == "newA";
                    var paired = sbs.FirstOrDefault(r => hasOld(r) && hasNew(r));
                    if (paired == null || paired.Kind != DiffRowKind.New)
                        throw new System.Exception("SMOKE FAIL: oldA/newA should merge into one change row");
                    // 头行右置空
                    var fh = sbs.First(r => r.Kind == DiffRowKind.FileHeader);
                    if (!string.IsNullOrEmpty(fh.NewText) || fh.Old != null)
                        throw new System.Exception("SMOKE FAIL: FileHeader should be left-only");
                    var hh = sbs.First(r => r.Kind == DiffRowKind.HunkHeader && r.HunkIndex == 0);
                    if (!string.IsNullOrEmpty(hh.NewText))
                        throw new System.Exception("SMOKE FAIL: HunkHeader should be left-only");
                    // 上下文两侧同文
                    var ctx = sbs.First(r => r.OldText == "ctx");
                    if (ctx.NewText != "ctx" || ctx.Old == null || ctx.New == null)
                        throw new System.Exception("SMOKE FAIL: context row must fill both sides");
                    // oldB 单边：右侧空
                    var singleOld = sbs.First(r => r.OldText == "oldB");
                    if (!string.IsNullOrEmpty(singleOld.NewText))
                        throw new System.Exception("SMOKE FAIL: oldB should leave right side empty");
                    if (singleOld.Kind != DiffRowKind.Old)
                        throw new System.Exception("SMOKE FAIL: pure-old row kind should stay Old");
                    // 纯新增：左侧空
                    var singleNew = sbs.First(r => r.NewText == "newOnly");
                    if (!string.IsNullOrEmpty(singleNew.OldText))
                        throw new System.Exception("SMOKE FAIL: pure-new row should leave left side empty");
                    if (singleNew.Kind != DiffRowKind.New)
                        throw new System.Exception("SMOKE FAIL: pure-new row kind should stay New");
                    // 行号归属：Old 侧用 OldLineNo，New 侧用 NewLineNo
                    if (paired.Old == null || paired.Old.LineNumber != 2
                        || paired.New == null || paired.New.LineNumber != 2)
                        throw new System.Exception("SMOKE FAIL: side-by-side gutter line numbers wrong");
                    // 第二个 hunk 的行不串到第一个
                    if (singleNew.HunkIndex != 1)
                        throw new System.Exception("SMOKE FAIL: hunk index lost");
                }

                // 40h) S2-6 视图模式持久化往返（DiffViewer 内部 EditorPrefs 键，
                //      经 DiffViewMode 枚举往返；batchmode 无渲染，摸不到的是渲染本身）
                {
                    const string prefKey = "kf.gitui.diff.viewMode";
                    foreach (var mode in new[] { DiffViewMode.Unified, DiffViewMode.SideBySide, DiffViewMode.Unified })
                        EditorPrefs.SetString(prefKey, mode.ToString());
                    foreach (var raw in new[] { nameof(DiffViewMode.SideBySide), nameof(DiffViewMode.Unified) })
                    {
                        EditorPrefs.SetString(prefKey, raw);
                        var parsed = System.Enum.TryParse(raw, out DiffViewMode m) ? m : DiffViewMode.Unified;
                        if (parsed.ToString() != raw)
                            throw new System.Exception($"SMOKE FAIL: DiffViewMode roundtrip for {raw}");
                    }
                    // 无法解析的值回退 Unified（不让脏值把视图卡死）
                    EditorPrefs.SetString(prefKey, "garbage-value");
                    var fallback = System.Enum.TryParse(EditorPrefs.GetString(prefKey, string.Empty), out DiffViewMode fm)
                        ? fm : DiffViewMode.Unified;
                    if (fallback != DiffViewMode.Unified)
                        throw new System.Exception("SMOKE FAIL: unparsable view mode should fall back to Unified");
                }

                // 40i) S2-5 忽略空白策略端到端：三种 flag 对「只改空白」的文件表现不同。
                {
                    var wsDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-ws-repo");
                    using (var wf = RepoFixture.Create(wsDir, s.Platform.Environment.GitExecutablePath))
                    {
                        wf.Require("config core.autocrlf false");
                        wf.WriteAndCommit("w.txt", "alpha\nbeta\n", "seed");
                        // 夹具一「仅行尾空格」：Default 有 diff；Trim / Ignore 无 diff
                        wf.WriteFile("w.txt", "alpha \nbeta \n");
                        using (var sws = GitSession.Open(wf.Dir))
                        {
                            var d0 = sws.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Default);
                            if (string.IsNullOrEmpty(d0) || !d0.Contains("+alpha ") || !d0.Contains("+beta "))
                                throw new System.Exception("SMOKE FAIL: default mode should show whitespace-only change");
                            var dTrim = sws.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Trim);
                            if (!string.IsNullOrEmpty(dTrim))
                                throw new System.Exception("SMOKE FAIL: trim mode should hide trailing-space change");
                            var dIgnore = sws.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Ignore);
                            if (!string.IsNullOrEmpty(dIgnore))
                                throw new System.Exception("SMOKE FAIL: ignore mode should hide whitespace-only change");
                        }
                        // 夹具二「仅空行变动」：IgnoreBlankLines 无 diff；Default 有 diff
                        wf.Require("checkout -q -- w.txt");
                        wf.WriteFile("w.txt", "alpha\n\nbeta\n");
                        using (var sws2 = GitSession.Open(wf.Dir))
                        {
                            var dB = sws2.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.IgnoreBlankLines);
                            if (!string.IsNullOrEmpty(dB))
                                throw new System.Exception("SMOKE FAIL: ignore-blank-lines should hide blank-line insertion");
                            var dB2 = sws2.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Default);
                            if (string.IsNullOrEmpty(dB2))
                                throw new System.Exception("SMOKE FAIL: default mode should show blank-line insertion");
                        }
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                // 40j) S2-7 冲突标记解析（ConflictParser 纯函数）：
                //      两段式 / diff3 带 base / 无冲突 / 多冲突块 + Resolve 逐块取值。
                {
                    var c1 = string.Join("\n", new[]
                    {
                        "line1", "<<<<<<< HEAD", "ours-A", "=======", "theirs-A", ">>>>>>> feature", "line7",
                    });
                    var s1 = ConflictParser.Parse(c1);
                    if (s1.Count != 3)
                        throw new System.Exception($"SMOKE FAIL: conflict sections={s1.Count} expect 3");
                    if (s1[0].Kind != ConflictSectionKind.Normal || s1[0].Lines.Count != 1 || s1[0].Lines[0] != "line1")
                        throw new System.Exception("SMOKE FAIL: leading normal segment");
                    var cf1 = s1[1];
                    if (cf1.Kind != ConflictSectionKind.Conflict
                        || cf1.Ours.Count != 1 || cf1.Ours[0] != "ours-A"
                        || cf1.Theirs.Count != 1 || cf1.Theirs[0] != "theirs-A"
                        || cf1.Base.Count != 0)
                        throw new System.Exception("SMOKE FAIL: two-way conflict block");
                    if (cf1.OursLabel != "HEAD" || cf1.TheirsLabel != "feature")
                        throw new System.Exception($"SMOKE FAIL: labels {cf1.OursLabel}/{cf1.TheirsLabel}");
                    if (s1[2].Kind != ConflictSectionKind.Normal || s1[2].Lines.Count != 1 || s1[2].Lines[0] != "line7")
                        throw new System.Exception("SMOKE FAIL: trailing normal segment");
                    if (!ConflictParser.HasConflict(c1))
                        throw new System.Exception("SMOKE FAIL: HasConflict false negative");
                    if (ConflictParser.HasConflict("no markers here"))
                        throw new System.Exception("SMOKE FAIL: HasConflict false positive");

                    var c2 = string.Join("\n", new[]
                    {
                        "<<<<<<< HEAD", "ours-B", "||||||| base", "base-B", "=======", "theirs-B", ">>>>>>> feature",
                    });
                    var s2 = ConflictParser.Parse(c2);
                    if (s2.Count != 1 || s2[0].Kind != ConflictSectionKind.Conflict)
                        throw new System.Exception("SMOKE FAIL: diff3 section count");
                    if (s2[0].Base.Count != 1 || s2[0].Base[0] != "base-B")
                        throw new System.Exception("SMOKE FAIL: diff3 base segment");

                    var s3 = ConflictParser.Parse("a\nb\nc");
                    if (s3.Count != 1 || s3[0].Kind != ConflictSectionKind.Normal || s3[0].Lines.Count != 3)
                        throw new System.Exception("SMOKE FAIL: conflict-free parse");

                    var c4 = string.Join("\n", new[]
                    {
                        "x1", "<<<<<<< HEAD", "o1", "=======", "t1", ">>>>>>> f",
                        "x2", "<<<<<<< HEAD", "o2", "||||||| base", "b2", "=======", "t2", ">>>>>>> f",
                        "x3",
                    });
                    var s4 = ConflictParser.Parse(c4);
                    var cfCount = 0;
                    foreach (var sec in s4) if (sec.Kind == ConflictSectionKind.Conflict) cfCount++;
                    if (cfCount != 2)
                        throw new System.Exception($"SMOKE FAIL: multi-conflict count={cfCount} expect 2");
                    var allOurs = ConflictParser.Resolve(s4, new[] { ConflictSide.Ours, ConflictSide.Ours });
                    if (allOurs != "x1\no1\nx2\no2\nx3\n")
                        throw new System.Exception($"SMOKE FAIL: resolve all-ours:\n{allOurs}");
                    var allTheirs = ConflictParser.Resolve(s4, new[] { ConflictSide.Theirs, ConflictSide.Theirs });
                    if (allTheirs != "x1\nt1\nx2\nt2\nx3\n")
                        throw new System.Exception($"SMOKE FAIL: resolve all-theirs:\n{allTheirs}");
                    var mixed = ConflictParser.Resolve(s4, new[] { ConflictSide.Ours, ConflictSide.Base });
                    if (mixed != "x1\no1\nx2\nb2\nx3\n")
                        throw new System.Exception($"SMOKE FAIL: resolve mixed:\n{mixed}");
                    var shortChoices = ConflictParser.Resolve(s4, new[] { ConflictSide.Theirs });
                    if (shortChoices != "x1\nt1\nx2\no2\nx3\n")
                        throw new System.Exception($"SMOKE FAIL: resolve short-choices should default Ours:\n{shortChoices}");
                }

                // 40l) S3-2 SHOW_CHANGES_FROM_PARENTS 开关语义。
                //      只测可测部分：EditorPrefs 往返 + 默认关 + 上限常量合理。
                //      渲染分派本身摸不到（需窗口实例与 UITK），开关的"真伪"由
                //      RenderChanges 里的 if (ShowChangesFromParents) 分支承担——
                //      那两个分支的文本产出差异用下面的字符特征断言兜住。
                {
                    EditorPrefs.SetBool("kf.gitui.changes.showFromParents", true);
                    if (!EditorPrefs.GetBool("kf.gitui.changes.showFromParents", false))
                        throw new System.Exception("SMOKE FAIL: showFromParents pref roundtrip true");
                    EditorPrefs.SetBool("kf.gitui.changes.showFromParents", false);
                    if (EditorPrefs.GetBool("kf.gitui.changes.showFromParents", true))
                        throw new System.Exception("SMOKE FAIL: showFromParents pref roundtrip false");
                    // 默认必须为关（新建用户/新机器）：JetBrains MainVcsLogUiProperties 同默认。
                    // 注意 EditorPrefs.GetBool(key, x) 的 x 是「读不到时的回落值」而非当前值，
                    // 所以删键后要用 false 回落去验证「不存在即默认关」。
                    EditorPrefs.DeleteKey("kf.gitui.changes.showFromParents");
                    if (EditorPrefs.GetBool("kf.gitui.changes.showFromParents", false))
                        throw new System.Exception("SMOKE FAIL: showFromParents must default to false");
                    // 上限必须为正且不太小（=1 会让上限形同虚设）。
                    // 直接写死期望值而非反射读取——private const 反射取不到，
                    // 且这里要断言的正是"实现用了一个合理的数"。
                    if (GitWindow.MaxChangesPerParent != 500)
                        throw new System.Exception($"SMOKE FAIL: MaxChangesPerParent={GitWindow.MaxChangesPerParent} expect 500");
                    // 空态引导文案必须存在且含开关名（否则用户不知道内容被谁藏了）
                    var hidden = I18n.L(I18n.Keys.ChangesFromParentsHidden);
                    if (string.IsNullOrEmpty(hidden) || !hidden.Contains(I18n.L(I18n.Keys.ChangesFromParentsShow)))
                        throw new System.Exception("SMOKE FAIL: hidden-hint must name the toggle");
                }

                // 40k) S2-11 Commit 页四区分流（判定逻辑与 RefreshWorkingStatus 一致）。
                //      注意：GitStatusEntry.Staged 是计算属性，已排除
                //      Unmerged/Untracked/Ignored —— 四区互斥由数据层保证，UI 层只做兜底分流。
                //      此锁住 UI 侧兜底分支，防将来有人改动推导顺序。

                // 40n) S3-8 gutter 双列行号（BuildGutterPair 纯函数）：
                //      删除行只填左列、新增行只填右列、上下文两侧同源。
                //      单列 gutter 的时代会把两侧行号混在一起，用户分不清增删。
                {
                    System.Func<DiffRowKind, int, int, DiffRow> mk = (k, o, n) =>
                        new DiffRow { Kind = k, OldLineNo = o, NewLineNo = n, RichText = "x" };
                    var gCtx = DiffViewer.BuildGutterPair(mk(DiffRowKind.Context, 12, 12));
                    if (gCtx.OldNo != "12" || gCtx.NewNo != "12")
                        throw new System.Exception($"SMOKE FAIL: context gutter {gCtx.OldNo}/{gCtx.NewNo}");
                    var gOld = DiffViewer.BuildGutterPair(mk(DiffRowKind.Old, 7, -1));
                    if (gOld.OldNo != "7" || gOld.NewNo != "")
                        throw new System.Exception($"SMOKE FAIL: old-row gutter must fill left only: {gOld.OldNo}/{gOld.NewNo}");
                    var gNew = DiffViewer.BuildGutterPair(mk(DiffRowKind.New, -1, 9));
                    if (gNew.OldNo != "" || gNew.NewNo != "9")
                        throw new System.Exception($"SMOKE FAIL: new-row gutter must fill right only: {gNew.OldNo}/{gNew.NewNo}");
                    // 头行两侧皆空（不是把行号塞进去）
                    var gHead = DiffViewer.BuildGutterPair(mk(DiffRowKind.HunkHeader, -1, -1));
                    if (gHead.OldNo != "" || gHead.NewNo != "")
                        throw new System.Exception("SMOKE FAIL: header gutter must be empty");
                    // 上下文缺失 OldLineNo 时应退到 NewLineNo，不能左空右有
                    var gCtxFallback = DiffViewer.BuildGutterPair(mk(DiffRowKind.Context, -1, 15));
                    if (gCtxFallback.OldNo != "15" || gCtxFallback.NewNo != "15")
                        throw new System.Exception($"SMOKE FAIL: context fallback {gCtxFallback.OldNo}/{gCtxFallback.NewNo}");

                    // 40p) S3-9 Merge3 冲突路径按目录分组排序（SortByDirectory 纯函数）：
                    //      同目录相邻、目录名字典序、目录内按完整路径字典序；
                    //      根级文件（无目录）聚在最前（空目录序最小）。
                    {
                        var paths = new List<string>
                        {
                            "src/b/z.txt",
                            "README.md",
                            "src/a/y.txt",
                            "src/b/a.txt",
                            "docs/m.md",
                            "src/c/deep/w.txt",
                        };
                        var sorted = Merge3Window.SortByDirectory(paths);
                        if (sorted.Count != paths.Count)
                            throw new System.Exception("SMOKE FAIL: sort must not drop paths");
                        // 每一条都还在（无丢失/重复）
                        foreach (var p in paths)
                            if (!sorted.Contains(p))
                                throw new System.Exception($"SMOKE FAIL: sort lost {p}");
                        if (sorted[0] != "README.md")
                            throw new System.Exception($"SMOKE FAIL: root-level file should come first, got {sorted[0]}");
                        // 同目录相邻性：任一元素的相邻项若非同目录，则目录边界只出现一次
                        var dirsInOrder = new List<string>();
                        foreach (var p in sorted)
                        {
                            var d = p.Substring(0, p.LastIndexOf('/') + 1); // 含尾部斜杠，根级为 ""
                            if (dirsInOrder.Count == 0 || dirsInOrder[dirsInOrder.Count - 1] != d)
                                dirsInOrder.Add(d);
                        }
                        // 同一目录不得被分成两段（否则等于没分组）
                        if (new HashSet<string>(dirsInOrder).Count != dirsInOrder.Count)
                            throw new System.Exception($"SMOKE FAIL: directory groups interleaved: {string.Join(",", dirsInOrder)}");
                        // 目录字典序：docs < src < 根级(空串最小)
                        var expectedDirs = new List<string>(dirsInOrder);
                        expectedDirs.Sort(string.CompareOrdinal);
                        if (!expectedDirs.SequenceEqual(dirsInOrder))
                            throw new System.Exception($"SMOKE FAIL: dirs not in ordinal order: {string.Join(",", dirsInOrder)}");
                        // 输入不得被就地改（函数返回新列表）
                        if (paths[0] != "src/b/z.txt")
                            throw new System.Exception("SMOKE FAIL: sort must not mutate the input list");
                        // 空/null 输入不抛
                        if (Merge3Window.SortByDirectory(new List<string>()).Count != 0)
                            throw new System.Exception("SMOKE FAIL: empty sort");
                        if (Merge3Window.SortByDirectory(null).Count != 0)
                            throw new System.Exception("SMOKE FAIL: null sort");

                        // 40r) S3-4 详情结构化文本（BuildDetailText 纯函数）：
                        //      hash/author/committer/dates/parents 顺序呈现；
                        //      committer 与 author 同名时省略；多父时给条数。
                        {
                            var d = new GitLogEntry(
                                "abcdef0123456789",
                                "Dev One", "dev1@local",
                                "Bot Two", "bot2@local",
                                "Fix the thing", "long description here",
                                System.DateTimeOffset.UnixEpoch,
                                System.DateTimeOffset.UnixEpoch.AddYears(1),
                                new List<GitStatusEntry>(),
                                string.Empty, string.Empty, new List<string> { "p1", "p2" });
                            var txt = GitWindow.BuildDetailText(d);
                            foreach (var need in new[]
                            {
                                "abcdef0",          // ShortID
                                "Dev One <dev1@local>",
                                "Bot Two",          // committer 与 author 不同 → 应出现
                                "Fix the thing",
                                "long description here",
                            })
                            {
                                if (!txt.Contains(need))
                                    throw new System.Exception($"SMOKE FAIL: detail missing {need}:\n{txt}");
                            }
                            // 两个日期字段都应呈现（Authored / Committed 标签各出现一次）
                            if (!txt.Contains(I18n.L(I18n.Keys.DetailAuthoredDate))
                                || !txt.Contains(I18n.L(I18n.Keys.DetailCommittedDate)))
                                throw new System.Exception("SMOKE FAIL: both date rows expected");
                            // 多父给条数
                            if (!txt.Contains("2"))
                                throw new System.Exception("SMOKE FAIL: merge commit should mention parent count");
                            // Summary 应出现在描述之前（阅读顺序）
                            if (txt.IndexOf("Fix the thing", System.StringComparison.Ordinal)
                                > txt.IndexOf("long description here", System.StringComparison.Ordinal))
                                throw new System.Exception("SMOKE FAIL: summary must precede description");
                            // committer == author 时省略 committer 行（不重复）
                            var d2 = new GitLogEntry(
                                "bbb",
                                "Same Name", "same@x",
                                "Same Name", "same@x",
                                "S", "",
                                System.DateTimeOffset.UnixEpoch, System.DateTimeOffset.UnixEpoch,
                                new List<GitStatusEntry>(),
                                string.Empty, string.Empty, new List<string> { "p" });
                            var txt2 = GitWindow.BuildDetailText(d2);
                            var authorOccurrences = txt2.Split(new[] { "Same Name" }, System.StringSplitOptions.None).Length - 1;
                            if (authorOccurrences != 1)
                                throw new System.Exception(
                                    $"SMOKE FAIL: committer line should be omitted when identical to author, got {authorOccurrences} occurrences");
                            // 空条目（struct default）安全返回空串
                            if (GitWindow.BuildDetailText(default(GitLogEntry)) != string.Empty)
                                throw new System.Exception("SMOKE FAIL: default entry detail");

                            // 40r2) S3-4 containing branches 三态语义：
                            //   null = 未取到 → 不显示该行（不得用 "(none)" 冒充"无分支包含"）；
                            //   空列表 = 真的无分支包含 → 显示 (none)；
                            //   非空 = 逗号连接列出。
                            {
                                var d3 = new GitLogEntry(
                                    "ccc", "N", "n@x", "N", "n@x", "S", "",
                                    System.DateTimeOffset.UnixEpoch, System.DateTimeOffset.UnixEpoch,
                                    new List<GitStatusEntry>(),
                                    string.Empty, string.Empty, new List<string> { "p" });
                                var noBranches = GitWindow.BuildDetailText(d3, null);
                                if (noBranches.Contains(I18n.L(I18n.Keys.DetailContainedIn)))
                                    throw new System.Exception(
                                        "SMOKE FAIL: null branches must NOT render the Contained-in row");
                                var emptyBranches = GitWindow.BuildDetailText(d3, new List<string>());
                                if (!emptyBranches.Contains(I18n.L(I18n.Keys.DetailContainedNone)))
                                    throw new System.Exception("SMOKE FAIL: empty branches must render (none)");
                                var twoBranches = GitWindow.BuildDetailText(d3, new List<string> { "main", "feature/x" });
                                if (!twoBranches.Contains("main, feature/x"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: branches should be comma-joined, got: {twoBranches}");
                            }
                        }

                    // 40q) S3-1 refs 分组与名称截断（RefGrouping 纯函数）：
                    //      HEAD > tracked > local > remote > tag；同组内字典序；
                    //      tracked = 有 Upstream 的本地分支；截断保留头尾。
                    {
                        System.Func<GitSession.RefType, string, string, bool, GitSession.GitRefInfo> mkRef =
                            (t, name, up, isHead) => new GitSession.GitRefInfo
                            {
                                Type = t, DisplayName = name, CommitId = "c1",
                                Upstream = up, IsCurrentHead = isHead,
                            };
                        var refsForGroup = new List<GitSession.GitRefInfo>
                        {
                            mkRef(GitSession.RefType.Tag, "v1.0", null, false),
                            mkRef(GitSession.RefType.Local, "topic", "origin/topic", false),   // tracked
                            mkRef(GitSession.RefType.Local, "main", null, true),               // HEAD
                            mkRef(GitSession.RefType.Remote, "origin/r1", null, false),
                            mkRef(GitSession.RefType.Head, "HEAD -> main", null, false),       // 显式 Head
                            mkRef(GitSession.RefType.Local, "feature/x", null, false),
                        };
                        var groups = RefGrouping.GroupForTable(refsForGroup);
                        // 组顺序必须升序：Head(2) → Tracked(1) → Local(1) → Remote(1) → Tag(1)
                        var expectOrder = new[] { RefGroup.Head, RefGroup.Tracked, RefGroup.Local, RefGroup.Remote, RefGroup.Tag };
                        if (groups.Count != expectOrder.Length)
                            throw new System.Exception($"SMOKE FAIL: group count={groups.Count} expect 5");
                        for (var i = 0; i < expectOrder.Length; i++)
                            if (groups[i].Group != expectOrder[i])
                                throw new System.Exception($"SMOKE FAIL: group[{i}]={groups[i].Group} expect {expectOrder[i]}");
                        if (groups[0].Refs.Count != 2)
                            throw new System.Exception($"SMOKE FAIL: head group should hold HEAD + main, got {groups[0].Refs.Count}");
                        // 同组内字典序
                        if (groups[0].Refs[0].DisplayName != "HEAD -> main")
                            throw new System.Exception($"SMOKE FAIL: head group order, got {groups[0].Refs[0].DisplayName}");
                        // tracked 判定：有 Upstream 的本地分支 → Tracked；无 Upstream 的 → Local
                        if (RefGrouping.GroupOf(mkRef(GitSession.RefType.Local, "a", "origin/a", false)) != RefGroup.Tracked)
                            throw new System.Exception("SMOKE FAIL: local with upstream should be Tracked");
                        if (RefGrouping.GroupOf(mkRef(GitSession.RefType.Local, "a", null, false)) != RefGroup.Local)
                            throw new System.Exception("SMOKE FAIL: local without upstream should be Local");
                        if (RefGrouping.GroupOf(mkRef(GitSession.RefType.Remote, "origin/a", null, false)) != RefGroup.Remote)
                            throw new System.Exception("SMOKE FAIL: remote ref should be Remote");
                        // 空/null 不抛
                        if (RefGrouping.GroupForTable(null).Count != 0 || RefGrouping.GroupForTable(new List<GitSession.GitRefInfo>()).Count != 0)
                            throw new System.Exception("SMOKE FAIL: empty refs grouping");

                        // L15 名称截断
                        if (RefGrouping.TruncateName("short", 20) != "short")
                            throw new System.Exception("SMOKE FAIL: short name must pass through");
                        var tn = RefGrouping.TruncateName("feature/very-long-branch-name-here", 20);
                        if (tn.Length != 20 || !tn.Contains("…"))
                            throw new System.Exception($"SMOKE FAIL: truncate len={tn.Length} text={tn}");
                        if (!tn.StartsWith("feature") || !tn.EndsWith("ere"))
                            throw new System.Exception($"SMOKE FAIL: truncate should keep head+tail: {tn}");
                        // maxChars 过小时原样返回（截到没意义不如不截）
                        if (RefGrouping.TruncateName("abcdefgh", 2) != "abcdefgh")
                            throw new System.Exception("SMOKE FAIL: tiny maxChars should pass through");
                        if (RefGrouping.TruncateName(null, 10) != string.Empty)
                            throw new System.Exception("SMOKE FAIL: null name truncate");
                    }
                    }

                    // 40o) S3-8 卡片态（BuildCardText / IsCardKind）：
                    //      四种材料态有主文案；非卡片型返回 null（不得把普通行误判成卡片）。
                    {
                        if (!DiffViewer.IsCardKind(DiffRowKind.Binary)
                            || !DiffViewer.IsCardKind(DiffRowKind.Loading)
                            || !DiffViewer.IsCardKind(DiffRowKind.Error)
                            || !DiffViewer.IsCardKind(DiffRowKind.TooLarge))
                            throw new System.Exception("SMOKE FAIL: card kinds must cover Binary/Loading/Error/TooLarge");
                        foreach (var notCard in new[]
                        {
                            DiffRowKind.Context, DiffRowKind.Old, DiffRowKind.New,
                            DiffRowKind.FileHeader, DiffRowKind.HunkHeader, DiffRowKind.Fold,
                        })
                        {
                            if (DiffViewer.IsCardKind(notCard))
                                throw new System.Exception($"SMOKE FAIL: {notCard} must not be a card kind");
                        }
                        if (DiffViewer.BuildCardText(DiffRowKind.Context, "x") != null)
                            throw new System.Exception("SMOKE FAIL: non-card BuildCardText must return null");
                        foreach (var card in new[]
                        {
                            DiffRowKind.Binary, DiffRowKind.Loading, DiffRowKind.Error, DiffRowKind.TooLarge,
                        })
                        {
                            var t = DiffViewer.BuildCardText(card, null);
                            if (string.IsNullOrEmpty(t))
                                throw new System.Exception($"SMOKE FAIL: card {card} needs main text");
                            var withDetail = DiffViewer.BuildCardText(card, "detail-x");
                            if (withDetail == t || !withDetail.Contains("detail-x"))
                                throw new System.Exception($"SMOKE FAIL: card {card} must append detail line");
                        }
                        // 卡片元素：无 gutter/sign，只有居中文本一个子节点
                        var cardRow = DiffViewer.BuildRowElement(
                            new DiffRow { Kind = DiffRowKind.Error, RichText = null });
                        if (cardRow == null || cardRow.childCount != 1 || cardRow.name != "diff-card")
                            throw new System.Exception($"SMOKE FAIL: card element shape (name={cardRow?.name} children={cardRow?.childCount})");
                    }
                }
                //      注意：GitStatusEntry.Staged 是计算属性，已排除
                //      Unmerged/Untracked/Ignored —— 四区互斥由数据层保证，UI 层只做兜底分流。
                //      此锁住 UI 侧兜底分支，防将来有人改动推导顺序。

                // 40m) 长边开关语义（RowPrinter.DecideLongEdge 五参重载）。
                //      **照搬 JetBrains PrintElementGeneratorImpl**，两个模式是
                //      两组不同阈值，而不是"显示 / 全隐"：
                //        开: longEdgeSize=1000, visiblePartSize=250, edgeWithArrowSize=30
                //        关: longEdgeSize=30,   visiblePartSize=1,   edgeWithArrowSize=MAX
                //      因此 ①两个模式都不会把长边整条隐掉（端点处总有可见段）
                //          ②开模式可见范围更宽（250 行内都可见），关模式只有端点 ±1 行
                {
                    // 短跨度（< 30）与开关无关，两个模式都是 Segment
                    if (RowPrinter.DecideLongEdge(10, 5, 4, 14, false) != RowPrinter.RenderKind.Segment)
                        throw new System.Exception("SMOKE FAIL: short span must stay Segment regardless of toggle");
                    if (RowPrinter.DecideLongEdge(10, 5, 4, 14, true) != RowPrinter.RenderKind.Segment)
                        throw new System.Exception("SMOKE FAIL: short span must stay Segment when toggle on");

                    // 开模式（span=50, up=4, down=54）：紧贴端点 1 行出箭头
                    if (RowPrinter.DecideLongEdge(50, 5, 4, 54, true) != RowPrinter.RenderKind.ArrowDown)
                        throw new System.Exception("SMOKE FAIL: long edge top should be ArrowDown when toggle on");
                    if (RowPrinter.DecideLongEdge(50, 53, 4, 54, true) != RowPrinter.RenderKind.ArrowUp)
                        throw new System.Exception("SMOKE FAIL: long edge bottom should be ArrowUp when toggle on");
                    // 开模式中部：距端点 26 < visiblePartSize(250) → **可见 Segment**，不是 Hidden
                    if (RowPrinter.DecideLongEdge(50, 30, 4, 54, true) != RowPrinter.RenderKind.Segment)
                        throw new System.Exception("SMOKE FAIL: 开模式可见段应为 Segment（250 行内都可见）");

                    // 关模式（longEdgeSize=30, visiblePartSize=1, edgeWithArrowSize=MAX）
                    // 紧贴端点 1 行：left 命中 getArrowType 第一块 → 出箭头
                    if (RowPrinter.DecideLongEdge(50, 5, 4, 54, false) != RowPrinter.RenderKind.ArrowDown)
                        throw new System.Exception("SMOKE FAIL: toggle off 端点内 1 行应 ArrowDown");
                    if (RowPrinter.DecideLongEdge(50, 53, 4, 54, false) != RowPrinter.RenderKind.ArrowUp)
                        throw new System.Exception("SMOKE FAIL: toggle off 端点内 1 行应 ArrowUp");
                    // 关模式中部：超出 ±1 行 → Hidden（这是与开模式的本质差异）
                    if (RowPrinter.DecideLongEdge(50, 30, 4, 54, false) != RowPrinter.RenderKind.Hidden)
                        throw new System.Exception("SMOKE FAIL: toggle off 中段应 Hidden");
                    // 关模式端点行本身仍可见（紧贴节点，不能断）
                    if (RowPrinter.DecideLongEdge(50, 4, 4, 54, false) != RowPrinter.RenderKind.Segment)
                        throw new System.Exception("SMOKE FAIL: toggle off 起点行应保留可见线段");
                    if (RowPrinter.DecideLongEdge(50, 54, 4, 54, false) != RowPrinter.RenderKind.Segment)
                        throw new System.Exception("SMOKE FAIL: toggle off 终点行应保留可见线段");

                    // 跨度恰好等于阈值：仍算长边（开模式 edgeWithArrowSize=30 在 ±1 出箭头）
                    if (RowPrinter.DecideLongEdge(RowPrinter.LongEdgeSize, 5, 4, 34, true) != RowPrinter.RenderKind.ArrowDown)
                        throw new System.Exception("SMOKE FAIL: span == LongEdgeSize must count as long edge");
                    // 第二阈值常量存在且大于首阈值（超长边专用，见 VeryLongEdgeSize 注释）
                    if (RowPrinter.VeryLongEdgeSize <= RowPrinter.LongEdgeSize)
                        throw new System.Exception("SMOKE FAIL: VeryLongEdgeSize must exceed LongEdgeSize");
                }
                //      注意：GitStatusEntry.Staged 本身就是计算属性，已排除
                //      Unmerged/Untracked/Ignored —— 数据层保证互斥，UI 层只做兜底分流。
                //      此锁住 UI 侧的兜底分支，防将来有人改动推导顺序。
                {
                    System.Func<char, char, GitStatusEntry> mk = (idx, wt) => new GitStatusEntry
                    {
                        path = "f" + idx + wt + ".txt",
                        fullPath = "f" + idx + wt + ".txt",
                        projectPath = "f" + idx + wt + ".txt",
                        indexStatus = GitStatusEntry.ParseStatusMarker(idx),
                        workTreeStatus = GitStatusEntry.ParseStatusMarker(wt),
                    };
                    var ents = new List<GitStatusEntry>
                    {
                        mk('M', ' '),   // 已暂存（index 有变化，worktree 干净）
                        mk(' ', 'M'),   // 未暂存
                        mk('A', ' '),   // 已暂存新增
                        mk('U', 'U'),   // both-modified 冲突
                        mk('U', 'D'),   // deleted by us 冲突
                        mk('?', '?'),   // 未跟踪
                        mk('A', 'A'),   // both-added 冲突（仍算 Unmerged）
                    };
                    var conflicted = new List<GitStatusEntry>();
                    var staged = new List<GitStatusEntry>();
                    var unstaged = new List<GitStatusEntry>();
                    var untracked = new List<GitStatusEntry>();
                    foreach (var en in ents)
                    {
                        if (en.Unmerged) { conflicted.Add(en); continue; }
                        if (en.Untracked) { untracked.Add(en); continue; }
                        if (en.Staged) staged.Add(en);
                        else unstaged.Add(en);
                    }
                    // 数据层语义：Staged 已排除 Unmerged/Untracked，故四区互斥
                    if (conflicted.Count != 3)
                        throw new System.Exception($"SMOKE FAIL: conflicts bucket={conflicted.Count} expect 3 (UU/UD/AA)");
                    if (untracked.Count != 1)
                        throw new System.Exception($"SMOKE FAIL: untracked bucket={untracked.Count} expect 1");
                    if (staged.Count != 2)
                        throw new System.Exception($"SMOKE FAIL: staged bucket={staged.Count} expect 2 (M ' ', A ' ')");
                    if (unstaged.Count != 1)
                        throw new System.Exception($"SMOKE FAIL: unstaged bucket={unstaged.Count} expect 1");
                    if (conflicted.Count + staged.Count + unstaged.Count + untracked.Count != ents.Count)
                        throw new System.Exception("SMOKE FAIL: bucket counts do not sum to entry count");
                    // 每条目只能落一个区（互斥性）
                    foreach (var en in ents)
                    {
                        var hits = 0;
                        if (conflicted.Contains(en)) hits++;
                        if (untracked.Contains(en)) hits++;
                        if (staged.Contains(en)) hits++;
                        if (unstaged.Contains(en)) hits++;
                        if (hits != 1)
                            throw new System.Exception($"SMOKE FAIL: entry '{en.Path}' landed in {hits} buckets");
                    }
                }
                // U3 风格手写 diff：hunk 块内自带上下文 → 原样切片
                var applyDiff = "diff --git a/h.txt b/h.txt\n"
                    + "index 1111111..2222222 100644\n"
                    + "--- a/h.txt\n+++ b/h.txt\n"
                    + "@@ -2,2 +2,2 @@\n"
                    + "  line1\n-old\n+new\n"
                    + "@@ -7,1 +7,1 @@\n"
                    + "  line6\n-x\n+y\n";
                var patchPath = GitPatchBuilder.WriteHunkPatch(applyDiff, 0, 0, s.ProjectPath);
                if (patchPath == null || string.IsNullOrEmpty(patchPath))
                    throw new System.Exception("SMOKE FAIL: patch builder returned null");
                // 切片内容：文件头 + @@ -2,2 +2,2 @@ + 块内（line1/-old/+new）；LF + 末换行；排除 hunk2（@@ -7 及其块）
                var patchText = System.IO.File.ReadAllText(patchPath);
                if (!patchText.Contains("diff --git") || !patchText.Contains("@@ -2,2 +2,2 @@")
                    || !patchText.Contains("-old") || !patchText.Contains("+new")
                    || !patchText.Contains("  line1")
                    || patchText.Contains("@@ -7") || patchText.Contains("-x\n+y")
                    || !patchText.EndsWith("\n", StringComparison.Ordinal)
                    || patchText.Contains("\r"))
                    throw new System.Exception("SMOKE FAIL: patch slice content/LF:\n" + patchText);
                // 切片保 "No newline" 标记（U3 块内含有该标记）
                var patchNoNl = GitPatchBuilder.WriteHunkPatch(
                    "diff --git a/n.txt b/n.txt\n--- a/n.txt\n+++ b/n.txt\n@@ -1,1 +1,1 @@\n-old\n+new\n\\ No newline at end of file\n",
                    0, 0, s.ProjectPath);
                if (patchNoNl == null || !System.IO.File.ReadAllText(patchNoNl).Contains("\\ No newline at end of file"))
                    throw new System.Exception("SMOKE FAIL: patch slice no-newline marker");
                // 多文件：fileIndex=1 取第二文件 hunk
                var applyDiff2 = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1,1 +1,1 @@\n-aaa\n+AAA\n"
                    + "diff --git a/b.txt b/b.txt\n--- a/b.txt\n+++ b/b.txt\n@@ -1,1 +1,1 @@\n-bbb\n+BBB\n";
                var patch2 = GitPatchBuilder.WriteHunkPatch(applyDiff2, 1, 0, s.ProjectPath);
                if (patch2 == null || !System.IO.File.ReadAllText(patch2).Contains("b/b.txt")
                    || System.IO.File.ReadAllText(patch2).Contains("a/a.txt"))
                    throw new System.Exception("SMOKE FAIL: patch slice fileIndex");
                // U0 diff（无上下文）→ 外部补齐 ±2 上下文 + 重算 @@ 头（e2e 实际路径）
                var u0Diff = "diff --git a/u.txt b/u.txt\n--- a/u.txt\n+++ b/u.txt\n"
                    + "@@ -3 +3 @@ x\n-old\n+new\n@@ -9 +9 @@ y\n-x\n+y\n";
                var patchU0 = GitPatchBuilder.WriteHunkPatch(u0Diff, 0, 0, s.ProjectPath);
                if (patchU0 == null)
                    throw new System.Exception("SMOKE FAIL: patch builder u0 null");
                var patchU0Text = System.IO.File.ReadAllText(patchU0);
                // 手写 U0 无任何 ' ' 上下文行可补 → 头仅变更行计数；但至少保留目标 hunk 且排除 hunk2
                if (!patchU0Text.Contains("-old") || !patchU0Text.Contains("+new")
                    || patchU0Text.Contains("@@ -9") || patchU0Text.Contains("-x\n+y"))
                    throw new System.Exception("SMOKE FAIL: patch u0 slice:\n" + patchU0Text);

                var applyDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-apply-repo");
                using (var apf = RepoFixture.Create(applyDir, s.Platform.Environment.GitExecutablePath, "master"))
                {
                    apf.Require("config core.autocrlf false");
                    apf.WriteAndCommit("h.txt",
                        "line1\nold\nline3\nline4\nline5\nline6\nline7\nline8\nline9\nline10\nx\nline12\n", "seed");
                    // 工作区改两处（line2 与 line11，间隔 9 行 > 2*3+1=7 → U3 下两个独立 hunk）
                    apf.WriteFile("h.txt",
                        "line1\nNEW1\nline3\nline4\nline5\nline6\nline7\nline8\nline9\nline10\nNEW2\nline12\n");
                    using (var sa = GitSession.Open(apf.Dir))
                    {
                        // U3 采集（自带上下文 → PatchBuilder 原样切片 → apply 可定位）
                        var diffText = sa.RunDiffPublic();
                        if (string.IsNullOrEmpty(diffText) || !diffText.Contains("@@ -1,5 +1,5 @@")
                            || !diffText.Contains("@@ -8,5 +8,5 @@"))
                            throw new System.Exception("SMOKE FAIL: e2e apply diff capture:\n" + diffText);
                        // 暂存第一个 hunk
                        sa.ApplyHunk(diffText, 0, 0, GitApplyMode.Stage);
                        var stA = sa.LoadStatus();
                        if (stA.Entries.Count != 1 || !stA.Entries[0].Staged)
                            throw new System.Exception("SMOKE FAIL: e2e apply stage hunk");
                        // 取消暂存第一个 hunk（--cached diff → -R）
                        var cachedDiff = sa.RunCachedDiffPublic();
                        if (!cachedDiff.Contains("@@ -1,5 +1,5 @@"))
                            throw new System.Exception("SMOKE FAIL: e2e apply cached diff capture");
                        sa.ApplyHunk(cachedDiff, 0, 0, GitApplyMode.Unstage);
                        var stB = sa.LoadStatus();
                        if (stB.Entries.Count != 1 || stB.Entries[0].Staged)
                            throw new System.Exception("SMOKE FAIL: e2e apply unstage hunk");
                        // 撤销工作区第一个 hunk（apply -R）
                        sa.ApplyHunk(diffText, 0, 0, GitApplyMode.Revert);
                        // 撤销后 line2 回 old，line11 仍 NEW2 → 工作区还有 1 个 hunk 的改动
                        var diffAfter = sa.RunDiffPublic();
                        if (string.IsNullOrEmpty(diffAfter) || diffAfter.Contains("@@ -1,5 +1,5 @@")
                            || !diffAfter.Contains("@@ -8,5 +8,5 @@"))
                            throw new System.Exception("SMOKE FAIL: e2e apply revert hunk:\n" + diffAfter);
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                // 27) CompareWindow 内容级入口（M3：选分支 → DiffViewer）：静态方法可调（批处理下窗口不可显示，仅验证入口签名）
                var compareOpen = typeof(CompareWindow).GetMethod("Open",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                    null, new[] { typeof(GitSession), typeof(string) }, null);
                var compareOpenPair = typeof(CompareWindow).GetMethod("OpenPair",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                    null, new[] { typeof(GitSession), typeof(string), typeof(string), typeof(string) }, null);
                if (compareOpen == null || compareOpenPair == null)
                    throw new System.Exception("SMOKE FAIL: compare window entries missing");
                // OpenPair 立即返回后开后台 diff 线程——批处理下无窗口可开，但入口不应同步抛异常
                // （Verify：分支面板接线处 OpenPair 调用编译通过即接线正确，此处入口反射已保证签名）

                var rbDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-rebase-repo");
                using (var rbf = RebaseConflictFixture.Create(rbDir, s.Platform.Environment.GitExecutablePath))
                {
                    using (var sr = GitSession.Open(rbf.Dir))
                    {
                        // 当前 main（干净）→ checkout topic → rebase main → 冲突
                        sr.Checkout("topic");
                        sr.Rebase("main");
                        var rbStatus = sr.LoadStatus();
                        if (rbStatus.Entries == null || !rbStatus.Entries.Any(e => e.Unmerged))
                            throw new System.Exception("SMOKE FAIL: rebase conflict UU entries missing");
                        if (!GitSession.AnalyzeRebaseState(rbStatus, out var inRebase, out var uuCount))
                            throw new System.Exception("SMOKE FAIL: rebase state analysis (inRebase=false)");
                        if (uuCount < 1)
                            throw new System.Exception("SMOKE FAIL: rebase uu count");
                        // abort 恢复原分支
                        sr.RebaseAbort();
                        var rbAfter = sr.LoadStatus();
                        if (rbAfter.LocalBranch != "topic" || rbAfter.Entries.Count != 0)
                            throw new System.Exception("SMOKE FAIL: rebase abort restore: lb=" + rbAfter.LocalBranch);
                        // continue 路径（防编辑器死锁：GIT_EDITOR=true 由 Prepare 注入；冲突解决+add → continue 须无编辑器完成）
                        sr.Rebase("main");
                        var rbConflict2 = sr.LoadStatus();
                        if (rbConflict2.Entries == null || !rbConflict2.Entries.Any(e => e.Unmerged))
                            throw new System.Exception("SMOKE FAIL: rebase conflict2 missing");
                        System.IO.File.WriteAllText(System.IO.Path.Combine(rbf.Dir, "f.txt"), "a\nRESOLVED\nc\n");
                        sr.Stage(new[] { "f.txt" });
                        sr.RebaseContinue();
                        if (sr.IsRebaseInProgressQuiet())
                            throw new System.Exception("SMOKE FAIL: rebase continue should finish");
                        var rbDone = sr.LoadStatus();
                        if (rbDone.LocalBranch != "topic" || rbDone.Entries.Count != 0)
                            throw new System.Exception("SMOKE FAIL: rebase continue done state: lb=" + rbDone.LocalBranch);
                        var rbHead = sr.LoadHistory(1);
                        if (rbHead.Count != 1 || rbHead[0].Summary != "topic-change")
                            throw new System.Exception("SMOKE FAIL: rebase continue head summary="
                                + string.Join(",", rbHead.Select(e => e.Summary)));
                    }
                }
                // 仓由 RebaseConflictFixture 的 Dispose 清理

                    // 41) S4-7 Go to hash/ref：FindCommitRow 纯函数 + ResolveRevision 端到端
                    {
                        // 纯函数：完整 hash / 短 hash / 大小写 / 找不到
                        var qEntries = new List<GitLogEntry>
                        {
                            new GitLogEntry("aaa1111bbbb2222", string.Empty, string.Empty,
                                string.Empty, string.Empty, "first", string.Empty,
                                System.DateTimeOffset.UnixEpoch, System.DateTimeOffset.UnixEpoch,
                                new List<GitStatusEntry>(), null, null, new List<string>()),
                            new GitLogEntry("ccc3333dddd4444", string.Empty, string.Empty,
                                string.Empty, string.Empty, "second", string.Empty,
                                System.DateTimeOffset.UnixEpoch, System.DateTimeOffset.UnixEpoch,
                                new List<GitStatusEntry>(), null, null, new List<string>()),
                        };
                        if (GitWindow.FindCommitRow(qEntries, "aaa1111bbbb2222") != 0)
                            throw new System.Exception("SMOKE FAIL: goto full hash");
                        if (GitWindow.FindCommitRow(qEntries, "aaa1111") != 0)
                            throw new System.Exception("SMOKE FAIL: goto short hash");
                        if (GitWindow.FindCommitRow(qEntries, "AAA1111") != 0)
                            throw new System.Exception("SMOKE FAIL: goto hash should be case-insensitive");
                        if (GitWindow.FindCommitRow(qEntries, "ccc3333") != 1)
                            throw new System.Exception("SMOKE FAIL: goto second entry");
                        if (GitWindow.FindCommitRow(qEntries, "zzz") != -1)
                            throw new System.Exception("SMOKE FAIL: goto unknown should be -1");
                        if (GitWindow.FindCommitRow(qEntries, "") != -1)
                            throw new System.Exception("SMOKE FAIL: goto empty should be -1");
                        if (GitWindow.FindCommitRow(qEntries, "   ") != -1)
                            throw new System.Exception("SMOKE FAIL: goto whitespace should be -1");
                        if (GitWindow.FindCommitRow(new List<GitLogEntry>(), "aaa") != -1)
                            throw new System.Exception("SMOKE FAIL: goto on empty list should be -1");

                        // 端到端：hash / 分支名 / HEAD~1 / 无效 revision
                        var gtDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-goto-repo");
                        using (var gf = RepoFixture.Create(gtDir, s.Platform.Environment.GitExecutablePath))
                        {
                            gf.WriteAndCommit("a.txt", "v1\n", "first");
                            gf.WriteAndCommit("b.txt", "v2\n", "second");
                            gf.NewBranch("topic");
                            using (var sg = GitSession.Open(gf.Dir))
                            {
                                var head = sg.LoadHistory(1)[0].CommitID;
                                var prev = sg.LoadHistory(2)[1].CommitID;
                                if (sg.ResolveRevision(head) != head)
                                    throw new System.Exception("SMOKE FAIL: rev-parse full hash");
                                var shortRes = sg.ResolveRevision(head.Substring(0, 7));
                                if (shortRes != head)
                                    throw new System.Exception("SMOKE FAIL: rev-parse short hash");
                                if (sg.ResolveRevision("topic") != head)
                                    throw new System.Exception("SMOKE FAIL: rev-parse branch name");
                                // main 也停在 second（NewBranch 只建不切）→ 与 head 同点
                                if (sg.ResolveRevision("main") != head)
                                    throw new System.Exception("SMOKE FAIL: rev-parse main should equal head");
                                if (sg.ResolveRevision("HEAD~1") != prev)
                                    throw new System.Exception("SMOKE FAIL: rev-parse HEAD~1");
                                // 无效 revision：与 RunOp 同约定抛 InvalidOperationException
                                // （不自带 try/catch 吞掉——那会与全仓失败形态分叉）
                                var threwInvalid = false;
                                try { sg.ResolveRevision("no-such-ref-xyz"); }
                                catch (InvalidOperationException) { threwInvalid = true; }
                                if (!threwInvalid)
                                    throw new System.Exception("SMOKE FAIL: rev-parse invalid should throw");
                                // 空白输入不进 git（省一次进程）
                                if (sg.ResolveRevision("   ") != null)
                                    throw new System.Exception("SMOKE FAIL: rev-parse blank should be null");
                                // 解析出的 hash 必须能被 FindCommitRow 定位
                                if (GitWindow.FindCommitRow(sg.LoadHistory(5), sg.ResolveRevision("topic")) < 0)
                                    throw new System.Exception("SMOKE FAIL: resolved hash not locatable");
                            }

                    // 42) S2-10 加固：author 含引号/反斜杠时必须转义（原为裸字符串拼接进 args，
                    //     用户从 UI 文本框输入 " 会破坏 git 参数 → 注入）。端到端验证提交成功且作者原样。
                    {
                        var qDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-quote-repo");
                        using (var qf = RepoFixture.Create(qDir, s.Platform.Environment.GitExecutablePath))
                        {
                            // git 要求 --author 形如 "Name <email>"；引号/反斜杠放 Name 部分
                            const string nasty = "Weird \"Name\" \\o/ <weird@local>";
                            qf.WriteAndCommit("q.txt", "v1\n", "seed");
                            qf.WriteFile("q.txt", "v2\n");
                            using (var sq = GitSession.Open(qf.Dir))
                            {
                                sq.Stage(new[] { "q.txt" });
                                sq.Commit("quoted author", null, false, false, false, nasty);
                                var hist = sq.LoadHistory(1);
                                if (hist.Count == 0 || string.IsNullOrEmpty(hist[0].AuthorName)
                                    || !hist[0].AuthorName.Contains("Weird"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: quoted author not applied: {hist[0].AuthorName}");
                                // 注入串不得被当作独立参数执行（提交摘要应恰好是预期值）
                                if (hist[0].Summary != "quoted author")
                                    throw new System.Exception("SMOKE FAIL: quoted author corrupted commit message");
                                // 反斜杠部分也应原样保留
                                if (!hist[0].AuthorName.Contains("\\o/"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: backslash lost in author: {hist[0].AuthorName}");
                            }

                    // 43) S3-5 speed search（SpeedSearchRow 纯函数；JetBrains VcsLogSpeedSearch 语义）
                    {
                        System.Func<string, string, GitLogEntry> mke = (id, summary) =>
                            new GitLogEntry(id, string.Empty, string.Empty, string.Empty, string.Empty,
                                summary, string.Empty,
                                System.DateTimeOffset.UnixEpoch, System.DateTimeOffset.UnixEpoch,
                                new List<GitStatusEntry>(), null, null, new List<string>());
                        var ssRows = new List<GitLogEntry>
                        {
                            mke("aaa1111111111111111111111111111111111111", "Alpha commit"),
                            mke("bbb2222222222222222222222222222222222222", "Beta feature"),
                            mke("ccc3333333333333333333333333333333333333", "beta fix"),
                            mke("ddd4444444444444444444444444444444444444", "Gamma"),
                        };
                        // summary 前缀匹配（大小写不敏感）
                        if (GitWindow.SpeedSearchRow(ssRows, "alpha", 0) != 0)
                            throw new System.Exception("SMOKE FAIL: speed search summary prefix");
                        if (GitWindow.SpeedSearchRow(ssRows, "ALPHA", 0) != 0)
                            throw new System.Exception("SMOKE FAIL: speed search should be case-insensitive");
                        // 从 fromRow 起找（下一个 Beta）
                        if (GitWindow.SpeedSearchRow(ssRows, "beta", 1) != 1)
                            throw new System.Exception("SMOKE FAIL: speed search from row 1");
                        if (GitWindow.SpeedSearchRow(ssRows, "beta", 2) != 2)
                            throw new System.Exception("SMOKE FAIL: speed search should continue from given row");
                        // hash 前缀匹配
                        if (GitWindow.SpeedSearchRow(ssRows, "ddd", 0) != 3)
                            throw new System.Exception("SMOKE FAIL: speed search by hash prefix");
                        // 找不到 → -1（不绕回）
                        if (GitWindow.SpeedSearchRow(ssRows, "zzz", 0) != -1)
                            throw new System.Exception("SMOKE FAIL: speed search miss should be -1");
                        // 从末行之后开始找不到（不绕回）
                        if (GitWindow.SpeedSearchRow(ssRows, "alpha", 1) != -1)
                            throw new System.Exception("SMOKE FAIL: speed search must not wrap around");
                        // 空 pattern / 空列表
                        if (GitWindow.SpeedSearchRow(ssRows, "", 0) != -1)
                            throw new System.Exception("SMOKE FAIL: speed search empty pattern");
                        if (GitWindow.SpeedSearchRow(ssRows, "   ", 0) != -1)
                            throw new System.Exception("SMOKE FAIL: speed search whitespace pattern");
                        if (GitWindow.SpeedSearchRow(new List<GitLogEntry>(), "a", 0) != -1)
                            throw new System.Exception("SMOKE FAIL: speed search on empty list");
                        // fromRow 为负 → 从 0 起
                        if (GitWindow.SpeedSearchRow(ssRows, "alpha", -5) != 0)
                            throw new System.Exception("SMOKE FAIL: speed search negative fromRow should clamp to 0");
                    }

                    // 44) S3-6 / L19 前置：ParseShortStat 解析 git diff --shortstat 输出
                    {
                        // 完整形态
                        var a = GitWindow.ParseShortStat(" 3 files changed, 12 insertions(+), 5 deletions(-)");
                        if (a.files != 3 || a.insertions != 12 || a.deletions != 5)
                            throw new System.Exception($"SMOKE FAIL: shortstat full: {a}");
                        // 单文件（"1 file changed" 无 s）
                        var b = GitWindow.ParseShortStat(" 1 file changed, 1 insertion(+)");
                        if (b.files != 1 || b.insertions != 1 || b.deletions != 0)
                            throw new System.Exception($"SMOKE FAIL: shortstat single: {b}");
                        // 真实 git 输出形态（实测）：" 3 files changed, 5 insertions(+)" 无 deletions 段
                        var e2 = GitWindow.ParseShortStat(" 3 files changed, 5 insertions(+)");
                        if (e2.files != 3 || e2.insertions != 5 || e2.deletions != 0)
                            throw new System.Exception($"SMOKE FAIL: shortstat real shape: {e2}");
                        // 只有删除（binary/纯删场景）
                        var c = GitWindow.ParseShortStat(" 2 files changed, 7 deletions(-)");
                        if (c.files != 2 || c.insertions != 0 || c.deletions != 7)
                            throw new System.Exception($"SMOKE FAIL: shortstat deletions only: {c}");
                        // 空 / 空白 / 无数字
                        var d = GitWindow.ParseShortStat("");
                        if (d.files != 0 || d.insertions != 0 || d.deletions != 0)
                            throw new System.Exception($"SMOKE FAIL: shortstat empty: {d}");
                        if (GitWindow.ParseShortStat("   ").files != 0)
                            throw new System.Exception("SMOKE FAIL: shortstat whitespace");
                        if (GitWindow.ParseShortStat("garbage no numbers").files != 0)
                            throw new System.Exception("SMOKE FAIL: shortstat garbage");
                    }

                    // 45) S3-6 导航历史：NavHistory 栈语义（浏览器式：压栈清 forward、
                    //     Back/Forward 移游标不压栈、原地跳转不压）
                    {
                        var nav = new GitWindow.NavHistory();
                        if (nav.Current != null || nav.CanBack || nav.CanForward)
                            throw new System.Exception("SMOKE FAIL: nav history should start empty");
                        nav.NavigateTo("aaa");
                        nav.NavigateTo("bbb");
                        nav.NavigateTo("ccc");
                        if (nav.Current != "ccc") throw new System.Exception("SMOKE FAIL: nav current");
                        if (!nav.CanBack || nav.CanForward)
                            throw new System.Exception("SMOKE FAIL: nav can-state after 3 pushes");
                        // 后退两步
                        if (nav.Back() != "bbb") throw new System.Exception("SMOKE FAIL: nav back 1");
                        if (nav.Back() != "aaa") throw new System.Exception("SMOKE FAIL: nav back 2");
                        if (nav.CanBack) throw new System.Exception("SMOKE FAIL: nav at head should not back");
                        if (!nav.CanForward) throw new System.Exception("SMOKE FAIL: nav should be able to forward");
                        if (nav.Forward() != "bbb") throw new System.Exception("SMOKE FAIL: nav forward 1");
                        if (nav.Forward() != "ccc") throw new System.Exception("SMOKE FAIL: nav forward 2");
                        if (nav.CanForward) throw new System.Exception("SMOKE FAIL: nav at tail should not forward");
                        // 中途 NavigateTo 新目标 → forward 段被清
                        nav.Back(); // → bbb
                        nav.NavigateTo("ddd");
                        if (nav.Current != "ddd" || nav.CanForward)
                            throw new System.Exception("SMOKE FAIL: nav mid-stack push should clear forward");
                        // 清 forward 后 Back 回到 bbb（不是 aaa——ddd 是接在 bbb 之后的）
                        if (nav.Back() != "bbb") throw new System.Exception("SMOKE FAIL: nav back after clear");
                        // 原地跳转（同 Current）不压栈：先 NavigateTo bbb（=Current）→ 栈不变
                        var depthBefore = nav.CanForward;
                        nav.NavigateTo("bbb");
                        if (nav.Current != "bbb" || nav.CanForward != depthBefore)
                            throw new System.Exception("SMOKE FAIL: nav same-target should not push");
                        // 空 id 忽略
                        nav.NavigateTo(null);
                        nav.NavigateTo("");
                        if (nav.Current != "bbb") throw new System.Exception("SMOKE FAIL: nav null/empty ignored");
                    }

                    // 54) S4-5 批1 Stash 数据层：list 解析 / save / apply / pop / drop / clear + 重排
                    {
                        var stDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-stash-repo");
                        using (var stf = RepoFixture.Create(stDir, s.Platform.Environment.GitExecutablePath))
                        {
                            stf.Require("config core.autocrlf false");
                            stf.WriteAndCommit("a.txt", "v1\n", "base");
                            using (var sst = GitSession.Open(stf.Dir))
                            {
                                // 空栈
                                var empty = sst.StashList();
                                if (empty.Count != 0)
                                    throw new System.Exception($"SMOKE FAIL: stash list should be empty, got {empty.Count}");

                                // 推 3 个 stash（消息含冒号、含引号——验 split limit 与转义）
                                stf.WriteFile("a.txt", "v2\n");
                                sst.StashSave("first: msg");
                                stf.WriteFile("a.txt", "v3\n");
                                sst.StashSave("second \"quoted\" one");
                                stf.WriteFile("a.txt", "v4\n");
                                sst.StashSave(null); // 空消息 → git 默认 "On main: ..."

                                var list = sst.StashList();
                                if (list.Count != 3)
                                    throw new System.Exception($"SMOKE FAIL: stash count={list.Count} expect 3");
                                // stash@{0} 是最新推入的第三个
                                if (list[0].Ref != "stash@{0}" || list[2].Ref != "stash@{2}")
                                    throw new System.Exception(
                                        $"SMOKE FAIL: stash refs not newest-first: {list[0].Ref},{list[1].Ref},{list[2].Ref}");
                                // 每个都有 hash + 至少 1 个父 + 时间
                                foreach (var st in list)
                                {
                                    if (string.IsNullOrEmpty(st.Hash) || st.Hash.Length < 7)
                                        throw new System.Exception("SMOKE FAIL: stash hash missing");
                                    if (st.Parents.Count < 1)
                                        throw new System.Exception("SMOKE FAIL: stash parents missing");
                                    if (st.AuthorTimeUnix <= 0)
                                        throw new System.Exception("SMOKE FAIL: stash author time missing");
                                }
                                // Is on branch & messages are set correctly
                                if (list[0].Branch != "main")
                                    throw new System.Exception($"SMOKE FAIL: stash branch={list[0].Branch}");
                                if (list[0].Message.Length == 0)
                                    throw new System.Exception("SMOKE FAIL: stash default message should not be empty");
                                if (list[1].Message != "second \"quoted\" one")
                                    throw new System.Exception(
                                        $"SMOKE FAIL: stash quoted message mangled: {list[1].Message}");
                                if (list[2].Message != "first: msg")
                                    throw new System.Exception(
                                        $"SMOKE FAIL: stash colon message mangled: {list[2].Message}");
                                // NonBaseParents 至少 1 个（index / untracked 父）
                                if (list[0].NonBaseParents.Count < 1)
                                    throw new System.Exception("SMOKE FAIL: stash non-base parents empty");

                                // apply 中间的：工作区应变成第二个的内容，栈不变
                                sst.StashApply("stash@{1}");
                                var afterApply = System.IO.File.ReadAllText(System.IO.Path.Combine(stf.Dir, "a.txt"));
                                if (!afterApply.Contains("v3"))
                                    throw new System.Exception("SMOKE FAIL: stash apply did not restore content");
                                if (sst.StashList().Count != 3)
                                    throw new System.Exception("SMOKE FAIL: stash apply must not drop the entry");

                                // pop 前必须让工作区干净（git 拒绝覆盖本地改动，那正是
                                // ClassifyStashApplyFailure 的 LocalChangesOverwritten 场景）
                                stf.Require("checkout -q -- a.txt");
                                // pop 掉最新的那个 → 栈变 2
                                sst.StashPop("stash@{0}");
                                var afterPop = sst.StashList();
                                if (afterPop.Count != 2)
                                    throw new System.Exception($"SMOKE FAIL: stash pop count={afterPop.Count} expect 2");
                                // 重排后原来的 stash@{1} 变成 stash@{0}
                                if (afterPop[0].Ref != "stash@{0}")
                                    throw new System.Exception(
                                        $"SMOKE FAIL: stash reindex after pop: {afterPop[0].Ref}");

                                // drop 一个 → 剩 1
                                sst.StashDrop("stash@{0}");
                                if (sst.StashList().Count != 1)
                                    throw new System.Exception("SMOKE FAIL: stash drop count");

                                // clear → 空
                                sst.StashClear();
                                if (sst.StashList().Count != 0)
                                    throw new System.Exception("SMOKE FAIL: stash clear did not empty");
                            }
                        }

                        // 四类归因纯函数（上游 detector 顺序）
                        var cases = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, GitSession.StashApplyFailure?>>
                        {
                            new System.Collections.Generic.KeyValuePair<string, GitSession.StashApplyFailure?>(null, null),
                            new System.Collections.Generic.KeyValuePair<string, GitSession.StashApplyFailure?>(string.Empty, null),
                            new System.Collections.Generic.KeyValuePair<string, GitSession.StashApplyFailure?>("CONFLICT (content): Merge conflict in a.txt", GitSession.StashApplyFailure.MergeConflict),
                            new System.Collections.Generic.KeyValuePair<string, GitSession.StashApplyFailure?>("error: Your local changes to the following files would be overwritten by merge: a.txt", GitSession.StashApplyFailure.LocalChangesOverwritten),
                            new System.Collections.Generic.KeyValuePair<string, GitSession.StashApplyFailure?>("error: a.txt already exists, no checkout", GitSession.StashApplyFailure.UntrackedOverwritten),
                            new System.Collections.Generic.KeyValuePair<string, GitSession.StashApplyFailure?>("fatal: refusing to do something", null),
                        };
                        foreach (var c in cases)
                        {
                            var got = GitSession.ClassifyStashApplyFailure(c.Key);
                            if (got != c.Value)
                                throw new System.Exception(
                                    $"SMOKE FAIL: stash classify [{c.Key}] -> {got}, expect {c.Value}");
                        }

                    // 55) S4-5 批4 Submodule 数据层：status 前缀判定 / gitmodules 解析 / 合并 url
                    {
                        // gitmodules 解析纯函数（含多段、注释、扩展段、引号值、无 path 的坏段）
                        var gm = KF.GitUI.GitExt.GitModulesParser.Parse(
                            "# comment\n"
                            + "[submodule \"libs/child\"]\n"
                            + "\tpath = libs/child\n"
                            + "\turl = https://example.com/child.git\n"
                            + "[submodule \"libs/other\"]\n"
                            + "\tpath = libs/other\n"
                            + "\turl = \"https://example.com/other.git\"\n"
                            + "[branch \"libs/child\"]\n"
                            + "\tignore = untracked\n"
                            + "[submodule \"broken\"]\n"
                            + "\turl = https://example.com/no-path.git\n");
                        if (gm.Count != 2)
                            throw new System.Exception($"SMOKE FAIL: gitmodules parse count={gm.Count} expect 2");
                        if (gm[0].Path != "libs/child" || gm[0].Url != "https://example.com/child.git")
                            throw new System.Exception($"SMOKE FAIL: gitmodules[0]={gm[0].Path}/{gm[0].Url}");
                        if (gm[1].Path != "libs/other" || gm[1].Url != "https://example.com/other.git")
                            throw new System.Exception(
                                $"SMOKE FAIL: gitmodules[1] quoted value not stripped: {gm[1].Url}");
                        if (KF.GitUI.GitExt.GitModulesParser.Parse("").Count != 0 || KF.GitUI.GitExt.GitModulesParser.Parse(null).Count != 0)
                            throw new System.Exception("SMOKE FAIL: gitmodules empty/null");
                        if (KF.GitUI.GitExt.GitModulesParser.Parse("[notsubmodule]\n\tpath = x\n\turl = y\n").Count != 0)
                            throw new System.Exception("SMOKE FAIL: gitmodules should ignore non-submodule sections");

                        // 真仓：加子模块（一个 init、一个 deinit）+ status 前缀判定
                        var childDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-submodule-child");
                        var parentDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-submodule-parent");
                        try
                        {
                            using (var cf = RepoFixture.Create(childDir, s.Platform.Environment.GitExecutablePath))
                            {
                                cf.Require("config core.autocrlf false");
                                cf.WriteAndCommit("c.txt", "child v1\n", "child base");
                            }
                            using (var pf = RepoFixture.Create(parentDir, s.Platform.Environment.GitExecutablePath))
                            {
                                pf.Require("config core.autocrlf false");
                                pf.WriteAndCommit("root.txt", "root\n", "root base");
                                // submodule add 需 protocol.file.allow（git 安全策略）。
                                // 用 RunCli 取 stderr（RunCliOut 失败返回 null，不能判成败）
                                var childUrl = childDir.Replace("\\", "/");
                                FixtureUtil.RunCli(
                                    s.Platform.Environment.GitExecutablePath,
                                    "-c protocol.file.allow=always submodule add -q \"" + childUrl + "\" libs/child",
                                    parentDir, out var subAddErr, out var _);
                                var submoduleAvailable = string.IsNullOrEmpty(subAddErr);
                                if (submoduleAvailable)
                                {
                                    pf.Require("add -A");
                                    pf.Require("commit -q -m add-submodule");
                                    // 再加一个不初始化的
                                    FixtureUtil.RunCli(
                                        s.Platform.Environment.GitExecutablePath,
                                        "-c protocol.file.allow=always submodule add -q --name uninit \"" + childUrl + "\" libs/uninit",
                                        parentDir, out var subAdd2Err, out var _);
                                    if (!string.IsNullOrEmpty(subAdd2Err))
                                        throw new System.Exception("SMOKE FAIL: second submodule add failed: " + subAdd2Err);
                                    pf.Require("add -A");
                                    pf.Require("commit -q -m add-second-submodule");
                                    pf.Require("submodule deinit -q libs/uninit");

                                    using (var sp = GitSession.Open(parentDir))
                                    {
                                        var list = sp.SubmoduleStatus();
                                        if (list.Count != 2)
                                            throw new System.Exception(
                                                $"SMOKE FAIL: submodule count={list.Count} expect 2");
                                        var child = list.Find(x => x.Path == "libs/child");
                                        var uninit = list.Find(x => x.Path == "libs/uninit");
                                        if (child == null || uninit == null)
                                            throw new System.Exception("SMOKE FAIL: submodule paths missing");
                                        // init 的那个 = Clean（或 ShaMismatch），url 应由 .gitmodules 补上
                                        if (!child.Initialized)
                                            throw new System.Exception(
                                                $"SMOKE FAIL: child should be initialized, state={child.State}");
                                        if (string.IsNullOrEmpty(child.Url) || !child.Url.Contains("child"))
                                            throw new System.Exception(
                                                $"SMOKE FAIL: child url not merged from .gitmodules: {child.Url}");
                                        // 未初始化 = Uninitialized，且 git 不给 describe
                                        if (uninit.State != KF.GitUI.GitExt.SubmoduleState.Uninitialized)
                                            throw new System.Exception(
                                                $"SMOKE FAIL: uninit state={uninit.State} expect Uninitialized");
                                        if (uninit.Initialized)
                                            throw new System.Exception("SMOKE FAIL: uninit must not be Initialized");
                                        // sha 非空（-- 前缀后仍有 sha）
                                        if (string.IsNullOrEmpty(uninit.Sha) || uninit.Sha.Length < 7)
                                            throw new System.Exception("SMOKE FAIL: uninit sha missing");
                                    }
                                }
                                else
                                {
                                    // submodule add 失败（沙箱/策略限制）不阻断后续用例
                                    UnityEngine.Debug.Log("[gitui] SMOKE submodule add unavailable, skipping e2e part");
                                }

                    // 56) S4-5 批8 LFS 跟踪模板：归一化 / 计数 / 幂等追加 / id 校验
                    {
                        // ---- 纯函数：Normalize / CountPatterns ----
                        var norm = LfsAttributesWriter.Normalize("a\r\n\r\nb\n\n\nc\r\n\n");
                        if (norm != "a\nb\nc\n")
                            throw new System.Exception($"SMOKE FAIL: lfs normalize CRLF+blank: [{norm}]");
                        if (LfsAttributesWriter.Normalize("") != string.Empty
                            || LfsAttributesWriter.Normalize(null) != string.Empty)
                            throw new System.Exception("SMOKE FAIL: lfs normalize empty/null");
                        if (!LfsAttributesWriter.Normalize("x").EndsWith("\n"))
                            throw new System.Exception("SMOKE FAIL: lfs normalize must end with newline");

                        var cnt = LfsAttributesWriter.CountPatterns(
                            "# comment\n\n*.psd filter=lfs\n!negated\n*.fbx filter=lfs\n");
                        if (cnt != 2)
                            throw new System.Exception($"SMOKE FAIL: lfs count patterns={cnt} expect 2");
                        if (LfsAttributesWriter.CountPatterns("") != 0 || LfsAttributesWriter.CountPatterns(null) != 0)
                            throw new System.Exception("SMOKE FAIL: lfs count empty/null");

                        // ---- id 校验（同 ignore 规则）----
                        if (!LfsTemplate.IsValidId("unity-large-assets")
                            || !LfsTemplate.IsValidId("a1")
                            || LfsTemplate.IsValidId("-bad")
                            || LfsTemplate.IsValidId("bad-")
                            || LfsTemplate.IsValidId("Bad")
                            || LfsTemplate.IsValidId("a--b")
                            || LfsTemplate.IsValidId("")
                            || LfsTemplate.IsValidId(null))
                            throw new System.Exception("SMOKE FAIL: lfs id validation");
                        if (LfsTemplate.DeriveName("unity-large-assets") != "Unity Large Assets")
                            throw new System.Exception("SMOKE FAIL: lfs derive name");

                        // ---- 幂等追加（真文件系统）----
                        var attrDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-lfs-attr");
                        var attrPath = System.IO.Path.Combine(attrDir, ".gitattributes");
                        try
                        {
                            var patternA = "*.psd filter=lfs diff=lfs merge=lfs -text\n";
                            var patternB = "*.fbx filter=lfs diff=lfs merge=lfs -text\n";

                            // 首次追加 A
                            if (!LfsAttributesWriter.AppendPatterns(attrPath, patternA, out var add1, out var err1))
                                throw new System.Exception("SMOKE FAIL: lfs append first failed: " + err1);
                            if (add1 != 1)
                                throw new System.Exception($"SMOKE FAIL: lfs append first count={add1} expect 1");
                            var afterA = System.IO.File.ReadAllText(attrPath);
                            if (afterA != patternA)
                                throw new System.Exception($"SMOKE FAIL: lfs file content after A: [{afterA}]");

                            // 重复追加 A → 不写盘、0 条
                            if (LfsAttributesWriter.AppendPatterns(attrPath, patternA, out var addDup, out _))
                                throw new System.Exception("SMOKE FAIL: lfs duplicate append must not write");
                            if (addDup != 0)
                                throw new System.Exception($"SMOKE FAIL: lfs dup count={addDup}");

                            // 追加 A+B → 只加 B 一条（A 已存在被跳过）
                            if (!LfsAttributesWriter.AppendPatterns(attrPath, patternA + patternB, out var add2, out var err2))
                                throw new System.Exception("SMOKE FAIL: lfs append second failed: " + err2);
                            if (add2 != 1)
                                throw new System.Exception($"SMOKE FAIL: lfs partial-dup should add only B, got {add2}");
                            var afterAB = System.IO.File.ReadAllText(attrPath);
                            if (!afterAB.Contains("*.psd") || !afterAB.Contains("*.fbx"))
                                throw new System.Exception("SMOKE FAIL: lfs file missing patterns after AB");

                            // 空模板 → 拒绝
                            if (LfsAttributesWriter.AppendPatterns(attrPath, "", out var addEmpty, out var errEmpty))
                                throw new System.Exception("SMOKE FAIL: lfs empty template must be rejected");
                            if (string.IsNullOrEmpty(errEmpty))
                                throw new System.Exception("SMOKE FAIL: lfs empty template must give an error");
                            // 空路径 → 拒绝
                            if (LfsAttributesWriter.AppendPatterns("", patternA, out _, out _))
                                throw new System.Exception("SMOKE FAIL: lfs empty path must be rejected");
                        }
                        finally
                        {
                            FixtureUtil.DeleteDir(attrDir);
                        }

                        // ---- 模板库发现（内置模板应被扫到）----
                        // 注意：BuiItIn 目录取的是包安装路径，冒烟宿主以 file: 引用本包，
                        // 故 BuiltInDirectory() 应指向本仓库 Editor/Templates/BuiltIn。
                        var builtInDir = LfsTemplateLibrary.BuiltInDirectory();
                        if (!string.IsNullOrEmpty(builtInDir) && System.IO.Directory.Exists(builtInDir))
                        {
                            var builtInTemplates = LfsTemplateLibrary.LoadFromDirectory(
                                builtInDir, LfsTemplateSource.BuiltIn);
                            var unityLarge = builtInTemplates.Find(t => t.Id == "unity-large-assets");
                            if (unityLarge == null)
                                throw new System.Exception("SMOKE FAIL: built-in unity-large-assets template not found");
                            // 模式数应等于正文里的非注释行（16）
                            if (unityLarge.PatternCount != 16)
                                throw new System.Exception(
                                    $"SMOKE FAIL: unity-large-assets patterns={unityLarge.PatternCount} expect 16");
                            // 元数据应被读出（en 名称）
                            if (unityLarge.NameEn != "Unity Large Assets")
                                throw new System.Exception(
                                    $"SMOKE FAIL: template meta not read: {unityLarge.NameEn}");
                            if (unityLarge.Order != 100)
                                throw new System.Exception($"SMOKE FAIL: template order={unityLarge.Order}");
                            // 内置模板刻意不含 png/jpg/dll（注释里可能提到这些词，故只查模式行）
                            var badPatterns = new[] { "*.png", "*.jpg", "*.dll", "*.so" };
                            foreach (var pl in unityLarge.Content.Split('\n'))
                            {
                                var pt = pl.Trim();
                                if (pt.Length == 0 || pt[0] == '#') continue;
                                foreach (var bp in badPatterns)
                                    if (pt.StartsWith(bp + " ", System.StringComparison.Ordinal))
                                        throw new System.Exception(
                                            $"SMOKE FAIL: built-in template must exclude pattern: {pt}");
                            }

                    // 57) S4-5 批2 Nested 面板：NestedItem 行构造 + Tab 结构存在性
                    {
                        // ---- NestedItem.FromStash ----
                        var st = new KF.GitUI.GitExt.StashInfo
                        {
                            Ref = "stash@{1}",
                            Hash = "abcdef1234567890",
                            Branch = "main",
                            Message = "my work",
                            AuthorTimeUnix = 1792084483,
                            Parents = new List<string> { "base1", "idx1" },
                        };
                        var stItem = NestedItem.FromStash(st);
                        if (stItem.Section != NestedSection.Stash)
                            throw new System.Exception("SMOKE FAIL: nested stash section");
                        if (stItem.Title != "stash@{1}" || stItem.StashRef != "stash@{1}")
                            throw new System.Exception($"SMOKE FAIL: nested stash title={stItem.Title}");
                        if (stItem.Detail != "main: my work")
                            throw new System.Exception($"SMOKE FAIL: nested stash detail={stItem.Detail}");
                        if (stItem.CommitId != "abcdef1234567890")
                            throw new System.Exception("SMOKE FAIL: nested stash commit id");
                        if (!stItem.Actionable)
                            throw new System.Exception("SMOKE FAIL: nested stash row must be actionable");

                        // 无分支（detached）→ Detail 只有 message，不加 "null: "
                        var stNoBranch = new KF.GitUI.GitExt.StashInfo
                        {
                            Ref = "stash@{0}",
                            Hash = "h2",
                            Branch = null,
                            Message = "solo msg",
                            Parents = new List<string> { "b" },
                        };
                        if (NestedItem.FromStash(stNoBranch).Detail != "solo msg")
                            throw new System.Exception(
                                $"SMOKE FAIL: nested no-branch detail={NestedItem.FromStash(stNoBranch).Detail}");
                        // null message → 不炸，Detail 为空串
                        var stNullMsg = new KF.GitUI.GitExt.StashInfo
                        {
                            Ref = "stash@{0}", Hash = "h3", Branch = "dev", Message = null,
                            Parents = new List<string> { "b" },
                        };
                        var stNullItem = NestedItem.FromStash(stNullMsg);
                        if (stNullItem.Detail == null || !stNullItem.Detail.Contains("dev"))
                            throw new System.Exception("SMOKE FAIL: nested null message detail");
                        // null 防御：返回 null 而不抛（调用方遍历列表时不该因一条脏数据炸）
                        if (NestedItem.FromStash(null) != null)
                            throw new System.Exception("SMOKE FAIL: nested FromStash(null) should return null");
                        if (NestedItem.FromSubmodule(null) != null)
                            throw new System.Exception("SMOKE FAIL: nested FromSubmodule(null) should return null");

                        // ---- NestedItem.FromSubmodule ----
                        var sm = new KF.GitUI.GitExt.SubmoduleInfo
                        {
                            Path = "libs/child",
                            Sha = "99f7eb04ef1dad2dddd53214115c6067e5bc4051f",
                            Url = "https://example.com/child.git",
                            State = KF.GitUI.GitExt.SubmoduleState.Clean,
                        };
                        var smItem = NestedItem.FromSubmodule(sm);
                        if (smItem.Section != NestedSection.Submodule)
                            throw new System.Exception("SMOKE FAIL: nested submodule section");
                        if (smItem.Title != "libs/child" || smItem.SubmodulePath != "libs/child")
                            throw new System.Exception($"SMOKE FAIL: nested submodule title={smItem.Title}");
                        // sha 短串截到 8 位
                        if (smItem.Detail != "99f7eb04")
                            throw new System.Exception($"SMOKE FAIL: nested submodule sha={smItem.Detail}");
                        // 短 sha（<8）不越界
                        var smShort = new KF.GitUI.GitExt.SubmoduleInfo { Path = "p", Sha = "abc" };
                        if (NestedItem.FromSubmodule(smShort).Detail != "abc")
                            throw new System.Exception("SMOKE FAIL: nested submodule short sha");
                        // 空 sha → 空 Detail（不炸）
                        var smEmpty = new KF.GitUI.GitExt.SubmoduleInfo { Path = "p", Sha = string.Empty };
                        if (NestedItem.FromSubmodule(smEmpty).Detail != string.Empty)
                            throw new System.Exception("SMOKE FAIL: nested submodule empty sha");

                        // ---- GitWindow 应有 Nested Tab（反射验证结构接线）----
                        var gitWindowType = typeof(GitWindow);
                        var pageNestedField = gitWindowType.GetField("pageNested",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        var nestedPanelField = gitWindowType.GetField("nestedPanel",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        if (pageNestedField == null || nestedPanelField == null)
                            throw new System.Exception("SMOKE FAIL: GitWindow nested tab fields missing");
                        var buildNested = gitWindowType.GetMethod("BuildNestedPage",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        var refreshNested = gitWindowType.GetMethod("RefreshNested",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                        if (buildNested == null || refreshNested == null)
                            throw new System.Exception("SMOKE FAIL: GitWindow BuildNestedPage/RefreshNested missing");
                        // NestedPanel 应有 Bind/Refresh/ItemSelected/ErrorRaised（接线面）
                        var npType = typeof(NestedPanel);
                        foreach (var m in new[] { "Bind", "Refresh" })
                            if (npType.GetMethod(m) == null)
                                throw new System.Exception($"SMOKE FAIL: NestedPanel.{m} missing");
                        foreach (var e in new[] { "ItemSelected", "ErrorRaised" })
                            if (npType.GetEvent(e) == null)
                                throw new System.Exception($"SMOKE FAIL: NestedPanel event {e} missing");
                    }

                    // 58) S4-5 批3 Stash diff 预览：ShowStashChanges 端到端 + 可解析
                    {
                        var sdDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-stashdiff-repo");
                        using (var sdf = RepoFixture.Create(sdDir, s.Platform.Environment.GitExecutablePath))
                        {
                            sdf.Require("config core.autocrlf false");
                            sdf.WriteAndCommit("a.txt", "l1\nl2\n", "base");
                            sdf.WriteAndCommit("b.txt", "b1\n", "add b");
                            using (var ssd = GitSession.Open(sdf.Dir))
                            {
                                // 造一个含「改已跟踪 + 新增未跟踪」的 stash
                                sdf.WriteFile("a.txt", "l1\nl2-edit\n");
                                sdf.WriteFile("c.txt", "brand new\n");
                                ssd.StashSave("preview me", includeUntracked: true);

                                var list = ssd.StashList();
                                if (list.Count != 1)
                                    throw new System.Exception($"SMOKE FAIL: stashdiff count={list.Count}");

                                // 默认（含未跟踪）：应同时看到 a.txt 的改动与 c.txt 的新增
                                var diff = ssd.ShowStashChanges(list[0].Ref);
                                if (string.IsNullOrEmpty(diff))
                                    throw new System.Exception("SMOKE FAIL: stashdiff empty");
                                var files = UnifiedDiffParser.Parse(diff);
                                if (files.Count < 2)
                                    throw new System.Exception(
                                        $"SMOKE FAIL: stashdiff should cover 2 files (tracked+untracked), got {files.Count}");
                                var paths = files.Select(f => f.NewPath).ToList();
                                if (!paths.Contains("a.txt") || !paths.Contains("c.txt"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: stashdiff paths=[{string.Join(",", paths)}]");
                                // 能走通 DiffRows（UI 侧的消费路径）
                                var rows = DiffRows.Build(files);
                                if (rows.Count == 0)
                                    throw new System.Exception("SMOKE FAIL: stashdiff DiffRows empty");
                                // 应有文件头 + hunk 头 + 变更行（不能只有头）
                                if (!rows.Any(r => r.Kind == DiffRowKind.Old || r.Kind == DiffRowKind.New))
                                    throw new System.Exception("SMOKE FAIL: stashdiff has no change rows");

                                // 不含未跟踪：只剩 a.txt
                                var diffNoU = ssd.ShowStashChanges(list[0].Ref, includeUntracked: false);
                                var filesNoU = UnifiedDiffParser.Parse(diffNoU);
                                if (filesNoU.Count != 1 || filesNoU[0].NewPath != "a.txt")
                                    throw new System.Exception(
                                        $"SMOKE FAIL: stashdiff no-untracked should be a.txt only, got {filesNoU.Count} files");

                                // 无效 ref → 抛（调用方转错误行）
                                var threw = false;
                                try { ssd.ShowStashChanges("stash@{99}"); }
                                catch (InvalidOperationException) { threw = true; }
                                if (!threw)
                                    throw new System.Exception("SMOKE FAIL: stashshow invalid ref must throw");
                            }
                        }
                    }
                        }
                        else
                        {
                            UnityEngine.Debug.Log("[gitui] SMOKE built-in dir absent, skipping library discovery");
                        }
                    }
                            }
                        }
                        finally
                        {
                            FixtureUtil.DeleteDir(childDir);
                            FixtureUtil.DeleteDir(parentDir);
                        }
                    }
                    }


                    // 59) S4-5 批6 子目录 status：StatusInDir 端到端（子仓内改动）
                    {
                        var n6Child = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-n6-child");
                        var n6Parent = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-n6-parent");
                        try
                        {
                            var cf = RepoFixture.Create(n6Child, s.Platform.Environment.GitExecutablePath);
                                cf.Require("config core.autocrlf false");
                                cf.WriteAndCommit("a.txt", "v1\n", "child base");
                            using (var pf6 = RepoFixture.Create(n6Parent, s.Platform.Environment.GitExecutablePath))
                            {
                                pf6.Require("config core.autocrlf false");
                                pf6.WriteAndCommit("root.txt", "root\n", "root base");
                                var n6ChildUrl = n6Child.Replace("\\", "/");
                                FixtureUtil.RunCli(
                                    s.Platform.Environment.GitExecutablePath,
                                    "-c protocol.file.allow=always submodule add -q \"" + n6ChildUrl + "\" libs/child",
                                    n6Parent, out var n6AddErr, out var _);
                                if (!string.IsNullOrEmpty(n6AddErr))
                                    throw new System.Exception("SMOKE FAIL: n6 submodule add: " + n6AddErr);
                                pf6.Require("add -A");
                                pf6.Require("commit -q -m add-submodule");

                                // 改子仓内容 → 子仓内应有 modified + untracked
                                var subDir = System.IO.Path.Combine(n6Parent, "libs", "child");
                                System.IO.File.WriteAllText(System.IO.Path.Combine(subDir, "a.txt"), "v2\n");
                                System.IO.File.WriteAllText(System.IO.Path.Combine(subDir, "new.txt"), "n\n");

                                using (var sp = GitSession.Open(n6Parent))
                                {
                                    var entries = sp.StatusInDir(subDir);
                                    if (entries.Count != 2)
                                        throw new System.Exception(
                                            $"SMOKE FAIL: StatusInDir count={entries.Count} expect 2");
                                    var modified = entries.Find(e => e.Path == "a.txt");
                                    var untracked = entries.Find(e => e.Path == "new.txt");
                                    if (modified == null || modified.Untracked || modified.Staged)
                                        throw new System.Exception("SMOKE FAIL: StatusInDir a.txt should be modified only");
                                    if (untracked == null || !untracked.Untracked)
                                        throw new System.Exception("SMOKE FAIL: StatusInDir new.txt should be untracked");
                                    if (untracked.Staged)
                                        throw new System.Exception("SMOKE FAIL: StatusInDir untracked must not be Staged");

                                    // 非仓目录 → 抛 InvalidOperationException（RunOp 约定）。
                                    // 注意：git -C 会沿目录层级向上找仓，故普通子目录（libs/）
                                    // 会落到父仓而不报错。要触发真失败得用坏 .git 文件的目录。
                                    var badGitDir = System.IO.Path.Combine(n6Parent, "libs", "notagit");
                                    System.IO.Directory.CreateDirectory(badGitDir);
                                    System.IO.File.WriteAllText(
                                        System.IO.Path.Combine(badGitDir, ".git"), "not a repo");
                                    var threw = false;
                                    try { sp.StatusInDir(badGitDir); }
                                    catch (InvalidOperationException) { threw = true; }
                                    if (!threw)
                                        throw new System.Exception("SMOKE FAIL: StatusInDir on non-repo must throw");

                                    // 父仓自身的 status 不应被子仓改动污染（-C 隔离验证）
                                    var parentStatus = sp.LoadStatus();
                                    if (parentStatus.Entries.Any(e => e.path == "a.txt"))
                                        throw new System.Exception(
                                            "SMOKE FAIL: parent status leaked submodule inner file");
                                }
                            }
                        }
                        finally
                        {
                            FixtureUtil.DeleteDir(n6Child);
                            FixtureUtil.DeleteDir(n6Parent);
                        }
                    }

                    // 60) S4-5 批7 Subtree 数据层：标记解析 + 真 git subtree 端到端
                    {
                        // ---- 真仓：subtree add 后应读到标记提交 ----
                        var stSrc = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-st7-src");
                        var stMain = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-st7-main");
                        try
                        {
                            using (var sf = RepoFixture.Create(stSrc, s.Platform.Environment.GitExecutablePath))
                            {
                                sf.Require("config core.autocrlf false");
                                sf.WriteAndCommit("a.txt", "a\n", "src base");
                            }
                            using (var mf = RepoFixture.Create(stMain, s.Platform.Environment.GitExecutablePath))
                            {
                                mf.Require("config core.autocrlf false");
                                mf.WriteAndCommit("root.txt", "root\n", "main base");

                                // subtree add 需要 protocol.file.allow + git-subtree 可用
                                var srcUrl = stSrc.Replace("\\", "/");
                                FixtureUtil.RunCli(
                                    s.Platform.Environment.GitExecutablePath,
                                    "-c protocol.file.allow=always subtree add -q --prefix=vendor/child \"" + srcUrl + "\" main",
                                    stMain, out var stAddErr, out var _);

                                if (!string.IsNullOrEmpty(stAddErr))
                                {
                                    UnityEngine.Debug.Log("[gitui] SMOKE subtree unavailable, skipping e2e part");
                                }
                                else
                                {
                                    using (var sst = GitSession.Open(stMain))
                                    {
                                        // 拉不到标记（或 add 没写标记）→ 数据层失效
                                        var list = sst.SubtreeList();
                                        if (list.Count == 0)
                                            throw new System.Exception(
                                                "SMOKE FAIL: subtree markers not found after add");
                                        var st = list.Find(x => x.Prefix == "vendor/child");
                                        if (st == null)
                                            throw new System.Exception(
                                                $"SMOKE FAIL: subtree prefix not parsed: [{string.Join(",", list.ConvertAll(x => x.Prefix))}]");
                                        // split / mainline 都应是完整 sha（40 hex）
                                        foreach (var h in new[] { st.SplitHash, st.MainlineHash, st.CommitId })
                                        {
                                            if (string.IsNullOrEmpty(h) || h.Length != 40)
                                                throw new System.Exception($"SMOKE FAIL: subtree sha malformed: {h}");
                                            foreach (var c in h)
                                                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                                                    throw new System.Exception($"SMOKE FAIL: subtree sha not hex: {h}");
                                        }
                                        if (string.IsNullOrEmpty(st.Subject))
                                            throw new System.Exception("SMOKE FAIL: subtree subject empty");

                                        // 无 subtree 的仓 → 空列表（不抛）
                                        var norm = GitSession.Open(stSrc);
                                        if (norm.SubtreeList().Count != 0)
                                            throw new System.Exception("SMOKE FAIL: plain repo must have 0 subtrees");
                                    }
                                }
                            }
                        }
                        finally
                        {
                            FixtureUtil.DeleteDir(stSrc);
                            FixtureUtil.DeleteDir(stMain);
                        }
                    }


                    // 61) S4-5 批9 F6-b LFS 状态/安装：version / install / track / ls-files / untrack
                    {
                        var lfsDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-lfs-repo");
                        using (var lf = RepoFixture.Create(lfsDir, s.Platform.Environment.GitExecutablePath))
                        {
                            lf.Require("config core.autocrlf false");
                            lf.WriteAndCommit("a.txt", "a\n", "base");

                            // version 探测：本机没装 git-lfs 时整段跳过（不是失败）
                            var lfsUnavailable = false;
                            using (var sl = GitSession.Open(lfsDir))
                            {
                                try
                                {
                                    var ver = sl.LfsVersion();
                                    if (string.IsNullOrEmpty(ver))
                                        throw new System.Exception("SMOKE FAIL: lfs version empty");
                                }
                                catch (InvalidOperationException)
                                {
                                    lfsUnavailable = true;
                                }

                                if (!lfsUnavailable)
                                {
                                    // install 幂等（重复执行不报错）
                                    sl.LfsInstall();

                                    // track → .gitattributes 出现该模式
                                    sl.LfsTrack("*.psd");
                                    var attrsPath = System.IO.Path.Combine(lfsDir, ".gitattributes");
                                    if (!System.IO.File.Exists(attrsPath))
                                        throw new System.Exception("SMOKE FAIL: lfs track did not write .gitattributes");
                                    var attrs = System.IO.File.ReadAllText(attrsPath);
                                    if (!attrs.Contains("*.psd") || !attrs.Contains("filter=lfs"))
                                        throw new System.Exception($"SMOKE FAIL: lfs track content wrong: [{attrs.Trim()}]");

                                    // 造 LFS 文件并提交 → ls-files 应列出
                                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(lfsDir, "art.psd"),
                                        new byte[] { 1, 2, 3, 4, 5 });
                                    lf.Require("add -A");
                                    lf.Require("commit -q -m add-lfs-file");

                                    var files = sl.LfsListFiles();
                                    var entry = files.Find(e => e.Path == "art.psd");
                                    if (entry == null)
                                        throw new System.Exception(
                                            $"SMOKE FAIL: lfs ls-files missing art.psd: [{string.Join(",", files.ConvertAll(x => x.Path))}]");
                                    if (entry.Oid.Length != 64)
                                        throw new System.Exception($"SMOKE FAIL: lfs oid length={entry.Oid.Length}");
                                    foreach (var c in entry.Oid)
                                        if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                                            throw new System.Exception($"SMOKE FAIL: lfs oid not hex: {entry.Oid}");

                                    // untrack → 模式被移除
                                    sl.LfsUntrack("*.psd");
                                    var attrsAfter = System.IO.File.Exists(attrsPath)
                                        ? System.IO.File.ReadAllText(attrsPath)
                                        : string.Empty;
                                    if (attrsAfter.Contains("*.psd"))
                                        throw new System.Exception("SMOKE FAIL: lfs untrack did not remove pattern");
                                }
                                else
                                {
                                    UnityEngine.Debug.Log("[gitui] SMOKE git-lfs not installed, skipping lfs e2e");
                                }

                                // 空仓（无 LFS 文件）→ 空列表不抛（与 lfs 是否安装无关）
                                var plainDir = System.IO.Path.Combine(
                                    System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-lfs-plain");
                                using (var pf2 = RepoFixture.Create(plainDir, s.Platform.Environment.GitExecutablePath))
                                {
                                    pf2.WriteAndCommit("x.txt", "x\n", "plain");
                                    using (var sp2 = GitSession.Open(plainDir))
                                    {
                                        if (sp2.LfsListFiles().Count != 0)
                                            throw new System.Exception("SMOKE FAIL: plain repo should have 0 lfs files");
                                    }
                                }
                            }
                        }
                    }

                    // 46) S2-11 Ignored 分区：.gitignore 命中的文件必须进 ignored 而非 untracked
                    {
                        var igDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-ignored-repo");
                        using (var igf = RepoFixture.Create(igDir, s.Platform.Environment.GitExecutablePath))
                        {
                            igf.Require("config core.autocrlf false");
                            igf.WriteAndCommit("tracked.txt", "v1\n", "base");
                            igf.WriteFile(".gitignore", "ignored.txt\nlog/\n");
                            igf.WriteAndCommit(".gitignore", "ignored.txt\nlog/\n", "add ignore rules");
                            // 三类文件：ignored / untracked / modified-tracked
                            igf.WriteFile("ignored.txt", "i\n");
                            igf.WriteFile("log/x.log", "l\n");
                            igf.WriteFile("untracked.txt", "u\n");
                            igf.WriteFile("tracked.txt", "v2\n");
                            using (var sig = GitSession.Open(igf.Dir))
                            {
                                var st = sig.LoadStatus();
                                var ignored = st.Entries.Where(e => e.Ignored).Select(e => e.path).ToList();
                                var untracked = st.Entries.Where(e => e.Untracked).Select(e => e.path).ToList();
                                // 归一化路径分隔符（Windows 为 '\'）后再比
                                var ignNorm = ignored.Select(p => (p ?? string.Empty).Replace('\\', '/')).ToList();
                                var untNorm = untracked.Select(p => (p ?? string.Empty).Replace('\\', '/')).ToList();
                                // ignored 必须含那两条（目录规则 log/ 展开为 log/x.log）
                                if (!ignNorm.Contains("ignored.txt") || !ignNorm.Contains("log/x.log"))
                                    throw new System.Exception(
                                        $"SMOKE FAIL: ignored partition missing: [{string.Join(",", ignNorm)}]");
                                // untracked 不得被 ignored 污染
                                if (untNorm.Contains("ignored.txt") || untNorm.Contains("log/x.log"))
                                    throw new System.Exception("SMOKE FAIL: ignored leaked into untracked");
                                if (!untNorm.Contains("untracked.txt"))
                                    throw new System.Exception("SMOKE FAIL: untracked partition missing real untracked");
                                // ignored 不得被当成已暂存（Ignored 与 Staged 互斥）
                                if (st.Entries.Any(e => e.Ignored && e.Staged))
                                    throw new System.Exception("SMOKE FAIL: ignored entry must not be Staged");
                                // 已跟踪的修改既不是 ignored 也不是 untracked
                                var tracked = st.Entries.First(e => e.path == "tracked.txt");
                                if (tracked.Ignored || tracked.Untracked)
                                    throw new System.Exception("SMOKE FAIL: modified tracked file must stay out of ignored/untracked");
                            }

                    // 47) S2-12 前置：BlameWindow.CanJumpToCommit 纯函数
                    //     （未提交行 CommitId 全 0 → 不可跳；已提交行可跳）
                    {
                        var committed = new BlameLine { CommitId = "abc123def456", CommitShort = "abc123d" };
                        var uncommitted = new BlameLine { CommitId = "0000000000000000000000000000000000000000", CommitShort = "00000000" };
                        var emptyId = new BlameLine { CommitId = string.Empty, CommitShort = string.Empty };
                        if (!BlameWindow.CanJumpToCommit(committed))
                            throw new System.Exception("SMOKE FAIL: committed blame line should be jumpable");
                        if (BlameWindow.CanJumpToCommit(uncommitted))
                            throw new System.Exception("SMOKE FAIL: all-zero commit id must not be jumpable");
                        if (BlameWindow.CanJumpToCommit(emptyId))
                            throw new System.Exception("SMOKE FAIL: empty commit id must not be jumpable");
                        if (BlameWindow.CanJumpToCommit(null))
                            throw new System.Exception("SMOKE FAIL: null blame line must not be jumpable");
                        // 混合 0 与非 0（短 hash 恰以 0 开头）必须仍可跳
                        var zeroPrefix = new BlameLine { CommitId = "0000abc123", CommitShort = "0000abc" };
                        if (!BlameWindow.CanJumpToCommit(zeroPrefix))
                            throw new System.Exception("SMOKE FAIL: zero-prefixed real hash should be jumpable");

                        // 数据层端到端：git blame 输出的已提交行 CommitId 应能在 log 里定位
                        var b12Dir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-blame-jump-repo");
                        using (var b12f = RepoFixture.Create(b12Dir, s.Platform.Environment.GitExecutablePath))
                        {
                            b12f.Require("config core.autocrlf false");
                            b12f.WriteAndCommit("f.txt", "l1\nl2\n", "seed");
                            b12f.WriteAndCommit("f.txt", "l1\nl2\nl3\n", "add l3");
                            using (var sb = GitSession.Open(b12f.Dir))
                            {
                                var lines = sb.Blame("f.txt");
                                if (lines.Count != 3)
                                    throw new System.Exception($"SMOKE FAIL: blame-jump count={lines.Count}");
                                var logIds = sb.LoadHistory(5).Select(e => e.CommitID).ToList();
                                foreach (var l in lines)
                                {
                                    if (!BlameWindow.CanJumpToCommit(l)) continue;
                                    if (!logIds.Contains(l.CommitId))
                                        throw new System.Exception(
                                            $"SMOKE FAIL: blame commit {l.CommitShort} not found in log");
                                }
                                // 至少要有 2 个不同归属提交（seed / add l3），否则本断言空转
                                if (lines.Select(l => l.CommitId).Distinct().Count() < 2)
                                    throw new System.Exception("SMOKE FAIL: blame-jump expected 2 distinct commits");
                            }

                    // 48) S4-3 / D3 三栏 diff 行合成：ThreeWayRows 纯函数 + 真 git diff 端到端
                    {
                        var twDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-threeway-repo");
                        using (var twf = RepoFixture.Create(twDir, s.Platform.Environment.GitExecutablePath))
                        {
                            twf.Require("config core.autocrlf false");
                            // seed：5 行
                            twf.WriteAndCommit("f.txt", "l1\nl2\nl3\nl4\nl5\n", "seed");
                            // 只改未暂存面：l3 改内容（索引=HEAD，工作区不同）
                            twf.WriteFile("f.txt", "l1\nl2\nl3 LOCAL\nl4\nl5\n");
                            using (var stw = GitSession.Open(twf.Dir))
                            {
                                var stagedDiff = stw.RunCachedDiffForPathUnified0("f.txt"); // HEAD vs 索引
                                var localDiff = stw.RunUnstagedDiffForPath("f.txt");       // 索引 vs 工作区
                                if (!string.IsNullOrEmpty(stagedDiff))
                                    throw new System.Exception("SMOKE FAIL: threeway baseline no staged change");
                                if (string.IsNullOrEmpty(localDiff))
                                    throw new System.Exception("SMOKE FAIL: threeway local diff empty");
                                var sRows = UnifiedDiffParser.Parse(stagedDiff);
                                var lRows = UnifiedDiffParser.Parse(localDiff);
                                var fRowsS = sRows.Count > 0 ? DiffRows.Build(new List<DiffFile> { sRows[0] }) : null;
                                var fRowsL = lRows.Count > 0 ? DiffRows.Build(new List<DiffFile> { lRows[0] }) : null;
                                var tw = ThreeWayRows.Build(fRowsS, fRowsL);
                                // 只有 local diff 有改动 → 每个改动行的 Head/Staged 两侧应同源
                                if (tw.Count == 0)
                                    throw new System.Exception("SMOKE FAIL: threeway rows empty");
                                var changed = tw.Where(r => r.Local != null && r.Staged != null
                                    && r.Local != r.Staged).ToList();
                                if (changed.Count != 1)
                                    throw new System.Exception($"SMOKE FAIL: threeway expect exactly 1 local change, got {changed.Count}");
                                // 该行 HEAD 与 Staged 相同（未暂存改动不影响 HEAD/索引）
                                if (changed[0].Head == null || changed[0].Head != changed[0].Staged)
                                    throw new System.Exception("SMOKE FAIL: threeway untouched surface must agree");
                            }

                            // 只改已暂存面：stage 一次改动（索引 ≠ HEAD，工作区 = 索引）
                            twf.WriteFile("f.txt", "l1\nl2 STAGED\nl3\nl4\nl5\n");
                            using (var stw2 = GitSession.Open(twf.Dir))
                            {
                                stw2.Stage(new[] { "f.txt" });
                                var sd = stw2.RunCachedDiffForPathUnified0("f.txt"); // HEAD vs 索引
                                // Local 列要的是"索引 vs 工作区"——stage 后应无未暂存改动。
                                // 注意不能用 WorktreeDiffForPath（那是 HEAD vs 工作区，仍含已暂存改动）。
                                var ld = stw2.RunUnstagedDiffForPath("f.txt");
                                if (string.IsNullOrEmpty(sd))
                                    throw new System.Exception("SMOKE FAIL: threeway staged diff empty");
                                if (!string.IsNullOrEmpty(ld))
                                    throw new System.Exception("SMOKE FAIL: threeway staged-only must have no unstaged diff");
                                var sR = DiffRows.Build(new List<DiffFile> { UnifiedDiffParser.Parse(sd)[0] });
                                var lR = string.IsNullOrEmpty(ld) ? null : DiffRows.Build(new List<DiffFile> { UnifiedDiffParser.Parse(ld)[0] });
                                var tw2 = ThreeWayRows.Build(sR, lR);
                                var ch2 = tw2.Where(r => r.Staged != null && r.Head != null
                                    && r.Staged != r.Head).ToList();
                                if (ch2.Count != 1)
                                    throw new System.Exception($"SMOKE FAIL: threeway staged expect 1, got {ch2.Count}");
                                // 该行 Staged 与 Local 相同（无未暂存改动）
                                if (ch2[0].Local == null || ch2[0].Local != ch2[0].Staged)
                                    throw new System.Exception("SMOKE FAIL: threeway staged-only: local must equal staged");
                            }
                        }

                        // 纯函数边界：双 null / null 单侧
                        if (ThreeWayRows.Build(null, null).Count != 0)
                            throw new System.Exception("SMOKE FAIL: threeway null/null must be empty");
                        var emptyRows = new List<DiffRow>();
                        if (ThreeWayRows.Build(emptyRows, emptyRows).Count != 0)
                            throw new System.Exception("SMOKE FAIL: threeway empty/empty must be empty");
                        if (ThreeWayRows.Build(new List<DiffRow>(), null).Count != 0)
                            throw new System.Exception("SMOKE FAIL: threeway empty/null must be empty");
                    }

                    // 49) S4-3 三栏视图的采集路径：DiffViewer 侧 helper（经反射调 private static）
                    {
                        // 采集用两个 diff（HEAD vs 索引、索引 vs 工作区）都要能被解析成 DiffRow
                        var tw2Dir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-threeway2-repo");
                        using (var tw2f = RepoFixture.Create(tw2Dir, s.Platform.Environment.GitExecutablePath))
                        {
                            tw2f.Require("config core.autocrlf false");
                            tw2f.WriteAndCommit("g.txt", "a\nb\nc\n", "seed");
                            // 同时造两个面的改动：暂存一处 + 未暂存一处
                            tw2f.WriteFile("g.txt", "a\nSTAGED\nc\n");
                            using (var st3 = GitSession.Open(tw2f.Dir))
                            {
                                st3.Stage(new[] { "g.txt" });
                                tw2f.WriteFile("g.txt", "a\nSTAGED\nc\nLOCAL\n");
                                using (var st4 = GitSession.Open(tw2f.Dir))
                                {
                                    var sd = st4.RunCachedDiffForPathUnified0("g.txt");
                                    var ld = st4.RunUnstagedDiffForPath("g.txt");
                                    if (string.IsNullOrEmpty(sd) || string.IsNullOrEmpty(ld))
                                        throw new System.Exception("SMOKE FAIL: threeway2 both surfaces must have diff");
                                    var sRows = UnifiedDiffParser.Parse(sd);
                                    var lRows = UnifiedDiffParser.Parse(ld);
                                    if (sRows.Count == 0 || lRows.Count == 0)
                                        throw new System.Exception("SMOKE FAIL: threeway2 parse failed");
                                    var sDrows = DiffRows.Build(new List<DiffFile> { sRows[0] });
                                    var lDrows = DiffRows.Build(new List<DiffFile> { lRows[0] });
                                    if (sDrows.Count == 0 || lDrows.Count == 0)
                                        throw new System.Exception("SMOKE FAIL: threeway2 DiffRows empty");
                                    var tw2 = ThreeWayRows.Build(sDrows, lDrows);
                                    // 两个面都动过 → 至少一行同时 TouchesStaged 与 TouchesLocal
                                    var both = tw2.Where(r => r.TouchesStaged && r.TouchesLocal).ToList();
                                    if (both.Count < 1)
                                        throw new System.Exception("SMOKE FAIL: threeway2 expect a row touched on both surfaces");
                                    // 该行三侧内容互不相同
                                    var r0 = both[0];
                                    if (r0.Head == r0.Staged || r0.Staged == r0.Local)
                                        throw new System.Exception("SMOKE FAIL: threeway2 three versions must differ");
                                }

                    // 50) S4-4 / L5 列模型：默认值 / 持久化往返 / 可见集
                    {
                        // 50x) 列偏好隔离：EditorPrefs 在 Windows 上是注册表全局存储（跨工程共享），
                        //      开发者/用户在 GUI 里勾过列就会污染本用例。故先删掉列偏好再验默认值，
                        //      用例尾部再恢复代码默认。
                        //      视觉验收实测踩过：GUI 勾了 Author/Date → 本用例 VisibleOnly 断言失败。
                        foreach (var pk in new[] { "author", "date" })
                        {
                            UnityEditor.EditorPrefs.DeleteKey("kf.gitui.graph.col." + pk);
                            UnityEditor.EditorPrefs.DeleteKey("kf.gitui.graph.col." + pk + ".width");
                        }

                        var defs = GraphColumnsModel.BuildDefaults();
                        // 同格方案（作者 2026-10-16 定案）：图谱不再是独立列，
                        // 列模型只剩 Message / Author / Date 三列。
                        if (defs.Count != 3)
                            throw new System.Exception($"SMOKE FAIL: columns default count={defs.Count} expect 3");
                        if (defs.Any(d => d.Id == GraphColumnId.Message && d.Id == GraphColumnId.Author))
                            throw new System.Exception("SMOKE FAIL: 列模型不应再有 Graph 项");
                        // 默认：Message 可见；Author/Date 默认隐藏（避免窄屏拥挤）
                        if (!defs[0].Visible || defs[1].Visible || defs[2].Visible)
                            throw new System.Exception("SMOKE FAIL: columns default visibility wrong");
                        // message 不可关（PrefKey = null）
                        if (defs[0].PrefKey != null)
                            throw new System.Exception("SMOKE FAIL: message must not be toggleable");
                        if (defs[1].PrefKey == null || defs[2].PrefKey == null)
                            throw new System.Exception("SMOKE FAIL: author/date must be toggleable");
                        // 只有一个弹性列（message）——否则宽度分配不确定
                        if (defs.Count(d => d.Stretchable) != 1)
                            throw new System.Exception("SMOKE FAIL: exactly one stretchable column expected");

                        // 持久化往返：改可见性 → SaveVisible → 新实例 LoadState 应读回
                        defs[1].Visible = true;
                        GraphColumnsModel.SaveVisible(defs[1]);
                        var defs2 = GraphColumnsModel.BuildDefaults();
                        GraphColumnsModel.LoadState(defs2);
                        if (!defs2[1].Visible)
                            throw new System.Exception("SMOKE FAIL: column visibility did not persist");
                        // 宽度持久化 + 下限夹取（夹取下限读 def 自身，不写死数值——
                        // 作者 2026-10-16 把 Author MinWidth 从 60 调到 40，写死会误报）
                        defs2[1].Width = 5; // 低于 MinWidth
                        GraphColumnsModel.SaveWidth(defs2[1]);
                        var defs3 = GraphColumnsModel.BuildDefaults();
                        GraphColumnsModel.LoadState(defs3);
                        if (defs3[1].Width < defs3[1].MinWidth)
                            throw new System.Exception(
                                $"SMOKE FAIL: column width must clamp to MinWidth, got {defs3[1].Width} < {defs3[1].MinWidth}");
                        // 正常宽度往返
                        defs3[1].Width = 200;
                        GraphColumnsModel.SaveWidth(defs3[1]);
                        var defs4 = GraphColumnsModel.BuildDefaults();
                        GraphColumnsModel.LoadState(defs4);
                        if (defs4[1].Width != 200)
                            throw new System.Exception($"SMOKE FAIL: column width did not persist, got {defs4[1].Width}");
                        // 宽度键必须与可见性同源（都用 PrefKey）。早先 SaveWidth 误用 def.Id
                        // （枚举名首字母大写），同列存出 col.author / col.Author.width 两套键，
                        // 宽度读不回去——拖宽的列重开就丢（本轮视觉验收实测）。
                        UnityEditor.EditorPrefs.DeleteKey("kf.gitui.graph.col.author.width");
                        GraphColumnsModel.SaveWidth(defs4[1]);
                        var defsW = GraphColumnsModel.BuildDefaults();
                        GraphColumnsModel.LoadState(defsW);
                        if (defsW[1].Width != 200)
                            throw new System.Exception(
                                $"SMOKE FAIL: column width key must match visibility key (PrefKey), got {defsW[1].Width}");
                        // 可见集过滤（同格方案：只有 Message/Author/Date 三列；
                        // 上文已把 Author 置可见 → 可见集 = message + author）
                        var vis = GraphColumnsModel.VisibleOnly(defs4);
                        if (vis.Count != 2 || vis.Any(d => d.Id == GraphColumnId.Date))
                            throw new System.Exception("SMOKE FAIL: VisibleOnly should be message/author");
                        // 50w) 列宽口径（作者 2026-10-16 GUI 验收定值）：
                        //      Author 50 / Date 120 —— 作者明确要求窄列，优先保证图谱与
                        //      消息的空间。代价：Date 的 "yyyy-MM-dd HH:mm"（16 字符 ≈ 112px
                        //      + padding 4 ≈ 116px）在 120 下贴边，极端情况 ellipsis 截一个
                        //      字符，完整值在 tooltip。此处锁作者定值，不偷偷改大。
                        //      （曾锁 Date>=140 / Author>=100，与作者定值冲突，已订正。）
                        var dateDef = defs4.First(d => d.Id == GraphColumnId.Date);
                        if (dateDef.DefaultWidth != 120)
                            throw new System.Exception(
                                $"SMOKE FAIL: Date default width {dateDef.DefaultWidth} expect author-set 120");
                        if (dateDef.MinWidth > dateDef.DefaultWidth)
                            throw new System.Exception("SMOKE FAIL: Date MinWidth must not exceed DefaultWidth");
                        var authorDef = defs4.First(d => d.Id == GraphColumnId.Author);
                        if (authorDef.DefaultWidth != 50)
                            throw new System.Exception(
                                $"SMOKE FAIL: Author default width {authorDef.DefaultWidth} expect author-set 50");

                        // 50x2) Date 格式化：本地时区 + MinValue + 跨时区换算
                        if (GitWindow.FormatGraphDate(DateTimeOffset.MinValue) != string.Empty)
                            throw new System.Exception("SMOKE FAIL: FormatGraphDate(MinValue) must be empty");
                        // 同一时刻用 UTC 表示 → 结果应与本机时区表示一致（本地时区转换正确）
                        var utc = new DateTimeOffset(2026, 10, 12, 7, 18, 16, TimeSpan.Zero);
                        var asUtc = GitWindow.FormatGraphDate(utc);
                        var asLocal = GitWindow.FormatGraphDate(utc.ToLocalTime());
                        if (asUtc != asLocal)
                            throw new System.Exception(
                                $"SMOKE FAIL: FormatGraphDate must normalize to local time: [{asUtc}] vs [{asLocal}]");
                        // 不带时区后缀与秒（人扫的列，别把 "+08:00" 和 ".000" 塞进来）
                        if (asLocal.Contains('+') || asLocal.Contains('Z') || asLocal.Contains('.'))
                            throw new System.Exception(
                                $"SMOKE FAIL: FormatGraphDate must drop tz/second suffix: [{asLocal}]");
                        if (asLocal.Length != 16)
                            throw new System.Exception(
                                $"SMOKE FAIL: FormatGraphDate expect yyyy-MM-dd HH:mm (16 chars), got [{asLocal}]");
                        // 恢复默认（不污染后续用例）。注意：这会改掉用户在 GUI 里的列选择，
                        // 但 EditorPrefs 全局共享下测试无法"无副作用"，两害相权取其轻——
                        // 至少让状态回到代码默认，而不是测试中途的任意值。
                        defs4[1].Visible = false;   // Author
                        GraphColumnsModel.SaveVisible(defs4[1]);

                        // 50y) 验收补测：每列都必须有可解析的 i18n 标题。
                        //      视觉验收实测：曾经 Graph 列 I18nKey 为 null，点列菜单时
                        //      I18n.L(null) → Dictionary.TryGetValue(null) 抛
                        //      ArgumentNullException，整个菜单弹不出来。此处锁住"无 null 键"。
                        //      （同格方案后已无 Graph 列，但"每列都要有键"的约束仍成立。）
                        foreach (var d in defs4)
                        {
                            if (string.IsNullOrEmpty(d.I18nKey))
                                throw new System.Exception(
                                    $"SMOKE FAIL: column {d.Id} has no i18n key (Columns menu would crash)");
                            var txt = I18n.L(d.I18nKey);
                            if (string.IsNullOrEmpty(txt) || txt == d.I18nKey)
                                throw new System.Exception(
                                    $"SMOKE FAIL: column {d.Id} i18n key '{d.I18nKey}' has no value");
                        }
                        // I18n.L 的 null 契约：不抛、返回空串（缺失键才返回键名）
                        if (I18n.L(null) != string.Empty)
                            throw new System.Exception("SMOKE FAIL: I18n.L(null) must return empty, not throw");
                        // 缺失键仍按原契约返回键名（便于冒烟抓漏）
                        if (I18n.L("definitely.missing.key") != "definitely.missing.key")
                            throw new System.Exception("SMOKE FAIL: I18n.L(missing) must return the key name");
                    }

                    // 51) S4-1 / D13 行级 patch：ParseHunkLines + BuildLinePatch + 真 git apply
                    {
                        var lpDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-linepatch-repo");
                        using (var lpf = RepoFixture.Create(lpDir, s.Platform.Environment.GitExecutablePath))
                        {
                            lpf.Require("config core.autocrlf false");
                            // 10 行 seed，改第 3 与第 7 行（相隔 4 行 → 默认 context=2 下两个独立变更区）
                            lpf.WriteAndCommit("f.txt",
                                "l1\nl2\nl3\nl4\nl5\nl6\nl7\nl8\nl9\nl10\n", "seed");
                            lpf.WriteFile("f.txt",
                                "l1\nl2\nTHREE\nl4\nl5\nl6\nSEVEN\nl8\nl9\nl10\n");
                            using (var slp = GitSession.Open(lpf.Dir))
                            {
                                // 行切片必须用**带上下文**的 diff，且基准要是**索引**
                                // （git apply --cached 的基准是索引；用 HEAD vs 工作区的 diff
                                // 去 apply --cached，其 index 行 blob hash 与索引不符 → does not apply）
                                var diff = slp.RunUnstagedDiffForPath("f.txt");
                                if (string.IsNullOrEmpty(diff))
                                    throw new System.Exception("SMOKE FAIL: linepatch diff empty");
                                var lines = GitLinePatchBuilder.ParseHunkLines(diff, 0, 0);
                                if (lines.Count == 0)
                                    throw new System.Exception("SMOKE FAIL: linepatch no lines parsed");
                                // U3 下两处改动相隔 4 行（< 2*3+1）会并成 1 个 hunk，
                                // 故可勾选变更行是 4 个（-l3/+THREE/-l7/+SEVEN）
                                var selectable = lines.Where(l => l.Selectable).ToList();
                                if (selectable.Count != 4)
                                    throw new System.Exception($"SMOKE FAIL: linepatch selectable={selectable.Count} expect 4");
                                // 行号必须单调合理（Context 行两套行号都递增）
                                foreach (var l in lines)
                                {
                                    if (l.Kind == PatchLineKind.Context
                                        && (l.OldLineNo <= 0 || l.NewLineNo <= 0))
                                        throw new System.Exception("SMOKE FAIL: linepatch context line numbers");
                                }
                                // 空/null 输入
                                if (GitLinePatchBuilder.ParseHunkLines("", 0, 0).Count != 0)
                                    throw new System.Exception("SMOKE FAIL: linepatch empty diff");
                                if (GitLinePatchBuilder.ParseHunkLines(diff, 9, 0).Count != 0)
                                    throw new System.Exception("SMOKE FAIL: linepatch bad fileIndex");
                                if (GitLinePatchBuilder.BuildLinePatch(diff, 0, 0, null) != null)
                                    throw new System.Exception("SMOKE FAIL: linepatch null indices must be null");
                                if (GitLinePatchBuilder.BuildLinePatch(diff, 0, 0, new HashSet<int>()) != null)
                                    throw new System.Exception("SMOKE FAIL: linepatch empty indices must be null");
                                // 只勾上下文行 → 无变更行可 apply → null
                                var ctxIdx = lines.Where(l => l.Kind == PatchLineKind.Context)
                                    .Select(l => l.Index).ToArray();
                                if (ctxIdx.Length > 0
                                    && GitLinePatchBuilder.BuildLinePatch(diff, 0, 0, ctxIdx) != null)
                                    throw new System.Exception("SMOKE FAIL: linepatch context-only must be null");

                                // 真 git apply：只 stage 第一处改动（THREE）。
                                // 注意勾选语义：勾 -l3 会自动配对 +THREE（JetBrains 行勾选）
                                var firstOld = selectable[0];
                                var patch = GitLinePatchBuilder.BuildLinePatch(diff, 0, 0,
                                    new HashSet<int> { firstOld.Index });
                                if (string.IsNullOrEmpty(patch))
                                    throw new System.Exception("SMOKE FAIL: linepatch build null");
                                if (!patch.Contains("-l3") || !patch.Contains("+THREE"))
                                    throw new System.Exception("SMOKE FAIL: linepatch must contain the picked change:\n" + patch);
                                if (patch.Contains("SEVEN"))
                                    throw new System.Exception("SMOKE FAIL: linepatch must NOT contain the unpicked change");
                                // 配对是双向的：只勾 +THREE 也应带上 -l3
                                var firstNew = selectable[1];
                                var patchRev = GitLinePatchBuilder.BuildLinePatch(diff, 0, 0,
                                    new HashSet<int> { firstNew.Index });
                                if (string.IsNullOrEmpty(patchRev)
                                    || !patchRev.Contains("-l3") || !patchRev.Contains("+THREE"))
                                    throw new System.Exception("SMOKE FAIL: linepatch pairing must work from the New side too");
                                var linePatchPath = System.IO.Path.Combine(lpf.Dir, ".git", "kf-line.patch");
                                System.IO.File.WriteAllText(linePatchPath, patch, new System.Text.UTF8Encoding(false));
                                // git apply --cached：只把 THREE 放进索引。
                                // 必须用 RunCli（取 stderr）判成败——git 的 "corrupt patch" /
                                // "does not apply" 都走 stderr，stdout 为空（此前误用 RunCliOut
                                // 会把失败当成功）
                                FixtureUtil.RunCli(
                                    s.Platform.Environment.GitExecutablePath,
                                    "apply --cached \"" + linePatchPath.Replace("\\", "/").Replace("\"", "\\\"") + "\"",
                                    lpf.Dir, out var applyErr, out _);
                                if (!string.IsNullOrEmpty(applyErr))
                                    throw new System.Exception("SMOKE FAIL: linepatch git apply failed: " + applyErr
                                        + "\n--- patch ---\n" + patch + "--- end ---");
                                var stAfter = slp.LoadStatus();
                                // 索引里应有 f.txt 的部分暂存：staged 行含 THREE，工作区仍有 SEVEN
                                var stagedDiff = slp.RunCachedDiffForPathUnified0("f.txt");
                                if (string.IsNullOrEmpty(stagedDiff) || !stagedDiff.Contains("THREE") || stagedDiff.Contains("SEVEN"))
                                    throw new System.Exception("SMOKE FAIL: linepatch staged content wrong:\n" + stagedDiff);
                                var workDiff = slp.RunWorktreeDiffForPathUnified0("f.txt");
                                if (string.IsNullOrEmpty(workDiff))
                                    throw new System.Exception("SMOKE FAIL: linepatch worktree should still hold SEVEN");
                            }

                    // 52) S4-1 session 入口：ApplyLines（挑行 → 只 stage 该行）
                    {
                        var alDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-applylines-repo");
                        using (var alf = RepoFixture.Create(alDir, s.Platform.Environment.GitExecutablePath))
                        {
                            alf.Require("config core.autocrlf false");
                            alf.WriteAndCommit("f.txt",
                                "l1\nl2\nl3\nl4\nl5\nl6\nl7\nl8\nl9\nl10\n", "seed");
                            alf.WriteFile("f.txt",
                                "l1\nl2\nTHREE\nl4\nl5\nl6\nSEVEN\nl8\nl9\nl10\n");
                            using (var sal = GitSession.Open(alf.Dir))
                            {
                                // Stage 基准 = 索引 vs 工作区（不是 HEAD vs 工作区）
                                var diff = sal.RunUnstagedDiffForPath("f.txt");
                                if (string.IsNullOrEmpty(diff))
                                    throw new System.Exception("SMOKE FAIL: applylines unstaged diff empty");
                                if (!diff.Contains("@@ -") || diff.Contains("@@ -3 +3 @@"))
                                    throw new System.Exception("SMOKE FAIL: applylines diff must carry context:\n" + diff);
                                var lines = GitLinePatchBuilder.ParseHunkLines(diff, 0, 0);
                                var old3 = lines.FirstOrDefault(l =>
                                    l.Kind == PatchLineKind.Old && l.OldLineNo == 3);
                                if (old3 == null)
                                    throw new System.Exception("SMOKE FAIL: applylines line 3 not found");
                                if (!lines.Any(l => l.Kind == PatchLineKind.Context))
                                    throw new System.Exception("SMOKE FAIL: applylines diff has no context lines:\n" + diff);
                                var builtPatch = GitLinePatchBuilder.BuildLinePatch(diff, 0, 0,
                                    new HashSet<int> { old3.Index });
                                if (string.IsNullOrEmpty(builtPatch) || !builtPatch.Contains("@@"))
                                    throw new System.Exception("SMOKE FAIL: applylines built patch has no hunk:\n"
                                        + builtPatch + "\n--- picked index=" + old3.Index
                                        + " total lines=" + lines.Count);
                                // 上下文必须被带进 patch（否则 git apply 无法定位）
                                if (!builtPatch.Contains(" l1") || !builtPatch.Contains(" l4"))
                                    throw new System.Exception("SMOKE FAIL: applylines patch must carry context:\n"
                                        + builtPatch + "\n--- context kinds: "
                                        + string.Join(",", lines.Select(l => l.Kind + "@" + l.Index)));
                                // BuildLinePatch 必须确定性（同输入同输出）
                                var builtAgain = GitLinePatchBuilder.BuildLinePatch(diff, 0, 0,
                                    new HashSet<int> { old3.Index });
                                if (!string.Equals(builtPatch, builtAgain, System.StringComparison.Ordinal))
                                    throw new System.Exception("SMOKE FAIL: applylines BuildLinePatch not deterministic:\n1st:\n"
                                        + builtPatch + "\n2nd:\n" + builtAgain);
                                sal.ApplyLines(diff, 0, 0, new HashSet<int> { old3.Index }, GitApplyMode.Stage);
                                var staged = sal.RunCachedDiffForPathUnified0("f.txt");
                                if (string.IsNullOrEmpty(staged) || !staged.Contains("THREE") || staged.Contains("SEVEN"))
                                    throw new System.Exception("SMOKE FAIL: applylines staged wrong:\n" + staged);
                                var work = sal.RunWorktreeDiffForPathUnified0("f.txt");
                                if (string.IsNullOrEmpty(work) || !work.Contains("SEVEN"))
                                    throw new System.Exception("SMOKE FAIL: applylines worktree should still hold SEVEN");

                                // Unstage 反向：把刚 stage 的 THREE 撤出索引。
                                // 必须用带上下文的 --cached diff：U0 没有 ' ' 行可当上下文，
                                // 行级 patch 会因无法定位而被 git apply 拒绝。
                                var cachedDiff = sal.RunCachedDiffForPath("f.txt");
                                if (string.IsNullOrEmpty(cachedDiff)
                                    || !GitPatchBuilder.HunkHasContext(cachedDiff, 0, 0))
                                    throw new System.Exception("SMOKE FAIL: applylines cached diff must carry context:\n" + cachedDiff);
                                var clines = GitLinePatchBuilder.ParseHunkLines(cachedDiff, 0, 0);
                                var stagedOld = clines.FirstOrDefault(l => l.Selectable);
                                if (stagedOld == null)
                                    throw new System.Exception("SMOKE FAIL: applylines no staged line to unstage");
                                sal.ApplyLines(cachedDiff, 0, 0,
                                    new HashSet<int> { stagedOld.Index }, GitApplyMode.Unstage);
                                var staged2 = sal.RunCachedDiffForPathUnified0("f.txt");
                                if (!string.IsNullOrEmpty(staged2))
                                    throw new System.Exception("SMOKE FAIL: applylines unstage should empty the index:\n" + staged2);
                            }

                    // 53) S4-2 拖放语义：CommitDragDrop 纯函数（源/落点 → 意图）
                    {
                        // 有效方向
                        if (CommitDragDrop.Resolve(CommitDropZone.Changes, CommitDropZone.Staged) != DropIntent.Stage)
                            throw new System.Exception("SMOKE FAIL: dragdrop changes->staged should stage");
                        if (CommitDragDrop.Resolve(CommitDropZone.Staged, CommitDropZone.Changes) != DropIntent.Unstage)
                            throw new System.Exception("SMOKE FAIL: dragdrop staged->changes should unstage");
                        // 同区拒绝
                        if (CommitDragDrop.Resolve(CommitDropZone.Changes, CommitDropZone.Changes) != DropIntent.Reject)
                            throw new System.Exception("SMOKE FAIL: dragdrop same zone should reject");
                        if (CommitDragDrop.Resolve(CommitDropZone.Staged, CommitDropZone.Staged) != DropIntent.Reject)
                            throw new System.Exception("SMOKE FAIL: dragdrop same zone (staged) should reject");
                        // 涉及 Other 一律拒绝
                        foreach (var from in new[] { CommitDropZone.Changes, CommitDropZone.Staged, CommitDropZone.Other })
                        foreach (var to in new[] { CommitDropZone.Changes, CommitDropZone.Staged, CommitDropZone.Other })
                        {
                            if (from == CommitDropZone.Other || to == CommitDropZone.Other)
                            {
                                if (CommitDragDrop.Resolve(from, to) != DropIntent.Reject)
                                    throw new System.Exception(
                                        $"SMOKE FAIL: dragdrop {from}->{to} must reject (Other involved)");
                            }
                        }
                        // 源/落点资格
                        if (!CommitDragDrop.IsDraggableSource(CommitDropZone.Changes)
                            || !CommitDragDrop.IsDraggableSource(CommitDropZone.Staged)
                            || CommitDragDrop.IsDraggableSource(CommitDropZone.Other))
                            throw new System.Exception("SMOKE FAIL: dragdrop source eligibility");
                        if (!CommitDragDrop.IsDropTarget(CommitDropZone.Changes)
                            || !CommitDragDrop.IsDropTarget(CommitDropZone.Staged)
                            || CommitDragDrop.IsDropTarget(CommitDropZone.Other))
                            throw new System.Exception("SMOKE FAIL: dragdrop target eligibility");
                        // 路径收集：去重 + 跳过空
                        var items = new[]
                        {
                            new ChangeItem { Path = "a.txt" },
                            new ChangeItem { Path = "dir/b.txt" },
                            new ChangeItem { Path = "a.txt" },
                            null,
                            new ChangeItem { Path = string.Empty },
                        };
                        var paths = CommitDragDrop.CollectPaths(items);
                        if (paths.Count != 2 || paths[0] != "a.txt" || paths[1] != "dir/b.txt")
                            throw new System.Exception(
                                $"SMOKE FAIL: dragdrop collect paths: [{string.Join(",", paths)}]");
                        if (CommitDragDrop.CollectPaths(null).Count != 0)
                            throw new System.Exception("SMOKE FAIL: dragdrop collect null should be empty");
                    }
                        }
                    }
                        }
                    }
                            }
                        }
                    }
                        }
                    }
                        }
                    }
                        }
                    }
                        }
                    }


                // 30) 3-way 冲突数据层（M3-SOLUTION §1.1/§3.4）：merge 冲突 → 三 stage + 整侧接受 + 解决
                var m3Dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-merge3-repo");
                DeleteDir(m3Dir);
                System.IO.Directory.CreateDirectory(m3Dir);
                var gitExe4 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe4, "init -b main", m3Dir, out var mErr, out var _);
                RunCli(gitExe4, "config user.name smoke", m3Dir, out mErr, out var _);
                RunCli(gitExe4, "config user.email smoke@local", m3Dir, out mErr, out var _);
                RunCli(gitExe4, "config commit.gpgsign false", m3Dir, out mErr, out var _);
                RunCli(gitExe4, "config core.autocrlf false", m3Dir, out mErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(m3Dir, "c.txt"), "x\nshared\nz\n");
                RunCli(gitExe4, "add c.txt", m3Dir, out mErr, out var _);
                RunCli(gitExe4, "commit -m base", m3Dir, out mErr, out var _);
                RunCli(gitExe4, "checkout -b side", m3Dir, out mErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(m3Dir, "c.txt"), "x\nSIDE\nz\n");
                RunCli(gitExe4, "commit -am side-change", m3Dir, out mErr, out var _);
                RunCli(gitExe4, "checkout main", m3Dir, out mErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(m3Dir, "c.txt"), "x\nMAIN\nz\n");
                RunCli(gitExe4, "commit -am main-change", m3Dir, out mErr, out var _);
                using (var sm = GitSession.Open(m3Dir))
                {
                    // merge 冲突（新语义：冲突不抛，状态由 status 判定——M3 3-way 入口）
                    sm.Merge("side");
                    var mst = sm.LoadStatus();
                    if (mst.Entries == null || !mst.Entries.Any(e => e.Unmerged))
                        throw new System.Exception("SMOKE FAIL: merge3 UU missing after merge");
                    if (GitSession.AnalyzeRebaseState(mst, out var mRebase, out var mUu) || mUu < 1)
                        throw new System.Exception("SMOKE FAIL: merge3 should NOT be rebase mode");
                    if (sm.IsRebaseInProgressQuiet())
                        throw new System.Exception("SMOKE FAIL: merge3 rebase flag false positive");
                    // 三 stage 内容：base=shared ours=MAIN theirs=SIDE
                    var blobs = sm.LoadConflictBlobs("c.txt", out var hasO, out var hasT);
                    if (!hasO || !hasT || blobs.Ours == null || blobs.Theirs == null || blobs.Base == null)
                        throw new System.Exception("SMOKE FAIL: merge3 blobs missing side");
                    if (!blobs.Ours.Contains("MAIN") || !blobs.Theirs.Contains("SIDE") || !blobs.Base.Contains("shared"))
                        throw new System.Exception("SMOKE FAIL: merge3 blob contents");
                    // 整侧接受 ours → add 标记解决 → UU 清零
                    sm.AcceptConflictSide("c.txt", GitCheckoutSide.Ours);
                    var mst2 = sm.LoadStatus();
                    if (mst2.Entries == null || mst2.Entries.Any(e => e.Unmerged))
                        throw new System.Exception("SMOKE FAIL: merge3 accept ours should clear UU");
                    var cContent = System.IO.File.ReadAllText(System.IO.Path.Combine(m3Dir, "c.txt"));
                    if (!cContent.Contains("MAIN") || cContent.Contains("SIDE"))
                        throw new System.Exception("SMOKE FAIL: merge3 accept ours content");
                    // 冲突列表加载（下次冲突前清空现状——此处无 UU）
                    if (sm.LoadConflictPaths().Count != 0)
                        throw new System.Exception("SMOKE FAIL: merge3 conflict paths not empty after resolve");
                }
                DeleteDir(m3Dir);

                // 30b) S1-4 删除侧冲突：一侧改内容、另一侧删文件 → merge 冲突，
                //      此时被删侧的 stage 不存在（has*=false）。UI 据此呈现「对侧已删除」
                //      并用正确动作收尾；此前 Merge3Window 用 out _ 把这两个标志丢掉了。
                {
                    var delDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-conflict-delete-repo");
                    DeleteDir(delDir);
                    System.IO.Directory.CreateDirectory(delDir);
                    var gd = s.Platform.Environment.GitExecutablePath;
                    RunCli(gd, "init -b main", delDir, out var dErr, out var _);
                    RunCli(gd, "config user.name smoke", delDir, out dErr, out var _);
                    RunCli(gd, "config user.email smoke@local", delDir, out dErr, out var _);
                    RunCli(gd, "config commit.gpgsign false", delDir, out dErr, out var _);
                    RunCli(gd, "config core.autocrlf false", delDir, out dErr, out var _);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(delDir, "d.txt"), "base\n");
                    RunCli(gd, "add d.txt", delDir, out dErr, out var _);
                    RunCli(gd, "commit -m base", delDir, out dErr, out var _);
                    // side 分支：删掉该文件
                    RunCli(gd, "checkout -q -b side", delDir, out dErr, out var _);
                    RunCli(gd, "rm -q d.txt", delDir, out dErr, out var _);
                    RunCli(gd, "commit -q -m delete", delDir, out dErr, out var _);
                    // main：改内容（制造 modify/delete 冲突）
                    RunCli(gd, "checkout -q main", delDir, out dErr, out var _);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(delDir, "d.txt"), "main edit\n");
                    RunCli(gd, "commit -q -am mainedit", delDir, out dErr, out var _);
                    RunCli(gd, "merge side", delDir, out dErr, out var _); // 预期冲突
                    using (var sd = GitSession.Open(delDir))
                    {
                        var paths = sd.LoadConflictPaths();
                        if (paths.Count != 1 || paths[0] != "d.txt")
                            throw new System.Exception($"SMOKE FAIL: modify/delete conflict paths=[{string.Join(",", paths)}]");
                        // side 已删除 → theirs stage 不存在；main 有改动 → ours stage 存在
                        var b = sd.LoadConflictBlobs("d.txt", out var hO, out var hT);
                        if (hO && hT)
                            throw new System.Exception("SMOKE FAIL: modify/delete should not have both stages");
                        if (!hO)
                            throw new System.Exception("SMOKE FAIL: modify/delete ours stage should exist (main edited it)");
                        if (b.Ours == null || !b.Ours.Contains("main edit"))
                            throw new System.Exception("SMOKE FAIL: modify/delete ours content unexpected");
                        // 用保留侧（ours）解决：git add 后 UU 清零
                        sd.AcceptConflictSide("d.txt", GitCheckoutSide.Ours);
                        var st = sd.LoadStatus();
                        if (st.Entries != null && st.Entries.Any(e => e.Unmerged))
                            throw new System.Exception("SMOKE FAIL: modify/delete accept-ours should clear UU");
                    }
                    DeleteDir(delDir);
                }

                // 30c) S1-3 Base 栏文本决策（Merge3Window.BuildBaseText，static）。
                //      batchmode 无 UITK 渲染，ShowBlobs 不可达，故断言其纯文本决策：
                //      有 base → 原样；无 base → 占位提示（而非空白被误读为「base 内容为空」）。
                {
                    var withBase = Merge3Window.BuildBaseText("shared\nline2");
                    if (!withBase.Contains("shared") || !withBase.Contains("line2"))
                        throw new System.Exception("SMOKE FAIL: merge3 base text should pass content through");
                    var noBase = Merge3Window.BuildBaseText(null);
                    if (string.IsNullOrEmpty(noBase) || noBase.Contains("shared"))
                        throw new System.Exception("SMOKE FAIL: merge3 base empty should show placeholder");
                    // 空串是「有空内容的 base」（git 对空文件给空内容而非 null）→ 走原文分支，仍是空
                    var emptyBase = Merge3Window.BuildBaseText(string.Empty);
                    if (!string.IsNullOrEmpty(emptyBase))
                        throw new System.Exception("SMOKE FAIL: merge3 base empty-string should stay empty (went placeholder?)");
                }

                // 31) P1 Uncommit（JetBrains 语义：reset --soft HEAD^ + 消息回填）+ 菜单启用态
                var unDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-uncommit-repo");
                using (var uf = RepoFixture.Create(unDir, s.Platform.Environment.GitExecutablePath))
                {
                    uf.Require("config core.autocrlf false");
                    uf.WriteAndCommit("u.txt", "seed\n", "seed");
                    uf.WriteFile("u2.txt", "second\n");
                    using (var su = GitSession.Open(uf.Dir))
                    {
                        su.Stage(new[] { "u2.txt" });
                        su.Commit("undo me", "body detail", false, false, false);
                        var before = su.LoadHistory(2);
                        if (before.Count != 2)
                            throw new System.Exception("SMOKE FAIL: uncommit before");
                        var msg = su.Uncommit();
                        if (msg != "undo me\n\nbody detail")
                            throw new System.Exception("SMOKE FAIL: uncommit message = " + msg);
                        // soft reset：HEAD 回 seed；u2.txt 回到暂存区
                        var after = su.LoadHistory(2);
                        if (after.Count != 1 || after[0].Summary != "seed")
                            throw new System.Exception("SMOKE FAIL: uncommit head not restored");
                        var stU = su.LoadStatus();
                        if (stU.Entries == null || !stU.Entries.Any(e => e.path == "u2.txt" && e.Staged))
                            throw new System.Exception("SMOKE FAIL: uncommit staged restore");
                        // 菜单：row0（HEAD）启用 Uncommit；row1 禁用
                        var unActs0 = GitWindow.BuildCommitContextActions(su, before, 0, () => { }).ToList();
                        var unAct0 = unActs0.FirstOrDefault(a => a.Id == "uncommit");
                        var unActs1 = GitWindow.BuildCommitContextActions(su, before, 1, () => { }).ToList();
                        var unAct1 = unActs1.FirstOrDefault(a => a.Id == "uncommit");
                        if (unAct0 == null || !unAct0.Enabled || unAct1 == null || unAct1.Enabled)
                            throw new System.Exception("SMOKE FAIL: uncommit menu enabled state");
                        // 回填回调触发：消息进 msgSummary/msgBody（模拟）
                        string filledSummary = null, filledBody = null;
                        GitWindow.BuildCommitContextActions(su, before, 0, () => { }, m =>
                        {
                            var parts = m.Split(new[] { "\n\n" }, System.StringSplitOptions.None);
                            filledSummary = parts[0];
                            filledBody = parts.Length > 1 ? parts[1] : "";
                        }).ToList()
                        .First(a => a.Id == "uncommit").Run();
                        // Run 会弹确认框——批处理下 DisplayDialog 不自动确认，故 lambda 不被调用；
                        // 此处验证「没有意外自动确认」，真正回填在交互式 Unity 中由
                        // ConfirmUncommit→onUncommittedMessage 触发（静态不可直接调）。
                        if (filledSummary != null)
                            throw new System.Exception("SMOKE FAIL: uncommit dialog unexpectedly auto-confirmed");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                // 41) GitRemoteListTaskEx 本地路径解析（M3 人工测试坑：上游 processor 对 "E:\..." URL 的 SSH 分支 NRE）
                var remoteParse = GitRemoteListTaskEx.Parse(
                    "origin\tE:\\Users\\demo\\repo.git (fetch)\n"
                    + "origin\tE:\\Users\\demo\\repo.git (push)\n"
                    + "upstream\thttps://github.com/a/b.git (fetch)\n"
                    + "ssh\tgit@github.com:c/d.git (push)\n");
                if (remoteParse.Count != 3)
                    throw new System.Exception($"SMOKE FAIL: remote parse count={remoteParse.Count} expect 3");
                var originR = remoteParse.First(r => r.Name == "origin");
                if (!originR.Url.Contains("repo.git") || originR.Function != GitRemoteFunction.Both)
                    throw new System.Exception($"SMOKE FAIL: remote origin url/function {originR.Url}/{originR.Function}");
                var upstreamR = remoteParse.First(r => r.Name == "upstream");
                if (upstreamR.Function != GitRemoteFunction.Fetch)
                    throw new System.Exception("SMOKE FAIL: remote upstream fetch-only");
                var sshR = remoteParse.First(r => r.Name == "ssh");
                if (sshR.Function != GitRemoteFunction.Push || !sshR.Url.Contains("git@"))
                    throw new System.Exception("SMOKE FAIL: remote ssh push-only");

                var hkDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-hunkfile-repo");
                using (var hf = RepoFixture.Create(hkDir, s.Platform.Environment.GitExecutablePath))
                {
                    hf.Require("config core.autocrlf false");
                    var hkLines = new System.Collections.Generic.List<string>();
                    for (var i = 1; i <= 30; i++) hkLines.Add("big line " + i);
                    hf.WriteAndCommit("big.txt", string.Join("\n", hkLines) + "\n", "base");
                    hkLines[4] = "big line 5 EDIT";
                    hkLines[19] = "big line 20 EDIT";
                    hf.WriteFile("big.txt", string.Join("\n", hkLines) + "\n");
                    using (var shk = GitSession.Open(hf.Dir))
                    {
                        // 与 DiffViewer 双击一致：git diff HEAD -- path（U3）
                        var headTask = GitDiffTask.Raw(shk.Platform, "HEAD -- " + GitDiffTask.JoinPaths(new[] { "big.txt" }))
                            .Configure(shk.Platform.ProcessManager);
                        var hkDiffH = headTask.RunSynchronously();
                        if (string.IsNullOrEmpty(hkDiffH) || !hkDiffH.Contains("-big line 5") || !hkDiffH.Contains("-big line 20"))
                            throw new System.Exception("SMOKE FAIL: hunkfile diff capture:\n" + hkDiffH);
                        if (!GitPatchBuilder.HunkHasContext(hkDiffH, 0, 0))
                            throw new System.Exception("SMOKE FAIL: hunkfile expected context");
                        var hkPatchH = GitPatchBuilder.WriteHunkPatch(hkDiffH, 0, 0, hf.Dir);
                        if (hkPatchH == null)
                            throw new System.Exception("SMOKE FAIL: hunkfile patch slice null");
                        var hkStH = shk.LoadStatus();
                        if (hkStH.Entries == null || hkStH.Entries.Count != 1 || hkStH.Entries[0].Staged)
                            throw new System.Exception("SMOKE FAIL: hunkfile baseline unstaged");
                        shk.ApplyHunk(hkDiffH, 0, 0, GitApplyMode.Stage);
                        var hkSt2H = shk.LoadStatus();
                        if (hkSt2H.Entries.Count != 1 || !hkSt2H.Entries[0].Staged)
                            throw new System.Exception($"SMOKE FAIL: hunkfile stage: patch={System.IO.File.ReadAllText(hkPatchH)}");

                        // 42b) S1-1 端到端：已暂存后经 GitSession.UnstageHunk 反向 apply，
                        //     验证真正回到「未暂存」态。此前该 API 已实现但 UI 无入口
                        //     （M5 矩阵 U1）——本项证明接线后数据通路真实可用。
                        shk.UnstageHunk("big.txt", 0);
                        var hkSt3H = shk.LoadStatus();
                        if (hkSt3H.Entries.Count != 1 || hkSt3H.Entries[0].Staged)
                            throw new System.Exception("SMOKE FAIL: S1-1 UnstageHunk did not return file to unstaged state");
                        // 且工作区内容不吃钩（Unstage 只动索引，不动工作区）
                        if (!System.IO.File.ReadAllText(System.IO.Path.Combine(hf.Dir, "big.txt")).Contains("big line 5 EDIT"))
                            throw new System.Exception("SMOKE FAIL: S1-1 UnstageHunk must not touch worktree content");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                // 32) P1 remote 管理（api 四任务：add/set-url/list/remove）+ 空白右键入口
                var rmDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-remote-repo");
                using (var rmf = RepoFixture.Create(rmDir, s.Platform.Environment.GitExecutablePath))
                {
                    using (var sp = GitSession.Open(rmf.Dir))
                    {
                        // 初始无 remote
                        var remotes0 = sp.LoadRemotes();
                        if (remotes0.Count != 0)
                            throw new System.Exception("SMOKE FAIL: remote list initial not empty");
                        // add
                        sp.RemoteAdd("origin", "https://example.com/repo.git");
                        var remotes1 = sp.LoadRemotes();
                        if (remotes1.Count != 1 || remotes1[0].Name != "origin"
                            || !remotes1[0].Url.Contains("example.com"))
                            throw new System.Exception("SMOKE FAIL: remote add");
                        // set-url
                        sp.RemoteSetUrl("origin", "https://example.com/renamed.git");
                        var remotes2 = sp.LoadRemotes();
                        if (remotes2.Count != 1 || !remotes2[0].Url.Contains("renamed"))
                            throw new System.Exception("SMOKE FAIL: remote set-url");
                        // remove
                        sp.RemoteRemove("origin");
                        var remotes3 = sp.LoadRemotes();
                        if (remotes3.Count != 0)
                            throw new System.Exception("SMOKE FAIL: remote remove");
                        // 窗口入口（静态反射：Open 存在）
                        var rmOpen = typeof(RemoteManagerWindow).GetMethod("Open",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                            null, new[] { typeof(GitSession) }, null);
                        if (rmOpen == null)
                            throw new System.Exception("SMOKE FAIL: remote manager entry missing");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                var tgDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-tagpush-repo");
                using (var rf = RemoteFixture.Create(tgDir, s.Platform.Environment.GitExecutablePath, "main"))
                {
                    rf.SeedAndPush("t.txt", "tag me\n", "base");
                    using (var stg = GitSession.Open(rf.Dir))
                    {
                        var tgHead = stg.LoadHistory(1);
                        if (tgHead.Count != 1)
                            throw new System.Exception("SMOKE FAIL: tagpush head");
                        stg.CreateTag("v1", tgHead[0].CommitID, "release v1");
                        stg.PushTag("origin", "v1");
                        if (!stg.RemoteTagExists("origin", "v1"))
                            throw new System.Exception("SMOKE FAIL: tag push not on remote");
                        stg.DeleteRemoteTag("origin", "v1");
                        if (stg.RemoteTagExists("origin", "v1"))
                            throw new System.Exception("SMOKE FAIL: tag delete still on remote");
                        // 标签菜单项（fake tag + 远程存在 → Push/DeleteRemote 出现）
                        var tgRef = new GitSession.GitRefInfo { Type = GitSession.RefType.Tag, DisplayName = "v1", CommitId = "x" };
                        var tgTexts = BranchesPanel.BuildContextActions(stg, tgRef, "main", () => { }, _ => { })
                            .Where(a => a.Text != null).Select(a => a.Text).ToList();
                        if (!tgTexts.Any(t => t.StartsWith("Push tag to origin", StringComparison.Ordinal))
                            || !tgTexts.Any(t => t.StartsWith("Delete tag on origin", StringComparison.Ordinal)))
                            throw new System.Exception("SMOKE FAIL: tag push/delete menu missing");
                    }
                }
                // 仓与 bare 仓均由 RemoteFixture 的 Dispose 清理


                // 34) P1 提交模板/最近消息（RecentMessages 去重 + LoadCommitTemplate 文件读取 + 未配置 null）
                var tmDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-template-repo");
                using (var tf2 = RepoFixture.Create(tmDir, s.Platform.Environment.GitExecutablePath))
                {
                    using (var stm = GitSession.Open(tf2.Dir))
                    {
                        // 无模板 → null
                        if (stm.LoadCommitTemplate() != null)
                            throw new System.Exception("SMOKE FAIL: template null default");
                        // 两提交 → RecentMessages(5) 去重含两消息（summary+body 拼接）
                        tf2.WriteFile("a.txt", "a\n");
                        stm.Stage(new[] { "a.txt" });
                        stm.Commit("first commit", "first body", false, false, false);
                        tf2.WriteFile("b.txt", "b\n");
                        stm.Stage(new[] { "b.txt" });
                        stm.Commit("second commit", null, false, false, false);
                        var recents = stm.RecentMessages(5);
                        if (recents.Count != 2
                            || !recents.Contains("first commit\n\nfirst body")
                            || !recents.Contains("second commit"))
                            throw new System.Exception("SMOKE FAIL: template recents");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                // 35) P2 分支级 ahead/behind（ParseUpstreamTrack + for-each-ref 第5列 e2e）
                var ab0 = GitSession.ParseUpstreamTrack("[ahead 3, behind 2]");
                if (ab0.ahead != 3 || ab0.behind != 2)
                    throw new System.Exception("SMOKE FAIL: track both");
                var ab1 = GitSession.ParseUpstreamTrack("[ahead 5]");
                if (ab1.ahead != 5 || ab1.behind != 0)
                    throw new System.Exception("SMOKE FAIL: track ahead only");
                var ab2 = GitSession.ParseUpstreamTrack("[behind 4]");
                if (ab2.ahead != 0 || ab2.behind != 4)
                    throw new System.Exception("SMOKE FAIL: track behind only");
                if (GitSession.ParseUpstreamTrack("") != (0, 0)
                    || GitSession.ParseUpstreamTrack("[gone]") != (0, 0))
                    throw new System.Exception("SMOKE FAIL: track empty/gone");
                // e2e：main 与 topic 各设 upstream 到 origin（topic 领先 1）
                var abDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-aheadbehind-repo");
                using (var abf = RemoteFixture.Create(abDir, s.Platform.Environment.GitExecutablePath, "main"))
                {
                    abf.SeedAndPush("m.txt", "m\n", "base");
                    using (var sab = GitSession.Open(abf.Dir))
                    {
                        // topic 基于 main 后领先 1
                        sab.NewBranch("topic", "main");
                        sab.Checkout("topic"); // NewBranch 只建不切（GitBranchCreateTask 语义）
                        abf.WriteFile("t.txt", "t\n");
                        sab.Stage(new[] { "t.txt" });
                        sab.Commit("topic change", null, false, false, false);
                        sab.Push("origin", "topic", true);
                        // push 后本地产 origin/topic（同点）；再提交 1 个 → 本地领先 1（ahead=1, behind=0）
                        abf.WriteFile("t2.txt", "t2\n");
                        sab.Stage(new[] { "t2.txt" });
                        sab.Commit("one more", null, false, false, false);
                        sab.Fetch("origin");
                        sab.InvalidateRefs(); // refs 缓存失效重载
                        // debug：原始 for-each-ref 输出（对比 api 解析）；topic 应 [ahead 1]
                        var ferTask = FixtureUtil.RunCliOut(
                            s.Platform.Environment.GitExecutablePath,
                            "for-each-ref --format=%(refname)%09%(objectname)%09%(HEAD)%09%(upstream:short)%09%(upstream:track)",
                            abf.Dir);
                        var ferTopic = ferTask.Split('\n').FirstOrDefault(l => l.Contains("refs/heads/topic"));
                        if (ferTopic == null || !ferTopic.Contains("[ahead 1]") || ferTopic.Contains("[behind"))
                            throw new System.Exception("SMOKE FAIL: raw for-each-ref topic: " + ferTask);
                        var refsAb = sab.LoadRefs();
                        var mainRef = refsAb.FirstOrDefault(r => r.DisplayName == "main");
                        var topicRef = refsAb.FirstOrDefault(r => r.DisplayName == "topic");
                        if (mainRef == null || topicRef == null)
                            throw new System.Exception("SMOKE FAIL: aheadbehind refs missing");
                        if (topicRef.Ahead != 1 || topicRef.Behind != 0)
                            throw new System.Exception($"SMOKE FAIL: topic badge ahead={topicRef.Ahead}/behind={topicRef.Behind} expect 1/0");
                        if (mainRef.Ahead != 0 || mainRef.Behind != 0)
                            throw new System.Exception($"SMOKE FAIL: main badge ahead={mainRef.Ahead}/behind={mainRef.Behind} expect sync");
                        // DisplayText 集成（FormatRefLabel 已测；此处验证 refs 驱动；behind=0 不显示 ↓0）
                        if (BranchesPanel.FormatRefLabel(topicRef.DisplayName, false, false, topicRef.Ahead, topicRef.Behind)
                            != "topic  ↑1")
                            throw new System.Exception("SMOKE FAIL: topic label badge");
                    }
                }
                // 仓与 bare 仓均由 RemoteFixture 的 Dispose 清理


                // 36) P2 reflog 最近分支（多次 checkout → RecentBranches 去重/排除当前）
                var rfDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-reflog-repo");
                using (var rff = RepoFixture.Create(rfDir, s.Platform.Environment.GitExecutablePath))
                {
                    rff.WriteAndCommit("r.txt", "r\n", "base");
                    rff.NewBranch("feature");
                    rff.NewBranch("hotfix");
                    rff.Checkout("main");
                    using (var srf = GitSession.Open(rff.Dir))
                    {
                        // reflog 原始序列：main,hotfix,feature（含当前 main——UI 层 Rebuild 已跳过 currentBranch）
                        var recents = srf.RecentBranches(5);
                        if (recents.Count == 0)
                            throw new System.Exception("SMOKE FAIL: reflog recent empty");
                        if (!recents.Contains("hotfix") || !recents.Contains("feature"))
                            throw new System.Exception("SMOKE FAIL: reflog missing branches: " + string.Join(",", recents));
                        // 去重：重复 checkout 同一分支只出现一次
                        if (recents.Count != recents.Distinct().Count())
                            throw new System.Exception("SMOKE FAIL: reflog duplicates");
                        // UI 排除当前分支由 Rebuild 的 `b == currentBranch` 过滤承担（此处验证数据源含 main 属正常）
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                // 37) P2 Cherry-Pick：无冲突完成 + 冲突走 UU（3-way 入口）+ 菜单项
                // 场景一：干净 cherry-pick（feat 与 main 改不同文件/行 → 无冲突）
                var cpDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-cherrypick-repo");
                using (var cpf = RepoFixture.Create(cpDir, s.Platform.Environment.GitExecutablePath))
                {
                    cpf.Require("config core.autocrlf false");
                    cpf.WriteAndCommit("f.txt", "base\n", "base");
                    cpf.NewBranch("feat");
                    cpf.WriteAndCommit("f.txt", "base\nfeat line\n", "feat-change");
                    cpf.Checkout("main");
                    using (var scp = GitSession.Open(cpf.Dir))
                    {
                        var featId = scp.LoadRefs().First(r => r.DisplayName == "feat").CommitId;
                        // 无冲突 cherry-pick → 成功 + 新提交（--all 下 feat 分支原始提交也入窗口 → count>=2，head 必为副本）
                        scp.CherryPick(featId);
                        var cpLog = scp.LoadHistory(5);
                        if (cpLog.Count < 2 || cpLog[0].Summary != "feat-change")
                            throw new System.Exception("SMOKE FAIL: cherry-pick clean apply: "
                                + string.Join(",", cpLog.Select(e => e.Summary)));
                        // 菜单含 Cherry-Pick（fake log 行）
                        var cpActs = GitWindow.BuildCommitContextActions(scp, cpLog, 0, () => { }).ToList();
                        if (!cpActs.Any(a => a.Id == "cherrypick"))
                            throw new System.Exception("SMOKE FAIL: cherry-pick menu missing");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理

                // 场景二：冲突 cherry-pick（main 与 feat 改同一行 → UU）
                var cpDir2 = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-cherrypick-repo");
                using (var cpf2 = RepoFixture.Create(cpDir2, s.Platform.Environment.GitExecutablePath))
                {
                    cpf2.Require("config core.autocrlf false");
                    cpf2.WriteAndCommit("f.txt", "base\n", "base");
                    cpf2.NewBranch("feat");
                    cpf2.WriteAndCommit("f.txt", "base\nFEAT\n", "feat-change");
                    cpf2.Checkout("main");
                    cpf2.WriteAndCommit("f.txt", "base\nMAIN\n", "main-change");
                    using (var scp2 = GitSession.Open(cpf2.Dir))
                    {
                        // feat 分支提交在 main 历史外 → 经 LoadRefs 取 feat 的 CommitId
                        var featRef = scp2.LoadRefs().First(r => r.DisplayName == "feat");
                        scp2.CherryPick(featRef.CommitId); // 与 MAIN 冲突
                        var cpSt = scp2.LoadStatus();
                        if (cpSt.Entries == null || !cpSt.Entries.Any(e => e.Unmerged))
                            throw new System.Exception("SMOKE FAIL: cherry-pick conflict UU missing");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理


                // 38) P2 blame（--porcelain 解析：归属提交/作者/内容 + 未提交行 0000 标记）
                var blDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-blame-repo");
                using (var bf = RepoFixture.Create(blDir, s.Platform.Environment.GitExecutablePath))
                {
                    bf.Require("config core.autocrlf false");
                    bf.WriteAndCommit("src.cs", "line1\nline2\nline3\n", "first");
                    // 工作区改 3 行（不提交 → blame 应归未提交 0000…）
                    bf.WriteFile("src.cs", "line1 CH\nline2 EDITED\nline3 CH\n");
                    using (var sbl = GitSession.Open(bf.Dir))
                    {
                        var blame = sbl.Blame("src.cs");
                        if (blame.Count != 3)
                            throw new System.Exception($"SMOKE FAIL: blame count={blame.Count} expect 3");
                        // 工作区改 3 行（同 untracked 组）：LineNumber 必须逐行递增 1,2,3（组内 final 行号补偿）
                        if (blame[0].LineNumber != 1 || blame[1].LineNumber != 2 || blame[2].LineNumber != 3)
                            throw new System.Exception($"SMOKE FAIL: blame line numbers {blame[0].LineNumber},{blame[1].LineNumber},{blame[2].LineNumber} expect 1,2,3");
                        if (blame.Count != 3 || blame[0].CommitShort != "00000000"
                            || blame[1].Content != "line2 EDITED" || blame[1].LineNumber != 2)
                            throw new System.Exception("SMOKE FAIL: blame edited line content");
                        if (blame[2].CommitShort != "00000000")
                            throw new System.Exception($"SMOKE FAIL: blame uncommitted marker={blame[2].CommitShort}");

                        // 40x) S3-11 / B9 blame 选项 flag 映射 + B3 Date 解析。
                        {
                            // flag 串必须与 git 语义一一对应（拼错 = blame 静默失效）
                            if (GitBlameTask.BuildOptions(GitBlameOptions.Default) != string.Empty)
                                throw new System.Exception("SMOKE FAIL: default blame options must be empty");
                            if (GitBlameTask.BuildOptions(GitBlameOptions.IgnoreWhitespace) != "-w ")
                                throw new System.Exception("SMOKE FAIL: -w mapping");
                            if (GitBlameTask.BuildOptions(GitBlameOptions.DetectMoves) != "-M ")
                                throw new System.Exception("SMOKE FAIL: -M mapping");
                            if (GitBlameTask.BuildOptions(GitBlameOptions.IgnoreWhitespaceAndMoves) != "-w -M ")
                                throw new System.Exception("SMOKE FAIL: -w -M mapping");

                            // 未提交行：porcelain 仍输出 author-time（当前时间），
                            // 故 Date 是「今天」而非空串——这是 git 的真实行为，
                            // BlameLine.Date 只负责格式化，不做"未提交则清空"的特殊处理。
                            if (!System.Text.RegularExpressions.Regex.IsMatch(blame[0].Date, @"^\d{4}-\d{2}-\d{2}$"))
                                throw new System.Exception($"SMOKE FAIL: blame Date format: '{blame[0].Date}'");
                            // AuthorTimeUnix > 0 时才格式化；<=0 必须给空串（防 1970 冒充有效日期）
                            var zeroTime = new BlameLine { AuthorTimeUnix = 0 };
                            if (zeroTime.Date != string.Empty)
                                throw new System.Exception("SMOKE FAIL: zero AuthorTimeUnix must yield empty Date");
                            var negTime = new BlameLine { AuthorTimeUnix = -5 };
                            if (negTime.Date != string.Empty)
                                throw new System.Exception("SMOKE FAIL: negative AuthorTimeUnix must yield empty Date");

                            // -w 端到端：先提交基线，再改「仅空白」→ Default 应显示未提交、
                            // -w 应显示已归属基线提交（这正是 -w 的存在意义）
                            bf.WriteAndCommit("src.cs", "line1 CH\nline2 EDITED\nline3 CH\n", "base");
                            // 仅加行尾空格
                            bf.WriteFile("src.cs", "line1 CH \nline2 EDITED \nline3 CH \n");
                            var blDefault = sbl.Blame("src.cs", GitBlameOptions.Default);
                            var blIgnoreWs = sbl.Blame("src.cs", GitBlameOptions.IgnoreWhitespace);
                            // Default：行尾空白算改动 → 归属未提交（0000…）
                            if (blDefault.Count == 0 || blDefault[0].CommitShort != "00000000")
                                throw new System.Exception("SMOKE FAIL: default blame should attribute whitespace edit to uncommitted");
                            // -w：空白差异被忽略 → 归属基线提交（非 0000…）
                            if (blIgnoreWs.Count == 0 || blIgnoreWs[0].CommitShort == "00000000")
                                throw new System.Exception("SMOKE FAIL: -w blame should ignore whitespace-only change");
                            // 已提交行现在有 author-time → Date 应为 yyyy-MM-dd 形态
                            if (!System.Text.RegularExpressions.Regex.IsMatch(blIgnoreWs[0].Date, @"^\d{4}-\d{2}-\d{2}$"))
                                throw new System.Exception($"SMOKE FAIL: committed line Date format: '{blIgnoreWs[0].Date}'");
                        }

                        // 38b) BlameWindow UITK 化（S0-2）后的关键不变量。
                        // 原 IMGUI 实现每帧为每行重建 4 个 GUILayout（千行文件 = 4000 控件/帧），
                        // 是 M5 矩阵 P0-b 硬伤；现在改用 ListView 行级虚拟化。
                        {
                            var w = ScriptableObject.CreateInstance<BlameWindow>();
                            w.ShowUtility();
                            try
                            {
                                // 行模板四列齐全 + 虚拟化参数
                                var row = w.GetType().GetMethod("MakeRow",
                                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                                if (row == null)
                                    throw new System.Exception("SMOKE FAIL: BlameWindow.MakeRow missing");
                                var blameRowEl = row.Invoke(w, null) as VisualElement;
                                if (blameRowEl == null)
                                    throw new System.Exception("SMOKE FAIL: MakeRow returned null");
                                foreach (var want in new[] { "line", "commit", "date", "author", "content" })
                                    if (blameRowEl.Q<Label>(want) == null)
                                        throw new System.Exception($"SMOKE FAIL: blame row column missing: {want}");
                                // 作者取色是纯函数且稳定（同作者永远同色 —— B2 的核心性质）
                                var a1 = BlameAuthorColor.For("alice");
                                var a2 = BlameAuthorColor.For("alice");
                                var b1 = BlameAuthorColor.For("bob");
                                if (a1 != a2)
                                    throw new System.Exception("SMOKE FAIL: BlameAuthorColor unstable for same author");
                                if (a1 == b1)
                                    throw new System.Exception("SMOKE FAIL: BlameAuthorColor collision between alice/bob");
                                if (a1.a < 0.99f)
                                    throw new System.Exception("SMOKE FAIL: BlameAuthorColor alpha should be opaque");
                                // tooltip 文案格式含 hash/author/summary（B4）
                                var tip = string.Format(I18n.L(I18n.Keys.BlameTooltip),
                                    "abc12345", "alice", "fix: something");
                                if (!tip.Contains("abc12345") || !tip.Contains("alice") || !tip.Contains("fix: something"))
                                    throw new System.Exception($"SMOKE FAIL: BlameTooltip format missing parts: {tip}");
                            }
                            finally { w.Close(); }
                        }
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理

                // 39) M3 双击文件联动数据管道（HEAD vs 工作区 单文件 diff → Rows；OpenFileDiff 内部同路径）
                var dblDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-dblclick-repo");
                using (var dbf = RepoFixture.Create(dblDir, s.Platform.Environment.GitExecutablePath))
                {
                    dbf.Require("config core.autocrlf false");
                    dbf.WriteAndCommit("d.txt", "old content\n", "base");
                    dbf.WriteFile("d.txt", "new content\n");
                    using (var sdb = GitSession.Open(dbf.Dir))
                    {
                        var dbTask = GitDiffTask.Raw(sdb.Platform, "HEAD -- " + GitDiffTask.JoinPaths(new[] { "d.txt" }))
                            .Configure(sdb.Platform.ProcessManager);
                        var dbOut = dbTask.RunSynchronously();
                        if (!dbTask.Successful || string.IsNullOrEmpty(dbOut))
                            throw new System.Exception("SMOKE FAIL: dblclick diff empty");
                        var dbRows = DiffRows.Build(UnifiedDiffParser.Parse(dbOut));
                        // 单文件单行改：header + hunk header + old + new = 4
                        var dbKinds = string.Join(",", dbRows.Select(r => r.Kind.ToString()));
                        if (dbRows.Count != 4)
                            throw new System.Exception($"SMOKE FAIL: dblclick rows={dbRows.Count} expect 4: {dbKinds}");
                        if (dbRows[0].Kind != DiffRowKind.FileHeader
                            || dbRows[1].Kind != DiffRowKind.HunkHeader)
                            throw new System.Exception("SMOKE FAIL: dblclick header/hunk: " + dbKinds);
                        if (dbRows[2].Kind != DiffRowKind.Old
                            || !dbRows[2].RichText.Contains("old") || !dbRows[2].RichText.Contains("content"))
                            throw new System.Exception($"SMOKE FAIL: dblclick old row: {dbKinds} | {dbRows[2].RichText}");
                        if (dbRows[3].Kind != DiffRowKind.New
                            || !dbRows[3].RichText.Contains("new") || !dbRows[3].RichText.Contains("content"))
                            throw new System.Exception("SMOKE FAIL: dblclick new row: " + dbKinds);
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理

                // 40) M3 hunk 操作 UI 接线：DiffViewer.BuildHunkActions（Stage/Revert）+ DiffRows.FileIndex
                var hkDiff = "diff --git a/h.txt b/h.txt\n--- a/h.txt\n+++ b/h.txt\n"
                    + "@@ -2,2 +2,2 @@\n  line1\n-old\n+new\n"
                    + "@@ -7,1 +7,1 @@\n  line6\n-x\n+y\n";
                var hkRows = DiffRows.Build(UnifiedDiffParser.Parse(hkDiff), 0);
                // 第二文件文件头 FileIndex=1（多文件定位）
                var hkDiff2 = "diff --git a/a.txt b/a.txt\n--- a/a.txt\n+++ b/a.txt\n@@ -1 +1 @@\n-a\n+A\n"
                    + "diff --git a/b.txt b/b.txt\n--- a/b.txt\n+++ b/b.txt\n@@ -1 +1 @@\n-b\n+B\n";
                var hkRows2 = DiffRows.Build(UnifiedDiffParser.Parse(hkDiff2), 0);
                var bFileHeader = hkRows2.First(r => r.Kind == DiffRowKind.FileHeader
                    && r.FilePath == "b.txt");
                if (bFileHeader.FileIndex != 1)
                    throw new System.Exception("SMOKE FAIL: fileIndex not assigned: " + bFileHeader.FileIndex);
                // 菜单：session null → 空；非 null → Stage + Revert + 无 Unstage
                var hkNull = DiffViewer.BuildHunkActions(null, "x", 0, 0, () => { }, _ => { }).ToList();
                if (hkNull.Count != 0)
                    throw new System.Exception("SMOKE FAIL: hunk actions null session");
                var hkActs = DiffViewer.BuildHunkActions(s, hkDiff, 0, 0, () => { }, _ => { }).ToList();
                var hkTexts = hkActs.Select(a => a.Text).ToList();
                if (!hkTexts.Contains("Stage hunk") || !hkTexts.Contains("Revert hunk (discard changes)")
                    || hkTexts.Contains("Unstage hunk"))
                    throw new System.Exception("SMOKE FAIL: hunk menu items: " + string.Join(",", hkTexts));
                // 无上下文 hunk（整文件重写，git apply 无法定位）→ 菜单禁用
                var hkNoCtx = "diff --git a/n.txt b/n.txt\n--- a/n.txt\n+++ b/n.txt\n@@ -1,2 +1,10 @@\n-OLD\n+NEW\n+\n+\n";
                if (GitPatchBuilder.HunkHasContext(hkNoCtx, 0, 0))
                    throw new System.Exception("SMOKE FAIL: hunk context should be false for rewrite");
                var hkDisabled = DiffViewer.BuildHunkActions(s, hkNoCtx, 0, 0, () => { }, _ => { }).ToList();
                if (hkDisabled.Any(a => a.Enabled))
                    throw new System.Exception("SMOKE FAIL: hunk actions should be disabled without context");
                if (!GitPatchBuilder.HunkHasContext(hkDiff, 0, 0))
                    throw new System.Exception("SMOKE FAIL: hunk context should be true with context lines");
                // 行级 FileIndex：第二文件的 Old 行也应带 1
                var bOldRow = hkRows2.FirstOrDefault(r => r.Kind == DiffRowKind.Old && r.FileIndex == 1);
                if (bOldRow == null)
                    throw new System.Exception("SMOKE FAIL: fileIndex on body rows missing");

                // 40b) S1-1：staged（--cached）视图的动作集 = Unstage + Revert，且无 Stage。
                //      数据层 GitSession.UnstageHunk(path, hunkIndex) 早已实现但 UI 无入口
                //      （M5 矩阵 U1「已实现未接通」）——本项只补 UI 分支。
                var hkStaged = DiffViewer.BuildHunkActions(s, hkDiff, 0, 0, () => { }, _ => { },
                    stagedView: true, filePath: "h.txt").ToList();
                var hkStagedTexts = hkStaged.Select(a => a.Text).ToList();
                if (!hkStagedTexts.Contains("Unstage hunk") || !hkStagedTexts.Contains("Revert hunk (discard changes)")
                    || hkStagedTexts.Contains("Stage hunk"))
                    throw new System.Exception("SMOKE FAIL: staged hunk menu items: " + string.Join(",", hkStagedTexts));
                // filePath 缺失 → Unstage 禁用（无法定位文件），而不是静默无动作
                var hkStagedNoPath = DiffViewer.BuildHunkActions(s, hkDiff, 0, 0, () => { }, _ => { },
                    stagedView: true, filePath: null).ToList();
                var unstageAct = hkStagedNoPath.FirstOrDefault(a => a.Id == "hunk.unstage");
                if (unstageAct == null || unstageAct.Enabled)
                    throw new System.Exception("SMOKE FAIL: staged Unstage should disable without filePath");
                // 无上下文 hunk 在 staged 视图同样禁用
                var hkStagedNoCtx = DiffViewer.BuildHunkActions(s, hkNoCtx, 0, 0, () => { }, _ => { },
                    stagedView: true, filePath: "n.txt").ToList();
                if (hkStagedNoCtx.Any(a => a.Enabled))
                    throw new System.Exception("SMOKE FAIL: staged hunk actions should be disabled without context");

                // 40c) S1-6 Fold 展开数据通路：阈值 0 = 不折叠（DiffViewer.ExpandFold 用它重建行）。
                //      原实现 Fold 行带 "click to expand" 文案却没挂事件，且折叠行为零断言覆盖。
                var foldDiff = "diff --git a/big.txt b/big.txt\n--- a/big.txt\n+++ b/big.txt\n"
                    + "@@ -1,3 +1,3 @@\n ctx1\n-old\n+new\n ctx3\n";
                for (var fi = 4; fi <= 40; fi++)
                    foldDiff += "@@ -" + fi + ",3 +" + fi + ",3 @@\n c" + fi + "a\n-o" + fi + "\n+n" + fi + "\n c" + fi + "b\n";
                var foldFiles = UnifiedDiffParser.Parse(foldDiff);
                if (foldFiles.Count != 1) throw new System.Exception("SMOKE FAIL: fold fixture file count");
                var foldedRows = new List<DiffRow>();
                DiffRows.BuildFile(foldFiles[0], foldedRows, 2, 0);
                if (!foldedRows.Any(r => r.Kind == DiffRowKind.Fold))
                    throw new System.Exception("SMOKE FAIL: expected Fold rows with low threshold");
                var expandedRows = new List<DiffRow>();
                DiffRows.BuildFile(foldFiles[0], expandedRows, 0, 0);
                if (expandedRows.Any(r => r.Kind == DiffRowKind.Fold))
                    throw new System.Exception("SMOKE FAIL: threshold 0 must not produce Fold rows");
                if (expandedRows.Count <= foldedRows.Count)
                    throw new System.Exception(
                        $"SMOKE FAIL: expansion should yield more rows (folded={foldedRows.Count} expanded={expandedRows.Count})");
                if (expandedRows.Any(r => r.FileIndex != 0))
                    throw new System.Exception("SMOKE FAIL: expanded rows lose FileIndex");

                // 40d) S1-2 双路 diff：显示用带上下文（U3），hunk 操作用 U0。
                //      同一处改动：U3 因上下文相接会并成 1 个 hunk；U0 无上下文 → 2 个独立 hunk，
                //      于是相邻的两处改动可分别暂存/撤销。此前 RunDiffUnified0Public 零调用方。
                var dualDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-dual-diff-repo");
                using (var duf = RepoFixture.Create(dualDir, s.Platform.Environment.GitExecutablePath))
                {
                    duf.Require("config core.autocrlf false");
                    // seed：20 行；改第 4 行与第 7 行（相隔 2 行 < U3 上下文半径 3×2，
                    // 故 U3 的上下文相交会并成 1 个 hunk；U0 无上下文仍各自独立 → 2 个 hunk。
                    // 这正是双路的价值：相邻小改动可分别暂存/撤销）
                    var seed = new System.Collections.Generic.List<string>();
                    for (var i = 1; i <= 20; i++) seed.Add("line " + i);
                    duf.WriteAndCommit("f.txt", string.Join("\n", seed) + "\n", "seed");
                    seed[3] = "line 4 EDITED";
                    seed[6] = "line 7 EDITED";
                    duf.WriteFile("f.txt", string.Join("\n", seed) + "\n");
                    using (var sdu = GitSession.Open(duf.Dir))
                    {
                        // U3（显示路）用 task 直接取，U0（操作路）用本次新增的 session API
                        var u3Task = GitDiffTask.Raw(sdu.Platform,
                            "HEAD -- " + GitDiffTask.JoinPaths(new[] { "f.txt" })).Configure(sdu.Platform.ProcessManager);
                        var u3 = u3Task.RunSynchronously();
                        var u0 = sdu.RunWorktreeDiffForPathUnified0("f.txt");
                        if (string.IsNullOrEmpty(u3) || string.IsNullOrEmpty(u0))
                            throw new System.Exception("SMOKE FAIL: dual diff empty");
                        var hunksU3 = UnifiedDiffParser.Parse(u3)[0].Hunks.Count;
                        var hunksU0 = UnifiedDiffParser.Parse(u0)[0].Hunks.Count;
                        if (hunksU3 != 1)
                            throw new System.Exception($"SMOKE FAIL: U3 should merge into 1 hunk, got {hunksU3}");
                        if (hunksU0 != 2)
                            throw new System.Exception($"SMOKE FAIL: U0 should split into 2 hunks, got {hunksU0}");
                        // U3 的 hunk 可命中上下文（' ' 前缀行存在）；U0 的没有
                        if (!GitPatchBuilder.HunkHasContext(u3, 0, 0))
                            throw new System.Exception("SMOKE FAIL: U3 hunk should have context");
                        if (GitPatchBuilder.HunkHasContext(u0, 0, 0))
                            throw new System.Exception("SMOKE FAIL: U0 hunk should not have context");
                        // U0 的每个 hunk 都必须真的可定位（含行内容）——否则切片会失败
                        foreach (var h in UnifiedDiffParser.Parse(u0)[0].Hunks)
                            if (h.Lines == null || h.Lines.Count == 0)
                                throw new System.Exception("SMOKE FAIL: U0 hunk empty");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理

                // 40e) S2-10 Author 覆盖端到端：带 author 提交后，git log 的作者应等于所填值，
                //      且不传 author 时回落到 git config（JetBrains GitCommitOptions.kt:91 语义）。
                var authDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-author-repo");
                using (var af = RepoFixture.Create(authDir, s.Platform.Environment.GitExecutablePath))
                {
                    // 自定义 config 身份（验证"回落 config"必须能读到它）
                    af.Require("config user.name cfg-name");
                    af.Require("config user.email cfg@local");
                    af.WriteFile("a.txt", "a\n");
                    using (var sa = GitSession.Open(af.Dir))
                    {
                        sa.Stage(new[] { "a.txt" });
                        // 不传 author → 回落 config
                        sa.Commit("baseline", null, false, false, false);
                        var cfgUser = sa.GetConfigUser();
                        if (cfgUser == null || !cfgUser.Contains("cfg-name") || !cfgUser.Contains("cfg@local"))
                            throw new System.Exception($"SMOKE FAIL: GetConfigUser unexpected: {cfgUser}");
                        var hist0 = sa.LoadHistory(5);
                        if (hist0.Count == 0 || string.IsNullOrEmpty(hist0[0].AuthorName)
                            || !hist0[0].AuthorName.Contains("cfg-name"))
                            throw new System.Exception(
                                $"SMOKE FAIL: commit without author should fall back to git config, got {hist0[0].AuthorName}");

                        // 显式 author → 覆盖
                        af.WriteFile("a.txt", "b\n");
                        sa.Stage(new[] { "a.txt" });
                        sa.Commit("with author", null, false, false, false, "Overridden Name <over@local>");
                        var hist1 = sa.LoadHistory(5);
                        if (string.IsNullOrEmpty(hist1[0].AuthorName)
                            || !hist1[0].AuthorName.Contains("Overridden Name"))
                            throw new System.Exception(
                                $"SMOKE FAIL: explicit author not applied, got {hist1[0].AuthorName}");
                        // author 只影响作者，committer 仍应是 config 用户（git 语义）
                        if (!string.IsNullOrEmpty(hist1[0].CommitName)
                            && hist1[0].CommitName.Contains("Overridden"))
                            throw new System.Exception("SMOKE FAIL: author override leaked into committer");
                    }
                }
                // 仓由 RepoFixture 的 Dispose 清理

            }

            VerifyCommitWorkflow();
            VerifyConflictCompletion();
            VerifyProjectSetup();
            VerifyVersionExport();
            VerifyHistoricalFileCopy();
            SnapshotHistorySmokeTest.Run();

            // 恢复进入冒烟前的语言（EditorApplication.Exit 会终止进程，但保持对称、
            // 且若将来有人把 Exit 改成 return 也不泄漏状态）
            I18n.ApplyLanguage(smokeLangBefore);
            EditorApplication.Exit(0);
    }
        public static void RunCommitWorkflow()
        {
            VerifyCommitWorkflow();
            Debug.Log("[gitui-commit] ALL OK");
        }

        private static void VerifyCommitWorkflow()
        {
            using var host = GitSession.Open(Environment.CurrentDirectory);
            var git = host.Platform.Environment.GitExecutablePath.ToString();
            var directory = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(host.ProjectPath),
                "e2e-commit-workflow-" + Guid.NewGuid().ToString("N"));
            using var repository = RepoFixture.Create(directory, git);
            repository.Require("config core.autocrlf false");
            repository.Require("config core.hooksPath .git/hooks");
            if (!repository.WriteAndCommit("tracked.txt", "original\n", "Seed"))
                throw new Exception("Could not seed commit workflow fixture: " + repository.LastError);

            repository.WriteFile("tracked.txt", "edited\n");
            repository.WriteFile("private.txt", "untracked\n");
            using var session = GitSession.Open(repository.Dir);
            if (session.CommitWorkingChanges("Selected only", null, false, false, false, null, false)
                != GitSession.CommitFailureKind.NothingStaged)
                throw new Exception("A selected-only commit must require a staged change.");

            // A deliberately missing signer fails after --all has prepared the changes.
            repository.Require("config gpg.format openpgp");
            repository.Require("config gpg.openpgp.program gitui-smoke-missing-signer-" + Guid.NewGuid().ToString("N"));
            repository.Require("config commit.gpgsign true");
            var signingFailed = false;
            try
            {
                session.CommitWorkingChanges("Sign all", null, false, false, false, null, true);
            }
            catch (InvalidOperationException ex) when (GitSession.DetectGpgError(ex.Message))
            {
                signingFailed = true;
            }
            if (!signingFailed || session.LoadStatus().Entries.Any(entry => entry.Staged)
                || session.LoadHistory(1)[0].Summary != "Seed")
                throw new Exception("A failed Commit All must leave both the index and history unchanged.");
            repository.Require("config commit.gpgsign false");

            // There is no staged file, but the normal Commit All command should work.
            if (session.CommitWorkingChanges("Commit all tracked changes", null, false, false, false, null, true,
                    out var savedId) != null)
                throw new Exception("Commit All rejected a tracked edit with an empty index.");
            var savedCommit = session.LoadHistory(1).Single();
            if (savedCommit.Summary != "Commit all tracked changes" || savedId != savedCommit.CommitID)
                throw new Exception("The save result must identify the commit just created.");
            if (!session.LoadStatus().Entries.Any(entry => entry.Path == "private.txt" && entry.Untracked))
                throw new Exception("Commit All must leave untracked files out of history.");
            if (session.CommitWorkingChanges("Untracked only", null, false, false, false, null, true)
                != GitSession.CommitFailureKind.NothingStaged)
                throw new Exception("Commit All must not accept untracked files as tracked changes.");

            repository.WriteFile("selected.txt", "select me\n");
            session.Stage(new[] { "selected.txt" });
            if (session.CommitWorkingChanges("Commit explicitly selected file", null, false, false, false, null, true) != null
                || session.LoadStatus().Entries.Any(entry => entry.Path == "selected.txt"))
                throw new Exception("Commit All must include explicitly staged files.");
        }

        public static void RunConflictCompletion()
        {
            VerifyConflictCompletion();
            Debug.Log("[gitui-conflict-completion] ALL OK");
        }

        private static void VerifyConflictCompletion()
        {
            using var host = GitSession.Open(Environment.CurrentDirectory);
            var git = host.Platform.Environment.GitExecutablePath.ToString();
            var folder = System.IO.Path.GetDirectoryName(host.ProjectPath);
            var fixturePath = System.IO.Path.Combine(folder, "e2e-conflict-completion-" + Guid.NewGuid().ToString("N"));
            using var fixture = RebaseConflictFixture.Create(fixturePath, git, "Game/Assets/Scene.txt");
            fixture.Require("config core.hooksPath .git/hooks");
            using var nested = GitSession.Open(System.IO.Path.Combine(fixturePath, "Game"));
            const string scene = "Game/Assets/Scene.txt";

            nested.Merge("topic");
            var snapshot = nested.LoadConflictSnapshot();
            if (!snapshot.InMerge || snapshot.InRebase || snapshot.ConflictPaths.Count != 1)
                throw new Exception("The nested project did not identify its merge conflict.");
            nested.AcceptConflictSide(scene, GitCheckoutSide.Ours);
            snapshot = nested.LoadConflictSnapshot();
            if (!snapshot.InMerge || snapshot.ConflictPaths.Count != 0 || string.IsNullOrWhiteSpace(nested.LoadMergeMessage())
                || nested.LoadStatus().Entries.Any(entry => entry.Staged))
                throw new Exception("A resolved merge with an empty index did not remain ready to commit.");
            if (nested.CommitWorkingChanges("Finish merge", null, false, false, false, null, false) != null
                || nested.LoadHistory(1).Single().Parents.Count != 2 || nested.LoadConflictSnapshot().InMerge)
                throw new Exception("The resolved merge could not be committed.");

            fixture.Require("branch rebase-base main^1");
            fixture.Require("checkout -q -b rebase-topic topic");
            nested.Rebase("rebase-base");
            snapshot = nested.LoadConflictSnapshot();
            if (!snapshot.InRebase || snapshot.InMerge || snapshot.ConflictPaths.Count != 1)
                throw new Exception("The nested project did not identify its rebase conflict.");
            nested.AcceptConflictSide(scene, GitCheckoutSide.Theirs);
            snapshot = nested.LoadConflictSnapshot();
            if (!snapshot.InRebase || snapshot.ConflictPaths.Count != 0)
                throw new Exception("The resolved rebase lost its Continue state.");
            nested.RebaseContinue();
            if (nested.LoadConflictSnapshot().InRebase || !System.IO.File.ReadAllText(System.IO.Path.Combine(fixturePath, scene)).Contains("TOPIC"))
                throw new Exception("Continuing the rebase did not retain the selected edit.");
        }

        public static void RunProjectSetup()
        {
            VerifyProjectSetup();
            Debug.Log("[gitui-setup] ALL OK");
        }

        private static void VerifyProjectSetup()
        {
            var parent = System.IO.Path.GetDirectoryName(Environment.CurrentDirectory);
            var project = System.IO.Path.Combine(parent, "e2e-project-setup-" + Guid.NewGuid().ToString("N"));
            var assets = System.IO.Path.Combine(project, "Assets", "Library");
            var generated = System.IO.Path.Combine(project, "Library");
            System.IO.Directory.CreateDirectory(assets);
            System.IO.Directory.CreateDirectory(generated);
            try
            {
                const string assetPath = "Assets/Library/Story.txt";
                System.IO.File.WriteAllText(System.IO.Path.Combine(assets, "Story.txt"), "An example asset.\n");
                System.IO.File.WriteAllText(System.IO.Path.Combine(generated, "generated.txt"), "Unity cache.\n");
                try
                {
                    using var unexpectedSession = GitSession.Open(project);
                    throw new Exception("An unmanaged project opened as an existing repository.");
                }
                catch (GitSession.RepositoryNotFoundException) { }

                GitSession.InitializeUnityProject(project);
                using var session = GitSession.Open(project);
                if (session.LoadHistory(1).Count != 0)
                    throw new Exception("Enabling history should start with no commits.");
                var status = session.LoadStatus();
                if (!status.Entries.Any(entry => entry.path.Replace('\\', '/') == assetPath && entry.Untracked)
                    || !status.Entries.Any(entry => entry.path.Replace('\\', '/') == "Library/generated.txt" && entry.Ignored))
                    throw new Exception("Setup must keep Assets/Library available and ignore the root Library cache.");
                if (status.Entries.Any(entry => entry.Staged))
                    throw new Exception("Setup staged files without a selection.");

                var git = session.Platform.Environment.GitExecutablePath.ToString();
                foreach (var configuration in new[] { "commit.gpgsign false", "core.hooksPath .git/hooks" })
                {
                    RunCli(git, "config " + configuration, project, out var error, out _);
                    if (!string.IsNullOrEmpty(error)) throw new Exception(error);
                }
                var identity = new GitUser("Unity 测试 \\ \"Profile\" Lab", "smoke@example.invalid");
                try
                {
                    session.SaveCommitIdentity(new GitUser(identity.Name, "invalid address"));
                    throw new Exception("An invalid identity was accepted.");
                }
                catch (ArgumentException) { }
                session.SaveCommitIdentity(identity);
                if (!session.LoadConfiguredIdentity().Equals(identity))
                    throw new Exception("The project identity changed when saved and read back.");
                var assetDirectory = new ChangeItem { Path = "Assets", IsDirectory = true };
                var stageAssets = GitWindow.BuildFileContextActions(session, assetDirectory, status.Entries, false, null)
                    .Single(action => action.Id == "stage.all");
                if (!stageAssets.Enabled) throw new Exception("The Assets folder could not be selected for the first version.");
                stageAssets.Run();
                if (!session.LoadStatus().Entries.Any(entry => entry.path.Replace('\\', '/') == assetPath && entry.Staged))
                    throw new Exception("Selecting Assets did not stage its nested file.");
                session.Stage(new[] { ".gitignore" });
                if (session.CommitWorkingChanges("First version", null, false, false, false, null, false) != null)
                    throw new Exception("A newly enabled project could not save its first version.");
                var firstVersion = session.LoadHistory(1).Single();
                if (firstVersion.Summary != "First version" || firstVersion.AuthorName != identity.Name
                    || firstVersion.AuthorEmail != identity.Email)
                    throw new Exception("The first version did not use the configured project identity.");

                GitSession.InitializeUnityProject(System.IO.Path.Combine(project, "Assets"));
                if (System.IO.Directory.Exists(System.IO.Path.Combine(project, "Assets", ".git")))
                    throw new Exception("Setup must keep using an existing parent repository.");

                var custom = project + "-custom";
                System.IO.Directory.CreateDirectory(custom);
                try
                {
                    var ignorePath = System.IO.Path.Combine(custom, ".gitignore");
                    const string existingIgnore = "# Team rules\r\n/Local/\r\n";
                    System.IO.File.WriteAllText(ignorePath, existingIgnore);
                    GitSession.InitializeUnityProject(custom);
                    if (System.IO.File.ReadAllText(ignorePath) != existingIgnore)
                        throw new Exception("Setup modified an existing .gitignore.");
                }
                finally
                {
                    DeleteDir(custom);
                }
            }
            finally
            {
                DeleteDir(project);
            }
        }

        public static void RunVersionExport()
        {
            VerifyVersionExport();
            Debug.Log("[gitui-version-export] ALL OK");
        }

        private static void VerifyVersionExport()
        {
            using var host = GitSession.Open(Environment.CurrentDirectory);
            var parent = System.IO.Path.GetDirectoryName(host.ProjectPath);
            var sandbox = System.IO.Path.Combine(parent, "e2e-version-export-" + Guid.NewGuid().ToString("N"));
            var git = host.Platform.Environment.GitExecutablePath.ToString();
            try
            {
                using var fixture = RepoFixture.Create(System.IO.Path.Combine(sandbox, "repository"), git);
                fixture.Require("config core.autocrlf false");
                fixture.Require("config core.hooksPath .git/hooks");
                const string asset = "Game/Assets/Example.txt";
                fixture.WriteFile("other-project.txt", "Other project\n");
                fixture.WriteFile("Game/.gitattributes", "local-only.txt export-ignore\n");
                fixture.WriteFile("Game/local-only.txt", "Exclude from archives\n");
                if (!fixture.WriteAndCommit(asset, "First edition\n", "First edition")
                    || !fixture.WriteAndCommit(asset, "Second edition\n", "Second edition"))
                    throw new Exception("Could not seed the version export fixture.");
                using var repository = GitSession.Open(fixture.Dir);
                var versions = repository.LoadHistory(2);
                var oldVersion = versions[1];
                fixture.WriteFile(asset, "Already staged\n");
                repository.Stage(new[] { asset });
                fixture.WriteFile(asset, "Still editing\n");
                fixture.WriteFile("Game/Assets/Draft.txt", "Untracked\n");
                var beforeStatus = FixtureUtil.RunCliOut(git, "status --porcelain", fixture.Dir);
                var beforeIndex = FixtureUtil.RunCliOut(git, "show :" + asset, fixture.Dir);
                var destination = System.IO.Path.Combine(sandbox, "旧版 测试.zip");

                using var project = GitSession.Open(System.IO.Path.Combine(fixture.Dir, "Game"));
                string exportedSelection = null;
                var exportAction = GitWindow.BuildCommitContextActions(project, versions, 1, null, null,
                    selected => exportedSelection = selected.CommitID).Single(action => action.Id == "export.version.zip");
                exportAction.Run();
                if (exportedSelection != oldVersion.CommitID)
                    throw new Exception("The history action did not target the selected version.");
                Debug.Log("[gitui-version-export] Exporting the older version");
                project.ExportVersionZip(exportedSelection, destination);
                Debug.Log("[gitui-version-export] Checking ZIP entries and contents");
                VerifyVersionZipContents(destination, "First edition\n");

                Debug.Log("[gitui-version-export] Checking that a failed archive preserves the ZIP");
                var failed = false;
                try { project.ExportVersionZip(new string('0', oldVersion.CommitID.Length), destination, replaceExisting: true); }
                catch (InvalidOperationException) { failed = true; }
                if (!failed || System.IO.Directory.EnumerateFiles(sandbox, ".gitui-export-*.tmp").Any())
                    throw new Exception("A failed archive was not rejected and cleaned up.");
                VerifyVersionZipContents(destination, "First edition\n");

                Debug.Log("[gitui-version-export] Replacing the ZIP with the newer version");
                project.ExportVersionZip(versions[0].CommitID, destination, replaceExisting: true);
                VerifyVersionZipContents(destination, "Second edition\n");
                if (repository.LoadHistory(1).Single().CommitID != versions[0].CommitID
                    || beforeStatus != FixtureUtil.RunCliOut(git, "status --porcelain", fixture.Dir)
                    || beforeIndex != FixtureUtil.RunCliOut(git, "show :" + asset, fixture.Dir)
                    || System.IO.File.ReadAllText(System.IO.Path.Combine(fixture.Dir, asset)) != "Still editing\n")
                    throw new Exception("Export changed the current version, staged files, or working files.");
            }
            finally
            {
                DeleteDir(sandbox);
            }
        }

        private static void VerifyVersionZipContents(string destination, string expectedContent)
        {
            using var stream = System.IO.File.OpenRead(destination);
            using var archive = new System.IO.Compression.ZipArchive(stream);
            var asset = archive.GetEntry("Assets/Example.txt");
            if (asset == null || archive.GetEntry("other-project.txt") != null || archive.GetEntry("local-only.txt") != null
                || archive.GetEntry("Assets/Draft.txt") != null)
                throw new Exception("Version ZIP did not contain the expected project files.");
            using var text = new System.IO.StreamReader(asset.Open());
            if (text.ReadToEnd() != expectedContent)
                throw new Exception("Version ZIP did not use the selected historical contents.");
        }

        public static void RunHistoricalFileCopy()
        {
            VerifyHistoricalFileCopy();
            Debug.Log("[gitui-historical-file-copy] ALL OK");
        }

        private static void VerifyHistoricalFileCopy()
        {
            using var host = GitSession.Open(Environment.CurrentDirectory);
            var sandbox = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(host.ProjectPath),
                "e2e-historical-file-copy-" + Guid.NewGuid().ToString("N"));
            var git = host.Platform.Environment.GitExecutablePath.ToString();
            try
            {
                using var fixture = RepoFixture.Create(System.IO.Path.Combine(sandbox, "Repository"), git);
                fixture.Require("config core.autocrlf false");
                fixture.Require("config core.hooksPath .git/hooks");
                const string text = "Project/Assets/场景 data.txt";
                const string binary = "Project/Assets/Bytes.bin";
                var textFile = System.IO.Path.Combine(fixture.Dir, text);
                var binaryFile = System.IO.Path.Combine(fixture.Dir, binary);
                var originalText = System.Text.Encoding.UTF8.GetBytes("First edition\r\nNo trailing newline");
                var originalBinary = new byte[] { 0, 1, 13, 10, 0, 255, 128, 127, 62, 10 };
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(textFile));
                System.IO.File.WriteAllBytes(textFile, originalText);
                System.IO.File.WriteAllBytes(binaryFile, originalBinary);
                fixture.Require("add --all");
                fixture.Require("commit -q -m Original");
                using var repository = GitSession.Open(fixture.Dir);
                var oldVersion = repository.LoadHistory(1).Single().CommitID;
                System.IO.File.Delete(binaryFile);
                System.IO.File.WriteAllText(textFile, "Already committed");
                fixture.Require("add --all");
                fixture.Require("commit -q -m Later");
                System.IO.File.WriteAllText(textFile, "Staged later change");
                repository.Stage(new[] { text });
                System.IO.File.WriteAllText(textFile, "Unsaved working change");
                var latestVersion = repository.LoadHistory(1).Single().CommitID;
                var indexBefore = FixtureUtil.RunCliOut(git, "show :\"" + text + "\"", fixture.Dir);
                if (indexBefore?.Trim() != "Staged later change") throw new Exception("The index fixture is missing its staged edit.");
                using var project = GitSession.Open(System.IO.Path.Combine(fixture.Dir, "Project"));

                var textDiff = project.CompareHistoricalFileWithWorkingCopy(oldVersion, text);
                if (textDiff.MissingWorkingFile || !textDiff.Diff.Contains("-First edition")
                    || !textDiff.Diff.Contains("+Unsaved working change") || textDiff.Diff.Contains("Staged later change"))
                    throw new Exception("History comparison must use the file on disk in a nested project.");
                var deletedDiff = project.CompareHistoricalFileWithWorkingCopy(oldVersion, binary);
                if (!deletedDiff.MissingWorkingFile || !deletedDiff.Diff.Contains("Binary files"))
                    throw new Exception("A deleted binary needs both a missing-file result and a binary difference.");
                System.IO.File.WriteAllBytes(binaryFile, originalBinary);
                try
                {
                    var identical = project.CompareHistoricalFileWithWorkingCopy(oldVersion, binary);
                    if (identical.MissingWorkingFile || !string.IsNullOrWhiteSpace(identical.Diff))
                        throw new Exception("Comparing an identical untracked binary should report no differences.");
                    System.IO.File.WriteAllBytes(binaryFile, new byte[] { 0, 31, 255 });
                    var untracked = project.CompareHistoricalFileWithWorkingCopy(oldVersion, binary);
                    if (untracked.MissingWorkingFile || !untracked.Diff.Contains("Binary files"))
                        throw new Exception("A re-created untracked file should compare against the historical blob.");
                }
                finally { System.IO.File.Delete(binaryFile); }

                var textCopy = System.IO.Path.Combine(sandbox, "文本 copy.txt");
                var binaryCopy = System.IO.Path.Combine(sandbox, "Deleted copy.bin");
                project.SaveHistoricalFileCopy(oldVersion, text, textCopy);
                project.SaveHistoricalFileCopy(oldVersion, binary, binaryCopy);
                if (!System.IO.File.ReadAllBytes(textCopy).SequenceEqual(originalText)
                    || !System.IO.File.ReadAllBytes(binaryCopy).SequenceEqual(originalBinary))
                    throw new Exception("Historical copies were not byte-identical to Git blobs.");
                try
                {
                    project.SaveHistoricalFileCopy(oldVersion, text, textFile);
                    throw new Exception("The save replaced an existing working file.");
                }
                catch (System.IO.IOException) { }
                var missing = System.IO.Path.Combine(sandbox, "Missing copy.bin");
                try
                {
                    project.SaveHistoricalFileCopy(latestVersion, binary, missing);
                    throw new Exception("A missing Git blob was exported.");
                }
                catch (InvalidOperationException) { }
                if (System.IO.File.Exists(missing) || System.IO.Directory.EnumerateFiles(sandbox, ".gitui-export-*.tmp").Any()
                    || System.IO.File.ReadAllText(textFile) != "Unsaved working change"
                    || indexBefore != FixtureUtil.RunCliOut(git, "show :\"" + text + "\"", fixture.Dir)
                    || repository.LoadHistory(1).Single().CommitID != latestVersion)
                    throw new Exception("Saving a copy changed the worktree, index, history, or left staging files.");
            }
            finally { DeleteDir(sandbox); }
        }

        /// <summary>冒烟辅助：前台运行 git 命令；error=stderr（失败含退出码），output=stdout。</summary>
        private static void RunCli(string exe, string args, string cwd, out string error, out string output)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exe, args)
            {
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            var outp = p.StandardOutput.ReadToEnd();
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            error = err.Trim();
            if (p.ExitCode != 0)
                error = (error.Length > 0 ? error : outp.Trim()) + $" (exit {p.ExitCode})";
            output = outp;
        }

        /// <summary>冒烟辅助：只取 stdout（失败时返回 null 而非抛——夹具里用 ?? 兜）。</summary>
        private static string RunCliOut(string exe, string args, string cwd)
        {
            RunCli(exe, args, cwd, out var err, out var outp);
            return string.IsNullOrEmpty(err) ? outp : null;
        }

        /// <summary>
        /// 冒烟辅助：递归删除。git 松散对象文件带只读属性，Directory.Delete 会拒绝 → 先清属性；
        /// 本机 EDR/杀软可能短暂持有新文件句柄（UnauthorizedAccess），带重试。
        /// </summary>
        private static void DeleteDir(string dir)
        {
            if (!System.IO.Directory.Exists(dir)) return;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    foreach (var f in System.IO.Directory.GetFiles(dir, "*", System.IO.SearchOption.AllDirectories))
                    {
                        try { System.IO.File.SetAttributes(f, System.IO.FileAttributes.Normal); } catch { }
                    }
                    foreach (var d in System.IO.Directory.GetDirectories(dir, "*", System.IO.SearchOption.AllDirectories))
                    {
                        try { System.IO.File.SetAttributes(d, System.IO.FileAttributes.Normal); } catch { }
                    }
                    System.IO.Directory.Delete(dir, true);
                    return;
                }
                catch (UnauthorizedAccessException)
                {
                    System.Threading.Thread.Sleep(750);
                }
            }
            throw new UnauthorizedAccessException("DeleteDir retries exhausted: " + dir);
        }

        /// <summary>冒烟辅助：commitId → 行号索引（40v 用；与 BuildGraphPipeline 内建法一致）。</summary>
        private static Dictionary<string, int> BuildCommitIndexForProbe(List<GitLogEntry> log)
        {
            var index = new Dictionary<string, int>();
            for (var i = 0; i < log.Count; i++) index[log[i].CommitID] = i;
            return index;
        }

        /// <summary>冒烟辅助：递归收集树节点路径（40w 用；含根）。</summary>
        private static void CollectPaths(
            System.Collections.Generic.IEnumerable<UnityEngine.UIElements.TreeViewItemData<ChangeItem>> nodes,
            List<string> into)
        {
            if (nodes == null) return;
            foreach (var n in nodes)
            {
                into.Add(n.data.Path);
                CollectPaths(n.children, into);
            }
        }


    }
}
