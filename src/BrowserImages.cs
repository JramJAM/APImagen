using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace APImagen;

internal static partial class ImageFiles
{
    // A client supplies only a display name. Never resolve it relative to a host
    // directory, including when the host and client use different path separators.
    internal static SourceStamp FromBrowser(string name, ReadOnlySpan<byte> bytes, DateTime modifiedUtc)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name is "." or ".." ||
            name.Any(c => char.IsControl(c) || c is '/' or '\\' or ':' or >= '\u202a' and <= '\u202e'
                or >= '\u2066' and <= '\u2069'))
            throw new ImageFileException("Choose an image with a simple filename.");
        if (bytes.Length is 0 or > SourceLimit)
            throw new ImageFileException("Choose an image file of 50 MiB or less.");
        try
        {
            var stamp = new SourceStamp(name, bytes, modifiedUtc);
            using var input = stamp.OpenBrowser();
            // Reject truncated, animated and oversized inputs before replacing an
            // existing selection. Only retain the encoded source between decodes.
            return ReadCodec(input, codec => Decode(codec, int.MaxValue, _ => stamp));
        }
        catch (Exception ex) when (ex is not ImageFileException)
        {
            throw new ImageFileException("Could not read the image. Try a new PNG or JPEG copy.");
        }
    }

    // Resolve the folder only when it is chosen on the host. Redirected directories
    // are supported, but replacing a parent with a link after import must not
    // expose files from a different folder.
    private static string ResolveDirectory(string directory)
    {
        string path = Path.GetFullPath(directory);
        for (int pass = 0; pass < 40; pass++)
        {
            string root = Path.GetPathRoot(path)!;
            string current = root;
            bool redirected = false;
            foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                var info = new DirectoryInfo(current);
                if ((info.Attributes & FileAttributes.ReparsePoint) == 0 ||
                    info.ResolveLinkTarget(true) is not { } target) continue;
                path = Path.GetFullPath(target.FullName + path[current.Length..]);
                redirected = true;
                break;
            }
            if (!redirected) return path;
        }
        throw new InvalidDataException();
    }

    // A digest pins a previously selected file. For local gallery reads before
    // selection also pin the imported parent and check the opened object itself.
    private static FileStream OpenRegularFile(string path, bool pinParent)
    {
        if (OperatingSystem.IsLinux()) return OpenLinux(path, pinParent);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        const uint read = 0x80000000, shareRead = 1, openExisting = 3, openReparsePoint = 0x200000;
        var handle = CreateFileW(path, read, shareRead, 0, openExisting, openReparsePoint, 0);
        try
        {
            if (handle.IsInvalid || GetFileType(handle) != 1 ||
                File.GetAttributes(handle).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            if (!pinParent) return new FileStream(handle, FileAccess.Read);
            var buffer = new char[path.Length + 10];
            uint size = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (size == 0 || size >= buffer.Length)
                throw new InvalidDataException();
            var resolved = buffer.AsSpan(0, (int)size);
            // Win32 returns an extended path. A normal drive path gains four
            // characters and a network share gains six. Keep the full volume.
            var expected = path.AsSpan();
            if (size == path.Length + 4) resolved = resolved[4..];
            else if (size == path.Length + 6 && path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                resolved = resolved[8..];
                expected = expected[2..];
            }
            if (!resolved.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle handle);

    [DllImport("libc", EntryPoint = "openat")]
    private static extern int OpenAt(int directory, string name, int flags);

    private static FileStream OpenLinux(string path, bool pinParent)
    {
        const int currentDirectory = -100, noFollow = 0x20000, closeOnExec = 0x80000;
        const int directory = 0x10000, pathOnly = 0x200000, nonBlocking = 0x800;
        const int emptyPath = 0x1000, type = 1;
        // Anchor each component in its already-open parent. O_NONBLOCK prevents
        // a race with a FIFO from stranding a worker. Check the actual descriptor.
        string[] parts = pinParent ? path.Split('/') : [path];
        SafeFileHandle? handle = null;
        try
        {
            int parent = currentDirectory;
            for (int i = 0; i < parts.Length; i++)
            {
                int mode = i == parts.Length - 1 ? nonBlocking : directory | pathOnly;
                int fd = OpenAt(parent, i == 0 && pinParent ? "/" : parts[i], mode | noFollow | closeOnExec);
                if (fd < 0) throw new InvalidDataException();
                handle?.Dispose();
                handle = new SafeFileHandle(fd, ownsHandle: true);
                parent = fd;
            }
            if (StatAt(parent, "", emptyPath, type, out var status) != 0 || (status.Mode & 0xf000) != 0x8000)
                throw new InvalidDataException();
            return new FileStream(handle!, FileAccess.Read);
        }
        catch { handle?.Dispose(); throw; }
    }
}
