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

        var glossary = await TranslationGlossaryRules.LoadAsync(_db, chapter.SeriesId, lang, ct);
        var pageRows = await _db.Pages.AsNoTracking().Where(p => p.ChapterId == q.ChapterId && !p.IsDeleted)
            .OrderBy(p => p.PageNumber).Select(p => p.Id).ToListAsync(ct);

        // Sửa được một trang khi ấn bản còn sửa được và người gọi là người dịch của trang đó (người được chia trang hoặc phụ trách chính).
        var editable = (await EditionWorkGuard.ForEditableEditionAsync(_db, q.ChapterId, lang, ct)) is { IsSuccess: true } guard
            ? (await EditionWorkGuard.PageTranslatorsAsync(_db, guard.Value!.Edition, pageRows, ct))
                .Where(kv => kv.Value == q.UserId).Select(kv => kv.Key).ToHashSet()
            : new HashSet<Guid>();
        var locks = await EditionWorkGuard.PageTranslationLocksAsync(_db, chapter, pageRows, ct);
        var canEdit = editable.Any(id => locks[id] is null);

        var pageAggs = await _pages.GetManyAsync(pageRows, ct);

        // IMP-8.5: bóng Editor yêu cầu sửa còn mở, để màn dịch tô sáng và cho nhảy tới từng bóng.
        var requestRows = await _db.EditionBalloonChangeRequests.AsNoTracking()
            .Where(r => r.EditionId == edition.Id && r.ResolvedAt == null)
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(ct);
        var requesterIds = requestRows.Select(r => r.RequestedByUserId).Distinct().ToList();
        var requesterNames = await _db.Users.AsNoTracking()
            .Where(u => requesterIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var openRequests = requestRows
            .Select(r => new EditionBalloonChangeRequestDto(r.Id, r.PageId, r.ElementId, r.SourceElementId, r.Comment,
                r.RequestedByUserId, requesterNames.GetValueOrDefault(r.RequestedByUserId), r.CreatedAt))
            .ToLookup(d => d.PageId);

        var pages = new List<TranslationWorkspacePageDto>();
        foreach (var pageId in pageRows)
        {
            if (!pageAggs.TryGetValue(pageId, out var page) || page.IsDeleted) continue;

            var sources = page.Elements.Values
                .Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
                .OrderBy(e => e.ZIndex).ToList();
            var realLayer = page.ActiveTranslationLayer(lang).OrderBy(e => e.ZIndex).ToList();

            List<TranslationElementDto> layerDtos;
            List<Guid> uncoveredSourceIds;

            if (realLayer.Count > 0)
            {
                layerDtos = realLayer.Select(e => EditionWorkGuard.ToDto(page, e)).ToList();
                var covered = realLayer.Where(e => e.SourceElementId.HasValue).Select(e => e.SourceElementId!.Value).ToHashSet();
                uncoveredSourceIds = sources.Where(e => !covered.Contains(e.ElementId)).Select(e => e.ElementId).ToList();
            }
            else
            {
                // Chiếu lớp ảo từ bóng gốc trước khi tạo lớp riêng, kể cả khi trang chỉ đọc.
                // với SourceText = chữ gốc hiện tại, không ghi event Marten.
                // Lớp ảo dùng khoá tất định: ElementId = SourceElementId (id bóng gốc).
                layerDtos = sources.Select(e =>
                {
                    e.Texts.TryGetValue(lang, out var legacy);
                    var text = !string.IsNullOrWhiteSpace(legacy) ? legacy.Trim() : null;
                    var sourceText = e.RenderedText ?? e.Content;
                    return new TranslationElementDto(
                        ElementId: e.ElementId,
                        SourceElementId: e.ElementId,
                        ElementType: e.ElementType,
                        X: e.X,
                        Y: e.Y,
                        Width: e.Width,
                        Height: e.Height,
                        Rotation: e.Rotation,
                        ZIndex: e.ZIndex,
                        Text: text,
                        Style: e.Style,
                        ScriptLineId: e.ScriptLineId,
                        SourceText: sourceText,
                        IsSourceChanged: false,
                        OverflowAckReason: null,
                        Version: 0,
                        Disposition: text is null ? TranslationDisposition.Pending : TranslationDisposition.Translated
                    );
                }).ToList();

                uncoveredSourceIds = [];
            }

            pages.Add(new TranslationWorkspacePageDto(
                page.Id, page.PageNumber, page.WidthPx, page.HeightPx,
                sources.Select(e => new TranslationSourceElementDto(e.ElementId, e.ElementType, e.X, e.Y, e.Width, e.Height,
                    e.Rotation, e.ZIndex, e.RenderedText ?? e.Content, e.Style, e.ScriptLineId, e.SpeakerId)).ToList(),
                layerDtos,
                // Tràn chữ (BR-20) + dùng sai tên trong Series Bible (TASK-401); cả hai chỉ cảnh báo
                [.. EditionWorkGuard.LayerWarnings(page, lang, chapter.Series.ReadingDirection),
                    .. TranslationGlossaryRules.Evaluate(realLayer, glossary)],
                uncoveredSourceIds,
                editable.Contains(page.Id) && locks[page.Id] is null,
                locks[page.Id],
                openRequests[page.Id].ToList()));
        }

        var strategy = await _db.SeriesTranslationConfigs.AsNoTracking()
            .Where(c => c.SeriesId == chapter.SeriesId).Select(c => c.Strategy).SingleOrDefaultAsync(ct);
        return Result<TranslationWorkspaceDto>.Success(new TranslationWorkspaceDto(
            ChapterEditionMapping.ToDto(edition, originalLanguage: chapter.Series.OriginalLanguage),
            chapter.Series.OriginalLanguage, canEdit, pages, strategy));
    }
}
