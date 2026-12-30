using System.Buffers.Binary;
using System.Windows.Media;
using System.Reflection;
using RemoteHelp.Core;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using RemoteHelp.Network;
using RemoteHelp.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Diagnostics;
using System.IO;

namespace RemoteHelp.App;

public partial class MainWindow : Window
{
    private CancellationTokenSource? active;
    private readonly IPAddress? host = NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(n => n.Name == "vEthernet (Default Switch)")?.GetIPProperties()
        .UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address;

    private static readonly Assembly Build = typeof(MainWindow).Assembly;
    private static readonly string? Role = Build.GetName().Name switch
    {
        "Hilfe-erhalten" => "Empfänger",
        "Hilfe-geben" => "Helfer",
        _ => null
    };
    private static string Metadata(string key) =>
        Build.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    private const string HelperDisplayName = "Björn";

    private void ConfigureRole()
    {
        if (Role == null) return;
        bool helper = Role == "Helfer";
        string name = HelperDisplayName;
        Title = helper ? "Remote Help · Hilfe geben" : "Remote Help · Hilfe erhalten";
        Advanced.Visibility = TestButton.Visibility = Visibility.Collapsed;
        Simple.Visibility = Visibility.Visible;
        Heading.Text = helper ? "Hilfe geben" : "Hilfe von " + name;
        Description.Text = helper ? "Warte auf die Anfrage des anderen PCs. Sobald sie eintrifft, kannst du die Fernhilfe annehmen." :
            "Wenn du startest, kann " + name + " deinen Bildschirm sehen und Maus und Tastatur bedienen. Du kannst die Hilfe jederzeit beenden.";
        Start.Content = helper ? "Auf Anfrage warten" : "Hilfe starten";
        Result.Text = "";
    }

    public MainWindow()
    {
        InitializeComponent();
        Helper.IsChecked = host != null;
        if (host == null)
            Guest.IsChecked = true;
        Address.Text = host?.ToString() ?? "";
        Helper.Checked += ModeChanged;
        Guest.Checked += ModeChanged;
        UpdateOptions();
        ConfigureRole();
        VersionLabel.Text = "v" + CurrentVersion.ToString(3);
        if (Role != null) Loaded += InitializeServices;
        Closed += (_, _) => lifetime.Cancel();
        Closing += (_, args) =>
        {
            if (maintenance != null)
            {
                args.Cancel = true;
                closeRequested = true;
                maintenance.Cancel();
                return;
            }
            if (active == null) return;
            args.Cancel = true;
            closeRequested = true;
            active.Cancel();
        };
    }

