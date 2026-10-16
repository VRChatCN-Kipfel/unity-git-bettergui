# M5-S4-5 Nested Panel 设计（Stash / Submodule / Subtree）

> 性质：**设计决策记录 + 上游实证**，供接手会话直接开工。
> 状态：设计已与仓库作者审定，**代码未动**，本文档不提交（由 fork 会话落盘交接）。
> 范围：矩阵 F2（Stash）/ F5（Submodule）/ F6（LFS）+ F7（第 3 面板）。

---

## 0. 一句话结论

新建**常驻第 3 个 Tab「Nested」**：左 `ChangesTree` 三段（Stash / Submodules / Subtrees），
右 `DiffViewer`。Submodule 内部 diff 走**树中展开（方案 ③）**，真递归 + EditorPrefs
深度上限（默认 4，`0 = 无限`）。Subtree 判定用 `git log --grep="git-subtree-dir:"`。
LFS 拆成两项：`F6-a` 跟踪模板（先做）、`F6-b` 状态/安装（后做）。

---

## 1. 上游实证（Rebased / IntelliJ 社区版源码）

源码位置：`D:\.cache\rebased-src\plugins\git4idea`（IntelliJ 社区版本体，bazel 树）。
以下结论均读自源码，非推测。

### 1.1 Stash（F2）—— 上游有完整实现

| 关注点 | 实证 | 文件 |
|---|---|---|
| 形态 | **VCS 工具窗内的 content tab**（`TAB_NAME = "Stash"`），紧跟 Shelf（`TabOrderWeight.SHELF.weight + 1`），可与 Shelf 合并成一个 tab | `backend/src/stash/ui/GitStashContentProvider.kt` |
| tab 显隐 | `GitShowStashTabAction.update()` 里 `isStashTabVisible()` 为假则整项隐藏；`GitStashStartupActivity` 监听 stash 从无到有发 `toolWindowMappingChanged()` | `GitShowStashTabAction.kt` / `GitStashContentProvider.kt` |
| 共享 UI | `SavedPatchesUi(project, listOf(stashProvider, shelfProvider))` —— **与 Shelf 共用一棵 patches 树** | `GitStashContentProvider.kt:45` |
| 行模型 | `StashInfo(root, hash, parentHashes, authorTime, stash, branch, message)` 5+ 字段；`stash` = `stash@{n}` | `backend/src/ui/StashInfo.kt` |
| 行文本 | `**stash@{n}**: *branch*: message`（HTML 拼装） | `StashInfo.kt:22-30` |
| 节点渲染 | `<subject>  <authorTime(灰)>`，tooltip = `在 <date> <time> 创建于 stash@{n}` | `GitStashProvider.kt:147-159` |
| 操作全集 | **Drop / Pop / Apply / Unstash as…（对话框：目标分支 + pop? + keepIndex?）/ Clear（清空，按 repo root 确认）** | `GitStashActions.kt` |
| 操作前置 | `GitSingleStashAction` 限定 **只选中 1 个**（`STASH_INFO?.size == 1`）——不支持多选批量 | `GitStashActions.kt:21-40` |
| git 命令 | `stash drop <ref>` / `stash clear` / `stash pop\|apply [--index] <ref>` / `stash branch <name> <ref>` / `stash push [--keep-index] [--include-untracked] [--message m] [--pathspec-from-file=-]` | `GitStashUtils.kt` |
| diff 预览 | 三类：stash 自身 changes + **各 parent commit 的 changes**（tag 为 `Base:` 前缀）+ **vs 本地工作区**（`isCompareWithLocalInStashesEnabled`）；右侧标题 = `stash@{n}` | `GitStashProvider.kt:173-243` |
| 刷新 | 监听 **`.git/logs/refs/stash`（reflog 文件）变更** + `DebouncedUpdates` **300ms** 防抖；状态密封类 `Stashes.Loaded / Stashes.Error`（错误也上屏） | `GitStashTracker.kt` |

**对本项目的适配偏离（必须知道）**：我们没有 Shelf，**不复用** `SavedPatchesUi` 的
"多 provider 共用树"结构，单独做一棵树。这是合理简化，提交信息里要写明。

### 1.2 Submodule（F5）—— 上游几乎没有 UI

全量搜索结果：`git4idea` 内 12 个含 Submodule 的文件，**没有一个 UI 面板/action group**：

