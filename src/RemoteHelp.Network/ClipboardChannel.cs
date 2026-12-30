using System.Buffers.Binary;
using System.IO;

namespace RemoteHelp.Network;

// One writer and one reader per session, sharing the existing TLS stream.
public sealed class ClipboardChannel(Action<byte[]> receive, Action? starting = null)
{
    public const int Limit = 32 * 1024 * 1024;
    private const int Chunk = 128 * 1024;
    private byte[]? outgoing, incoming;
    private int sent, received;
    public bool Busy => Volatile.Read(ref outgoing) != null;

    public bool Offer(byte[] data) => data.Length is > 0 and <= Limit &&
        Interlocked.CompareExchange(ref outgoing, data, null) == null;

    internal async Task WriteAsync(Stream stream, CancellationToken token)
    {
        var data = Volatile.Read(ref outgoing);
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, data?.Length ?? 0);
        await stream.WriteAsync(header, token);
        if (data == null) return;
        int n = Math.Min(Chunk, data.Length - sent);
        await stream.WriteAsync(data.AsMemory(sent, n), token);
        sent += n;
        if (sent != data.Length) return;
        sent = 0;
        Volatile.Write(ref outgoing, null);
    }

    internal async Task ReadAsync(Stream stream, bool allowed, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size == 0 && incoming == null) return;
        if (!allowed || size is <= 0 or > Limit || incoming != null && incoming.Length != size)
            throw new InvalidDataException();
        if (incoming == null)
        {
            starting?.Invoke();
            incoming = new byte[size];
        }
        int n = Math.Min(Chunk, size - received);
        await stream.ReadExactlyAsync(incoming.AsMemory(received, n), token);
        received += n;
        if (received != size) return;
        var complete = incoming;
        incoming = null;
        received = 0;
        receive(complete);
    }
}
