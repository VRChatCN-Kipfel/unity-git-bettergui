# Unity Git Better GUI

在 Unity 编辑器内保存工程版本、查看改动、找回旧文件和处理 Git 冲突。主窗口提供「改动」「历史」和「仓库工具」三个入口。

引擎基于 [`com.spoiledcat.git.api`](https://github.com/spoiledcat/git-for-unity)（MIT）；
本包内嵌其 Editor 源码，无需额外依赖解析。

[English](README.md) | 简体中文

## 功能特性

- 三栏工具窗：泳道式提交图谱 / 文件树 / 提交详情
- 可视化 diff 查看器：hunk 级 **查看 / 暂存 / 取消暂存**
- 3-way 冲突窗口（ours / theirs / 合并基线），含删除处理
- 完整 **merge & rebase 冲突流程** —— 解决、继续、中止；冲突清零后徽标转绿
- blame 侧栏、远程仓库管理窗口、标签 / 分支管理（列表 + 右键菜单）
- 图谱覆盖分支、标签与远端追踪引用，且不混入 stash 节点
- 顶栏 Git 菜单使用简体中文。在 **Git → 界面语言 (Language)…** 切换插件窗口的语言。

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

## 截图

_待补充 —— 欢迎贡献（M4）。_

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