# Unity Git Better GUI

[简体中文](README.zh.md) | English

Save project versions, review changes, recover files, and resolve Git conflicts in the Unity Editor. The workspace opens on Changes, with History and Repository Tools one tab away.

Built on top of [`com.spoiledcat.git.api`](https://github.com/spoiledcat/git-for-unity) (MIT) as the engine;
this package embeds the API's Editor sources so no extra dependency resolution is needed.

## Features

- Three-pane tool window: graph with branch swimlanes / file tree / commit detail
- Visual diff viewer with hunk-level **view / stage / unstage**
- 3-way merge conflict window (ours / theirs / merge base) with delete-handling
- Full **merge & rebase conflict workflows** — resolve, continue, abort; conflict badge turns green when resolved
- Blame sidebar, remote management window, tag/branch management (list + context menu)
- Graph shows branches, tags **and** remote-tracking refs without stash pollution
- English and Simplified Chinese are available under **Window → Git → Language…**.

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

1. Open **Window → Git → Git Better GUI**. If your project needs a Git repository, click **Enable version control**.
2. In **Changes**, check the files to save, enter a summary, and commit. The window prompts for a name and email if Git needs them.
3. Choose **View saved version** when the commit completes. In **History** you can compare files, save a copy of a historical file, or export a whole version as a ZIP.

Use **Window → Git → Import History…** to bring existing versions into a new project from ZIPs or folders, SVN, or a Unity Version Control export.

## Screenshots

_To be added — help wanted (M4)._

## Roadmap & contributing

See [ROADMAP.md](ROADMAP.md). Immediate community-help items (M4):

- **Project icons** — asset status indicators in the Project window
- ~~**One-click ignore template**~~ — **shipped** (M4). Window ▸ Git ▸ *Ignore Templates…*; contribute a template with one `*.gitignore` file plus an optional `*.meta.json` — see [CONTRIBUTING.md](CONTRIBUTING.md)
- ~~**Localization**~~ — **framework shipped** (M4). Window ▸ Git ▸ *Language…*; contribute a language with one `<lang>.json` file — partial translations are welcome and the window shows coverage. The zh-CN pack lands next, through this very flow. See [CONTRIBUTING.md](CONTRIBUTING.md)
- **Side-by-side diff** capstone

Issues and PRs welcome. Keep one PR to one change type; small focused commits are appreciated. Contributor-facing templates live in [.github/](.github/) and the guide in [CONTRIBUTING.md](CONTRIBUTING.md) / [CONTRIBUTING.zh.md](CONTRIBUTING.zh.md).

## License

MIT — see [LICENSE.md](LICENSE.md). The embedded engine
[`com.spoiledcat.git.api`](Editor/Api/LICENSE.md) and its dependency
`com.unity.editor.tasks` (in `Editor/Api/com.unity.editor.tasks/LICENSE.md`) are MIT as well.