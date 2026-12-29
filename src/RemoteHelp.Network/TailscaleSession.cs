using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace RemoteHelp.Network;

public sealed class TailscaleSession
{
    private static readonly string Cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "Tailscale", "tailscale.exe");
    private Process? watcher;

    // The parent closes the pipe after normal cleanup. EOF alone indicates unexpected exit.
    public static async Task WatchAsync()
    {
        using var pipe = Console.OpenStandardInput();
        byte[] signal = new byte[1];
        if (await pipe.ReadAsync(signal) == 1 && signal[0] == 1 &&
            await pipe.ReadAsync(signal) == 0)
            await DisconnectOwnedAsync();
    }
    public bool AlreadyRunning { get; private set; }

    private static async Task<string> RunAsync(string arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(Cli)) throw new InvalidOperationException("Bitte Tailscale installieren und einmal anmelden.");
        using var process = Process.Start(new ProcessStartInfo(Cli, arguments)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Tailscale konnte nicht starten.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("Tailscale antwortet nicht.");
        }
        await error;
        if (process.ExitCode != 0)
            throw new InvalidOperationException("Tailscale-Befehl fehlgeschlagen. Bitte Anmeldung und Dienst prüfen.");
        return await output;
    }

    private static async Task<JsonElement> StatusAsync(CancellationToken token) =>
        JsonSerializer.Deserialize<JsonElement>(await RunAsync("status --json", token));

    private static string? State(JsonElement status) => status.GetProperty("BackendState").GetString();

    public static async Task<string> InstallationAsync(CancellationToken token)
    {
        if (!File.Exists(Cli)) return "Missing";
        return State(await StatusAsync(token)) ?? "Unknown";
    }

    public static async Task RegisterAsync(string key, CancellationToken token)
    {
        if (await InstallationAsync(token) != "NeedsLogin")
            throw new InvalidOperationException("Bitte den Gerätestatus erneut prüfen.");
        if (!key.StartsWith("tskey-auth-", StringComparison.Ordinal) || key.Any(char.IsWhiteSpace))
            throw new ArgumentException("Bitte den vollständigen Einrichtungsschlüssel einfügen.");

        // Pass a current-user-only pipe path to the CLI. The secret never enters the command line.
        string name = "RemoteHelp-" + Guid.NewGuid().ToString("N");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(18));
        await using var pipe = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.Out,
            1, System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        var login = RunAsync(@"up --timeout=15s --auth-key=file:\\.\pipe\" + name, limit.Token);
        bool supplied = false;
        try
        {
            var reading = pipe.WaitForConnectionAsync(limit.Token);
            if (await Task.WhenAny(reading, login) == login)
            {
                await login;
                throw new InvalidOperationException("Tailscale hat den Schlüssel nicht angefordert.");
            }
            await reading;
            byte[] secret = System.Text.Encoding.UTF8.GetBytes(key);
            try
            {
                await pipe.WriteAsync(secret, limit.Token);
                supplied = true;
            }
            finally
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret);
                pipe.Close();
            }
            await login;
        }
        finally
        {
            limit.Cancel();
            if (!login.IsCompletedSuccessfully)
            {
                try { await login; } catch { /* Preserve the original registration error. */ }
            }
            if (supplied && State(await StatusAsync(CancellationToken.None)) == "Running")
                await DisconnectOwnedAsync();
        }
    }

    public async Task<IPAddress> ConnectAsync(bool listen, string name, CancellationToken token)
    {
        var status = await StatusAsync(token);
        switch (State(status))
        {
            case "Running":
                AlreadyRunning = true;
                break;
            case "Stopped":
                watcher = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--watch-connection")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
                }) ?? throw new InvalidOperationException("Verbindungsüberwachung konnte nicht starten.");
                watcher.StandardInput.BaseStream.WriteByte(1);
                watcher.StandardInput.BaseStream.Flush();
                await RunAsync("up --timeout=15s", token);
                status = await StatusAsync(token);
                break;
            default:
                throw new InvalidOperationException("Bitte zuerst in Tailscale anmelden und die Gerätefreigabe prüfen.");
        }
        if (State(status) != "Running") throw new InvalidOperationException("Tailscale ist noch nicht bereit.");
        if (listen) return Address(status.GetProperty("Self"));
        if (!status.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Kein Helfer im Tailscale-Netz gefunden.");
        return ChoosePeer(peers, name);
    }

    internal static IPAddress ChoosePeer(JsonElement peers, string name)
    {
        var matches = peers.EnumerateObject().Select(p => p.Value)
            .Where(p => name.Length == 0 || string.Equals(p.GetProperty("HostName").GetString(), name, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException("Bitte den eindeutigen Windows-PC-Namen des Helfers eintragen und die Gerätefreigabe prüfen.");
        return Address(matches[0]);
    }

    private static IPAddress Address(JsonElement device)
    {
        foreach (var item in device.GetProperty("TailscaleIPs").EnumerateArray())
            if (IPAddress.TryParse(item.GetString(), out var ip) && ip.GetAddressBytes() is [100, >=64 and <=127, _, _])
                return ip;
        throw new InvalidOperationException("Keine Tailscale-IPv4-Adresse verfügbar.");
    }

    public async Task DisconnectAsync()
    {
        if (watcher == null) return;
        using var monitor = watcher;
        watcher = null;
        try
        {
            await DisconnectOwnedAsync();
            monitor.StandardInput.BaseStream.WriteByte(2);
            monitor.StandardInput.BaseStream.Flush();
        }
        finally { monitor.StandardInput.Close(); }
    }

    private static async Task DisconnectOwnedAsync()
    {
        await RunAsync("down", CancellationToken.None);
        if (State(await StatusAsync(CancellationToken.None)) != "Stopped")
            throw new InvalidOperationException("Bitte Tailscale manuell trennen.");

    }
}
