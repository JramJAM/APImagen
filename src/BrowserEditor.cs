using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace APImagen;

public partial class MainWindow
{
    // Compare editable state on the dispatcher at admission, including which
    // failures a bulk retry would consume. Elapsed time does not invalidate work.
    private string BrowserRevision(BrowserSession session) => session.Revision(new
    {
        prompt = Prompt.Text, model = Model.SelectedIndex, quality = Quality.SelectedIndex,
        complexity = Complexity.SelectedIndex, moderation = Moderation.SelectedIndex,
        theme = appearance.Library.Selected, themes = session.Id(appearance.Library.Themes),
        gallery = session.Id(gallery), sort = GallerySort.SelectedIndex, selected, batchMode, rotation,
        picks = picks.Select(p => new { id = session.Id(p), p.Locked, p.Carried }),
        source = source == null ? null : session.Id(source), current = current?.Number,
        retainedOnly, keyReady = profile.Key != null, queue.Parallelism, queue.AutoRetry,
        last = queue.Jobs.LastOrDefault()?.Number, count = queue.Jobs.Count,
        retry = queue.Jobs.Where(j => j.CanRetry).Select(j => j.Number),
        recovery = queue.Jobs.Where(j => j.NeedsSave).Select(j => j.Number)
    });

    private string[] ThemeIds() => ["system", "light", "dark", .. appearance.Library.Themes.Select(t => t.Id)];

    private object? BrowserPalette()
    {
        if (appearance.HighContrast || appearance.Library.Current is not { } theme) return null;
        static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        var surface = theme["surface"];
        var ink = Appearance.Readable(theme, "primaryText", surface);
        return new
        {
            surface = Hex(surface), ink = Hex(ink),
            background = Hex(Appearance.Contrast(theme["appBackground"], ink) >= 4.5 ? theme["appBackground"] : surface),
            accent = Hex(Appearance.Readable(theme, "selectedBorder", surface))
        };
    }

    // Project only display fields. Never serialize controls, settings, source
    // stamps, queue objects, credentials, tooltips or host file locations.
    private object BrowserView(BrowserSession session)
    {
        static string[] Labels(ComboBox box) =>
            box.Items.Cast<ComboBoxItem>().Select(item => (string)item.Content!).ToArray();
        return new
        {
            version = session.Version, revision = BrowserRevision(session),
            prompt = Prompt.Text ?? "", keyReady = profile.Key != null,
            options = new { model = Model.SelectedIndex, quality = Quality.SelectedIndex,
                complexity = Complexity.SelectedIndex, moderation = Moderation.SelectedIndex },
            choices = new { model = Labels(Model), quality = Labels(Quality),
                complexity = Labels(Complexity), moderation = Labels(Moderation) },
            mode = batchMode.ToString(), sort = GallerySort.SelectedIndex, rotation,
            canRotate = CanRotate, canSelectAll = CanSelectAll && SelectAllButton.IsEnabled,
            canReselect = ReselectButton.IsEnabled, canReplace = CanReplace,
            canApply = ApplyButton.IsEnabled, applyLabel = ApplyLabel.Text,
            requestCount = RequestCount.Text, selectionInfo = SelectionInfo.Text,
            notice = Notice.Text ?? "", problem = BatchProblem.IsVisible ? BatchProblem.Text : "",
            gallery = InGallery, images = gallery.Select((path, i) =>
            {
                var pick = LookupPick(i);
                var job = queue.Latest(path);
                return new
                {
                    id = session.Id(path), name = Path.GetFileName(path),
                    order = pick?.Order ?? (i == selected ? 1 : 0), locked = pick?.Locked == true,
                    status = job == null ? "" : $"#{job.Number} {job.Status}"
                };
            }).ToArray(),
            source = source == null ? null : new
            {
                id = session.Id(source), name = Path.GetFileName(source.Name), width = source.Width, height = source.Height
            },
            parallel = queue.Parallelism, autoRetry = queue.AutoRetry, canStop = StopButton.IsEnabled,
            canClear = ClearButton.IsEnabled, retryCount = queue.RetryCount, paused = PauseNotice.IsVisible,
            summary = Summary.Text, currentJob = current?.Number,
            jobs = queue.Jobs.Select(j => new
            {
                number = j.Number, title = j.Title, status = j.Status, time = j.Time,
                problem = j.Problem, retryLabel = j.RetryLabel, canRetry = j.CanRetry,
                needsSave = j.NeedsSave, saved = j.IsSaved, hasPreview = !j.PreviewUnavailable
            }).ToArray(),
            dark = appearance.IsDark, contrast = appearance.HighContrast,
            theme = Array.IndexOf(ThemeIds(), appearance.Library.Selected),
            themes = new[] { "System Default", "Light", "Dark" }.Concat(appearance.Library.Themes.Select(t => t.Name)).ToArray(),
            palette = BrowserPalette()
        };
    }

