using System;
using KF.GitUI;
using KF.GitUI.Tests;
using NUnit.Framework;
using UnityEngine;

// Copied into the disposable host project's Editor test assembly.
public sealed class GitUiCiSmoke
{
    [OneTimeSetUp]
    public void CheckEditor()
    {
        var args = Environment.GetCommandLineArgs();
        var versionArg = Array.IndexOf(args, "-gituiExpectedUnityVersion");
        Assert.That(versionArg, Is.GreaterThanOrEqualTo(0), "Expected editor version argument is missing.");
        Assert.That(versionArg + 1, Is.LessThan(args.Length));
        Assert.That(Application.unityVersion, Is.EqualTo(args[versionArg + 1]));
        Assert.That(Application.isBatchMode, Is.True);
    }

    [Test]
    public void GitReadsSyntheticHistory()
    {
        using (var session = GitSession.Open(Environment.CurrentDirectory))
            Assert.That(session.LoadHistory(1).Count, Is.EqualTo(1));
    }

    [Test]
    public void SnapshotHistoryImport() => SnapshotHistorySmokeTest.Run();

    [Test]
    public void UnityVersionControlHistoryImport() => UvcsHistorySmokeTest.Run();
}
