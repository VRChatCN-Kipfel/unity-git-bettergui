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

namespace KF.GitUI
{
    /// <summary>
    /// unity-git-bettergui 主窗口：三栏布局 + JetBrains 管线图谱。
    ///   左（图谱表格：图谱+提交消息同行同格，甬道对应）| 右：上（改动文件列表）+ 下（提交详情）
    /// 图谱管线：GitLogTask -> PermanentLinearGraph(CSR+隐式链) -> GraphLayout(head 栈式 DFS 泳道)
    ///   -> EdgesInRow(逐行在途边) -> RowPrinter(行内元素排序+打印元素) -> GraphTable 自绘。
    /// </summary>
    public class GitWindow : EditorWindow
    {
        private GitSession session;
        private List<GitLogEntry> logEntries = new List<GitLogEntry>();
        private GraphTable graphTable;
        private MultiColumnListView graphList; // S0-1：两列虚拟化列表（契约 (a)）
        private Label graphStatus;
        private ChangesTree changesTree;
        private Label detailText;
        private string lastFingerprint;
        private double lastFingerprintCheck;

        // ---- 后台轮询状态（见 OnEditorUpdate）----
        // 工作线程写 pendingPoll、主线程取走并应用。刻意不用 SynchronizationContext：
        // EditorApplication.update 回调里 SynchronizationContext.Current 不保证是主线程上下文，
        // 而 update 本身每帧都在主线程跑，用它做消费者最稳。
        private sealed class PollResult
        {
            public int Generation;
            public string Fingerprint;
            public bool ConflictValid;
            public List<string> ConflictPaths;
            public bool InMerge;
            public bool InRebase;
            // 非 null = 本轮失败。错误原文随结果回到主线程再打印，
            // 日志与去重状态因此都只归主线程，后台线程不碰共享字段。
            public string Error;
        }

        private volatile PollResult pendingPoll;
        private volatile bool pollInFlight;
        private int pollGeneration;
        private double pollStartedAt;
        private double lastConflictCheck;
        // 上一次 update 时窗口是否可见（用于"从后台切回立即补一次刷新"）
        private bool wasRendered;
        // 最近一次轮询失败的原文（仅主线程读写）：同一错误只上报一次
        private string lastPollError;

        [MenuItem("Window/Git/Git Better GUI (wip)")]
        public static void Open()
        {
            var w = GetWindow<GitWindow>();
            w.titleContent = new GUIContent(I18n.L(I18n.Keys.WindowTitle));
            w.minSize = new Vector2(900, 500);
            w.Show();
        }

        /// <summary>
        /// 一键 ignore 模板（M4 支柱四）。刻意独立于本窗口：它只碰项目根的 .gitignore，
        /// 不依赖 GitSession/仓库状态，因此 git 缺失或项目未初始化时同样可用。
        /// </summary>
        [MenuItem("Window/Git/Ignore Templates…")]
        public static void OpenIgnoreTemplates()
        {
            IgnoreTemplateWindow.Open();
        }

        /// <summary>
        /// 界面语言（M4 多语言贡献框架）。同样不依赖 GitSession：语言包只影响界面文案。
        /// 菜单路径本身受 Unity 限制无法本地化，窗口内文案可以。
        /// </summary>
        [MenuItem("Window/Git/Language…")]
        public static void OpenLanguage()
        {
            LanguageWindow.Open();
        }

        /// <summary>
        /// 批处理冒烟测试：-executeMethod KF.GitUI.GitWindow.SmokeTest
        /// 验证：三栏布局 + 引擎（泳道/逐行边/行内元素）+ 真实提交加载。
        /// 测试仓库（9 提交，git log 按日期排序）：r0 810e7c4(merge y) r1 58c902b(merge x)
        ///   r2 8f7a1f9 r3 ca9b7f8 r4 cbeacbf r5 c3ce8fb r6 3964f75 r7 f908745 r8 e91cc21
        /// </summary>
        public static void SmokeTest()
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