| 文件 | 是什么 |
|---|---|
| `repo/GitSubmodule.kt` | 判定"本仓是否是某仓的子模块"（路径祖先 + `.gitmodules` 路径匹配） |
| `repo/GitSubmoduleInfo.kt` | **只有 `data class GitSubmoduleInfo(val path: String, val url: String)`**——`.gitmodules` 解析结果 |
| `update/GitSubmoduleUpdater.kt` | `git submodule update --recursive`，**零调用方**（死代码/遗留） |
| `diff/GitSubmoduleContentRevision.kt`、`GitSubmoduleDiffRequestProvider.kt` | diff 侧 |
| 其余 | 测试 + working trees 提示文案 |

`backend.xml` 里 submodule 只 2 处：一个 `advancedSetting`（clone 时递归子模块）、
一个 `ChangeDiffRequestProvider`。`GitBundle.properties` 里 7 条相关文案**全是**
diff 标题后缀（`label.diff.content.title.submodule.suffix={0} (Submodule)`）、
clone 高级设置、working trees 提示——**没有任何"子模块管理面板"文案**。

> 结论：**上游社区版没有 submodule 管理面板**。所以"面板 + 树中展开"是仓库作者
> 主动选定的超越上游方案，验收标准由我们自己定，提交信息需注明"无上游参照"。

### 1.3 Subtree —— 上游零支持，但 git 有半原生查询

`plugins/` 全域搜 `subtree`，命中全是 JGit `TreeWalk.isSubtree`（遍历目录树）与
分支树模型，**与 `git subtree` 命令无关**。结论：Rebased/IntelliJ 社区版
**不支持 git subtree**。

git 侧实测（git 2.56.0.windows.2，`git subtree add --prefix=vendor/child <repo> main`）：

| 位置 | 有吗 |
|---|---|
| `.gitmodules` | ❌ 不写（submodule 与 subtree 在此分道扬镳） |
| `.gitattributes` | ❌ 不写 |
| `git config` | ❌ 不写 |
| `git notes` / `git replace` | ❌ 不用 |
| **commit message 尾部** | ✅ **三个专用键**（见下） |
| `git ls-files` | ❌ 就是普通 blob |

`git subtree add` 产生的 commit message：

```
Add 'vendor/child/' from commit '3d5c3f7…'

git-subtree-dir: vendor/child
git-subtree-mainline: c9535d122…
git-subtree-split: 3d5c3f7fa…
```

- `git-subtree-dir` = **前缀目录**（"哪块是 subtree"，是我们要的）
- `git-subtree-split` = 子仓独立 split commit（`subtree pull/push` 的对接点）
- `git-subtree-mainline` = 引入时的基线

**查询方式（原生）**：`git log --grep="git-subtree-dir:"`（实测命中）。
不是"猜"，而是有稳定格式 + 专用 grep 键。

**固有限制（UI/注释必须说明，不得假装完整识别）**：
1. 手动 `git commit` 不带这三行 → 认不出；
2. 认出的目录现在可能已不再用 subtree 管理（只是历史上被 add 过）。

### 1.4 LFS（F6）—— 上游零实现

`git4idea` 里搜 `Lfs|LFS`：**0 命中**（唯一命中的是 `hg4idea` 的 Mercurial lfs
测试数据，与 git-lfs 无关）。`GitBundle.properties` 里 `lfs` 0 命中。

> 结论：IntelliJ 社区版不内置 git-lfs。**F6 无上游 UI 可参照**，只能参照
> `git lfs` CLI 官方用法 + 本项目 UI 语言自研，提交信息需注明。

---

## 2. 仓库作者拍板的决策（全部已确认）

| # | 决策 |
|---|---|
| D1 | 新 Tab「Nested」**常驻**（空态也能创建 stash——若"有数据才显形"则用户没地方点新建，JetBrains 靠右键菜单 `Stash Files` 解决，我们做常驻更直接） |
| D2 | Submodule 内部 diff 选 **③ 树中展开**（超越上游；上游只有 diff 标题加 "(Submodule)" 后缀的 ②） |
| D3 | 展开深度：**真递归**（懒加载：展开时才拉该层，不是一次全拉）+ EditorPrefs 上限，**默认 4，`0 = 无限`** |
| D4 | Subtree 判定用 `git log --grep="git-subtree-dir:"` 解析三键 |
| D5 | Subtree **不显示内部 diff**（它的文件就在本仓 diff 里，是普通文件，展开即重复） |
| D6 | Subtree 操作只做 `pull`；`add`（改工作区结构）与 `push`（推远端）**不做** |
| D7 | LFS 拆两项：**F6-a 跟踪模板**（先做）、**F6-b 状态/安装**（后做） |
| D8 | F6-a 模板目录沿用 M4 双目录策略；内置 Unity 常用模式（草案见 §5） |
| D9 | F6-b 的 `git lfs install` **做**，但带 EditorPrefs 开关 + 确认提示（它会改用户级 `~/.gitconfig`，属全局副作用） |
| D10 | Submodule 与 Subtree **共用一块面板但不同列表段**（数据模型正交，共用的只是外壳） |

