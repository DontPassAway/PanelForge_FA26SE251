using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiImages.Common;

/// <summary>
/// Bộ kiểm hồi quy AI sinh ảnh (KE_HOACH_AI_SINH_ANH mục 17, TASK-425.21): chạy lại bộ mẫu cố định của Đợt 0 với model và prompt
/// template HIỆN TẠI, lưu ảnh + thời gian để người chấm so với lần chạy trước trước khi đổi model / template cho Series đang ra.
/// Prompt ghép bằng đúng hàm của nháp thật (<see cref="AiImageDraftRules"/>), ảnh đầu vào đứng đầu như ProcessNextAiImageDraft.
/// Không chạm DB, không ghi quota. Chấm điểm do người làm (chấm mù), runner không tự chấm.
/// ponytail: chưa gửi character sheet / panel liền trước như nháp thật; thêm trường References vào manifest khi bộ mẫu Đợt 0 có
/// </summary>
public static class AiImageRegressionRunner
{
    /// <param name="Id">Tên mẫu, dùng làm tên file kết quả.</param>
    /// <param name="InputImage">Ảnh đầu vào (bắt buộc cho LineArt / FlatColor), đường dẫn tương đối theo thư mục manifest.</param>
    public sealed record Sample(string Id, AiImageTool Tool, string? InputImage = null, string? Scene = null,
        string? Instruction = null, bool BackgroundOnly = false);

    public sealed record Options(string ManifestPath, string OutputRoot, string Model, string? ApiKey, bool DryRun);

    public sealed record Row(string Id, AiImageTool Tool, string Template, long Milliseconds, bool Succeeded, string? ErrorCode);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Ghép prompt của một mẫu như nháp thật (không nhân vật, không panel liền trước). Trả (template, prompt).</summary>
    public static (string Template, string Prompt) BuildPrompt(Sample s, string? stylePrefix)
    {
        var backgroundOnly = s.Tool == AiImageTool.TextToImage && s.BackgroundOnly;
        var editable = AiImageDraftRules.BuildEditable(s.Tool, backgroundOnly, stylePrefix, s.Scene, [], s.Instruction, false);
        return (AiImageDraftRules.Template(s.Tool),
            AiImageDraftRules.Compose(editable, AiImageDraftRules.LockedConstraints(s.Tool, backgroundOnly, false)));
    }

