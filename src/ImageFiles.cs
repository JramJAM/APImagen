using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace APImagen;

// Session-only source identity. An upload owns its bytes for as long as the gallery
// or a queued edit needs them. The opaque ID cannot be opened as a filesystem path.
internal sealed class SourceStamp(string path, byte[] digest)
{
    private readonly byte[]? browser;
    internal int BrowserBytes => browser?.Length ?? 0;
    internal DateTime ModifiedUtc { get; }
    internal SourceStamp(string name, ReadOnlySpan<byte> bytes, DateTime modifiedUtc)
        : this($"\0upload-{Guid.NewGuid():N}/{name}", SHA256.HashData(bytes))
    {
        browser = bytes.ToArray();
        ModifiedUtc = modifiedUtc;
    }

    internal MemoryStream OpenBrowser()
    {
        if (browser == null || !Matches(SHA256.HashData(browser)))
            throw new ImageFileException("The uploaded image is unavailable. Select it again to continue.");
        return new MemoryStream(browser, writable: false);
    }

    internal string Path { get; } = path;
    internal bool Matches(ReadOnlySpan<byte> hash) => hash.SequenceEqual(digest);
    public override string ToString() => "Source file (private)";
}

internal sealed record SourceImage(string Name, byte[] Bytes, string MimeType,
    Bitmap Preview, int Width, int Height) : IDisposable
{
    internal SourceStamp? Stamp { get; init; }
    public void Dispose() => Preview.Dispose();
    public override string ToString() => "Source image (private)";
}

internal class ImageFileException(string message) : Exception(message) { }
internal sealed class InvalidResultException() : ImageFileException(
    "OpenAI did not return a usable PNG. Check your API usage before trying again.") { }

internal static partial class ImageFiles
{
    private static readonly Lock LargeDecode = new();
    private const int SourceLimit = 50 * 1024 * 1024;
    // The API client caps the full base64-encoded JSON response at 128 MiB.
    private const int ResultLimit = 96 * 1024 * 1024;

