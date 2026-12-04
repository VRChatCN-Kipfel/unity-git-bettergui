namespace KF.GitUI
{
    /// <summary>i18n 键表（嵌套于 I18n，调用形如 I18n.Keys.Xxx）。</summary>
    public static partial class I18n
    {
        /// <summary>
        /// i18n 键表（常量）。键名对齐 JetBrains 风格：ui.&lt;区域&gt;.&lt;名称&gt;。
        /// UI 文案一律通过 I18n.L(I18n.Keys.Xxx) 取值，禁止散落硬编码（测试诊断消息除外）。
        /// </summary>
        public static class Keys
        {
        // -- 窗口 --
        public const string WindowTitle = "ui.window.title";
        public const string GuideTitle = "ui.guide.title";
        public const string GuideOffer = "ui.guide.offer";
        public const string GuideStart = "ui.guide.start";
        public const string GuideSkip = "ui.guide.skip";
        public const string GuideDone = "ui.guide.done";
        public const string GuideSetup = "ui.guide.setup";
        public const string GuideSetupRetry = "ui.guide.setupRetry";
        public const string GuideLoading = "ui.guide.loading";
        public const string GuideReturn = "ui.guide.return";
        public const string GuideSelect = "ui.guide.select";
        public const string GuideClean = "ui.guide.clean";
        public const string GuideSummary = "ui.guide.summary";
        public const string GuideIdentity = "ui.guide.identity";
        public const string GuideSave = "ui.guide.save";
        public const string GuideSaving = "ui.guide.saving";
        public const string GuideReview = "ui.guide.review";
        public const string GuideComplete = "ui.guide.complete";
        public const string GuideHistoryWithoutSelection = "ui.guide.historyWithoutSelection";
        public const string GuideStatusFailed = "ui.guide.statusFailed";
        public const string GuideConflict = "ui.guide.conflict";
        public const string GuideDetached = "ui.guide.detached";
        public const string GuideAmend = "ui.guide.amend";
        public const string GuideCommitAll = "ui.guide.commitAll";
        public const string SetupTitle = "ui.setup.title";
        public const string SetupDescription = "ui.setup.description";
        public const string SetupStart = "ui.setup.start";
        public const string SetupStarting = "ui.setup.starting";
        public const string SetupFailed = "ui.setup.failed";
        public const string SetupRetry = "ui.setup.retry";
        public const string SetupGitTitle = "ui.setup.gitTitle";
        public const string SetupGitDescription = "ui.setup.gitDescription";
        public const string SetupInstallGit = "ui.setup.installGit";
        public const string FirstVersionDescription = "ui.setup.firstVersionDescription";
        public const string FirstVersionReview = "ui.setup.firstVersionReview";
        public const string FirstVersionSummary = "ui.setup.firstVersionSummary";
        public const string SelectACommit = "ui.detail.selectACommit";
        public const string ExportVersionZip = "ui.detail.exportVersionZip";
        public const string ExportVersionZipHint = "ui.detail.exportVersionZipHint";
        public const string ExportVersionZipInProgress = "ui.detail.exportVersionZipInProgress";
        public const string ExportVersionZipDone = "ui.detail.exportVersionZipDone";
        public const string ExportVersionZipFailed = "ui.detail.exportVersionZipFailed";
        public const string ExportVersionZipReveal = "ui.detail.exportVersionZipReveal";
        public const string HistoryImportTitle = "ui.historyImport.title";
        public const string HistoryImportOpen = "ui.historyImport.open";
        public const string HistoryImportOrder = "ui.historyImport.order";
        public const string HistoryImportAddZip = "ui.historyImport.addZip";
        public const string HistoryImportAddFolder = "ui.historyImport.addFolder";
        public const string HistoryImportEarlier = "ui.historyImport.earlier";
        public const string HistoryImportLater = "ui.historyImport.later";
        public const string HistoryImportRemove = "ui.historyImport.remove";
        public const string HistoryImportEmpty = "ui.historyImport.empty";
        public const string HistoryImportDropReady = "ui.historyImport.dropReady";
        public const string HistoryImportInspectPartial = "ui.historyImport.inspectPartial";
        public const string HistoryImportRowDetails = "ui.historyImport.rowDetails";
        public const string HistoryImportZipRoot = "ui.historyImport.zipRoot";
        public const string HistoryImportDestination = "ui.historyImport.destination";
        public const string HistoryImportChooseParent = "ui.historyImport.chooseParent";
        public const string HistoryImportDestinationRequired = "ui.historyImport.destinationRequired";
        public const string HistoryImportDestinationOccupied = "ui.historyImport.destinationOccupied";
        public const string HistoryImportResultLocation = "ui.historyImport.resultLocation";
        public const string HistoryImportConfirm = "ui.historyImport.confirm";
        public const string HistoryImportIdentityHint = "ui.historyImport.identityHint";
        public const string HistoryImportInspecting = "ui.historyImport.inspecting";
        public const string HistoryImportInspectFailed = "ui.historyImport.inspectFailed";
        public const string HistoryImportProgress = "ui.historyImport.progress";
        public const string HistoryImportDone = "ui.historyImport.done";
        public const string HistoryImportFailed = "ui.historyImport.failed";
        public const string HistoryImportReveal = "ui.historyImport.reveal";
        public const string HistoryImportMissingGit = "ui.historyImport.missingGit";
        public const string HistoryImportSnapshots = "ui.historyImport.snapshots";
        public const string HistoryImportSvn = "ui.historyImport.svn";
        public const string HistoryImportUvcs = "ui.historyImport.uvcs";
        public const string UvcsImportDetails = "ui.historyImport.uvcs.details";
        public const string UvcsImportDocs = "ui.historyImport.uvcs.docs";
        public const string UvcsImportSource = "ui.historyImport.uvcs.source";
        public const string UvcsImportBrowse = "ui.historyImport.uvcs.browse";
        public const string UvcsImportBranch = "ui.historyImport.uvcs.branch";
        public const string UvcsImportIdentityHint = "ui.historyImport.uvcs.identityHint";
        public const string UvcsImportChooseBranch = "ui.historyImport.uvcs.chooseBranch";
        public const string UvcsImportProjectMissing = "ui.historyImport.uvcs.projectMissing";
        public const string UvcsImportProjectVersionEmpty = "ui.historyImport.uvcs.projectVersionEmpty";
        public const string UvcsImportWorking = "ui.historyImport.uvcs.working";
        public const string UvcsImportDone = "ui.historyImport.uvcs.done";
        public const string SvnImportSource = "ui.historyImport.svn.source";
        public const string SvnImportWorkingCopy = "ui.historyImport.svn.workingCopy";
        public const string SvnImportClient = "ui.historyImport.svn.client";
        public const string SvnImportChooseClient = "ui.historyImport.svn.chooseClient";
        public const string SvnImportClientHint = "ui.historyImport.svn.clientHint";
        public const string SvnImportInspect = "ui.historyImport.svn.inspect";
        public const string SvnImportInspecting = "ui.historyImport.svn.inspecting";
        public const string SvnImportInspectFailed = "ui.historyImport.svn.inspectFailed";
        public const string SvnImportDetails = "ui.historyImport.svn.details";
        public const string SvnImportRevisionRange = "ui.historyImport.svn.revisionRange";
        public const string SvnImportNoAuthor = "ui.historyImport.svn.noAuthor";
        public const string SvnImportNoDate = "ui.historyImport.svn.noDate";
        public const string SvnImportNoMessage = "ui.historyImport.svn.noMessage";
        public const string SvnImportMessage = "ui.historyImport.svn.message";
        public const string SvnImportIdentityHint = "ui.historyImport.svn.identityHint";
        public const string SvnImportAuthentication = "ui.historyImport.svn.authentication";
        public const string SvnImportUsername = "ui.historyImport.svn.username";
        public const string SvnImportPassword = "ui.historyImport.svn.password";
        public const string SvnImportAuthHint = "ui.historyImport.svn.authHint";
        public const string SvnImportAuthRequired = "ui.historyImport.svn.authRequired";
        public const string SvnImportAuthFailed = "ui.historyImport.svn.authFailed";
        public const string SvnImportCertificateFailed = "ui.historyImport.svn.certificateFailed";
        public const string SvnImportAccessDenied = "ui.historyImport.svn.accessDenied";
        public const string SvnImportSshHint = "ui.historyImport.svn.sshHint";
        public const string SvnImportSshFailed = "ui.historyImport.svn.sshFailed";
        public const string SvnImportAuthScheme = "ui.historyImport.svn.authScheme";
        public const string SvnImportAuthRedirect = "ui.historyImport.svn.authRedirect";
        public const string SvnImportAuthClient = "ui.historyImport.svn.authClient";

        // -- 图谱 --
        public const string GraphLoading = "ui.graph.loading";
        public const string GraphLoadFailed = "ui.graph.loadFailed";
        public const string GraphEmpty = "ui.graph.empty";
        public const string GraphStatusFormat = "ui.graph.statusFormat"; // {0}=提交数 {1}=引用数
        public const string GraphTooltipParents = "ui.graph.tooltipParents"; // {0}=父提交列表
        public const string GraphTooltipFiles = "ui.graph.tooltipFiles"; // {0}=文件数

        // -- 提交详情 --
        public const string LoadingChanges = "ui.detail.loadingChanges";
        public const string NoChangesParsed = "ui.detail.noChangesParsed";
        public const string RootCommitNote = "ui.detail.rootCommitNote";
        public const string NoMergeConflicts = "ui.detail.noMergeConflicts";
        public const string ChangesToParent = "ui.detail.changesToParent"; // {0}=父提交短号
        public const string SectionMerged = "ui.detail.sectionMerged";

        // -- 右键动作（图谱行提交语境） --
        public const string MenuCopyHash = "menu.copyHash";
        public const string MenuCopySummary = "menu.copySummary";
        public const string MenuNewBranch = "menu.newBranch";
        public const string MenuNewBranchPrompt = "menu.newBranchPrompt"; // {0}=提交短号
        public const string MenuReset = "menu.reset";
        public const string MenuResetSoft = "menu.reset.soft";
        public const string MenuResetMixed = "menu.reset.mixed";
        public const string MenuResetHard = "menu.reset.hard";
        public const string MenuResetConfirm = "menu.reset.confirm"; // {0}=短号 {1}=模式
        public const string MenuResetHardWarn = "menu.reset.hardWarn";
        public const string MenuRevert = "menu.revert";
        public const string MenuRevertConfirm = "menu.revert.confirm"; // {0}=短号
        public const string MenuUncommit = "menu.uncommit";
        public const string MenuUncommitConfirm = "menu.uncommit.confirm"; // {0}=短号
        public const string MenuCherryPick = "menu.cherryPick"; // {0}=短号
        public const string MenuCherryPickConfirm = "menu.cherryPick.confirm"; // {0}=短号
        public const string MenuCheckout = "menu.checkout";
        public const string MenuCheckoutConfirm = "menu.checkout.confirm";
        public const string DetachedStatus = "repository.detached.status";
        public const string DetachedSaveBranch = "repository.detached.saveBranch";
        public const string DetachedSwitchBranch = "repository.detached.switchBranch";
        public const string DetachedBranchName = "repository.detached.branchName";
        public const string DetachedHeadChanged = "repository.detached.headChanged";
        public const string DetachedNoBranches = "repository.detached.noBranches";
        public const string DetachedSaveBeforeSwitch = "repository.detached.saveBeforeSwitch";
        public const string DialogOk = "dialog.ok";
        public const string DialogCancel = "dialog.cancel";
        public const string MenuOpFailedTitle = "dialog.opFailedTitle";

        // -- 窗口 Tab / Commit 页 --
        public const string TabLog = "tab.log";
        public const string TabCommit = "tab.commit";
        public const string TabCommitCount = "tab.commitCount";
        public const string HistoryViewOptions = "ui.history.viewOptions";
        public const string ChangesSelectionHint = "ui.changes.selectionHint";
        public const string CommitNothingSelectedHint = "commit.nothingSelectedHint";
        public const string ChangesPreviewSelectFile = "ui.changes.preview.selectFile";
        public const string ChangesPreviewStaged = "ui.changes.preview.staged";
        public const string ChangesPreviewUnstaged = "ui.changes.preview.unstaged";
        public const string ChangesPreviewNew = "ui.changes.preview.new";
        public const string ChangesPreviewOpen = "ui.changes.preview.open";
        public const string ChangesPreviewResolve = "ui.changes.preview.resolve";
        public const string ChangesPreviewConflict = "ui.changes.preview.conflict";
        public const string ChangesPreviewIgnored = "ui.changes.preview.ignored";
        public const string HistoryPreviewSelectFile = "ui.history.preview.selectFile";
        public const string HistoryPreviewFirstVersion = "ui.history.preview.firstVersion";
        public const string HistoryPreviewToParent = "ui.history.preview.toParent";
        public const string HistoryPreviewCompareWorking = "ui.history.preview.compareWorking";
        public const string HistoryPreviewCommitChanges = "ui.history.preview.commitChanges";
        public const string HistoryPreviewToWorking = "ui.history.preview.toWorking";
        public const string HistoryPreviewDeletedToWorking = "ui.history.preview.deletedToWorking";
        public const string HistoryPreviewWorkingMissing = "ui.history.preview.workingMissing";
        public const string HistoryPreviewWorkingDirectory = "ui.history.preview.workingDirectory";
        public const string HistoryOpenWorkingFile = "ui.history.openWorkingFile";
        public const string HistorySaveFileCopy = "ui.history.saveFileCopy";
        public const string HistoryRestoreAsset = "ui.history.restoreAsset";
        public const string HistoryRestoreAssetHint = "ui.history.restoreAssetHint";
        public const string HistoryRestoringAsset = "ui.history.restoringAsset";
        public const string HistoryRestoredAsset = "ui.history.restoredAsset";
        public const string HistoryRevealRestoredAsset = "ui.history.revealRestoredAsset";
        public const string HistoryRestoreFailed = "ui.history.restoreFailed";
        public const string HistoryRestoreOutsideAssets = "ui.history.restoreOutsideAssets";
        public const string HistoryRestoreFolderUnavailable = "ui.history.restoreFolderUnavailable";
        public const string HistoryRestoreExistingAsset = "ui.history.restoreExistingAsset";
        public const string HistoryRestoreMissingMeta = "ui.history.restoreMissingMeta";
        public const string HistoryRestoreMetaConflict = "ui.history.restoreMetaConflict";
        public const string HistoryRestoreGuidConflict = "ui.history.restoreGuidConflict";
        public const string HistoryRestoreLfs = "ui.history.restoreLfs";
        public const string HistorySaveDeletedFileCopy = "ui.history.saveDeletedFileCopy";
        public const string HistorySaveFileHint = "ui.history.saveFileHint";
        public const string HistorySavingFile = "ui.history.savingFile";
        public const string HistorySavedFile = "ui.history.savedFile";
        public const string HistorySaveFileFailed = "ui.history.saveFileFailed";
        public const string HistorySaveChooseNewName = "ui.history.saveChooseNewName";
        public const string HistoryRevealSavedFile = "ui.history.revealSavedFile";
        public const string CommitSummaryLabel = "commit.summaryLabel";
        public const string CommitBodyLabel = "commit.bodyLabel";
        public const string CommitDraftRestored = "commit.draftRestored";
        public const string CommitAmend = "commit.amend";
        public const string CommitSignoff = "commit.signoff";
        public const string CommitNoVerify = "commit.noVerify";
        public const string CommitButton = "commit.commit";
        public const string CommitInProgress = "commit.inProgress";
        public const string CommitUpdatingSelection = "commit.updatingSelection";
        public const string CommitKeyboardHint = "commit.keyboardHint";
        public const string CommitSaved = "commit.saved";
        public const string CommitViewSaved = "commit.viewSaved";
        public const string CommitSavedHistoryUnavailable = "commit.savedHistoryUnavailable";
        public const string CommitIdentityDescription = "commit.identity.description";
        public const string CommitIdentityName = "commit.identity.name";
        public const string CommitIdentityEmail = "commit.identity.email";
        public const string CommitIdentitySave = "commit.identity.save";
        public const string CommitIdentityInvalid = "commit.identity.invalid";
        public const string CommitRefresh = "commit.refresh";
        public const string CommitClean = "commit.clean";
        public const string CommitNoChanges = "commit.noChanges";
        public const string CommitNothingStaged = "commit.nothingStaged";
        public const string CommitConflictInProgress = "commit.conflictInProgress";
        public const string CommitStagedGroup = "commit.stagedGroup";
        public const string CommitChangesGroup = "commit.changesGroup";
        public const string CommitGpgHint = "commit.gpgHint";

        // M3 P1 提交模板/最近消息
        public const string CommitTemplates = "commit.templates";
        public const string CommitRecentMessages = "commit.recentMessages";
        public const string CommitUseTemplate = "commit.useTemplate";
        public const string CommitNoTemplate = "commit.noTemplate";

        // -- 文件/目录语境右键 --
        public const string MenuStage = "menu.stage";
        public const string MenuUnstage = "menu.unstage";
        public const string MenuStageAll = "menu.stageAll";
        public const string MenuUnstageAll = "menu.unstageAll";
        public const string MenuRevertFile = "menu.revertFile";
        public const string MenuDiscardConfirm = "menu.discardConfirm"; // {0}=路径或文件数
        public const string MenuDiscardCount = "menu.discardCount"; // {0}=文件数
        public const string MenuOpen = "menu.open";
        public const string MenuCopyPath = "menu.copyPath";

        // M3 P2 blame
        public const string BlameTitle = "blame.title";
        public const string BlameJumpFailedTitle = "blame.jumpFailedTitle";
        public const string BlameCommitNotLoaded = "blame.commitNotLoaded";
        public const string MenuBlame = "menu.blame";
        public const string Merge3SideDeletedOurs = "merge3.sideDeletedOurs";
        public const string Merge3SideDeletedTheirs = "merge3.sideDeletedTheirs";
        public const string Merge3Base = "merge3.base";
        public const string Merge3BaseEmpty = "merge3.baseEmpty";
        public const string BlameLoading = "blame.loading";
        public const string BlameColLine = "blame.col.line";
        public const string BlameColCommit = "blame.col.commit";
        public const string BlameColAuthor = "blame.col.author";
        public const string BlameColContent = "blame.col.content";
        public const string BlameTooltip = "blame.tooltip";
        public const string BlameCopyHash = "blame.copyHash";

        // M3 hunk 操作菜单
        public const string DiffStageHunk = "diff.stageHunk";
        public const string DiffRevertHunk = "diff.revertHunk";
        public const string DiffUnstageHunk = "diff.unstageHunk";
        public const string DiffPrevChange = "diff.prevChange";
        public const string DiffNextChange = "diff.nextChange";
        public const string DiffChangePosition = "diff.changePosition";
        public const string DiffViewUnified = "diff.viewUnified";
        public const string DiffViewSideBySide = "diff.viewSideBySide";
        public const string DiffViewMode = "diff.viewMode";
        public const string DiffSideOld = "diff.sideOld";
        public const string DiffSideNew = "diff.sideNew";
        public const string DiffSideHead = "diff.sideHead";
        public const string DiffSideStaged = "diff.sideStaged";
        public const string DiffSideLocal = "diff.sideLocal";
        public const string DiffViewThreeWay = "diff.viewThreeWay";
        public const string DiffWhitespace = "diff.whitespace";
        public const string DiffWsDefault = "diff.wsDefault";
        public const string DiffWsTrim = "diff.wsTrim";
        public const string DiffWsIgnore = "diff.wsIgnore";
        public const string DiffWsIgnoreBlankLines = "diff.wsIgnoreBlankLines";
        public const string Merge3BlockAcceptOurs = "merge3.blockAcceptOurs";
        public const string Merge3BlockAcceptBase = "merge3.blockAcceptBase";
        public const string Merge3BlockAcceptTheirs = "merge3.blockAcceptTheirs";
        public const string Merge3BlockProgress = "merge3.blockProgress";
        public const string Merge3BlockWriteBack = "merge3.blockWriteBack";
        public const string Merge3BlockPending = "merge3.blockPending";
        public const string Merge3BlockChanged = "merge3.blockChanged";
        public const string CommitConflictedGroup = "commit.conflictedGroup";
        public const string CommitUntrackedGroup = "commit.untrackedGroup";
        public const string CommitNoConflicts = "commit.noConflicts";
        public const string CommitNoUntracked = "commit.noUntracked";
        public const string CommitIgnoredGroup = "commit.ignoredGroup";
        public const string CommitNoIgnored = "commit.noIgnored";
        public const string CommitPinentryHint = "commit.pinentryHint";
        public const string CommitAllToggle = "commit.allToggle";
        public const string CommitAllHint = "commit.allHint";
        public const string GraphLoadMore = "graph.loadMore";
        public const string GoToHashOrRef = "graph.goToHashOrRef";
        public const string GoToHashPrompt = "graph.goToHashPrompt";
        public const string GoToHashNotFound = "graph.goToHashNotFound";
        public const string SpeedSearchHint = "graph.speedSearchHint";
        public const string CopyHashDone = "graph.copyHashDone";
        public const string MultiSelectTitle = "graph.multiSelectTitle";
        public const string MultiSelectHint = "graph.multiSelectHint";
        public const string NavBack = "graph.navBack";
        public const string NavForward = "graph.navForward";
        public const string MessageColumnTitle = "graph.messageColumnTitle";
        public const string AuthorColumnTitle = "graph.authorColumnTitle";
        public const string DateColumnTitle = "graph.dateColumnTitle";
        public const string GraphColumnWidthItem = "graph.columnWidthItem";
        public const string GraphColumnWidthHint = "graph.columnWidthHint";
        public const string GraphColumnWidthInvalid = "graph.columnWidthInvalid";
        public const string GraphResetColumns = "graph.resetColumns";
        public const string TemplateContribution = "ui.templates.contribution";
        public const string LanguageContribution = "ui.language.contribution";
        public const string LanguageCurrent = "ui.language.current";
        public const string GraphShowGraph = "graph.showGraph";
        public const string TabNested = "tab.nested";
        public const string NestedStashGroup = "nested.stashGroup";
        public const string NestedStashEmpty = "nested.stashEmpty";
        public const string NestedActionSaveStash = "nested.actionSaveStash";
        public const string NestedActionApply = "nested.actionApply";
        public const string NestedActionPop = "nested.actionPop";
        public const string NestedActionDrop = "nested.actionDrop";
        public const string NestedActionClear = "nested.actionClear";
        public const string NestedActionUpdate = "nested.actionUpdate";
        public const string NestedSubmoduleGroup = "nested.submoduleGroup";
        public const string NestedSubmoduleEmpty = "nested.submoduleEmpty";
        public const string NestedSubtreeGroup = "nested.subtreeGroup";
        public const string NestedSubtreeEmpty = "nested.subtreeEmpty";
        public const string NestedLoadFailed = "nested.loadFailed";
        public const string NestedExpandDepth = "nested.expandDepth";
        public const string NestedSubmoduleNotRepo = "nested.submoduleNotRepo";
        public const string NestedExpandDepthReached = "nested.expandDepthReached";
        public const string NestedActionPull = "nested.actionPull";
        public const string DiffStageSelectedLines = "diff.stageSelectedLines";
        public const string DiffUnstageSelectedLines = "diff.unstageSelectedLines";
        public const string DiffRevertSelectedLines = "diff.revertSelectedLines";
        public const string DiffLineSelectHint = "diff.lineSelectHint";
        public const string CommitDragStageHint = "commit.dragStageHint";
        public const string CommitDragUnstageHint = "commit.dragUnstageHint";
        public const string CommitDragToggle = "commit.dragToggle";
        public const string DetailContainedIn = "detail.containedIn";
        public const string DetailContainedNone = "detail.containedNone";
        public const string BlameIgnoreWhitespace = "blame.ignoreWhitespace";
        public const string BlameDetectMoves = "blame.detectMoves";
        public const string BlameShowDate = "blame.showDate";
        public const string BlameShowAuthor = "blame.showAuthor";
        public const string BlameInlineDiff = "blame.inlineDiff";
        public const string BlameInlineDiffUnavailable = "blame.inlineDiffUnavailable";
        public const string ChangesFromParentsShow = "changes.showFromParents";
        public const string ChangesFromParentsHidden = "changes.fromParentsHidden";
        public const string ChangesFromParentsLimit = "changes.fromParentsLimit";
        public const string GraphShowLongEdges = "graph.showLongEdges";
        public const string GraphLongEdgesHidden = "graph.longEdgesHidden";
        public const string DiffLoading = "diff.loading";
        public const string DiffError = "diff.error";
        public const string DiffTooLarge = "diff.tooLarge";
        public const string Merge3ConflictsGoneExternally = "merge3.conflictsGoneExternally";
        public const string RefTypeHead = "refType.head";
        public const string RefTypeLocal = "refType.local";
        public const string RefTypeRemote = "refType.remote";
        public const string RefTypeTag = "refType.tag";
        public const string DetailHash = "detail.hash";
        public const string DetailAuthor = "detail.author";
        public const string DetailCommitter = "detail.committer";
        public const string DetailAuthoredDate = "detail.authoredDate";
        public const string DetailCommittedDate = "detail.committedDate";
        public const string DetailParents = "detail.parents";
        public const string CommitAuthor = "commit.author";
        public const string CommitAuthorDate = "commit.authorDate";
        public const string CommitAuthorHint = "commit.authorHint";
        public const string CommitAuthorMismatch = "commit.authorMismatch";
        public const string DiffBinary = "diff.binaryFiles";
        public const string DiffNoChanges = "diff.noChanges";
        public const string MenuCompareBranch = "menu.compareWithBranch";
        public const string MenuCreateTag = "menu.createTag";
        public const string CreateTagPrompt = "tag.prompt";

        // -- 分支弹窗 / Compare --
        public const string BranchTitle = "branch.title";
        public const string BranchFilter = "branch.filter";
        public const string BranchCurrent = "branch.current";
        public const string BranchNewLabel = "branch.newLabel";
        public const string BranchNew = "branch.new";
        public const string BranchTagLabel = "branch.tagLabel";
        public const string BranchTag = "branch.tag";
        public const string BranchDelete = "branch.delete";
        public const string BranchDeleteConfirm = "branch.deleteConfirm"; // {0}=分支名
        public const string BranchDeleteTagConfirm = "branch.deleteTagConfirm"; // {0}=标签名
        public const string BranchDeleteForce = "branch.deleteForce"; // {0}=分支名
        public const string BranchGroupLocal = "branch.groupLocal";
        public const string BranchGroupRemote = "branch.groupRemote";
        public const string BranchGroupTags = "branch.groupTags";
        public const string BranchCheckoutTagConfirm = "branch.checkoutTagConfirm"; // {0}=标签名

        // -- 分支面板右键动作 --
        public const string BranchCtxCheckout = "branch.ctx.checkout";
        public const string BranchCtxNewFrom = "branch.ctx.newFrom"; // {0}=基准分支/标签
        public const string BranchCtxUpdate = "branch.ctx.update";
        public const string BranchCtxUpdateRebase = "branch.ctx.updateRebase";
        public const string BranchCtxPush = "branch.ctx.push";
        public const string BranchCtxFetch = "branch.ctx.fetch";
        public const string BranchCtxRename = "branch.ctx.rename";
        public const string BranchCtxRenamePrompt = "branch.ctx.renamePrompt"; // {0}=分支名
        public const string BranchCtxCompareWith = "branch.ctx.compareWith"; // {0}=对照 ref
        public const string BranchCtxMergeInto = "branch.ctx.mergeInto"; // {0}=来源 {1}=目标
        public const string BranchCtxMergeConfirm = "branch.ctx.mergeConfirm"; // {0}=来源 {1}=目标
        public const string BranchCtxUpstreamOps = "branch.ctx.upstreamOps"; // {0}=上游 ref
        public const string BranchCtxUpstreamCompare = "branch.ctx.upstreamCompare";
        public const string BranchCtxUpstreamMerge = "branch.ctx.upstreamMerge"; // {0}=当前分支
        public const string BranchCtxPushCurrentTo = "branch.ctx.pushCurrentTo"; // {0}=远程
        public const string BranchCtxNewBranchTitle = "branch.ctx.newBranchTitle";
        public const string BranchCtxNoRemoteHint = "branch.ctx.noRemoteHint";
        public const string BranchFilterAll = "branch.filterAll";
        public const string BranchFilterCurrent = "branch.filterCurrent";
        public const string BranchShowPanel = "branch.showPanel";
        public const string CompareResultTitle = "compare.resultTitle"; // {0}=提交短号
        public const string CompareNoChanges = "compare.noChanges";
        public const string CompareBack = "compare.back";

        // M3 rebase 系
        public const string BranchCtxRebaseOnto = "branch.ctx.rebaseOnto"; // {0}=目标
        public const string BranchCtxCheckoutAndRebase = "branch.ctx.checkoutAndRebase"; // {0}=当前
        public const string BranchCtxRebaseOntoUpstream = "branch.ctx.rebaseOntoUpstream"; // {0}=上游
        public const string RebaseConflictHint = "rebase.conflictHint"; // {0}=冲突文件数
        public const string MergeConflictHint = "merge.conflictHint"; // {0}=冲突文件数
        public const string ConflictHint = "conflict.hint"; // {0}=冲突文件数
        public const string RebaseInProgress = "rebase.inProgress";
        public const string MergeInProgress = "merge.inProgress";
        public const string RebaseContinue = "rebase.continue";
        public const string RebaseAbort = "rebase.abort";

        // M3 3-way 冲突视图
        public const string Merge3Title = "merge3.title";
        public const string Merge3Reading = "merge3.reading";
        public const string Merge3Applying = "merge3.applying";
        public const string Merge3FilePosition = "merge3.filePosition";
        public const string Merge3ReviewCommit = "merge3.reviewCommit";
        public const string Merge3MergeReady = "merge3.mergeReady";
        public const string Merge3RebaseReady = "merge3.rebaseReady";
        public const string Merge3ChooseBlocks = "merge3.chooseBlocks";
        public const string Merge3WholeFile = "merge3.wholeFile";
        public const string Merge3KeepDeletion = "merge3.keepDeletion";
        public const string Merge3NoConflicts = "merge3.noConflicts";
        public const string Merge3File = "merge3.file"; // {0}=路径
        public const string Merge3Yours = "merge3.yours";
        public const string Merge3Theirs = "merge3.theirs";
        public const string Merge3AcceptOurs = "merge3.acceptOurs";
        public const string Merge3AcceptTheirs = "merge3.acceptTheirs";
        public const string Merge3RebaseSwapNote = "merge3.rebaseSwapNote";
        public const string Merge3AllResolved = "merge3.allResolved";
        public const string Merge3AllResolvedMerge = "merge3.allResolvedMerge";
        public const string Merge3AllResolvedRebase = "merge3.allResolvedRebase";
        public const string MergeAbort = "merge3.abort";
        public const string MergeAbortConfirm = "merge3.abortConfirm";

        // M3 P1 remote 管理
        public const string RemoteManageTitle = "remote.manageTitle";
        public const string RemoteName = "remote.name";
        public const string RemoteUrl = "remote.url";
        public const string RemoteAdd = "remote.add";
        public const string RemoteEditUrl = "remote.editUrl";
        public const string RemoteRemove = "remote.remove";
        public const string RemoteRemoveConfirm = "remote.removeConfirm"; // {0}=remote 名
        public const string RemoteNameUrlRequired = "remote.nameUrlRequired";
        public const string RemoteNone = "remote.none";
        public const string RemoteAdded = "remote.added"; // {0}=remote 名
        public const string RemoteUpdated = "remote.updated"; // {0}=remote 名
        public const string RemoteRemoved = "remote.removed"; // {0}=remote 名

        // M3 P1 标签推送/远程标签
        public const string TagPush = "tag.push"; // {0}=remote
        public const string TagPushConfirm = "tag.pushConfirm"; // {0}=标签 {1}=remote
        public const string TagDeleteRemote = "tag.deleteRemote"; // {0}=remote
        public const string TagDeleteRemoteConfirm = "tag.deleteRemoteConfirm"; // {0}=标签 {1}=remote
        public const string TagNotOnRemote = "tag.notOnRemote"; // {0}=标签 {1}=remote
        public const string TagPushed = "tag.pushed"; // {0}=标签 {1}=remote
        public const string TagDeletedRemote = "tag.deletedRemote"; // {0}=标签 {1}=remote

        // M4 一键 ignore 模板
        public const string IgnoreTemplatesTitle = "ui.templates.title";
        public const string IgnoreTemplatesButton = "ui.templates.button";
        public const string IgnoreTemplatesHint = "ui.templates.hint";
        public const string IgnoreTemplatesDirectories = "ui.templates.directories"; // {0}=内置目录 {1}=项目目录名
        public const string IgnoreTemplatesList = "ui.templates.list";
        public const string IgnoreTemplatesPreview = "ui.templates.preview";
        public const string IgnoreTemplatesSummary = "ui.templates.summary"; // {0}=将新增行数 {1}=已存在行数
        public const string IgnoreTemplatesWillCreate = "ui.templates.willCreate"; // {0}=规则数
        public const string IgnoreTemplatesWillOverwrite = "ui.templates.willOverwrite"; // {0}=规则数
        public const string IgnoreTemplatesMode = "ui.templates.mode";
        public const string IgnoreTemplatesModeMerge = "ui.templates.mode.merge";
        public const string IgnoreTemplatesModeOverwrite = "ui.templates.mode.overwrite";
        public const string IgnoreTemplatesWrite = "ui.templates.write";
        public const string IgnoreTemplatesExport = "ui.templates.export";
        public const string IgnoreTemplatesExportPrompt = "ui.templates.exportPrompt";
        public const string IgnoreTemplatesExportInvalid = "ui.templates.exportInvalid";
        public const string IgnoreTemplatesExportEmpty = "ui.templates.exportEmpty";
        public const string IgnoreTemplatesExported = "ui.templates.exported"; // {0}=导出路径
        public const string IgnoreTemplatesOpenFolder = "ui.templates.openFolder";
        public const string IgnoreTemplatesRescan = "ui.templates.rescan";
        public const string IgnoreTemplatesEmpty = "ui.templates.empty";
        public const string IgnoreTemplatesError = "ui.templates.error"; // {0}=错误消息
        public const string IgnoreTemplatesSourceBuiltIn = "ui.templates.source.builtIn";
        public const string IgnoreTemplatesSourceProject = "ui.templates.source.project";
        public const string IgnoreTemplatesSourceUser = "ui.templates.source.user";
        public const string IgnoreTemplatesCreated = "ui.templates.created"; // {0}=模板名 {1}=规则数
        public const string IgnoreTemplatesMerged = "ui.templates.merged"; // {0}=模板名 {1}=新增 {2}=已存在
        public const string IgnoreTemplatesOverwritten = "ui.templates.overwritten"; // {0}=模板名 {1}=规则数 {2}=备份路径
        public const string IgnoreTemplatesUpToDate = "ui.templates.upToDate"; // {0}=模板名 {1}=已存在行数

        // M4 界面语言（多语言贡献框架）
        public const string LanguageTitle = "ui.language.title";
        public const string LanguageHint = "ui.language.hint";
        public const string LanguageList = "ui.language.list";
        public const string LanguageEnglish = "ui.language.english";
        public const string LanguageCoverage = "ui.language.coverage"; // {0}=已翻译键数 {1}=总键数
        public const string LanguageMaintainers = "ui.language.maintainers"; // {0}=维护者列表
        public const string LanguageFallbackNote = "ui.language.fallbackNote";
        public const string LanguageUnknownKeys = "ui.language.unknownKeys"; // {0}=被忽略的键数
        public const string LanguageInvalidKeys = "ui.language.invalidKeys"; // {0}=被丢弃的键数
        public const string LanguageApply = "ui.language.apply";
        public const string LanguageApplied = "ui.language.applied"; // {0}=语言代码
        public const string LanguageAppliedEnglish = "ui.language.appliedEnglish";
        public const string LanguageExport = "ui.language.export";
        public const string LanguageExportPrompt = "ui.language.exportPrompt";
        public const string LanguageExportDone = "ui.language.exportDone"; // {0}=骨架文件路径
        public const string LanguageInvalidCode = "ui.language.invalidCode";
        public const string LanguageSkeletonEmpty = "ui.language.skeletonEmpty";
        public const string LanguageSkeletonExists = "ui.language.skeletonExists"; // {0}=已存在路径
        public const string LanguageOpenFolder = "ui.language.openFolder";
        public const string LanguageRescan = "ui.language.rescan";
        public const string LanguageNone = "ui.language.none";
        public const string LanguageError = "ui.language.error"; // {0}=错误消息
        }
    }
}