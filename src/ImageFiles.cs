using System.IO;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace APImagen;

internal sealed record SourceImage(string Name, byte[] Bytes, string MimeType,
    Bitmap Preview, int Width, int Height) : IDisposable
{
    public void Dispose() => Preview.Dispose();
}

internal sealed class ImageFileException(string message) : Exception(message) { }

internal static class ImageFiles
{
    private const int MaxDataUrlChars = 20_971_520;

    public static SourceImage Load(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length > 50 * 1024 * 1024)
                throw new ImageFileException("Choose an image file of 50 MiB or less.");
            return Prepare(Path.GetFileName(path), input);
        }
        catch (Exception ex) when (ex is not ImageFileException)
        {
            throw new ImageFileException("Could not open the image. Check access or export a new PNG or JPEG copy.");
        }
    }

    public static SourceImage FromClipboard(Bitmap image)
    {
        try
        {
            CheckDimensions(image.PixelSize.Width, image.PixelSize.Height);
            using var input = new MemoryStream();
            image.Save(input, PngBitmapEncoderOptions.Default);
            input.Position = 0;
            return Prepare("Clipboard.png", input);
        }
        catch (Exception ex) when (ex is not ImageFileException)
        {
            throw new ImageFileException("Could not read the clipboard image. Try opening the file instead.");
        }
    }

    public static Bitmap PreviewResult(byte[] png)
    {
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            using var codec = SKCodec.Create(stream);
            if (codec?.EncodedFormat != SKEncodedImageFormat.Png) throw new InvalidDataException();
            using var decoded = Decode(codec);
            return Preview(decoded);
        }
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

    private static SKBitmap Decode(SKCodec codec)
    {
        var info = codec.Info;
        CheckDimensions(info.Width, info.Height);
        if (codec.FrameCount > 1)
            throw new ImageFileException("Choose a single still image.");

        // Decode pixels only. No EXIF, GPS tags or embedded thumbnails are passed to the encoder.
        var bitmap = new SKBitmap(info.Width, info.Height, SKColorType.Bgra8888,
            info.IsOpaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
        try
        {
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new ImageFileException("Cannot decode this image. Try a fresh PNG or JPEG copy.");
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static SourceImage Prepare(string name, Stream input)
    {
        using var codec = SKCodec.Create(input);
        if (codec?.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
            throw new ImageFileException("Choose a PNG, JPEG or WebP image.");

        bool jpeg = codec.EncodedFormat == SKEncodedImageFormat.Jpeg;
        using var decoded = Decode(codec);
        using var oriented = Orient(decoded, codec.EncodedOrigin);
        var pixels = oriented ?? decoded;
        using var data = pixels.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 96);
        string mime = jpeg ? "image/jpeg" : "image/png";
        int limit = (MaxDataUrlChars - $"data:{mime};base64,".Length) / 4 * 3;
        if (data.Size > limit)
            throw new ImageFileException("The prepared image exceeds the API upload limit (about 15 MiB). Try a smaller image or a JPEG copy.");
        return new SourceImage(name, data.ToArray(), mime, Preview(pixels), pixels.Width, pixels.Height);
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

    private static Bitmap Preview(SKBitmap pixels)
    {
        double scale = 1600d / Math.Max(pixels.Width, pixels.Height);
        using var reduced = scale < 1 ? pixels.Resize(
            new SKImageInfo(Math.Max(1, (int)Math.Round(pixels.Width * scale)),
                Math.Max(1, (int)Math.Round(pixels.Height * scale)), pixels.ColorType, pixels.AlphaType),
            new SKSamplingOptions(SKFilterMode.Linear)) : null;
        var view = reduced ?? pixels;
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
