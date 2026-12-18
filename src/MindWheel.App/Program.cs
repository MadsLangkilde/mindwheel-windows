using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace MindWheel.App;

/// <summary>
/// Single instance (engine-host.md, Several shells): a second launch hands its activation to the first window and
/// exits, so there is one shell, one notification-area icon and one TLS front for phones.
/// </summary>
public static class Program
{
    /// <summary>installer\MindWheel.iss waits for this name to go before an update replaces MindWheel.</summary>
    public const string RunningMutex = "MindWheel.Shell";

    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var instance = AppInstance.FindOrRegisterForKey("MindWheel");
        if (!instance.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }
        instance.Activated += (_, _) => App.ActivatedAgain();
        // Held while MindWheel runs: the setup file of an update waits for it to be let go before it replaces the files.
        using var running = new Mutex(false, RunningMutex);
        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        GC.KeepAlive(running);
        return 0;
    }
}
