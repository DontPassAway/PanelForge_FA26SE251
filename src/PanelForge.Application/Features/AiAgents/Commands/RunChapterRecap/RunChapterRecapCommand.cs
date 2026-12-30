using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiAgents.Commands.RunChapterRecap;

public sealed record RunChapterRecapCommand(Guid SeriesId, Guid ChapterId, Guid UserId)
    : IRequest<Result<AiSuggestionDto>>;

public sealed class RunChapterRecapCommandHandler : IRequestHandler<RunChapterRecapCommand, Result<AiSuggestionDto>>
{
    private const string Task = CopilotTasks.ChapterRecap;

    private readonly IPanelForgeDbContext _db;
    private readonly IWorkspaceAuthorizationService _auth;
    private readonly IAiUsageService _usage;
    private readonly IAiKeyProtector _keyProtector;
    private readonly IAiClient _aiClient;
    private readonly AiAgentSettings _settings;

    public RunChapterRecapCommandHandler(
        IPanelForgeDbContext db, IWorkspaceAuthorizationService auth, IAiUsageService usage,
        IAiKeyProtector keyProtector, IAiClient aiClient, AiAgentSettings settings)
    {
        _db = db;
        _auth = auth;
        _usage = usage;
        _keyProtector = keyProtector;
        _aiClient = aiClient;
        _settings = settings;
    }

    private static Result<AiSuggestionDto> Fail(string message, string code) => AiRunHelpers.Fail<AiSuggestionDto>(message, code);

    public async Task<Result<AiSuggestionDto>> Handle(RunChapterRecapCommand cmd, CancellationToken ct)
    {
        var series = await _db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == cmd.SeriesId, ct);
        if (series is null) return Fail("Series này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);
        var role = await _auth.GetSeriesMemberRoleAsync(cmd.UserId, series.Id, ct);
        if (role is null || !AiWorkflowPolicy.CopilotRoles(Task).Contains(role.Value))
            return Fail("Chỉ Writer của Series được yêu cầu bản tóm tắt nháp.", ResultErrorCodes.Forbidden);

        var chapter = await _db.Chapters.AsNoTracking().SingleOrDefaultAsync(c =>
            c.Id == cmd.ChapterId && c.SeriesId == series.Id && c.Status != ChapterStatus.Archived, ct);
        if (chapter == null) return Fail("Chapter not found.", ResultErrorCodes.NotFound);
        if (chapter.ScriptStatus != ScriptStatus.Frozen || chapter.FrozenScriptVersionId == null)
            return Fail("The chapter requires a Frozen script version.", ResultErrorCodes.Conflict);
        var context = await _db.ScriptVersions.Where(v => v.Id == chapter.FrozenScriptVersionId && v.ChapterId == chapter.Id)
            .Select(v => v.RowsJson).SingleOrDefaultAsync(ct);
        if (context == null) return Fail("Frozen script version is unavailable.", ResultErrorCodes.Conflict);
        var gate = await CopilotGate.ResolveAsync(_db, _usage, _settings, _keyProtector, series.WorkspaceId, series.Id, cmd.UserId, $"AiAgents.Copilot.{Task}", ct);
        if (!gate.IsSuccess) return Fail(gate.ErrorMessage!, gate.ErrorCode!);
        var p = gate.Value!;

        var run = AiWorkflowRun.Create(series.WorkspaceId, series.Id, chapter.Id, cmd.UserId, p.Provider, p.Model,
            Task, series.ReadingDirection, 0,
            chapter.VersionVector, null, context, "[]", AiWorkflowType.Copilot);
        run.HoldReservation(p.ReservedTokens);
        _db.AiWorkflowRuns.Add(run);
        await _db.SaveChangesAsync(ct);

        var apiKey = CopilotGate.ApiKey(_keyProtector, p);
        if (apiKey is "")
        {
            if (run.ReservedTokens > 0)
                await _usage.ReleaseReservedTokensAsync(run.WorkspaceId, run.TakeReservation(), CancellationToken.None, run.CreatedAt);
            run.MarkFailed(ResultErrorCodes.AiUnavailable, "Studio chưa có API key dùng được. Admin hãy nhập key ở mục Cấu hình AI.");
            AiRunHelpers.NotifyRequesterOfFinish(_db, run);
            await _db.SaveChangesAsync(ct);
            return Fail("Studio chưa có API key dùng được. Admin hãy nhập key ở mục Cấu hình AI.", ResultErrorCodes.AiUnavailable);
        }

        CopilotResponse response;
        try
        {
            response = await _aiClient.RunCopilotAsync(
                new CopilotRequest(Task, p.Provider, p.Model, apiKey, null, [], null, null, RecapRows: context, AccountId: p.AccountId, Fallback: p.Fallback), ct);
        }
        catch (OperationCanceledException)
        {
            if (run.ReservedTokens > 0)
                await _usage.ReleaseReservedTokensAsync(run.WorkspaceId, run.TakeReservation(), CancellationToken.None, run.CreatedAt);
            run.MarkFailed("RUN_TIMEOUT", "Yêu cầu Copilot bị huỷ hoặc quá thời gian.");
            await _db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        if (response.Succeeded && response.Text?.Trim() is not { Length: > 0 and <= 2000 })
            response = response with { Succeeded = false, ErrorCode = "INVALID_OUTPUT", ErrorMessage = "Invalid recap length." };
        var payload = response.Succeeded ? new { text = response.Text!.Trim() } : null;
        var step = await CopilotGate.RecordStepAsync(_db, _usage, _settings, run, AiAgentType.Writer, p, Task, response,
            new { task = Task, timeoutSeconds = _settings.CopilotTimeoutSeconds },
            new { chapterId = chapter.Id, version = chapter.FrozenScriptVersionId },
            payload is null ? null : AiJson.Serialize(payload), cmd.UserId, ct);
        if (payload is null)
        {
            run.MarkFailed(response.ErrorCode ?? ResultErrorCodes.AiUnavailable, response.ErrorMessage);
            AiRunHelpers.NotifyRequesterOfFinish(_db, run);
            await _db.SaveChangesAsync(ct);
            return Fail(response.ErrorMessage ?? "AI không trả được kết quả.", CopilotGate.FailureCode(response));
        }

        var json = AiJson.Serialize(payload);
        var suggestion = AiSuggestion.Create(run.Id, step.Id, series.WorkspaceId, series.Id, chapter.Id,
            AiSuggestionKind.ChapterRecap, json, AiContentValidator.Sha256(json), "Tóm tắt chương",
            chapter.VersionVector, null, "[]", null, false);
        _db.AiSuggestions.Add(suggestion);
        run.MarkCompleted();
        AiRunHelpers.NotifyRequesterOfFinish(_db, run);
        await _db.SaveChangesAsync(ct);
        return Result<AiSuggestionDto>.Success(AiRunHelpers.ToDto(suggestion, [], role) with { IsFallbackUsed = response.IsFallbackUsed });
    }
}
