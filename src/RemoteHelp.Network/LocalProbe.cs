using System.Net;
using System.Net.Sockets;

namespace RemoteHelp.Network;

public static class LocalProbe
{
    private const int Port = 48127;

    public static async Task RunAsync(bool listen, IPAddress address, CancellationToken token)
    {
        if (listen)
        {
            using var server = new TcpListener(address, Port);
            server.Start(1);
            using var peer = await server.AcceptTcpClientAsync(token);
            await ExchangeAsync(peer.GetStream(), true, token);
        }
        else
        {
            using var client = new TcpClient();
            await client.ConnectAsync(address, Port, token);
            await ExchangeAsync(client.GetStream(), false, token);
        }
    }

    private static async Task ExchangeAsync(NetworkStream stream, bool listen, CancellationToken token)
    {
        byte[] ping = "RemoteHelp-Test-PING"u8.ToArray();
        byte[] pong = "RemoteHelp-Test-PONG"u8.ToArray();
        if (!listen)
            await stream.WriteAsync(ping, token);

        byte[] received = new byte[ping.Length];
        await stream.ReadExactlyAsync(received, token);
        if (!received.SequenceEqual(listen ? ping : pong))
            throw new System.IO.IOException("Unerwartete Antwort am Testport.");

        if (listen)
            await stream.WriteAsync(pong, token);
    }
}
