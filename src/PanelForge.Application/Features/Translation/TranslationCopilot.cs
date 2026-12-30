using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Translation;

/// <summary>Kết quả một lượt dịch: API đã trả lời và có phải API dự phòng không.</summary>
public sealed record TranslationAiResult<T>(TranslationProvider Provider, T Value, bool IsFallbackUsed);

/// <summary>
/// Plan 28 (AIU): dịch và gợi ý SFX là tác vụ của AI chung, không phải một loại AI riêng. Đi qua cùng cổng Copilot:
/// tuyến AI (Text), công tắc Admin, kho token và giới hạn lượt gọi của Studio, sổ <c>ai_usage_records</c>, run + step để truy vết.
/// Kết quả không ghi vào trang; Letterer bấm Dùng mới ghi (vé chấp nhận).
/// </summary>
public static class TranslationCopilot
{
    public const int MaxBatchCharacters = 5_000;
    private const int MaxContextLines = 40;
    private const int MaxContextCharacters = 3_000;

    public static async Task<Result<TranslationAiResult<IReadOnlyList<TranslationText>>>> TranslateAsync(
        IPanelForgeDbContext db, IAiUsageService usage, AiAgentSettings settings, IAiKeyProtector protector, IAiClient client,
        Guid workspaceId, Chapter chapter, Guid userId, TranslationBatchContext batch, CancellationToken ct)
    {
        var normalized = Normalize(batch);
        if (normalized is null)
            return Result<TranslationAiResult<IReadOnlyList<TranslationText>>>.Failure(
                "Lô thoại hoặc cặp ngôn ngữ dịch không hợp lệ.", TranslationErrors.SourceUnavailable);
        var glossary = await TranslationGlossaryRules.LoadAsync(db, chapter.SeriesId, normalized.TargetLanguage, ct);
        var terms = TranslationGlossaryRules
            .TermsMentioned(glossary, normalized.Elements.Select(e => e.Text).Concat(normalized.PageContext ?? []))
            .Select(t => new TranslationTerm(t.Source, t.Target)).ToArray();
        normalized = normalized with { Glossary = terms.Length == 0 ? null : terms };

        var run = await RunAsync(db, usage, settings, protector, client, workspaceId, chapter, userId, CopilotTasks.TranslationBatch,
            r => r with { Translation = normalized },
            new { normalized.SourceLanguage, normalized.TargetLanguage, elements = normalized.Elements.Count, terms = terms.Length },
            r => r.Translations is { } t ? TranslationRules.Match(normalized.Elements, t) : null, ct);
        return run.IsSuccess
            ? Result<TranslationAiResult<IReadOnlyList<TranslationText>>>.Success(
                new(run.Value!.Provider, run.Value.Value, run.Value.IsFallbackUsed))
            : Result<TranslationAiResult<IReadOnlyList<TranslationText>>>.Failure(run.ErrorMessage!, run.ErrorCode!);
    }

    public static async Task<Result<TranslationAiResult<SfxHint>>> SuggestSfxAsync(
        IPanelForgeDbContext db, IAiUsageService usage, AiAgentSettings settings, IAiKeyProtector protector, IAiClient client,
        Guid workspaceId, Chapter chapter, Guid userId, SfxContext sfx, CancellationToken ct)
    {
        var source = ContentLanguages.Normalize(sfx.SourceLanguage);
        var target = ContentLanguages.Normalize(sfx.TargetLanguage);
        if (source is null || target is null || source == target || string.IsNullOrWhiteSpace(sfx.SourceText)
            || sfx.SourceText.Length > 200)
            return Result<TranslationAiResult<SfxHint>>.Failure("SFX gốc hoặc cặp ngôn ngữ dịch không hợp lệ.",
                TranslationErrors.SourceUnavailable);
        sfx = sfx with { SourceLanguage = source, TargetLanguage = target, SourceText = sfx.SourceText.Trim() };

        return await RunAsync(db, usage, settings, protector, client, workspaceId, chapter, userId, CopilotTasks.TranslationSfx,
            r => r with { Sfx = sfx }, new { sfx.SourceLanguage, sfx.TargetLanguage, sfx.SourceText },
            r => r.Sfx?.Normalized(), ct);
    }

