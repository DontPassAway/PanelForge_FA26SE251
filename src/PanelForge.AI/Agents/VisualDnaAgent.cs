using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.AI.Validators;

namespace PanelForge.AI.Agents;

/// <summary>
/// TASK-452: rút mô tả ngoại hình từ ảnh thiết kế đúng MỘT lần gọi model (không sửa JSON). Kết quả là một dòng "Face: ...; Hair: ..." theo
/// thứ tự của <see cref="VisualDnaFields"/>. Không đọc được → Succeeded = false; ảnh không phải thiết kế → VisualDna = null.
/// </summary>
public sealed class VisualDnaAgent(IChatClient chat)
{
    public static readonly PromptInfo Prompt = PromptLibrary.Load("visual_dna");

    /// <summary>Trần mỗi mục: 5 mục + nhãn vẫn nằm trong 500 ký tự mà Backend lưu, nên không mục nào bị cắt mất.</summary>
    internal const int MaxFieldChars = 85;

    public async Task<VisualDnaResponse> RunAsync(VisualDnaRequest req, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        VisualDnaResponse Done(bool ok, string? dna, string? code = null, string? message = null, UsageDetails? usage = null) =>
            new(ok, dna, req.Model, usage?.InputTokenCount, usage?.OutputTokenCount, started, DateTime.UtcNow, code, message);

        if (VisualDnaFields.For(req.Category) is not { } fields) return Done(false, null, "INVALID_JOB", "Loại mục Bible không hỗ trợ.");
        byte[] image;
        try { image = Convert.FromBase64String(req.Image.Base64); }
        catch (FormatException) { return Done(false, null, "INVALID_JOB", "Dữ liệu ảnh base64 không hợp lệ."); }

        List<AIContent> content =
        [
            new TextContent($"[[agent:visual-dna]] Loại: {req.Category}. Tên (dữ liệu): \"{req.Name.ReplaceLineEndings(" ").Trim()}\". "
                + $"Các mục cần trả: {string.Join(", ", fields)}."),
            new DataContent(image, req.Image.MimeType)
        ];
        var options = new ChatOptions
        {
            Temperature = 0.1f, ResponseFormat = ChatResponseFormat.Json, MaxOutputTokens = VisionAgent.MaxOutputTokens,
            Reasoning = req.Provider == AiProtocol.ProviderOpenAi ? null : new ReasoningOptions { Effort = ReasoningEffort.Low }
        };

        ChatResponse response;
        try
        {
            response = await chat.GetResponseAsync(
                [new ChatMessage(ChatRole.System, Prompt.Text), new ChatMessage(ChatRole.User, content)], options, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var (code, message) = LlmGateway.Classify(ex);
            return Done(false, null, code, message);
        }

        var output = OutputParser.Parse<Dictionary<string, JsonElement>>(response.Text, out var error);
        if (output is null) return Done(false, null, "INVALID_OUTPUT", $"Kết quả Visual DNA không đọc được: {error}", response.Usage);
        if (output.TryGetValue("recognizable", out var ok) && ok.ValueKind == JsonValueKind.False) return Done(true, null, usage: response.Usage);

        var parts = fields.Select(f => (Name: f, Value: Text(output, f))).Where(x => x.Value.Length > 0)
            .Select(x => $"{char.ToUpperInvariant(x.Name[0])}{x.Name[1..]}: {x.Value}").ToList();
        return parts.Count == 0
            ? Done(false, null, "INVALID_OUTPUT", "Kết quả Visual DNA không có mục nào.", response.Usage)
            : Done(true, string.Join("; ", parts), usage: response.Usage);
    }

    /// <summary>Một dòng, gộp khoảng trắng: chữ đọc từ ảnh không được chèn thêm dòng (vd ràng buộc giả) vào prompt sinh ảnh.</summary>
    private static string Text(Dictionary<string, JsonElement> output, string field)
    {
        if (!output.TryGetValue(field, out var v) || v.ValueKind != JsonValueKind.String) return "";
        var text = Regex.Replace(v.GetString()!, @"\s+", " ").Trim(' ', '.', ';');
        if (text.Length <= MaxFieldChars) return text;
        var cut = text.LastIndexOf(' ', MaxFieldChars);
        return text[..(cut > 0 ? cut : MaxFieldChars)].TrimEnd(' ', ',', ';');
    }
}
