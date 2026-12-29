using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Commands.Editions;

/// <summary>
/// BR-34: người được giao (hoặc Producer) thêm (<see cref="ElementId"/> null) hoặc sửa một bóng trên lớp bản dịch của trang.
/// Tranh và bóng gốc không đổi. BR-11: <see cref="ExpectedVersion"/> chặn ghi đè bóng người khác vừa sửa.
/// </summary>
public sealed record UpsertTranslationElementCommand(
    Guid PageId, string LanguageCode, Guid? ElementId, string ElementType,
    double X, double Y, double Width, double Height, double Rotation, int ZIndex,
    string? Text, TextStyle? Style, string? OverflowAckReason, int? ExpectedVersion, Guid UserId,
    TranslationDisposition? Disposition = null, string? DispositionReason = null, string? AcceptanceToken = null,
    string? Gloss = null, double? GlossX = null, double? GlossY = null)
    : IRequest<Result<TranslationElementDto>>;

public sealed class UpsertTranslationElementCommandHandler
    : IRequestHandler<UpsertTranslationElementCommand, Result<TranslationElementDto>>
{
    private const int MaxTextLength = 2000;

    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;
    private readonly ITranslationSuggestionTokens? _suggestionTokens;

    public UpsertTranslationElementCommandHandler(
        IPanelForgeDbContext db, IPageRepository pages, ITranslationSuggestionTokens? suggestionTokens = null)
    {
        _db = db;
        _pages = pages;
        _suggestionTokens = suggestionTokens;
    }

    public async Task<Result<TranslationElementDto>> Handle(UpsertTranslationElementCommand cmd, CancellationToken ct)
    {
        static Result<TranslationElementDto> Fail(string msg, string? code) => Result<TranslationElementDto>.Failure(msg, code);

        if (cmd.Text is { Length: > MaxTextLength })
            return Fail($"Chữ dịch vượt quá {MaxTextLength} ký tự.", ResultErrorCodes.Validation);

        var page = await _pages.GetAsync(cmd.PageId, ct);
        if (page is null || page.IsDeleted)
            return Fail("Trang này không tồn tại hoặc đã bị xoá.", ResultErrorCodes.NotFound);

        var guard = await EditionWorkGuard.ForWriteAsync(_db, page.ChapterId, cmd.LanguageCode, page.Id, cmd.UserId, ct);
        if (!guard.IsSuccess) return Fail(guard.ErrorMessage!, guard.ErrorCode);
        var (chapter, _, lang, edition) = guard.Value!;

        // Quyết định 13: Lớp dịch chỉ cho phép thao tác bóng thoại/chữ, không cho đổi loại element khác
        if (!Page.TextElementTypes.Contains(cmd.ElementType))
            return Fail($"Lớp bản dịch chỉ cho phép bóng thoại/chữ. Loại '{cmd.ElementType}' không hợp lệ.", ResultErrorCodes.Validation);

        if (cmd.ElementId is { } targetId)
        {
            if (page.TranslationLayers.TryGetValue(lang, out var layer) && layer.TryGetValue(targetId, out var curr))
            {
                if (!Page.TextElementTypes.Contains(curr.ElementType))
                    return Fail("Bản dịch chỉ sửa được bóng thoại và chữ, không sửa được đối tượng này.", ResultErrorCodes.Validation);
                if (curr.ElementType != cmd.ElementType)
                    return Fail($"Không được phép đổi loại element '{curr.ElementType}' thành '{cmd.ElementType}' trên lớp bản dịch.", ResultErrorCodes.Validation);
            }
            else if (page.Elements.TryGetValue(targetId, out var baseEl))
            {
                if (!Page.TextElementTypes.Contains(baseEl.ElementType))
                    return Fail("Bản dịch chỉ sửa được bóng thoại và chữ, không sửa được đối tượng này.", ResultErrorCodes.Validation);
                if (baseEl.ElementType != cmd.ElementType)
                    return Fail($"Không được phép đổi loại element '{baseEl.ElementType}' thành '{cmd.ElementType}' trên lớp bản dịch.", ResultErrorCodes.Validation);
            }
        }

        var review = await _db.PageTranslationReviews
            .FirstOrDefaultAsync(r => r.EditionId == edition.Id && r.PageId == page.Id, ct);
        if (review?.Status == Domain.Enums.PageTranslationStatus.Submitted)
            return Fail("Trang đã nộp và đang chờ thẩm định. Phải rút lại (Recall) trước khi chỉnh sửa.", ResultErrorCodes.Conflict);

        TranslationSuggestionTicket? ticket = null;
        var text = cmd.Text;
        var expectedVersion = cmd.ExpectedVersion;
        if (cmd.AcceptanceToken is { } token)
        {
            var role = await SeriesRoles.RoleOfAsync(_db, guard.Value!.WorkspaceId, chapter.SeriesId, cmd.UserId, ct);
            if (role != WorkspaceRole.Letterer && !(role == WorkspaceRole.Editor && EditionWorkGuard.IsAiSeries(chapter.Series)))
                return Fail("Chỉ Letterer được giao trang mới có thể chấp nhận gợi ý.", ResultErrorCodes.Forbidden);
            ticket = token.Length is > 0 and <= 32_768 ? _suggestionTokens?.Read(token) : null;
            if (ticket is null)
                return Fail("Gợi ý đã hết hạn hoặc không hợp lệ. Hãy tạo gợi ý mới.", ResultErrorCodes.Conflict);
            var target = page.ActiveTranslationLayer(lang).FirstOrDefault(e => e.SourceElementId == ticket.SourceId);
            // Vé cấp khi trang chưa có lớp dịch: câu chấp nhận đầu tiên rẽ nhánh cả trang, nên bóng dịch của các câu còn lại
            // xuất hiện sau vé. Bóng vừa rẽ nhánh, chưa ai ghi thì vé vẫn dùng được ("Dùng tất cả").
            if (ticket.TargetId is null && target is { Version: 1, Disposition: null, Gloss: null } && string.IsNullOrWhiteSpace(target.Content))
                ticket = ticket with { TargetId = target.ElementId, TargetVersion = target.Version };

            if (ticket.UserId != cmd.UserId || ticket.EditionId != edition.Id || ticket.PageId != page.Id
                || cmd.ElementId is null || (cmd.ElementId != ticket.SourceId && cmd.ElementId != ticket.TargetId))
                return Fail("Gợi ý không thuộc bóng dịch này.", ResultErrorCodes.Conflict);

            if (!page.Elements.TryGetValue(ticket.SourceId, out var source) || source.IsRemoved
                || source.Version != ticket.SourceVersion || target?.ElementId != ticket.TargetId
                || target?.Version != ticket.TargetVersion
                || (cmd.ExpectedVersion is { } sentVersion && sentVersion != ticket.TargetVersion))
                return Fail("Bóng gốc hoặc bản dịch đã thay đổi. Hãy tải trang và tạo gợi ý mới.", ResultErrorCodes.Conflict);
            text = cmd.Text?.Trim() ?? ticket.Text;
            if (string.IsNullOrWhiteSpace(text) || cmd.Disposition is not (null or TranslationDisposition.Translated))
                return Fail("Bản dịch đã chấp nhận cần có chữ và trạng thái Đã dịch.", ResultErrorCodes.Validation);
            expectedVersion = ticket.TargetVersion;
        }

        Guid elementId;
        try
        {
            // Khi chấp nhận gợi ý, rẽ nhánh và ghi bản dịch trong cùng một lần append có expected stream version.
            if (ticket is not null && !page.TranslationLayers.ContainsKey(lang))
                page.BranchTranslationLayer(lang, cmd.UserId);
            else if (ticket is null)
                page = await EditionWorkGuard.EnsurePageTranslationLayerAsync(_pages, page, lang, cmd.UserId, ct);
            if (cmd.ElementId is { } id) page.EnsureTranslationElementVersion(lang, id, expectedVersion);
            elementId = page.UpsertTranslationElement(lang, cmd.ElementId, cmd.ElementType,
                cmd.X, cmd.Y, cmd.Width, cmd.Height, cmd.Rotation, cmd.ZIndex, text, cmd.Style, cmd.OverflowAckReason,
                cmd.UserId, ticket is null ? cmd.Disposition : TranslationDisposition.Translated, cmd.DispositionReason,
                ticket?.Provider, ticket?.IsFallbackUsed, ticket is null ? null : text != ticket.Text,
                cmd.Gloss, cmd.GlossX, cmd.GlossY);
            if (page.UncommittedEvents.Count > 0) await _pages.SaveAsync(page, ct);
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message, ResultErrorCodes.Validation);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ConcurrentPageUpdateException)
        {
            return Fail(ex.Message, ex is ConcurrentPageUpdateException or CanvasEditException { Code: Page.ElementVersionConflictCode }
                ? ResultErrorCodes.StaleData : ResultErrorCodes.Conflict);
        }

        // Sau khi kiểm version và ghi Marten thành công: nếu trang đã duyệt thì mới hạ Approved và lưu EF
        if (review?.Status == Domain.Enums.PageTranslationStatus.Approved)
        {
            review.DemoteToInProgress("Người dịch chỉnh sửa lại bản dịch trên trang đã duyệt.");
            if (edition.Status == Domain.Enums.EditionStatus.EditorApproved)
            {
                edition.InvalidateEditorApproval();
            }
            await EditionWorkGuard.NotifyPageDemotedAsync(_db, chapter, chapter.Series.WorkspaceId, page.PageNumber, lang, cmd.UserId, ct);
            await _db.SaveChangesAsync(ct);
        }

        return Result<TranslationElementDto>.Success(EditionWorkGuard.ToDto(page, page.TranslationLayers[lang][elementId]));
    }
}
