using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace APImagen;

internal static class ImageFilesTests
{
    public static void Run()
    {
        var sandbox = Directory.CreateTempSubdirectory("APImagen-");
        try
        {
            string folder = Path.Combine(sandbox.FullName, "results");
            ImageFiles.CheckDirectory(folder);
            Check(!Directory.EnumerateFileSystemEntries(folder).Any(), "Write probe left a file");

            using var bitmap = new SKBitmap(3, 2);
            bitmap.Erase(SKColors.Transparent);
            bitmap.SetPixel(0, 0, SKColors.Red);
            bitmap.SetPixel(1, 1, new SKColor(255, 255, 0, 127));
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            string source = Path.Combine(sandbox.FullName, "sample.png");
            File.WriteAllBytes(source, png.ToArray());
            using var loaded = ImageFiles.Load(source);
            Check(loaded.Name == "sample.png" && loaded.Width == 3 && loaded.Height == 2, "PNG load");
            using var preview = ImageFiles.PreviewResult(loaded.Bytes);
            using var pasted = ImageFiles.FromClipboard(preview);
            Check(pasted.MimeType == "image/png" && preview.PixelSize.Width == 3, "Clipboard conversion");
            Check(pasted.Stamp == null, "Clipboard images have no disk identity");
            ImageFiles.Verify(pasted);
            using var pixels = SKBitmap.Decode(pasted.Bytes);
            Check(pixels.GetPixel(0, 0) == SKColors.Red && pixels.GetPixel(0, 1).Alpha == 0
                && pixels.GetPixel(1, 1).Alpha == 127, "Color and transparency");

            string photo = Path.Combine(sandbox.FullName, "photo.jpg");
            using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 96);
            // APP1 EXIF, little-endian TIFF, camera make at offset 38 and orientation 6 (90° clockwise).
            byte[] exif = [
                0xff, 0xe1, 0, 60, .. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 2, 0,
                15, 1, 2, 0, 14, 0, 0, 0, 38, 0, 0, 0,
                18, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0,
                0, 0, 0, 0, .. "FixtureCamera\0"u8
            ];
            File.WriteAllBytes(photo, new byte[] { 0xff, 0xd8 }.Concat(exif).Concat(jpeg.ToArray().Skip(2)).ToArray());
            Check(ContainsCamera(File.ReadAllBytes(photo)), "EXIF fixture");
            using var rotated = ImageFiles.Load(photo);
            Check(rotated.Width == 2 && rotated.Height == 3 && rotated.MimeType == "image/jpeg", "EXIF orientation");
            Check(!ContainsCamera(rotated.Bytes), "Camera metadata leaked");

            string artwork = Path.Combine(sandbox.FullName, "art.webp");
            using var wideArt = new SKBitmap(3200, 8);
            wideArt.Erase(SKColors.Blue);
            using var encoded = wideArt.Encode(SKEncodedImageFormat.Webp, 100);
            File.WriteAllBytes(artwork, encoded.ToArray());
            using var webp = ImageFiles.Load(artwork);
            Check(webp.Width == 3200 && webp.Preview.PixelSize.Width == 1600 && webp.MimeType == "image/png",
                "WebP resized the upload or failed to scale the preview");
            CheckGallery(sandbox.FullName, folder, source, photo, artwork, webp);
            CheckCapture(sandbox.FullName, photo, artwork);

            File.WriteAllBytes(source, pasted.Bytes);
            string first = ImageFiles.Save(folder, source, pasted.Bytes);
            if (!OperatingSystem.IsWindows())
                Check(File.GetUnixFileMode(first) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "Private output permissions");
            byte[] other = webp.Bytes;
            string second = ImageFiles.Save(folder, source, other);
            Check(first != second && Path.GetFileName(first).StartsWith("sample-edit-"), "Distinct names");
            Check(File.ReadAllBytes(first).SequenceEqual(pasted.Bytes) &&
                File.ReadAllBytes(second).SequenceEqual(other), "Independent saves");
            string safe = ImageFiles.Save(folder, "../bad:*?.png", pasted.Bytes);
            Check(Path.GetDirectoryName(safe) == folder && Directory.GetFiles(folder).Length == 3, "Safe filenames");
            Reject(() => ImageFiles.CheckDirectory(source));
            Reject(() => ImageFiles.Save(source, "blocked", pasted.Bytes));
            Check(File.ReadAllBytes(source).SequenceEqual(pasted.Bytes), "Source changed");
            Reject(() => ImageFiles.PreviewResult([1, 2, 3]));
            Reject(() => ImageFiles.Load(Path.Combine(folder, "private-name.png")));
            File.WriteAllBytes(source, new byte[25]);
            Reject(() => ImageFiles.Capture(source));
            Reject(() => ImageFiles.Load(source));
            Reject(() => ImageFiles.Thumbnail(source, 128));
            using var wide = new SKBitmap(16385, 1);
            wide.Erase(SKColors.Green);
            using var widePng = wide.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(source, widePng.ToArray());
            Reject(() => ImageFiles.Capture(source));
            Reject(() => ImageFiles.Load(source));
            Reject(() => ImageFiles.Thumbnail(source, 128));
        }
        finally { sandbox.Delete(recursive: true); }
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int MakePipe(string path, uint mode);

