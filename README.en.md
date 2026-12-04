# Unity Git Better GUI

[![Unity batchmode smoke](https://github.com/VRChatCN-Kipfel/unity-git-bettergui/actions/workflows/unity-smoke.yml/badge.svg)](https://github.com/VRChatCN-Kipfel/unity-git-bettergui/actions/workflows/unity-smoke.yml)

[简体中文](README.md) | English

Save project versions, review changes, recover files, and resolve Git conflicts in the Unity Editor. The workspace opens on Changes, with History and Repository Tools one tab away.

![Git workspace showing the history graph, file diff, and commit details](.github/README/history-and-diff.png)

Review branch merges, select a historical file, and compare changes in one workspace. Screenshots use a fictional Unity demonstration project; the UI is shown in Simplified Chinese.

Built on top of [`com.spoiledcat.git.api`](https://github.com/spoiledcat/git-for-unity) (MIT) as the engine;
this package embeds the API's Editor sources so no extra dependency resolution is needed.

## Features

- Three-pane tool window: graph with branch swimlanes / file tree / commit detail
- Visual diff viewer with hunk-level **view / stage / unstage**
- 3-way merge conflict window (ours / theirs / merge base) with delete-handling
- Full **merge & rebase conflict workflows** — resolve, continue, abort; conflict badge turns green when resolved
- Blame sidebar, remote management window, tag/branch management (list + context menu)
- Graph shows branches, tags **and** remote-tracking refs without stash pollution
- The top-level Git menu uses Simplified Chinese. Switch the package windows to English under **Git → 界面语言 (Language)…**.

## Requirements

- **Unity 2022.3 LTS or newer** (Editor tool window; not a runtime package)
- **Git on PATH** — no bundled git; no remote/network access required beyond what Git itself does
- Windows first-class (macOS untested but not intentionally blocked)

## Installation (UPM)

If you have a `.tgz` package, choose **Window → Package Manager → + → Add package from tarball…** and select the file. Keep it where Unity can read it.

You can also use **Add package from git URL…** for a published tag. For example, this URL installs `v0.1.0`.

```text
https://github.com/VRChatCN-Kipfel/unity-git-bettergui.git#v0.1.0
```

## Save your first version

Choose **Git → 新手引导** (Beginner guide) to follow the steps in Unity. You can skip or reopen the guide at any time.

1. Open **Git → 改动** (Changes). If your project needs a Git repository, click **Start version history**.
2. In **Changes**, check the files to save, enter a summary, and commit. The window prompts for a name and email if Git needs them.
3. Choose **View saved version** when the commit completes. In **History** you can compare files, save a copy of a historical file, or export a whole version as a ZIP.

Open **Git → 导入历史** (Import history) and choose ZIPs or folders, SVN, or Unity Version Control to import into a new project. Use **Git → 历史列设置** (History columns) or **History → View options** in the workspace to adjust author and date columns.

## Interface tour

These screenshots use fictional project content and a sample identity.

### Compare three sides of a conflict

![Three-way conflict view showing the common ancestor, ours, and theirs](.github/README/merge-conflicts.png)

Compare the common ancestor with both sides, then accept a side or choose individual conflict blocks. The example retains 26 unresolved conflicts; it shows the resolution controls, not a completed resolution.

### Open common tools from the Git menu

![Git menu with workspace, history import, column settings, and language commands](.github/README/git-menu.png)

Use Unity's top-level **Git** menu to open the workspace, import history, configure history columns, or start the beginner guide. The screenshot expands the same registered menu items from a temporary demonstration window; that window is not part of the plugin.

### Turn older backups into version history

![History importer with ZIP and folder, SVN, and Unity Version Control sources](.github/README/history-import.png)

Import history from ZIP backups, Unity project folders, SVN, or Unity Version Control into a new project. The original project is not used as the import destination.

## Roadmap & contributing

See [ROADMAP.md](ROADMAP.md). Immediate community-help items (M4):

- **Project icons** — asset status indicators in the Project window
- ~~**One-click ignore template**~~ — **shipped** (M4). **Git → 忽略规则模板…** (Ignore templates). Contribute a template with one `*.gitignore` file plus an optional `*.meta.json` — see [CONTRIBUTING.md](CONTRIBUTING.md)
- ~~**Localization**~~ — **framework shipped** (M4). **Git → 界面语言 (Language)…**. Contribute a language with one `<lang>.json` file. The window shows translation coverage. See [CONTRIBUTING.md](CONTRIBUTING.md)
- **Side-by-side diff** capstone

Issues and PRs welcome. Keep one PR to one change type; small focused commits are appreciated. Contributor-facing templates live in [.github/](.github/) and the guide in [CONTRIBUTING.md](CONTRIBUTING.md) / [CONTRIBUTING.zh.md](CONTRIBUTING.zh.md).

## License

MIT — see [LICENSE.md](LICENSE.md). The embedded engine
[`com.spoiledcat.git.api`](Editor/Api/LICENSE.md) and its dependency
`com.unity.editor.tasks` (in `Editor/Api/com.unity.editor.tasks/LICENSE.md`) are MIT as well.