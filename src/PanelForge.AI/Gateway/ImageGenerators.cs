using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using PanelForge.AI.Contracts;
using SkiaSharp;

namespace PanelForge.AI.Gateway;

/// <summary>Cấu hình sinh ảnh (section "ImageGen"). Key đi theo từng request từ Backend, không nằm ở đây.</summary>
public sealed class ImageGenOptions
{
    public const string SectionName = "ImageGen";

    public bool UseFakeGenerator { get; set; }
    public string GeminiBaseUrl { get; set; } = "https://generativelanguage.googleapis.com/v1beta/models/";
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com/v1/";
    public int TimeoutSeconds { get; set; } = 90;
}

/// <summary>Một nhà cung cấp sinh ảnh. Thêm provider mới = thêm một class + một dòng trong <see cref="ImageGeneratorFactory"/>.</summary>
public interface IImageGenerator
{
    Task<ImageGenResponse> GenerateAsync(ImageGenRequest req, CancellationToken ct);
}

public sealed class ImageGeneratorFactory(IHttpClientFactory http, IOptions<ImageGenOptions> options, IHostEnvironment environment)
{
    public const string HttpClientName = "image-gen";

    private readonly bool useFake = options.Value.UseFakeGenerator && environment.IsDevelopment();

    public bool AcceptsInput(ImageGenRequest req) =>
        req.References is { Count: <= ImageGenRequest.MaxReferences } && (useFake || !string.IsNullOrWhiteSpace(req.ApiKey));

    public IImageGenerator? Create(string provider) => provider switch
    {
        _ when useFake && ImageProviders.IsKnown(provider) => new FakeImageGenerator(),
        ImageProviders.Gemini => new GeminiImageGenerator(http.CreateClient(HttpClientName), options.Value),
        ImageProviders.OpenAi => new OpenAiImageGenerator(http.CreateClient(HttpClientName), options.Value),
        _ => null
    };
}

internal static class ImageGen
{
    public static ImageGenResponse Fail(DateTime started, string code, string message, bool safety = false) =>
        new(false, null, null, safety, null, null, started, DateTime.UtcNow, code, message);

    public static ImageGenResponse Ok(DateTime started, byte[] bytes, string mime, long? promptTokens = null, long? outTokens = null)
    {
        using var stream = new SKMemoryStream(bytes);
        using var codec = SKCodec.Create(stream);
        return new(true, Convert.ToBase64String(bytes), mime, false, promptTokens, outTokens, started, DateTime.UtcNow,
            null, null, codec?.Info.Width, codec?.Info.Height);
    }

    public static ImageGenResponse AspectRejected(DateTime started) =>
        Fail(started, "PROVIDER_ERROR", "Model không nhận tỉ lệ khung yêu cầu.");

    /// <summary>Không retry: mỗi ảnh tốn quota. 429/5xx báo người dùng thử lại sau.</summary>
    /// <summary>401/403 tách riêng để Backend chuyển sang API dự phòng và báo Admin (plan 24).</summary>
    public static string HttpCode(HttpStatusCode status) =>
        (int)status is 401 or 403 ? "PROVIDER_AUTH_FAILED" : "PROVIDER_ERROR";

    public static string HttpError(HttpStatusCode status) => (int)status switch
    {
        401 or 403 => "Key không hợp lệ hoặc không có quyền dùng model ảnh này.",
        404 => "Model ảnh không tồn tại (kiểm tra tên model trong cấu hình).",
        429 => "Nhà cung cấp ảnh đang giới hạn lượt gọi (hết quota free?). Thử lại sau.",
        >= 500 => "Nhà cung cấp ảnh đang lỗi. Thử lại sau.",
        _ => $"Nhà cung cấp ảnh từ chối yêu cầu (HTTP {(int)status})."
    };
}

