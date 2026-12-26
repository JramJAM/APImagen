using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace APImagen;

internal static class ImageClientTests
{
    private const string Pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    private const string Key = "offline-test-only";
    private const string Prompt = "Change the sky to blue.\nKeep the café.";

    public static async Task RunAsync()
    {
        Check(ImageClient.IsValidKey(Key) && !ImageClient.IsValidKey(null)
            && !ImageClient.IsValidKey("") && !ImageClient.IsValidKey("two words")
            && !ImageClient.IsValidKey("line\nbreak") && !ImageClient.IsValidKey("é"), "Key validation");
        Check(EditOptions.Default == new EditOptions("gpt-image-2.6-sunburst", "max", "high", "low"), "Defaults");

        var handler = new OfflineHandler();
        using var client = new ImageClient(handler);
        byte[] source = Convert.FromBase64String(Pixel);
        var options = EditOptions.Default;
        Task<byte[]> Edit() => client.EditAsync(Key, Prompt, options, source, "image/png", CancellationToken.None);
        handler.Reply = () => JsonReply(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Pixel } } }));
        foreach (var model in EditOptions.Models)
        foreach (var quality in EditOptions.Qualities)
        foreach (var complexity in EditOptions.Complexities)
        foreach (var moderation in EditOptions.Moderations)
        {
            options = new(model, quality, complexity, moderation);
            var result = await Edit();
            Check(result.SequenceEqual(Convert.FromBase64String(Pixel)), "PNG decoding");
            using var json = JsonDocument.Parse(handler.Body);
            var body = json.RootElement;
            Check(body.EnumerateObject().Count() == 9 && !body.GetProperty("store").GetBoolean()
                && body.GetProperty("n").GetInt32() == 1 && body.GetProperty("output_format").GetString() == "png"
                && body.GetProperty("model").GetString() == model && body.GetProperty("quality").GetString() == quality
                && body.GetProperty("complexity").GetString() == complexity && body.GetProperty("moderation").GetString() == moderation
                && body.GetProperty("prompt").GetString() == Prompt, "Independent edit settings");
            var images = body.GetProperty("images");
            Check(images.GetArrayLength() == 1 && images[0].GetProperty("image_url").GetString()
                == "data:image/png;base64," + Convert.ToBase64String(source), "Only current source");
            source = [(byte)handler.Calls, 251, 255];
        }
        Check(handler.Calls == 72, "All documented choices");

        options = options with { Complexity = "unsupported" };
        await ExpectFailure(Edit);
        options = EditOptions.Default;
        await ExpectFailure(() => client.EditAsync(Key, new string('x', 32001), options, source, "image/png", default));
        try
        {
            await client.EditAsync(Key, Prompt, options, source, "image/png", new CancellationToken(true));
            throw new Exception("Expected cancellation");
        }
        catch (OperationCanceledException) { }
        Check(handler.Calls == 72, "Local validation and cancellation precede upload");

        foreach (int code in new[] { 302, 400, 401, 403, 404, 413, 422, 429, 500 })
        {
            handler.Reply = () => JsonReply(Key + Prompt, (HttpStatusCode)code);
            await ExpectFailure(Edit);
        }
        foreach (var body in new[] { "bad JSON", "null", "{}", """{"data":[]}""",
            """{"data":[{"b64_json":"!"}]}""", """{"data":[{"b64_json":"YWJj"}]}""" })
        {
            handler.Reply = () => JsonReply(body);
            await ExpectFailure(Edit);
        }
        handler.Reply = () => throw new HttpRequestException(Key);
        await ExpectFailure(Edit);
        handler.Reply = () => throw new TaskCanceledException(Key);
        await ExpectFailure(Edit);
        Check(handler.Calls == 72 + 9 + 6 + 2, "No retries");
        await VerifyCombinedAsync();
    }

    private static async Task VerifyCombinedAsync()
    {
        var handler = new OfflineHandler
        {
            Reply = () => JsonReply(JsonSerializer.Serialize(new { data = new[] { new { b64_json = Pixel } } }))
        };
        using var client = new ImageClient(handler);
        const string prompt = Prompt + "\nKeep \"+ / & < >\" and \\.";
        var options = EditOptions.Default;
        Task<byte[]> Submit(IReadOnlyList<ImageInput> images) =>
            client.EditAsync(Key, prompt, options, images, default);

        // Different lengths exercise chunk boundaries and both forms of base64 padding.
        ImageInput[] originals = [
            new(Convert.FromBase64String(Pixel), "image/png"),
            new(Enumerable.Repeat((byte)251, 49153).ToArray(), "image/jpeg"),
            new(Enumerable.Repeat((byte)255, 49154).ToArray(), "image/webp"),
            new(new byte[49152], "image/png")
        ];
        var selection = originals.ToList();
        var pending = Submit(selection);
        selection.Reverse();
        var result = await pending;
        Check(handler.Calls == 1 && result.SequenceEqual(originals[0].Bytes), "One combined edit and one result");
        using (var json = JsonDocument.Parse(handler.Body))
        {
            var body = json.RootElement;
            Check(body.EnumerateObject().Count() == 9 && !body.GetProperty("store").GetBoolean()
                && body.GetProperty("n").GetInt32() == 1 && body.GetProperty("output_format").GetString() == "png"
                && body.GetProperty("model").GetString() == options.Model && body.GetProperty("quality").GetString() == options.Quality
                && body.GetProperty("complexity").GetString() == options.Complexity && body.GetProperty("moderation").GetString() == options.Moderation
                && body.GetProperty("prompt").GetString() == prompt, "Combined edit settings and escaped prompt");
            var images = body.GetProperty("images");
            Check(images.GetArrayLength() == originals.Length, "No missing or extra images");
            for (int i = 0; i < originals.Length; i++)
            {
                var input = originals[i];
                Check(images[i].EnumerateObject().Count() == 1 && images[i].GetProperty("image_url").GetString()
                    == $"data:{input.MimeType};base64,{Convert.ToBase64String(input.Bytes)}", "Only ordered image data");
            }
        }

        var all = Enumerable.Range(0, 10).Select(i => new ImageInput([(byte)i], "image/png")).ToArray();
        await Submit(all);
        using (var json = JsonDocument.Parse(handler.Body))
            Check(json.RootElement.GetProperty("images").GetArrayLength() == 10, "All ten inputs fit in one request");

        var first = all[0];
        var invalid = new ImageInput([1], "unsupported");
        Check(!invalid.ToString().Contains(invalid.MimeType), "Image input details stay private");
        await ExpectFailure(() => Submit([]));
        await ExpectFailure(() => Submit([.. all, first]));
        await ExpectFailure(() => Submit([first, invalid]));
        await ExpectFailure(() => Submit([first, new([], "image/png")]));
        int limit = (20_971_520 - "data:image/png;base64,".Length) / 4 * 3;
        ImageClient.ValidateImages([first, new(new byte[limit], "image/png")]);
        await ExpectFailure(() => Submit([first, new(new byte[limit + 1], "image/png")]));
        Check(handler.Calls == 2, "Any invalid input blocks the whole edit before transfer");

        handler.Reply = () => JsonReply(Key + prompt, HttpStatusCode.RequestEntityTooLarge);
        await ExpectFailure(() => Submit(originals));
        Check(handler.Calls == 3, "A rejected combined edit never splits or retries");
    }

    private static HttpResponseMessage JsonReply(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body) };

    private static async Task ExpectFailure(Func<Task<byte[]>> edit)
    {
        try { await edit(); }
        catch (EditException ex)
        {
            Check(!ex.Message.Contains(Key) && !ex.Message.Contains(Prompt) && ex.InnerException is null, "Safe error");
            return;
        }
        throw new Exception("Expected edit failure");
    }

    private static void Check(bool condition, string test)
    {
        if (!condition) throw new Exception("Image client test failed — " + test);
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string Body { get; private set; } = "";
        public Func<HttpResponseMessage> Reply { get; set; } = () => throw new InvalidOperationException();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Check(request.Method == HttpMethod.Post && request.RequestUri?.AbsoluteUri == "https://api.openai.com/v1/images/edits"
                && request.Headers.Authorization?.ToString() == "Bearer " + Key
                && request.Content?.Headers.ContentType?.MediaType == "application/json", "Endpoint and headers");
            Body = await request.Content!.ReadAsStringAsync(token);
            Check(!Body.Contains(Key), "Key stays out of body");
            return Reply();
        }
    }
}
