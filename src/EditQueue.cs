using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Collections;
using Avalonia.Media.Imaging;

namespace APImagen;

internal enum EditState { Queued, Checking, Editing, Saving, Saved, Failed, Unsaved, Stopped }
internal enum BatchPlan { Split, Combined, Rotation }
internal readonly record struct BatchSource(SourceStamp Source, bool Locked, bool Carried);

// A retry can reproduce the failed edit with the current credential. Nothing in
// this record refers to the authenticated work group, a lock or a live control.
internal sealed class FailedRequest(Preferences settings, SourceStamp[] sources, ImageInput? clipboard)
{
    public Preferences Settings { get; } = settings;
    public SourceStamp[] Sources { get; } = sources;
    public ImageInput? Clipboard { get; } = clipboard;
}

// Session-only card. A file-backed preview holds an identity, not an image buffer.
internal sealed class EditJob(int number, string name, string[] identities, SourceStamp? preview) : INotifyPropertyChanged, IDisposable
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    public int Number { get; } = number;
    public string Name { get; } = name;
    internal string[] Identities { get; } = identities;
    internal FailedRequest? RetryData { get; set; }
    public int RetryOf { get; init; }
    public int RetriedAs { get; internal set; }
    public bool IsFailed => State == EditState.Failed;
    internal bool CoolingDown { get; set; }
    public bool CanRetry => IsFailed && RetryData != null && !CoolingDown;
    public string RetryLabel => RetriedAs > 0 ? $"Retried as #{RetriedAs}" : "API charges apply";
    public string Description { get; init; } = name;
    internal string Caption { get; init; } = name;
    internal SourceStamp? Preview { get; private set; } = preview;
    internal Bitmap? TemporaryThumbnail { get; private set; }
    internal byte[]? UnsavedPng { get; set; }
    internal string? File { get; set; }
    internal Bitmap? LargePreview { get; set; }
    internal bool WantLarge { get; set; }
    internal EditState State { get; set; }
    internal bool Submitted { get; set; }
    internal long FinishedAt { get; set; }
    public bool PreviewUnavailable => Preview == null && TemporaryThumbnail == null;
    public bool IsBusy => State is EditState.Queued or EditState.Checking or EditState.Editing or EditState.Saving;
    public bool IsSaved => State == EditState.Saved;
    public bool IsWorking => IsBusy && State != EditState.Queued;
    public string Title => RetryOf == 0 ? $"#{Number}   {Caption}" : $"#{Number}   Retry of #{RetryOf}  ·  {Caption}";
    public bool NeedsSave => State == EditState.Unsaved;
    public bool HasError => State is EditState.Failed or EditState.Unsaved;
    public string Problem { get; internal set; } = "";
    public string Status => State switch
    {
        EditState.Queued => "Queued",
        EditState.Checking => "Preparing",
        EditState.Editing => "Editing",
        EditState.Saving => "Saving",
        EditState.Saved => "Saved",
        EditState.Unsaved => "Needs save",
        EditState.Stopped => "Stopped",
        _ => "Failed"
    };
    public string Time => $"{(int)clock.Elapsed.TotalSeconds} s";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action? PreviewChanged;

    internal void Notify()
    {
        if (!IsBusy && clock.IsRunning)
        {
            clock.Stop();
            FinishedAt = Environment.TickCount64;
        }
        PropertyChanged?.Invoke(this, new(null));
    }
    internal void Tick() => PropertyChanged?.Invoke(this, new(nameof(Time)));

    internal void SetPreview(SourceStamp? source, Bitmap? thumbnail = null)
    {
        var previous = TemporaryThumbnail;
        Preview = source;
        TemporaryThumbnail = thumbnail;
        PreviewChanged?.Invoke();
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
        SetPreview(null);
        UnsavedPng = null;
        RetryData = null;
    }
}

// The dispatcher owns admission, cancellation and the transition to a paid request.
// Only three workers can cross that boundary. Pending files hold fingerprints, not pixels.
internal sealed class EditQueue(ImageClient client) : IDisposable
{
    internal const int Parallelism = 3;
    private static readonly StringComparer Comparison = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed class Group(int count, Preferences settings, string key)
    {
        private int remaining = count;
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Preferences Settings { get; } = settings;
        public string Key { get; } = key;
        public Task Done => completion.Task;
        public void Finish() { if (--remaining == 0) completion.SetResult(); }
    }

