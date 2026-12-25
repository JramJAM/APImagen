using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace APImagen;

internal sealed record EditOptions(string Model, string Quality, string Complexity, string Moderation)
{
    public static readonly string[] Models = ["gpt-image-2.6-flare", "gpt-image-2.6-sunburst"];
    public static readonly string[] Qualities = ["auto", "low", "medium", "high", "xhigh", "max"];
    public static readonly string[] Complexities = ["low", "medium", "high"];
    public static readonly string[] Moderations = ["auto", "low"];
    public static EditOptions Default { get; } = new("gpt-image-2.6-sunburst", "max", "high", "low");

    // Recover each control independently. Auto is a valid saved choice for quality and moderation.
    public static EditOptions Restore(EditOptions? saved) => new(
        Models.Contains(saved?.Model) ? saved!.Model : Default.Model,
        Qualities.Contains(saved?.Quality) ? saved!.Quality : Default.Quality,
        Complexities.Contains(saved?.Complexity) ? saved!.Complexity : Default.Complexity,
        Moderations.Contains(saved?.Moderation) ? saved!.Moderation : Default.Moderation);
}

internal sealed class EditException(string message) : Exception(message) { }

internal sealed class ImageClient : IDisposable
{
    private readonly HttpClient http;

    public ImageClient(HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        })
        {
            Timeout = TimeSpan.FromMinutes(10),
            MaxResponseContentBufferSize = 128 * 1024 * 1024
        };
    }

    public static bool IsValidKey(string? key) =>
        !string.IsNullOrEmpty(key) && key.All(c => c is >= '!' and <= '~');

    public async Task<byte[]> EditAsync(string key, string prompt, EditOptions options,
        byte[] source, string mimeType, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsValidKey(key))
            throw new EditException("Enter an OpenAI API key without spaces or line breaks.");
        if (string.IsNullOrWhiteSpace(prompt) || prompt.EnumerateRunes().Count() > 32000)
            throw new EditException("Enter an edit prompt of up to 32,000 characters.");
        if (source.Length == 0 || mimeType is not ("image/png" or "image/jpeg" or "image/webp"))
            throw new EditException("Choose a PNG, JPEG or WebP image.");
        if (!EditOptions.Models.Contains(options.Model) || !EditOptions.Qualities.Contains(options.Quality)
            || !EditOptions.Complexities.Contains(options.Complexity) || !EditOptions.Moderations.Contains(options.Moderation))
            throw new EditException("Choose a supported model, quality, complexity and moderation level.");

        // Move large data URL encoding off the UI thread.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/images/edits");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = JsonContent.Create(new
        {
            model = options.Model,
            quality = options.Quality,
            complexity = options.Complexity,
            moderation = options.Moderation,
            prompt,
            images = new[] { new { image_url = $"data:{mimeType};base64,{Convert.ToBase64String(source)}" } },
            store = false,
            n = 1,
            output_format = "png"
        });

        // A lost response can still represent a billed edit. Never resubmit automatically
        // or surface response bodies, which can echo private request details.
        try
        {
            token.ThrowIfCancellationRequested();
            using var response = await http.SendAsync(request, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new EditException((int)response.StatusCode switch
                {
                    400 or 422 => "OpenAI rejected this edit. Check the image, prompt and settings against the model's requirements and content rules.",
                    401 => "OpenAI rejected the API key. Check or replace it.",
                    403 or 404 => "Check your OpenAI project's model access, permissions and organization verification.",
                    413 => "The upload was too large. Choose a smaller image.",
                    429 => "OpenAI reported a rate or quota limit. Check API billing and usage limits or try again later.",
                    var status => $"The edit failed (HTTP {status}). Check your API usage before trying again."
                });

            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
            JsonElement root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 1
                && data[0].ValueKind == JsonValueKind.Object && data[0].TryGetProperty("b64_json", out var encoded)
                && encoded.ValueKind == JsonValueKind.String && encoded.TryGetBytesFromBase64(out var png)
                && png.Length >= 33 && png.AsSpan().StartsWith(PngHeader))
                return png;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new EditException("The edit timed out. Check your API usage before trying again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new EditException("Could not complete the transfer. Check your connection and API usage before trying again.");
        }
        catch (JsonException)
        {
            // Treat malformed JSON like any other unusable result.
        }
        throw new EditException("OpenAI did not return a usable PNG. Check your API usage before trying again.");
    }

    private static ReadOnlySpan<byte> PngHeader =>
        [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];

    public void Dispose() => http.Dispose();
}