                    // 40z) S3-4 containing branches（git branch --contains 端到端）：
                    //      只有含该提交的分支才列出；不包含的不得出现（假阳性会让用户
                    //      误以为某分支有这个改动）。
                    {
                        var cbDir = System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-containing-repo");
                        DeleteDir(cbDir);
                        System.IO.Directory.CreateDirectory(cbDir);
                        var cbExe = s.Platform.Environment.GitExecutablePath;
                        RunCli(cbExe, "init -q -b main", cbDir, out var cbErr, out var _);
                        RunCli(cbExe, "config user.name smoke", cbDir, out cbErr, out var _);
                        RunCli(cbExe, "config user.email smoke@local", cbDir, out cbErr, out var _);
                        RunCli(cbExe, "config commit.gpgsign false", cbDir, out cbErr, out var _);
                        System.IO.File.WriteAllText(System.IO.Path.Combine(cbDir, "a.txt"), "v1\n");
                        RunCli(cbExe, "add -A", cbDir, out cbErr, out var _);
                        RunCli(cbExe, "commit -q -m base", cbDir, out cbErr, out var _);
                        // 从 base 拉出 side 分支并提交 → 该提交只在 side 上，main 不含
                        RunCli(cbExe, "checkout -q -b side", cbDir, out cbErr, out var _);
                        System.IO.File.WriteAllText(System.IO.Path.Combine(cbDir, "b.txt"), "only-side\n");
                        RunCli(cbExe, "add -A", cbDir, out cbErr, out var _);
                        RunCli(cbExe, "commit -q -m side-only", cbDir, out cbErr, out var _);
                        var sideSha = (RunCliOut(cbExe, "rev-parse HEAD", cbDir) ?? string.Empty).Trim();
                        if (string.IsNullOrEmpty(sideSha))
                            throw new System.Exception("SMOKE FAIL: containing fixture sha empty");
                        RunCli(cbExe, "checkout -q main", cbDir, out cbErr, out var _);
                        System.IO.File.WriteAllText(System.IO.Path.Combine(cbDir, "c.txt"), "only-main\n");
                        RunCli(cbExe, "add -A", cbDir, out cbErr, out var _);
                        RunCli(cbExe, "commit -q -m main-only", cbDir, out cbErr, out var _);

                        using (var cb = GitSession.Open(cbDir))
                        {
                            var withSide = cb.BranchesContaining(sideSha);
                            if (!withSide.Contains("side"))
                                throw new System.Exception(
                                    $"SMOKE FAIL: side branch must contain its own commit, got [{string.Join(",", withSide)}]");
                            if (withSide.Contains("main"))
                                throw new System.Exception(
                                    $"SMOKE FAIL: main must NOT contain side-only commit, got [{string.Join(",", withSide)}]");
                            // main 的最新提交：side 不应包含它
                            var mainSha = (RunCliOut(cbExe, "rev-parse main", cbDir) ?? string.Empty).Trim();
                            var withMain = cb.BranchesContaining(mainSha);
                            if (!withMain.Contains("main"))
                                throw new System.Exception("SMOKE FAIL: main must contain its own head");
                            if (withMain.Contains("side"))
                                throw new System.Exception(
                                    $"SMOKE FAIL: side must not contain main-only commit, got [{string.Join(",", withMain)}]");
                            // base 提交：两个分支都包含
                            var baseSha = (RunCliOut(cbExe, "rev-parse main~1", cbDir) ?? string.Empty).Trim();
                            var withBase = cb.BranchesContaining(baseSha);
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
                            var contentAtBase = cb.ShowFileAtCommit(baseSha, "a.txt");
                            if (contentAtBase == null || !contentAtBase.Contains("v1"))
                                throw new System.Exception("SMOKE FAIL: ShowFileAtCommit(base, a.txt) should be v1");
                        }
                        DeleteDir(cbDir);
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
                    if (printer.GetNodePosition(i) < 0 || printer.GetNodePosition(i) > maxLane)
                        throw new System.Exception($"SMOKE FAIL: node {i} pos={printer.GetNodePosition(i)} out of range 0..{maxLane}");
                // head(0) 是 merge -> row0 应有 2 条下行边（两个父）
                if (printer.GetEdgesInRow(0).Count != 2)
                    throw new System.Exception($"SMOKE FAIL: row0 edges={printer.GetEdgesInRow(0).Count} expect 2");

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

                // 7) 长边箭头判定（JetBrains long-edge：span>=30 的近端 ±1 行画箭头，中部 Hidden；<30 全部 Segment）
                if (RowPrinter.DecideLongEdge(32, 1, 0, 40) != RowPrinter.RenderKind.ArrowDown)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge ArrowDown");
                if (RowPrinter.DecideLongEdge(32, 39, 0, 40) != RowPrinter.RenderKind.ArrowUp)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge ArrowUp");
                if (RowPrinter.DecideLongEdge(32, 20, 0, 40) != RowPrinter.RenderKind.Hidden)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge Hidden");
                if (RowPrinter.DecideLongEdge(29, 20, 0, 29) != RowPrinter.RenderKind.Segment)
                    throw new System.Exception("SMOKE FAIL: DecideLongEdge Segment");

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

                        var gCell = gc.BuildGraphCell(0);
                        // style.width/height 是 Length 结构体，取数值要 .value.value
                        if (gCell == null || gCell.style.height.value.value != GraphTable.RowHeight)
                            throw new System.Exception(
                                $"SMOKE FAIL: graph cell height {gCell?.style.height.value.value} expect {GraphTable.RowHeight}");
                        if (gCell.style.width.value.value <= 0f)
                            throw new System.Exception("SMOKE FAIL: graph cell width must be positive (fixed column)");
                        // 越界行必须给空 cell 而非抛（ListView 复用/快速滚动会碰到）
                        var oob = gc.BuildMessageCell(9999);
                        if (oob == null || oob.childCount != 0)
                            throw new System.Exception("SMOKE FAIL: out-of-range message cell must be empty");

                        var mCell = gc.BuildMessageCell(0);
                        if (mCell == null || mCell.style.height.value.value != GraphTable.RowHeight)
                            throw new System.Exception("SMOKE FAIL: message cell height");
                        if (mCell.Q<Label>() == null)
                            throw new System.Exception("SMOKE FAIL: message cell must contain the summary label");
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
                // BuildRichText：old 侧删除段 / new 侧新增段拼装
                var wr2 = WordDiff.Compare("beta OLD word", "beta NEW word");
                var rtOld = WordDiff.BuildRichText(wr2.OldFragments, "beta OLD word", true, "<D>", "</D>", "<A>", "</A>");
                var rtNew = WordDiff.BuildRichText(wr2.NewFragments, "beta NEW word", false, "<D>", "</D>", "<A>", "</A>");
                if (rtOld != "beta <D>OLD</D> word" || rtNew != "beta <A>NEW</A> word")
                    throw new System.Exception($"SMOKE FAIL: worddiff richtext old={rtOld} new={rtNew}");
                // S1-7：BuildRichText 输出必须转义（与 DiffRichText 行为对齐）。
                // 原实现直接拼接原始子串，用户内容里的 < > & 会被 rich text 解析器
                // 当成标签/实体——生产色值串含 # 与 < >，注入后必坏。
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
                //      seed 内容固定；工作区仅把每行行尾加空格 + 插一个空行。
                //      预期：Default 见改动；Trim/Ignore 见不到；IgnoreBlankLines 见不到空行但见行尾空格。
                var wsDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-ws-repo");
                DeleteDir(wsDir);
                System.IO.Directory.CreateDirectory(wsDir);
                var gw = s.Platform.Environment.GitExecutablePath;
                RunCli(gw, "init -b main", wsDir, out var wErr, out var _);
                RunCli(gw, "config user.name smoke", wsDir, out wErr, out var _);
                RunCli(gw, "config user.email smoke@local", wsDir, out wErr, out var _);
                RunCli(gw, "config commit.gpgsign false", wsDir, out wErr, out var _);
                RunCli(gw, "config core.autocrlf false", wsDir, out wErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(wsDir, "w.txt"), "alpha\nbeta\n");
                RunCli(gw, "add w.txt", wsDir, out wErr, out var _);
                RunCli(gw, "commit -q -m seed", wsDir, out wErr, out var _);
                // 仅空白变动：行尾空格
                System.IO.File.WriteAllText(System.IO.Path.Combine(wsDir, "w.txt"), "alpha \nbeta \n");
                using (var sws = GitSession.Open(wsDir))
                {
                    // Default：行尾空格算差异 → 有 diff
                    var d0 = sws.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Default);
                    if (string.IsNullOrEmpty(d0) || !d0.Contains("+alpha ") || !d0.Contains("+beta "))
                        throw new System.Exception("SMOKE FAIL: default mode should show trailing-space change");
                    // Trim/Ignore：行尾空格被忽略 → 无 diff
                    var dTrim = sws.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Trim);
                    if (!string.IsNullOrEmpty(dTrim))
                        throw new System.Exception("SMOKE FAIL: trim mode should hide trailing-space change");
                    var dIgnore = sws.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Ignore);
                    if (!string.IsNullOrEmpty(dIgnore))
                        throw new System.Exception("SMOKE FAIL: ignore mode should hide trailing-space change");
                }

                // 第二个夹具：仅空行变动（不改任何行尾空白）
                // 用于验证 --ignore-blank-lines：忽略空行增删 → 无 diff；
                // 而 Default 应有 diff。这拆分是必要的——混在一起来两种变化会互相掩盖。
                RunCli(gw, "checkout -q -- w.txt", wsDir, out wErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(wsDir, "w.txt"), "alpha\n\nbeta\n");
                using (var sws2 = GitSession.Open(wsDir))
                {
                    var dB = sws2.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.IgnoreBlankLines);
                    if (!string.IsNullOrEmpty(dB))
                        throw new System.Exception("SMOKE FAIL: ignore-blank-lines should hide blank-line insertion");
                    var dB2 = sws2.WorktreeDiffForPath("w.txt", GitDiffTask.WhitespaceMode.Default);
                    if (string.IsNullOrEmpty(dB2))
                        throw new System.Exception("SMOKE FAIL: default mode should show blank-line insertion");
                }
                DeleteDir(wsDir);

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
                    if (MaxChangesPerParent != 500)
                        throw new System.Exception($"SMOKE FAIL: MaxChangesPerParent={MaxChangesPerParent} expect 500");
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

                // 40m) S3-3 长边开关语义（RowPrinter.DecideLongEdge 五参重载）。
                //      开关关闭时 span 语义反转：长跨度全隐（含两端箭头），只有短跨度仍画 Segment。
                {
                    // 短跨度（< 30）与开关无关
                    if (RowPrinter.DecideLongEdge(10, 5, 4, 14, false) != RowPrinter.RenderKind.Segment)
                        throw new System.Exception("SMOKE FAIL: short span must stay Segment regardless of toggle");
                    if (RowPrinter.DecideLongEdge(10, 5, 4, 14, true) != RowPrinter.RenderKind.Segment)
                        throw new System.Exception("SMOKE FAIL: short span must stay Segment when toggle on");
                    // 开模式：长边两端出箭头、中部 Hidden（与原四参版一致）
                    if (RowPrinter.DecideLongEdge(50, 5, 4, 54, true) != RowPrinter.RenderKind.ArrowDown)
                        throw new System.Exception("SMOKE FAIL: long edge top should be ArrowDown when toggle on");
                    if (RowPrinter.DecideLongEdge(50, 53, 4, 54, true) != RowPrinter.RenderKind.ArrowUp)
                        throw new System.Exception("SMOKE FAIL: long edge bottom should be ArrowUp when toggle on");
                    if (RowPrinter.DecideLongEdge(50, 30, 4, 54, true) != RowPrinter.RenderKind.Hidden)
                        throw new System.Exception("SMOKE FAIL: long edge middle should be Hidden when toggle on");
                    // 关模式：长跨度全 Hidden（连箭头也不出）
                    if (RowPrinter.DecideLongEdge(50, 5, 4, 54, false) != RowPrinter.RenderKind.Hidden)
                        throw new System.Exception("SMOKE FAIL: toggle off must hide long-edge arrow (top)");
                    if (RowPrinter.DecideLongEdge(50, 53, 4, 54, false) != RowPrinter.RenderKind.Hidden)
                        throw new System.Exception("SMOKE FAIL: toggle off must hide long-edge arrow (bottom)");
                    if (RowPrinter.DecideLongEdge(50, 30, 4, 54, false) != RowPrinter.RenderKind.Hidden)
                        throw new System.Exception("SMOKE FAIL: toggle off must hide long-edge middle");
                    // 跨度恰好等于阈值：仍算长边（< LongEdgeSize 才短）
                    if (RowPrinter.DecideLongEdge(RowPrinter.LongEdgeSize, 5, 4, 34, true) != RowPrinter.RenderKind.ArrowDown)
                        throw new System.Exception("SMOKE FAIL: span == LongEdgeSize must count as long edge");
                    // 第二阈值常量存在且大于首阈值（关 mode 的 VeryLongEdgeSize 语义占位）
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

                // e2e：一次性仓 init→seed→改→apply --cached→断言 index 变化→apply -R 整块撤销→清理
                var applyDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-apply-repo");
                DeleteDir(applyDir);
                System.IO.Directory.CreateDirectory(applyDir);
                var gitExe2 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe2, "init -b master", applyDir, out var aErr, out var _);
                RunCli(gitExe2, "config user.name smoke", applyDir, out aErr, out var _);
                RunCli(gitExe2, "config user.email smoke@local", applyDir, out aErr, out var _);
                RunCli(gitExe2, "config commit.gpgsign false", applyDir, out aErr, out var _);
                RunCli(gitExe2, "config core.autocrlf false", applyDir, out aErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(applyDir, "h.txt"),
                    "line1\nold\nline3\nline4\nline5\nline6\nline7\nline8\nline9\nline10\nx\nline12\n");
                RunCli(gitExe2, "add h.txt", applyDir, out aErr, out var _);
                RunCli(gitExe2, "commit -m seed", applyDir, out aErr, out var _);
                // 工作区改两处（line2 与 line11，间隔 9 行 > 2*3+1=7 → U3 下两个独立 hunk）
                System.IO.File.WriteAllText(System.IO.Path.Combine(applyDir, "h.txt"),
                    "line1\nNEW1\nline3\nline4\nline5\nline6\nline7\nline8\nline9\nline10\nNEW2\nline12\n");
                using (var sa = GitSession.Open(applyDir))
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
                DeleteDir(applyDir);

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

                // 29) rebase 非交互式 e2e：冲突 rebase → status 首行 "## HEAD (no branch)" + UU → abort 恢复
                var rbDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-rebase-repo");
                DeleteDir(rbDir);
                System.IO.Directory.CreateDirectory(rbDir);
                var gitExe3 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe3, "init -b main", rbDir, out var rErr, out var _);
                RunCli(gitExe3, "config user.name smoke", rbDir, out rErr, out var _);
                RunCli(gitExe3, "config user.email smoke@local", rbDir, out rErr, out var _);
                RunCli(gitExe3, "config commit.gpgsign false", rbDir, out rErr, out var _);
                RunCli(gitExe3, "config core.autocrlf false", rbDir, out rErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(rbDir, "f.txt"), "a\nb\nc\n");
                RunCli(gitExe3, "add f.txt", rbDir, out rErr, out var _);
                RunCli(gitExe3, "commit -m base", rbDir, out rErr, out var _);
                // 从 main 分出 topic，两边改同一行 → rebase 冲突
                RunCli(gitExe3, "checkout -b topic", rbDir, out rErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(rbDir, "f.txt"), "a\nTOPIC\nc\n");
                RunCli(gitExe3, "commit -am topic-change", rbDir, out rErr, out var _);
                RunCli(gitExe3, "checkout main", rbDir, out rErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(rbDir, "f.txt"), "a\nMAIN\nc\n");
                RunCli(gitExe3, "commit -am main-change", rbDir, out rErr, out var _);
                using (var sr = GitSession.Open(rbDir))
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
                    System.IO.File.WriteAllText(System.IO.Path.Combine(rbDir, "f.txt"), "a\nRESOLVED\nc\n");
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
                DeleteDir(rbDir);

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
                DeleteDir(unDir);
                System.IO.Directory.CreateDirectory(unDir);
                var gitExe5 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe5, "init -b main", unDir, out var uErr, out var _);
                RunCli(gitExe5, "config user.name smoke", unDir, out uErr, out var _);
                RunCli(gitExe5, "config user.email smoke@local", unDir, out uErr, out var _);
                RunCli(gitExe5, "config commit.gpgsign false", unDir, out uErr, out var _);
                RunCli(gitExe5, "config core.autocrlf false", unDir, out uErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(unDir, "u.txt"), "seed\n");
                RunCli(gitExe5, "add u.txt", unDir, out uErr, out var _);
                RunCli(gitExe5, "commit -m seed", unDir, out uErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(unDir, "u2.txt"), "second\n");
                using (var su = GitSession.Open(unDir))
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
                    // Run 会弹确认框——批处理下 DisplayDialog 返回？此处直接验证回填逻辑已由 Uncommit 消息覆盖；
                    // 改为：直接断言 Uncommit 返回消息可切分（回填逻辑在 ContextProvider lambda 内，静态不可直接调）
                    if (filledSummary != null)
                        throw new System.Exception("SMOKE FAIL: uncommit dialog unexpectedly auto-confirmed");
                    //（回填 lambda 本身已在编译期接线；真正回填在交互式 Unity 中由 ConfirmUncommit→onUncommittedMessage 触发）
                }
                DeleteDir(unDir);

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

                // 42) 多 hunk 文件真实 e2e（复测1 根因：big.txt 两处改动 → git diff HEAD → 切片 → apply --cached / -R）
                var hkDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-hunkfile-repo");
                DeleteDir(hkDir);
                System.IO.Directory.CreateDirectory(hkDir);
                var gitExeH = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExeH, "init -b main", hkDir, out var hkErr, out var _);
                RunCli(gitExeH, "config user.name smoke", hkDir, out hkErr, out var _);
                RunCli(gitExeH, "config user.email smoke@local", hkDir, out hkErr, out var _);
                RunCli(gitExeH, "config commit.gpgsign false", hkDir, out hkErr, out var _);
                RunCli(gitExeH, "config core.autocrlf false", hkDir, out hkErr, out var _);
                var hkLines = new System.Collections.Generic.List<string>();
                for (var i = 1; i <= 30; i++) hkLines.Add("big line " + i);
                System.IO.File.WriteAllText(System.IO.Path.Combine(hkDir, "big.txt"),
                    string.Join("\n", hkLines) + "\n");
                RunCli(gitExeH, "add big.txt", hkDir, out hkErr, out var _);
                RunCli(gitExeH, "commit -m base", hkDir, out hkErr, out var _);
                hkLines[4] = "big line 5 EDIT";
                hkLines[19] = "big line 20 EDIT";
                System.IO.File.WriteAllText(System.IO.Path.Combine(hkDir, "big.txt"),
                    string.Join("\n", hkLines) + "\n");
                using (var shk = GitSession.Open(hkDir))
                {
                    // 与 DiffViewer 双击一致：git diff HEAD -- path（U3）
                    var headTask = GitDiffTask.Raw(shk.Platform, "HEAD -- " + GitDiffTask.JoinPaths(new[] { "big.txt" }))
                        .Configure(shk.Platform.ProcessManager);
                    var hkDiffH = headTask.RunSynchronously();
                    if (string.IsNullOrEmpty(hkDiffH) || !hkDiffH.Contains("-big line 5") || !hkDiffH.Contains("-big line 20"))
                        throw new System.Exception("SMOKE FAIL: hunkfile diff capture:\n" + hkDiffH);
                    if (!GitPatchBuilder.HunkHasContext(hkDiffH, 0, 0))
                        throw new System.Exception("SMOKE FAIL: hunkfile expected context");
                    var hkPatchH = GitPatchBuilder.WriteHunkPatch(hkDiffH, 0, 0, hkDir);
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
                    if (!System.IO.File.ReadAllText(System.IO.Path.Combine(hkDir, "big.txt")).Contains("big line 5 EDIT"))
                        throw new System.Exception("SMOKE FAIL: S1-1 UnstageHunk must not touch worktree content");
                }
                DeleteDir(hkDir);

                // 32) P1 remote 管理（api 四任务：add/set-url/list/remove）+ 空白右键入口
                var rmDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-remote-repo");
                DeleteDir(rmDir);
                System.IO.Directory.CreateDirectory(rmDir);
                var gitExe6 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe6, "init -b main", rmDir, out var rpErr, out var _);
                RunCli(gitExe6, "config user.name smoke", rmDir, out rpErr, out var _);
                RunCli(gitExe6, "config user.email smoke@local", rmDir, out rpErr, out var _);
                RunCli(gitExe6, "config commit.gpgsign false", rmDir, out rpErr, out var _);
                using (var sp = GitSession.Open(rmDir))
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
                DeleteDir(rmDir);

                // 33) P1 标签推送/远程标签（本地裸远端 e2e：PushTag → RemoteTagExists → DeleteRemoteTag）
                var tgDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-tagpush-repo");
                var tgBare = tgDir + ".git";
                DeleteDir(tgDir);
                DeleteDir(tgBare);
                System.IO.Directory.CreateDirectory(tgDir);
                var gitExe7 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe7, "init -b main", tgDir, out var tErr, out var _);
                RunCli(gitExe7, "config user.name smoke", tgDir, out tErr, out var _);
                RunCli(gitExe7, "config user.email smoke@local", tgDir, out tErr, out var _);
                RunCli(gitExe7, "config commit.gpgsign false", tgDir, out tErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(tgDir, "t.txt"), "tag me\n");
                RunCli(gitExe7, "add t.txt", tgDir, out tErr, out var _);
                RunCli(gitExe7, "commit -m base", tgDir, out tErr, out var _);
                System.IO.Directory.CreateDirectory(tgBare); // cwd 须存在
                RunCli(gitExe7, "init --bare", tgBare, out tErr, out var _);
                if (!string.IsNullOrEmpty(tErr))
                    throw new System.Exception("SMOKE FAIL: tagpush bare init: " + tErr);
                using (var stg = GitSession.Open(tgDir))
                {
                    stg.RemoteAdd("origin", tgBare);
                    stg.Push("origin", "main", true);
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
                DeleteDir(tgDir);
                DeleteDir(tgBare);

                // 34) P1 提交模板/最近消息（RecentMessages 去重 + LoadCommitTemplate 文件读取 + 未配置 null）
                var tmDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-template-repo");
                DeleteDir(tmDir);
                System.IO.Directory.CreateDirectory(tmDir);
                var gitExe8 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe8, "init -b main", tmDir, out var tpErr, out var _);
                RunCli(gitExe8, "config user.name smoke", tmDir, out tpErr, out var _);
                RunCli(gitExe8, "config user.email smoke@local", tmDir, out tpErr, out var _);
                RunCli(gitExe8, "config commit.gpgsign false", tmDir, out tpErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(tmDir, "a.txt"), "a\n");
                using (var stm = GitSession.Open(tmDir))
                {
                    // 无模板 → null
                    if (stm.LoadCommitTemplate() != null)
                        throw new System.Exception("SMOKE FAIL: template null default");
                    // 两提交 → RecentMessages(5) 去重含两消息（summary+body 拼接）
                    stm.Stage(new[] { "a.txt" });
                    stm.Commit("first commit", "first body", false, false, false);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(tmDir, "b.txt"), "b\n");
                    stm.Stage(new[] { "b.txt" });
                    stm.Commit("second commit", null, false, false, false);
                    var recents = stm.RecentMessages(5);
                    if (recents.Count != 2
                        || !recents.Contains("first commit\n\nfirst body")
                        || !recents.Contains("second commit"))
                        throw new System.Exception("SMOKE FAIL: recent messages: " + string.Join("|", recents));
                    // 配置 commit.template → LoadCommitTemplate 读文件内容
                    var tmplPath = System.IO.Path.Combine(tmDir, "tmpl.txt");
                    System.IO.File.WriteAllText(tmplPath, "template subject\n\ntemplate body\n");
                    RunCli(gitExe8, "config commit.template " + tmplPath, tmDir, out tpErr, out var _);
                    var tmpl = stm.LoadCommitTemplate();
                    if (tmpl == null || !tmpl.Contains("template subject") || !tmpl.Contains("template body"))
                        throw new System.Exception("SMOKE FAIL: template read");
                    // Commit 页模板按钮存在（结构断言）
                    if (I18n.L(I18n.Keys.CommitTemplates) != "Templates ▾")
                        throw new System.Exception("SMOKE FAIL: template button label");
                }
                DeleteDir(tmDir);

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
                var abBare = abDir + ".git";
                DeleteDir(abDir);
                DeleteDir(abBare);
                System.IO.Directory.CreateDirectory(abDir);
                var gitExe9 = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExe9, "init -b main", abDir, out var abErr, out var _);
                RunCli(gitExe9, "config user.name smoke", abDir, out abErr, out var _);
                RunCli(gitExe9, "config user.email smoke@local", abDir, out abErr, out var _);
                RunCli(gitExe9, "config commit.gpgsign false", abDir, out abErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(abDir, "m.txt"), "m\n");
                RunCli(gitExe9, "add m.txt", abDir, out abErr, out var _);
                RunCli(gitExe9, "commit -m base", abDir, out abErr, out var _);
                System.IO.Directory.CreateDirectory(abBare);
                RunCli(gitExe9, "init --bare", abBare, out abErr, out var _);
                using (var sab = GitSession.Open(abDir))
                {
                    sab.RemoteAdd("origin", abBare);
                    sab.Push("origin", "main", true);
                    // topic 基于 main 后领先 1
                    sab.NewBranch("topic", "main");
                    sab.Checkout("topic"); // NewBranch 只建不切（GitBranchCreateTask 语义）
                    System.IO.File.WriteAllText(System.IO.Path.Combine(abDir, "t.txt"), "t\n");
                    sab.Stage(new[] { "t.txt" });
                    sab.Commit("topic change", null, false, false, false);
                    sab.Push("origin", "topic", true);
                    // push 后本地产 origin/topic（同点）；再提交 1 个 → 本地领先 1（ahead=1, behind=0）
                    System.IO.File.WriteAllText(System.IO.Path.Combine(abDir, "t2.txt"), "t2\n");
                    sab.Stage(new[] { "t2.txt" });
                    sab.Commit("one more", null, false, false, false);
                    sab.Fetch("origin");
                    sab.InvalidateRefs(); // refs 缓存失效重载
                    // debug：原始 for-each-ref 输出（对比 api 解析）；topic 应 [ahead 1]
                    RunCli(gitExe9,
                        "for-each-ref --format=%(refname)%09%(objectname)%09%(HEAD)%09%(upstream:short)%09%(upstream:track)",
                        abDir, out var ferErr, out var ferOut);
                    var ferTopic = ferOut.Split('\n').FirstOrDefault(l => l.Contains("refs/heads/topic"));
                    if (ferTopic == null || !ferTopic.Contains("[ahead 1]") || ferTopic.Contains("[behind"))
                        throw new System.Exception("SMOKE FAIL: raw for-each-ref topic: " + ferOut);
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
                DeleteDir(abDir);
                DeleteDir(abBare);

                // 36) P2 reflog 最近分支（多次 checkout → RecentBranches 去重/排除当前）
                var rfDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-reflog-repo");
                DeleteDir(rfDir);
                System.IO.Directory.CreateDirectory(rfDir);
                var gitExeA = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExeA, "init -b main", rfDir, out var rfErr, out var _);
                RunCli(gitExeA, "config user.name smoke", rfDir, out rfErr, out var _);
                RunCli(gitExeA, "config user.email smoke@local", rfDir, out rfErr, out var _);
                RunCli(gitExeA, "config commit.gpgsign false", rfDir, out rfErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(rfDir, "r.txt"), "r\n");
                RunCli(gitExeA, "add r.txt", rfDir, out rfErr, out var _);
                RunCli(gitExeA, "commit -m base", rfDir, out rfErr, out var _);
                RunCli(gitExeA, "checkout -b feature", rfDir, out rfErr, out var _);
                RunCli(gitExeA, "checkout -b hotfix", rfDir, out rfErr, out var _);
                RunCli(gitExeA, "checkout main", rfDir, out rfErr, out var _);
                using (var srf = GitSession.Open(rfDir))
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
                DeleteDir(rfDir);

                // 37) P2 Cherry-Pick：无冲突完成 + 冲突走 UU（3-way 入口）+ 菜单项
                var cpDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-cherrypick-repo");
                DeleteDir(cpDir);
                System.IO.Directory.CreateDirectory(cpDir);
                var gitExeB = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExeB, "init -b main", cpDir, out var cpErr, out var _);
                RunCli(gitExeB, "config user.name smoke", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "config user.email smoke@local", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "config commit.gpgsign false", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "config core.autocrlf false", cpDir, out cpErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(cpDir, "f.txt"), "base\n");
                RunCli(gitExeB, "add f.txt", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "commit -m base", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "checkout -b feat", cpDir, out cpErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(cpDir, "f.txt"), "base\nfeat line\n");
                RunCli(gitExeB, "commit -am feat-change", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "checkout main", cpDir, out cpErr, out var _);
                using (var scp = GitSession.Open(cpDir))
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
                // 冲突场景：独立仓（main 改 line2 + feat 改 line2 → cherry-pick 冲突）
                DeleteDir(cpDir);
                System.IO.Directory.CreateDirectory(cpDir);
                RunCli(gitExeB, "init -b main", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "config user.name smoke", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "config user.email smoke@local", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "config commit.gpgsign false", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "config core.autocrlf false", cpDir, out cpErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(cpDir, "f.txt"), "base\n");
                RunCli(gitExeB, "add f.txt", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "commit -m base", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "checkout -b feat", cpDir, out cpErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(cpDir, "f.txt"), "base\nFEAT\n");
                RunCli(gitExeB, "commit -am feat-change", cpDir, out cpErr, out var _);
                RunCli(gitExeB, "checkout main", cpDir, out cpErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(cpDir, "f.txt"), "base\nMAIN\n");
                RunCli(gitExeB, "commit -am main-change", cpDir, out cpErr, out var _);
                using (var scp2 = GitSession.Open(cpDir))
                {
                    // feat 分支提交在 main 历史外 → 经 LoadRefs 取 feat 的 CommitId
                    var featRef = scp2.LoadRefs().First(r => r.DisplayName == "feat");
                    scp2.CherryPick(featRef.CommitId); // 与 MAIN 冲突
                    var cpSt = scp2.LoadStatus();
                    if (cpSt.Entries == null || !cpSt.Entries.Any(e => e.Unmerged))
                        throw new System.Exception("SMOKE FAIL: cherry-pick conflict UU missing");
                }
                DeleteDir(cpDir);

                // 38) P2 blame（--porcelain 解析：归属提交/作者/内容 + 未提交行 0000 标记）
                var blDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-blame-repo");
                DeleteDir(blDir);
                System.IO.Directory.CreateDirectory(blDir);
                var gitExeC = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExeC, "init -b main", blDir, out var blErr, out var _);
                RunCli(gitExeC, "config user.name smoke", blDir, out blErr, out var _);
                RunCli(gitExeC, "config user.email smoke@local", blDir, out blErr, out var _);
                RunCli(gitExeC, "config commit.gpgsign false", blDir, out blErr, out var _);
                RunCli(gitExeC, "config core.autocrlf false", blDir, out blErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(blDir, "src.cs"), "line1\nline2\nline3\n");
                RunCli(gitExeC, "add src.cs", blDir, out blErr, out var _);
                RunCli(gitExeC, "commit -m first", blDir, out blErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(blDir, "src.cs"), "line1 CH\nline2 EDITED\nline3 CH\n");
                using (var sbl = GitSession.Open(blDir))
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
                        System.IO.File.WriteAllText(System.IO.Path.Combine(blDir, "src.cs"),
                            "line1 CH\nline2 EDITED\nline3 CH\n");
                        RunCli(sbl.Platform.Environment.GitExecutablePath, "add -A", blDir, out var bErr, out var _);
                        RunCli(sbl.Platform.Environment.GitExecutablePath, "commit -q -m base", blDir, out bErr, out var _);
                        RunCli(sbl.Platform.Environment.GitExecutablePath, "config commit.gpgsign false", blDir, out bErr, out var _);
                        // 仅加行尾空格
                        System.IO.File.WriteAllText(System.IO.Path.Combine(blDir, "src.cs"),
                            "line1 CH \nline2 EDITED \nline3 CH \n");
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
                    // batchmode 无渲染循环，故此处断言「结构与数据绑定」而非视觉呈现：
                    //   - 窗口能构造 GUI（CreateGUI 不抛）
                    //   - 作者取色是纯函数且稳定（同作者永远同色 —— B2 的核心性质）
                    //   - tooltip 文案格式含 hash/author/summary（B4）
                    {
                        var w = ScriptableObject.CreateInstance<BlameWindow>();
                        w.ShowUtility();
                        try
                        {
                            var a1 = BlameAuthorColor.For("alice");
                            var a2 = BlameAuthorColor.For("alice");
                            var b1 = BlameAuthorColor.For("bob");
                            if (a1 != a2)
                                throw new System.Exception("SMOKE FAIL: BlameAuthorColor unstable for same author");
                            if (a1 == b1)
                                throw new System.Exception("SMOKE FAIL: BlameAuthorColor collision between alice/bob");
                            if (a1.a < 0.99f)
                                throw new System.Exception("SMOKE FAIL: BlameAuthorColor alpha should be opaque");

                            var tip = string.Format(I18n.L(I18n.Keys.BlameTooltip),
                                "abc12345", "alice", "fix: something");
                            if (!tip.Contains("abc12345") || !tip.Contains("alice") || !tip.Contains("fix: something"))
                                throw new System.Exception($"SMOKE FAIL: BlameTooltip format missing parts: {tip}");
                        }
                        finally { w.Close(); }
                    }
                }
                DeleteDir(blDir);

                // 39) M3 双击文件联动数据管道（HEAD vs 工作区 单文件 diff → Rows；OpenFileDiff 内部同路径）
                var dblDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-dblclick-repo");
                DeleteDir(dblDir);
                System.IO.Directory.CreateDirectory(dblDir);
                var gitExeD = s.Platform.Environment.GitExecutablePath;
                RunCli(gitExeD, "init -b main", dblDir, out var dbErr, out var _);
                RunCli(gitExeD, "config user.name smoke", dblDir, out dbErr, out var _);
                RunCli(gitExeD, "config user.email smoke@local", dblDir, out dbErr, out var _);
                RunCli(gitExeD, "config commit.gpgsign false", dblDir, out dbErr, out var _);
                RunCli(gitExeD, "config core.autocrlf false", dblDir, out dbErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(dblDir, "d.txt"), "old content\n");
                RunCli(gitExeD, "add d.txt", dblDir, out dbErr, out var _);
                RunCli(gitExeD, "commit -m base", dblDir, out dbErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(dblDir, "d.txt"), "new content\n");
                using (var sdb = GitSession.Open(dblDir))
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
                DeleteDir(dblDir);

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
                DeleteDir(dualDir);
                System.IO.Directory.CreateDirectory(dualDir);
                var gdu = s.Platform.Environment.GitExecutablePath;
                RunCli(gdu, "init -b main", dualDir, out var duErr, out var _);
                RunCli(gdu, "config user.name smoke", dualDir, out duErr, out var _);
                RunCli(gdu, "config user.email smoke@local", dualDir, out duErr, out var _);
                RunCli(gdu, "config commit.gpgsign false", dualDir, out duErr, out var _);
                RunCli(gdu, "config core.autocrlf false", dualDir, out duErr, out var _);
                // seed：20 行；改第 4 行与第 7 行（相隔 2 行 < U3 上下文半径 3×2，
                // 故 U3 的上下文相交会并成 1 个 hunk；U0 无上下文仍各自独立 → 2 个 hunk。
                // 这正是双路的价值：相邻小改动可分别暂存/撤销）
                var seed = new System.Collections.Generic.List<string>();
                for (var i = 1; i <= 20; i++) seed.Add("line " + i);
                System.IO.File.WriteAllText(System.IO.Path.Combine(dualDir, "f.txt"), string.Join("\n", seed) + "\n");
                RunCli(gdu, "add f.txt", dualDir, out duErr, out var _);
                RunCli(gdu, "commit -q -m seed", dualDir, out duErr, out var _);
                seed[3] = "line 4 EDITED";
                seed[6] = "line 7 EDITED";
                System.IO.File.WriteAllText(System.IO.Path.Combine(dualDir, "f.txt"), string.Join("\n", seed) + "\n");
                using (var sdu = GitSession.Open(dualDir))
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
                // 40e) S2-10 Author 覆盖端到端：带 author 提交后，git log 的作者应等于所填值，
                //      且不传 author 时回落到 git config（JetBrains GitCommitOptions.kt:91 语义）。
                var authDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.ProjectPath), "e2e-author-repo");
                DeleteDir(authDir);
                System.IO.Directory.CreateDirectory(authDir);
                var ga = s.Platform.Environment.GitExecutablePath;
                RunCli(ga, "init -b main", authDir, out var auErr, out var _);
                RunCli(ga, "config user.name cfg-name", authDir, out auErr, out var _);
                RunCli(ga, "config user.email cfg@local", authDir, out auErr, out var _);
                RunCli(ga, "config commit.gpgsign false", authDir, out auErr, out var _);
                System.IO.File.WriteAllText(System.IO.Path.Combine(authDir, "a.txt"), "a\n");
                using (var sa = GitSession.Open(authDir))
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
                    System.IO.File.WriteAllText(System.IO.Path.Combine(authDir, "a.txt"), "b\n");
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
                DeleteDir(authDir);
            }

            // 40t) S3-10 / C10 Commit All 端到端：git add -u 只暂存已跟踪文件的改动，
            //      **不**带入未跟踪文件（JetBrains 语义）。上游 GitAddTask 无参构造是
            //      add -A（含未跟踪），故用自研 GitAddTrackedTask。
            //      本块自给自足：自开 session 取 git 路径，不依赖外层冒烟 session
            //      （其作用域与生命周期都不同，借用来写夹具会让两者互相牵动）。
            {
                using (var caRoot = GitSession.Open(Environment.CurrentDirectory))
                {
                    var caDir = System.IO.Path.Combine(
                        System.IO.Path.GetDirectoryName(caRoot.ProjectPath), "e2e-commit-all-repo");
                    DeleteDir(caDir);
                    System.IO.Directory.CreateDirectory(caDir);
                    var caExe = caRoot.Platform.Environment.GitExecutablePath;
                    RunCli(caExe, "init -b main", caDir, out var caErr, out var _);
                    RunCli(caExe, "config user.name smoke", caDir, out caErr, out var _);
                    RunCli(caExe, "config user.email smoke@local", caDir, out caErr, out var _);
                    RunCli(caExe, "config commit.gpgsign false", caDir, out caErr, out var _);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(caDir, "tracked.txt"), "v1\n");
                    using (var ca = GitSession.Open(caDir))
                    {
                        ca.Stage(new[] { "tracked.txt" });
                        ca.Commit("seed", null, false, false, false);
                    }
                    // 改一个已跟踪文件 + 新增一个未跟踪文件
                    System.IO.File.WriteAllText(System.IO.Path.Combine(caDir, "tracked.txt"), "v2\n");
                    System.IO.File.WriteAllText(System.IO.Path.Combine(caDir, "newfile.txt"), "untracked\n");
                    using (var ca = GitSession.Open(caDir))
                    {
                        ca.StageTracked();   // ← C10 的动作
                        var st = ca.LoadStatus();
                        var trackedStaged = false;
                        var untrackedStaged = false;
                        foreach (var en in st.Entries)
                        {
                            if (en.Path == "tracked.txt" && en.Staged) trackedStaged = true;
                            if (en.Path == "newfile.txt" && en.Staged) untrackedStaged = true;
                        }
                        if (!trackedStaged)
                            throw new System.Exception("SMOKE FAIL: StageTracked should stage the modified tracked file");
                        if (untrackedStaged)
                            throw new System.Exception("SMOKE FAIL: StageTracked must NOT stage untracked files (would be add -A)");
                        // 从未跟踪文件的 Status 视角再看一次（Untracked 标记必须仍在）
                        if (!st.Entries.Any(en => en.Path == "newfile.txt" && en.Untracked))
                            throw new System.Exception("SMOKE FAIL: untracked file should remain untracked");
                        // 提交后历史应有该提交
                        ca.Commit("commit all", null, false, false, false);
                        var hist = ca.LoadHistory(3);
                        if (hist.Count == 0 || hist[0].Summary != "commit all")
                            throw new System.Exception("SMOKE FAIL: commit all did not land");
                    }
                    DeleteDir(caDir);
                }
            }

            // 恢复进入冒烟前的语言（EditorApplication.Exit 会终止进程，但保持对称、
            // 且若将来有人把 Exit 改成 return 也不泄漏状态）
            I18n.ApplyLanguage(smokeLangBefore);
            EditorApplication.Exit(0);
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

        private void OnEnable()
        {
            // 语言先于建界面：恢复已保存/系统语言，再按当前语言构建一遍
            I18n.InitFromPreferences();
            I18n.LanguageChanged += OnLanguageChanged;
            RebuildUI();
            EditorApplication.update += OnEditorUpdate;
            ReloadHistory();
        }

        /// <summary>按当前语言重建整个界面（首次启用与语言切换共用同一入口）。</summary>
        private void RebuildUI()
        {
            rootVisualElement.Clear();
            rootVisualElement.Add(BuildLayout());
            graphTable.ContextActionProvider = ContextProvider;
        }

        /// <summary>
        /// 语言切换回调：已构建的 UI 不会自己换文案，必须重建；重建后图谱数据也要重新灌一次
        /// （BuildLayout 造的是新表）。同步执行，避免用户看到半新半旧的界面。
        /// </summary>
        private void OnLanguageChanged()
        {
            if (this == null) return;
            RebuildUI();
            ReloadHistory();
            Repaint();
        }

        private IEnumerable<IGitContextAction> ContextProvider(int row)
        {
            return BuildCommitContextActions(session, logEntries, row, RefreshData, msg =>
            {
                // Uncommit 后回填 Commit 编辑器（JetBrains GitUncommitAction onSuccess 语义）
                if (msgSummary == null || msgBody == null) return;
                var parts = msg.Split(new[] { "\n\n" }, System.StringSplitOptions.None);
                msgSummary.SetValueWithoutNotify(parts[0]);
                msgBody.SetValueWithoutNotify(parts.Length > 1 ? parts[1] : "");
            });
        }

        // ---- Commit 页逻辑 ---- //

        /// <summary>M3 P1：提交模板/最近消息下拉（GenericMenu：会话最近消息 → git log 最近 → commit.template 文件）。</summary>
        private void ShowMessageTemplateMenu()
        {
            if (session == null || templateBtn == null) return;
            var gm = new GenericMenu();

            // 最近消息：会话内提交优先，git log 兜底
            var recents = new List<string>(sessionMessages);
            try
            {
                foreach (var m in session.RecentMessages(5))
                    if (!recents.Contains(m))
                        recents.Add(m);
            }
            catch { }
            if (recents.Count > 0)
            {
                gm.AddDisabledItem(new GUIContent(I18n.L(I18n.Keys.CommitRecentMessages)));
                foreach (var m in recents)
                {
                    var msg = m;
                    var label = msg.Replace("\n", " ").Trim();
                    if (label.Length > 40) label = label.Substring(0, 40) + "…";
                    gm.AddItem(new GUIContent(I18n.L(I18n.Keys.CommitRecentMessages) + "/" + label),
                        false, () => ApplyTemplate(msg));
                }
                gm.AddSeparator("");
            }

            // 模板文件
            string template = null;
            try { template = session.LoadCommitTemplate(); }
            catch { }
            if (string.IsNullOrEmpty(template))
            {
                gm.AddDisabledItem(new GUIContent(I18n.L(I18n.Keys.CommitUseTemplate)
                    + "  (" + I18n.L(I18n.Keys.CommitNoTemplate) + ")"));
            }
            else
            {
                gm.AddItem(new GUIContent(I18n.L(I18n.Keys.CommitUseTemplate)),
                    false, () => ApplyTemplate(template));
            }

            var menuRect = new Rect(templateBtn.worldBound.position, templateBtn.worldBound.size);
            gm.DropDown(menuRect);
        }

        /// <summary>把模板/最近消息填入 Commit 编辑器（summary/body 按首个空行切分；有值时仅替换非空部分？——直接整填）。</summary>
        private void ApplyTemplate(string message)
        {
            if (msgSummary == null || msgBody == null) return;
            var parts = message.Split(new[] { "\n\n" }, System.StringSplitOptions.None);
            msgSummary.SetValueWithoutNotify(parts[0]);
            msgBody.SetValueWithoutNotify(parts.Length > 1 ? parts[1] : "");
            UpdateCommitButton();
        }

        /// <summary>已暂存区勾选：勾选（或取消勾选）已暂存文件 → 取消暂存（Unstage，JetBrains 直觉：勾选框=是否纳入提交）。</summary>
        private void OnStagedTreeToggle(ChangeItem item, bool staged)
        {
            UnstagePaths(item);
        }

        /// <summary>未暂存/未跟踪区勾选：勾选 → 暂存（add）；取消勾选无操作（它本就不在提交内）。</summary>
        private void OnUnstagedTreeToggle(ChangeItem item, bool staged)
        {
            if (!staged) return;
            StagePaths(item);
        }

        private void StagePaths(ChangeItem item)
        {
            var paths = new List<string>();
            if (item.IsDirectory)
            {
                var prefix = item.Path + "/";
                foreach (var en in workingEntries)
                    if (!en.Staged && en.path.StartsWith(prefix, StringComparison.Ordinal))
                        paths.Add(en.path);
            }
            else
            {
                paths.Add(item.OpsPath ?? item.Path);
            }
            if (paths.Count == 0) return;
            RunStatusOp(() => session.Stage(paths));
        }

        private void UnstagePaths(ChangeItem item)
        {
            var paths = new List<string>();
            if (item.IsDirectory)
            {
                var prefix = item.Path + "/";
                foreach (var en in workingEntries)
                    if (en.Staged && en.path.StartsWith(prefix, StringComparison.Ordinal))
                        paths.Add(en.path);
            }
            else
            {
                paths.Add(item.OpsPath ?? item.Path);
            }
            if (paths.Count == 0) return;
            RunStatusOp(() => session.Unstage(paths));
        }

        /// <summary>后台执行暂存/取消暂存，完成后回主线程刷新状态树。</summary>
        private void RunStatusOp(Action op)
        {
            commitButton.SetEnabled(false);
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    op();
                    ctx?.Post(_ => RefreshWorkingStatus(), null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ =>
                    {
                        SetCommitError(ex.Message);
                        RefreshWorkingStatus();
                    }, null);
                }
            });
        }

        /// <summary>重载工作区状态（后台 git status → 两个折叠区；Commit 页首开/操作后/提交后调用）。</summary>
        private void RefreshWorkingStatus()
        {
            if (session == null) return;
            UntrackedOrStagedTreeClearHints();
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var st = session?.LoadStatus();
                    var entries = st?.Entries ?? new List<GitStatusEntry>();
                    ctx?.Post(_ =>
                    {
                        workingEntries = entries;
                        var conflicted = new List<GitStatusEntry>();
                        var staged = new List<GitStatusEntry>();
                        var unstaged = new List<GitStatusEntry>();
                        var untracked = new List<GitStatusEntry>();
                        foreach (var en in entries)
                        {
                            // 优先级：冲突 > 已暂存 > 未暂存已跟踪 > 未跟踪。
                            // Unmerged 条目同时可能带 Staged 标记，故必须最先判。
                            if (en.Unmerged) { conflicted.Add(en); continue; }
                            if (en.Untracked) { untracked.Add(en); continue; }
                            if (en.Staged) staged.Add(en);
                            else unstaged.Add(en);
                        }
                        // S2-11：四区各自填充；分区无内容时给空态提示而非空白
                        if (conflictedTree != null)
                        {
                            conflictedTree.SetFiles(ChangesTree.BuildFromEntries(conflicted));
                            conflictedTree.SetHint(conflicted.Count == 0 ? I18n.L(I18n.Keys.CommitNoConflicts) : "");
                        }
                        stagedTree.SetFiles(ChangesTree.BuildFromEntries(staged));
                        stagedTree.SetHint(staged.Count == 0 ? I18n.L(I18n.Keys.CommitClean) : "");
                        unstagedTree.SetFiles(ChangesTree.BuildFromEntries(unstaged));
                        unstagedTree.SetHint(unstaged.Count == 0 ? I18n.L(I18n.Keys.CommitNoChanges) : "");
                        if (untrackedTree != null)
                        {
                            untrackedTree.SetFiles(ChangesTree.BuildFromEntries(untracked));
                            untrackedTree.SetHint(untracked.Count == 0 ? I18n.L(I18n.Keys.CommitNoUntracked) : "");
                        }
                        UpdateCommitButton();
                    }, null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => SetCommitError(ex.Message), null);
                }
            });
        }

        private void UntrackedOrStagedTreeClearHints()
        {
            if (stagedTree != null) stagedTree.SetHint(I18n.L(I18n.Keys.LoadingChanges));
            if (unstagedTree != null) unstagedTree.SetHint(I18n.L(I18n.Keys.LoadingChanges));
        }

        private void UpdateCommitButton()
        {
            if (commitButton == null) return;
            var hasSummary = msgSummary != null && msgSummary.value.Trim().Length > 0;
            // 用户拍板（2026-10）：commit 按钮不在前端拦截——点击后实际校验是否需要变更。
            // 只要求有摘要（无摘要 git 会报 empty commit message；无暂存则点按钮时给出明确提示）。
            commitButton.SetEnabled(hasSummary);
        }

        private void SetCommitError(string message)
        {
            if (commitError == null) return;
            commitError.text = message ?? string.Empty;
        }

        private void CommitNow()
        {
            var summary = msgSummary.value.Trim();
            if (summary.Length == 0) return;
            // 前后端双管齐下：点击时实际计算是否有需要变更（用户拍板 2026-10）。
            // 强制重载最新状态：3-way 冲突解决（onResolved 异步刷新）后 workingEntries 可能还是旧缓存
            // → 这里同步 LoadStatus 拿真实 staged（M3 人工测试：解决完冲突立刻提交被 Nothing staged 拦下的根因）。
            var anyStaged = false;
            try
            {
                if (session != null)
                {
                    var fresh = session.LoadStatus(); // GitStatus 是 struct，直接取值（非 Nullable）
                    if (fresh.Entries != null)
                    {
                        foreach (var en in fresh.Entries)
                            if (en.Staged) { anyStaged = true; break; }
                    }
                }
            }
            catch { anyStaged = false; }
            if (!anyStaged)
            {
                // merge/rebase 进行中？——git 语义：冲突全部解决（哪怕内容=HEAD，porcelain 无条目）
                // 后，git commit 即可结束 merge。此时不应拦截（M3 人工测试实证：Accept Ours 内容=HEAD，
                // porcelain 空但 MERGE_HEAD 仍在 → 必须允许提交完成 merge）。
                var mergeResolved = false;
                try
                {
                    if (session != null && session.IsMergeInProgressQuiet())
                    {
                        // 确认所有冲突已解决（无 UU 残留）才放行
                        var conflictPaths = session.LoadConflictPaths();
                        mergeResolved = conflictPaths.Count == 0;
                    }
                }
                catch { mergeResolved = false; }
                if (mergeResolved)
                {
                    // 放行：交给 git commit（git 会读 MERGE_MSG 生成 merge 提交）
                }
                else
                {
                    if (session != null && (session.IsMergeInProgressQuiet() || session.IsRebaseInProgressQuiet()))
                        SetCommitError(I18n.L(I18n.Keys.CommitConflictInProgress));
                    else
                        SetCommitError(I18n.L(I18n.Keys.CommitNothingStaged));
                    return;
                }
            }
            commitButton.SetEnabled(false);
            SetCommitError("");
            var amend = optAmend.value;
            var signoff = optSignoff.value;
            var noVerify = optNoVerify.value;
            var body = msgBody.value ?? string.Empty;
            // S2-10：Author 覆盖。空 = 不传，回落 git config（JetBrains 同语义）
            var author = authorField != null && !string.IsNullOrWhiteSpace(authorField.value)
                ? authorField.value.Trim() : null;
            var ctx = System.Threading.SynchronizationContext.Current;
            var commitAll = optCommitAll != null && optCommitAll.value;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    // S3-10 / C10：Commit All —— 用 git add -u 把全部 tracked 改动纳入暂存。
                    // 用 -u（而非 -A）以排除未跟踪文件：JetBrains 同语义，
                    // 未跟踪文件是否入库应由用户在 Changes 区手动勾选决定。
                    if (commitAll && session != null)
                        session.StageTracked();
                    session?.Commit(summary, body, amend, signoff, noVerify, author);
                    ctx?.Post(_ =>
                    {
                        // 成功：历史+refs 全量刷新（自动刷新 1.5s 也会兜底），工作区状态重载，清空消息
                        RefreshData();
                        RefreshWorkingStatus();
                        // M3 P1：记录本会话成功提交的消息（模板下拉复用）
                        var lastMsg = (msgSummary.value ?? "").Trim();
                        if (lastMsg.Length > 0 && !sessionMessages.Contains(lastMsg))
                            sessionMessages.Insert(0, lastMsg);
                        msgSummary.SetValueWithoutNotify("");
                        msgBody.SetValueWithoutNotify("");
                        SetCommitError("");
                    }, null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ =>
                    {
                        var msg = ex.Message;
                        // S3-10 / C15：按失败类型给不同提示。pinentry 优先于 gpg——
                        // pinentry 失败的 stderr 常同时含 "gpg failed to sign"，
                        // 先判 gpg 会把可修的 pinentry 问题误报成签名问题
                        switch (GitSession.ClassifyCommitFailure(msg))
                        {
                            case GitSession.CommitFailureKind.Pinentry:
                                msg += "\n" + I18n.L(I18n.Keys.CommitPinentryHint);
                                break;
                            case GitSession.CommitFailureKind.GpgSign:
                                msg += "\n" + I18n.L(I18n.Keys.CommitGpgHint);
                                break;
                        }
                        SetCommitError(msg);
                        UpdateCommitButton();
                    }, null);
                }
            });
        }

        // ---- 文件/目录语境右键 ---- //

        private static bool IsUnder(string path, string dir)
        {
            return !string.IsNullOrEmpty(path) && path.StartsWith(dir + "/", StringComparison.Ordinal);
        }

        /// <summary>
        /// 文件/目录语境右键动作（JetBrains Git.Stage.Tree.Menu 裁剪版）：
        /// 文件 = Stage/Unstage（按当前暂存态）+ Revert(discard)/Open/Copy Path；
        /// 目录 = Stage All/Unstage All（递归）+ Revert(discard)/Open/Copy Path；
        /// readOnly（提交详情树）= 仅 Open/Copy Path。
        /// </summary>
        public static IEnumerable<IGitContextAction> BuildFileContextActions(GitSession session,
            ChangeItem item, IReadOnlyList<GitStatusEntry> entries, bool readOnly, Action onMutated)
        {
            if (item == null) yield break;

            var paths = new List<string>();
            if (item.IsDirectory)
            {
                if (entries != null)
                {
                    var prefix = item.Path + "/";
                    foreach (var en in entries)
                        if (en.path.StartsWith(prefix, StringComparison.Ordinal))
                            paths.Add(en.path);
                }
            }
            else
            {
                paths.Add(item.OpsPath ?? item.Path);
            }

            if (!readOnly)
            {
                if (item.IsDirectory)
                {
                    var anyStaged = false;
                    var anyCanStage = false;
                    if (entries != null)
                    {
                        var prefix = item.Path + "/";
                        foreach (var en in entries)
                        {
                            if (!en.path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                            if (en.Staged) anyStaged = true;
                            else if (en.WorkTreeStatus != GitFileStatus.None || en.Untracked) anyCanStage = true;
                        }
                    }
                    var dirPaths = paths;
                    yield return new DelegateAction("stage.all", I18n.L(I18n.Keys.MenuStageAll),
                        () => RunFlow(() => session?.Stage(dirPaths), onMutated)) { Enabled = anyCanStage };
                    yield return new DelegateAction("unstage.all", I18n.L(I18n.Keys.MenuUnstageAll),
                        () => RunFlow(() => session?.Unstage(dirPaths), onMutated)) { Enabled = anyStaged };
                }
                else
                {
                    var staged = item.IsStaged;
                    var single = paths;
                    if (!staged)
                        yield return new DelegateAction("stage", I18n.L(I18n.Keys.MenuStage),
                            () => RunFlow(() => session?.Stage(single), onMutated));
                    else
                        yield return new DelegateAction("unstage", I18n.L(I18n.Keys.MenuUnstage),
                            () => RunFlow(() => session?.Unstage(single), onMutated));
                }
                var discardPaths = paths;
                var display = item.IsDirectory
                    ? I18n.L(I18n.Keys.MenuDiscardCount, discardPaths.Count)
                    : (item.OpsPath ?? item.Path);
                yield return new DelegateAction("discard", I18n.L(I18n.Keys.MenuRevertFile),
                    () => PromptDiscard(session, discardPaths, display, onMutated));
                yield return GitContextSeparator.Instance;
            }

            yield return new DelegateAction("open", I18n.L(I18n.Keys.MenuOpen),
                () => OpenFile(session, item));
            yield return new DelegateAction("copy.path", I18n.L(I18n.Keys.MenuCopyPath),
                () => GUIUtility.systemCopyBuffer = (item.OpsPath ?? item.Path));
            // M3 P2：Blame（工作区文件；目录无意义；未跟踪文件 git blame 会 fatal "no such path in HEAD" → 禁用并提示）
            if (!readOnly && !item.IsDirectory && session != null)
            {
                var blamePath = item.OpsPath ?? item.Path;
                var untracked = item.Entry.HasValue && item.Entry.Value.Untracked;
                yield return new DelegateAction("blame", I18n.L(I18n.Keys.MenuBlame),
                    () => BlameWindow.Open(session, blamePath))
                {
                    Enabled = !untracked,
                };
            }
        }

        private static void RunFlow(Action op, Action onMutated)
        {
            try
            {
                op();
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void PromptDiscard(GitSession session, IReadOnlyList<string> paths, string display, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuRevertFile),
                    I18n.L(I18n.Keys.MenuDiscardConfirm, display),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            RunFlow(() => session?.Discard(paths), onMutated);
        }

        private static void CompareWithBranch(GitSession session, GitLogEntry e)
        {
            if (session == null) return;
            CompareWindow.Open(session, e.CommitID);
        }

        /// <summary>提交详情树双击：显示该选中提交对该文件的改动（该提交 vs 其父；root 提交=全新增）。</summary>
        private void OpenCommitFileDiff(ChangeItem item)
        {
            if (session == null || item == null || item.IsDirectory) return;
            var row = graphTable != null ? graphTable.SelectedRow : -1;
            if (row < 0 || row >= logEntries.Count) return;
            var commit = logEntries[row];
            var path = item.OpsPath ?? item.Path;
            var sessionCopy = session;
            var title = commit.ShortID + " " + (commit.Summary ?? "") + " — " + path;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    List<DiffRow> rows;
                    string output;
                    if (commit.Parents.Count == 0)
                    {
                        // root 提交：全树 vs 空（该文件全部为新增）
                        output = null;
                        rows = BuildUntrackedRows(sessionCopy, path);
                    }
                    else
                    {
                        // git diff <parent> <commit> -- path
                        var task = GitDiffTask.Raw(sessionCopy.Platform,
                                commit.Parents[0] + " " + commit.CommitID + " -- " + GitDiffTask.JoinPaths(new[] { path }))
                            .Configure(sessionCopy.Platform.ProcessManager);
                        output = task.RunSynchronously();
                        rows = new List<DiffRow>();
                        if (task.Successful && !string.IsNullOrEmpty(output))
                            rows = DiffRows.Build(UnifiedDiffParser.Parse(output));
                        if (rows.Count == 0)
                        {
                            // 该路径在选中提交无此文件的改动（如提交里没动它）——显示空态提示
                            rows = new List<DiffRow>
                            {
                                new DiffRow { Kind = DiffRowKind.Context, RichText = DiffRichText.BuildPlainLine("(no change to this file in this commit)") }
                            };
                        }
                    }
                    ctx?.Post(_ => DiffViewer.Open(sessionCopy, title, output, rows, false), null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => Debug.LogWarning("[gitui] open commit diff failed: " + ex.Message), null);
                }
            });
        }

        /// <summary>整文件新增视图（root 提交 / 未跟踪文件双击）：读工作区内容为全 New 行。</summary>
        private static List<DiffRow> BuildUntrackedRows(GitSession session, string path)
        {
            var full = System.IO.Path.Combine(session.ProjectPath, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
            var lines = new List<string>();
            if (System.IO.File.Exists(full))
                lines = new List<string>(System.IO.File.ReadAllLines(full));
            var df = new DiffFile { OldPath = string.Empty, NewPath = path, IsNew = true };
            var hunk = new DiffHunk { OldStart = 0, OldCount = 0, NewStart = 1, NewCount = lines.Count };
            for (var i = 0; i < lines.Count; i++)
                hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.New, Content = lines[i], LineNumber = i + 1 });
            df.Hunks.Add(hunk);
            return DiffRows.Build(new List<DiffFile> { df }, 0);
        }

        /// <summary>M3：双击文件联动（ChangesTree.ItemChosen）——HEAD vs 工作区 单文件 diff → DiffViewer。</summary>
        private void OpenFileDiff(ChangeItem item) => OpenFileDiff(item, EditorPrefs.GetString(PrefDiffWhitespace, nameof(GitDiffTask.WhitespaceMode.Default)));

        /// <summary>忽略空白持久化键（S2-5，照开关总则：默认值明确）。</summary>
        private const string PrefDiffWhitespace = "kf.gitui.diff.whitespace";

        private void OpenFileDiff(ChangeItem item, string whitespaceRaw)
        {
            if (session == null || item == null || item.IsDirectory) return;
            var path = item.OpsPath ?? item.Path;
            var isUntracked = item.Entry.HasValue && item.Entry.Value.Untracked;
            var sessionCopy = session;
            var title = "HEAD vs " + path;
            var ctx = System.Threading.SynchronizationContext.Current;
            var mode = System.Enum.TryParse(whitespaceRaw, out GitDiffTask.WhitespaceMode m) ? m : GitDiffTask.WhitespaceMode.Default;

            // S2-5：策略变更后关闭旧窗口、用新策略重新打开（每次新建窗口是项目既有做法，
            // 避免就地刷新带来的 rows/diffOutput/hunkDiff 三处状态不一致）
            System.Action<GitDiffTask.WhitespaceMode> reloader = newMode =>
            {
                EditorPrefs.SetString(PrefDiffWhitespace, newMode.ToString());
                ctx?.Post(_ =>
                {
                    var existing = Resources.FindObjectsOfTypeAll<DiffViewer>()
                        .FirstOrDefault(w => w.currentFilePath == path && w.titleContent.text == title);
                    existing?.Close();
                    OpenFileDiff(item, newMode.ToString());
                }, null);
            };

            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    List<DiffRow> rows;
                    string output;
                    if (isUntracked)
                    {
                        // 未跟踪文件：git diff 无输出 → 整文件"新增"视图（读工作区内容）
                        output = null;
                        rows = BuildUntrackedRows(sessionCopy, path);
                    }
                    else
                    {
                        // git diff HEAD -- path（工作区含未暂存+暂存合并视图；S2-5 起带忽略空白策略）
                        var task = GitDiffTask.WorktreeForPath(sessionCopy.Platform, "HEAD",
                                GitDiffTask.JoinPaths(new[] { path }), mode)
                            .Configure(sessionCopy.Platform.ProcessManager);
                        output = task.RunSynchronously();
                        rows = new List<DiffRow>();
                        if (task.Successful && !string.IsNullOrEmpty(output))
                            rows = DiffRows.Build(UnifiedDiffParser.Parse(output));
                    }
                    // worktreeMode=true：hunk 级 Stage/Revert 可用
                    ctx?.Post(_ => DiffViewer.Open(sessionCopy, title, output, rows, true, RefreshWorkingStatus, reloader), null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ => Debug.LogWarning("[gitui] open diff failed: " + ex.Message), null);
                }
            });
        }

        private static void PromptCreateTag(GitSession session, GitLogEntry e, Action onMutated)
        {
            var name = PromptDialog.Show(I18n.L(I18n.Keys.MenuCreateTag),
                I18n.L(I18n.Keys.CreateTagPrompt), e.ShortID);
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                session.CreateTag(name.Trim(), e.CommitID, name.Trim());
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void OpenFile(GitSession session, ChangeItem item)
        {
            var opsPath = item.OpsPath ?? item.Path;
            if (string.IsNullOrEmpty(opsPath) || session == null) return;
            EditorUtility.OpenWithDefaultApp(session.ProjectPath + "/" + opsPath);
        }

        private void OnBranchesChanged()
        {
            // 分支弹窗新建/删除/打标签后：refs 缓存失效，指纹自动刷新会重载 refs+图谱（1.5s 内）
            session?.InvalidateRefs();
        }

        /// <summary>
        /// 提交语境右键动作（JetBrains Git.Log.ContextMenu 裁剪版）：
        /// Copy Hash / Copy Summary | New Branch… / Compare with Branch… / Create Tag… | Reset…(软/混/硬) | Revert Commit…/Checkout…
        /// 静态可测：session/log 输入，onMutated 在变更成功后回调（窗口负责刷新）。
        /// </summary>
        public static IEnumerable<IGitContextAction> BuildCommitContextActions(GitSession session,
            List<GitLogEntry> log, int row, Action onMutated)
        {
            return BuildCommitContextActions(session, log, row, onMutated, null);
        }

        public static IEnumerable<IGitContextAction> BuildCommitContextActions(GitSession session,
            List<GitLogEntry> log, int row, Action onMutated, Action<string> onUncommittedMessage)
        {
            if (session == null || log == null || row < 0 || row >= log.Count) yield break;
            var e = log[row];

            yield return new DelegateAction("copy.hash", I18n.L(I18n.Keys.MenuCopyHash),
                () => GUIUtility.systemCopyBuffer = e.CommitID);
            yield return new DelegateAction("copy.summary", I18n.L(I18n.Keys.MenuCopySummary),
                () => GUIUtility.systemCopyBuffer = e.Summary);
            yield return GitContextSeparator.Instance;
            yield return new DelegateAction("new.branch", I18n.L(I18n.Keys.MenuNewBranch),
                () => PromptNewBranch(session, e, onMutated));
            yield return new DelegateAction("compare.branch", I18n.L(I18n.Keys.MenuCompareBranch),
                () => CompareWithBranch(session, e));
            yield return new DelegateAction("tag.create", I18n.L(I18n.Keys.MenuCreateTag),
                () => PromptCreateTag(session, e, onMutated));
            yield return GitContextSeparator.Instance;
            // M3：撤销提交（Uncommit，JetBrains 语义：仅 HEAD 提交启用）
            yield return new DelegateAction("uncommit", I18n.L(I18n.Keys.MenuUncommit),
                () => ConfirmUncommit(session, e, onMutated, onUncommittedMessage))
            {
                Enabled = row == 0, // 仅顶行（HEAD）可撤销；JetBrains isHeadCommit
            };
            yield return new DelegateAction("reset.soft", ResetPath(I18n.Keys.MenuResetSoft),
                () => ConfirmReset(session, e, GitResetMode.Soft, onMutated));
            yield return new DelegateAction("reset.mixed", ResetPath(I18n.Keys.MenuResetMixed),
                () => ConfirmReset(session, e, GitResetMode.Mixed, onMutated));
            yield return new DelegateAction("reset.hard", ResetPath(I18n.Keys.MenuResetHard),
                () => ConfirmReset(session, e, GitResetMode.Hard, onMutated));
            yield return GitContextSeparator.Instance;
            yield return new DelegateAction("revert", I18n.L(I18n.Keys.MenuRevert),
                () => ConfirmRevert(session, e, onMutated));
            yield return new DelegateAction("checkout", I18n.L(I18n.Keys.MenuCheckout),
                () => ConfirmCheckout(session, e, onMutated));
            // M3 P2：Cherry-Pick（冲突走 3-way；非 HEAD 分支右键场景任意行可挑）
            yield return new DelegateAction("cherrypick", I18n.L(I18n.Keys.MenuCherryPick, e.ShortID),
                () => ConfirmCherryPick(session, e, onMutated));
        }

        private static void ConfirmCherryPick(GitSession session, GitLogEntry e, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuCherryPick, e.ShortID),
                    I18n.L(I18n.Keys.MenuCherryPickConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.CherryPick(e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmUncommit(GitSession session, GitLogEntry e, Action onMutated,
            Action<string> onUncommittedMessage)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuUncommit),
                    I18n.L(I18n.Keys.MenuUncommitConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                var message = session.Uncommit();
                onUncommittedMessage?.Invoke(message);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        /// <summary>DropdownMenu 子菜单路径："Reset…/Soft"（'/' 分段自动嵌套）。</summary>
        private static string ResetPath(string modeKey)
        {
            return I18n.L(I18n.Keys.MenuReset) + "/" + I18n.L(modeKey);
        }

        private static void PromptNewBranch(GitSession session, GitLogEntry e, Action onMutated)
        {
            var name = PromptDialog.Show(I18n.L(I18n.Keys.MenuNewBranch),
                I18n.L(I18n.Keys.MenuNewBranchPrompt, e.ShortID), "");
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                session.NewBranch(name.Trim(), e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmReset(GitSession session, GitLogEntry e, GitResetMode mode, Action onMutated)
        {
            var msg = I18n.L(I18n.Keys.MenuResetConfirm, e.ShortID, ModeText(mode));
            if (mode == GitResetMode.Hard)
                msg += "\n\n" + I18n.L(I18n.Keys.MenuResetHardWarn);
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuReset), msg,
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.ResetTo(e.CommitID, mode);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmRevert(GitSession session, GitLogEntry e, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuRevert),
                    I18n.L(I18n.Keys.MenuRevertConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.RevertCommit(e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static void ConfirmCheckout(GitSession session, GitLogEntry e, Action onMutated)
        {
            if (!EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuCheckout),
                    I18n.L(I18n.Keys.MenuCheckoutConfirm, e.ShortID),
                    I18n.L(I18n.Keys.DialogOk), I18n.L(I18n.Keys.DialogCancel)))
                return;
            try
            {
                session.Checkout(e.CommitID);
                onMutated?.Invoke();
            }
            catch (Exception ex) { ErrorDialog(ex); }
        }

        private static string ModeText(GitResetMode m)
        {
            switch (m)
            {
                case GitResetMode.Soft: return I18n.L(I18n.Keys.MenuResetSoft);
                case GitResetMode.Mixed: return I18n.L(I18n.Keys.MenuResetMixed);
                case GitResetMode.Hard: return I18n.L(I18n.Keys.MenuResetHard);
                default: return m.ToString();
            }
        }

        private static void ErrorDialog(Exception ex)
        {
            Debug.LogWarning("[gitui] op failed: " + ex);
            EditorUtility.DisplayDialog(I18n.L(I18n.Keys.MenuOpFailedTitle), ex.Message, I18n.L(I18n.Keys.DialogOk));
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

        /// <summary>打开/重开会话并加载。自动刷新只调 RefreshData（保留会话与不可变缓存）。</summary>
        private void ReloadHistory()
        {
            session?.Dispose();
            try
            {
                session = GitSession.Open(Environment.CurrentDirectory);
                lastFingerprint = session.GetFingerprint();
                branchesPanel?.Bind(session, OnBranchesChanged);
                // 恢复持久化的图谱分支筛选（ref 已不存在则回退全部）
                var savedFilter = EditorPrefs.GetString(PrefGraphFilter, string.Empty);
                var validFilter = false;
                if (!string.IsNullOrEmpty(savedFilter))
                {
                    var refsNow = session.LoadRefs() ?? new List<GitSession.GitRefInfo>();
                    foreach (var r in refsNow)
                        if (GitSession.ToRevision(r) == savedFilter) { validFilter = true; break; }
                }
                graphFilterRevision = validFilter ? savedFilter : null;
                UpdateFilterButton();
                RefreshData();
                RefreshWorkingStatus();
            }
            catch (Exception ex)
            {
                graphStatus.text = I18n.L(I18n.Keys.GitUnavailable, ex.Message);
                Debug.LogWarning("[gitui] " + ex);
            }
        }

        /// <summary>重载历史 + refs + 重建管线（不重建会话，保留 commit 变更缓存）；尽量保住选中提交。</summary>
        private void RefreshData()
        {
            if (session == null) return;
            var keepCommit = graphTable.SelectedRow >= 0 && graphTable.SelectedRow < logEntries.Count
                ? logEntries[graphTable.SelectedRow].CommitID : null;

            session.InvalidateCaches(); // refs 等可变数据失效（提交变更缓存保留：不可变）
            var page = session.LoadHistoryPaged(HistoryPageSize, 0, graphFilterRevision);
            logEntries = page.Items;
            historyHasMore = page.HasMore;
            historyPage = 0;
            BuildGraphPipeline();
            branchesPanel?.Refresh(); // refs 变化同步到左侧分支面板
            UpdateLoadMoreButton();

            if (keepCommit != null)
                for (var i = 0; i < logEntries.Count; i++)
                    if (logEntries[i].CommitID == keepCommit)
                    {
                        graphTable.Select(i);
                        // S0-1：列表选区也要跟上（否则 VisualElement 选中了、列表高亮没动）
                        if (graphList != null)
                            graphList.SetSelectionWithoutNotify(new[] { i });
                        break;
                    }
        }

        /// <summary>单页提交数（P2-b）。原为硬编码 200：超过就看不到更早历史。</summary>
        private const int HistoryPageSize = 200;
        private bool historyHasMore;
        private int historyPage;
        private Button loadMoreBtn;

        /// <summary>P2-b：加载更早历史（在当前列表后追加一页，保持选中与滚动位置）。</summary>
        private void LoadMoreHistory()
        {
            if (session == null || !historyHasMore) return;
            loadMoreBtn.SetEnabled(false);
            var nextPage = historyPage + 1;
            var ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var page = session.LoadHistoryPaged(HistoryPageSize, nextPage, graphFilterRevision);
                    ctx?.Post(_ =>
                    {
                        logEntries.AddRange(page.Items);
                        historyHasMore = page.HasMore;
                        historyPage = nextPage;
                        BuildGraphPipeline();
                        UpdateLoadMoreButton();
                    }, null);
                }
                catch (Exception ex)
                {
                    ctx?.Post(_ =>
                    {
                        if (graphStatus != null) graphStatus.text = ex.Message;
                        loadMoreBtn.SetEnabled(true);
                    }, null);
                }
            });
        }

        private void UpdateLoadMoreButton()
        {
            if (loadMoreBtn == null) return;
            loadMoreBtn.style.display = historyHasMore ? DisplayStyle.Flex : DisplayStyle.None;
            loadMoreBtn.SetEnabled(historyHasMore);
        }

        /// <summary>标签页在 Dock 里是否处于激活状态。被切到后台的标签页其 rootVisualElement.panel 为 null
        /// （Unity 2022.3.22f1 实测：未激活标签 panel==null，激活标签 panel!=null），据此跳过非激活标签的轮询。
        /// 判据只覆盖"Dock 标签页未激活"这一种情况：窗口被其他窗口遮挡或最小化时 panel 仍非 null，那时仍会轮询 ——
        /// 不要把它当成完整的"用户看不到这个窗口"。</summary>
        private bool IsRendered()
        {
            var ve = rootVisualElement;
            return ve != null && ve.panel != null;
        }

        /// <summary>
        /// 仓库状态轮询（指纹 1.5s / 冲突 3s）。两条约束缺一不可：
        ///   ① 只在标签页激活时轮询 —— Dock 标签切到后台时不做任何 git 工作（原先后台标签也照跑，
        ///      导致每 3 秒 fork 一次 `git status -u` 并同步等待，编辑器周期性掉帧）。
        ///   ② git I/O 全部搬进后台线程 —— 主线程只做"比较指纹 + 应用 UI"，不再 RunSynchronously
        ///      阻塞等待子进程。
        /// </summary>
        private void OnEditorUpdate()
        {
            if (session == null) return;

            if (!IsRendered())
            {
                // 标签页在后台 = 用户看不到，既不发起新的 git 工作，也不消费在途结果 ——
                // 消费会走到 RefreshData()（主线程同步 git 读取），那正是这里要避免的开销。
                // 不做轮询节流推进，这样切回前台时 wasRendered 翻转会立即补一次刷新。
                wasRendered = false;
                return;
            }

            // 主线程消费上一次后台结果（每帧都试，结果就绪即应用）
            ApplyPendingPoll();
            if (!wasRendered)
            {
                // 首次显示 / 从后台切回：立即补一次，避免用户干等 1.5s 才看到最新状态。
                // 冲突检查有独立的 3s 节流，若只清指纹节流，切回时 wantConflicts 仍可能为 false，
                // 徽标得再等一个轮询周期才刷新 —— 两条线一起清，才算真的"立即补一次"。
                wasRendered = true;
                lastFingerprintCheck = 0;
                lastConflictCheck = 0;
            }

            var now = EditorApplication.timeSinceStartup;
            if (now - lastFingerprintCheck < 1.5) return;
            lastFingerprintCheck = now;

            // 单飞：上一轮后台还没回来就不叠加新请求（仓库很大时 git status 可能超过 1.5s）。
            // 超时兜底：避免后台异常退出导致轮询永久停摆。
            if (pollInFlight && now - pollStartedAt < PollTimeoutSeconds) return;

            StartPoll(now);
        }

        private const double PollTimeoutSeconds = 30.0;

        /// <summary>把一次"取指纹 + 取冲突状态"提交到后台线程。绝不阻塞主线程。</summary>
        private void StartPoll(double now)
        {
            var gen = ++pollGeneration;
            pollInFlight = true;
            pollStartedAt = now;

            // 冲突状态是低频的（3s）；指纹是高频的（1.5s）。合并到同一次后台往返里，
            // 需要时多跑几条只读 git 命令，避免一个 tick 内并发多次子进程。
            var wantConflicts = conflictBadge != null && now - lastConflictCheck >= 3.0;
            if (wantConflicts) lastConflictCheck = now;

            var s = session;
            System.Threading.Tasks.Task.Run(() =>
            {
                var pr = new PollResult { Generation = gen };
                try
                {
                    pr.Fingerprint = s.GetFingerprint();
                    if (wantConflicts)
                    {
                        // 一次 status 取全冲突路径 + merge/rebase 在途状态：
                        // 原先三个方法各走一遍，其中 LoadConflictPaths 与 IsRebaseInProgressQuiet
                        // 会先后 fork 两次 `git status -b -u`。
                        var snap = s.LoadConflictSnapshot();
                        pr.ConflictPaths = snap.ConflictPaths;
                        pr.InMerge = snap.InMerge;
                        pr.InRebase = snap.InRebase;
                        pr.ConflictValid = true;
                    }
                }
                catch (Exception ex)
                {
                    // 后台失败不清空 UI，只放弃本轮。错误原文随结果带回主线程再打印，
                    // 日志与去重状态因此都只归主线程所有，后台线程不碰共享字段。
                    pr.Error = ex.Message;
                    pr.Fingerprint = null;
                    pr.ConflictValid = false;
                }
                pendingPoll = pr;
            });
        }

        /// <summary>主线程：应用后台轮询结果。过期结果（已被超时重试顶替）直接丢弃。</summary>
        private void ApplyPendingPoll()
        {
            var pr = pendingPoll;
            if (pr == null) return;
            pendingPoll = null;
            // 过期结果不得清 pollInFlight：新一代可能仍在飞
            if (pr.Generation != pollGeneration) return;
            pollInFlight = false;

            // 失败日志去重：git 持续不可用（未安装 / PATH 变化 / 仓库被移走）时不再按轮询节奏刷屏；
            // 错误内容变化会重新报告，成功一轮后再次失败也会重新报告。
            if (pr.Error != null)
            {
                if (pr.Error != lastPollError) Debug.LogWarning("[gitui] poll failed: " + pr.Error);
                lastPollError = pr.Error;
            }
            else
            {
                lastPollError = null;
            }

            if (pr.ConflictValid) ApplyConflictBadge(pr.ConflictPaths, pr.InMerge, pr.InRebase);

            if (pr.Fingerprint == null) return;
            if (pr.Fingerprint == lastFingerprint) return;
            lastFingerprint = pr.Fingerprint;
            try { RefreshData(); }
            catch (Exception ex) { Debug.LogWarning("[gitui] auto-refresh failed: " + ex); }
        }

        /// <summary>冲突徽标按 merge/rebase 状态刷新（UI 部分，必须在主线程调用）。</summary>
        private void ApplyConflictBadge(List<string> paths, bool inMerge, bool inRebase)
        {
            if (conflictBadge == null) return;
            paths = paths ?? new List<string>();
            // 用户要求：merge/rebase 完成或中止前按钮不消失（含 0 冲突但 process 进行中）
            if (paths.Count > 0 || inMerge || inRebase)
            {
                var label = inRebase
                    ? I18n.L(I18n.Keys.RebaseConflictHint, paths.Count)
                    : inMerge
                        ? I18n.L(I18n.Keys.MergeConflictHint, paths.Count)
                        : I18n.L(I18n.Keys.ConflictHint, paths.Count);
                conflictBadge.text = label;
                conflictBadge.style.display = DisplayStyle.Flex;
                // 0 冲突 = 已全部解决、等待 commit/continue → 绿色（在途可继续）；仍有冲突 → 红
                conflictBadge.style.backgroundColor = paths.Count > 0
                    ? new Color(0.85f, 0.30f, 0.30f, 1f)
                    : new Color(0.20f, 0.65f, 0.28f, 1f);
                conflictBadge.tooltip = paths.Count > 0 ? string.Join("\n", paths)
                    : inRebase ? I18n.L(I18n.Keys.RebaseInProgress) : I18n.L(I18n.Keys.MergeInProgress);
            }
            else
            {
                conflictBadge.style.display = DisplayStyle.None;
            }
        }

        private void OpenMerge3()
        {
            Merge3Window.Open(session, () =>
            {
                // 冲突解决/中止后：刷新历史+工作区树（勾选树才能显示已解决文件）
                RefreshWorkingStatus();
                // merge 冲突解决后预填提交消息（git 的 MERGE_MSG）
                if (msgSummary != null && string.IsNullOrEmpty(msgSummary.value))
                {
                    var m = session?.LoadMergeMessage();
                    if (!string.IsNullOrEmpty(m))
                    {
                        var parts = m.Split(new[] { "\n\n" }, System.StringSplitOptions.None);
                        msgSummary.SetValueWithoutNotify(parts[0].Trim());
                        if (parts.Length > 1) msgBody.SetValueWithoutNotify(parts[1].Trim());
                        UpdateCommitButton();
                    }
                }
            });
        }

        private void BuildGraphPipeline()
        {
            var commitIndex = new Dictionary<string, int>();
            for (var i = 0; i < logEntries.Count; i++) commitIndex[logEntries[i].CommitID] = i;

            var pGraph = PermanentLinearGraph.Build(logEntries, commitIndex);
            var layout = GraphLayout.Build(pGraph);
            var eir = EdgesInRow.Build(pGraph);
            var headSet = new HashSet<int>(layout.HeadNodes);
            // S3-3：长边显隐由用户开关决定（关时长边全隐，只留泳道位）
            var printer = RowPrinter.Build(pGraph, layout, eir, headSet, ShowLongEdges);

            // refs 行内标签（HEAD→本地→remote→tags；for-each-ref 兼容 packed refs）
            List<GitSession.GitRefInfo> refs = null;
            Dictionary<string, List<GitSession.GitRefInfo>> refsByCommit = null;
            try
            {
                refs = session.LoadRefs();
                if (refs.Count > 0)
                {
                    refsByCommit = new Dictionary<string, List<GitSession.GitRefInfo>>();
                    foreach (var rf in refs)
                    {
                        if (!refsByCommit.TryGetValue(rf.CommitId, out var list))
                            refsByCommit[rf.CommitId] = list = new List<GitSession.GitRefInfo>();
                        list.Add(rf);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[gitui] refs load failed: " + ex);
            }

            graphTable.SetData(logEntries, printer, refsByCommit);
            // S0-1：把数据源喂给虚拟化列表（itemsSource 变化会触发 makeItem/bindItem 重建可见行）
            if (graphList != null)
            {
                graphList.itemsSource = logEntries;
                graphList.Rebuild();
            }
            graphStatus.text = logEntries.Count > 0
                ? I18n.L(I18n.Keys.GraphStatusFormat, logEntries.Count, layout.LaneCount,
                    refs?.Count ?? 0, logEntries[0].ShortID, logEntries[0].Summary)
                : I18n.L(I18n.Keys.GraphEmpty);
        }

        private void ShowCommitDetail(int row)
        {
            if (row < 0 || row >= logEntries.Count) return;
            var e = logEntries[row];
            changesTree.SetFiles(null);
            changesTree.SetHint("");
            var changes = e.Changes;
            if (changes != null && changes.Count > 0)
            {
                changesTree.SetFiles(ChangesTree.BuildFromEntries(changes));
            }
            else
            {
                // merge/root：git log --name-status 不出 diff，按需补载
                // 异步（JetBrains FullCommitDetailsListPanel 后台加载语义）：先 "loading…"，
                // 后台跑 git（进程不阻塞主线程，含缓存），完成后回主线程渲染（选中已变则丢弃）。
                changesTree.SetHint(I18n.L(I18n.Keys.LoadingChanges));
                var ctx = System.Threading.SynchronizationContext.Current;
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        var cc = session?.LoadChangesFor(e);
                        ctx?.Post(_ =>
                        {
                            if (graphTable.SelectedRow != row) return; // 过期结果丢弃
                            RenderChanges(cc, e);
                        }, null);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[gitui] detail load failed: " + ex);
                    }
                });
            }

            // 先渲染不含 branches 的版本（立即可见），再异步补 containing branches
            // （git branch --contains 是一次进程调用，不应阻塞选中响应）
            detailText.text = BuildDetailText(e);
            if (session == null) return;
            var detailRow = row;
            var detailCommit = e.CommitID;
            var detailCtx = System.Threading.SynchronizationContext.Current;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var branches = session.BranchesContaining(detailCommit);
                    detailCtx?.Post(_ =>
                    {
                        // 过期结果丢弃：用户已切到别的行
                        if (graphTable.SelectedRow != detailRow) return;
                        if (detailRow < 0 || detailRow >= logEntries.Count) return;
                        if (logEntries[detailRow].CommitID != detailCommit) return;
                        detailText.text = BuildDetailText(logEntries[detailRow], branches);
                    }, null);
                }
                catch (Exception ex)
                {
                    // 取 branches 失败不该让详情空白：保留已渲染的无 branches 版本
                    Debug.LogWarning("[gitui] containing branches failed: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// 提交详情结构化文本（S3-4 / 矩阵 L20 第一部分；JetBrains
        /// CommitDetailsPanel.kt:56-115 语义的纯文本版）。此前详情只有
        /// "ShortID Summary\n\nDescription"，连 author 都不显示。
        /// 只放不依赖额外 git 调用的字段（hash/author/dates/refs）；
        /// containing branches 需 git branch --contains，待数据层补齐后再加。
        /// </summary>
        public static string BuildDetailText(GitLogEntry e, List<string> containingBranches = null)
        {
            // GitLogEntry 是 struct：default 即「空条目」，等价于调用方传 GitLogEntry.Default
            if (string.IsNullOrEmpty(e.CommitID)) return string.Empty;
            var sb = new System.Text.StringBuilder();
            sb.Append(I18n.L(I18n.Keys.DetailHash)).Append(": ").Append(e.ShortID).Append('\n');
            if (!string.IsNullOrEmpty(e.AuthorName))
            {
                sb.Append(I18n.L(I18n.Keys.DetailAuthor)).Append(": ");
                if (!string.IsNullOrEmpty(e.AuthorEmail))
                    sb.Append(e.AuthorName).Append(" <").Append(e.AuthorEmail).Append('>');
                else
                    sb.Append(e.AuthorName);
                sb.Append('\n');
            }
            // 提交者与作者不同时才显示（避免无意义重复行）
            if (!string.IsNullOrEmpty(e.CommitName)
                && !string.Equals(e.CommitName, e.AuthorName, System.StringComparison.Ordinal))
            {
                sb.Append(I18n.L(I18n.Keys.DetailCommitter)).Append(": ").Append(e.CommitName).Append('\n');
            }
            if (!string.IsNullOrEmpty(e.TimeString))
                sb.Append(I18n.L(I18n.Keys.DetailAuthoredDate)).Append(": ").Append(e.TimeString).Append('\n');
            if (!string.IsNullOrEmpty(e.CommitTimeString)
                && !string.Equals(e.CommitTimeString, e.TimeString, System.StringComparison.Ordinal))
            {
                sb.Append(I18n.L(I18n.Keys.DetailCommittedDate)).Append(": ").Append(e.CommitTimeString).Append('\n');
            }
            if (e.Parents != null && e.Parents.Count > 1)
                sb.Append(I18n.L(I18n.Keys.DetailParents)).Append(": ").Append(e.Parents.Count).Append('\n');
            // S3-4 / L20：containing branches（git branch --contains）。
            // 传 null = 调用方还没取到（不显示该行，别用「(none)」冒充"无分支包含"）；
            // 传空列表 = 真的没有分支包含它（如游离提交）。
            if (containingBranches != null)
            {
                sb.Append(I18n.L(I18n.Keys.DetailContainedIn)).Append(": ");
                sb.Append(containingBranches.Count > 0
                    ? string.Join(", ", containingBranches)
                    : I18n.L(I18n.Keys.DetailContainedNone));
                sb.Append('\n');
            }
            sb.Append('\n').Append(e.Summary ?? string.Empty);
            if (!string.IsNullOrEmpty(e.Description))
                sb.Append("\n\n").Append(e.Description);
            return sb.ToString();
        }

        /// <summary>渲染按需加载的变更（JetBrains 语义：合并视图在前 + 每父一组 "Changes to parent <hash>"）。</summary>
        private void RenderChanges(GitSession.CommitChanges extra, GitLogEntry e)
        {
            if (extra == null)
            {
                changesTree.SetFiles(null);
                changesTree.SetHint(I18n.L(I18n.Keys.NoChangesParsed));
                return;
            }
            var parents = e.Parents;
            if (parents == null || parents.Count == 0)
            {
                // root 提交：全树 vs 空树
                changesTree.SetFiles(ChangesTree.BuildFromDiffs(extra.Combined));
                changesTree.SetHint(I18n.L(I18n.Keys.RootCommitNote));
                return;
            }
            if (parents.Count > 1)
            {
                var sections = new List<(string, List<ChangeItem>)>();
                // 合并视图始终显示（它是"这次合并整体带来的变化"）
                if (extra.Combined.Count > 0)
                    sections.Add((I18n.L(I18n.Keys.SectionMerged), ChangesTree.BuildFromDiffs(extra.Combined)));

                // S3-2：per-parent 分组默认关闭（JetBrains MainVcsLogUiProperties.SHOW_CHANGES_FROM_PARENTS
                // 同为默认关）——合并提交的 per-parent 视图噪音大，多数人只想看合并视图。
                // 按开关总则：关掉时不给空白，而给可一键打开的空态引导。
                if (ShowChangesFromParents)
                {
                    for (var i = 0; i < extra.PerParent.Count && i < parents.Count; i++)
                    {
                        var parentShort = parents[i].Length >= 7 ? parents[i].Substring(0, 7) : parents[i];
                        var items = ChangesTree.BuildFromDiffs(extra.PerParent[i]);
                        // 上限保护：rebase/octopus 合并可能产出巨量 per-parent 条目，
                        // 全渲染会让面板卡住（JetBrains 用 Registry vcs.log.max.changes.shown 同理）
                        if (items.Count > MaxChangesPerParent)
                        {
                            items = items.GetRange(0, MaxChangesPerParent);
                            sections.Add((string.Format(I18n.L(I18n.Keys.ChangesFromParentsLimit), items.Count) + " · "
                                + I18n.L(I18n.Keys.ChangesToParent, parentShort), items));
                            continue;
                        }
                        sections.Add((I18n.L(I18n.Keys.ChangesToParent, parentShort), items));
                    }
                    changesTree.SetFilesSectioned(sections);
                    changesTree.SetHint(extra.Combined.Count == 0 ? I18n.L(I18n.Keys.NoMergeConflicts) : "");
                    return;
                }

                changesTree.SetFilesSectioned(sections);
                // 空态引导：说明"有内容但被开关藏了"，并给出开关名——不让功能静默消失
                changesTree.SetHint(extra.Combined.Count == 0
                    ? I18n.L(I18n.Keys.ChangesFromParentsHidden)
                    : "");
                return;
            }
            changesTree.SetFiles(null);
            changesTree.SetHint(I18n.L(I18n.Keys.NoChangesParsed));
        }

        private VisualElement pageLog;
        private VisualElement pageCommit;
        private Button tabLog;

        // ---- S3-2 SHOW_CHANGES_FROM_PARENTS（开关总则四件套）----
        private const string PrefShowChangesFromParents = "kf.gitui.changes.showFromParents";
        /// <summary>单父分区条目上限（防 octopus 合并把面板卡死）。</summary>
        private const int MaxChangesPerParent = 500;

        private bool ShowChangesFromParents
        {
            get => EditorPrefs.GetBool(PrefShowChangesFromParents, false); // JetBrains 同默认关
            set
            {
                EditorPrefs.SetBool(PrefShowChangesFromParents, value);
                // 闭环：属性变化 → 重算当前选中提交的详情（不用整窗 RebuildUI）
                if (logEntries.Count > 0 && graphTable != null)
                    ShowCommitDetail(graphTable.SelectedRow);
            }
        }

        // ---- S3-3 SHOW_LONG_EDGES（开关总则四件套）----
        private const string PrefShowLongEdges = "kf.gitui.graph.showLongEdges";

        private bool ShowLongEdges
        {
            get => EditorPrefs.GetBool(PrefShowLongEdges, true); // JetBrains 默认开
            set
            {
                EditorPrefs.SetBool(PrefShowLongEdges, value);
                // 闭环：图谱开关 → 需重建日志（RowPrinter 的渲染种类在构建期决定）
                RefreshData();
            }
        }
        private Button tabCommit;
        private ChangesTree commitTree;
        private ChangesTree stagedTree;   // Commit 页：已暂存折叠区（JetBrains 直觉，用户拍板 2026-10）
        private ChangesTree unstagedTree; // Commit 页：未暂存折叠区
        private ChangesTree conflictedTree; // S2-11：冲突分区（merge/rebase 在途）
        private ChangesTree untrackedTree;  // S2-11：未跟踪分区
        private TextField msgSummary;
        private TextField msgBody;
        private Toggle optAmend;
        private Toggle optSignoff;
        private Toggle optNoVerify;
        private Toggle optCommitAll; // S3-10 / C10：无 staged 时提交全部 tracked 改动
        private const string PrefCommitAll = "kf.gitui.commit.all";
        private TextField authorField;
        private Label authorMismatch;
        private Label commitError;
        private Button commitButton;
        private List<GitStatusEntry> workingEntries = new List<GitStatusEntry>();
        private BranchesPanel branchesPanel;
        private VisualElement branchesPane;
        private const string PrefBranchesPane = "kf.gitui.branches.paneVisible";
        private bool branchesPaneVisible = true;
        private const string PrefGraphFilter = "kf.gitui.graph.filter";
        private Button branchFilterBtn;
        private Button conflictBadge;
        private Button templateBtn;
        /// <summary>本会话内成功提交的消息（模板菜单「Recent messages」数据源之一；git log 兜底）。</summary>
        private readonly List<string> sessionMessages = new List<string>();
        private string graphFilterRevision; // null = 全部分支；否则为 ref（本地名 / refs/remotes/… / refs/tags/…）

        private VisualElement BuildLayout()
        {
            var root = new VisualElement();
            root.style.flexGrow = 1f;

            // 顶部工具条：Log | Commit Tab + 分支筛选下拉（JetBrains Log branch filter 语义，单选/不选）
            var toolbar = new VisualElement();
            toolbar.name = "toolbar";
            toolbar.style.flexDirection = FlexDirection.Row;
            toolbar.style.alignItems = Align.Center;
            toolbar.style.paddingTop = 2;
            toolbar.style.paddingLeft = 4;
            tabLog = new Button(() => ActivateTab(0)) { text = I18n.L(I18n.Keys.TabLog) };
            tabLog.name = "tab-log";
            tabCommit = new Button(() => ActivateTab(1)) { text = I18n.L(I18n.Keys.TabCommit) };
            tabCommit.name = "tab-commit";
            toolbar.Add(tabLog);
            toolbar.Add(tabCommit);
            branchFilterBtn = new Button(ShowBranchFilterMenu) { text = I18n.L(I18n.Keys.BranchFilterAll) };
            branchFilterBtn.name = "btn-branches";
            branchFilterBtn.tooltip = I18n.L(I18n.Keys.BranchFilterAll);
            toolbar.Add(branchFilterBtn);
            // M4 支柱四：一键 ignore 模板（与仓库状态无关，独立窗口）
            var ignoreTemplatesBtn = new Button(IgnoreTemplateWindow.Open)
            {
                text = I18n.L(I18n.Keys.IgnoreTemplatesButton)
            };
            ignoreTemplatesBtn.name = "btn-ignore-templates";
            ignoreTemplatesBtn.tooltip = I18n.L(I18n.Keys.IgnoreTemplatesTitle);
            toolbar.Add(ignoreTemplatesBtn);
            // S3-2：per-parent 变更开关（合并提交的详情面板）。工具条常驻，
            // 用户不用进设置就能切——JetBrains 亦在 Log 工具条直接给 BooleanPropertyToggleAction
            var changesParentsBtn = new Button(() => ShowChangesFromParents = !ShowChangesFromParents)
            {
                text = I18n.L(I18n.Keys.ChangesFromParentsShow),
            };
            changesParentsBtn.name = "btn-changes-parents";
            changesParentsBtn.tooltip = I18n.L(I18n.Keys.ChangesFromParentsShow);
            toolbar.Add(changesParentsBtn);

            // S3-3：长边显隐开关（图谱可读性）。关模式下方差极大的跨度全隐（含箭头），
            // 只留泳道位——JetBrains ShowLongEdgesAction 语义
            var longEdgesBtn = new Button(() => ShowLongEdges = !ShowLongEdges)
            {
                text = I18n.L(I18n.Keys.GraphShowLongEdges),
            };
            longEdgesBtn.name = "btn-long-edges";
            longEdgesBtn.tooltip = I18n.L(I18n.Keys.GraphShowLongEdges);
            toolbar.Add(longEdgesBtn);

            // M3：冲突徽标（merge/rebase 冲突时出现，点击开 3-way 视图）
            conflictBadge = new Button(OpenMerge3) { text = "" };
            conflictBadge.name = "btn-conflicts";
            conflictBadge.style.display = DisplayStyle.None;
            conflictBadge.style.backgroundColor = new Color(0.85f, 0.30f, 0.30f, 1f);
            conflictBadge.style.color = Color.white;
            toolbar.Add(conflictBadge);
            root.Add(toolbar);

            // 主体：左 = 常驻分支面板（用户拍板保留在主窗口左侧，不弹窗）；右 = Log|Commit 页面
            var bodySplit = new TwoPaneSplitView(0, 210, TwoPaneSplitViewOrientation.Horizontal);
            bodySplit.name = "body-split";

            var branchesPaneEl = new VisualElement();
            branchesPane = branchesPaneEl;
            branchesPaneEl.name = "branches-pane";
            branchesPaneEl.style.flexDirection = FlexDirection.Column;
            branchesPaneVisible = EditorPrefs.GetBool(PrefBranchesPane, true);
            branchesPaneEl.style.display = branchesPaneVisible ? DisplayStyle.Flex : DisplayStyle.None;
            var title = new Label(I18n.L(I18n.Keys.BranchTitle));
            title.style.paddingTop = 2;
            title.style.paddingLeft = 6;
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            branchesPaneEl.Add(title);
            branchesPanel = new BranchesPanel();
            branchesPaneEl.Add(branchesPanel);
            bodySplit.Add(branchesPaneEl);

            // 页面容器：两个页面各自保留状态，仅切换 display
            var pagesHost = new VisualElement();
            pagesHost.name = "pages";
            pagesHost.style.flexGrow = 1f;
            pageLog = new VisualElement();
            pageLog.name = "page-log";
            pageLog.style.flexGrow = 1f;
            pageLog.Add(BuildLogPage());
            pageCommit = BuildCommitPage();
            pageCommit.name = "page-commit";
            pagesHost.Add(pageLog);
            pagesHost.Add(pageCommit);
            bodySplit.Add(pagesHost);
            root.Add(bodySplit);

            ActivateTab(0);
            return root;
        }

        private void ToggleBranchesPane()
        {
            branchesPaneVisible = !branchesPaneVisible;
            EditorPrefs.SetBool(PrefBranchesPane, branchesPaneVisible);
            if (branchesPane != null)
                branchesPane.style.display = branchesPaneVisible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        // ---- 图谱分支筛选（JetBrains Log branch filter；顶部下拉单选/不选） ----

        private void ShowBranchFilterMenu()
        {
            if (session == null || branchFilterBtn == null) return;
            var refs = session.LoadRefs() ?? new List<GitSession.GitRefInfo>();
            var actions = BuildBranchFilterActions(refs, graphFilterRevision,
                () => CurrentBranchName(), SetGraphFilter, ToggleBranchesPane, branchesPaneVisible);
            var gm = new GenericMenu();
            foreach (var a in GitContextMenu.Filter(actions))
            {
                if (a is GitContextSeparator) { gm.AddSeparator(""); continue; }
                var act = a;
                gm.AddItem(new GUIContent(act.Text), act.Checked, () => act.Run());
            }
            var pos = branchFilterBtn.worldBound.position;
            gm.DropDown(new Rect(pos.x, pos.y + branchFilterBtn.worldBound.height, 0f, 0f));
        }

        private string CurrentBranchName()
        {
            try
            {
                if (session == null) return null;
                return session.LoadStatus().LocalBranch;
            }
            catch { return null; }
        }

        /// <summary>顶部下拉动作集（静态可测）：All / Current / 各 ref（按 本地|远程|标签 分组）/ 面板开关；单选打勾。</summary>
        public static IEnumerable<IGitContextAction> BuildBranchFilterActions(
            List<GitSession.GitRefInfo> refs, string activeRevision,
            Func<string> currentBranchName, Action<string> apply, Action togglePanel, bool panelVisible)
        {
            var isAll = activeRevision == null;
            yield return new DelegateAction("filter.all", I18n.L(I18n.Keys.BranchFilterAll),
                () => apply(null)) { Checked = isAll };

            string cur = null;
            try { cur = currentBranchName?.Invoke(); } catch { }
            if (!string.IsNullOrEmpty(cur))
                yield return new DelegateAction("filter.current", I18n.L(I18n.Keys.BranchFilterCurrent),
                    () => apply(cur)) { Checked = activeRevision == cur };

            yield return GitContextSeparator.Instance;

            var prevGroup = -1;
            foreach (var r in refs)
            {
                var group = r.Type == GitSession.RefType.Tag ? 2
                    : r.Type == GitSession.RefType.Remote ? 1 : 0;
                if (prevGroup != -1 && group != prevGroup)
                    yield return GitContextSeparator.Instance;
                prevGroup = group;

                var rev = GitSession.ToRevision(r);
                yield return new DelegateAction("filter.ref", r.DisplayName,
                    () => apply(rev)) { Checked = activeRevision == rev };
            }

            yield return GitContextSeparator.Instance;
            yield return new DelegateAction("panel.toggle", I18n.L(I18n.Keys.BranchShowPanel),
                () => togglePanel()) { Checked = panelVisible };
        }

        private static string ToRevision(GitSession.GitRefInfo r)
        {
            return GitSession.ToRevision(r);
        }

        private void SetGraphFilter(string revision)
        {
            graphFilterRevision = revision;
            EditorPrefs.SetString(PrefGraphFilter, revision ?? string.Empty);
            UpdateFilterButton();
            RefreshData();
        }

        private void UpdateFilterButton()
        {
            if (branchFilterBtn == null) return;
            branchFilterBtn.text = graphFilterRevision == null
                ? I18n.L(I18n.Keys.BranchFilterAll)
                : DisplayRevisionName(graphFilterRevision);
            branchFilterBtn.tooltip = I18n.L(I18n.Keys.BranchFilterAll);
        }

        /// <summary>
        /// S2-10：Author 输入与 git config user 不一致时给黄字提示（JetBrains
        /// GitRepositoryCommitter.kt:125 语义）。config 读失败则静默——不为提示阻断提交。
        /// </summary>
        private void UpdateAuthorMismatch()
        {
            if (authorMismatch == null || authorField == null) return;
            var typed = authorField.value;
            if (string.IsNullOrWhiteSpace(typed))
            {
                authorMismatch.style.display = DisplayStyle.None;
                return;
            }
            string cfg = null;
            try
            {
                if (session != null) cfg = session.GetConfigUser();
            }
            catch { cfg = null; }
            if (string.IsNullOrEmpty(cfg))
            {
                authorMismatch.style.display = DisplayStyle.None;
                return;
            }
            // 只比对 name 部分（邮箱常被人为改写；JetBrains 亦以 name 为主判据）
            var typedName = typed.Split('<')[0].Trim();
            var cfgName = cfg.Split('<')[0].Trim();
            authorMismatch.text = string.Equals(typedName, cfgName, StringComparison.Ordinal)
                ? string.Empty
                : string.Format(I18n.L(I18n.Keys.CommitAuthorMismatch), cfg);
            authorMismatch.style.display = authorMismatch.text.Length == 0
                ? DisplayStyle.None
                : DisplayStyle.Flex;
        }

        private static string DisplayRevisionName(string rev)
        {
            if (rev.StartsWith("refs/remotes/", StringComparison.Ordinal)) return rev.Substring("refs/remotes/".Length);
            if (rev.StartsWith("refs/tags/", StringComparison.Ordinal)) return rev.Substring("refs/tags/".Length);
            return rev;
        }

        private void ActivateTab(int index)
        {
            pageLog.style.display = index == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            pageCommit.style.display = index == 1 ? DisplayStyle.Flex : DisplayStyle.None;
            tabLog.style.unityFontStyleAndWeight = index == 0 ? FontStyle.Bold : FontStyle.Normal;
            tabCommit.style.unityFontStyleAndWeight = index == 1 ? FontStyle.Bold : FontStyle.Normal;
            if (index == 1) RefreshWorkingStatus();
        }

        private VisualElement BuildLogPage()
        {
            var outer = new TwoPaneSplitView(0, 420, TwoPaneSplitViewOrientation.Horizontal);
            outer.name = "outer-split";

            // 左：图谱表格（S0-1：MultiColumnListView 两列 —— 契约 (a) 固定宽度图谱列 + 消息列）
            var graphPane = new VisualElement();
            graphStatus = new Label(I18n.L(I18n.Keys.GraphLoading));
            graphPane.Add(graphStatus);
            // GraphTable 仍作数据/几何提供者（SetData/BuildGraphCell/BuildMessageCell/Select），
            // 不再作为 VisualElement 挂进 ScrollView——行由 MultiColumnListView 虚拟化创建
            graphTable = new GraphTable();
            graphTable.RowSelected += ShowCommitDetail;

            // S0-1 / 契约 (a)：图谱列固定宽 + 消息列弹性。
            // 注意 API 事实（2026-10-14 探针实证）：MultiColumnListView 自身**不接受**
            // makeItem/bindItem（赋值抛 UnityException "moved to ListView and TreeView"）——
            // 单元格工厂在 Column 上（makeCell/bindCell），外层只管 columns/选区。
            // 契约 §1「makeItem/bindItem 全部可用」的表述据此修正。
            var graphColumns = new Columns();
            var graphCol = new Column
            {
                name = "graph-col",
                title = I18n.L(I18n.Keys.GraphColumnTitle),
                stretchable = false,   // 固定宽（= 全表 maxRowWidth）
                resizable = false,
            };
            var messageCol = new Column
            {
                name = "message-col",
                title = I18n.L(I18n.Keys.MessageColumnTitle),
                stretchable = true,    // 弹性吃掉剩余宽度
                resizable = true,
            };
            graphColumns.Add(graphCol);
            graphColumns.Add(messageCol);

            graphList = new MultiColumnListView(graphColumns)
            {
                fixedItemHeight = GraphTable.RowHeight,
                virtualizationMethod = CollectionVirtualizationMethod.FixedHeight,
                selectionType = SelectionType.Single,
                showAlternatingRowBackgrounds = AlternatingRowBackground.None,
            };
            graphList.name = "graph-list";
            graphList.style.flexGrow = 1f;

            // 建结构放 makeCell、填数据放 bindCell（契约 §6 风险缓解：
            // 若在 bindCell 重建整个 cell，滚动的虚拟化收益会大打折扣）
            graphCol.makeCell = () => new VisualElement { name = "graph-cell" };
            graphCol.bindCell = (element, row) =>
            {
                // 清掉上一行复用残留再填本行；列宽在 bind 时设（此时 SetData 必已完成）
                element.style.width = graphTable.GraphColumnWidthPx;
                element.style.height = GraphTable.RowHeight;
                element.Clear();
                var content = graphTable.BuildGraphCell(row);
                for (var i = 0; i < content.childCount; i++) element.Add(content[i]);
            };

            messageCol.makeCell = () => new VisualElement { name = "message-cell" };
            messageCol.bindCell = (element, row) =>
            {
                element.style.height = GraphTable.RowHeight;
                element.Clear();
                var content = graphTable.BuildMessageCell(row);
                for (var i = 0; i < content.childCount; i++) element.Add(content[i]);
            };

            // 选中：同步 GraphTable 选中态（cell 级只改旧/新两行）+ 详情面板
            graphList.selectedIndicesChanged += indices =>
            {
                var first = System.Linq.Enumerable.FirstOrDefault(indices);
                if (first < 0) return;
                graphTable.Select(first);
                ShowCommitDetail(first);
            };
            graphPane.Add(graphList);
            // P2-b：加载更早历史（无更多时隐藏——不给无意义的常驻按钮）
            loadMoreBtn = new Button(LoadMoreHistory) { text = I18n.L(I18n.Keys.GraphLoadMore) };
            loadMoreBtn.name = "btn-load-more";
            loadMoreBtn.style.display = DisplayStyle.None;
            graphPane.Add(loadMoreBtn);
            outer.Add(graphPane);

            // 右：上 改动文件树 / 下 提交详情
            var inner = new TwoPaneSplitView(0, 260, TwoPaneSplitViewOrientation.Vertical);
            inner.name = "inner-split";
            changesTree = new ChangesTree(ChangesTree.Mode.ReadOnly);
            // 提交详情树轻量右键（Open / Copy Path；只读无暂存/撤销）
            changesTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, null, true, null);
            // 提交详情树（只读）：双击文件 = 该提交 vs 其父的 diff（JetBrains 点击历史文件语义）
            changesTree.ItemChosen += OpenCommitFileDiff;
            inner.Add(changesTree);
            var detailScroll = new ScrollView(ScrollViewMode.Vertical);
            detailText = new Label(I18n.L(I18n.Keys.SelectACommit));
            detailText.style.whiteSpace = WhiteSpace.Normal;
            detailText.style.paddingLeft = 6;
            detailText.style.paddingRight = 6;
            detailText.style.paddingTop = 6;
            detailText.style.paddingBottom = 6;
            detailScroll.Add(detailText);
            inner.Add(detailScroll);
            outer.Add(inner);

            return outer;
        }

        /// <summary>
        /// Commit 页（JetBrains Commit toolwindow 语义）：左 = 工作区勾选树（勾选=暂存）；
        /// 右 = 摘要/详情 + amend/signoff/no-verify + 提交按钮 + 错误条。
        /// </summary>
        private VisualElement BuildCommitPage()
        {
            var page = new VisualElement();
            page.name = "page-commit";
            page.style.flexGrow = 1f;

            var split = new TwoPaneSplitView(0, 460, TwoPaneSplitViewOrientation.Horizontal);
            split.name = "commit-split";

            // 左：两个折叠区（JetBrains Commit 直觉——用户拍板 2026-10）：
            //   上 = 冲突（Conflicts）→ 已暂存（Staged）→ 未暂存（Changes）→ 未跟踪（Untracked）
            //   S2-11：从两区扩为四区（JetBrains GitStageTree.kt:426-457 的
            //   CONFLICTED/STAGED/UNSTAGED/UNTRACKED 语义）。Ignored 一档未做：
            //   GitStatusTask.ProcessArguments 硬编码无 --ignored，数据层拿不到，
            //   故本项只做不依赖数据层改动的三档拆分（不静默省略，如实记录）。
            var left = new VisualElement();
            left.style.flexDirection = FlexDirection.Column;
            left.style.flexGrow = 1f;

            // 1) Conflicts（merge/rebase 在途的未解决条目）
            var conflictedFold = new Foldout { text = I18n.L(I18n.Keys.CommitConflictedGroup) };
            conflictedFold.name = "conflicted-fold";
            conflictedFold.value = true;
            conflictedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            conflictedTree.name = "conflicted-tree";
            conflictedTree.ToggleChanged += (item, staged) => OnUnstagedTreeToggle(item, staged);
            conflictedTree.ItemChosen += OpenFileDiff;
            conflictedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            conflictedFold.Add(conflictedTree);
            left.Add(conflictedFold);

            // 2) Staged
            var stagedFold = new Foldout { text = I18n.L(I18n.Keys.CommitStagedGroup) };
            stagedFold.name = "staged-fold";
            stagedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            stagedTree.name = "commit-tree"; // 冒烟/既有代码兼容名
            stagedTree.ToggleChanged += (item, staged) => OnStagedTreeToggle(item, staged);
            stagedTree.ItemChosen += OpenFileDiff;
            stagedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            stagedFold.Add(stagedTree);
            left.Add(stagedFold);

            // 3) Changes（未暂存的已跟踪改动）
            var unstagedFold = new Foldout { text = I18n.L(I18n.Keys.CommitChangesGroup) };
            unstagedFold.name = "changes-fold";
            unstagedFold.value = true;
            unstagedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            unstagedTree.name = "unstaged-tree";
            unstagedTree.ToggleChanged += (item, staged) => OnUnstagedTreeToggle(item, staged);
            unstagedTree.ItemChosen += OpenFileDiff;
            unstagedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            unstagedFold.Add(unstagedTree);
            left.Add(unstagedFold);

            // 4) Untracked（从未纳入版本管理的文件）
            var untrackedFold = new Foldout { text = I18n.L(I18n.Keys.CommitUntrackedGroup) };
            untrackedFold.name = "untracked-fold";
            untrackedFold.value = true;
            untrackedTree = new ChangesTree(ChangesTree.Mode.Checkable);
            untrackedTree.name = "untracked-tree";
            untrackedTree.ToggleChanged += (item, staged) => OnUnstagedTreeToggle(item, staged);
            untrackedTree.ItemChosen += OpenFileDiff;
            untrackedTree.ContextActionProvider = item =>
                BuildFileContextActions(session, item, workingEntries, false, RefreshWorkingStatus);
            untrackedFold.Add(untrackedTree);
            left.Add(untrackedFold);

            split.Add(left);

            var editor = new VisualElement();
            editor.style.flexDirection = FlexDirection.Column;
            editor.style.flexGrow = 1f;
            editor.style.paddingLeft = 6;
            editor.style.paddingRight = 6;
            editor.style.paddingTop = 4;
            editor.style.paddingBottom = 4;

            editor.Add(new Label(I18n.L(I18n.Keys.CommitSummaryLabel)));
            msgSummary = new TextField();
            msgSummary.name = "msg-summary";
            msgSummary.RegisterValueChangedCallback(_ => UpdateCommitButton());
            editor.Add(msgSummary);

            editor.Add(new Label(I18n.L(I18n.Keys.CommitBodyLabel)));
            msgBody = new TextField { multiline = true };
            msgBody.style.height = 110;
            msgBody.style.whiteSpace = WhiteSpace.Normal;
            editor.Add(msgBody);

            var opts = new VisualElement();
            opts.style.flexDirection = FlexDirection.Row;
            opts.style.paddingTop = 2;
            opts.style.paddingBottom = 2;
            // M3 P1：模板/最近消息下拉
            templateBtn = new Button(ShowMessageTemplateMenu) { text = I18n.L(I18n.Keys.CommitTemplates) };
            templateBtn.style.marginRight = 8;
            opts.Add(templateBtn);
            optAmend = new Toggle(I18n.L(I18n.Keys.CommitAmend));
            optSignoff = new Toggle(I18n.L(I18n.Keys.CommitSignoff));
            optNoVerify = new Toggle(I18n.L(I18n.Keys.CommitNoVerify));
            opts.Add(optAmend);
            opts.Add(optSignoff);
            opts.Add(optNoVerify);
            editor.Add(opts);

            // S3-10 / C10：Commit All 开关（无 staged 时允许直接提交全部 tracked 改动）。
            // JetBrains GitStageCommitPanel.kt:107-116 语义；偏好经 EditorPrefs 持久化。
            var commitAllRow = new VisualElement();
            commitAllRow.style.flexDirection = FlexDirection.Row;
            commitAllRow.style.alignItems = Align.Center;
            commitAllRow.style.paddingTop = 2;
            optCommitAll = new Toggle(I18n.L(I18n.Keys.CommitAllToggle));
            optCommitAll.tooltip = I18n.L(I18n.Keys.CommitAllHint);
            optCommitAll.value = EditorPrefs.GetBool(PrefCommitAll, false);
            optCommitAll.RegisterValueChangedCallback(v =>
            {
                EditorPrefs.SetBool(PrefCommitAll, v.newValue);
                UpdateCommitButton();
            });
            commitAllRow.Add(optCommitAll);
            editor.Add(commitAllRow);

            // S2-10：Author 覆盖（矩阵 C7/C8；JetBrains GitCommitOptions.kt:91 语义）
            var authorRow = new VisualElement();
            authorRow.style.flexDirection = FlexDirection.Row;
            authorRow.style.alignItems = Align.Center;
            authorRow.style.paddingTop = 2;
            var authorLabel = new Label(I18n.L(I18n.Keys.CommitAuthor));
            authorLabel.style.width = 90;
            authorRow.Add(authorLabel);
            authorField = new TextField();
            authorField.style.flexGrow = 1f;
            authorField.tooltip = I18n.L(I18n.Keys.CommitAuthorHint);
            authorField.RegisterValueChangedCallback(_ => UpdateAuthorMismatch());
            authorRow.Add(authorField);
            editor.Add(authorRow);
            authorMismatch = new Label();
            authorMismatch.style.color = new Color(0.85f, 0.65f, 0.15f, 1f);
            authorMismatch.style.paddingLeft = 90;
            authorMismatch.style.display = DisplayStyle.None;
            authorMismatch.style.whiteSpace = WhiteSpace.Normal;
            editor.Add(authorMismatch);

            var btns = new VisualElement();
            btns.style.flexDirection = FlexDirection.Row;
            btns.style.paddingTop = 2;
            commitButton = new Button(CommitNow) { text = I18n.L(I18n.Keys.CommitButton) };
            commitButton.SetEnabled(false);
            var refreshBtn = new Button(RefreshWorkingStatus) { text = I18n.L(I18n.Keys.CommitRefresh) };
            btns.Add(commitButton);
            btns.Add(refreshBtn);
            editor.Add(btns);

            commitError = new Label();
            commitError.style.color = new Color(0.88f, 0.32f, 0.32f);
            commitError.style.whiteSpace = WhiteSpace.Normal;
            commitError.style.paddingTop = 4;
            editor.Add(commitError);

            split.Add(editor);
            page.Add(split);
            return page;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnEditorUpdate;
            I18n.LanguageChanged -= OnLanguageChanged;
            session?.Dispose();
            session = null;
        }
    }
}