    private sealed class Work(EditJob job, Group group, SourceStamp[] sources, ImageInput? clipboard = null)
    {
        public EditJob Job { get; } = job;
        public Group Group { get; } = group;
        public volatile bool Stop;
        public FailedRequest ForRetry() => new(Group.Settings, sources, clipboard);

        public ImageInput[] Prepare()
        {
            ImageFiles.CheckDirectory(Group.Settings.Folder);
            if (clipboard != null) return [clipboard];
            var inputs = new ImageInput[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                if (Stop) return [];
                using var source = ImageFiles.Load(sources[i], 32);
                inputs[i] = new(source.Bytes, source.MimeType);
            }
            return inputs;
        }
    }

    private readonly Queue<Work> waiting = [];
    private readonly HashSet<Work> running = [];
    private readonly HashSet<EditJob> saving = [];
    private readonly HashSet<EditJob> recovery = [];
    private readonly SortedDictionary<int, EditJob> retryable = [];
    public int RetryCount => retryable.Count;
    private readonly Dictionary<string, EditJob> latest = new(Comparison);
    private readonly Dictionary<string, HashSet<EditJob>> pending = new(Comparison);
    private int sequence;
    public AvaloniaList<EditJob> Jobs { get; } = [];
    public event Action<EditJob>? Changed;
    public int Queued => waiting.Count;
    public int Active => running.Count;
    public int Saving => saving.Count;
    public int Saved { get; private set; }
    public int Stopped { get; private set; }
    public int Failed { get; private set; }
    public int Unsaved => recovery.Count;
    public bool Busy => Queued + Active + Saving != 0;
    public bool HasUnsaved => Unsaved != 0;
    public int Stoppable => Queued + running.Count(w => !w.Job.Submitted && !w.Stop);

    // Protect returned PNGs without writing a private cache. If the destination repeatedly
    // fails, accept new work but pause paid transfers until the user can recover a save.
    private bool SavePaused => Unsaved >= Parallelism || Unsaved + Saving >= 2 * Parallelism;
    public EditJob? Latest(string id) => latest.GetValueOrDefault(id);
    public EditJob? Pending(string id) => pending.TryGetValue(id, out var jobs) ? jobs.First() : null;
    public bool CanSubmit(string id)
    {
        var previous = Latest(id);
        return !pending.ContainsKey(id) && (previous == null || !previous.Submitted ||
            Environment.TickCount64 - previous.FinishedAt >= 800);
    }

    public void Tick()
    {
        foreach (var work in running) work.Job.Tick();
        foreach (var job in saving) job.Tick();
    }

    private void Track(EditJob job)
    {
        foreach (string id in job.Identities)
        {
            latest[id] = job;
            if (!pending.TryGetValue(id, out var set)) pending[id] = set = [];
            set.Add(job);
        }
    }

    private void Untrack(EditJob job)
    {
        foreach (string id in job.Identities)
            if (pending.TryGetValue(id, out var set) && set.Remove(job) && set.Count == 0)
                pending.Remove(id);
    }

    public (EditJob Job, Task Done) Submit(SourceImage image, string id, bool large, Preferences settings, string key)
    {
        if (!CanSubmit(id)) throw new InvalidOperationException();
        var group = new Group(1, settings, key);
        var job = new EditJob(++sequence, image.Name, [id], image.Stamp) { WantLarge = large };
        Work work;
        if (image.Stamp is { } stamp) work = new Work(job, group, [stamp]);
        else
        {
            // A pasted bitmap has no file to reload. Keep only its prepared encoding in memory.
            job.SetPreview(null, ImageFiles.Thumbnail(image.Preview, 208));
            work = new Work(job, group, [], new ImageInput(image.Bytes, image.MimeType));
        }
        Track(job);
        waiting.Enqueue(work);
        Jobs.Add(job);
        Pump();
        return (job, group.Done);
    }

