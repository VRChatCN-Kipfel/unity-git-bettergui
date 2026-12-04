using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace KF.GitUI
{
    /// <summary>
    /// 轻量 i18n：内置英文键表 + L(key) 取值；M4 中文 bundle 通过 SetTranslations 切换。
    /// 键 => 默认英文文案；缺失键返回键名并告警（冒烟可据此抓漏键）。
    /// </summary>
    /// <remarks>
    /// 术语定则（翻译唯一依据，M4 统一评审；代码内勿散落译法）：
    ///   fetch → 提取        revert → 撤销变动      commit → 提交
    ///   stage → 暂存        unstage → 取消暂存     checkout → 检出
    ///   branch → 分支       tag → 标签             merge → 合并
    ///   reset → 重置        stash → 贮藏           remote → 远程
    ///   2FA → 备选          index → 索引           worktree → 工作树
    /// 原则：动词一致、术语唯一；JetBrains 官方中文优先，冲突时以本表为准。
    /// Unity 顶栏 Git 菜单使用静态简体中文路径，窗口内文案使用语言包。
    /// </remarks>
    public static partial class I18n
    {
        private static readonly Dictionary<string, string> Table =
            new Dictionary<string, string>(System.StringComparer.Ordinal)
            {
                // -- 窗口 --
                [Keys.WindowTitle] = "Git Better GUI",
                [Keys.GuideTitle] = "Save a version",
                [Keys.GuideOffer] = "Select files, save a version, and find it in History.",
                [Keys.GuideStart] = "Start guide",
                [Keys.GuideSkip] = "Skip",
                [Keys.GuideDone] = "Done",
                [Keys.GuideSetup] = "Choose Start version history to enable Git for this project.",
                [Keys.GuideSetupRetry] = "Check the setup message and try again when you’re ready.",
                [Keys.GuideLoading] = "Git is setting up this project…",
                [Keys.GuideReturn] = "Return to Changes to continue the guide.",
                [Keys.GuideSelect] = "Expand a group and check the files to include in this version.",
                [Keys.GuideClean] = "There are no changes to save. Edit or add a project file, then return to Changes.",
                [Keys.GuideSummary] = "Write a short summary so you can identify this version in History.",
                [Keys.GuideIdentity] = "Enter a name and email for the commit, then use the save button below.",
                [Keys.GuideSave] = "Review the checked files and summary, then click the save button.",
                [Keys.GuideSaving] = "Git is updating the selection or saving the version…",
                [Keys.GuideReview] = "This version is saved on this computer. Use the highlighted button to open History.",
                [Keys.GuideComplete] = "You found the saved version in History. Select a file to see what changed.",
                [Keys.GuideHistoryWithoutSelection] = "The version is saved on this computer. Find it in History using its summary.",
                [Keys.GuideStatusFailed] = "Check the error in Changes, then refresh the file list.",
                [Keys.GuideConflict] = "Finish the Git operation in progress before saving a new version.",
                [Keys.GuideDetached] = "Switch to a branch, or save this version as a new branch, to continue.",
                [Keys.GuideAmend] = "Turn off Amend to save a new version.",
                [Keys.GuideCommitAll] = "Turn off Commit All to save the files you check.",
                [Keys.SetupTitle] = "Keep versions of this project",
                [Keys.SetupDescription] = "Start a local Git history for this Unity project. If the project has no .gitignore, we’ll add rules for Unity’s generated folders.",
                [Keys.SetupStart] = "Start version history",
                [Keys.SetupStarting] = "Creating the local repository…",
                [Keys.SetupFailed] = "Couldn’t open version history",
                [Keys.SetupRetry] = "Check again",
                [Keys.SetupGitTitle] = "Install Git to get started",
                [Keys.SetupGitDescription] = "Install or update Git so Unity can find it on PATH. If you just installed it, restart Unity before trying again.",
                [Keys.SetupInstallGit] = "Download Git",
                [Keys.FirstVersionDescription] = "You can now save the first version. Review and select the files you want to keep.",
                [Keys.FirstVersionReview] = "Review files for the first version",
                [Keys.FirstVersionSummary] = "First version",
                [Keys.SelectACommit] = "select a commit",
                [Keys.ExportVersionZip] = "Export version as ZIP…",
                [Keys.ExportVersionZipHint] = "Packages this version using Git’s archive rules. Fetch Git LFS content and submodules separately when needed.",
                [Keys.ExportVersionZipInProgress] = "Exporting version {0}…",
                [Keys.ExportVersionZipDone] = "Saved {0}",
                [Keys.ExportVersionZipFailed] = "Couldn’t export this version",
                [Keys.ExportVersionZipReveal] = "Show ZIP in folder",
                [Keys.HistoryImportTitle] = "Import History",
                [Keys.HistoryImportOpen] = "Import history…",
                [Keys.HistoryImportOrder] = "Order the snapshots from oldest to newest. The new project uses the files from the last snapshot. Unity caches and old version-control metadata are skipped.",
                [Keys.HistoryImportAddZip] = "Add ZIP…",
                [Keys.HistoryImportAddFolder] = "Add project folder…",
                [Keys.HistoryImportEarlier] = "Move earlier",
                [Keys.HistoryImportLater] = "Move later",
                [Keys.HistoryImportRemove] = "Remove",
                [Keys.HistoryImportEmpty] = "Drop ZIP backups or Unity project folders here.",
                [Keys.HistoryImportDropReady] = "Release to check the files and folders",
                [Keys.HistoryImportInspectPartial] = "Added {0} snapshots. Could not add {1} sources.",
                [Keys.HistoryImportRowDetails] = "{0} files · source modified {1}",
                [Keys.HistoryImportZipRoot] = "Project folder in ZIP · {0}",
                [Keys.HistoryImportDestination] = "New project folder",
                [Keys.HistoryImportChooseParent] = "Choose parent folder…",
                [Keys.HistoryImportDestinationRequired] = "Enter the full path for a new project folder.",
                [Keys.HistoryImportDestinationOccupied] = "A file or folder already uses this path. Choose another project folder or enter a new name.",
                [Keys.HistoryImportResultLocation] = "Imported project location",
                [Keys.HistoryImportConfirm] = "Import into new project",
                [Keys.HistoryImportIdentityHint] = "The new project records this name and email on imported commits.",
                [Keys.HistoryImportInspecting] = "Checking snapshots…",
                [Keys.HistoryImportInspectFailed] = "Some sources could not be added.",
                [Keys.HistoryImportProgress] = "Imported {0} of {1} versions",
                [Keys.HistoryImportDone] = "Created a project with {0} versions.",
                [Keys.HistoryImportFailed] = "Couldn’t import history",
                [Keys.HistoryImportReveal] = "Show new project in folder",
                [Keys.HistoryImportMissingGit] = "Install Git and restart Unity before importing history.",
                [Keys.HistoryImportSnapshots] = "ZIPs and folders",
                [Keys.HistoryImportSvn] = "SVN",
                [Keys.HistoryImportUvcs] = "Unity Version Control",
                [Keys.UvcsImportDetails] = "Run cm fast-export <repository> <file> to make a full export with file contents. Omit --nodata and incremental marks. Leave the branch blank to open main, master, or the only branch in the export.",
                [Keys.UvcsImportDocs] = "Unity export instructions",
                [Keys.UvcsImportSource] = "Export file",
                [Keys.UvcsImportBrowse] = "Choose export…",
                [Keys.UvcsImportBranch] = "Branch to open (optional)",
                [Keys.UvcsImportIdentityHint] = "The export supplies the original commit identities. This name and email are used for future commits in the new project.",
                [Keys.UvcsImportChooseBranch] = "Enter a branch from the export. Available branches include {0}.",
                [Keys.UvcsImportProjectMissing] = "Branch {0} has no Unity project at its root. Choose a branch with ProjectSettings/ProjectVersion.txt.",
                [Keys.UvcsImportProjectVersionEmpty] = "ProjectSettings/ProjectVersion.txt is empty on branch {0}. Create a full export without --nodata and select it here.",
                [Keys.UvcsImportWorking] = "Importing the export and checking Git history…",
                [Keys.UvcsImportDone] = "Imported {0} commits. The new project opens on {1}.",
                [Keys.SvnImportSource] = "Project URL or working copy",
                [Keys.SvnImportWorkingCopy] = "Choose working copy…",
                [Keys.SvnImportClient] = "SVN executable",
                [Keys.SvnImportChooseClient] = "Choose executable…",
                [Keys.SvnImportClientHint] = "Use the full path to the SVN client or leave this empty to use svn from PATH.",
                [Keys.SvnImportInspect] = "Read revisions",
                [Keys.SvnImportInspecting] = "Reading SVN revisions…",
                [Keys.SvnImportInspectFailed] = "Couldn’t read the SVN history",
                [Keys.SvnImportDetails] = "Imports the selected project path as a single Git history. Author names, dates, and messages are kept. Git uses placeholder author emails. Branches, tags, and externals require separate migration.",
                [Keys.SvnImportRevisionRange] = "{0} revisions · r{1} to r{2} · inspected at r{3}",
                [Keys.SvnImportNoAuthor] = "Author unavailable",
                [Keys.SvnImportNoDate] = "Date unavailable",
                [Keys.SvnImportNoMessage] = "No message",
                [Keys.SvnImportMessage] = "Revision message",
                [Keys.SvnImportIdentityHint] = "The new project records this name and email as the Git committer.",
                [Keys.SvnImportAuthentication] = "SVN sign-in (optional)",
                [Keys.SvnImportUsername] = "SVN username",
                [Keys.SvnImportPassword] = "SVN password",
                [Keys.SvnImportAuthHint] = "Leave both fields empty to use authentication configured in the SVN client, including a client certificate. This window keeps an entered password only while it is open.",
                [Keys.SvnImportAuthRequired] = "Enter both SVN credentials, or leave both fields empty.",
                [Keys.SvnImportAuthFailed] = "SVN could not authenticate. Check the SVN username and password, then read revisions again. For SSH, check your client's SSH setup.",
                [Keys.SvnImportCertificateFailed] = "SVN could not verify the HTTPS certificate. Check the server address and configure the correct certificate authority in your SVN client, then retry.",
                [Keys.SvnImportAccessDenied] = "The SVN server denied access. Check read permission for the repository path. If the server requires a client certificate, configure it in the SVN client and retry.",
                [Keys.SvnImportSshHint] = "This URL uses the SVN client's SSH setup. Verify the host key and configure an SSH key or agent so SVN can connect without prompting.",
                [Keys.SvnImportSshFailed] = "The SVN connection over SSH failed. Check the host key, SSH username and key, then retry.",
                [Keys.SvnImportAuthScheme] = "Username and password require an SVN, HTTP, or HTTPS repository URL. Configure SSH authentication in your SVN client.",
                [Keys.SvnImportAuthRedirect] = "The SVN server redirected to a different origin. Enter the final repository URL and try again.",
                [Keys.SvnImportAuthClient] = "This SVN client cannot read the password from standard input. Select a current SVN client or use its configured authentication.",
                // -- 图谱 --
                [Keys.GraphLoading] = "Loading history…",
                [Keys.GraphLoadFailed] = "Couldn’t load history",
                [Keys.GraphEmpty] = "(no commits for this filter)",
                [Keys.GraphStatusFormat] = "{0} commits · {1} refs",
                [Keys.GraphTooltipParents] = "parents: {0}",
                [Keys.GraphTooltipFiles] = "files: {0}",
                // -- 提交详情 --
                [Keys.LoadingChanges] = "loading changes…",
                [Keys.NoChangesParsed] = "(no file changes parsed)",
                [Keys.RootCommitNote] = "(root commit — full tree vs empty)",
                [Keys.NoMergeConflicts] = "No files differ from all parents.",
                [Keys.ChangesToParent] = "Changes to parent {0}",
                [Keys.SectionMerged] = "Merged (all parents)",
                // -- 右键动作（图谱行提交语境） --
                [Keys.MenuCopyHash] = "Copy Hash",
                [Keys.MenuCopySummary] = "Copy Summary",
                [Keys.MenuNewBranch] = "New Branch…",
                [Keys.MenuNewBranchPrompt] = "New branch name (from {0}):",
                [Keys.MenuReset] = "Reset…",
                [Keys.MenuResetSoft] = "Soft",
                [Keys.MenuResetMixed] = "Mixed",
                [Keys.MenuResetHard] = "Hard",
                [Keys.MenuResetConfirm] = "Reset {0} to {1}?\n\nIndex/work tree will be modified.",
                [Keys.MenuResetHardWarn] = "DANGER: working tree changes will be discarded.",
                [Keys.MenuRevert] = "Revert Commit…",
                [Keys.MenuRevertConfirm] = "Revert commit {0}?\n\nThis creates a new commit that undoes it.",
                [Keys.MenuUncommit] = "Uncommit…",
                [Keys.MenuUncommitConfirm] = "Undo commit {0}?\n\nSoft-resets HEAD so the changes return to the staging area.",
                [Keys.MenuCherryPick] = "Cherry-Pick {0}…",
                [Keys.MenuCherryPickConfirm] = "Apply commit {0} to the current branch?",
                [Keys.MenuCheckout] = "Checkout…",
                [Keys.MenuCheckoutConfirm] = "Open version {0} in this project?\n\nGit will use a detached HEAD. You can save the current version as a branch or switch to an existing branch from the workspace.",
                [Keys.DetachedStatus] = "Viewing version {0} outside a branch (detached HEAD).",
                [Keys.DetachedSaveBranch] = "Save as branch…",
                [Keys.DetachedSwitchBranch] = "Switch to branch…",
                [Keys.DetachedBranchName] = "Name a new branch for this version. Git will switch to it.",
                [Keys.DetachedHeadChanged] = "The active version or Git operation changed. Review the current workspace before trying again.",
                [Keys.DetachedNoBranches] = "No local branches available",
                [Keys.DetachedSaveBeforeSwitch] = "This commit has no branch or tag. Save it as a branch before switching.",
                [Keys.DialogOk] = "OK",
                [Keys.DialogCancel] = "Cancel",
                [Keys.MenuOpFailedTitle] = "Git operation failed",
                // -- 窗口 Tab / Commit 页 --
                [Keys.TabLog] = "History",
                [Keys.TabCommit] = "Changes",
                [Keys.TabCommitCount] = "Changes ({0})",
                [Keys.HistoryViewOptions] = "View options",
                [Keys.ChangesSelectionHint] = "Check files to include them in the commit. Space toggles the selected row.",
                [Keys.CommitNothingSelectedHint] = "No files selected for commit.",
                [Keys.ChangesPreviewSelectFile] = "Select a changed file to compare it.",
                [Keys.ChangesPreviewStaged] = "Staged changes",
                [Keys.ChangesPreviewUnstaged] = "Unstaged changes",
                [Keys.ChangesPreviewNew] = "New file",
                [Keys.ChangesPreviewOpen] = "Open comparison…",
                [Keys.ChangesPreviewResolve] = "Resolve conflicts…",
                [Keys.ChangesPreviewConflict] = "This file has unresolved changes. Open the conflict resolver to review both sides.",
                [Keys.ChangesPreviewIgnored] = "This file matches a Git ignore rule.",
                [Keys.HistoryPreviewSelectFile] = "Select a file from this version to review its changes.",
                [Keys.HistoryPreviewFirstVersion] = "First version · {0}",
                [Keys.HistoryPreviewToParent] = "Compared with {0} · version {1}",
                [Keys.HistoryPreviewCompareWorking] = "Compare with working copy",
                [Keys.HistoryPreviewCommitChanges] = "Show changes in this commit",
                [Keys.HistoryPreviewToWorking] = "Version {0} → working copy",
                [Keys.HistoryPreviewDeletedToWorking] = "Before deletion ({0}) → working copy",
                [Keys.HistoryPreviewWorkingMissing] = "No file at this path in the working copy.",
                [Keys.HistoryPreviewWorkingDirectory] = "The working-copy path is now a directory.",
                [Keys.HistoryOpenWorkingFile] = "Open working copy of file",
                [Keys.HistorySaveFileCopy] = "Save version as a copy…",
                [Keys.HistoryRestoreAsset] = "Restore to original path",
                [Keys.HistoryRestoreAssetHint] = "Recover version {0} with its original Unity metadata. The restored asset appears in Changes.",
                [Keys.HistoryRestoringAsset] = "Restoring {0} from {1}…",
                [Keys.HistoryRestoredAsset] = "Restored {0}. Review it in Changes before committing.",
                [Keys.HistoryRevealRestoredAsset] = "Show restored asset",
                [Keys.HistoryRestoreFailed] = "Couldn’t restore the asset",
                [Keys.HistoryRestoreOutsideAssets] = "Choose an asset from this Unity project's Assets folder.",
                [Keys.HistoryRestoreFolderUnavailable] = "The original folder is missing or is a link. You can still save a copy.",
                [Keys.HistoryRestoreExistingAsset] = "A file or folder already occupies this path. Save a separate copy to review it.",
                [Keys.HistoryRestoreMissingMeta] = "This version is missing a regular asset file or valid Unity metadata. You can still save a file copy.",
                [Keys.HistoryRestoreMetaConflict] = "The existing .meta differs from the historical version. Save a separate copy to review it.",
                [Keys.HistoryRestoreGuidConflict] = "The historical GUID already belongs to {0} in this project.",
                [Keys.HistoryRestoreLfs] = "This version contains a Git LFS pointer. Retrieve the original content with Git LFS.",
                [Keys.HistorySaveDeletedFileCopy] = "Save copy from before deletion…",
                [Keys.HistorySaveFileHint] = "Saves the file as stored in Git. Retrieve large-file content through Git LFS when needed.",
                [Keys.HistorySavingFile] = "Saving {0}…",
                [Keys.HistorySavedFile] = "Saved a copy of {0}",
                [Keys.HistorySaveFileFailed] = "Couldn’t save this historical file",
                [Keys.HistorySaveChooseNewName] = "Choose a new file name or save in another folder.",
                [Keys.HistoryRevealSavedFile] = "Show copy in folder",
                [Keys.CommitSummaryLabel] = "Summary",
                [Keys.CommitBodyLabel] = "Description",
                [Keys.CommitDraftRestored] = "Restored your commit draft from this Unity session.",
                [Keys.CommitAmend] = "Amend",
                [Keys.CommitSignoff] = "Sign off",
                [Keys.CommitNoVerify] = "No verify (skip hooks)",
                [Keys.CommitButton] = "Commit",
                [Keys.CommitInProgress] = "Saving commit…",
                [Keys.CommitUpdatingSelection] = "Updating selected files…",
                [Keys.CommitKeyboardHint] = "Press {0} in the summary or description to submit.",
                [Keys.CommitSaved] = "Saved ‘{0}’",
                [Keys.CommitViewSaved] = "View saved version",
                [Keys.CommitSavedHistoryUnavailable] = "The version was saved. History couldn’t show it yet.",
                [Keys.CommitIdentityDescription] = "Git needs a name and email for the commit record. These settings apply to this repository.",
                [Keys.CommitIdentityName] = "Name",
                [Keys.CommitIdentityEmail] = "Email",
                [Keys.CommitIdentitySave] = "Save identity and commit",
                [Keys.CommitIdentityInvalid] = "Enter a name and a valid email address.",
                [Keys.CommitRefresh] = "Refresh",
                [Keys.CommitClean] = "Working tree clean",
                [Keys.CommitNoChanges] = "(no unstaged changes)",
                [Keys.CommitNothingStaged] = "Nothing staged — stage files first (check the boxes below).",
                [Keys.CommitConflictInProgress] = "Merge/rebase in progress — resolve all conflicts and stage the resolved files first.",
                [Keys.CommitStagedGroup] = "Staged",
                [Keys.CommitChangesGroup] = "Changes",
                [Keys.CommitGpgHint] = "GPG signing failed — check gpg-agent / private key, or disable signing.",
                [Keys.CommitTemplates] = "Templates ▾",
                [Keys.CommitRecentMessages] = "Recent messages",
                [Keys.CommitUseTemplate] = "Use commit template",
                [Keys.CommitNoTemplate] = "no commit.template configured",
                // -- 文件/目录语境右键 --
                [Keys.MenuStage] = "Stage",
                [Keys.MenuUnstage] = "Unstage",
                [Keys.MenuStageAll] = "Stage All",
                [Keys.MenuUnstageAll] = "Unstage All",
                [Keys.MenuRevertFile] = "Revert (discard changes)",
                [Keys.MenuDiscardConfirm] = "Discard changes for {0}?\n\nThis cannot be undone.",
                [Keys.MenuDiscardCount] = "{0} files",
                [Keys.MenuOpen] = "Open",
                [Keys.MenuCopyPath] = "Copy Path",
                [Keys.BlameTitle] = "Blame — {0}",
                [Keys.BlameJumpFailedTitle] = "Go to Commit",
                // {0} = short hash
                [Keys.BlameCommitNotLoaded] =
                    "Commit {0} is not in the loaded history of the Log window. Load more history and try again.",
                [Keys.MenuBlame] = "Blame",
                [Keys.Merge3SideDeletedOurs] = "(Ours side was deleted)",
                [Keys.Merge3SideDeletedTheirs] = "(Theirs side was deleted)",
                [Keys.BlameLoading] = "Loading blame…",
                [Keys.BlameColLine] = "Line",
                [Keys.BlameColCommit] = "Commit",
                [Keys.BlameColAuthor] = "Author",
                [Keys.BlameColContent] = "Content",
                [Keys.BlameTooltip] = "{0}\n{1}\n{2}",
                [Keys.BlameCopyHash] = "Copy Hash",
                [Keys.DiffStageHunk] = "Stage hunk",
                [Keys.DiffRevertHunk] = "Revert hunk (discard changes)",
                [Keys.DiffUnstageHunk] = "Unstage hunk",
                [Keys.CommitAuthor] = "Author",
                [Keys.CommitAuthorDate] = "Author Date",
                [Keys.CommitAuthorHint] = "Name <email>; empty = use git config",
                [Keys.CommitAuthorMismatch] = "Differs from git config user ({0})",
                [Keys.DiffPrevChange] = "prev change",
                [Keys.DiffNextChange] = "next change",
                [Keys.DiffChangePosition] = "change {0}",
                [Keys.DiffViewUnified] = "Unified",
                [Keys.DiffViewSideBySide] = "Side-by-side",
                [Keys.DiffViewThreeWay] = "Three-way",
                [Keys.DiffViewMode] = "View",
                [Keys.DiffSideOld] = "Base / Old",
                [Keys.DiffSideNew] = "New",
                [Keys.DiffSideHead] = "HEAD",
                [Keys.DiffSideStaged] = "Staged",
                [Keys.DiffSideLocal] = "Local",
                [Keys.DiffWhitespace] = "Whitespace",
                [Keys.DiffWsDefault] = "Do not ignore",
                [Keys.DiffWsTrim] = "Ignore trailing",
                [Keys.DiffWsIgnore] = "Ignore all",
                [Keys.DiffWsIgnoreBlankLines] = "Ignore blank lines",
                [Keys.Merge3BlockAcceptOurs] = "Accept Ours",
                [Keys.Merge3BlockAcceptBase] = "Accept Base",
                [Keys.Merge3BlockAcceptTheirs] = "Accept Theirs",
                [Keys.Merge3BlockProgress] = "{0}/{1} blocks decided",
                [Keys.Merge3BlockWriteBack] = "Write Resolution",
                [Keys.Merge3BlockPending] = "(undecided)",
                [Keys.Merge3BlockChanged] = "The file changed while you were reviewing it. Review its current contents and try again.",
                [Keys.CommitConflictedGroup] = "Conflicts",
                [Keys.CommitUntrackedGroup] = "Untracked",
                [Keys.CommitNoConflicts] = "(no unresolved conflicts)",
                [Keys.CommitNoUntracked] = "(no untracked files)",
                [Keys.CommitIgnoredGroup] = "Ignored",
                [Keys.CommitNoIgnored] = "(no ignored files)",
                [Keys.ChangesFromParentsShow] = "Show Changes from Parents",
                [Keys.ChangesFromParentsHidden] = "(hidden — enable \"Show Changes from Parents\" to see per-parent diffs)",
                [Keys.ChangesFromParentsLimit] = "(showing first {0} changes)",
                [Keys.GraphShowLongEdges] = "Show Long Edges",
                [Keys.GraphLongEdgesHidden] = "(long edges hidden — enable \"Show Long Edges\" to see them)",
                [Keys.DiffLoading] = "Loading diff…",
                [Keys.DiffError] = "Failed to load diff",
                [Keys.DiffTooLarge] = "File too large to show diff",
                [Keys.Merge3ConflictsGoneExternally] = "All conflicts were resolved outside this window (e.g. another git client). Close and reopen to see the current state.",
                [Keys.RefTypeHead] = "HEAD",
                [Keys.RefTypeLocal] = "local branch",
                [Keys.RefTypeRemote] = "remote branch",
                [Keys.RefTypeTag] = "tag",
                [Keys.CommitPinentryHint] = "gpg-agent's pinentry is unavailable or timed out. Configure a working pinentry program (e.g. GpgWindowsHello) and retry — the passphrase itself was not rejected.",
                [Keys.CommitAllToggle] = "Commit All (include unstaged tracked changes)",
                [Keys.CommitAllHint] = "Includes changes to every tracked file. To include a new file, select it under Untracked.",
                [Keys.GraphLoadMore] = "Load more history",
                [Keys.GoToHashOrRef] = "Go to Hash or Ref…",
                [Keys.GoToHashPrompt] = "Commit hash or ref name:",
                [Keys.GoToHashNotFound] = "No commit matching \"{0}\" in the loaded history.",
                [Keys.SpeedSearchHint] = "speed search: {0}",
                [Keys.CopyHashDone] = "hash copied",
                // {0} = 选中 commit 数
                [Keys.MultiSelectTitle] = "{0} commits selected",
                [Keys.MultiSelectHint] = "Single-commit files are hidden in multi-select mode.",
                [Keys.NavBack] = "Back",
                [Keys.NavForward] = "Forward",
                [Keys.MessageColumnTitle] = "Message",
                [Keys.AuthorColumnTitle] = "Author",
                [Keys.DateColumnTitle] = "Date",
                [Keys.GraphColumnWidthItem] = "Set width for {0}…",
                [Keys.GraphColumnWidthHint] = "Enter a width from {0} to {1} pixels.",
                [Keys.GraphColumnWidthInvalid] = "Enter a whole number between {0} and {1}.",
                [Keys.GraphResetColumns] = "Reset columns",
                [Keys.TemplateContribution] = "Contribute a template",
                [Keys.LanguageContribution] = "Contribute a translation",
                [Keys.LanguageCurrent] = "Current language: {0}",
                [Keys.GraphShowGraph] = "Show Graph",
                [Keys.TabNested] = "Repository tools",
                [Keys.NestedStashGroup] = "Stashes",
                [Keys.NestedStashEmpty] = "No stashes yet. Use \"Save Stash…\" to shelve current changes.",
                [Keys.NestedActionSaveStash] = "Save Stash…",
                [Keys.NestedActionApply] = "Apply",
                [Keys.NestedActionPop] = "Pop",
                [Keys.NestedActionDrop] = "Drop",
                [Keys.NestedActionClear] = "Clear All",
                [Keys.NestedActionUpdate] = "Update",
                [Keys.NestedSubmoduleGroup] = "Submodules",
                [Keys.NestedSubmoduleEmpty] = "No submodules (.gitmodules not found).",
                [Keys.NestedSubtreeGroup] = "Subtrees",
                [Keys.NestedSubtreeEmpty] = "No git-subtree entries found in history.",
                [Keys.NestedLoadFailed] = "Failed to load: {0}",
                [Keys.NestedExpandDepth] = "Nested expand depth (0 = unlimited)",
                [Keys.NestedSubmoduleNotRepo] = "(not a repository — run submodule update)",
                [Keys.NestedExpandDepthReached] = "(expand depth limit reached)",
                [Keys.NestedActionPull] = "Pull",
                [Keys.DiffStageSelectedLines] = "Stage selected lines",
                [Keys.DiffUnstageSelectedLines] = "Unstage selected lines",
                [Keys.DiffRevertSelectedLines] = "Revert selected lines",
                // {0} = 勾选的行数
                [Keys.DiffLineSelectHint] = "{0} line(s) selected.",
                [Keys.CommitDragStageHint] = "Drop to stage",
                [Keys.CommitDragUnstageHint] = "Drop to unstage",
                [Keys.CommitDragToggle] = "Enable drag to stage/unstage",
                [Keys.DetailContainedIn] = "Contained in branches",
                [Keys.DetailContainedNone] = "Contained in branches: (none)",
                [Keys.BlameIgnoreWhitespace] = "Ignore Whitespace (-w)",
                [Keys.BlameDetectMoves] = "Detect Moves (-M)",
                [Keys.BlameShowDate] = "Show Date",
                [Keys.BlameShowAuthor] = "Show Author",
                [Keys.BlameInlineDiff] = "── diff vs parent (word-level) ──\n{0}",
                [Keys.BlameInlineDiffUnavailable] = "── diff vs parent unavailable (file absent in that commit) ──",
                [Keys.DetailHash] = "Hash",
                [Keys.DetailAuthor] = "Author",
                [Keys.DetailCommitter] = "Committer",
                [Keys.DetailAuthoredDate] = "Authored",
                [Keys.DetailCommittedDate] = "Committed",
                [Keys.DetailParents] = "Parents",
                [Keys.DiffBinary] = "Binary files differ",
                [Keys.DiffNoChanges] = "(no changes for this file at this scope)",
                [Keys.MenuCompareBranch] = "Compare with Branch…",
                [Keys.MenuCreateTag] = "Create Tag…",
                [Keys.CreateTagPrompt] = "Tag name:",
                // -- 分支弹窗 / Compare --
                [Keys.BranchTitle] = "Branches",
                [Keys.BranchFilter] = "Filter",
                [Keys.BranchCurrent] = "current",
                [Keys.BranchNewLabel] = "New branch:",
                [Keys.BranchNew] = "New",
                [Keys.BranchTagLabel] = "New tag:",
                [Keys.BranchTag] = "Tag",
                [Keys.BranchDelete] = "Delete",
                [Keys.BranchDeleteConfirm] = "Delete branch {0}?",
                [Keys.BranchDeleteTagConfirm] = "Delete tag {0}?",
                [Keys.BranchDeleteForce] = "Branch {0} is not fully merged. Force delete?",
                [Keys.BranchGroupLocal] = "Local",
                [Keys.BranchGroupRemote] = "Remotes",
                [Keys.BranchGroupTags] = "Tags",
                [Keys.BranchCheckoutTagConfirm] = "Checkout tag {0}? This detaches HEAD.",
                // -- 分支面板右键动作 --
                [Keys.BranchCtxCheckout] = "Checkout",
                [Keys.BranchCtxNewFrom] = "Branch from {0}…",
                [Keys.BranchCtxUpdate] = "Update",
                [Keys.BranchCtxUpdateRebase] = "Update with Rebase",
                [Keys.BranchCtxPush] = "Push",
                [Keys.BranchCtxFetch] = "Fetch",
                [Keys.BranchCtxRename] = "Rename…",
                [Keys.BranchCtxRenamePrompt] = "New name for {0}:",
                [Keys.BranchCtxCompareWith] = "Compare with {0}…",
                [Keys.BranchCtxMergeInto] = "Merge {0} into {1}",
                [Keys.BranchCtxMergeConfirm] = "Merge {0} into {1}?",
                [Keys.BranchCtxUpstreamOps] = "Operations on {0}",
                [Keys.BranchCtxUpstreamCompare] = "Compare with upstream",
                [Keys.BranchCtxUpstreamMerge] = "Merge upstream into {0}",
                [Keys.BranchCtxPushCurrentTo] = "Push current branch to {0}",
                [Keys.BranchCtxNewBranchTitle] = "New Branch",
                [Keys.BranchCtxNoRemoteHint] = "no remote configured",
                [Keys.BranchFilterAll] = "All branches",
                [Keys.BranchFilterCurrent] = "Current branch",
                [Keys.BranchShowPanel] = "Show branches panel",
                [Keys.CompareResultTitle] = "Differences with {0}",
                [Keys.CompareNoChanges] = "(no differences)",
                [Keys.CompareBack] = "Back",
                [Keys.BranchCtxRebaseOnto] = "Rebase current branch onto {0}",
                [Keys.BranchCtxCheckoutAndRebase] = "Checkout {0} and rebase current branch onto it",
                [Keys.BranchCtxRebaseOntoUpstream] = "Rebase current branch onto {0}",
                [Keys.RebaseConflictHint] = "Rebase conflict: {0} files need resolution (see 3-way view)",
                [Keys.MergeConflictHint] = "Merge conflict: {0} files need resolution (see 3-way view)",
                [Keys.ConflictHint] = "Conflict: {0} files need resolution",
                [Keys.RebaseInProgress] = "Rebase in progress — resolve or abort/continue",
                [Keys.MergeInProgress] = "Merge in progress — resolve or abort",
                [Keys.RebaseContinue] = "Continue Rebase",
                [Keys.RebaseAbort] = "Abort Rebase",
                [Keys.Merge3Title] = "Resolve Conflicts",
                [Keys.Merge3Reading] = "Reading conflicts…",
                [Keys.Merge3Applying] = "Updating the repository…",
                [Keys.Merge3FilePosition] = "File {0} of {1} · {2}",
                [Keys.Merge3ReviewCommit] = "Review merge commit…",
                [Keys.Merge3MergeReady] = "Merge ready to commit",
                [Keys.Merge3RebaseReady] = "Rebase ready to continue",
                [Keys.Merge3ChooseBlocks] = "Choose changes by block",
                [Keys.Merge3WholeFile] = "Compare whole file",
                [Keys.Merge3KeepDeletion] = "Keep deletion ({0})",
                [Keys.Merge3NoConflicts] = "(no conflicts)",
                [Keys.Merge3File] = "Conflicts: {0}",
                [Keys.Merge3Base] = "Common ancestor",
                [Keys.Merge3BaseEmpty] = "No common version for this file",
                [Keys.Merge3Yours] = "Yours",
                [Keys.Merge3Theirs] = "Theirs",
                [Keys.Merge3AcceptOurs] = "Accept Yours",
                [Keys.Merge3AcceptTheirs] = "Accept Theirs",
                [Keys.Merge3RebaseSwapNote] = "[rebase: Yours/Theirs swapped per git semantics]",
                [Keys.Merge3AllResolved] = "All conflicts resolved — commit (merge) or continue (rebase)",
                [Keys.Merge3AllResolvedMerge] = "All conflicts are resolved. Review the changes and commit to finish merging.",
                [Keys.Merge3AllResolvedRebase] = "All conflicts resolved — press Continue Rebase to finish, or Abort to cancel",
                [Keys.MergeAbort] = "Abort",
                [Keys.MergeAbortConfirm] = "Abort the in-progress merge/rebase and return to the pre-operation state?",
                [Keys.RemoteManageTitle] = "Manage Remotes",
                [Keys.RemoteName] = "Name",
                [Keys.RemoteUrl] = "URL",
                [Keys.RemoteAdd] = "Add / Update",
                [Keys.RemoteEditUrl] = "Edit URL",
                [Keys.RemoteRemove] = "Remove",
                [Keys.RemoteRemoveConfirm] = "Remove remote {0}?\n\nThis only removes the remote definition; local branches are unaffected.",
                [Keys.RemoteNameUrlRequired] = "Name and URL are required.",
                [Keys.RemoteNone] = "(no remotes configured — use the form below to add one)",
                [Keys.RemoteAdded] = "Remote {0} added.",
                [Keys.RemoteUpdated] = "Remote {0} URL updated.",
                [Keys.RemoteRemoved] = "Remote {0} removed.",
                [Keys.TagPush] = "Push tag to {0}",
                [Keys.TagPushConfirm] = "Push tag {0} to remote {1}?",
                [Keys.TagDeleteRemote] = "Delete tag on {0}",
                [Keys.TagDeleteRemoteConfirm] = "Delete tag {0} on remote {1}?",
                [Keys.TagNotOnRemote] = "Tag {0} does not exist on remote {1} (nothing to delete).",
                [Keys.TagPushed] = "Tag {0} pushed to remote {1}.",
                [Keys.TagDeletedRemote] = "Tag {0} deleted on remote {1}.",

                // -- M4 一键 ignore 模板 --
                [Keys.IgnoreTemplatesTitle] = "Ignore Templates",
                [Keys.IgnoreTemplatesButton] = "Ignore Template…",
                [Keys.IgnoreTemplatesHint] = "Built-in templates ship with the package. Drop your own under .gitui-ignore-templates/ (project, commit-friendly) or UserSettings/GitBetterGui/IgnoreTemplates/ (local only) — a template is one *.gitignore file plus an optional *.meta.json.",
                [Keys.IgnoreTemplatesDirectories] = "Built-in: {0}\nProject: {1}",
                [Keys.IgnoreTemplatesList] = "Templates",
                [Keys.IgnoreTemplatesPreview] = "Result preview",
                [Keys.IgnoreTemplatesSummary] = "{0} rule(s) will be added; {1} already present.",
                [Keys.IgnoreTemplatesWillCreate] = "This project has no .gitignore yet — it will be created with {0} rule(s).",
                [Keys.IgnoreTemplatesWillOverwrite] = "Overwrite mode — .gitignore will be replaced with {0} rule(s); the current file is backed up first.",
                [Keys.IgnoreTemplatesMode] = "Write mode",
                [Keys.IgnoreTemplatesModeMerge] = "Merge (append missing rules)",
                [Keys.IgnoreTemplatesModeOverwrite] = "Overwrite (back up first)",
                [Keys.IgnoreTemplatesWrite] = "Write .gitignore",
                [Keys.IgnoreTemplatesExport] = "Export current .gitignore as template…",
                [Keys.IgnoreTemplatesExportPrompt] = "Template id (lowercase kebab-case, e.g. my-studio-ignores):",
                [Keys.IgnoreTemplatesExportInvalid] = "Template id must be lowercase kebab-case: a–z, 0–9 and single dashes.",
                [Keys.IgnoreTemplatesExportEmpty] = "Nothing to export — this project has no .gitignore yet.",
                [Keys.IgnoreTemplatesExported] = "Exported template to {0}",
                [Keys.IgnoreTemplatesOpenFolder] = "Open project templates folder",
                [Keys.IgnoreTemplatesRescan] = "Rescan",
                [Keys.IgnoreTemplatesEmpty] = "(no templates found)",
                [Keys.IgnoreTemplatesError] = "Ignore template operation failed: {0}",
                [Keys.IgnoreTemplatesSourceBuiltIn] = "built-in",
                [Keys.IgnoreTemplatesSourceProject] = "project",
                [Keys.IgnoreTemplatesSourceUser] = "user",
                [Keys.IgnoreTemplatesCreated] = "Created .gitignore from “{0}” — {1} rule(s).",
                [Keys.IgnoreTemplatesMerged] = "Updated .gitignore from “{0}” — {1} added, {2} already present.",
                [Keys.IgnoreTemplatesOverwritten] = "Replaced .gitignore from “{0}” — {1} rule(s). Backup: {2}",
                [Keys.IgnoreTemplatesUpToDate] = "“{0}” would add nothing — .gitignore already covers it ({1} rule(s)).",

                // -- M4 界面语言（多语言贡献框架） --
                [Keys.LanguageTitle] = "Interface Language",
                [Keys.LanguageHint] = "A language pack is one <lang>.json file (flat key → text) plus an optional <lang>.meta.json. Drop it in .gitui-i18n/ (project, commit-friendly) or UserSettings/GitBetterGui/I18n/ (local only). Untranslated keys fall back to English, so a partial translation is a valid contribution.",
                [Keys.LanguageList] = "Available languages",
                [Keys.LanguageEnglish] = "English (built-in)",
                [Keys.LanguageCoverage] = "{0}/{1} keys translated",
                [Keys.LanguageMaintainers] = "maintainers: {0}",
                [Keys.LanguageFallbackNote] = "Keys you leave out fall back to English.",
                [Keys.LanguageUnknownKeys] = "{0} key(s) ignored — not present in this build",
                [Keys.LanguageInvalidKeys] = "{0} key(s) dropped — placeholder mismatch, they fall back to English",
                [Keys.LanguageApply] = "Use this language",
                [Keys.LanguageApplied] = "Interface language: {0}",
                [Keys.LanguageAppliedEnglish] = "Interface language: English (built-in)",
                [Keys.LanguageExport] = "Export skeleton for a new language…",
                [Keys.LanguageExportPrompt] = "Language code (BCP-47, e.g. zh-CN, ja-JP, pt-BR):",
                [Keys.LanguageExportDone] = "Skeleton written to {0} — replace the English values with your translation, then rescan.",
                [Keys.LanguageInvalidCode] = "Language code must look like zh-CN or ja-JP (2–3 letters, optional -Region).",
                [Keys.LanguageSkeletonEmpty] = "Cannot export a skeleton: the built-in English table is empty.",
                [Keys.LanguageSkeletonExists] = "A language pack already exists at {0} — not overwriting it.",
                [Keys.LanguageOpenFolder] = "Open project language folder",
                [Keys.LanguageRescan] = "Rescan",
                [Keys.LanguageNone] = "(no language pack found yet — export a skeleton to start one)",
                [Keys.LanguageError] = "Language pack failed: {0}",
            };

        /// <summary>英文基线快照（内置表原值）。切换语言时先整体恢复它、再叠加译文，
        /// 保证上一门语言的残留不会留在界面里。</summary>
        private static readonly Dictionary<string, string> EnglishBaseline;

        /// <summary>全部界面键，按 Keys 常量的声明顺序（只含表里确有英文文案的键）。</summary>
        private static readonly List<string> KeyList;

        /// <summary>语言偏好持久化键（EditorPrefs）。</summary>
        public const string PrefLanguage = "kf.gitui.language";

        static I18n()
        {
            EnglishBaseline = new Dictionary<string, string>(Table, System.StringComparer.Ordinal);

            // Keys 是一堆 const string，只能反射取；用 MetadataToken 排序以得到稳定的声明顺序
            // （Dictionary 的枚举顺序不可依赖，而覆盖率/骨架都要求稳定顺序）。
            var fields = typeof(Keys).GetFields(
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var ordered = new List<KeyValuePair<int, string>>();
            foreach (var field in fields)
            {
                if (!field.IsLiteral || field.FieldType != typeof(string)) continue;
                var value = field.GetRawConstantValue() as string;
                if (string.IsNullOrEmpty(value)) continue;
                ordered.Add(new KeyValuePair<int, string>(field.MetadataToken, value));
            }
            ordered.Sort((a, b) => a.Key.CompareTo(b.Key));

            KeyList = new List<string>(ordered.Count);
            foreach (var entry in ordered)
            {
                if (!Table.ContainsKey(entry.Value))
                {
                    Debug.LogWarning("[i18n] key declared without a table entry: " + entry.Value);
                    continue;
                }
                if (!KeyList.Contains(entry.Value)) KeyList.Add(entry.Value);
            }
        }

        /// <summary>当前生效的语言代码；null/空串 = 英文基线（未启用任何语言包）。</summary>
        public static string CurrentLanguage { get; private set; }

        /// <summary>语言切换完成（界面需据此重建：已构建的 UI 不会自动换文案）。</summary>
        public static event System.Action LanguageChanged;

        /// <summary>全部界面键（Keys 声明顺序，且英文表里确有文案）。</summary>
        public static IReadOnlyList<string> AllKeys
        {
            get { return KeyList; }
        }

        /// <summary>界面键总数（语言包覆盖率的分母）。</summary>
        public static int KeyCount
        {
            get { return KeyList.Count; }
        }

        /// <summary>英文基线文案（语言包的比对基准与回退来源）；键不存在返回 null。</summary>
        public static string EnglishText(string key)
        {
            string value;
            return key != null && EnglishBaseline.TryGetValue(key, out value) ? value : null;
        }

        /// <summary>
        /// 应用语言（不写 EditorPrefs）：先把表恢复到英文基线，再叠加语言包译文；
        /// 语言代码为空或找不到包时即回到英文。未提供的键天然沿用英文，因此**允许部分翻译**。
        /// </summary>
        public static void ApplyLanguage(string lang)
        {
            foreach (var kv in EnglishBaseline) Table[kv.Key] = kv.Value;

            LanguagePack pack = null;
            if (!string.IsNullOrEmpty(lang)) pack = LanguagePackLibrary.Load(lang);

            if (pack != null)
            {
                foreach (var kv in pack.Entries)
                    if (Table.ContainsKey(kv.Key)) Table[kv.Key] = kv.Value;
            }

            CurrentLanguage = pack != null ? pack.Lang : null;

            var handler = LanguageChanged;
            if (handler != null) handler();
        }

        /// <summary>显式选择语言：应用并写入 EditorPrefs（跨会话记住）。</summary>
        private static bool initializedFromPreferences;

        public static void SetLanguage(string lang)
        {
            initializedFromPreferences = true;
            ApplyLanguage(lang);
            EditorPrefs.SetString(PrefLanguage, CurrentLanguage ?? string.Empty);
        }

        /// <summary>首次打开工具时恢复语言。已保存的空字符串表示用户明确选择英语。</summary>
        public static void InitFromPreferences()
        {
            if (initializedFromPreferences) return;
            initializedFromPreferences = true;
            ApplyLanguage(EditorPrefs.HasKey(PrefLanguage)
                ? EditorPrefs.GetString(PrefLanguage)
                : GuessLanguageFromSystem());
        }

        /// <summary>系统语言 → 语言代码（没有对应语言包时 ApplyLanguage 会自动回退英文）。</summary>
        public static string GuessLanguageFromSystem()
        {
            switch (Application.systemLanguage)
            {
                case SystemLanguage.ChineseSimplified: return "zh-CN";
                case SystemLanguage.ChineseTraditional: return "zh-TW";
                case SystemLanguage.Chinese: return "zh-CN";
                case SystemLanguage.Japanese: return "ja-JP";
                case SystemLanguage.Korean: return "ko-KR";
                case SystemLanguage.German: return "de-DE";
                case SystemLanguage.French: return "fr-FR";
                case SystemLanguage.Spanish: return "es-ES";
                case SystemLanguage.Russian: return "ru-RU";
                case SystemLanguage.Portuguese: return "pt-BR";
                default: return null;
            }
        }

        /// <summary>当前生效键表（只读视图；冒烟/M4 bundle 校验用）。</summary>
        public static IReadOnlyDictionary<string, string> All => Table;

        /// <summary>
        /// M4：注入本地化 bundle。值可为空串表示"沿用英文兜底"；
        /// 未知键忽略（防止旧 bundle 键污染）。调用方负责按语言组织完整 bundle。
        /// </summary>
        public static void SetTranslations(Dictionary<string, string> translations)
        {
            if (translations == null) return;
            foreach (var kv in translations)
                if (Table.ContainsKey(kv.Key))
                    Table[kv.Key] = kv.Value ?? Table[kv.Key];
        }

        /// <summary>已告警过的缺失键（P2-d）：同键只报一次，避免在 Update/repaint
        /// 路径上每帧刷屏——早期实测拼错一个键会让控制台被同一行灌满，
        /// 反而把其它有用日志冲掉。可诊断性不降：首次仍完整打印键名。</summary>
        private static readonly HashSet<string> WarnedMissingKeys = new HashSet<string>();

        /// <summary>取键值；缺失键返回键名（+一次性告警），冒烟可断言 All 覆盖全部使用键。</summary>
        public static string L(string key)
        {
            // null 键单独处理：Dictionary.TryGetValue(null) 抛 ArgumentNullException，
            // 而本方法契约是"缺失返回键名 + 告警、不抛"——一个坏键不该炸掉整个菜单
            // （实测：Graph 列 I18nKey 为 null 时点 Columns 按钮整个菜单弹不出来）。
            // WarnedMissingKeys 也不接受 null 元素，故必须在此分支拦掉。
            if (key == null)
            {
                lock (WarnedMissingKeys)
                {
                    if (WarnedMissingKeys.Add("<null>"))
                        Debug.LogWarning("[i18n] L(null): key is null");
                }
                return string.Empty;
            }
            if (Table.TryGetValue(key, out var text)) return text;
            lock (WarnedMissingKeys)
            {
                if (WarnedMissingKeys.Add(key))
                    Debug.LogWarning("[i18n] missing key: " + key);
            }
            return key;
        }

        /// <summary>取键值并格式化（键值为 {0} 占位格式串）。</summary>
        public static string L(string key, params object[] args)
        {
            var text = L(key);
            // 占位符与参数数量不匹配时，string.Format 会抛 FormatException 并直接冒泡到 UI 层
            // （表现为用户点开窗口才炸，且栈里看不出是哪个键写错）。
            // 此处先做一次一致性检查，失败时给出可诊断信息，而不是让裸异常穿透。
            try
            {
                return string.Format(text, args);
            }
            catch (FormatException)
            {
                Debug.LogError($"[i18n] format mismatch: key '{key}' has placeholder count that does not "
                    + $"match {args.Length} argument(s). text=\"{text}\"");
                return text;
            }
        }
    }
}