using System.Reflection;

namespace Dashboard.Tests;

public sealed class CrashLoggingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnexpectedCancellationAndDisposalAreNotSilenced(bool wrapped)
    {
        foreach (var error in new Exception[]
        {
            new OperationCanceledException(Guid.NewGuid().ToString("N")),
            new ObjectDisposedException(Guid.NewGuid().ToString("N"))
        })
        {
            var report = typeof(Program).GetMethod("ReportCrash", BindingFlags.Static | BindingFlags.NonPublic)!;
            report.Invoke(null, [wrapped ? new InvalidOperationException("outer", error) : error]);
            var log = File.ReadAllText(Path.Combine(AppSettings.LogDirectory, "crash.log"));
            Assert.Contains(error.Message, log);
        }
    }

    [Fact]
    public void UiThreadExceptionLogsEveryTimeButNotifiesUserOnceWithCrashLogPath()
    {
        var firstMarker = Guid.NewGuid().ToString("N");
        var secondMarker = Guid.NewGuid().ToString("N");
        var notifications = new List<(string Text, string Caption)>();
        var notifiedFlag = 0;

        var firstNotified = Program.HandleUiThreadException(
            new InvalidOperationException(firstMarker),
            ref notifiedFlag,
            (text, caption) => notifications.Add((text, caption)));
        var secondNotified = Program.HandleUiThreadException(
            new InvalidOperationException(secondMarker),
            ref notifiedFlag,
            (text, caption) => notifications.Add((text, caption)));

        var log = File.ReadAllText(Program.CrashLogPath);
        Assert.Contains(firstMarker, log);
        Assert.Contains(secondMarker, log);

        if (Environment.UserInteractive)
        {
            Assert.True(firstNotified);
            var (text, _) = Assert.Single(notifications);
            Assert.Contains(Program.CrashLogPath, text);
        }
        else
        {
            Assert.False(firstNotified);
            Assert.Empty(notifications);
        }

        Assert.False(secondNotified);
        Assert.Equal(1, notifiedFlag);
        Assert.Contains(Program.CrashLogPath, Program.BuildUiCrashNoticeText(Program.CrashLogPath));
    }

    [Fact]
    public async Task UnobservedBackgroundTaskExceptionReachesTheHostLog()
    {
        var marker = Guid.NewGuid().ToString("N");
        var observedBefore = false;
        EventHandler<UnobservedTaskExceptionEventArgs> probe = (_, e) =>
        {
            if (e.Exception.ToString().Contains(marker, StringComparison.Ordinal)) observedBefore = e.Observed;
        };
        TaskScheduler.UnobservedTaskException += Program.LogUnobservedTaskException;
        TaskScheduler.UnobservedTaskException += probe;
        try
        {
            AbandonFaultedTask(marker);
            var path = Path.Combine(AppSettings.LogDirectory, "host.log");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            var log = "";
            while (DateTime.UtcNow < deadline)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                if (File.Exists(path))
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    log = reader.ReadToEnd();
                }
                if (log.Contains(marker, StringComparison.Ordinal)) break;
                await Task.Delay(50);
            }
            Assert.Contains("Unobserved background task exception.", log);
            Assert.Contains(marker, log);
            Assert.False(observedBefore); // logging must not mark the exception as observed
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= probe;
            TaskScheduler.UnobservedTaskException -= Program.LogUnobservedTaskException;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void AbandonFaultedTask(string marker)
    {
        var task = Task.Run(() => throw new InvalidOperationException(marker));
        ((IAsyncResult)task).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5));
    }
}