    private async Task BrowserActionAsync(BrowserSession session, string? action, JsonElement command, CancellationToken token)
    {
        if (confirming || selecting || OwnedWindows.Any(w => w.IsVisible) || (loading && action != "stop"))
            throw new BrowserConflict("Finish the current operation on the desktop first.");
        int ImageIndex() => Array.FindIndex(gallery, path => session.Id(path) == command.GetProperty("id").GetString());
        EditJob? Job() => queue.Jobs.FirstOrDefault(j => j.Number == command.GetProperty("number").GetInt32());
        static void Choose(ComboBox box, int index)
        {
            if ((uint)index >= (uint)box.ItemCount) throw new InvalidDataException();
            box.SelectedIndex = index;
        }

        command.TryGetProperty("value", out var value);
        switch (action)
        {
            case "prompt":
                string text = value.GetString() ?? throw new InvalidDataException();
                if (text.EnumerateRunes().Count() > 32000 || text.Contains('\0'))
                    throw new BrowserConflict("Use a prompt of up to 32,000 characters.");
                Prompt.Text = text;
                retainedOnly = false;
                UpdateControls();
                break;
            case "option":
                Choose(command.GetProperty("field").GetString() switch
                {
                    "model" => Model, "quality" => Quality, "complexity" => Complexity,
                    "moderation" => Moderation, _ => throw new InvalidDataException()
                }, value.GetInt32());
                break;
            case "parallel": Choose(Concurrency, value.GetInt32() - 1); break;
            case "autoRetry": AutoRetryButton.IsChecked = value.GetBoolean(); break;
            case "theme" when !appearance.HighContrast:
                appearance.Select(ThemeIds()[value.GetInt32()]);
                break;
            case "import":
                bool asGallery = command.GetProperty("gallery").GetBoolean();
                var images = session.TakeUploads(command);
                if (asGallery) ImportBrowserGallery(images);
                else if (images.Length == 1) await ImportSingleAsync(images[0], token);
                else throw new InvalidDataException();
                break;
            case "sort" when InGallery: Choose(GallerySort, value.GetInt32()); break;
            case "mode" when InGallery:
                var mode = value.GetString() switch
                {
                    "Single" => BatchMode.Single, "Combined" => BatchMode.Combined,
                    "Split" => BatchMode.Split, _ => throw new InvalidDataException()
                };
                if (mode != batchMode) SetBatchMode(mode);
                break;
            case "select" when InGallery && ImageIndex() is var index && index >= 0:
                await SelectImageAsync(index);
                break;
            case "lock" when InGallery && ImageIndex() is var pick && LookupPick(pick) != null:
                ToggleLock(pick);
                break;
            case "rotation" when CanRotate:
                if (value.GetBoolean() != rotation) RotationClick(null, new RoutedEventArgs());
                break;
            case "selectAll" when CanSelectAll && SelectAllButton.IsEnabled: await SelectAllAsync(); break;
            case "deselect" when batchMode != BatchMode.Single: ClearSelectionClick(null, new RoutedEventArgs()); break;
            case "reselect" when ReselectButton.IsEnabled: await ReselectAsync(); break;
            case "stop" when StopButton.IsEnabled: StopClick(null, new RoutedEventArgs()); break;
            case "clear" when ClearButton.IsEnabled: ClearClick(null, new RoutedEventArgs()); break;
            case "save" when Job() is { NeedsSave: true } unsaved: await RetrySaveAsync(unsaved); break;

            // The desktop enqueues synchronously (or begins batch preflight).
            // Do not hold a browser connection for the lifetime of a paid edit.
            case "apply" when profile.Key != null && ApplyButton.IsEnabled && (InGallery || current?.NeedsSave != true):
                if (batchMode != BatchMode.Single) _ = ApplyBatchAsync(session.Lifetime.Token);
                else if (queue.CanSubmit(sourceId)) _ = ApplyAsync();
                else throw new BrowserConflict("This image was just submitted. Check Results before editing again.");
                break;
            case "retry" when profile.Key != null && Job() is { CanRetry: true } failed:
                _ = RetryEditAsync(failed);
                break;
            case "retryFailed" when profile.Key != null && queue.RetryCount > 0:
                _ = RetryFailedAsync();
                break;
            default: throw new BrowserConflict("This action is unavailable. Check the selection and Results.");
        }
    }

