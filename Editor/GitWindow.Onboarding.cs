using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace KF.GitUI
{
    public partial class GitWindow
    {
        private const string PrefGuideOffered = "kf.gitui.guide.save-version.offered";

        [SerializeField] private bool guideRunning;
        private bool guideSaved;
        private string guideCompletionKey;
        private VisualElement guidePanel;
        private VisualElement guideOutline;
        private Label guideMessage;
        private Button guideStart;
        private Button guideExit;
        private IVisualElementScheduledItem guideUpdate;
        private string guideMessageKey;
        private Rect guideOutlineBounds;
        private string setupActionKey;

        internal static void OpenOnboarding() => ShowWorkspace().StartOnboarding();

        private void StartOnboarding()
        {
            EditorPrefs.SetBool(PrefGuideOffered, true);
            guideRunning = true;
            guideSaved = false;
            guideCompletionKey = null;
            ActivatePage(WorkspacePage.Changes);
            guideUpdate.Resume();
            RefreshOnboarding();
        }

        private void CloseOnboarding()
        {
            EditorPrefs.SetBool(PrefGuideOffered, true);
            guideRunning = false;
            guideSaved = false;
            guideCompletionKey = null;
            guideUpdate.Pause();
            RefreshOnboarding();
        }

        private void BuildOnboarding(VisualElement root)
        {
            var accent = EditorGUIUtility.isProSkin ? new Color(0.47f, 0.73f, 1f) : new Color(0.12f, 0.39f, 0.70f);
            guidePanel = new VisualElement { name = "version-guide" };
            guidePanel.style.flexDirection = FlexDirection.Row;
            guidePanel.style.alignItems = Align.Center;
            guidePanel.style.flexShrink = 0;
            guidePanel.style.marginLeft = 6;
            guidePanel.style.marginRight = 6;
            guidePanel.style.marginTop = 5;
            guidePanel.style.marginBottom = 4;
            guidePanel.style.paddingLeft = 8;
            guidePanel.style.paddingRight = 6;
            guidePanel.style.paddingTop = 4;
            guidePanel.style.paddingBottom = 4;
            guidePanel.style.borderLeftWidth = 3;
            guidePanel.style.borderLeftColor = accent;
            guidePanel.style.backgroundColor = EditorGUIUtility.isProSkin
                ? new Color(0.18f, 0.22f, 0.27f) : new Color(0.88f, 0.92f, 0.97f);

            var copy = new VisualElement { style = { flexGrow = 1f, flexBasis = 0f, minWidth = 0f } };
            var title = new Label(I18n.L(I18n.Keys.GuideTitle));
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            copy.Add(title);
            guideMessage = new Label { name = "version-guide-message" };
            guideMessage.style.whiteSpace = WhiteSpace.Normal;
            copy.Add(guideMessage);
            guidePanel.Add(copy);
            guideStart = new Button(StartOnboarding) { name = "version-guide-start", text = I18n.L(I18n.Keys.GuideStart) };
            guideStart.style.marginLeft = 8;
            guidePanel.Add(guideStart);
            guideExit = new Button(CloseOnboarding) { name = "version-guide-exit" };
            guidePanel.Add(guideExit);
            root.Insert(0, guidePanel);

            guideOutline = new VisualElement { name = "version-guide-highlight", pickingMode = PickingMode.Ignore };
            guideOutline.style.position = Position.Absolute;
            guideOutline.style.display = DisplayStyle.None;
            guideOutline.style.borderLeftWidth = guideOutline.style.borderRightWidth = 2;
            guideOutline.style.borderTopWidth = guideOutline.style.borderBottomWidth = 2;
            guideOutline.style.borderLeftColor = guideOutline.style.borderRightColor = accent;
            guideOutline.style.borderTopColor = guideOutline.style.borderBottomColor = accent;
            guideOutline.style.borderTopLeftRadius = guideOutline.style.borderTopRightRadius = 3;
            guideOutline.style.borderBottomLeftRadius = guideOutline.style.borderBottomRightRadius = 3;
            root.Add(guideOutline);

            guideMessageKey = null;
            guideOutlineBounds = default;
            guideUpdate = root.schedule.Execute(RefreshOnboarding).Every(100);
            if (!guideRunning) guideUpdate.Pause();
            RefreshOnboarding();
        }

        private void RefreshOnboarding()
        {
            if (guidePanel == null) return;
            var hasSavedVersion = guideSaved && !string.IsNullOrEmpty(savedCommitSummary);
            var hasSavedCommitId = !string.IsNullOrEmpty(savedCommitId);
            if (guideRunning && hasSavedVersion && activePage == WorkspacePage.History
                && (!hasSavedCommitId || savedCommitId == GetSelectedHistoryCommit()))
            {
                guideRunning = false;
                guideCompletionKey = hasSavedCommitId
                    ? I18n.Keys.GuideComplete : I18n.Keys.GuideHistoryWithoutSelection;
                guideUpdate.Pause();
            }

            // Unity hot reload can restore an unset string as an empty string.
            var guideCompleted = !string.IsNullOrEmpty(guideCompletionKey);
            var offer = !guideRunning && !guideCompleted && !EditorPrefs.GetBool(PrefGuideOffered, false);
            if (!offer && !guideRunning && !guideCompleted)
            {
                guidePanel.style.display = DisplayStyle.None;
                guideOutline.style.display = DisplayStyle.None;
                return;
            }

            guidePanel.style.display = DisplayStyle.Flex;
            guideStart.style.display = offer ? DisplayStyle.Flex : DisplayStyle.None;
            guideExit.text = I18n.L(guideCompleted ? I18n.Keys.GuideDone : I18n.Keys.GuideSkip);
            var instruction = offer ? (I18n.Keys.GuideOffer, (VisualElement)null)
                : guideCompleted ? (guideCompletionKey, null) : GetGuideInstruction();
            if (guideMessageKey != instruction.Item1)
            {
                guideMessageKey = instruction.Item1;
                guideMessage.text = I18n.L(guideMessageKey);
                RevealGuideTarget(instruction.Item2, guideMessageKey);
            }
            PositionGuideOutline(instruction.Item2);
        }

        private (string, VisualElement) GetGuideInstruction()
        {
            if (session == null)
            {
                if (initializingProject) return (I18n.Keys.GuideLoading, null);
                var target = setupPanel.Q<Button>("setup-primary") ?? setupPanel.Q<Button>("setup-retry");
                if (setupActionKey == I18n.Keys.SetupStart) return (I18n.Keys.GuideSetup, target);
                if (setupActionKey == I18n.Keys.SetupInstallGit) return (I18n.Keys.SetupGitDescription, target);
                return (I18n.Keys.GuideSetupRetry, target);
            }
            if (activePage != WorkspacePage.Changes) return (I18n.Keys.GuideReturn, tabCommit);
            if (guideSaved && !string.IsNullOrEmpty(savedCommitSummary))
                return (I18n.Keys.GuideReview, viewSavedCommit);
            if (CommitIsPending || pendingIndexOperations > 0) return (I18n.Keys.GuideSaving, null);
            if (lastWorkspaceError != null) return (I18n.Keys.GuideStatusFailed, pageCommit.Q<Button>("commit-refresh"));
            if (workingStatus.Entries == null) return (I18n.Keys.LoadingChanges, null);
            if (conflictBadge.style.display.value == DisplayStyle.Flex) return (I18n.Keys.GuideConflict, conflictBadge);
            if (detachedHead != null) return (I18n.Keys.GuideDetached, detachedControls);
            if (NeedsCommitIdentity) return (I18n.Keys.GuideIdentity, commitIdentityEditor);
            if (optAmend.value) return (I18n.Keys.GuideAmend, optAmend);
            if (optCommitAll.value) return (I18n.Keys.GuideCommitAll, optCommitAll);
            if (!workingEntries.Any(entry => entry.Staged))
            {
                var group = workingEntries.Any(entry => !entry.Ignored && !entry.Untracked)
                    ? unstagedFold : pageCommit.Q<Foldout>("untracked-fold");
                return workingEntries.Any(entry => !entry.Ignored)
                    ? (I18n.Keys.GuideSelect, group.Q<Toggle>()) : (I18n.Keys.GuideClean, null);
            }
            if (string.IsNullOrWhiteSpace(msgSummary.value)) return (I18n.Keys.GuideSummary, msgSummary);
            return (I18n.Keys.GuideSave, commitButton);
        }

        private void RevealGuideTarget(VisualElement target, string messageKey)
        {
            var scroll = target?.GetFirstAncestorOfType<ScrollView>();
            if (scroll == null || target.panel == null) return;
            target.schedule.Execute(() =>
            {
                if (!guideRunning || guideMessageKey != messageKey || target.panel == null) return;
                var visible = scroll.contentViewport.worldBound;
                if (!visible.Overlaps(target.worldBound)) scroll.ScrollTo(target);
            });
        }

        private void PositionGuideOutline(VisualElement target)
        {
            var root = guideOutline.parent;
            var bounds = VisibleGuideBounds(target, root);
            if (bounds.width <= 0 || bounds.height <= 0)
            {
                guideOutline.style.display = DisplayStyle.None;
                return;
            }
            guideOutline.style.display = DisplayStyle.Flex;
            if (guideOutlineBounds == bounds) return;
            guideOutlineBounds = bounds;
            guideOutline.style.left = bounds.x;
            guideOutline.style.top = bounds.y;
            guideOutline.style.width = bounds.width;
            guideOutline.style.height = bounds.height;
        }

        private static Rect VisibleGuideBounds(VisualElement target, VisualElement root)
        {
            if (target?.panel == null || root?.panel != target.panel) return default;
            var bounds = target.worldBound;
            if (float.IsNaN(bounds.x) || float.IsNaN(bounds.y) || bounds.width <= 0 || bounds.height <= 0)
                return default;
            bounds = Rect.MinMaxRect(bounds.xMin - 2, bounds.yMin - 2, bounds.xMax + 2, bounds.yMax + 2);
            for (var ancestor = target; ancestor != null; ancestor = ancestor.parent)
            {
                if (ancestor.resolvedStyle.display == DisplayStyle.None || !ancestor.visible) return default;
                var scroll = ancestor as ScrollView;
                if (ancestor == root || scroll != null || (ancestor != target && ancestor.style.overflow.value == Overflow.Hidden))
                {
                    var clip = (scroll?.contentViewport ?? ancestor).worldBound;
                    bounds = Rect.MinMaxRect(Mathf.Max(bounds.xMin, clip.xMin), Mathf.Max(bounds.yMin, clip.yMin),
                        Mathf.Min(bounds.xMax, clip.xMax), Mathf.Min(bounds.yMax, clip.yMax));
                    if (bounds.width <= 0 || bounds.height <= 0) return default;
                }
                if (ancestor == root) break;
            }
            bounds.position = root.WorldToLocal(bounds.position);
            return bounds;
        }
    }
}
