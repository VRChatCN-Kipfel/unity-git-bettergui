using System.Collections.Generic;
using System.Threading;
using System.Text;
using Unity.Editor.Tasks;

namespace Unity.VersionControl.Git.Tasks
{
    public static class GitCommandLine
    {
        public static string QuoteArgument(string value, bool windows)
        {
            if (!windows) return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

            // Windows doubles P backslashes before a closing quote and uses 2P+1 before a literal quote.
            var quoted = new StringBuilder().Append('"');
            var backslashes = 0;
            foreach (var character in value)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (character == '"') backslashes = 2 * backslashes + 1;
                quoted.Append('\\', backslashes).Append(character);
                backslashes = 0;
            }
            return quoted.Append('\\', 2 * backslashes).Append('"').ToString();
        }
    }

    public class GitProcessTask : NativeProcessTask
    {
        public GitProcessTask(ITaskManager taskManager, IProcessEnvironment processEnvironment,
            string gitExecutablePath, string arguments,
            CancellationToken token = default)
            : base(taskManager, processEnvironment, gitExecutablePath, arguments, token)
        { }

        public GitProcessTask(IPlatform platform, string arguments,
            CancellationToken token = default)
            : base(platform.TaskManager, platform.ProcessManager.GitProcessEnvironment,
                platform.Environment.GitExecutablePath, arguments, token)
        { }
    }

    public class GitProcessTask<T> : NativeProcessTask<T>
    {
        public GitProcessTask(ITaskManager taskManager, IProcessEnvironment processEnvironment,
            string gitExecutablePath, string arguments,
            IOutputProcessor<T> outputProcessor, CancellationToken token = default)
            : base(taskManager, processEnvironment,
                gitExecutablePath, arguments, outputProcessor, token)
        {}

        public GitProcessTask(IPlatform platform, string arguments,
            IOutputProcessor<T> outputProcessor, CancellationToken token = default)
            : base(platform.TaskManager, platform.ProcessManager.GitProcessEnvironment,
                platform.Environment.GitExecutablePath, arguments, outputProcessor, token)
        {}
    }

    public class GitProcessListTask<T> : NativeProcessListTask<T>
    {
        public GitProcessListTask(ITaskManager taskManager, IProcessEnvironment processEnvironment,
            string gitExecutablePath, string arguments,
            IOutputProcessor<T, List<T>> outputProcessor, CancellationToken token = default)
            : base(taskManager, processEnvironment,
                gitExecutablePath, arguments, outputProcessor, token)
        {}

        public GitProcessListTask(IPlatform platform, string arguments,
            IOutputProcessor<T, List<T>> outputProcessor, CancellationToken token = default)
            : base(platform.TaskManager, platform.ProcessManager.GitProcessEnvironment,
                platform.Environment.GitExecutablePath, arguments, outputProcessor, token)
        {}
    }
}