---

## 3. 架构设计

### 3.1 Tab 与外壳（复用为主）

```
GitWindow.BuildLayout()
  toolbar（+ Nested Tab 按钮）
  bodySplit（左 branchesPane / 右 pagesHost）
  pagesHost
    ├─ pageLog     （现有）
    ├─ pageCommit  （现有）
    └─ pageNested  （新，常驻）
```

- `ActivateTab(int)` 现在是 `index == 0 / index == 1` 两个 if（`Editor/GitWindow.cs:2318`），
  改成支持 3 个（顺带把 if 链改成 switch，避免第三次再加时继续堆）。
- Tab 按钮形状照 `tabLog`/`tabCommit`（`GitWindow.cs:1867-1869`）。

### 3.2 Nested 页内部

```
pageNested（TwoPaneSplitView Horizontal, 左树/右 diff）
  ├─ 左：ChangesTree（Mode 需扩，见下）
  │    ├─ 段 Stash      数据源 GitSession.StashList()
  │    ├─ 段 Submodules 数据源 .gitmodules + gitlink 状态
  │    └─ 段 Subtrees   数据源 git log --grep
  └─ 右：ScrollView + DiffViewer.Open(...)（选中项变化时重建）
```

**要改的既有组件**：

| 组件 | 改动 |
|---|---|
| `ChangesTree` | `ChangeItem` 现在只有 Path/Status，需能表达三类行：stash 行（非文件路径）、子模块节点、子仓内文件。**建议**加一个 `NestedItem` 而不是污染 `ChangeItem`——stash 没有"路径"语义，硬塞会让 ReadOnly/Checkable 两种 Mode 的逻辑都变脏 |
| `DiffViewer` | 不改组件；只需为每类行准备 diff 文本后调 `Open`（已有三栏/行级/gutter/卡片态） |

### 3.3 左树三段的数据源与 diff 取法

| 段 | 列表内容 | 选中后右侧 diff |
|---|---|---|
| **Stash** | `stash@{n}` + branch + message + 时间 | 同 JetBrains 三类：stash changes + 各 parent commit changes（tag `Base:` 前缀）+ vs 本地；右标题 `stash@{n}` |
| **Submodules** | `.gitmodules` 的 path/url + gitlink 状态（sha 前后移 / 未初始化 / 冲突） | 该行本身 = 一行 sha 变化；**展开**（③）后列出子仓内改动文件，每个文件 `git -C <subdir> diff` |
| **Subtrees** | `git log --grep="git-subtree-dir:"` 解析出的 prefix + split sha | **普通文件 diff**（subtree 文件就在本仓，无需特殊处理） |

**Submodule 展开（③）的层级与懒加载**：

```
libs/foo            ← gitlink 节点（sha abc→def）
  ▸ src/A.cs        ← 展开时才 git -C libs/foo status
  ▸ src/B.cs
    (更深层同理，按深度上限停止)
```

- 展开某节点时**才**对该层跑 `git -C <dir> status --porcelain`
- 深度上限：`kf.gitui.nested.expandDepth`（默认 4，`0 = 无限`）
- 边界：子仓未 init（空目录）→ 节点显示"未初始化"且不可展开；git 不允许循环嵌套，
  但**软链/相对路径**可能造成视觉死循环 → 深度保险丝必须留

### 3.4 刷新机制

| 段 | 触发 |
|---|---|
| Stash | 监听 `.git/logs/refs/stash` 变更 + **300ms 防抖**（照 `GitStashTracker`） |
| Submodules | `.gitmodules` 变更 + `git status` 指纹变化（复用现有 1.5s 轮询的节奏） |
| Subtrees | commit 图变化（新增 subtree merge commit 时才要重扫） |

---

## 4. 数据层 task 清单（自研，`Editor/GitExt/`）

上游 api（`Editor/Api`，子树）无任何 stash/submodule/lfs task，全部要自研。