/// <summary>
/// Gemini generateContent với responseModalities IMAGE. Gửi kèm ảnh character sheet (inline_data) để giữ nhân vật nhất quán.
/// Bị chặn an toàn (promptFeedback.blockReason / finishReason SAFETY…) → SafetyBlocked, không retry.
/// </summary>
public sealed class GeminiImageGenerator(HttpClient http, ImageGenOptions options) : IImageGenerator
{
    public async Task<ImageGenResponse> GenerateAsync(ImageGenRequest req, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var aspect = ImageAspect.ForGemini(req.AspectRatio);
        using var first = Message(req, aspect);
        using var res = await http.SendAsync(first, ct);
        if (aspect is null || res.StatusCode != HttpStatusCode.BadRequest)
            return await ReadAsync(started, res, ct);

        if (req.StrictAspect)
        {
            var error = await res.Content.ReadAsStringAsync(ct);
            return error.Contains("aspectRatio", StringComparison.OrdinalIgnoreCase)
                || error.Contains("aspect_ratio", StringComparison.OrdinalIgnoreCase)
                || error.Contains("imageConfig", StringComparison.OrdinalIgnoreCase)
                || error.Contains("image_config", StringComparison.OrdinalIgnoreCase)
                ? ImageGen.AspectRejected(started)
                : await ReadAsync(started, res, ct);
        }
        using var retry = Message(req, null);
        using var fallback = await http.SendAsync(retry, ct);
        return (await ReadAsync(started, fallback, ct)) with { WasDowngraded = true };
    }

    private static async Task<ImageGenResponse> ReadAsync(DateTime started, HttpResponseMessage res, CancellationToken ct)
    {
        if (!res.IsSuccessStatusCode) return ImageGen.Fail(started, ImageGen.HttpCode(res.StatusCode), ImageGen.HttpError(res.StatusCode));

        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
        long? inTok = json?["usageMetadata"]?["promptTokenCount"]?.GetValue<long>();
        long? outTok = json?["usageMetadata"]?["candidatesTokenCount"]?.GetValue<long>();
        // Token suy nghĩ là khoản riêng, không nằm trong candidatesTokenCount; model ảnh Gemini 3 luôn bật suy nghĩ (TASK-524)
        if (json?["usageMetadata"]?["thoughtsTokenCount"]?.GetValue<long>() is { } thoughts) outTok = (outTok ?? 0) + thoughts;
        if (json?["promptFeedback"]?["blockReason"]?.GetValue<string>() is { } block)
            return ImageGen.Fail(started, "SAFETY_BLOCKED", $"Gemini chặn prompt ({block}). Sửa prompt rồi sinh lại.", safety: true);

        var candidate = json?["candidates"]?[0];
        foreach (var part in candidate?["content"]?["parts"]?.AsArray() ?? [])
        {
            var inline = part?["inlineData"] ?? part?["inline_data"];
            if (inline?["data"]?.GetValue<string>() is { Length: > 0 } data)
                return ImageGen.Ok(started, Convert.FromBase64String(data),
                    (inline["mimeType"] ?? inline["mime_type"])?.GetValue<string>() ?? "image/png", inTok, outTok);
        }

        var finish = candidate?["finishReason"]?.GetValue<string>() ?? "";
        return finish.Contains("SAFETY") || finish.Contains("PROHIBITED") || finish.Contains("BLOCK")
            ? ImageGen.Fail(started, "SAFETY_BLOCKED", $"Gemini chặn ảnh ({finish}). Sửa prompt rồi sinh lại.", safety: true)
            : ImageGen.Fail(started, "NO_IMAGE", $"Gemini không trả ảnh (finishReason {(finish.Length > 0 ? finish : "trống")}). Model có hỗ trợ sinh ảnh không?");
    }

    private HttpRequestMessage Message(ImageGenRequest req, string? aspect)
    {
        var parts = new JsonArray();
        foreach (var r in req.References)
        {
            parts.Add(new JsonObject { ["text"] = r.Label switch
            {
                ImageReference.GuideFrameLabel => "ảnh bố cục khung của trang, vẽ mỗi cảnh đúng trong ô tương ứng, không thêm, bớt hay dời ô, không vẽ ra ngoài ô.",
                ImageReference.InputLabel => "Ảnh đầu vào cần biến đổi theo yêu cầu bên dưới. Giữ bố cục và nét của ảnh này.",
                ImageReference.PreviousPanelLabel => "Ảnh panel liền trước: giữ liên tục bối cảnh, ánh sáng và vị trí nhân vật.",
                ImageReference.ParentDraftLabel => "Bản nháp trước của chính panel này: giữ bố cục, khung hình và nhân vật, chỉ đổi theo yêu cầu bên dưới.",
                _ when string.Equals(r.Category, ImageReference.CategoryLocation, StringComparison.OrdinalIgnoreCase)
                    => $"Ảnh tham chiếu địa điểm: {r.Label}. Giữ đúng kiến trúc, bố cục, ánh sáng và vật cố định.",
                _ when string.Equals(r.Category, ImageReference.CategoryProp, StringComparison.OrdinalIgnoreCase)
                    => $"Ảnh tham chiếu đạo cụ: {r.Label}. Giữ đúng hình dáng, chất liệu, màu sắc và chi tiết nhận diện.",
                _ => $"Ảnh tham chiếu nhân vật: {r.Label}. Giữ đúng khuôn mặt, tóc, trang phục."
            } });
            parts.Add(new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = r.MimeType, ["data"] = r.Base64 } });
        }
        parts.Add(new JsonObject { ["text"] = req.Prompt });
        var config = new JsonObject { ["responseModalities"] = new JsonArray("TEXT", "IMAGE") };
        if (aspect is not null) config["imageConfig"] = new JsonObject { ["aspectRatio"] = aspect };
        var body = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject { ["role"] = "user", ["parts"] = parts }),
            ["generationConfig"] = config
        };

        var msg = new HttpRequestMessage(HttpMethod.Post,
            $"{options.GeminiBaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(req.Model)}:generateContent")
        {
            Content = JsonContent.Create(body)
        };
        msg.Headers.Add("x-goog-api-key", req.ApiKey);
        return msg;
    }
}