    private static void CheckCapture(string root, string photo, string artwork)
    {
        string path = Path.Combine(root, "private-name.jpg");
        File.Copy(photo, path);
        var originalTime = File.GetLastWriteTimeUtc(path);
        var stamp = ImageFiles.Capture(path);
        Check(stamp.Path == path && stamp.ToString() == "Source file (private)", "Private source identity");
        using var direct = ImageFiles.Load(path);
        using var queued = ImageFiles.Load(stamp);
        using var tile = ImageFiles.Thumbnail(stamp, 100);
        Check(ReferenceEquals(queued.Stamp, stamp) && direct.Stamp != null &&
            queued.Bytes.SequenceEqual(direct.Bytes) && tile.PixelSize == direct.Preview.PixelSize,
            "Captured files retain orientation and upload pixels");
        using var small = ImageFiles.Load(ImageFiles.Capture(artwork));
        Check(small.Width == 3200 && small.Preview.PixelSize.Width == 288, "Queued load only shrinks the preview");
        ImageFiles.Verify(direct);
        ImageFiles.Verify(stamp);

        void MustReject()
        {
            Reject(() => ImageFiles.Verify(direct));
            Reject(() => ImageFiles.Verify(stamp));
            Reject(() => ImageFiles.Load(stamp));
            Reject(() => ImageFiles.Thumbnail(stamp, 100));
        }

        // Changing just the camera field leaves a valid JPEG with identical pixels,
        // size and write time. Even this must invalidate the original file identity.
        var replacement = File.ReadAllBytes(path);
        replacement[replacement.AsSpan().IndexOf("FixtureCamera"u8)] = (byte)'X';
        File.WriteAllBytes(path, replacement);
        File.SetLastWriteTimeUtc(path, originalTime);
        using var changed = ImageFiles.Load(path);
        Check(changed.Bytes.SequenceEqual(direct.Bytes) && File.GetLastWriteTimeUtc(path) == originalTime,
            "Equivalent replacement fixture");
        MustReject();
        File.Delete(path);
        MustReject();
        Reject(() => ImageFiles.Capture(path));
        using (var oversized = File.Create(path)) oversized.SetLength(50 * 1024 * 1024 + 1);
        Reject(() => ImageFiles.Capture(path));
        MustReject();
    }

    private static void CheckGallery(string root, string empty, string source, string photo, string artwork, SourceImage webp)
    {
        Check(ImageFiles.ListImages(empty).Length == 0, "Empty gallery");
        string missing = Path.Combine(root, "private-name");
        Reject(() => ImageFiles.ListImages(missing));
        Reject(() => ImageFiles.Thumbnail(missing, 120));
        string alternate = Path.Combine(root, "Extra.JpEg");
        File.Copy(photo, alternate);
        File.Copy(source, Path.Combine(root, ".hidden.png"));
        File.Copy(source, Path.Combine(root, "skip.txt"));
        var nested = Directory.CreateDirectory(Path.Combine(root, "nested.jpg"));
        File.Copy(source, Path.Combine(nested.FullName, "inside.png"));
        if (OperatingSystem.IsLinux())
        {
            File.CreateSymbolicLink(Path.Combine(root, "linked.png"), source);
            Check(MakePipe(Path.Combine(root, "pipe.jpg"), 384) == 0, "Named pipe fixture");
            Reject(() => ImageFiles.Capture(Path.Combine(root, "linked.png")));
            Reject(() => ImageFiles.Capture(Path.Combine(root, "pipe.jpg")));
        }
        if (OperatingSystem.IsWindows())
        {
            string hidden = Path.Combine(root, "hidden.png");
            File.Copy(source, hidden);
            File.SetAttributes(hidden, FileAttributes.Hidden);
        }
        Check(ImageFiles.ListImages(root).SequenceEqual([artwork, alternate, photo, source]),
            "Gallery must list only direct, visible, regular images in stable order");
        using var oriented = ImageFiles.Thumbnail(alternate, 128);
        Check(oriented.PixelSize.Width == 2 && oriented.PixelSize.Height == 3, "Gallery camera orientation");
        using var small = ImageFiles.Thumbnail(artwork, 120);
        using var result = ImageFiles.PreviewResult(webp.Bytes, 120);
        using var card = ImageFiles.Thumbnail(webp.Preview, 120);
        Check(small.PixelSize.Width == 120 && small.PixelSize.Height == 1 &&
            small.PixelSize == result.PixelSize && card.PixelSize == small.PixelSize, "Bound thumbnail size");

        var original = ImageFiles.Thumbnail(source, 128);
        using var copy = ImageFiles.Thumbnail(original, 128);
        original.Dispose();
        using var independent = ImageFiles.FromClipboard(copy);
        using var pixels = SKBitmap.Decode(independent.Bytes);
        Check(!ReferenceEquals(original, copy) && pixels.Width == 3 && pixels.Height == 2 &&
            pixels.GetPixel(0, 0) == SKColors.Red && pixels.GetPixel(1, 1).Alpha == 127,
            "Small thumbnails must be independent, preserve alpha and never upscale");
    }

    private static bool ContainsCamera(byte[] bytes) => Encoding.Latin1.GetString(bytes).Contains("FixtureCamera");

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ImageFileException ex)
        {
            Check(!ex.Message.Contains("private-name") && ex.InnerException == null, "Unsafe error details");
            return;
        }
        throw new Exception("Expected a safe image file error");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
