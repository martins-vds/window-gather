#if UI_PARITY_TEST
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WindowGather.Presentation;

namespace WindowGather.WinUI;

internal static class UiParityTests
{
    public static async Task RunAsync(bool interactivePreview = false)
    {
        string directory = Path.Combine(AppContext.BaseDirectory, "ui-test-state-" + Guid.NewGuid().ToString("N"));
        var desktop = new TestDesktop();
        var store = new SessionStore(directory);
        var coordinator = new OperationCoordinator(new GatherEngine(desktop, store));
        var shortcuts = new ShortcutController(new TestHotkeys(), new ShortcutStore(directory));
        var dispatcher = new UiDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        using var model = new MainViewModel(coordinator, shortcuts, dispatcher);
        model.UpdateShortcuts(shortcuts.Activate(ShortcutSettings.Defaults));
        var window = new MainWindow(model, () => shortcuts.Settings);
        window.ShowWindow();
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ui-parity-results.txt"), "RUNNING");
        try
        {
            if (interactivePreview)
            {
                window.Title += " - UI preview (simulated windows)";
                var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.ExitRequested += () => exited.TrySetResult();
                model.AttentionRequested += window.ShowWindow;
                model.IdentifyRequested += () => model.ReportProblem("This UI preview uses simulated displays, not your physical monitors.");
                CleanupTestState(directory);
                Check(!Directory.Exists(directory), "Unused preview storage needs no cleanup.");
                await model.ExecuteAsync(OperationKind.Refresh);
                await exited.Task;
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ui-parity-results.txt"),
                    "PREVIEW CLOSED. Simulated windows; automated parity results are in the separate test build.");
                return;
            }
            await model.ExecuteAsync(OperationKind.Refresh);
            await SettleAsync();
            var root = (Grid)window.Content;
            var picker = (ComboBox)root.FindName("DisplayPicker");
            var preview = (Canvas)root.FindName("Preview");
            var details = (TextBox)root.FindName("Details");
            Task<bool> updateConsent = window.ConfirmUpdateAsync("9.8.7", restart: false);
            ContentDialog updateDialog = await WaitForDialogAsync(root, updateConsent);
            Check(updateDialog.DefaultButton == ContentDialogButton.Close &&
                updateDialog.Title.ToString()!.Contains("9.8.7") &&
                updateDialog.Content.ToString()!.Contains("GitHub"),
                "Update download prompt names the release source and defaults to Not now.");
            Check(!await window.ConfirmUpdateAsync("9.8.7", restart: true),
                "Overlapping update dialogs are rejected.");
            updateDialog.Hide();
            Check(!await updateConsent && !window.HasOpenDialog, "Declining an update closes the dialog without restarting.");
            updateConsent = window.ConfirmUpdateAsync("9.8.7", restart: true);
            updateDialog = await WaitForDialogAsync(root, updateConsent);
            Button restartUpdate = Descendants(updateDialog).OfType<Button>()
                .Single(b => Equals(b.Content, "Restart and update"));
            var updatePeer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(restartUpdate);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)updatePeer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            Check(await updateConsent && !model.HasRecovery, "Restart needs its own approval and does not move windows.");
            window.SetUpdateBusy(true);
            Check(!((Button)root.FindName("UpdatesButton")).IsEnabled, "Update requests disable the update button.");
            window.SetUpdateBusy(false);
            window.ShowUpdateStatus(new("Simulated update failure.", IsError: true));
            var updateStatus = (InfoBar)root.FindName("UpdateStatus");
            Check(updateStatus.IsOpen && updateStatus.Severity == InfoBarSeverity.Error &&
                ((Button)root.FindName("UpdatesButton")).IsEnabled,
                "Update failures remain visible while allowing retry.");
            updateStatus.IsOpen = false;
            Check(preview.Children.Count == 2 && picker.SelectedItem is Display, "Preview and dropdown populated.");
            model.SelectedDisplay = desktop.Displays[1];
            await SettleAsync();
            Check(Equals(picker.SelectedItem, model.SelectedDisplay), "Preview selection and dropdown synchronized.");
            Check(Equals(preview.Children.OfType<Button>().Single(b => b.BorderThickness.Left == 3).Tag, model.SelectedDisplay),
                "Preview highlights the same destination.");
            var gather = Descendants(root).OfType<Button>().Single(b => Equals(b.Content, "Gather to selected display"));
            var restore = Descendants(root).OfType<Button>().Single(b => Equals(b.Content, "Restore borrowed windows"));
            Check(gather.IsEnabled && !restore.IsEnabled, "Real command bindings initially enabled.");
            Task<bool> confirmation = window.ConfirmShortcutAsync(OperationKind.GatherSelected, model.SelectedDisplay);
            ContentDialog shortcutDialog = await WaitForDialogAsync(root, confirmation);
            Check(shortcutDialog.DefaultButton == ContentDialogButton.Close &&
                shortcutDialog.Content.ToString()!.Contains("visible"), "Shortcut prompt defaults to Cancel and warns about display exposure.");
            Check(!await window.ConfirmShortcutAsync(OperationKind.GatherSelected, model.SelectedDisplay),
                "Overlapping shortcut dialogs are rejected.");
            shortcutDialog.Hide();
            Check(!await confirmation && !model.HasRecovery, "Cancelling a real shortcut dialog moves nothing.");
            confirmation = window.ConfirmShortcutAsync(OperationKind.GatherSelected, model.SelectedDisplay);
            shortcutDialog = await WaitForDialogAsync(root, confirmation);
            Button approve = Descendants(shortcutDialog).OfType<Button>()
                .Single(b => Equals(b.Content, "Gather windows"));
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(approve);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(
                Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            Check(await confirmation && !model.HasRecovery, "Approval permits the coordinator to move; the dialog does not move windows itself.");
            await model.GatherCommand.ExecuteAsync(null);
            await SettleAsync();
            Check(!gather.IsEnabled && restore.IsEnabled && !picker.IsEnabled, "Real command bindings and recovery selection lock.");
            Check(preview.Children.OfType<Button>().All(b => !b.IsEnabled), "Preview locks during recovery.");
            Check(store.Load()!.Windows.Count == 1 && desktop.ResidentUnchanged, "Persistent recovery excludes residents.");
            desktop.FailRestore = true;
            await model.RestoreCommand.ExecuteAsync(null);
            await SettleAsync();
            Check(model.HasRecovery && details.Visibility == Visibility.Visible && details.Text.Length > 0,
                "Partial restore shows only actual errors and retains recovery.");
            var footer = (StackPanel)root.FindName("Footer");
            Windows.Foundation.Rect footerBounds = footer.TransformToVisual(root)
                .TransformBounds(new(0, 0, footer.ActualWidth, footer.ActualHeight));
            Check(footerBounds.Bottom <= root.ActualHeight + 1, "Shortcut footer remains pinned with errors.");
            desktop.FailRestore = false;
            await model.RestoreCommand.ExecuteAsync(null);
            await SettleAsync();
            Check(!model.HasRecovery && details.Visibility == Visibility.Collapsed && gather.IsEnabled && !restore.IsEnabled,
                "Successful restore resets commands and hides error details.");
            Check(Descendants(root).OfType<TextBlock>().Count(t => t.Text.StartsWith("Restored ")) == 1,
                "Exactly one success summary.");
            await model.GatherCommand.ExecuteAsync(null);
            Display destination = desktop.Displays[1];
            desktop.Displays.Remove(destination);
            desktop.FailRestore = true;
            int attention = 0;
            model.AttentionRequested += () => attention++;
            await model.NotifyTopologyChangedAsync();
            await SettleAsync();
            var recoveryWarning = (InfoBar)root.FindName("RecoveryWarning");
            Check(recoveryWarning.IsOpen && recoveryWarning.Message.Contains("Reconnection will not move") &&
                store.Load()!.AutomaticReturnAttempted && details.Visibility == Visibility.Visible,
                "Destination loss keeps failed returns durable and visibly pending.");
            Check(attention == 0 && model.Summary.StartsWith("Destination disconnected."),
                "Automatic return shows one summary without requesting foreground activation.");
            desktop.Displays.Add(destination);
            desktop.FailRestore = false;
            int returned = desktop.RestoreCount;
            await model.NotifyTopologyChangedAsync();
            await SettleAsync();
            Check(desktop.RestoreCount == returned && recoveryWarning.IsOpen && restore.IsEnabled,
                "Reconnect enables explicit return without automatic window movement.");
            model.ShortcutWarning = "Simulated shortcut-registration warning.";
            double scale = NativeMessage.GetWindowDpi(WinRT.Interop.WindowNative.GetWindowHandle(window)) / 96.0;
            window.AppWindow.Resize(new((int)(520 * scale), (int)(650 * scale)));
            await SettleAsync();
            Check(Grid.GetRow(restore) == 1 && Grid.GetColumnSpan(gather) == 2, "Compact window stacks primary actions.");
            foreach (string name in new[] { "ShortcutsButton", "ForgetButton", "ExitButton" })
            {
                var button = (Button)root.FindName(name);
                var bounds = button.TransformToVisual(root).TransformBounds(new(0, 0, button.ActualWidth, button.ActualHeight));
                Check(bounds.Left >= 0 && bounds.Right <= root.ActualWidth + 1 && bounds.Bottom <= root.ActualHeight + 1,
                    "Compact footer keeps " + name + " visible.");
            }
            await model.RestoreCommand.ExecuteAsync(null);
            await SettleAsync();
            Check(!recoveryWarning.IsOpen && !model.HasDetails && desktop.ResidentUnchanged,
                "Explicit return clears pending warning and leaves residents unchanged.");
            model.ShortcutWarning = "";
            root.RequestedTheme = ElementTheme.Dark;
            await SettleAsync();
            Check(root.ActualTheme == ElementTheme.Dark && preview.Children.OfType<Button>().All(b => b.Style is not null),
                "Dark theme retains native monitor styles.");
            root.RequestedTheme = ElementTheme.Light;
            window.AppWindow.Resize(new((int)(760 * scale), (int)(780 * scale)));
            await SettleAsync();
            Check(root.ActualTheme == ElementTheme.Light && Grid.GetRow(restore) == 0 && Grid.GetColumn(gather) == 0,
                "Wide light window restores side-by-side primary actions.");
            await model.GatherCommand.ExecuteAsync(null);
            var restarted = new GatherEngine(desktop, new SessionStore(directory));
            Check(restarted.Session is not null && restarted.Restore().Completed == 1, "Recovery is readable across startup.");
            string reference = model.ShortcutReference;
            NativeMessage.RequestSystemClose(WinRT.Interop.WindowNative.GetWindowHandle(window));
            await SettleAsync();
            Check(!window.AppWindow.IsVisible, "Closing hides instead of terminating.");
            window.ShowWindow();
            await SettleAsync();
            Check(window.AppWindow.IsVisible && model.ShortcutReference == reference, "Reopen preserves state.");
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ui-parity-results.txt"),
                "PASS WinUI XAML selection, command invalidation, recovery lock, persistent recovery, resident exclusion, " +
                "shortcut confirmation/cancellation/default/overlap, update consent/restart/error/retry, " +
                "partial restore, destination disconnect, durable pending warning, reconnect without movement, " +
                "error visibility, pinned footer with simultaneous warnings, one summary, compact layout, light/dark themes, restart, close-to-hide and reopen.");
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "ui-parity-results.txt"), error.ToString());
            Environment.ExitCode = 1;
            throw;
        }
        finally
        {
            shortcuts.Release();
            CleanupTestState(directory);
            window.ExitWindow();
        }
    }

    private static void CleanupTestState(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (string name in new[] { "session.json", "session.json.tmp", "shortcuts.json", "shortcuts.json.tmp" })
            File.Delete(Path.Combine(directory, name));
        Directory.Delete(directory);
    }

    private static async Task SettleAsync() => await Task.Delay(150);
    private static async Task<ContentDialog> WaitForDialogAsync(Grid root, Task<bool> confirmation)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            ContentDialog? dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot)
                .SelectMany(p => Descendants(p.Child).Prepend(p.Child)).OfType<ContentDialog>().SingleOrDefault();
            if (dialog is not null) return dialog;
            if (confirmation.IsCompleted)
                throw new InvalidOperationException($"Confirmation completed before showing a dialog: {await confirmation}.");
            await Task.Delay(50);
        }
        throw new TimeoutException("Confirmation dialog did not open.");
    }
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("UI parity failed: " + message);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class TestHotkeys : IHotkeyBackend
    {
        public void Register(int id, Shortcut shortcut) { }
        public void Unregister(int id) { }
    }

    private sealed class TestDesktop : IDesktop
    {
        public List<Display> Displays { get; } = [
            new("test-a", @"\\.\DISPLAY1", "Desk", new(-1920, 0, 0, 1080), new(-1920, 0, 0, 1040)),
            new("test-b", @"\\.\DISPLAY4", "Destination", new(0, 0, 1920, 1080), new(0, 40, 1920, 1080))];
        private readonly Dictionary<long, string> markers = [];
        private readonly Dictionary<long, SavedWindow> windows;
        private readonly SavedWindow resident;
        public TestDesktop()
        {
            var placement = new Placement(0, 1, new(-1, -1), new(-1, -1), new(-1800, 100, -1300, 600));
            resident = new(2, 123, 1000, "ResidentWindow", placement, Displays[1]);
            windows = new()
            {
                [1] = new(1, 123, 1000, "UiParityWindow", placement, Displays[0]), [2] = resident
            };
        }
        public bool FailRestore { get; set; }
        public int RestoreCount { get; private set; }
        public bool ResidentUnchanged => windows[2] == resident;
        public IReadOnlyList<Display> GetDisplays() => Displays;
        public Display GetPointerDisplay() => Displays[1];
        public WindowScan CaptureWindows(string token, Display target)
        {
            foreach (SavedWindow window in windows.Values) markers[window.Handle] = token;
            return new(windows.Values.ToList(), []);
        }
        public bool Matches(SavedWindow window, string token) => markers.GetValueOrDefault(window.Handle) == token;
        public void Mark(SavedWindow window, string token) { }
        public void Unmark(SavedWindow window, string token) => markers.Remove(window.Handle);
        public void Gather(SavedWindow window, Display target) => windows[window.Handle] = window with { Origin = target };
        public void Restore(SavedWindow window)
        {
            if (FailRestore) throw new InvalidOperationException("Simulated restoration failure.");
            RestoreCount++;
            windows[window.Handle] = window;
        }
    }
}
#endif