    private async Task ImportSingleAsync(SourceStamp image, CancellationToken token)
    {
        // Complete decoding before disturbing the current source or selection.
        loading = true;
        UpdateControls();
        try
        {
            var prepared = await Task.Run(() => ImageFiles.Load(image, 1600), token);
            if (token.IsCancellationRequested) { prepared.Dispose(); token.ThrowIfCancellationRequested(); }
            CloseGallery();
            ClearSource();
            Warn();
            AcceptSource(prepared, image.Path);
        }
        finally { loading = false; UpdateControls(); }
    }

    private Func<EditorReply> BrowserImage(BrowserSession session, JsonElement command)
    {
        var id = command.GetProperty("id").GetString()!;
        var kind = command.GetProperty("kind").GetString();
        int edge = kind switch { "thumb" => 288, "preview" => 1600, "download" => 0, _ => throw new InvalidDataException() };
        static EditorReply Png(byte[] bytes) => new(bytes, "image/png");
        static Func<EditorReply> Preview(Func<Bitmap> load) => () =>
        {
            using var image = load();
            using var data = new MemoryStream();
            image.Save(data, PngBitmapEncoderOptions.Default);
            return Png(data.ToArray());
        };

        if (id.StartsWith("job-", StringComparison.Ordinal) && int.TryParse(id.AsSpan(4), out int number) &&
            queue.Jobs.FirstOrDefault(j => j.Number == number) is { } job)
        {
            if (job.NeedsSave && job.UnsavedPng is { } png)
                return edge == 0 ? () => Png(png) : Preview(() => ImageFiles.PreviewResult(png, edge));
            if (job.IsSaved && job.SavedResult is { } saved && edge == 0)
                return () => Png(ImageFiles.SavedPng(saved));
            if (edge != 0 && job.Preview is { } stamp) return Preview(() => ImageFiles.Thumbnail(stamp, edge));
            if (edge != 0 && job.TemporaryThumbnail is { } thumbnail)
            {
                var copy = ImageFiles.Thumbnail(thumbnail, edge);
                return Preview(() => copy);
            }
        }
        if (edge != 0 && source != null && id == session.Id(source))
        {
            var copy = ImageFiles.Thumbnail(source.Preview, edge);
            return Preview(() => copy);
        }
        int index = Array.FindIndex(gallery, path => session.Id(path) == id);
        if (edge != 0 && index >= 0) return Preview(GalleryThumbnail(index, edge));
        throw new BrowserConflict("The image is no longer available.");
    }
}
