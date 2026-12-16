namespace WindowGather;

public interface IAppUpdateSource
{
    bool IsInstalled { get; }
    Task<IAppUpdate?> CheckAsync();
}

public interface IAppUpdate
{
    string Version { get; }
    Task DownloadAsync();
    void ApplyAndRestart();
}

public sealed record AppUpdateReply(string Message, bool IsError = false);

public sealed class AppUpdateFlow(IAppUpdateSource source, Func<string, Task<bool>> confirmDownload,
    Func<string, Task<bool>> confirmRestart, Func<Action, bool> tryRestart)
{
    private int checking;
    public bool IsBusy => Volatile.Read(ref checking) != 0;

    public async Task<AppUpdateReply> CheckAsync()
    {
        if (Interlocked.CompareExchange(ref checking, 1, 0) != 0)
            return new("An update check is already running.");
        try
        {
            if (!source.IsInstalled)
                return new("This portable build uses manual updates. Download the latest release to update.");
            IAppUpdate? update = await source.CheckAsync();
            if (update is null) return new("Window Gather is up to date.");
            if (!await confirmDownload(update.Version))
                return new($"Version {update.Version} is available. Use Check for updates when you are ready.");
            await update.DownloadAsync();
            if (!await confirmRestart(update.Version))
                return new("Update downloaded. Use Check for updates when you are ready to restart.");
            return tryRestart(update.ApplyAndRestart)
                ? new("Restarting to finish the update.")
                : new("Update downloaded, but Window Gather is busy. Retry when window operations and dialogs finish.");
        }
        catch (Exception error)
        {
            return new($"Update could not finish: {error.GetType().Name}: {error.Message}", IsError: true);
        }
        finally { Volatile.Write(ref checking, 0); }
    }
}
