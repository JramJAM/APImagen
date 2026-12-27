using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SkiaSharp;

namespace APImagen;

internal static partial class Program
{
    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int CreateTestPipe(string path, uint mode);

    private static async Task TestBrowserImages(string root)
    {
        static void Reject(Action attempt)
        {
            try { attempt(); }
            catch (ImageFileException ex)
            {
                Check(HasNoDestination(ex.Message) && ex.InnerException == null, "Private image error");
                return;
            }
            throw new Exception("Expected rejection of unsafe input.");
        }

        var sample = Directory.CreateDirectory(Path.Combine(root, "tiles")).FullName;
        var mock = CreateTiles(sample, 3);
        var data = mock.Results[0].ToArray();
        var date = DateTime.UnixEpoch;
        foreach (var invalid in new[] { "", "..", "../example.png", @"..\example.png", "drive:example.png",
            LeafMarker + "/example.png", ParentMarker + @"\example.png", "bad\0.png", "bad\n.png", "a\u202eb.png" })
            Reject(() => ImageFiles.FromBrowser(invalid, data, date));
        Reject(() => ImageFiles.FromBrowser("broken.png", [1, 2, 3], date));
        using (var bitmap = new SKBitmap(7, 10))
        {
            bitmap.Erase(SKColors.Green);
            foreach (var format in new[] { SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Webp })
            {
                using var encoded = bitmap.Encode(format, 95);
                using var prepared = ImageFiles.Load(ImageFiles.FromBrowser("sample", encoded.ToArray(), date));
                Check(prepared.Width == 7 && prepared.Height == 10 &&
                    prepared.MimeType == (format == SKEncodedImageFormat.Jpeg ? "image/jpeg" : "image/png"),
                    "Browser import shares desktop preparation");
            }
        }
        var first = ImageFiles.FromBrowser("sample.png", data, date.AddDays(2));
        var second = ImageFiles.FromBrowser("sample.png", mock.Results[1], date.AddDays(1));
        var third = ImageFiles.FromBrowser("z.png", mock.Results[2], date);
        Array.Clear(data);
        ImageFiles.Verify(first);
        Reject(() => ImageFiles.Capture(first.Path));
        Reject(() => ImageFiles.SavedPng(first));
        using (var prepared = ImageFiles.Load(first))
            Check(first.Path != second.Path && prepared.Name == "sample.png" &&
                prepared.Bytes.SequenceEqual(mock.Results[0]), "Immutable upload, unique identity per file");

        var local = new LocalProfile(Path.Combine(root, "profile"), "offline-gallery", Path.Combine(root, "output"));
        var editor = new MainWindow(local, new ImageClient(mock)) { ShowInTaskbar = false, ShowActivated = false };
        editor.Show();
        editor.Prompt.Text = RotationHandler.Instruction;
        editor.ImportBrowserGallery([first, second, third]);
        await Until(() => editor.ReadyTiles == 3);
        await editor.SelectImageAsync(0);
        Check(editor.SourceName.Text == "sample.png", "Sort by client basename");
        editor.GallerySort.SelectedIndex = 2;
        await editor.SelectImageAsync(0);
        Check(editor.SourceName.Text == "z.png", "Sort by client modification date");
        var draw = editor.GalleryThumbnail(0, 8);
        editor.SetBatchMode(BatchMode.Combined);
        await editor.SelectImageAsync(2);
        var photoLock = editor.Tiles.Children.OfType<Button>().Single(b => b.Classes.Contains("photoLock") && b.IsVisible);
        photoLock.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        editor.RotationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await editor.SelectAllAsync();
        Check(editor.PickCount == 3 && editor.ApplyButton.IsEnabled && mock.Requests.IsEmpty,
            "Selecting uploads and locking a reference sends no edit");
        mock.Release.SetResult();
        await editor.ApplyAsync();
        var jobs = editor.Queue.Jobs;
        Check(jobs.Count == 2 && jobs[0].IsSaved && jobs[1].CanRetry &&
            jobs[0].Identities.SequenceEqual([first.Path, third.Path]) &&
            jobs[1].Identities.SequenceEqual([first.Path, second.Path]), "Ordered browser Rotation groups");
        await editor.ReselectAsync();
        Check(editor.PickCount == 3 && editor.RotationButton.IsChecked == true && mock.Requests.Count == 2,
            "Reselect restores browser references without resubmitting");
        await editor.ImportAsync(sample);
        using (var thumbnail = await Task.Run(draw))
            Check(thumbnail.PixelSize.Width == 8, "A queued thumbnail captures the original image");
        await editor.RetryFailedAsync();
        Check(jobs.Count == 3 && jobs[2].IsSaved && mock.Requests.Last() is [0, 1],
            "Retry retains the original uploads after replacing the gallery");

        var result = jobs[2].Preview!;
        Check(ImageFiles.SavedPng(result).SequenceEqual(mock.Results[1]), "Download exact saved bytes");
        await Settle(editor); // Let the result card's own file read finish on Windows.
        File.WriteAllBytes(result.Path, mock.Results[2]);
        Reject(() => ImageFiles.SavedPng(result));
        if (OperatingSystem.IsLinux())
        {
            var preview = editor.GalleryThumbnail(0, 80);
            string source = Path.Combine(sample, "tile-00.png");
            File.Delete(source);
            File.CreateSymbolicLink(source, result.Path);
            Reject(() => preview());
            File.Delete(source);
            Check(CreateTestPipe(source, 384) == 0, "Synthetic FIFO");
            Reject(() => preview());
            File.Delete(source);
            string moved = Path.Combine(root, "moved");
            Directory.Move(sample, moved);
            Directory.CreateSymbolicLink(sample, moved);
            Reject(() => editor.GalleryThumbnail(1, 80)());
            await editor.ImportAsync(sample);
            using var linked = editor.GalleryThumbnail(0, 80)();
            Check(linked.PixelSize.Width == 16, "Explicit import through a trusted folder link");
        }
        editor.Close();
        Console.WriteLine("Passed browser image privacy, memory, sorting, Rotation, reselect, retry and download checks.");
    }
}
