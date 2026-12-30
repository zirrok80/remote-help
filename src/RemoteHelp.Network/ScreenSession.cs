using RemoteHelp.Core;
using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RemoteHelp.Network;

public static class ScreenSession
{
    private const int Port = 48128;
    private const int MaxFrame = 4_000_000;

    public static async Task RunAsync(bool viewer, IPAddress address,
        Func<string, Task> confirm, Func<byte[]> capture, Func<byte[], Task> display,
        Action<int> frameDone, Func<Permission> granted, Action<Permission> setPermission,
        Func<RemoteInput[]> drain, Action<RemoteInput> apply, ClipboardChannel clipboard, CancellationToken stop, string? pin = null)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(stop);
        setup.CancelAfter(TimeSpan.FromMinutes(2));
        using var peer = viewer ? await AcceptAsync(address, setup.Token) : await ConnectAsync(address, setup.Token);
        peer.NoDelay = true;
        using var certificate = CreateCertificate(viewer ? pin : null);
        using var tls = new SslStream(peer.GetStream(), false, (_, remote, _, _) =>
            remote != null && (viewer || pin == null || remote.GetCertHashString(HashAlgorithmName.SHA256) == pin));
        if (viewer)
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate = certificate, ClientCertificateRequired = true,
                EnabledSslProtocols = SslProtocols.Tls13
            }, setup.Token);
        else
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = "RemoteHelp", ClientCertificates = new X509CertificateCollection { certificate },
                EnabledSslProtocols = SslProtocols.Tls13
            }, setup.Token);

        var local = certificate.GetCertHash(HashAlgorithmName.SHA256);
        var remote = tls.RemoteCertificate!.GetCertHash(HashAlgorithmName.SHA256);
        byte[] pair = viewer ? [..local, ..remote] : [..remote, ..local];
        string code = Convert.ToHexString(SHA256.HashData(pair), 0, 8);
        var approval = confirm(pin == null ? string.Join(" ", code.Chunk(4).Select(group => new string(group))) :
            ((IPEndPoint)peer.Client.RemoteEndPoint!).Address.ToString());
        var ready = ReadReadyAsync(tls, setup.Token);
        await await Task.WhenAny(approval, ready);
        await approval.WaitAsync(setup.Token);
        await tls.WriteAsync(new byte[]{5}, setup.Token);
        await ready;

        Permission enabled = viewer ? Permission.View : granted();
        if (viewer)
        {
            byte[] permission = new byte[1];
            await tls.ReadExactlyAsync(permission, setup.Token);
            if (permission[0] is < 32 or > 35) throw new InvalidDataException("Bitte auf beiden PCs dieselbe Version starten.");
            enabled = (Permission)(permission[0] - 32);
        }
        else
            await tls.WriteAsync(new byte[]{(byte)(32 + (byte)enabled)}, setup.Token);
        setPermission(enabled);

        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var acknowledged = new SemaphoreSlim(0, 1);
        var input = viewer
            ? SendInputAsync(tls, acknowledged, drain, clipboard, session.Token)
            : ReceiveInputAsync(tls, acknowledged, enabled, apply, clipboard, session.Token);
        var frames = TransferFramesAsync(tls, viewer, acknowledged, capture, display, frameDone, clipboard, enabled, session.Token);
        await Task.WhenAny(input, frames);
        session.Cancel();
        await Task.WhenAll(input, frames);
    }

    private static async Task TransferFramesAsync(Stream tls, bool viewer, SemaphoreSlim acknowledged,
        Func<byte[]> capture, Func<byte[], Task> display, Action<int> frameDone, ClipboardChannel clipboard, Permission enabled, CancellationToken stop)
    {
        byte[] header = new byte[4];
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(67));
        while (!stop.IsCancellationRequested)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var token = timeout.Token;
            int bytes;
            if (viewer)
            {
                await clipboard.ReadAsync(tls, enabled.HasFlag(Permission.Keyboard), token);
                await tls.ReadExactlyAsync(header, token);
                int size = BinaryPrimitives.ReadInt32BigEndian(header);
                if (size is < 0 or > MaxFrame) throw new InvalidDataException("Ungültige Bildgröße.");
                byte[] packet = new byte[size];
                await tls.ReadExactlyAsync(packet, token);
                await display(packet);
                bytes = size;
                acknowledged.Release();
            }
            else
            {
                await clipboard.WriteAsync(tls, token);
                byte[] packet = capture();
                bytes = packet.Length;
                BinaryPrimitives.WriteInt32BigEndian(header, packet.Length);
                await tls.WriteAsync(header, token);
                await tls.WriteAsync(packet, token);
                await acknowledged.WaitAsync(token);
                await timer.WaitForNextTickAsync(token);
            }
            frameDone(bytes);
        }
    }

    // 0 confirms a frame, 1–64 count ordered input events, 65 carries a clipboard chunk.
    private static async Task SendInputAsync(Stream tls, SemaphoreSlim acknowledged,
        Func<RemoteInput[]> drain, ClipboardChannel clipboard, CancellationToken token)
    {
        byte[] confirmation = [0];
        while (!token.IsCancellationRequested)
        {
            if (await acknowledged.WaitAsync(16, token))
                await tls.WriteAsync(confirmation, token);
            var events = drain();
            if (events.Length == 0 && !clipboard.Busy) continue;
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            if (events.Length > 0) writer.Write((byte)events.Length);
            foreach (var e in events)
            {
                writer.Write((byte)e.Action);
                writer.Write(e.X);
                writer.Write(e.Y);
                writer.Write(e.Delta);
            }
            if (events.Length > 0) await tls.WriteAsync(buffer.ToArray(), token);
            if (clipboard.Busy)
            {
                await tls.WriteAsync(new byte[] { 65 }, token);
                await clipboard.WriteAsync(tls, token);
            }
        }
    }

    private static async Task ReceiveInputAsync(Stream tls, SemaphoreSlim acknowledged,
        Permission enabled, Action<RemoteInput> apply, ClipboardChannel clipboard, CancellationToken token)
    {
        byte[] count = new byte[1];
        while (!token.IsCancellationRequested)
        {
            await tls.ReadExactlyAsync(count, token);
            if (count[0] == 0)
            {
                acknowledged.Release();
                continue;
            }
            if (count[0] == 65)
            {
                await clipboard.ReadAsync(tls, enabled.HasFlag(Permission.Keyboard), token);
                continue;
            }
            if (count[0] > 64) throw new InvalidDataException();
            byte[] data = new byte[count[0] * 7];
            await tls.ReadExactlyAsync(data, token);
            using var reader = new BinaryReader(new MemoryStream(data));
            for (int i = 0; i < count[0]; i++)
            {
                token.ThrowIfCancellationRequested();
                var action = (InputAction)reader.ReadByte();
                var required = action switch
                {
                    InputAction.Text or InputAction.Key or InputAction.Copy => Permission.Keyboard,
                    >= InputAction.Move and <= InputAction.Release => Permission.Mouse,
                    _ => throw new InvalidDataException()
                };
                if (!enabled.HasFlag(required)) throw new InvalidDataException();
                var input = new RemoteInput(action, reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadInt16());
                apply(input);
            }
        }
    }
    private static X509Certificate2 CreateCertificate(string? pin)
    {
        if (pin != null)
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly);
            return store.Certificates.FirstOrDefault(c => c.HasPrivateKey && c.NotAfter > DateTime.Now &&
                c.GetCertHashString(HashAlgorithmName.SHA256) == pin) ??
                throw new InvalidOperationException("Das Helferzertifikat fehlt oder ist abgelaufen. Bitte beide Programme neu erstellen.");
        }
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=RemoteHelp", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
    }

    private static async Task ReadReadyAsync(Stream stream, CancellationToken token)
    {
        byte[] message = new byte[1];
        await stream.ReadExactlyAsync(message, token);
        if (message[0] != 5) throw new InvalidDataException("Bitte auf beiden PCs dieselbe Version starten.");
    }

    private static async Task<TcpClient> ConnectAsync(IPAddress address, CancellationToken token)
    {
        while (true)
        {
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(address, Port, token);
                return client;
            }
            catch (SocketException) when (address.GetAddressBytes()[0] == 100)
            {
                client.Dispose();
                await Task.Delay(1500, token);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    private static async Task<TcpClient> AcceptAsync(IPAddress address, CancellationToken token)
    {
        using var listener = new TcpListener(address, Port);
        listener.Start(1);
        return await listener.AcceptTcpClientAsync(token);
    }
}