/// <summary>
/// Tỉ lệ khung panel (rộng/cao) → giá trị gần nhất nhà cung cấp nhận. So theo log để 2:1 và 1:2 cách đều 1:1.
/// Tỉ lệ không hợp lệ (≤ 0, NaN, vô cực) → null: để model tự chọn.
/// </summary>
public static class ImageAspect
{
    // Bộ chung của các model Gemini nhận imageConfig; 1:4, 4:1, 1:8, 8:1 chỉ model đời mới nhận nên không dùng
    private static readonly string[] Gemini = ["1:1", "2:3", "3:2", "3:4", "4:3", "4:5", "5:4", "9:16", "16:9", "21:9"];
    // Ba cỡ chuẩn mọi model gpt-image nhận
    private static readonly string[] OpenAi = ["1024x1024", "1536x1024", "1024x1536"];

    public static string? ForGemini(double? ratio) => Closest(ratio, Gemini, ':');
    public static string? ForOpenAi(double? ratio) => Closest(ratio, OpenAi, 'x');

    private static string? Closest(double? ratio, string[] options, char separator) =>
        ratio is { } r && double.IsFinite(r) && r > 0
            ? options.MinBy(o => Math.Abs(Math.Log(Ratio(o, separator)) - Math.Log(r)))
            : null;

    internal static double Ratio(string option, char separator)
    {
        var parts = option.Split(separator);
        return double.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture)
               / double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// OpenAI Images API (model gpt-image-*). Không có ảnh tham chiếu: POST images/generations (JSON). Có ảnh tham chiếu (character sheet,
/// ảnh đầu vào, panel trước): POST images/edits (multipart, trường image[] lặp lại), mô tả từng ảnh nằm trong prompt.
/// Model gpt-image luôn trả base64 (data[0].b64_json). Bị chặn kiểm duyệt (mã lỗi moderation/content policy) → SafetyBlocked, không retry.
/// </summary>
public sealed class OpenAiImageGenerator(HttpClient http, ImageGenOptions options) : IImageGenerator
{
    public async Task<ImageGenResponse> GenerateAsync(ImageGenRequest req, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var size = ImageAspect.ForOpenAi(req.AspectRatio);
        var (status, json) = await SendAsync(req, size, ct);
        // Model không nhận size (lỗi trỏ vào tham số size): gửi lại không kèm. 400 không sinh ảnh nên không tốn lượt; lỗi kiểm duyệt
        // không trỏ vào size nên không bị gửi lại
        if (size is not null && status == HttpStatusCode.BadRequest && ErrorField(json, "param") == "size")
        {
            if (req.StrictAspect) return ImageGen.AspectRejected(started);
            (status, json) = await SendAsync(req, null, ct);
            return Read(started, status, json) with { WasDowngraded = true };
        }
        return Read(started, status, json);
    }

