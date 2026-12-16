using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace WindowGather.WinUI;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
#if !UI_PARITY_TEST
        Velopack.VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
#endif
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(parameters =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
    }
}
