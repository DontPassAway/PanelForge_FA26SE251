using PanelForge.Application.Features.AiConfig.Common;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiAgents.Common;

/// <summary>Tuyến Chữ cho một lượt Copilot. Provider/Model là API chính; API trả lời thật nằm trong CopilotResponse.</summary>
internal sealed record CopilotProvider(ResolvedAiRoute Route, WorkspaceAiConfig Config, long ReservedTokens = 0)
{
    public string Provider => Route.Primary.Provider;
    public string Model => Route.Primary.TextModel;
    public string? ApiKey => Route.Primary.ApiKey;
    public string? AccountId => Route.Primary.AccountId;
    public AiEndpoint? Fallback => Route.Fallback?.TextEndpoint();

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Route = {Route}");
        return true;
    }
}

/// <summary>
/// Phần dùng chung của mọi task Copilot sync: AI bật + quota Workspace + model được phép, giới hạn lượt/phút theo Series,
/// giải mã key, và ghi step + usage sau khi gọi. Guard nghiệp vụ riêng (vai trò, đối tượng thuộc Series, BR-12) nằm ở từng handler.
/// </summary>
internal static class CopilotGate
{
    public static async Task<Result<CopilotProvider>> ResolveAsync(
        IPanelForgeDbContext db, IAiUsageService usage, AiAgentSettings settings, IAiKeyProtector protector,
        Guid workspaceId, Guid seriesId, Guid userId, string feature, CancellationToken ct)
    {
        var config = await db.WorkspaceAiConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.WorkspaceId == workspaceId, ct);
        if (config is null)
            return Result<CopilotProvider>.Failure("Studio chưa có cấu hình AI.", ResultErrorCodes.AiDisabled);

        if (await db.Series.AsNoTracking().AnyAsync(s => s.Id == seriesId && !s.AiEnabled, ct))
            return Result<CopilotProvider>.Failure(AiWorkflowFacts.SeriesAiOffMessage, ResultErrorCodes.AiDisabled);

        var availability = await usage.CheckAvailabilityAsync(workspaceId, ct);
        if (!availability.IsAvailable)
        {
            await usage.RecordAsync(new AiUsageEntry(workspaceId, feature, availability.BlockedReason!.Value,
                ErrorMessage: availability.Message, UserId: userId), ct);
            return Result<CopilotProvider>.Failure(availability.Message ?? "AI không khả dụng.",
                availability.BlockedReason == AiUsageStatus.QuotaExceeded ? ResultErrorCodes.AiQuotaExceeded : ResultErrorCodes.AiDisabled);
        }
        var route = await AiRoutes.ResolveAsync(db, protector, AiCapability.Text, ct);
        if (!route.IsSuccess)
            return Result<CopilotProvider>.Failure(route.ErrorMessage!, route.ErrorCode);

        // ponytail: đếm trên DB nên 2 request song song có thể cùng lọt ở ngưỡng; đủ để chặn lạm dụng.
        var since = DateTime.UtcNow.AddMinutes(-1);
        var recent = await db.AiWorkflowRuns.AsNoTracking().CountAsync(
            r => r.SeriesId == seriesId && r.WorkflowType == AiWorkflowType.Copilot && r.CreatedAt >= since, ct);
        if (recent >= settings.CopilotCallsPerMinutePerSeries)
            return Result<CopilotProvider>.Failure(
                $"Series đã dùng {recent} lượt Copilot trong 1 phút qua (giới hạn {settings.CopilotCallsPerMinutePerSeries}). Thử lại sau ít giây.",
                ResultErrorCodes.AiQuotaExceeded);

        // OPS-03/OPS-24: giữ chỗ token và đếm lượt sau cùng, khi mọi cổng khác đã qua, để lượt bị từ chối không tốn gì
        var reserved = settings.CopilotReservedTokens;
        var started = await usage.TryStartRequestAsync(workspaceId, reserved, ct);
        if (!started.IsAvailable)
        {
            await usage.RecordAsync(new AiUsageEntry(workspaceId, feature, started.BlockedReason!.Value,
                ErrorMessage: started.Message, UserId: userId), ct);
            return Result<CopilotProvider>.Failure(started.Message!, ResultErrorCodes.AiQuotaExceeded);
        }