    public Task SubmitBatch(BatchSource[] inputs, BatchPlan plan, Preferences settings, string key)
    {
        bool combined = plan == BatchPlan.Combined;
        bool rotation = plan == BatchPlan.Rotation;
        // Partition the frozen pick order once. A previously retained but now
        // unlocked image is a target and has the same busy guard as a Split edit.
        SourceStamp[] references = rotation ? inputs.Where(p => p.Locked).Select(p => p.Source).ToArray() : [];
        var targets = rotation ? inputs.Where(p => !p.Locked).ToArray() : inputs;
        if (inputs.Length == 0 || combined && inputs.Length > ImageClient.MaxImages ||
            rotation && (references.Length is 0 or >= ImageClient.MaxImages || targets.Length == 0) ||
            inputs.Select(p => p.Source.Path).Distinct(Comparison).Count() != inputs.Length)
            throw new EditException("Check the number and order of the selected images.");
        if (targets.Any(p => !(combined && (p.Locked || p.Carried)) && !CanSubmit(p.Source.Path)))
            throw new EditException("No edits sent. A selected image is busy or just finished. Check Results before submitting it again.");

        int count = combined ? 1 : targets.Length;
        var group = new Group(count, settings, key);
        var cards = new EditJob[count];
        for (int i = 0; i < count; i++)
        {
            SourceStamp[] sources = combined ? inputs.Select(p => p.Source).ToArray() : [.. references, targets[i].Source];
            string[] ids = sources.Select(s => s.Path).ToArray();
            string label = combined ? $"Combined - {ids.Length} image{(ids.Length == 1 ? "" : "s")}" : Path.GetFileName(ids[^1]);
            var job = new EditJob(++sequence, label, ids, sources[^1])
            {
                Caption = rotation ? $"Rotation  ·  {label}" : combined && ids.Length > 1
                    ? $"Combined  ·  {Path.GetFileNameWithoutExtension(ids[0])} + {Path.GetFileNameWithoutExtension(ids[^1])}" +
                        (ids.Length > 2 ? $" + {ids.Length - 2} more" : "")
                    : label,
                Description = combined || rotation
                    ? string.Join(Environment.NewLine, ids.Select((id, n) => $"{n + 1}. {Path.GetFileName(id)}"))
                    : label
            };
            Track(job);
            cards[i] = job;
            waiting.Enqueue(new Work(job, group, sources));
        }
        Jobs.AddRange(cards);
        Pump();
        return group.Done;
    }

    public Task RetryEditsAsync(EditJob? single, string key)
    {
        // Snapshot the eligible cards at the click, before any new work can finish.
        // Different groups can intentionally share a source. Identity is per attempt.
        EditJob[] attempts = single == null ? retryable.Values.ToArray()
            : retryable.GetValueOrDefault(single.Number) == single ? [single] : [];
        if (attempts.Length == 0) return Task.CompletedTask;
        var cards = new EditJob[attempts.Length];
        var tasks = new Task[attempts.Length];
        for (int i = 0; i < attempts.Length; i++)
        {
            var failed = attempts[i];
            var data = failed.RetryData!;
            var group = new Group(1, data.Settings, key);
            var job = new EditJob(++sequence, failed.Name, failed.Identities, data.Sources.LastOrDefault())
            {
                RetryOf = failed.Number, Description = failed.Description, Caption = failed.Caption
            };
            if (failed.TemporaryThumbnail is { } preview)
            {
                try { job.SetPreview(null, ImageFiles.Thumbnail(preview, 208)); }
                catch (ImageFileException) { }
            }
            // Consume once before raising notifications. The new card owns the retry
            // inputs. Success, stopping and local save recovery never qualify as failures.
            retryable.Remove(failed.Number);
            failed.RetryData = null;
            failed.RetriedAs = job.Number;
            failed.Notify();
            Track(job);
            waiting.Enqueue(new Work(job, group, data.Sources, data.Clipboard));
            cards[i] = job;
            tasks[i] = group.Done;
        }
        Jobs.AddRange(cards);
        Pump();
        return Task.WhenAll(tasks);
    }

    private async Task EnableRetryAsync(EditJob job)
    {
        // A quick second click on Retry failed must not submit a just-rejected retry.
        await Task.Delay(800);
        if (job.RetryData == null) return;
        job.CoolingDown = false;
        retryable.Add(job.Number, job);
        job.Notify();
        Changed?.Invoke(job);
    }

    private void Pump()
    {
        while (running.Count < Parallelism && waiting.Count > 0 && !SavePaused)
        {
            var next = waiting.Dequeue();
            running.Add(next);
            _ = RunAsync(next);
        }
    }

    public int StopPending()
    {
        int count = 0;
        EditJob? last = null;
        while (waiting.TryDequeue(out var work))
        {
            last = work.Job;
            SetState(last, EditState.Stopped, notify: false);
            work.Group.Finish();
            count++;
        }
        foreach (var work in running)
        {
            if (work.Job.Submitted || work.Stop) continue;
            work.Stop = true;
            last = work.Job;
            count++;
        }
        if (last != null) Changed?.Invoke(last);
        return count;
    }

