# Unity Git Better GUI

[![Unity batchmode smoke](https://github.com/VRChatCN-Kipfel/unity-git-bettergui/actions/workflows/unity-smoke.yml/badge.svg)](https://github.com/VRChatCN-Kipfel/unity-git-bettergui/actions/workflows/unity-smoke.yml)

简体中文 | [English](README.en.md)

在 Unity 编辑器内保存工程版本、查看改动、找回旧文件和处理 Git 冲突。主窗口提供「改动」「历史」和「仓库工具」三个入口。

![Git 工作台的历史图谱、文件差异和提交说明](.github/README/history-and-diff.png)

在同一个工作台查看分支合并图谱、选择历史文件并对比改动。截图来自虚构的 Unity 演示工程。

引擎基于 [`com.spoiledcat.git.api`](https://github.com/spoiledcat/git-for-unity)（MIT）；
本包内嵌其 Editor 源码，无需额外依赖解析。

## 环境要求

- **Unity 2022.3 LTS 及以上**（编辑器工具窗，非运行时包）
- **系统 PATH 中可用 git** —— 不捆绑 git；除 git 自身外不发起任何网络请求
- Windows 为一等公民（macOS 未测试，但未刻意屏蔽）

## 安装（UPM）

如果你拿到了 `.tgz` 安装包，在 Unity 的 **Window → Package Manager → + → Add package from tarball…** 中选中该文件。文件需要保留在 Unity 可读取的位置。

已发布的版本也可从 **Add package from git URL…** 安装。比如，用下列地址安装 `v0.1.0`。

```text
https://github.com/VRChatCN-Kipfel/unity-git-bettergui.git#v0.1.0
```

## 保存第一版

在 **Git → 新手引导** 跟随 Unity 窗口中的提示操作。可以随时跳过或重新打开引导。

1. 打开 **Git → 改动**。如果工程还没有 Git 仓库，点击「启用版本管理」。
2. 在「改动」页勾选要保存的文件，填写提交摘要并点击提交。如果 Git 需要姓名和邮箱，窗口会提示填写。
3. 提交完成后点击「查看刚保存的版本」。在「历史」选择某个版本，可以比较文件、另存旧文件或导出整版 ZIP。

在 **Git → 导入历史** 选择 ZIP 或 Unity 工程目录、SVN 或 Unity Version Control 导出文件，再指定新工程目录。在 **Git → 历史列设置** 或工作区的「历史 → 显示选项」调整作者和日期列。

## 功能特性

- 三栏工具窗：泳道式提交图谱 / 文件树 / 提交详情
- 可视化 diff 查看器：hunk 级 **查看 / 暂存 / 取消暂存**
- 3-way 冲突窗口（ours / theirs / 合并基线），含删除处理
- 完整 **merge & rebase 冲突流程** —— 解决、继续、中止；冲突清零后徽标转绿
- blame 侧栏、远程仓库管理窗口、标签 / 分支管理（列表 + 右键菜单）
- 图谱覆盖分支、标签与远端追踪引用，且不混入 stash 节点
- 顶栏 Git 菜单使用简体中文。在 **Git → 界面语言 (Language)…** 切换插件窗口的语言。

## 界面展示

以下截图均使用虚构工程和示例身份，不包含真实项目内容。

### 对照三方内容处理冲突

![共同祖先、你的版本和他们的版本三方冲突视图](.github/README/merge-conflicts.png)

对照共同祖先与双方内容，选择保留哪一侧或进入逐块选择。示例保留了 26 个未解决冲突，画面展示的是处理入口，而非已解决结果。

### 从 Git 菜单进入常用功能

![Git 菜单中的工作台、历史导入、列设置和语言入口](.github/README/git-menu.png)

从 Unity 顶栏的 **Git** 菜单打开工作台、导入历史、设置历史列或启动新手引导。截图通过临时演示窗口展开同一套已注册菜单项，演示窗口不属于插件功能。

### 将旧备份迁入版本历史

![历史导入窗口的 ZIP 和目录、SVN 与 Unity Version Control 入口](.github/README/history-import.png)

从 ZIP 备份、Unity 工程目录、SVN 或 Unity Version Control 导入历史，写入一个新工程。原工程不会作为迁入目标。

## 路线图与贡献

详见 [ROADMAP.md](ROADMAP.md)。近期社区可参与项（M4）：

- **Project 资产图标** —— 在 Project 窗口展示文件 / 目录的 git 状态标记
- ~~**一键 ignore 模板**~~ —— **已交付**（M4）。在 **Git → 忽略规则模板…** 选择模板。贡献一个模板只需一个 `*.gitignore` 文件加一个可选的 `*.meta.json`，见 [CONTRIBUTING.zh.md](CONTRIBUTING.zh.md)
- ~~**本地化**~~ —— **框架已交付**（M4）。在 **Git → 界面语言 (Language)…** 选择语言。贡献一门语言只需一个 `<lang>.json` 文件，界面会显示翻译覆盖率。见 [CONTRIBUTING.zh.md](CONTRIBUTING.zh.md)
- **side-by-side 对比** 压轴

欢迎 Issue 与 PR：一个 PR 只交一类变更，鼓励小而聚焦的提交。面向贡献者的模板在 [.github/](.github/)，指南见 [CONTRIBUTING.zh.md](CONTRIBUTING.zh.md) / [CONTRIBUTING.md](CONTRIBUTING.md)。

## 许可证

MIT —— 见 [LICENSE.md](LICENSE.md)。内嵌引擎
[`com.spoiledcat.git.api`](Editor/Api/LICENSE.md) 与其依赖
`com.unity.editor.tasks`（`Editor/Api/com.unity.editor.tasks/LICENSE.md`）同为 MIT。