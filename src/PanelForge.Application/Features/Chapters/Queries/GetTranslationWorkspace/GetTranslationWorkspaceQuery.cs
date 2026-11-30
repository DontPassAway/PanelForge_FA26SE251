using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Queries.GetTranslationWorkspace;

/// <summary>
/// BR-34: dữ liệu màn dịch tối giản và màn thẩm định của một ấn bản dịch: từng trang có bóng gốc (chỉ đọc, làm bảng dịch),
/// lớp bóng bản dịch và cảnh báo tràn chữ. <c>CanEdit</c> cho biết người gọi có sửa được lớp bản dịch lúc này không.
/// </summary>
public sealed record GetTranslationWorkspaceQuery(Guid ChapterId, string LanguageCode, Guid UserId)
    : IRequest<Result<TranslationWorkspaceDto>>;

public sealed class GetTranslationWorkspaceQueryHandler
    : IRequestHandler<GetTranslationWorkspaceQuery, Result<TranslationWorkspaceDto>>
{
    private readonly IPanelForgeDbContext _db;
    private readonly IPageRepository _pages;

    public GetTranslationWorkspaceQueryHandler(IPanelForgeDbContext db, IPageRepository pages)
    {
        _db = db;
        _pages = pages;
    }

    public async Task<Result<TranslationWorkspaceDto>> Handle(GetTranslationWorkspaceQuery q, CancellationToken ct)
    {
        var chapter = await _db.Chapters.AsNoTracking().Include(c => c.Series).FirstOrDefaultAsync(c => c.Id == q.ChapterId, ct);
        if (chapter is null)
            return Result<TranslationWorkspaceDto>.Failure($"Chương {q.ChapterId} không tồn tại.", ResultErrorCodes.NotFound);

        var lang = ContentLanguages.Normalize(q.LanguageCode);
        if (string.IsNullOrWhiteSpace(q.LanguageCode) || lang is null
            || lang.Equals(chapter.Series.OriginalLanguage, StringComparison.OrdinalIgnoreCase))
            return Result<TranslationWorkspaceDto>.Failure(
                $"Ngôn ngữ '{q.LanguageCode}' không phải ngôn ngữ dịch của Series.", ResultErrorCodes.Validation);

        var edition = await _db.ChapterEditions.AsNoTracking()
                          .Include(e => e.TranslatorUser).Include(e => e.AssigneeUser)
                          .FirstOrDefaultAsync(e => e.ChapterId == q.ChapterId && e.LanguageCode == lang, ct)
                      ?? ChapterEdition.Create(q.ChapterId, lang); // chưa có hàng: trả trạng thái "chưa mở", không lưu

        var canEdit = (await EditionWorkGuard.ForWriteAsync(_db, q.ChapterId, lang, q.UserId, ct)).IsSuccess;

        var glossary = await TranslationGlossaryRules.LoadAsync(_db, chapter.SeriesId, lang, ct);
        var pageRows = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == q.ChapterId)
            .OrderBy(p => p.PageNumber).Select(p => p.Id).ToListAsync(ct);
        var pages = new List<TranslationWorkspacePageDto>();
        foreach (var pageId in pageRows)
        {
            var page = await _pages.GetAsync(pageId, ct);
            if (page is null || page.IsDeleted) continue;

            var sources = page.Elements.Values
                .Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
                .OrderBy(e => e.ZIndex).ToList();
            var layer = page.ActiveTranslationLayer(lang).OrderBy(e => e.ZIndex).ToList();
            var covered = layer.Where(e => e.SourceElementId.HasValue).Select(e => e.SourceElementId!.Value).ToHashSet();

            pages.Add(new TranslationWorkspacePageDto(
                page.Id, page.PageNumber, page.WidthPx, page.HeightPx,
                sources.Select(e => new TranslationSourceElementDto(e.ElementId, e.ElementType, e.X, e.Y, e.Width, e.Height,
                    e.Rotation, e.ZIndex, e.RenderedText ?? e.Content, e.Style, e.ScriptLineId, e.SpeakerId)).ToList(),
                layer.Select(e => EditionWorkGuard.ToDto(page, e)).ToList(),
                // Tràn chữ (BR-20) + dùng sai tên trong Series Bible (TASK-401); cả hai chỉ cảnh báo
                [.. EditionWorkGuard.LayerWarnings(page, lang, chapter.Series.ReadingDirection),
                    .. TranslationGlossaryRules.Evaluate(layer, glossary)],
                sources.Where(e => !covered.Contains(e.ElementId)).Select(e => e.ElementId).ToList()));
        }

        return Result<TranslationWorkspaceDto>.Success(new TranslationWorkspaceDto(
            ChapterEditionMapping.ToDto(edition), chapter.Series.OriginalLanguage, canEdit, pages));
    }
}
