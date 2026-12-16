using System.Runtime.InteropServices;
using Velopack;
using Velopack.Sources;

namespace WindowGather.WinUI;

internal sealed class VelopackUpdates : IAppUpdateSource
{
    private readonly UpdateManager manager = new(
        new GithubSource("https://github.com/martins-vds/window-gather", null, false),
        new UpdateOptions
        {
            ExplicitChannel = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => "win-x64",
                Architecture.Arm64 => "win-arm64",
                _ => throw new PlatformNotSupportedException("Updates support Windows x64 and ARM64 only.")
            }
        });

    public bool IsInstalled => manager.IsInstalled;

    public async Task<IAppUpdate?> CheckAsync()
    {
        UpdateInfo? update = await manager.CheckForUpdatesAsync();
        return update is null ? null : new Package(manager, update);
    }

    private sealed class Package(UpdateManager manager, UpdateInfo update) : IAppUpdate
    {
        public string Version => update.TargetFullRelease.Version.ToString();
        public Task DownloadAsync() => manager.DownloadUpdatesAsync(update);
        public void ApplyAndRestart() => manager.ApplyUpdatesAndRestart(update);
    }
}
