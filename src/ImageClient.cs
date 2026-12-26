using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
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

// Only prepared pixels and their format cross the request boundary.
internal sealed record ImageInput(byte[] Bytes, string MimeType)
{
    public override string ToString() => "[private image]";
}

internal sealed class ImageClient : IDisposable
{
    // APImagen limits the number of originals in a single edit.
    public const int MaxImages = 10;
    public const int MaxDataUrlChars = 20_971_520;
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

    public static void ValidateImages(IReadOnlyList<ImageInput> images)
    {
        if (images.Count is < 1 or > MaxImages)
            throw new EditException($"Choose between 1 and {MaxImages} images for one edit.");
        foreach (var image in images)
        {
            if (image?.Bytes is not { Length: > 0 } || image.MimeType is not ("image/png" or "image/jpeg" or "image/webp"))
                throw new EditException("Choose a PNG, JPEG or WebP image.");
            int limit = (MaxDataUrlChars - DataPrefix(image).Length) / 4 * 3;
            if (image.Bytes.Length > limit)
                throw new EditException("A prepared image exceeds the API upload limit (about 15 MiB). Try a smaller image or a JPEG copy.");
        }
    }

    private static string DataPrefix(ImageInput image) => $"data:{image.MimeType};base64,";

    public Task<byte[]> EditAsync(string key, string prompt, EditOptions options,
        byte[] source, string mimeType, CancellationToken token) =>
        EditAsync(key, prompt, options, [new ImageInput(source, mimeType)], token);

    public async Task<byte[]> EditAsync(string key, string prompt, EditOptions options,
        IReadOnlyList<ImageInput> images, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsValidKey(key))
            throw new EditException("Enter an OpenAI API key without spaces or line breaks.");
        if (string.IsNullOrWhiteSpace(prompt) || prompt.EnumerateRunes().Count() > 32000)
            throw new EditException("Enter an edit prompt of up to 32,000 characters.");
        var inputs = images.ToArray();
        ValidateImages(inputs);
        if (!EditOptions.Models.Contains(options.Model) || !EditOptions.Qualities.Contains(options.Quality)
            || !EditOptions.Complexities.Contains(options.Complexity) || !EditOptions.Moderations.Contains(options.Moderation))
            throw new EditException("Choose a supported model, quality, complexity and moderation level.");

        // Move large data URL encoding off the UI thread.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/images/edits");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = new EditContent(inputs, prompt, options);

        // One transport attempt only. The queue owns the optional second request.
        // Never surface response bodies, which can echo private request details.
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
                    413 => "The upload was too large. Choose fewer or smaller images.",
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
                && png.Length > 45 && png.AsSpan().StartsWith(PngHeader) && png.AsSpan().EndsWith(PngEnd))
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

    private static ReadOnlySpan<byte> PngEnd => [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];
    private static ReadOnlySpan<byte> PngHeader =>
        [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];

    // Keep encoding memory bounded even when every selected image is near the URL limit.
    private sealed class EditContent : HttpContent
    {
        private readonly ImageInput[] inputs;
        private readonly string prompt;
        private readonly EditOptions options;

        public EditContent(ImageInput[] inputs, string prompt, EditOptions options)
        {
            this.inputs = inputs;
            this.prompt = prompt;
            this.options = options;
            Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            // This is a standalone JSON body. Keep base64 '+' characters unescaped.
            await using var json = new Utf8JsonWriter(stream, new JsonWriterOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            json.WriteStartObject();
            json.WriteString("model", options.Model);
            json.WriteString("quality", options.Quality);
            json.WriteString("complexity", options.Complexity);
            json.WriteString("moderation", options.Moderation);
            json.WriteString("prompt", prompt);
            json.WriteBoolean("store", false);
            json.WriteNumber("n", 1);
            json.WriteString("output_format", "png");
            json.WriteStartArray("images");
            // Full chunks must be multiples of three so only the last chunk has padding.
            const int chunk = 3 * 8192;
            var buffer = new char[4 * 8192];
            foreach (var image in inputs)
            {
                json.WriteStartObject();
                json.WritePropertyName("image_url");
                json.WriteStringValueSegment(DataPrefix(image), isFinalSegment: false);
                for (int offset = 0; offset < image.Bytes.Length; offset += chunk)
                {
                    int size = Math.Min(chunk, image.Bytes.Length - offset);
                    if (!Convert.TryToBase64Chars(image.Bytes.AsSpan(offset, size), buffer, out int written))
                        throw new EditException("Could not encode an image for upload.");
                    json.WriteStringValueSegment(buffer.AsSpan(0, written), offset + size == image.Bytes.Length);
                    await json.FlushAsync(token).ConfigureAwait(false);
                }
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            await json.FlushAsync(token).ConfigureAwait(false);
        }
    }

    public void Dispose() => http.Dispose();
}
