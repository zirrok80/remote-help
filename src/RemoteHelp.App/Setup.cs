using RemoteHelp.Network;
using System.Security.Cryptography;
using System.Windows;

namespace RemoteHelp.App;

public partial class MainWindow
{
    private static readonly Version CurrentVersion = Build.GetName().Version!;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? maintenance;
    private Release? available;
    private string step = "Check";

    private async void InitializeServices(object sender, RoutedEventArgs e)
    {
        Loaded -= InitializeServices;
        Start.IsEnabled = false;
        var check = CheckUpdatesAsync();
        await RefreshSetupAsync();
        await check;
    }

    private async Task CheckUpdatesAsync()
    {
        try
        {
            available = await Downloads.LatestAsync(Build.GetName().Name!, Metadata("UpdatePin"),
                CurrentVersion, lifetime.Token);
            VersionLabel.ToolTip = available == null ? "Kein neueres Release gefunden." : "Update verfügbar";
        }
        catch (Exception ex)
        {
            VersionLabel.ToolTip = ex is CryptographicException
                ? "Die Update-Signatur ist ungültig." : "Updateprüfung aktuell nicht möglich.";
        }
        RefreshUpgrade();
    }

    private void RefreshUpgrade()
    {
        if (available == null || active != null || maintenance != null || !Start.IsEnabled) return;
        Upgrade.Content = $"Version {available.Version} installieren und neu starten";
        Upgrade.Visibility = Visibility.Visible;
    }

    private async Task RefreshSetupAsync()
    {
        try { step = await TailscaleSession.InstallationAsync(lifetime.Token); }
        catch { step = "Check"; }
        bool ready = step is "Running" or "Stopped";
        Simple.Visibility = Start.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        Start.IsEnabled = ready;
        Wizard.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        if (ready)
        {
            ShowState("Bereit");
            RefreshUpgrade();
            return;
        }
        ShowState("Einrichtung");
        bool register = step == "NeedsLogin" && Role == "Empfänger";
        Secret.Visibility = register ? Visibility.Visible : Visibility.Collapsed;
        (StepHeading.Text, StepText.Text, SetupAction.Content) = step switch
        {
            "Missing" => ("Tailscale installieren",
                "Für die Verbindung brauchst du Tailscale. Öffne das geprüfte Windows-Setup und folge den Anweisungen. Eine Anmeldung kannst du überspringen.",
                "Tailscale herunterladen und installieren"),
            "NeedsLogin" when register => ("PC verbinden",
                "Füge den einmaligen Einrichtungsschlüssel von Björn ein. Damit tritt dieser PC seinem Tailscale-Netz bei. Die Fernhilfe startest du danach separat.",
                "PC einrichten"),
            "NeedsLogin" => ("Bei Tailscale anmelden", "Öffne Tailscale, melde dich an und prüfe dann die Verbindung.", "Erneut prüfen"),
            "NeedsMachineAuth" => ("Gerät bestätigen", "Bitte Björn, diesen PC in der Geräteliste von Tailscale zu bestätigen.", "Erneut prüfen"),
            _ => ("Tailscale prüfen", "Öffne Tailscale und prüfe, ob der Dienst bereit ist.", "Erneut prüfen")
        };
    }

    private async void SetupClick(object sender, RoutedEventArgs e) => await MaintainAsync(false);
    private async void UpdateClick(object sender, RoutedEventArgs e) => await MaintainAsync(true);

    private async Task MaintainAsync(bool update)
    {
        if (maintenance != null || active != null) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        maintenance = cancel;
        Setup.IsEnabled = false;
        Upgrade.Visibility = Visibility.Collapsed;
        ShowState(update ? "Update" : "Einrichtung", true);
        Result.Text = "Bitte warten …";
        var progress = new Progress<int>(p =>
        {
            if (maintenance == cancel) Result.Text = p == 100 ? "Download wird geprüft …" : $"Download · {p} %";
        });
        try
        {
            if (update)
            {
                await Downloads.UpdateAsync(Build.GetName().Name!, available!, progress, cancel.Token);
                closeRequested = true;
            }
            else if (step == "Missing")
                await Downloads.InstallVpnAsync(progress, cancel.Token);
            else if (step == "NeedsLogin" && Role == "Empfänger")
            {
                var key = Secret.Password.Trim();
                Secret.Clear();
                await TailscaleSession.RegisterAsync(key, cancel.Token);
            }
            Result.Text = "";
        }
        catch (Exception ex)
        {
            Result.Text = ex switch
            {
                CryptographicException => "Die Datei konnte nicht verifiziert werden. Bitte Björn informieren.",
                ArgumentException => "Bitte den vollständigen Einrichtungsschlüssel einfügen.",
                _ when update => "Update fehlgeschlagen. Prüfe Internetverbindung und Schreibrechte im Programmordner.",
                _ when step == "Missing" => "Installation abgebrochen oder fehlgeschlagen. Bitte erneut versuchen.",
                _ => "Einrichtung fehlgeschlagen. Bitte Tailscale und den einmaligen Schlüssel prüfen."
            };
        }
        finally
        {
            maintenance = null;
            Setup.IsEnabled = true;
            if (closeRequested) Close();
            else await RefreshSetupAsync();
        }
    }
}
