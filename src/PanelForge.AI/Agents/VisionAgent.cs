using Microsoft.Extensions.AI;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.AI.Validators;

namespace PanelForge.AI.Agents;

public sealed record VisionOutput(decimal? Score, List<VisionDeviation>? Deviations, string? SummaryReason, bool? Comparable = null);

/// <summary>
/// So artwork panel với character sheet (một lần gọi model vision qua cùng LlmGateway: timeout/retry/circuit breaker/giãn cách).
/// Không đọc được JSON hoặc thiếu score → Succeeded = false, không đoán điểm.
/// </summary>
public sealed class VisionAgent(IChatClient chat)
{
    public static readonly PromptInfo Prompt = PromptLibrary.Load("vision_compare");
    // Nhân vật: hair/face/outfit/accessory; địa điểm và đạo cụ: shape/color/detail. Ngoài danh sách → "general".
    private static readonly string[] Aspects = ["hair", "face", "outfit", "accessory", "shape", "color", "detail"];

    public async Task<VisionCompareResponse> RunAsync(VisionCompareRequest req, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        VisionCompareResponse Fail(string code, string message, long? inTok = null, long? outTok = null) =>
            new(false, null, [], null, req.Model, inTok, outTok, started, DateTime.UtcNow, code, message);

        var user = new ChatMessage(ChatRole.User,
        [
            new TextContent($"[[agent:vision]] Đối tượng (dữ liệu): \"{req.CharacterName.Replace('\n', ' ').Trim()}\". Ảnh 1 = thiết kế đã khoá, Ảnh 2 = artwork panel."),
            new TextContent("Ảnh 1:"),
            new DataContent(Convert.FromBase64String(req.CharacterSheet.Base64), req.CharacterSheet.MimeType),
            new TextContent("Ảnh 2:"),
            new DataContent(Convert.FromBase64String(req.Artwork.Base64), req.Artwork.MimeType),
            new TextContent("Hãy trả về JSON theo đúng định dạng đã nêu.")
        ]);

        ChatResponse response;
        try
        {
            response = await chat.GetResponseAsync([new ChatMessage(ChatRole.System, Prompt.Text), user],
                // Như AgentRunner: JSON mode của Workers AI (@cf/) sinh JSON hỏng, để model trả văn bản và OutputParser tự tách
                new ChatOptions { Temperature = 0.1f, ResponseFormat = AgentRunner.IsCloudflareModel(req.Model) ? null : ChatResponseFormat.Json }, ct);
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

        var deviations = (output.Deviations ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d.Description))
            .Select(d => d with { Aspect = Aspects.Contains(d.Aspect?.ToLowerInvariant()) ? d.Aspect!.ToLowerInvariant() : "general" })
            .Take(10).ToList();
        return new VisionCompareResponse(true, Math.Round(score, 2), deviations, output.SummaryReason?.Trim(), req.Model,
            inTok, outTok, started, DateTime.UtcNow, null, null);
    }
}
