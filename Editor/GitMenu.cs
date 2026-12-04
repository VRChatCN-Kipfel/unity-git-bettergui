using UnityEditor;

namespace KF.GitUI
{
    internal static class GitMenu
    {
        private const string Author = "Git/历史列设置/作者";
        private const string Date = "Git/历史列设置/日期";

        [MenuItem("Git/打开 Git 工作台", false, 100)]
        private static void Open() => GitWindow.Open();

        [MenuItem("Git/改动", false, 101)]
        private static void Changes() => GitWindow.OpenPage(GitWindow.WorkspacePage.Changes);

        [MenuItem("Git/历史", false, 102)]
        private static void History() => GitWindow.OpenPage(GitWindow.WorkspacePage.History);

        [MenuItem("Git/仓库工具", false, 103)]
        private static void RepositoryTools() => GitWindow.OpenPage(GitWindow.WorkspacePage.RepositoryTools);

        [MenuItem("Git/导入历史/ZIP 或 Unity 工程目录…", false, 120)]
        private static void ImportSnapshots() => HistoryImportWindow.Open(HistoryImportWindow.HistorySource.Snapshots);

        [MenuItem("Git/导入历史/SVN（Subversion）…", false, 121)]
        private static void ImportSvn() => HistoryImportWindow.Open(HistoryImportWindow.HistorySource.Subversion);

        [MenuItem("Git/导入历史/Unity Version Control 导出文件…", false, 122)]
        private static void ImportUvcs() => HistoryImportWindow.Open(HistoryImportWindow.HistorySource.UnityVersionControl);

        [MenuItem("Git/忽略规则模板…", false, 123)]
        private static void IgnoreTemplates() => GitWindow.OpenIgnoreTemplates();

        [MenuItem(Author, false, 140)]
        private static void ToggleAuthor() => GitWindow.ToggleHistoryColumn(GraphColumnId.Author);

        [MenuItem(Author, true, 140)]
        private static bool CheckAuthor() => CheckColumn(Author, GraphColumnId.Author);

        [MenuItem(Date, false, 141)]
        private static void ToggleDate() => GitWindow.ToggleHistoryColumn(GraphColumnId.Date);

        [MenuItem(Date, true, 141)]
        private static bool CheckDate() => CheckColumn(Date, GraphColumnId.Date);

        [MenuItem("Git/历史列设置/设置作者列宽…", false, 152)]
        private static void AuthorWidth() => GitWindow.SetHistoryColumnWidth(GraphColumnId.Author);

        [MenuItem("Git/历史列设置/设置日期列宽…", false, 153)]
        private static void DateWidth() => GitWindow.SetHistoryColumnWidth(GraphColumnId.Date);

        [MenuItem("Git/历史列设置/恢复默认列设置", false, 164)]
        private static void ResetColumns() => GitWindow.ResetHistoryColumns();

        [MenuItem("Git/界面语言 (Language)…", false, 170)]
        private static void Language() => GitWindow.OpenLanguage();

        [MenuItem("Git/新手引导", false, 181)]
        private static void Onboarding() => GitWindow.OpenOnboarding();

        private static bool CheckColumn(string path, GraphColumnId id)
        {
            Menu.SetChecked(path, GraphColumnsModel.LoadColumn(id).Visible);
            return true;
        }
    }
}