### 4.1 Stash（第 1 批）

| Task | Git 命令 | 备注 |
|---|---|---|
| `GitStashListTask` | `stash list --pretty=format:%H:%P:%at:%gd:%s` | 5 字段对应 `StashInfo`；`%gd`=`stash@{n}`；`%s` 是 `WIP on main: …` 形状，**branch 与 message 要拆**（JetBrains 用 `SHORT_REF_LOG_SELECTOR` + `SUBJECT` 两个 option，`split(':', limit = size+1)`） |
| `GitStashPushTask` | `stash push [--keep-index] [--include-untracked] [-m msg] [-- paths…]` | 路径形态：新版 git 用 `--pathspec-from-file=-`；旧版 `endOptions()` + 相对路径（照 `createStashHandler` 的两分支） |
| `GitStashApplyTask` | `stash apply [--index] <ref>` | |
| `GitStashPopTask` | `stash pop <ref>` | 即 apply + drop |
| `GitStashDropTask` | `stash drop <ref>` | 带确认 |
| `GitStashClearTask` | `stash clear` | 带确认 |
| `GitStashBranchTask` | `stash branch <name> <ref>` | Unstash as… 的分支形态 |

**`GitSession` 封装**：`StashList()` / `StashSave(msg, keepIndex, includeUntracked, paths)` /
`StashApply(ref, keepIndex)` / `StashPop(ref)` / `StashDrop(ref)` /
`StashClear()` / `StashCreateBranch(name, ref)` / `ShowStashChanges(ref)`（取三类 diff 数据）。

**冲突处理**（`GitStashUtils.unstash` 的 detector 清单，务必移植）：
`INDEX_CONFLICT_ON_UNSTASH`、`MERGE_CONFLICT_ON_UNSTASH`、未跟踪文件被覆盖、
本地改动会被覆盖。四类各有不同提示，不能一律"失败"。

### 4.2 Submodule（第 2 批）

| Task | 命令 | 备注 |
|---|---|---|
| `GitSubmoduleStatusTask` | `submodule status [--recursive]` | 输出 `<sha> <path> (<describe>)`，**前缀字符**：空格=已初始化且一致、`+`= 检出 sha 与记录不符、`-`= 未初始化、`U`= 冲突 |
| `GitSubmoduleUpdateTask` | `submodule update [--init] [--recursive] [--remote] [-- paths…]` | |
| `.gitmodules` 解析 | 读文件即可（`GitSubmoduleInfo(path, url)`），不必开进程 | git-config 语法（`[submodule "name"] path=… url=…`） |

### 4.3 Subtree（第 3 批）

| Task | 命令 | 备注 |
|---|---|---|
| `GitSubtreeListTask` | `log --all --grep="git-subtree-dir:"` + `%H`%x1f`%s`%x1f`%b`%x00 | 解析 `git-subtree-dir/mainline/split` 三键 |
| `GitSubtreePullTask` | `subtree pull --prefix=<dir> <repo> <ref> [--squash]` | D6：只做 pull |

> **实现期实证（提交 `615fe4d`）——设计缺口：git 的 subtree 标记不含源仓 URL。**
> 实测 `git subtree add` 生成的提交 body 只有三键（`git-subtree-dir` /
> `git-subtree-mainline` / `git-subtree-split`），其中 split/mainline 是 **sha
> 而非 URL**；仓库 remote 列表与 `git config` 里也查不到 subtree 来源
> （`git config --list | grep subtree` 为空）。
> 故 pull **无法从标记恢复 URL**——Pull 改为 `PromptDialog` 询问用户输入，
> 且**不做 "Copy URL" 动作**（没有可靠 URL 可复制）。
>
> 另一处易错点（已纠正）：查 `log -1 --format=%B` 只会看到上一个提交的 body，
> 看不到 subtree 标记。要确认标记存在，必须查 `subtree add` 生成的那个提交
> （其 subject 形如 `Add 'vendor/child/' from commit '<sha>'`）。

### 4.4 LFS（第 4/5 批）

| Task | 命令 | 可验证性 |
|---|---|---|
| `GitLfsVersionTask` | `lfs version` | 本地（**复用上游 `GitClient.LfsVersion()`**，未自研） |
| ~~`GitLfsEnvTask`~~ | — | **未做**：`lfs version` 成功即代表已安装，env 无附加价值 |
| `GitLfsInstallTask` | `lfs install` | 本地，但改用户级 `~/.gitconfig`（全局副作用）→ **复用上游 `GitClient.LfsInstall()`** |
| `GitLfsTrackTask` | `lfs track "<pattern>"` | 本地（写 `.gitattributes`） |
| `GitLfsLsFilesTask` | `lfs ls-files --long` | 本地 |
| `GitLfsUntrackTask` | `lfs untrack "<pattern>"` | 本地 |