    public static string[] ListImages(string directory, Dictionary<string, DateTime>? modified = null)
    {
        try
        {
            var options = new EnumerationOptions
            {
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            };
            return new DirectoryInfo(ResolveDirectory(directory)).EnumerateFiles("*", options)
                .Where(file => !file.Name.StartsWith('.') &&
                    file.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp")
                .Where(file => IsRegularFile(file.FullName))
                .Select(file =>
                {
                    modified?.Add(file.FullName, file.LastWriteTimeUtc);
                    return file.FullName;
                })
                .Order(StringComparer.OrdinalIgnoreCase).ThenBy(path => path, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception)
        {
            throw new ImageFileException("Could not read the folder. Check access or choose another folder.");
        }
    }

    // Linux directory enumeration includes special files. Opening a named pipe can block indefinitely.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx { [FieldOffset(28)] public ushort Mode; }

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int StatAt(int directory, string path, int flags, uint mask, out Statx status);

    internal static bool IsRegularFile(string path)
    {
        const int currentDirectory = -100, noFollow = 0x100, type = 1;
        return !OperatingSystem.IsLinux() ||
            (StatAt(currentDirectory, path, noFollow, type, out var status) == 0 && (status.Mode & 0xf000) == 0x8000);
    }

    private const string Changed = "The source image changed or is unavailable. Select it again to continue.";

    // For local files the queue only retains a path and digest. Read exactly the initial
    // length even if another process appends, and check the header without decoding pixels.
    public static SourceStamp Capture(string path) => ReadFile(path, (fullPath, input, length) =>
    {
        var stamp = new SourceStamp(fullPath, Fingerprint(input, length));
        input.Position = 0;
        return ReadCodec(input, codec =>
        {
            CheckDimensions(codec.Info.Width, codec.Info.Height);
            return stamp;
        });
    });

    private static byte[] Fingerprint(FileStream input, int length)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[32 * 1024];
        while (length > 0)
        {
            var block = buffer[..Math.Min(length, buffer.Length)];
            input.ReadExactly(block);
            hash.AppendData(block);
            length -= block.Length;
        }
        if (input.ReadByte() != -1) throw new ImageFileException(Changed);
        return hash.GetHashAndReset();
    }

    public static void Verify(SourceImage source)
    {
        // Clipboard input has no backing file.
        if (source.Stamp is { } stamp) Verify(stamp);
    }

    public static void Verify(SourceStamp stamp)
    {
        if (stamp.BrowserBytes > 0)
        {
            stamp.OpenBrowser().Dispose();
            return;
        }
        if (!ReadFile(stamp.Path, (_, input, length) => stamp.Matches(Fingerprint(input, length)), queued: true))
            throw new ImageFileException(Changed);
    }

    public static SourceImage Load(string path, int previewEdge = 1600, bool gallery = false) =>
        Load(path, null, previewEdge, gallery);

    public static SourceImage Load(SourceStamp stamp, int previewEdge = 288) => Load(stamp.Path, stamp, previewEdge, false);

    private static SourceImage Load(string path, SourceStamp? stamp, int previewEdge, bool gallery) =>
        ReadSnapshot(path, stamp, (identity, codec) =>
            Prepare(Path.GetFileName(identity.Path), codec, previewEdge) with { Stamp = identity }, gallery: gallery);

    private static T ReadSnapshot<T>(string path, SourceStamp? stamp, Func<SourceStamp, SKCodec, T> read,
        int limit = SourceLimit, bool gallery = false)
    {
        if (stamp is { BrowserBytes: > 0 })
        {
            using var upload = stamp.OpenBrowser();
            return ReadCodec(upload, codec => read(stamp, codec));
        }
        return ReadFile(path, (fullPath, input, length) =>
        {
            // Hash and decode the same immutable snapshot, never a second open of the path.
            byte[] bytes = new byte[length];
            input.ReadExactly(bytes);
            var digest = SHA256.HashData(bytes);
            if (input.ReadByte() != -1 || (stamp != null && !stamp.Matches(digest)))
                throw new ImageFileException(Changed);
            using var snapshot = new MemoryStream(bytes, writable: false);
            return ReadCodec(snapshot, codec => read(stamp ?? new SourceStamp(fullPath, digest), codec));
        }, queued: stamp != null, limit: limit, pinParent: gallery);
    }

    // A download must use exactly the bytes of the saved result. The file can be
    // replaced after a job finishes, so never verify one open and return another.
    internal static byte[] SavedPng(SourceStamp stamp) =>
        ReadFile(stamp.Path, (_, input, length) =>
        {
            byte[] bytes = new byte[length];
            input.ReadExactly(bytes);
            ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
            if (input.ReadByte() != -1 || !bytes.AsSpan().StartsWith(signature) ||
                !stamp.Matches(SHA256.HashData(bytes))) throw new ImageFileException(Changed);
            return bytes;
        }, queued: true, limit: ResultLimit);

    public static Bitmap Thumbnail(SourceStamp stamp, int edge) =>
        ReadSnapshot(stamp.Path, stamp, (_, codec) => DecodeThumbnail(codec, edge), ResultLimit);

    public static Bitmap Thumbnail(string path, int edge) =>
        ReadFile(path, (_, input, _) => ReadCodec(input, codec => DecodeThumbnail(codec, edge)));

    private static Bitmap DecodeThumbnail(SKCodec codec, int edge) =>
        Decode(codec, edge, pixels => Preview(pixels, edge, codec.EncodedOrigin));

    public static Bitmap Thumbnail(Bitmap preview, int edge)
    {
        try
        {
            var size = preview.PixelSize;
            return preview.CreateScaledBitmap(Fit(size.Width, size.Height, edge), BitmapInterpolationMode.MediumQuality);
        }
        catch (Exception) { throw new ImageFileException("Could not make a thumbnail."); }
    }

    private static T ReadFile<T>(string path, Func<string, FileStream, int, T> read, bool queued = false,
        int limit = SourceLimit, bool pinParent = true)
    {
        try
        {
            string fullPath = Path.GetFullPath(path);
            if (!IsRegularFile(fullPath) || (File.GetAttributes(fullPath) &
                (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new InvalidDataException();
            using var input = OpenRegularFile(fullPath, pinParent && !queued);
            long length = input.Length;
            if (length > limit)
                throw new ImageFileException(queued ? Changed : "Choose an image file of 50 MiB or less.");
            return read(fullPath, input, (int)length);
        }
        catch (Exception ex) when (ex is not ImageFileException)
        {
            throw new ImageFileException(queued ? Changed : "Could not open the image. Check access or export a new PNG or JPEG copy.");
        }
    }

    private static T ReadCodec<T>(Stream input, Func<SKCodec, T> read)
    {
        using var codec = SKCodec.Create(input);
        if (codec?.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            throw new ImageFileException("Choose a PNG, JPEG or WebP image.");
        return read(codec);
    }

    public static SourceImage FromClipboard(Bitmap image)
    {
        try
        {
            CheckDimensions(image.PixelSize.Width, image.PixelSize.Height);
            using var input = new MemoryStream();
            image.Save(input, PngBitmapEncoderOptions.Default);
            input.Position = 0;
            using var codec = SKCodec.Create(input);
            return Prepare("Clipboard.png", codec);
        }
        catch (Exception ex) when (ex is not ImageFileException)
        {
            throw new ImageFileException("Could not read the clipboard image. Try opening the file instead.");
        }
    }

    public static Bitmap PreviewResult(byte[] png, int edge = 1600)
    {
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            using var codec = SKCodec.Create(stream);
            if (codec?.EncodedFormat != SKEncodedImageFormat.Png) throw new InvalidResultException();
            return Decode(codec, edge, pixels => Preview(pixels, edge), result: true);
        }
        catch (InvalidResultException) { throw; }
        catch (Exception)
        {
            throw new ImageFileException("Could not preview the returned PNG. Check the saved file before editing again.");
        }
    }

    private static void CheckDimensions(int width, int height)
    {
        if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height > 50_000_000)
            throw new ImageFileException("Choose an image up to 50 megapixels and 16,384 pixels per side.");
    }

    private static T Decode<T>(SKCodec codec, int edge, Func<SKBitmap, T> consume, bool result = false)
    {
        var info = codec.Info;
        CheckDimensions(info.Width, info.Height);
        if (codec.FrameCount > 1)
            throw new ImageFileException("Choose a single still image.");

        // Ask JPEG and WebP decoders to shrink before allocating a full-size pixel buffer.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(edge);
        int longest = Math.Max(info.Width, info.Height);
        var size = edge < longest ? codec.GetScaledDimensions((float)edge / longest) : info.Size;
        T ReadPixels()
        {
            using var bitmap = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888,
                info.IsOpaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
            var decoded = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
            if (decoded != SKCodecResult.Success)
            {
                if (result && decoded is SKCodecResult.IncompleteInput or SKCodecResult.ErrorInInput or SKCodecResult.InvalidInput)
                    throw new InvalidResultException();
                throw new ImageFileException("Cannot decode this image. Try a fresh PNG or JPEG copy.");
            }
            return consume(bitmap);
        }
        // Some codecs require a full decode even for a thumbnail. Bound peak memory
        // across gallery workers, source preparation and simultaneous result previews.
        if ((long)size.Width * size.Height <= 8_000_000) return ReadPixels();
        lock (LargeDecode) return ReadPixels();
    }

    private static SourceImage Prepare(string name, SKCodec codec, int previewEdge = 1600) =>
        Decode(codec, int.MaxValue, decoded => Encode(name, codec, decoded, previewEdge));

    private static SourceImage Encode(string name, SKCodec codec, SKBitmap decoded, int previewEdge)
    {
        // Encode pixels only. No EXIF, GPS tags or embedded thumbnails are passed to the encoder.
        bool jpeg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        using var oriented = Orient(decoded, codec.EncodedOrigin);
        var pixels = oriented ?? decoded;
        using var data = pixels.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 96);
        string mime = jpeg ? "image/jpeg" : "image/png";
        int limit = (ImageClient.MaxDataUrlChars - $"data:{mime};base64,".Length) / 4 * 3;
        if (data.Size > limit)
            throw new ImageFileException("The prepared image exceeds the API upload limit (about 15 MiB). Try a smaller image or a JPEG copy.");
        return new SourceImage(name, data.ToArray(), mime, Preview(pixels, previewEdge), pixels.Width, pixels.Height);
    }

    private static SKBitmap? Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return null;
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var target = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height,
            source.ColorType, source.AlphaType);
        using var canvas = new SKCanvas(target);
        canvas.Translate(target.Width / 2f, target.Height / 2f);
        canvas.RotateDegrees(origin switch
        {
            SKEncodedOrigin.BottomRight or SKEncodedOrigin.BottomLeft => 180,
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.LeftBottom => -90,
            SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom => 90,
            _ => 0
        });
        if (origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomLeft
            or SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom)
            canvas.Scale(-1, 1);
        canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f);
        return target;
    }

    private static PixelSize Fit(int width, int height, int edge)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(edge);
        double scale = Math.Min(1, (double)edge / Math.Max(width, height));
        return new PixelSize(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    private static Bitmap Preview(SKBitmap pixels, int edge = 1600, SKEncodedOrigin origin = SKEncodedOrigin.TopLeft)
    {
        var size = Fit(pixels.Width, pixels.Height, edge);
        using var reduced = size.Width == pixels.Width && size.Height == pixels.Height ? null :
            pixels.Resize(new SKImageInfo(size.Width, size.Height, pixels.ColorType, pixels.AlphaType),
                new SKSamplingOptions(SKFilterMode.Linear)) ?? throw new InvalidDataException();
        using var oriented = Orient(reduced ?? pixels, origin);
        var view = oriented ?? reduced ?? pixels;
        // Avalonia copies the pixels into a separate, immutable platform bitmap.
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, view.GetPixels(),
            new PixelSize(view.Width, view.Height), new Vector(96, 96), view.RowBytes);
    }

    private const string FolderError = "Cannot write to this folder. Check permissions and free space or choose another folder.";

    public static void CheckDirectory(string directory)
    {
        try
        {
            string folder = Directory.CreateDirectory(directory).FullName;
            using var probe = new FileStream(Path.Combine(folder, $".{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            probe.WriteByte(0);
            probe.Flush(true);
        }
        catch (Exception) { throw new ImageFileException(FolderError); }
    }

    public static string Save(string directory, string sourceName, byte[] png)
    {
        string? temporary = null;
        try
        {
            string folder = Directory.CreateDirectory(directory).FullName;
            // Leave room for the suffix even with three-byte UTF-8 characters on Linux.
            var stem = new string(Path.GetFileNameWithoutExtension(sourceName).Take(64)
                .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_').ToArray()).Trim();
            if (stem.Length == 0) stem = "Image";
            string id = Guid.NewGuid().ToString("N");
            string target = Path.Combine(folder, $"{stem}-edit-{DateTime.Now:yyyyMMdd-HHmmss}-{id[..10]}.png");
            string path = Path.Combine(folder, $".{id}.tmp");
            var creation = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) creation.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(path, creation))
            {
                temporary = path;
                file.Write(png);
                file.Flush(true);
            }
            File.Move(path, target, overwrite: false);
            temporary = null;
            return target;
        }
        catch (Exception) { throw new ImageFileException(FolderError); }
        finally
        {
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (Exception) { /* The original save failure is still actionable. */ }
            }
        }
    }
}
