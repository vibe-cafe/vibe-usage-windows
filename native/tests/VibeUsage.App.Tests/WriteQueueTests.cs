using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using VibeUsage.App.Shell;
using Xunit;

namespace VibeUsage.App.Tests;

public class WriteQueueTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public void AHeldWriteKeepsNobodyWaitingAndTheRestFollowInOrder()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var written = new List<string>();
        var queue = new WriteQueue((_, _) => { });

        queue.Post("held", () => { started.Set(); release.Wait(Limit); written.Add("held"); });
        Assert.True(started.Wait(Limit));
        queue.Post("second", () => written.Add("second"));
        queue.Post("third", () => written.Add("third"));
        Assert.Empty(written);
        Assert.False(queue.Flush(TimeSpan.FromMilliseconds(20))); // the process ending does not wait for good

        release.Set();
        Assert.True(queue.Flush(Limit));
        Assert.Equal(new[] { "held", "second", "third" }, written);
    }

    [Fact]
    public void OnlyASlowWriteIsReported()
    {
        double now = 0;
        var reports = new List<string>();
        var queue = new WriteQueue((what, ms) => { reports.Add($"{what} {ms:F0}"); now += 9000; }, () => now);

        queue.Post("quick", () => now += 500); // 500 ms is not over the line
        queue.Post("slow", () => now += 4469);
        queue.Post("after", () => now += 1); // the report's own time counts for no write
        Assert.True(queue.Flush(Limit));
        Assert.Equal(new[] { "slow 4469" }, reports);
    }

    [Fact]
    public void ALogLineDoesNotWaitForTheDisk()
    {
        // The directory every test here logs to, so another class setting it changes nothing.
        string folder = Path.Combine(Path.GetTempPath(), "vu-app-tests");
        ShellLog.UseDirectory(folder);
        string line = "write queue test " + Guid.NewGuid();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        ShellLog.Files.Post("held", () => { started.Set(); release.Wait(Limit); });
        Assert.True(started.Wait(Limit));
        ShellLog.Write(line);
        Assert.DoesNotContain(line, Read());

        release.Set();
        Assert.True(ShellLog.Files.Flush(Limit));
        Assert.Contains(line, Read());

        // With shell.old.log, where another class's UseDirectory moves a log past 1 MB.
        string Read()
        {
            string text = "";
            foreach (string name in new[] { "shell.old.log", "shell.log" })
            {
                string path = Path.Combine(folder, name);
                if (!File.Exists(path)) continue;
                using var file = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                text += file.ReadToEnd();
            }
            return text;
        }
    }
}