> 上游 `GitClient.LfsInstall()` 已存在（`Editor/Api/Api/Git/GitClient.cs`）——
> **已查证并复用**，`LfsVersion()` 同样复用（见提交 `44b9a9b`）。
> 调用时**不要调 `Configure(processManager)`**：`GitClient` 内部已绑定
> ProcessManager（参照 `ApplicationManagerBase` 的
> `GitClient.LfsInstall().RunSynchronously()`），且 `ITask<T>` 不实现
> `IProcessTask`，`Configure` 扩展对它不适用（编译期 CS0311 发现）。
>
> **`--long` 是必需的**（提交 `44b9a9b` 实测）：`lfs ls-files` 默认只给
> **10 位短 oid**（形如 `74f81fe167 * art.psd`），完整 oid 才能做标识/去重。
>
> 本机装有 git-lfs 3.8.0，故上表全部本地项均**已真跑通**（冒烟 61）。
> 仅 `lfs fetch/pull/push` 需 LFS 服务器——那三项按 D 系列**不做**。

---

## 5. F6-a 内置 Unity 模板草案（待作者最终确认）

`Editor/Templates/` 下已有 ignore 模板机制（M4），LFS 模板照其形。内容草案：

```gitattributes
# Unity source assets — large, binary, unmergeable
*.psd  filter=lfs diff=lfs merge=lfs -text
*.tga  filter=lfs diff=lfs merge=lfs -text
*.tif  filter=lfs diff=lfs merge=lfs -text
*.exr  filter=lfs diff=lfs merge=lfs -text
*.hdr  filter=lfs diff=lfs merge=lfs -text
*.fbx  filter=lfs diff=lfs merge=lfs -text
*.obj  filter=lfs diff=lfs merge=lfs -text
*.blend filter=lfs diff=lfs merge=lfs -text
*.wav  filter=lfs diff=lfs merge=lfs -text
*.mp3  filter=lfs diff=lfs merge=lfs -text
*.ogg  filter=lfs diff=lfs merge=lfs -text
*.aif  filter=lfs diff=lfs merge=lfs -text
*.mp4  filter=lfs diff=lfs merge=lfs -text
*.mov  filter=lfs diff=lfs merge=lfs -text
*.ttf  filter=lfs diff=lfs merge=lfs -text
*.otf  filter=lfs diff=lfs merge=lfs -text
```

**刻意不含**（有团队争议，放用户模板示例而非内置）：
`*.dll` / `*.so` / `*.a` / `*.png` / `*.jpg`（小图进 LFS 反而拖慢克隆；大图可按项目自定）。

**模板目录**（D8，照 M4 双目录）：
- 项目内、可提交：`.gitui-lfs-templates/`
- 本地：`UserSettings/GitBetterGui/LfsTemplates/`

---

## 6. i18n 键（新增，zh-CN 值随后续批量 PR）

| 键 | 英文基线 |
|---|---|
| `tab.nested` | Nested |
| `nested.stashGroup` | Stashes |
| `nested.stashEmpty` | No stashes yet. Use "Save Stash" to shelve current changes. |
| `nested.actionSaveStash` | Save Stash… |
| `nested.actionApply` | Apply |
| `nested.actionPop` | Pop |
| `nested.actionDrop` | Drop |
| `nested.actionUnstashAs` | Unstash as… |
| `nested.actionClear` | Clear All |
| `nested.submoduleGroup` | Submodules |
| `nested.submoduleEmpty` | No submodules (.gitmodules not found). |
| `nested.submoduleUninitialized` | (uninitialized) |
| `nested.actionUpdate` | Update |
| `nested.subtreeGroup` | Subtrees |
| `nested.subtreeEmpty` | No git-subtree entries found in history. |
| `nested.actionPull` | Pull |
| `nested.expandDepth` | Nested expand depth (0 = unlimited) |
| `lfs.trackGroup` | LFS tracked patterns |
| `lfs.actionInstall` | Install LFS |
| `lfs.notInstalled` | git-lfs is not installed for this user. |
| `lfs.installHint` | This writes to your global git config (~/.gitconfig). |

---

