using Xunit;

namespace WindowGather.Core.Tests;

public sealed class AppUpdateTests
{
    [Fact]
    public async Task StandaloneBuildExplainsManualUpdatesWithoutContactingTheFeed()
    {
        var source = new FakeUpdates { IsInstalled = false };
        var flow = new AppUpdateFlow(source, _ => Task.FromResult(true),
            _ => Task.FromResult(true), restart => { restart(); return true; });

        AppUpdateReply reply = await flow.CheckAsync();

        Assert.False(reply.IsError);
        Assert.Contains("portable", reply.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("manual", reply.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, source.Checks);
    }

    [Fact]
    public async Task InstalledUpdateRequiresSeparateDownloadAndRestartConsent()
    {
        var steps = new List<string>();
        var package = new FakeUpdate(steps);
        var source = new FakeUpdates { Available = package };
        var flow = new AppUpdateFlow(source,
            version => { steps.Add("download consent " + version); return Task.FromResult(true); },
            version => { steps.Add("restart consent " + version); return Task.FromResult(true); },
            restart => { steps.Add("idle guard"); restart(); return true; });

        AppUpdateReply reply = await flow.CheckAsync();

        Assert.False(reply.IsError);
        Assert.Contains("Restarting", reply.Message);
        Assert.Equal(1, source.Checks);
        Assert.Equal(new[] { "download consent 2.2.0", "download", "restart consent 2.2.0", "idle guard", "apply" }, steps);
    }

    [Theory]
    [InlineData(false, true, true, 0, "Version 2.2.0 is available")]
    [InlineData(true, false, true, 1, "Update downloaded")]
    [InlineData(true, true, false, 1, "busy")]
    public async Task DeclinedConsentOrBusyDesktopNeverAppliesAnUpdate(
        bool download, bool restart, bool idle, int downloads, string expectedMessage)
    {
        var steps = new List<string>();
        var source = new FakeUpdates { Available = new FakeUpdate(steps) };
        var flow = new AppUpdateFlow(source, _ => Task.FromResult(download),
            _ => Task.FromResult(restart), apply => { if (!idle) return false; apply(); return true; });

        AppUpdateReply reply = await flow.CheckAsync();

        Assert.False(reply.IsError);
        Assert.DoesNotContain("apply", steps);
        Assert.Equal(downloads, steps.Count(s => s == "download"));
        Assert.DoesNotContain("Restarting", reply.Message);
        Assert.Contains(expectedMessage, reply.Message);
    }

    [Fact]
    public async Task ConcurrentChecksAreRejectedUntilTheOriginalRequestFinishes()
    {
        var pending = new TaskCompletionSource<IAppUpdate?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FakeUpdates { Pending = pending.Task };
        var flow = new AppUpdateFlow(source, _ => Task.FromResult(true),
            _ => Task.FromResult(true), _ => true);
        Task<AppUpdateReply> first = flow.CheckAsync();
        try
        {
            Assert.True(flow.IsBusy);
            Task<AppUpdateReply> second = flow.CheckAsync();
            Assert.True(second.IsCompleted);
            Assert.Contains("already", (await second).Message);
            Assert.Equal(1, source.Checks);
        }
        finally { pending.SetResult(null); }
        Assert.Contains("up to date", (await first).Message);
        Assert.False(flow.IsBusy);
        Assert.Contains("up to date", (await flow.CheckAsync()).Message);
        Assert.Equal(2, source.Checks);
    }

    [Theory]
    [InlineData("check")]
    [InlineData("download")]
    [InlineData("apply")]
    public async Task FailuresRemainVisibleAndAllowAnotherAttempt(string failure)
    {
        var steps = new List<string>();
        var package = new FakeUpdate(steps) { Failure = failure };
        var source = new FakeUpdates { Available = package, Failure = failure };
        var flow = new AppUpdateFlow(source, _ => Task.FromResult(true),
            _ => Task.FromResult(true), apply => { apply(); return true; });

        AppUpdateReply reply = await flow.CheckAsync();

        Assert.True(reply.IsError);
        Assert.Contains(failure + " failed", reply.Message);
        source.Failure = package.Failure = "";
        Assert.False((await flow.CheckAsync()).IsError);
    }

    private sealed class FakeUpdate(List<string> steps) : IAppUpdate
    {
        public string Version => "2.2.0";
        public string Failure { get; set; } = "";
        public Task DownloadAsync()
        {
            if (Failure == "download") throw new IOException("download failed");
            steps.Add("download");
            return Task.CompletedTask;
        }
        public void ApplyAndRestart()
        {
            if (Failure == "apply") throw new IOException("apply failed");
            steps.Add("apply");
        }
    }

    private sealed class FakeUpdates : IAppUpdateSource
    {
        public bool IsInstalled { get; init; } = true;
        public IAppUpdate? Available { get; init; }
        public Task<IAppUpdate?>? Pending { get; init; }
        public string Failure { get; set; } = "";
        public int Checks { get; private set; }
        public Task<IAppUpdate?> CheckAsync()
        {
            Checks++;
            if (Failure == "check") throw new IOException("check failed");
            return Pending ?? Task.FromResult(Available);
        }
    }
}