    private void SetState(EditJob job, EditState state, string problem = "", bool notify = true)
    {
        job.State = state;
        job.Problem = problem;
        if (!job.IsBusy && !job.NeedsSave) Untrack(job);
        if (state == EditState.Saved) Saved++;
        if (state == EditState.Stopped) Stopped++;
        if (state == EditState.Failed)
        {
            Failed++;
            if (job.RetryOf == 0) retryable.Add(job.Number, job);
            else
            {
                job.CoolingDown = true;
                _ = EnableRetryAsync(job);
            }
        }
        if (state == EditState.Unsaved) recovery.Add(job);
        job.Notify();
        if (notify) Changed?.Invoke(job);
    }

    private async Task<byte[]> RequestAsync(Work work)
    {
        var images = await Task.Run(work.Prepare);
        if (work.Stop) throw new OperationCanceledException();
        work.Job.Submitted = true;
        SetState(work.Job, EditState.Editing);
        var settings = work.Group.Settings;
        return await client.EditAsync(work.Group.Key, settings.Prompt, settings.Options, images, CancellationToken.None);
    }

    private async Task RunAsync(Work work)
    {
        var job = work.Job;
        SetState(job, EditState.Checking);
        try
        {
            job.UnsavedPng = await RequestAsync(work);
            running.Remove(work);
            saving.Add(job);
            SetState(job, EditState.Saving);
            Pump();
            await SaveAsync(job, work.Group.Settings.Folder, preview: true);
        }
        catch (Exception ex)
        {
            running.Remove(work);
            if (work.Stop) SetState(job, EditState.Stopped);
            else if (job.UnsavedPng != null) NeedsRecovery(job);
            else
            {
                job.RetryData = work.ForRetry();
                SetState(job, EditState.Failed, ex is EditException or ImageFileException
                    ? ex.Message : "The edit could not finish. Check your API usage before trying again.");
            }
        }
        finally
        {
            work.Group.Finish();
            Pump();
        }
    }

    public async Task RetrySaveAsync(EditJob job, string directory)
    {
        if (!job.NeedsSave || job.UnsavedPng == null || !recovery.Remove(job)) return;
        saving.Add(job);
        SetState(job, EditState.Saving);
        await SaveAsync(job, directory, preview: false);
        Pump();
    }

    private async Task SaveAsync(EditJob job, string directory, bool preview)
    {
        var png = job.UnsavedPng!;
        if (preview)
        {
            // A malformed preview must never prevent saving the original API response.
            try
            {
                int edge = job.WantLarge ? 1600 : 208;
                var result = await Task.Run(() => ImageFiles.PreviewResult(png, edge));
                if (edge > 208)
                {
                    try { job.SetPreview(null, ImageFiles.Thumbnail(result, 208)); }
                    finally
                    {
                        if (job.WantLarge) job.LargePreview = result;
                        else result.Dispose();
                    }
                }
                else job.SetPreview(null, result);
            }
            catch (InvalidResultException)
            {
                saving.Remove(job);
                job.UnsavedPng = null;
                throw;
            }
            catch (Exception) { job.SetPreview(null); }
        }
        try
        {
            var stamp = await Task.Run(() =>
            {
                byte[] digest = SHA256.HashData(png);
                return new SourceStamp(ImageFiles.Save(directory, job.Name, png), digest);
            });
            job.File = stamp.Path;
            job.UnsavedPng = null;
            if (!job.PreviewUnavailable) job.SetPreview(stamp);
            saving.Remove(job);
            SetState(job, EditState.Saved);
        }
        catch (Exception) { NeedsRecovery(job); }
    }

    private void NeedsRecovery(EditJob job)
    {
        saving.Remove(job);
        SetState(job, EditState.Unsaved,
            "Check free space or change the save folder. Retry save uses the current folder without a new edit.");
    }

    public void ClearFinished()
    {
        var keep = Jobs.Where(j => j.IsBusy || j.NeedsSave).ToArray();
        foreach (var job in Jobs)
            if (!job.IsBusy && !job.NeedsSave) job.Dispose();
        Jobs.Clear();
        latest.Clear();
        foreach (var job in keep)
            foreach (var id in job.Identities) latest[id] = job;
        Jobs.AddRange(keep);
        retryable.Clear();
        Saved = Stopped = Failed = 0;
    }

    public void Dispose()
    {
        foreach (var job in Jobs) job.Dispose();
        Jobs.Clear();
        latest.Clear();
        pending.Clear();
        recovery.Clear();
        retryable.Clear();
    }
}
