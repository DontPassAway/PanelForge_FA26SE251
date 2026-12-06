using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.AI.Validators;

namespace PanelForge.AI.Agents;

public sealed record VisionOutputDeviation(string? Aspect, string? Description, string? RegionHint, bool? Major = null);

public sealed record VisionOutput(decimal? Score, List<VisionOutputDeviation>? Deviations, string? SummaryReason, bool? Comparable = null);

/// <summary>
/// So artwork panel với character sheet (một lần gọi model vision qua cùng LlmGateway: timeout/retry/circuit breaker/giãn cách).
/// Không đọc được JSON hoặc thiếu score → Succeeded = false, không đoán điểm.
/// </summary>
public sealed class VisionAgent(IChatClient chat)
{
    public static readonly PromptInfo Prompt = PromptLibrary.Load("vision_compare");
    // Nhân vật: hair/face/outfit/accessory; địa điểm và đạo cụ: shape/color/detail. Ngoài danh sách → "general".
    private static readonly string[] Aspects = ["hair", "face", "outfit", "accessory", "shape", "color", "detail"];

    // TASK-412: model hay liệt kê cả mục khớp ("Không có sai lệch về phụ kiện") → không phải độ lệch
    private static readonly Regex NoDeviation = new(
        @"^\s*(không\s+(có\s+)?(sai\s*lệch|lệch|khác\s*biệt|vấn\s*đề)|khớp\b|no\s+(deviation|difference)|matches?\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // TASK-412: model nêu lệch đặc trưng mà vẫn chấm trên ngưỡng (đo: áo tím thay xanh lá vẫn 0.8) → kéo điểm xuống.
    // ponytail: trần cố định 0.6, dưới ngưỡng mặc định 0.75; ngưỡng series nào đặt thấp hơn 0.6 thì cần trần theo ngưỡng.
    internal const decimal MajorDeviationCap = 0.6m;

    public async Task<VisionCompareResponse> RunAsync(VisionCompareRequest req, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        VisionCompareResponse Fail(string code, string message, long? inTok = null, long? outTok = null) =>
            new(false, null, [], null, req.Model, inTok, outTok, started, DateTime.UtcNow, code, message);

        byte[] sheetBytes;
        byte[] artworkBytes;
        try
        {
            sheetBytes = Convert.FromBase64String(req.CharacterSheet.Base64);
            artworkBytes = Convert.FromBase64String(req.Artwork.Base64);
        }
        catch (FormatException)
        {
            return Fail("INVALID_JOB", "Dữ liệu ảnh base64 không hợp lệ.");
        }

        var user = new ChatMessage(ChatRole.User,
        [
            new TextContent($"[[agent:vision]] Đối tượng (dữ liệu): \"{req.CharacterName.Replace('\n', ' ').Trim()}\". Ảnh 1 = thiết kế đã khoá, Ảnh 2 = artwork panel."),
            new TextContent("Ảnh 1:"),
            new DataContent(sheetBytes, req.CharacterSheet.MimeType),
            new TextContent("Ảnh 2:"),
            new DataContent(artworkBytes, req.Artwork.MimeType),
            new TextContent("Hãy trả về JSON theo đúng định dạng đã nêu.")
        ]);

        ChatResponse response;
        try
        {
            response = await chat.GetResponseAsync([new ChatMessage(ChatRole.System, Prompt.Text), user],
                // Như AgentRunner: JSON mode của Workers AI sinh JSON hỏng, để model trả văn bản và OutputParser tự tách
                new ChatOptions { Temperature = 0.1f, ResponseFormat = AgentRunner.IsCloudflare(req.Provider, req.Model) ? null : ChatResponseFormat.Json }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var (code, message) = LlmGateway.Classify(ex);
            return Fail(code, message);
        }

        var inTok = response.Usage?.InputTokenCount;
        var outTok = response.Usage?.OutputTokenCount;
        var output = OutputParser.Parse<VisionOutput>(response.Text, out var error);

        // TASK-408: hai ảnh không có gì để so (thiết kế trừu tượng, artwork người que...) thì không chấm điểm lệch
        if (output?.Comparable == false)
        {
            var reason = string.IsNullOrWhiteSpace(output.SummaryReason)
                ? "Model không so được thiết kế với artwork này."
                : output.SummaryReason.Trim();
            return new VisionCompareResponse(true, null, [], reason, req.Model, inTok, outTok, started, DateTime.UtcNow,
                null, null, Comparable: false);
        }

        if (output?.Score is not { } score || score is < 0 or > 1)
            return Fail("INVALID_OUTPUT", output is null ? $"Kết quả vision không đọc được: {error}" : "Kết quả vision thiếu score 0..1.", inTok, outTok);

        var kept = (output.Deviations ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d.Description) && !NoDeviation.IsMatch(d.Description))
            .Take(10).ToList();
        var deviations = kept
            .Select(d => new VisionDeviation(
                Aspects.Contains(d.Aspect?.ToLowerInvariant()) ? d.Aspect!.ToLowerInvariant() : "general",
                d.Description!.Trim(), d.RegionHint))
            .ToList();
        if (kept.Any(d => d.Major == true) && score > MajorDeviationCap)
            score = MajorDeviationCap;
        return new VisionCompareResponse(true, Math.Round(score, 2), deviations, output.SummaryReason?.Trim(), req.Model,
            inTok, outTok, started, DateTime.UtcNow, null, null);
    }
}
