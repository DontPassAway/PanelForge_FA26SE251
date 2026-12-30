using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.AI.Validators;

namespace PanelForge.AI.Agents;

public sealed record VisionOutputDeviation(string? Aspect, string? Description, string? RegionHint, bool? Major = null);

public sealed record VisionOutput(decimal? Score, List<VisionOutputDeviation>? Deviations, string? SummaryReason, bool? Comparable = null,
    List<string>? Flags = null, List<int>? PanelCounts = null);

/// <summary>
/// So artwork panel với character sheet (gọi model vision, sai JSON thì cho sửa một lần, qua cùng LlmGateway: timeout/retry/circuit breaker/giãn cách).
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

    /// <summary>Trần token đầu ra (gồm cả thinking), bằng mặc định của các agent chữ.</summary>
    internal const int MaxOutputTokens = 4096;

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

        List<AIContent> content =
        [
            new TextContent($"[[agent:vision]] Đối tượng (dữ liệu): \"{req.CharacterName.Replace('\n', ' ').Trim()}\". Ảnh 1 = thiết kế đã khoá, Ảnh 2 = artwork panel."),
            new TextContent("Ảnh 1:"),
            new DataContent(sheetBytes, req.CharacterSheet.MimeType),
            new TextContent("Ảnh 2:"),
            new DataContent(artworkBytes, req.Artwork.MimeType),
            .. Notes(req).Select(n => new TextContent(n)),
            new TextContent("Hãy trả về JSON theo đúng định dạng đã nêu.")
        ];
        var options = new ChatOptions
        {
            Temperature = 0.1f, ResponseFormat = ChatResponseFormat.Json, MaxOutputTokens = MaxOutputTokens,
            // Như AgentRunner: thinking "low" để không ăn hết trần token; OpenAI trả 400 với model không suy luận
            Reasoning = req.Provider == AiProtocol.ProviderOpenAi ? null : new ReasoningOptions { Effort = ReasoningEffort.Low }
        };

        long? inTok = null, outTok = null;
        VisionOutput? output;
        string? error;
        for (var attempt = 0; ; attempt++)
        {
            ChatResponse response;
            try
            {
                response = await chat.GetResponseAsync(
                    [new ChatMessage(ChatRole.System, Prompt.Text), new ChatMessage(ChatRole.User, [.. content])], options, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var (code, message) = LlmGateway.Classify(ex);
                return Fail(code, message, inTok, outTok);
            }

            if (response.Usage is { } usage)
            {
                inTok = (inTok ?? 0) + (usage.InputTokenCount ?? 0);
                outTok = (outTok ?? 0) + (usage.OutputTokenCount ?? 0);
            }
            output = OutputParser.Parse<VisionOutput>(response.Text, out error);
            if (output?.Comparable == false || output?.Score is >= 0 and <= 1 || attempt >= AgentRunner.MaxRepairAttempts) break;
            content.Add(new TextContent($"[[repair]] Output trước KHÔNG hợp lệ: {error ?? "thiếu score 0..1"}. "
                + "Trả lại MỘT đối tượng JSON đúng định dạng đã nêu."));
        }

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
            .Where(d => !string.IsNullOrWhiteSpace(d.Description) && !NoDeviation.IsMatch(d.Description)
                && !(req.Monochrome && string.Equals(d.Aspect, "color", StringComparison.OrdinalIgnoreCase)))
            .Take(10).ToList();
        var deviations = kept
            .Select(d => new VisionDeviation(
                Aspects.Contains(d.Aspect?.ToLowerInvariant()) ? d.Aspect!.ToLowerInvariant() : "general",
                d.Description!.Trim(), d.RegionHint))
            .ToList();
        if (kept.Any(d => d.Major == true) && score > MajorDeviationCap)
            score = MajorDeviationCap;
        return new VisionCompareResponse(true, Math.Round(score, 2), deviations, output.SummaryReason?.Trim(), req.Model,
            inTok, outTok, started, DateTime.UtcNow, null, null,
            Flags: VisionFlags.All.Where(HasFlag).ToList());

        // Đo thật: trên cả trang, model nhẹ hay coi "có mặt ở hai khung" là vẽ trùng. Để nó đếm từng khung rồi code kết luận.
        bool HasFlag(string flag) => req.WholePage && flag == VisionFlags.ExtraCharacter
            ? output.PanelCounts?.Any(n => n > 1) == true
            : output.Flags?.Contains(flag, StringComparer.OrdinalIgnoreCase) == true;
    }

    private static IEnumerable<string> Notes(VisionCompareRequest req)
    {
        if (req.WholePage)
            yield return "Ảnh 2 là CẢ TRANG gồm nhiều khung: tìm mọi khung có đối tượng rồi chấm theo khung lệch nhất; ghi rõ khung nào trong regionHint. Với nhân vật, thêm trường \"panelCounts\": mảng số lần nhân vật này được vẽ trong TỪNG khung viền, theo thứ tự từ trên xuống (vd [1,0,2]). Không tự đặt extraCharacter và không trừ điểm vì số lần xuất hiện: hệ thống tự xét từ panelCounts.";
        if (req.Monochrome)
            yield return "Ảnh 2 là bản ĐƠN SẮC (chì hoặc mực): bỏ qua mọi khác biệt về màu, kể cả màu tóc, mắt, trang phục; chỉ so kiểu dáng và chi tiết.";
    }
}