    private void ShowState(string label, bool waiting = false)
    {
        StateLabel.Text = label;
        Dot.Fill = waiting ? Brushes.DarkOrange : label == "Bereit" ? Brushes.SlateGray : Brushes.SeaGreen;
        Busy.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool closeRequested;

    private void ModeChanged(object sender, RoutedEventArgs e) => UpdateOptions();

    private void UpdateOptions()
    {
        bool local = Local.IsChecked == true;
        bool helper = Helper.IsChecked == true;
        Address.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
        PeerName.Visibility = !local && !helper ? Visibility.Visible : Visibility.Collapsed;
        TargetLabel.Text = local ? "IPv4-Adresse des Helfers am Hyper-V Default Switch" :
            helper ? $"Tailscale · Dein PC-Name ist {Environment.MachineName}" :
            "Tailscale · PC-Name des Helfers (bei nur einem anderen Gerät optional)";
        Result.Text = local ? "Zuerst auf dem Host starten, dann in der VM." :
            "Tailscale verbindet sich beim Start der Sitzung. Bereits aktive Verbindungen bleiben bestehen.";
    }

    private void TestClick(object sender, RoutedEventArgs e) => Run(true);
    private void StartClick(object sender, RoutedEventArgs e) => Run(false);
    private void StopClick(object sender, RoutedEventArgs e) => active?.Cancel();
    private void ApproveClick(object sender, RoutedEventArgs e) => approval?.TrySetResult();
    private TaskCompletionSource? approval;

    private async void Run(bool probe)
    {
        if (active != null)
        {
            active.Cancel();
            return;
        }

        bool listen = Role == null ? Helper.IsChecked == true : Role == "Helfer";
        TailscaleSession? vpn = Role == null && Local.IsChecked == true ? null : new();
        IPAddress? ip = null;
        if (vpn == null && (!IPAddress.TryParse(Address.Text.Trim(), out ip) ||
            ip.GetAddressBytes() is not [172, >= 16 and <= 31, _, _] and not [192, 168, _, _] and not [10, _, _, _] ||
            (listen && !ip.Equals(host))))
        {
            Result.Text = listen ? "Bitte die lokale IPv4-Adresse des Default Switch verwenden." :
                "Bitte die private IPv4-Adresse aus dem Helferfenster eintragen.";
            return;
        }

        using var timeout = new CancellationTokenSource(probe ? TimeSpan.FromSeconds(listen ? 120 : 10) : Timeout.InfiniteTimeSpan);
        using var cancel = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancel.Token);
        active = cancel;
        Upgrade.Visibility = Visibility.Collapsed;
        Roles.IsEnabled = ConnectionOptions.IsEnabled = false;
        Start.IsEnabled = false;
        TestButton.IsEnabled = false;
        if (Role != null) Setup.Visibility = Visibility.Collapsed;
        StopButton.Content = "Abbrechen";
        StopButton.Visibility = Visibility.Visible;
        Controls.Visibility = Visibility.Visible;
        ShowState(probe ? "Test läuft" : "Verbinden", true);
        StopButton.Background = Brushes.SlateGray;
        Result.Text = listen ? "Warte bis zu zwei Minuten auf die VM …" : "Verbinde mit dem Host …";
        try
        {
            if (vpn != null)
            {
                Result.Text = "Tailscale wird verbunden …";
                ip = await vpn.ConnectAsync(listen, Role == null ? PeerName.Text.Trim() : Metadata("HelpHost"), linked.Token);
                Result.Text = listen ? "Warte auf die Gegenstelle …" : "Verbinde mit dem Helfer …";
            }
            if (!probe)
            {
                Setup.Visibility = Visibility.Collapsed;
                Result.Text = listen ? "Warte auf die Gegenstelle …" : "Verbinde mit dem Helfer …";
                await ShareAsync(listen, ip!, linked.Token);
                Result.Text = "Sitzung beendet.";
                return;
            }
            await LocalProbe.RunAsync(listen, ip!, linked.Token);
            Result.Text = listen ? "Testanfrage empfangen und beantwortet." : "Test erfolgreich. Antwort des Hosts empfangen.";
        }
        catch (OperationCanceledException)
        {
            Result.Text = cancel.IsCancellationRequested ? "Verbindung beendet." : "Zeit abgelaufen. Host erneut starten und Adresse prüfen.";
        }
        catch (IOException)
        {
            Result.Text = "Verbindung geschlossen oder unterbrochen.";
        }
        catch (Exception ex)
        {
            Result.Text = ex.GetBaseException().Message;
        }
        finally
        {
            linked.Cancel();
            if (vpn != null)
            {
                StopButton.IsEnabled = false;
                try
                {
                    await vpn.DisconnectAsync();
                    if (vpn.AlreadyRunning) Result.Text += " Tailscale war bereits aktiv.";
                }
                catch (Exception)
                {
                    closeRequested = false;
                    Result.Text = "Trennung konnte nicht bestätigt werden. Bitte Tailscale manuell trennen.";
                }
                StopButton.IsEnabled = true;
            }
            active = null;
            ShowState("Bereit");
            Controls.Visibility = Visibility.Collapsed;
            Roles.IsEnabled = ConnectionOptions.IsEnabled = true;
            RestoreWindow();
            RefreshUpgrade();
            if (closeRequested) Close();
        }
    }
    private async Task ShareAsync(bool viewer, IPAddress ip, CancellationToken token)
    {
        using var mouse = new MouseControl();
        var transfer = new ClipboardSession(Dispatcher, viewer, new System.Windows.Interop.WindowInteropHelper(this).Handle,
            message => KeyboardStatus.Text = message, token);
        clipboard = transfer;
        Permission allowed = Permission.View;
        int frames = 0;
        var clock = new Stopwatch();
        Task Confirm(string code) => Dispatcher.Invoke(() =>
        {
            token.ThrowIfCancellationRequested();
            if (Role == "Empfänger")
            {
                Result.Text = "Warte auf die Bestätigung von " + HelperDisplayName + " …";
                return Task.CompletedTask;
            }
            approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Code.Text = code;
            AllowKeyboard.Visibility = AllowMouse.Visibility = viewer ? Visibility.Collapsed : Visibility.Visible;
            Approve.Content = viewer ? "Code stimmt · Ansicht öffnen" : "Code stimmt · Hauptbildschirm freigeben";
            ShowState("Anfrage");
            Approval.Visibility = Visibility.Visible;
            Result.Text = viewer ? "Bei Abweichung beenden." : "Alle sichtbaren Inhalte des Hauptbildschirms werden übertragen.";
            if (Role == "Helfer")
            {
                Question.Text = "Verbindungsanfrage von";
                Approve.Content = "Hilfe annehmen";
                Result.Text = "Nur bestätigen, wenn du diese Anfrage erwartest.";
            }
            return WaitForApproval(approval.Task, token);
        });

        using var capture = viewer ? null : new DesktopCapture();
        WriteableBitmap? screen = null;
        byte[] pixels = [];
        long transferred = 0;
        async Task ShowFrame(byte[] packet)
        {
            if (packet.Length == 0 && screen != null) return;
            if (packet.Length <= 5 || packet[0] > 1) throw new InvalidDataException();
            int x = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(1));
            int y = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(3));
            using var stream = new MemoryStream(packet, 5, packet.Length - 5, false);
            BitmapDecoder decoder = packet[0] == 1
                ? new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.None)
                : new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.None);
            var image = decoder.Frames[0];
            int w = image.PixelWidth, h = image.PixelHeight;
            if (w > 1920 - x || h > 1080 - y) throw new InvalidDataException();
            if (pixels.Length < w * h * 4) pixels = new byte[w * h * 4];
            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0);
            converted.CopyPixels(pixels, w * 4, 0);
            await Dispatcher.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested) return;
                if (Picture.Visibility != Visibility.Visible)
                {
                    Panel.Visibility = Visibility.Collapsed;
                    Footer.Padding = new Thickness(16, 8, 16, 10);
                    Controls.Margin = new Thickness(0, 4, 0, 0);
                    MinWidth = 540;
                    SizeToContent = SizeToContent.Manual;
                    ResizeMode = ResizeMode.CanResize;
                    Width = Math.Min(1100, SystemParameters.WorkArea.Width);
                    Height = Math.Min(760, SystemParameters.WorkArea.Height);
                    Left = (SystemParameters.WorkArea.Width - Width) / 2;
                    Top = (SystemParameters.WorkArea.Height - Height) / 2;
                    Full.Visibility = Picture.Visibility = Visibility.Visible;
                }
                screen ??= new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
                if (x + w > screen.PixelWidth || y + h > screen.PixelHeight) throw new InvalidDataException();
                screen.WritePixels(new Int32Rect(x, y, w, h), pixels, w * 4, 0);
                Picture.Source = screen;
            });
        }

        void CountFrame(int bytes)
        {
            bool first = !clock.IsRunning;
            if (first) clock.Start();
            transferred += bytes + 4;
            if (bytes > 0) frames++;
            if (!first && clock.ElapsedMilliseconds < 1000) return;
            string status = viewer ? "Live-Ansicht" : "Hauptbildschirm wird geteilt";
            status += allowed switch
            {
                Permission.Mouse => " · Maus",
                Permission.Keyboard => " · Tastatur",
                Permission.View => " · Nur Ansicht",
                _ => " · Maus und Tastatur"
            };
            if (clock.ElapsedMilliseconds >= 1000)
            {
                status += frames == 0 ? " · Standbild" : $" · {frames / clock.Elapsed.TotalSeconds:F1} Bilder/s";
                status += $" · {transferred * 8 / clock.Elapsed.TotalSeconds / 1e6:F2} Mbit/s";
                transferred = 0;
                frames = 0;
                clock.Restart();
            }
            if (viewer || Role == null) Dispatcher.Invoke(() => Result.Text = status);
        }

        await Task.Run(() => ScreenSession.RunAsync(viewer, ip, Confirm, () => capture!.Primary(), ShowFrame, CountFrame,
            () => Role == "Empfänger" ? Permission.Mouse | Permission.Keyboard : Dispatcher.Invoke(() =>
                (AllowMouse.IsChecked == true ? Permission.Mouse : Permission.View) |
                (AllowKeyboard.IsChecked == true ? Permission.Keyboard : Permission.View)),
            enabled => Dispatcher.Invoke(() =>
            {
                allowed = enabled;
                ShowState("Hilfe aktiv");
                StopButton.Background = new SolidColorBrush(Color.FromRgb(186, 39, 65));
                StopButton.Content = "Hilfe beenden";
                if (Role == "Empfänger")
                    Result.Text = HelperDisplayName + " sieht deinen Bildschirm und kann Maus und Tastatur bedienen sowie Text und Dateien kopieren.";
                controlling = viewer && enabled.HasFlag(Permission.Mouse);
                keyboardAllowed = viewer && enabled.HasFlag(Permission.Keyboard);
                KeyboardStatus.Visibility = keyboardAllowed ? Visibility.Visible : Visibility.Collapsed;
                if (!viewer) Title = "Remote Help · Hilfe aktiv";
            }),
            () => Dispatcher.Invoke(DrainEvents),
            e => Dispatcher.Invoke(() =>
            {
                token.ThrowIfCancellationRequested();
                if (e.Action == InputAction.Copy)
                {
                    _ = transfer.SendAsync(e.X);
                    return;
                }
                if (e.Action is InputAction.Key or InputAction.Text)
                {
                    KeyboardControl.Apply(e, new System.Windows.Interop.WindowInteropHelper(this).Handle);
                    return;
                }
                mouse.Apply(e, new System.Windows.Interop.WindowInteropHelper(this).Handle);
            }), transfer.Channel, token, Role == null ? null : Metadata("HelpPin")), token);
    }

    private async Task WaitForApproval(Task pending, CancellationToken token)
    {
        await pending;
        token.ThrowIfCancellationRequested();
        Approval.Visibility = Visibility.Collapsed;
        ShowState("Verbinden", true);
        Result.Text = "Warte auf die Gegenseite …";
    }

    private void FullClick(object sender, RoutedEventArgs e)
    {
        bool expand = WindowStyle != WindowStyle.None;
        WindowState = WindowState.Normal;
        WindowStyle = expand ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        if (expand) WindowState = WindowState.Maximized;
        Full.Content = expand ? "Fenster (Esc)" : "Vollbild (F11)";
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Full.IsVisible && (e.Key == Key.F11 || (e.Key == Key.Escape && WindowStyle == WindowStyle.None)))
            FullClick(this, e);
        base.OnKeyDown(e);
    }

    private void RestoreWindow()
    {
        if (WindowStyle == WindowStyle.None) FullClick(this, new RoutedEventArgs());
        WindowState = WindowState.Normal;
        controlling = false;
        if (Role == "Empfänger") Title = "Remote Help · Hilfe erhalten";
        else if (Role == null) Title = "Remote Help · Tailscale";
        keyboardAllowed = false;
        KeyboardStatus.Visibility = Visibility.Collapsed;
        AllowKeyboard.IsChecked = AllowMouse.IsChecked = false;
        Picture.ReleaseMouseCapture();
        clipboard = null;
        pendingEvents.Clear();
        Picture.Source = null;
        approval = null;
        Approval.Visibility = Picture.Visibility = Full.Visibility = StopButton.Visibility = Visibility.Collapsed;
        Panel.Visibility = Setup.Visibility = Visibility.Visible;
        Footer.Padding = new Thickness(28, 12, 28, 20);
        Controls.Margin = new Thickness(0, 10, 0, 0);
        MinWidth = 400;
        Start.IsEnabled = TestButton.IsEnabled = true;
        ResizeMode = ResizeMode.CanMinimize;
        Width = 480;
        SizeToContent = SizeToContent.Height;
    }
}