    private static ImageGenResponse Read(DateTime started, HttpStatusCode status, JsonNode? json)
    {

        if ((int)status is < 200 or >= 300)
        {
            var code = ErrorField(json, "code") ?? "";
            return code.Contains("moderation", StringComparison.OrdinalIgnoreCase) || code.Contains("content_policy", StringComparison.OrdinalIgnoreCase)
                ? ImageGen.Fail(started, "SAFETY_BLOCKED", $"OpenAI chặn yêu cầu theo chính sách nội dung ({code}). Sửa prompt rồi sinh lại.", safety: true)
                : ImageGen.Fail(started, ImageGen.HttpCode(status), ImageGen.HttpError(status));
        }

        long? inTok = json?["usage"]?["input_tokens"]?.GetValue<long>();
        long? outTok = json?["usage"]?["output_tokens"]?.GetValue<long>();
        if (json?["data"] is not JsonArray { Count: > 0 } data || data[0]?["b64_json"]?.GetValue<string>() is not { Length: > 0 } b64)
            return ImageGen.Fail(started, "NO_IMAGE", "OpenAI không trả ảnh. Model có phải model sinh ảnh (gpt-image-*) không?");
        var bytes = Convert.FromBase64String(b64);
        return ImageGen.Ok(started, bytes, SniffMime(bytes), inTok, outTok);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Json)> SendAsync(ImageGenRequest req, string? size, CancellationToken ct)
    {
        var baseUrl = options.OpenAiBaseUrl.TrimEnd('/');
        using var msg = req.References.Count == 0
            ? new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/images/generations") { Content = JsonContent.Create(GenerationBody(req, size)) }
            : new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/images/edits") { Content = EditForm(req, size) };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", req.ApiKey!.Trim());
        using var res = await http.SendAsync(msg, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        try { return (res.StatusCode, JsonNode.Parse(text)); }
        catch (JsonException) { return (res.StatusCode, null); }
    }

    private static string? ErrorField(JsonNode? json, string name) =>
        json?["error"]?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static Dictionary<string, object> GenerationBody(ImageGenRequest req, string? size)
    {
        var body = new Dictionary<string, object> { ["model"] = req.Model.Trim(), ["prompt"] = req.Prompt, ["n"] = 1 };
        if (size is not null) body["size"] = size;
        return body;
    }

    private static MultipartFormDataContent EditForm(ImageGenRequest req, string? size)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(req.Model.Trim()), "model" },
            { new StringContent(EditPrompt(req)), "prompt" }
        };
        if (size is not null) form.Add(new StringContent(size), "size");
        for (var i = 0; i < req.References.Count; i++)
        {
            var r = req.References[i];
            var file = new ByteArrayContent(Convert.FromBase64String(r.Base64));
            file.Headers.ContentType = new MediaTypeHeaderValue(r.MimeType);
            form.Add(file, "image[]", $"ref{i + 1}{Extension(r.MimeType)}");
        }
        return form;
    }

    /// <summary>Images API không gắn chú thích cho từng ảnh như Gemini: liệt kê vai trò của từng ảnh theo thứ tự gửi.</summary>
    private static string EditPrompt(ImageGenRequest req)
    {
        var lines = req.References.Select((r, i) => $"Ảnh {i + 1}: " + r.Label switch
        {
            ImageReference.GuideFrameLabel => "ảnh bố cục khung của trang, vẽ mỗi cảnh đúng trong ô tương ứng, không thêm, bớt hay dời ô, không vẽ ra ngoài ô.",
            ImageReference.InputLabel => "ảnh đầu vào cần biến đổi theo yêu cầu bên dưới; giữ bố cục và nét của ảnh này.",
            ImageReference.PreviousPanelLabel => "panel liền trước; giữ liên tục bối cảnh, ánh sáng và vị trí nhân vật.",
            ImageReference.ParentDraftLabel => "bản nháp trước của chính panel này; giữ bố cục, khung hình và nhân vật, chỉ đổi theo yêu cầu bên dưới.",
            _ when string.Equals(r.Category, ImageReference.CategoryLocation, StringComparison.OrdinalIgnoreCase)
                => $"ảnh tham chiếu địa điểm {r.Label}; giữ đúng kiến trúc, bố cục, ánh sáng và vật cố định.",
            _ when string.Equals(r.Category, ImageReference.CategoryProp, StringComparison.OrdinalIgnoreCase)
                => $"ảnh tham chiếu đạo cụ {r.Label}; giữ đúng hình dáng, chất liệu, màu sắc và chi tiết nhận diện.",
            _ => $"ảnh tham chiếu nhân vật {r.Label}; giữ đúng khuôn mặt, tóc, trang phục."
        });
        return string.Join('\n', lines) + "\n\n" + req.Prompt;
    }

    private static string Extension(string mime) => mime switch
    {
        "image/jpeg" => ".jpg",
        "image/webp" => ".webp",
        _ => ".png"
    };

    private static string SniffMime(byte[] bytes) => bytes switch
    {
        [0x89, 0x50, ..] => "image/png",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => "image/jpeg"
    };
}
