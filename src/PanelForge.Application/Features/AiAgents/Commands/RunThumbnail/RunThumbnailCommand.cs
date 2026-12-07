using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Application.Features.AiImages.Common;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.Assignments.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Bible.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.AiAgents.Commands.RunThumbnail;

/// <summary>
/// Endpoint Artist Thumbnail đã ngừng theo Q45. Mọi lời gọi đều bị từ chối trước khi ghi DB hoặc gọi dịch vụ AI;
/// ảnh AI chỉ do Editor sinh trong AI Studio.
/// </summary>
public sealed record RunThumbnailCommand(Guid SeriesId, Guid PanelId, Guid UserId, string? Instruction)
    : IRequest<Result<AiSuggestionDto>>;

public sealed class RunThumbnailCommandHandler : IRequestHandler<RunThumbnailCommand, Result<AiSuggestionDto>>
{
    public Task<Result<AiSuggestionDto>> Handle(RunThumbnailCommand cmd, CancellationToken ct) =>
        Task.FromResult(AiRunHelpers.Fail<AiSuggestionDto>(
            "Sinh thumbnail cho Artist đã gỡ (Q45); ảnh AI do Editor sinh ở AI Studio.", ResultErrorCodes.Forbidden));
}

/// <summary>Luật dùng chung cho sinh thumbnail và Accept thumbnail.</summary>
internal static class ThumbnailRules
{
    /// <summary>Chèn phong cách truyện tranh khi prompt chưa có (prompt Artist v2 đã tự mở đầu bằng phong cách nên không bị lặp).</summary>
    public static string WithStyle(string prompt, string? stylePrefix) =>
        string.IsNullOrWhiteSpace(stylePrefix)
        || prompt.Contains("manga", StringComparison.OrdinalIgnoreCase)
        || prompt.Contains("comic", StringComparison.OrdinalIgnoreCase)
        || prompt.Contains("webtoon", StringComparison.OrdinalIgnoreCase)
            ? prompt
            : $"{stylePrefix.Trim()} {prompt}";

    public static (string? Provider, string Model) ResolveProvider(AiAgentSettings s) =>
        s.ImageProvider.Equals(ImageProviders.Gemini, StringComparison.OrdinalIgnoreCase) ? (ImageProviders.Gemini, s.GeminiImageModel)
        : s.ImageProvider.Equals(ImageProviders.Cloudflare, StringComparison.OrdinalIgnoreCase) ? (ImageProviders.Cloudflare, s.CloudflareImageModel)
        : (null, "");

    /// <summary>
    /// Stage mà user đang giữ ô InProgress/ReworkRequired trên trang của panel này (cùng phạm vi với UploadArtwork).
    /// <paramref name="stageId"/> khác null = chỉ chấp nhận đúng stage đó (khi Accept).
    /// </summary>
    public static async Task<Guid?> HeldStageAsync(IPanelForgeDbContext db, Guid userId, Guid chapterId, Guid pageId, Guid panelId,
        Guid? stageId, CancellationToken ct)
    {
        // Quyền theo ô (trang × công đoạn), cùng luật tải artwork; ô có đầu vào lỗi thời không được gắn ảnh.
        // Chương chưa có lưới thì chưa ai giữ việc.
        if (await WorkScopeGuard.UsesGridAsync(db, chapterId, ct))
            return await (from t in db.StageTasks.AsNoTracking()
                          join l in db.StageTaskLots.AsNoTracking() on t.LotId equals (Guid?)l.Id
                          where t.ChapterId == chapterId && t.PageId == pageId && l.AssigneeUserId == userId && !t.IsInputOutdated
                                && (t.Status == StageTaskStatus.InProgress || t.Status == StageTaskStatus.ReworkRequired)
                                && (stageId == null || t.PipelineStageId == stageId)
                          select (Guid?)t.PipelineStageId).FirstOrDefaultAsync(ct);

        return null;
    }

    /// <summary>Stage chưa giao cho ai ở phần này: Producer mới được gắn ảnh, cùng luật tải artwork.</summary>
    public static async Task<bool> IsUnassignedAsync(IPanelForgeDbContext db, Guid chapterId, Guid pageId, Guid panelId, Guid stageId, CancellationToken ct)
    {
        if (await WorkScopeGuard.UsesGridAsync(db, chapterId, ct))
            return !await db.StageTasks.AsNoTracking().AnyAsync(t => t.ChapterId == chapterId && t.PageId == pageId
                && t.PipelineStageId == stageId && t.LotId != null && t.Status != StageTaskStatus.Cancelled, ct);

        return true;
    }
}
