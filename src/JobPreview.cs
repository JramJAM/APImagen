using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace APImagen;

// Only realized result cards load thumbnails. A recycled card never displays an old
// asynchronous result. Verify the bytes again in case the file was replaced on disk.
internal sealed class JobPreview : Image
{
    private static readonly SemaphoreSlim slots = new(2);
    private CancellationTokenSource? read;
    private Bitmap? owned;
    private EditJob? job;
    private bool attached;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attached = true;
        Bind();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attached = false;
        Bind();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Bind();
    }

    private void Bind()
    {
        var next = attached ? DataContext as EditJob : null;
        if (job == next) return;
        if (job != null) job.PreviewChanged -= Refresh;
        job = next;
        if (job != null) job.PreviewChanged += Refresh;
        Refresh();
    }

    private void Refresh()
    {
        read?.Cancel();
        read?.Dispose();
        read = null;
        Source = job?.TemporaryThumbnail;
        owned?.Dispose();
        owned = null;
        if (job?.Preview is not { } stamp) return;
        read = new CancellationTokenSource();
        _ = ReadAsync(stamp, read.Token);
    }

    private async Task ReadAsync(SourceStamp stamp, CancellationToken token)
    {
        try
        {
            await slots.WaitAsync(token);
            try
            {
                var image = await Task.Run(() => ImageFiles.Thumbnail(stamp, 208), token);
                if (token.IsCancellationRequested) image.Dispose();
                else Source = owned = image;
            }
            finally { slots.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (ImageFileException) { /* Missing or changed previews remain blank. */ }
    }
}