    /// <summary>Lỗi của manifest (mỗi dòng một lỗi); rỗng = hợp lệ.</summary>
    public static List<string> Validate(IReadOnlyList<Sample> samples, string baseDir)
    {
        var errors = new List<string>();
        if (samples.Count == 0) errors.Add("Manifest không có mẫu nào.");
        foreach (var dup in samples.GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Trùng id '{dup.Key}'.");
        foreach (var s in samples)
        {
            if (string.IsNullOrWhiteSpace(s.Id) || s.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                errors.Add($"Id '{s.Id}' không dùng làm tên file được.");
            if (s.Tool == AiImageTool.None) errors.Add($"{s.Id}: thiếu tool (TextToImage | LineArt | FlatColor).");
            if (s.Tool is AiImageTool.LineArt or AiImageTool.FlatColor && string.IsNullOrWhiteSpace(s.InputImage))
                errors.Add($"{s.Id}: {s.Tool} cần inputImage (bản đã duyệt của bước trước).");
            if (s.InputImage is { Length: > 0 } input && !File.Exists(Path.Combine(baseDir, input)))
                errors.Add($"{s.Id}: không thấy ảnh {input}.");
            if (s.Tool == AiImageTool.TextToImage && string.IsNullOrWhiteSpace(s.Scene) && string.IsNullOrWhiteSpace(s.Instruction))
                errors.Add($"{s.Id}: TextToImage cần scene hoặc instruction.");
        }
        return errors;
    }

    /// <summary>Phân vị kiểu nearest-rank trên danh sách đã sắp xếp tăng dần.</summary>
    public static long Percentile(IReadOnlyList<long> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    /// <summary>Trả exit code: 0 = chạy xong (kể cả có mẫu sinh lỗi, xem results.csv), 1 = manifest / tham số sai.</summary>
    public static async Task<int> RunAsync(IAiClient ai, AiAgentSettings settings, Options o, TextWriter log, CancellationToken ct)
    {
        var manifest = Path.GetFullPath(o.ManifestPath);
        if (!File.Exists(manifest))
        {
            log.WriteLine($"Không thấy manifest: {manifest}");
            return 1;
        }
        var baseDir = Path.GetDirectoryName(manifest)!;
        List<Sample> samples;
        try { samples = JsonSerializer.Deserialize<List<Sample>>(await File.ReadAllTextAsync(manifest, ct), Json) ?? []; }
        catch (JsonException ex)
        {
            log.WriteLine($"Manifest sai định dạng: {ex.Message}");
            return 1;
        }
        var errors = Validate(samples, baseDir);
        if (!o.DryRun && string.IsNullOrWhiteSpace(o.ApiKey))
            errors.Add("Thiếu API key Gemini (biến môi trường), hoặc chạy --dry-run để chỉ xem prompt.");
        if (errors.Count > 0)
        {
            foreach (var e in errors) log.WriteLine(e);
            return 1;
        }

        var outDir = Path.Combine(o.OutputRoot, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}_{string.Concat(o.Model.Split(Path.GetInvalidFileNameChars()))}");
        if (!o.DryRun) Directory.CreateDirectory(outDir);
        log.WriteLine($"{samples.Count} mẫu, model {o.Model}{(o.DryRun ? " (chạy thử: chỉ in prompt, không gọi AI)" : $", kết quả: {outDir}")}");

        var rows = new List<Row>();
        foreach (var s in samples)
        {
            var (template, prompt) = BuildPrompt(s, settings.ThumbnailStylePrefix);
            if (o.DryRun)
            {
                log.WriteLine($"── {s.Id} [{template}]{(s.InputImage is null ? "" : $" + input {s.InputImage}")}");
                log.WriteLine(prompt);
                log.WriteLine();
                continue;
            }

            var references = new List<ImageReference>();
            if (s.InputImage is { Length: > 0 } input)
            {
                var bytes = await File.ReadAllBytesAsync(Path.Combine(baseDir, input), ct);
                if (AssetRules.DetectImageContentType(bytes) is not { } type)
                {
                    rows.Add(new Row(s.Id, s.Tool, template, 0, false, "INVALID_INPUT"));
                    log.WriteLine($"{s.Id}: ảnh đầu vào không phải PNG/JPEG/WebP, bỏ qua.");
                    continue;
                }
                references.Add(new ImageReference(ImageReference.InputLabel, type, Convert.ToBase64String(bytes)));
            }

            await File.WriteAllTextAsync(Path.Combine(outDir, $"{s.Id}.prompt.txt"), $"{template}\n\n{prompt}", ct);
            var sw = Stopwatch.StartNew();
            var r = await ai.GenerateImageAsync(new ImageGenRequest(ImageProviders.Gemini, o.Model, o.ApiKey, prompt, references), ct);
            sw.Stop();
            var image = r.Succeeded && r.ImageBase64 is { Length: > 0 } b64 ? TryDecode(b64) : null;
            var ok = image is not null;
            if (ok)
            {
                var ext = AssetRules.DetectImageContentType(image!) switch { "image/jpeg" => "jpg", "image/webp" => "webp", _ => "png" };
                await File.WriteAllBytesAsync(Path.Combine(outDir, $"{s.Id}.{ext}"), image!, ct);
            }
            var code = ok ? null : r.SafetyBlocked ? "SAFETY_BLOCKED" : r.ErrorCode ?? "INVALID_OUTPUT";
            rows.Add(new Row(s.Id, s.Tool, template, sw.ElapsedMilliseconds, ok, code));
            log.WriteLine($"{s.Id}: {(ok ? "ok" : code)} ({sw.ElapsedMilliseconds} ms)");
        }
        if (o.DryRun) return 0;

        var csv = new StringBuilder("id,tool,template,ms,succeeded,error_code\n");
        foreach (var r in rows)
            csv.AppendLine(string.Join(',', r.Id, r.Tool, r.Template, r.Milliseconds.ToString(CultureInfo.InvariantCulture), r.Succeeded, r.ErrorCode));
        await File.WriteAllTextAsync(Path.Combine(outDir, "results.csv"), csv.ToString(), ct);

        var summary = new StringBuilder($"model {o.Model}\n");
        foreach (var g in rows.GroupBy(r => r.Tool))
        {
            var ms = g.Where(r => r.Succeeded).Select(r => r.Milliseconds).Order().ToList();
            summary.AppendLine($"{g.Key} [{g.First().Template}]: {ms.Count}/{g.Count()} thành công, p50 {Percentile(ms, 0.5)} ms, p95 {Percentile(ms, 0.95)} ms");
        }
        await File.WriteAllTextAsync(Path.Combine(outDir, "summary.txt"), summary.ToString(), ct);
        log.Write(summary);
        return 0;
    }

    private static byte[]? TryDecode(string b64)
    {
        try { return Convert.FromBase64String(b64); }
        catch (FormatException) { return null; }
    }
}
