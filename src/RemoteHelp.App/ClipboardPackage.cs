using RemoteHelp.Network;
using System.IO;
using System.Text;
using System.Windows;

namespace RemoteHelp.App;

internal record ClipboardPackage(string? Text, string[] Files)
{
    private const int MaxFiles = 100;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static ClipboardPackage Capture()
    {
        if (Clipboard.ContainsFileDropList())
            return new(null, Clipboard.GetFileDropList().Cast<string>().ToArray());
        return new(Clipboard.GetText(), []);
    }

    public byte[] Encode(ushort id, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Utf8);
        writer.Write(id);
        if (Text != null)
        {
            if (Text.Length == 0 || Utf8.GetByteCount(Text) > ClipboardChannel.Limit - 3)
                throw new InvalidDataException();
            writer.Write((byte)0);
            writer.Write(Utf8.GetBytes(Text));
        }
        else
        {
            if (Files.Length is < 1 or > MaxFiles) throw new InvalidDataException();
            writer.Write((byte)Files.Length);
            foreach (string path in Files)
            {
                token.ThrowIfCancellationRequested();
                if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
                    (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidDataException();
                using var file = File.OpenRead(path);
                writer.Write(Path.GetFileName(path));
                if (buffer.Length + 4 + file.Length > ClipboardChannel.Limit) throw new InvalidDataException();
                writer.Write((int)file.Length);
                file.CopyTo(buffer);
            }
        }
        return buffer.ToArray();
    }

    public static ClipboardPackage Decode(byte[] data, CancellationToken token)
    {
        using var stream = new MemoryStream(data);
        using var reader = new BinaryReader(stream, Utf8);
        reader.ReadUInt16();
        int count = reader.ReadByte();
        if (count == 0)
        {
            string text = Utf8.GetString(data.AsSpan(3));
            if (text.Length == 0 || text.Contains('\0')) throw new InvalidDataException();
            return new(text, []);
        }
        if (count > MaxFiles) throw new InvalidDataException();
        var paths = new List<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folder = Directory.CreateTempSubdirectory("RemoteHelp-");
        try
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                string name = reader.ReadString();
                int length = reader.ReadInt32();
                if (name.Length is 0 or > 255 || name.TrimEnd(' ', '.') != name ||
                    name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !names.Add(name) ||
                    length < 0 || length > stream.Length - stream.Position)
                    throw new InvalidDataException();
                string path = Path.Combine(folder.FullName, name);
                if (System.Text.RegularExpressions.Regex.IsMatch(name,
                    @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                    throw new InvalidDataException();
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                paths.Add(path);
                file.Write(data.AsSpan((int)stream.Position, length));
                stream.Position += length;
            }
            if (stream.Position != stream.Length) throw new InvalidDataException();
            return new(null, paths.ToArray());
        }
        catch
        {
            foreach (string path in paths) File.Delete(path);
            folder.Delete();
            throw;
        }
    }

    public void Install()
    {
        if (Text != null) Clipboard.SetText(Text);
        else
        {
            var list = new System.Collections.Specialized.StringCollection();
            list.AddRange(Files);
            Clipboard.SetFileDropList(list);
        }
    }
}
