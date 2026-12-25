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
        Check(EditOptions.Default == new EditOptions("gpt-image-2.6-flare", "auto", "medium", "auto"), "Defaults");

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
