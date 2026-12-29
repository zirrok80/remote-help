using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace RemoteHelp.App;

internal record Release(string Version, string Hash, string Certificate, string Signature)
{
    internal void Verify(string role, string pin)
    {
        using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(Certificate));
        if (cert.GetCertHashString(HashAlgorithmName.SHA256) != pin) throw new CryptographicException();
        using var key = cert.GetRSAPublicKey();
        var data = Encoding.UTF8.GetBytes($"RemoteHelp|{role}|{Version}|{Hash}");
        if (key == null || !key.VerifyData(data, Convert.FromBase64String(Signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new CryptographicException();
    }
}

internal static class Downloads
{
    private const string Source = "https://github.com/zirrok80/remote-help/releases/latest/download/";
    private static readonly HttpClient Http = new() { MaxResponseContentBufferSize = 32768 };

    public static async Task<Release?> LatestAsync(string role, string pin, Version current, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using var response = await Http.GetAsync(Source + role + ".json", limit.Token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var release = JsonSerializer.Deserialize<Release>(await response.Content.ReadAsByteArrayAsync(limit.Token))
            ?? throw new InvalidDataException();
        release.Verify(role, pin);
        return Version.Parse(release.Version) > current ? release : null;
    }

    private static async Task FetchAsync(string url, string path, string expected, IProgress<int> progress, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(limit.Token);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, true);
        byte[] buffer = new byte[65536];
        int last = -1;
        while (true)
        {
            int read = await source.ReadAsync(buffer, limit.Token);
            if (read == 0) break;
            if (output.Position + read > 400_000_000) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, read), limit.Token);
            if (response.Content.Headers.ContentLength is long length && length > 0)
            {
                int percent = (int)(100 * output.Position / length);
                if (last != percent) progress.Report(last = percent);
            }
        }
        output.Position = 0;
        var hash = await SHA256.HashDataAsync(output, limit.Token);
        if (Convert.ToHexString(hash) != expected) throw new CryptographicException();
    }

    public static async Task UpdateAsync(string role, Release release, IProgress<int> progress, CancellationToken token)
    {
        string path = Environment.ProcessPath!;
        string next = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string backup = next + ".previous";
        try
        {
            await FetchAsync(Source + role + ".exe", next, release.Hash, progress, token);
            token.ThrowIfCancellationRequested();
            File.Move(path, backup);
            try
            {
                File.Move(next, path);
                using var restarted = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false })
                    ?? throw new IOException();
            }
            catch
            {
                File.Move(backup, path, true);
                throw;
            }
        }
        finally { File.Delete(next); }
    }

    public static async Task InstallVpnAsync(IProgress<int> progress, CancellationToken token)
    {
        const string url = "https://pkgs.tailscale.com/stable/tailscale-setup-1.106.6-amd64.msi";
        const string hash = "9B7BEF47BC3B6EB717118FC591413321EB0737C59B801C5347EC71DD25CAB38B";
        string path = Path.Combine(Path.GetTempPath(), $"Tailscale-{Guid.NewGuid():N}.msi");
        try
        {
            await FetchAsync(url, path, hash, progress, token);
            token.ThrowIfCancellationRequested();
            using var installer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })
                ?? throw new IOException();
            await installer.WaitForExitAsync();
            if (installer.ExitCode is not (0 or 3010)) throw new IOException();
        }
        finally { File.Delete(path); }
    }
}