## 7. 开工顺序与提交分批

| 批 | 内容 | 依赖 |
|---|---|---|
| 1 | Stash 数据层（task + `GitSession` + 冒烟，含 5 字段解析 / 四类冲突 detector / `stash@{n}` 重排语义） | 无 |
| 2 | Stash UI（左树段 + 操作 + 刷新监听 + 空态引导） | 批 1 |
| 3 | Stash diff 预览（三类 diff + vs 本地） | 批 2 |
| 4 | Submodule 数据层（status/gitmodules 解析/update + 冒烟） | 无 |
| 5 | Nested Tab 外壳（常驻第 3 Tab + 左树右 diff 骨架 + 三段数据接入） | 批 2、4 |
| 6 | Submodule ③ 树中展开（懒加载 + 深度开关 + 边界） | 批 5 |
| 7 | Subtree 数据层 + 段（grep 解析 + pull） | 批 5 |
| 8 | F6-a LFS 跟踪模板（模板文件 + 写入 + 冒烟） | 无 |
| 9 | F6-b LFS 状态/安装（开关 + 确认 + 状态展示） | 批 8 |

> 批 1/4/8 互不依赖，可并行推进。
>
> **实际执行记录（已全部落地，8 个提交）**。顺序与上表有出入，如实记录以免误判依赖：
>
> | 实际顺序 | 内容 | 提交 |
> |---|---|---|
> | 先 | Stash 数据层 | `2809b9b` |
> | 先 | Submodule 数据层 | `9edc4cd` |
> | 先 | F6-a LFS 跟踪模板 | `2d437e4` |
> | 后 | Nested Tab 外壳 + Stash UI（即"批 5 + 批 2"合并落） | `d1d8393` |
> | 后 | Stash diff 预览 | `7467b0f` |
> | 后 | Submodule 树中展开 | `a9dcd7d` |
> | 后 | Subtree 数据层 + 段 | `615fe4d` |
> | 末 | F6-b LFS 状态/安装 | `44b9a9b` |
>
> 三项互不依赖的数据层（Stash / Submodule / LFS 模板）先并行落地，UI 依赖它们故排在后面；
> "批 5（Tab 外壳）"与"批 2（Stash UI）"合并为一次提交——外壳离开 Stash 段就是空架子，
> 分开落会出现中间态无法验收的提交。冒烟断言编号 54→61 与之对应。

---

## 8. 每批都要过的验收（项目既有纪律）

1. **两遍 batchmode**：先 `-quit` 编译，再 `-executeMethod KF.GitUI.Tests.GitSmokeTest.Run`；
   取退出码用 `Start-Process -Wait -PassThru`。
2. **新 `.cs` 要补一轮编译**才进清单（Unity 已知现象，已踩 5+ 次）。
3. **数据层必须本地 fixture 端到端**（Stash 尤其：真建 3 个 stash 验 `stash@{n}` 重排）。
4. **开关总则**：`expandDepth`、`lfsInstall` 等都要 EditorPrefs + 默认值明确 + UI 可改。
5. **注释不写决策过程**；决策写在提交信息与本文档。
6. **无上游参照的部分**（Submodule 面板/展开、Subtree 段、LFS 全部）必须在提交信息
   标注"无上游参照，设计自定"。
7. **不得为让测试过而放宽 git 安全校验**（例：禁用 `--unidiff-zero` 让无上下文 patch
   通过——那是放弃定位校验，会静默接受上下文漂移）。

---

## 9. 未决 / 待作者确认

| # | 事项 | 现状 |
|---|---|---|
| U1 | §5 内置模板清单是否要增删（尤其 `*.png`/`*.jpg` 是否按尺寸分级） | **仍开放**：按现草案落库（16 条，刻意不含 png/jpg/dll/so，理由写在模板首注释） |
| U2 | Subtree 段无命中时隐藏还是空态引导 | 已按空态引导落库（符合"不得静默消失"） |
| U3 | `Save Stash` 是否默认勾 `--include-untracked` | **仍开放**：现对话框只输 message，未提供 JetBrains 式的三个勾选 |
| U4 | Submodule 未初始化时是否提供"初始化"按钮 | 已按"仅显示未初始化"落库；段级另有 Update 按钮（`submodule update --init`）作为出口 |
| U5 | Subtree pull 的 URL 来源 | **已定案**：标记不含 URL（见 §4.3），改为询问用户输入。若未来要免输入，需另存一份映射（如 `.gitsubtree`），当前不做 |

