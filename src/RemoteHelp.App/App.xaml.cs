using RemoteHelp.Network;
using System.Windows;

namespace RemoteHelp.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--watch-connection"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { await TailscaleSession.WatchAsync(); }
            catch { MessageBox.Show("Bitte die Tailscale-Verbindung prüfen und manuell trennen.", "Remote Help"); }
            Shutdown();
            return;
        }
        new MainWindow().Show();
    }
}
