using RemoteHelp.App;
using RemoteHelp.Network;
using System.IO;

static void Check(bool ok)
{
    if (!ok) throw new Exception("Clipboard test failed");
}

static async Task<ClipboardPackage> Transfer(ClipboardPackage package, ushort id)
{
    byte[]? result = null;
    var sender = new ClipboardChannel(_ => throw new Exception());
    var receiver = new ClipboardChannel(bytes => result = bytes);
    byte[] data = package.Encode(id, default);
    Check(sender.Offer(data) && !sender.Offer(data));
    while (sender.Busy)
    {
        using var wire = new MemoryStream();
        await sender.WriteAsync(wire, default);
        wire.Position = 0;
        try { await receiver.ReadAsync(wire, false, default); throw new Exception("Permission"); }
        catch (InvalidDataException) { }
        wire.Position = 0;
        await receiver.ReadAsync(wire, true, default);
        Check(wire.Position == wire.Length && (result == null) == sender.Busy);
    }
    Check(data.SequenceEqual(result!));
    return ClipboardPackage.Decode(result!, default);
}

var dir = Directory.CreateTempSubdirectory();
var files = new[] { Path.Combine(dir.FullName, "Übung 😀.bin"), Path.Combine(dir.FullName, "leer.txt") };
File.WriteAllBytes(files[0], System.Security.Cryptography.RandomNumberGenerator.GetBytes(400001));
File.WriteAllBytes(files[1], []);
foreach (ushort id in new ushort[] { 0, 3 })
{
    string text = "Grüße\r\n😀" + new string('x', 150000);
    Check((await Transfer(new(text, []), id)).Text == text);
    var copy = await Transfer(new(null, files), id);
    Check(copy.Files.Length == 2);
    for (int i = 0; i < files.Length; i++)
    {
        Check(Path.GetFileName(files[i]) == Path.GetFileName(copy.Files[i]));
        Check(File.ReadAllBytes(files[i]).SequenceEqual(File.ReadAllBytes(copy.Files[i])));
        File.Delete(copy.Files[i]);
    }
    Directory.Delete(Path.GetDirectoryName(copy.Files[0])!);
}
foreach (string name in new[] { "../escape", @"..\escape", "file:stream", "C:\\test" })
{
    using var wire = new MemoryStream();
    using var writer = new BinaryWriter(wire);
    writer.Write((ushort)0);
    writer.Write((byte)1);
    writer.Write(name);
    writer.Write(0);
    try { ClipboardPackage.Decode(wire.ToArray(), default); throw new Exception("Path"); }
    catch (InvalidDataException) { }
}
foreach (string path in files) File.Delete(path);
dir.Delete();
Console.WriteLine("OK: text, files, chunking, permissions, path validation");