    private static async Task<Result<TranslationAiResult<T>>> RunAsync<T>(
        IPanelForgeDbContext db, IAiUsageService usage, AiAgentSettings settings, IAiKeyProtector protector, IAiClient client,
        Guid workspaceId, Chapter chapter, Guid userId, string task, Func<CopilotRequest, CopilotRequest> withInput, object input,
        Func<CopilotResponse, T?> read, CancellationToken ct) where T : class
    {
        var gate = await CopilotGate.ResolveAsync(db, usage, settings, protector, workspaceId, chapter.SeriesId, userId,
            $"AiAgents.Copilot.{task}", ct);
        if (!gate.IsSuccess) return Result<TranslationAiResult<T>>.Failure(gate.ErrorMessage!, gate.ErrorCode!);
        var p = gate.Value!;

        var run = AiWorkflowRun.Create(workspaceId, chapter.SeriesId, chapter.Id, userId, p.Provider, p.Model, task,
            ReadingDirection.LeftToRight, 0, chapter.VersionVector, null,
            AiJson.Serialize(new RunSnapshot(chapter.ChapterNumber, AiRunHelpers.ChapterTitle(chapter), [], [])), "[]",
            AiWorkflowType.Copilot);
        run.HoldReservation(p.ReservedTokens);
        db.AiWorkflowRuns.Add(run);
        await db.SaveChangesAsync(ct);

        var request = withInput(new CopilotRequest(task, p.Provider, p.Model, CopilotGate.ApiKey(protector, p), null, [], null, null,
            AccountId: p.AccountId, Fallback: p.Fallback));
        CopilotResponse response;
        try
        {
            response = await client.RunCopilotAsync(request, ct);
        }
        catch (OperationCanceledException)
        {
            if (run.ReservedTokens > 0)
                await usage.ReleaseReservedTokensAsync(run.WorkspaceId, run.TakeReservation(), CancellationToken.None, run.CreatedAt);
            run.MarkFailed("RUN_TIMEOUT", "Yêu cầu dịch bị huỷ hoặc quá thời gian.");
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }

        // Backend kiểm lại output bằng cùng luật (không tin AI service tuyệt đối)
        var value = response.Succeeded ? read(response) : null;
        if (response.Succeeded && value is null)
            response = response with { Succeeded = false, ErrorCode = "INVALID_OUTPUT", ErrorMessage = "AI chưa trả về bản dịch hợp lệ." };

        await CopilotGate.RecordStepAsync(db, usage, settings, run, AiAgentType.Letterer, p, task, response,
            new { task, timeoutSeconds = settings.CopilotTimeoutSeconds }, input,
            value is null ? null : AiJson.Serialize(value), userId, ct);
        if (value is null) run.MarkFailed(response.ErrorCode ?? ResultErrorCodes.AiUnavailable, response.ErrorMessage);
        else run.MarkCompleted();
        await db.SaveChangesAsync(ct);

        if (value is null)
        {
            var code = CopilotGate.FailureCode(response);
            return Result<TranslationAiResult<T>>.Failure(response.ErrorMessage ?? "AI không trả được bản dịch.",
                code == ResultErrorCodes.AiInvalidOutput ? TranslationErrors.InvalidOutput : code);
        }
        var answered = p.Route.Answered(response.IsFallbackUsed);
        return Result<TranslationAiResult<T>>.Success(new(ProviderOf(response.Provider ?? answered.Provider), value,
            response.IsFallbackUsed));
    }

    private static TranslationProvider ProviderOf(string provider) =>
        string.Equals(provider, AiProviderCredential.OpenAi, StringComparison.OrdinalIgnoreCase)
            ? TranslationProvider.OpenAI : TranslationProvider.Gemini;

    private static TranslationBatchContext? Normalize(TranslationBatchContext batch)
    {
        if (!ContentLanguages.IsSupported(batch.SourceLanguage) || !ContentLanguages.IsSupported(batch.TargetLanguage)
            || batch.Elements.Count is < 1 or > TranslationRules.MaxElements) return null;
        var source = ContentLanguages.Normalize(batch.SourceLanguage)!;
        var target = ContentLanguages.Normalize(batch.TargetLanguage)!;
        var ids = new HashSet<Guid>();
        var characters = 0L;
        foreach (var e in batch.Elements)
        {
            if (e is null || e.ElementId == Guid.Empty || string.IsNullOrWhiteSpace(e.Text) || !ids.Add(e.ElementId)) return null;
            characters += e.Text.Length;
        }
        if (source == target || characters > MaxBatchCharacters) return null;

        var context = new List<string>();
        var contextCharacters = 0;
        foreach (var line in batch.PageContext ?? [])
        {
            var text = line?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            if (context.Count == MaxContextLines || contextCharacters + text.Length > MaxContextCharacters) break;
            context.Add(text);
            contextCharacters += text.Length;
        }
        return new(source, target, batch.Elements.ToArray(), null, context.Count == 0 ? null : context);
    }
}