        return Result<CopilotProvider>.Success(new CopilotProvider(route.Value!, config, reserved));
    }

    /// <summary>Key chỉ giải mã trong bộ nhớ cho lần gọi này; rỗng = Studio chưa có key dùng được.</summary>
    public static string ApiKey(IAiKeyProtector protector, CopilotProvider p) => p.ApiKey ?? "";

    /// <summary>
    /// Ghi step (provenance BR-10) + usage cho một lần gọi Copilot; chưa SaveChanges. <paramref name="stepIndex"/> tăng dần khi một run
    /// gọi nhiều lần (model dự phòng), vì (run_id, step_index) là unique.
    /// </summary>
    public static Task<AiAgentStep> RecordStepAsync(
        IPanelForgeDbContext db, IAiUsageService usage, AiAgentSettings settings, AiWorkflowRun run, AiAgentType agent,
        CopilotProvider p, string task, CopilotResponse response, object parameters, object input, string? outputJson,
        Guid userId, CancellationToken ct, int stepIndex = 1)
    {
        var answered = p.Route.Answered(response.IsFallbackUsed);
        return RecordAttemptAsync(db, usage, run, agent, answered, response.Model ?? answered.TextModel, AiCapability.Text,
            answered.IsRouteFallback, p.ReservedTokens, $"AiAgents.Copilot.{task}", task, response, parameters, input, outputJson,
            userId, ct, stepIndex);
    }

    /// <summary>Ghi step + usage cho một lần gọi trên đúng API đã nhận lượt (chữ hoặc ảnh); chưa SaveChanges.</summary>
    public static async Task<AiAgentStep> RecordAttemptAsync(
        IPanelForgeDbContext db, IAiUsageService usage, AiWorkflowRun run, AiAgentType agent, ResolvedAiCredential answered,
        string model, AiCapability capability, bool isFallback, long reservedWithoutRun, string feature, string task,
        CopilotResponse response, object parameters, object input, string? outputJson, Guid userId, CancellationToken ct,
        int stepIndex = 1, bool isFinalAttempt = true, bool chargeActualTokens = false)
    {
        var step = AiAgentStep.Create(run.Id, stepIndex, agent, 0, null,
            response.Succeeded ? AiStepStatus.Succeeded : AiStepStatus.Failed, answered.Provider, model,
            response.PromptVersion is { Length: > 0 } pv ? pv : task, response.PromptRef is { Length: > 0 } pr ? pr : task,
            AiJson.Serialize(parameters), AiJson.Serialize(input), outputJson,
            response.StartedAtUtc, response.CompletedAtUtc, response.PromptTokens, response.CompletionTokens,
            response.RepairAttempts, response.ErrorCode, response.ErrorMessage);
        db.AiAgentSteps.Add(step);

        if (AiAlerts.PrimaryRejected(response.ErrorCode, isFallback, response.PrimaryAuthFailed))
            await AiAlerts.PrimaryRejectedAsync(db, capability, ct);

        var reserved = !isFinalAttempt ? 0 : run.ReservedTokens > 0 ? run.TakeReservation() : reservedWithoutRun;
        var record = await usage.RecordAsync(new AiUsageEntry(run.WorkspaceId, feature,
            response.Succeeded ? AiUsageStatus.Succeeded
                : response.ErrorCode == ResultErrorCodes.AiUnavailable ? AiUsageStatus.ProviderUnavailable : AiUsageStatus.Failed,
            Model: model, PromptTokens: response.PromptTokens ?? 0, CompletionTokens: response.CompletionTokens ?? 0,
            ErrorMessage: response.ErrorMessage, DurationMs: step.DurationMs, UserId: userId, Provider: answered.Provider,
            ReservedTokens: reserved, CredentialId: answered.CredentialId, Capability: capability, IsFallback: isFallback,
            ChargeActualTokens: chargeActualTokens, ReservedAtUtc: run.CreatedAt), ct);
        step.LinkUsageRecord(record.Id);
        return step;
    }

    /// <summary>Lỗi kết nối sau khi đã thử cả API dự phòng → AI_PROVIDERS_UNAVAILABLE (plan 24).</summary>
    public static string FailureCode(CopilotResponse r) =>
        r.ErrorCode switch
        {
            ResultErrorCodes.AiUnavailable or "PROVIDER_UNAVAILABLE" or "PROVIDER_ERROR" or "PROVIDER_AUTH_FAILED" or "RUN_TIMEOUT"
                when r.IsFallbackUsed => ResultErrorCodes.AiProvidersUnavailable,
            ResultErrorCodes.AiUnavailable or "PROVIDER_UNAVAILABLE" or "PROVIDER_ERROR" or "RUN_TIMEOUT" => ResultErrorCodes.AiUnavailable,
            "INVALID_OUTPUT" => ResultErrorCodes.AiInvalidOutput, // lỗi của model, không phải dữ liệu người dùng nhập
            _ => ResultErrorCodes.Validation
        };
}
