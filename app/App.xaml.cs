using System.Configuration;
using System.Data;
using System.Windows;

namespace BeatBridge;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    Mutex? instance;
    readonly CancellationTokenSource stop = new();
    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is ["--register-links"])
        {
            Invitation.Register();
            Shutdown();
            return;
        }
        instance = new Mutex(false, @"Local\Rycia.BeatLink.Desktop", out var first);
        string? url = e.Args.Length == 1 && e.Args[0].StartsWith("beatlink://", StringComparison.OrdinalIgnoreCase) ? e.Args[0] : null;
        if (!first)
        {
            if (url is { Length: <= 4096 }) try { InvitePipe.Forward(url); } catch { MessageBox.Show("Paste your invite into the open Beat Link window."); }
            Shutdown(); return;
        }
        void ShowInvite(string value) => Dispatcher.InvokeAsync(() => (MainWindow as ConsoleView)?.Review(value));
        _ = Task.Run(() => InvitePipe.Listen(ShowInvite, stop.Token));
        if (url != null) Dispatcher.InvokeAsync(() => ShowInvite(url), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        base.OnStartup(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        stop.Cancel();
        instance?.Dispose();
        base.OnExit(e);
    }
}

