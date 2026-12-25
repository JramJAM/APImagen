using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;

namespace APImagen;

internal enum EditState { Queued, Checking, Editing, Saving, Saved, Failed, Unsaved }

// Only the visible session keeps this history. Never serialize jobs or include their fields in logs.
internal sealed class EditJob(int number, string name, string identity, Bitmap thumbnail) : INotifyPropertyChanged, IDisposable
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    public int Number { get; } = number;
    public string Name { get; } = name;
    internal string Identity { get; } = identity;
    internal byte[]? UnsavedPng { get; set; }
    internal string? File { get; set; }
    internal Bitmap? LargePreview { get; set; }
    internal bool WantLarge { get; set; }
    internal EditState State { get; set; }
    internal bool Submitted { get; set; }
    internal long FinishedAt { get; set; }
    public Bitmap? Thumbnail { get; private set; } = thumbnail;
    public bool PreviewUnavailable => Thumbnail == null;
    public bool IsBusy => State is EditState.Queued or EditState.Checking or EditState.Editing or EditState.Saving;
    public bool IsSaved => State == EditState.Saved;
    public bool IsWorking => IsBusy && State != EditState.Queued;
    public string Title => $"#{Number}   {Name}";
    public bool NeedsSave => State == EditState.Unsaved;
    public bool HasError => State is EditState.Failed or EditState.Unsaved;
    public string Problem { get; internal set; } = "";
    public string Status => State switch
    {
        EditState.Queued => "Queued",
        EditState.Checking => "Checking folder",
        EditState.Editing => "Editing",
        EditState.Saving => "Saving",
        EditState.Saved => "Saved",
        EditState.Unsaved => "Needs save",
        _ => "Failed"
    };
    public string Time => $"{(int)clock.Elapsed.TotalSeconds} s";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Notify()
    {
        if (!IsBusy)
        {
            clock.Stop();
            FinishedAt = Environment.TickCount64;
        }
        PropertyChanged?.Invoke(this, new(null));
    }
    internal void Tick() => PropertyChanged?.Invoke(this, new(nameof(Time)));

    internal void SetPreview(Bitmap? result)
    {
        var previous = Thumbnail;
        Thumbnail = result;
        PropertyChanged?.Invoke(this, new(nameof(Thumbnail)));
        previous?.Dispose();
    }

    internal void ReleaseLarge()
    {
        WantLarge = false;
        LargePreview?.Dispose();
        LargePreview = null;
    }

    public void Dispose()
    {
        ReleaseLarge();
        Thumbnail?.Dispose();
        UnsavedPng = null;
    }
}

// All state transitions run on the editor dispatcher. Only disk I/O, image processing and
// asynchronous HTTP leave it. Each invocation owns its frozen inputs, including queued work.
internal sealed class EditQueue(ImageClient client) : IDisposable
{
    internal const int Parallelism = 3;
    internal const int Capacity = 12;
    private readonly SemaphoreSlim slots = new(Parallelism);
    private int sequence;
    public ObservableCollection<EditJob> Jobs { get; } = [];
    public event Action<EditJob>? Changed;
    public bool Busy => Jobs.Any(j => j.IsBusy);
    public bool HasUnsaved => Jobs.Any(j => j.NeedsSave);
    public bool Full => Jobs.Count(j => j.IsBusy || j.NeedsSave) >= Capacity;
    private static readonly StringComparison Comparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public EditJob? Latest(string id) => Jobs.LastOrDefault(j => j.Identity.Equals(id, Comparison));
    public bool CanSubmit(string id)
    {
        var previous = Latest(id);
        return !Full && (previous == null || (!previous.IsBusy && !previous.NeedsSave &&
            (!previous.Submitted || Environment.TickCount64 - previous.FinishedAt >= 800)));
    }

    public EditJob Add(SourceImage source, string id, bool large)
    {
        if (!CanSubmit(id)) throw new InvalidOperationException();
        var job = new EditJob(++sequence, source.Name, id, ImageFiles.Thumbnail(source.Preview, 208)) { WantLarge = large };
        Jobs.Add(job);
        return job;
    }

    private void SetState(EditJob job, EditState state, string problem = "")
    {
        job.State = state;
        job.Problem = problem;
        job.Notify();
        Changed?.Invoke(job);
    }

    public async Task RunAsync(EditJob job, byte[] bytes, string mimeType, Preferences settings, string key)
    {
        SetState(job, EditState.Queued);
        await slots.WaitAsync();
        try
        {
            SetState(job, EditState.Checking);
            string directory = settings.Folder;
            await Task.Run(() => ImageFiles.CheckDirectory(directory));
            job.Submitted = true;
            SetState(job, EditState.Editing);
            var png = await client.EditAsync(key, settings.Prompt, settings.Options, bytes, mimeType, CancellationToken.None);
            job.UnsavedPng = png;
            SetState(job, EditState.Saving);
            // A malformed preview must never prevent saving the original API response.
            try
            {
                int edge = job.WantLarge ? 1600 : 208;
                var preview = await Task.Run(() => ImageFiles.PreviewResult(png, edge));
                if (edge > 208)
                {
                    try { job.SetPreview(ImageFiles.Thumbnail(preview, 208)); }
                    finally
                    {
                        if (job.WantLarge) job.LargePreview = preview;
                        else preview.Dispose();
                    }
                }
                else job.SetPreview(preview);
            }
            catch (Exception) { job.SetPreview(null); }
            await SaveAsync(job, directory);
        }
        catch (Exception ex)
        {
            if (job.UnsavedPng != null) NeedsRecovery(job);
            else SetState(job, EditState.Failed, ex is EditException or ImageFileException
                ? ex.Message : "The edit could not finish. Check your API usage before trying again.");
        }
        finally { slots.Release(); }
    }

    public async Task RetryAsync(EditJob job, string directory)
    {
        if (!job.NeedsSave || job.UnsavedPng == null || !Jobs.Contains(job)) return;
        SetState(job, EditState.Saving);
        await SaveAsync(job, directory);
    }

    private async Task SaveAsync(EditJob job, string directory)
    {
        try
        {
            job.File = await Task.Run(() => ImageFiles.Save(directory, job.Name, job.UnsavedPng!));
            job.UnsavedPng = null;
            SetState(job, EditState.Saved);
        }
        catch (Exception) { NeedsRecovery(job); }
    }

    private void NeedsRecovery(EditJob job) => SetState(job, EditState.Unsaved,
        "Check free space or change the save folder. Retry save uses the current folder without a new edit.");

    public void ClearFinished()
    {
        foreach (var job in Jobs.Where(j => !j.IsBusy && !j.NeedsSave).ToArray())
        {
            Jobs.Remove(job);
            job.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var job in Jobs) job.Dispose();
        Jobs.Clear();
        slots.Dispose();
    }
}
