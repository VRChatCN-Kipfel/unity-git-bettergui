using System;
using KF.GitUI;
using KF.GitUI.Tests;
using UnityEditor;
using UnityEngine;

// Copied into the disposable host project by prepare-unity-smoke.sh.
public static class GitUiCiSmoke
{
    public static void Run()
    {
        try
        {
            var args = Environment.GetCommandLineArgs();
            var versionArg = Array.IndexOf(args, "-gituiExpectedUnityVersion");
            if (versionArg < 0 || versionArg + 1 >= args.Length || args[versionArg + 1] != Application.unityVersion)
                throw new InvalidOperationException("Unexpected Unity editor version: " + Application.unityVersion);
            if (!Application.isBatchMode)
                throw new InvalidOperationException("The smoke checks must run in batchmode.");

            using (var session = GitSession.Open(Environment.CurrentDirectory))
            {
                if (session.LoadHistory(1).Count != 1)
                    throw new InvalidOperationException("Git API did not read the synthetic host's initial commit.");
            }
            SnapshotHistorySmokeTest.Run();
            UvcsHistorySmokeTest.Run();
            Debug.Log("[gitui-ci] ALL OK · Unity " + Application.unityVersion);
        }
        catch (Exception ex)
        {
            Debug.LogError("[gitui-ci] FAILED: " + ex);
            EditorApplication.Exit(1);
            return;
        }
        EditorApplication.Exit(0);
    }
}
