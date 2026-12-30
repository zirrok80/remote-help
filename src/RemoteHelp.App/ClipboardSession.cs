using RemoteHelp.Core;
using RemoteHelp.Network;
using RemoteHelp.Windows;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace RemoteHelp.App;

internal sealed class ClipboardSession
{
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    private readonly Dispatcher dispatcher;
    private readonly bool viewer;
    private readonly nint window;
    private readonly Action<string> status;
    private readonly CancellationToken token;
    private nint pasteTarget;
    private ushort request;
    private uint localSequence;
    private bool waiting, preparing;
    public ClipboardChannel Channel { get; }

    public ClipboardSession(Dispatcher dispatcher, bool viewer, nint window, Action<string> status, CancellationToken token)
    {
        this.dispatcher = dispatcher;
        this.viewer = viewer;
        this.window = window;
        this.status = status;
        this.token = token;
        Channel = new ClipboardChannel(Receive, () => pasteTarget = KeyboardControl.GetForegroundWindow());
    }

    public RemoteInput? RequestCopy()
    {
        if (waiting || preparing || Channel.Busy)
        {
            status("Übertragung läuft – bitte warten");
            return null;
        }
        if (++request == 0) request++;
        waiting = true;
        localSequence = GetClipboardSequenceNumber();
        status("Kopiere vom anderen PC …");
        _ = ExpireAsync(request);
        return new(InputAction.Copy, request, 0);
    }

    private async Task ExpireAsync(ushort id)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(3), token); }
        catch (OperationCanceledException) { return; }
        if (!waiting || request != id) return;
        waiting = false;
        status("Kopieren abgelaufen – erneut versuchen");
    }

    public async Task SendAsync(ushort id = 0)
    {
        if (waiting || preparing || Channel.Busy)
        {
            if (viewer) status("Übertragung läuft – bitte warten");
            return;
        }
        preparing = true;
        try
        {
            uint expectedOwner = 0;
            if (!viewer)
            {
                nint target = KeyboardControl.GetForegroundWindow();
                if (target == window || target == 0) throw new InvalidDataException();
                GetWindowThreadProcessId(target, out expectedOwner);
                uint before = GetClipboardSequenceNumber();
                KeyboardControl.Apply(new(InputAction.Key, 0x43, 1), window);
                for (int i = 0; i < 50 && GetClipboardSequenceNumber() == before; i++)
                    await Task.Delay(20, token);
                GetWindowThreadProcessId(GetClipboardOwner(), out uint owner);
                if (GetClipboardSequenceNumber() == before || expectedOwner == 0 || owner != expectedOwner ||
                    KeyboardControl.GetForegroundWindow() != target) throw new InvalidDataException();
            }
            var package = ClipboardPackage.Capture();
            if (!viewer)
            {
                GetWindowThreadProcessId(GetClipboardOwner(), out uint owner);
                if (owner != expectedOwner) throw new InvalidDataException();
            }
            if (viewer) status("Übertrage Zwischenablage …");
            var bytes = await Task.Run(() => package.Encode(id, token), token);
            token.ThrowIfCancellationRequested();
            Channel.Offer(bytes);
            if (viewer)
            {
                while (Channel.Busy) await Task.Delay(50, token);
                status("Zwischenablage gesendet");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ExternalException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (viewer) status("Nicht übertragen: Text oder lokale Dateien bis 32 MiB, keine Ordner");
            else Channel.Offer(BitConverter.GetBytes(id));
        }
        finally { preparing = false; }
    }

    // Called on the network reader; only clipboard access runs on the STA dispatcher.
    private void Receive(byte[] data)
    {
        if (data.Length < 2) throw new InvalidDataException();
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(data);
        if (viewer)
        {
            if (!dispatcher.Invoke(() => waiting && id == request)) return;
        }
        else if (id != 0) throw new InvalidDataException();

        nint target = pasteTarget;
        if (!viewer && (target == 0 || target == window || KeyboardControl.GetForegroundWindow() != target)) return;
        try
        {
            if (data.Length == 2) throw new InvalidDataException();
            var package = ClipboardPackage.Decode(data, token);
            dispatcher.Invoke(() =>
            {
                token.ThrowIfCancellationRequested();
                if (viewer)
                {
                    if (!waiting || id != request) return;
                    waiting = false;
                    if (GetClipboardSequenceNumber() != localSequence)
                    {
                        status("Lokale Zwischenablage geändert – nicht überschrieben");
                        return;
                    }
                }
                else if (KeyboardControl.GetForegroundWindow() != target) return;
                package.Install();
                if (viewer) status("Kopiert – lokal mit Strg+V einfügen");
                else if (KeyboardControl.GetForegroundWindow() == target)
                    KeyboardControl.Apply(new(InputAction.Key, 0x56, 1), window);
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ExternalException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException)
        {
            if (viewer) dispatcher.Invoke(() =>
            {
                if (id != request || token.IsCancellationRequested) return;
                waiting = false;
                status("Kopieren fehlgeschlagen – Auswahl und Größe prüfen");
            });
        }
    }
}
