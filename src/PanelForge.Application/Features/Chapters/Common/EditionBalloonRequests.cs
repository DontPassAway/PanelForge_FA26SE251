using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>
/// IMP-8.5: kiểm tra các bóng Editor chỉ ra khi yêu cầu sửa ấn bản dịch (cả theo trang lẫn cả ấn bản):
/// ít nhất một bóng, mỗi bóng một nhận xét, đúng một id (bóng lớp dịch, hoặc bóng gốc chưa có bản dịch),
/// bóng thuộc trang được chỉ và trang thuộc chương; không chọn trùng. Lỗi nào cũng là 400.
/// </summary>
public static class EditionBalloonRequests
{
    public static async Task<Result<List<EditionBalloonChangeRequest>>> BuildAsync(
        IPageRepository pages, IReadOnlyList<EditionBalloonRequestItem>? items, IReadOnlyCollection<Guid> allowedPageIds,
        Guid editionId, Guid chapterId, string lang, Guid requesterId, CancellationToken ct)
    {
        static Result<List<EditionBalloonChangeRequest>> Invalid(string msg) =>
            Result<List<EditionBalloonChangeRequest>>.Failure(msg, ResultErrorCodes.Validation);

        if (items is null || items.Count == 0)
            return Invalid("Yêu cầu sửa bản dịch phải chọn ít nhất một bóng cần sửa.");

        foreach (var item in items)
        {
            if (item.ElementId.HasValue == item.SourceElementId.HasValue)
                return Invalid("Mỗi bóng cần sửa phải có đúng một trong elementId (bóng bản dịch) hoặc sourceElementId (bóng gốc chưa dịch).");
            if (string.IsNullOrWhiteSpace(item.Comment))
                return Invalid("Mỗi bóng cần sửa phải có nhận xét riêng.");
            if (!allowedPageIds.Contains(item.PageId))
                return Invalid($"Trang {item.PageId} không thuộc phạm vi yêu cầu sửa này.");
        }

        if (items.GroupBy(i => (i.PageId, i.ElementId, i.SourceElementId)).Any(g => g.Count() > 1))
            return Invalid("Một bóng chỉ được chọn một lần trong yêu cầu sửa.");

        var pageAggs = await pages.GetManyAsync(items.Select(i => i.PageId).Distinct().ToList(), ct);
        var result = new List<EditionBalloonChangeRequest>();
        foreach (var item in items)
        {
            if (!pageAggs.TryGetValue(item.PageId, out var page) || page.IsDeleted)
                return Invalid($"Không đọc được dữ liệu trang {item.PageId}.");

            var sources = page.Elements.Values
                .Where(e => !e.IsRemoved && Page.TextElementTypes.Contains(e.ElementType))
                .Select(e => e.ElementId).ToHashSet();
            var layer = page.ActiveTranslationLayer(lang);

            if (item.ElementId is { } elementId)
            {
                // Trang chưa có lớp riêng thì lớp ảo dùng id bóng gốc làm id bóng bản dịch.
                var onLayer = layer.Count > 0 ? layer.Any(e => e.ElementId == elementId) : sources.Contains(elementId);
                if (!onLayer)
                    return Invalid($"Bóng {elementId} không thuộc lớp bản dịch '{lang}' của trang.");
            }
            else
            {
                var sourceId = item.SourceElementId!.Value;
                if (!sources.Contains(sourceId))
                    return Invalid($"Bóng gốc {sourceId} không thuộc trang.");
                if (layer.Any(e => e.SourceElementId == sourceId))
                    return Invalid($"Bóng gốc {sourceId} đã có bản dịch; hãy chọn bóng trên lớp bản dịch.");
            }

            result.Add(EditionBalloonChangeRequest.Create(
                editionId, chapterId, item.PageId, lang, item.ElementId, item.SourceElementId, item.Comment!, requesterId));
        }

        return Result<List<EditionBalloonChangeRequest>>.Success(result);
    }

    /// <summary>Nhận xét lưu lên trang: nhận xét chung nếu có, không thì gộp nhận xét từng bóng.</summary>
    public static string PageNote(string? overall, IEnumerable<EditionBalloonChangeRequest> pageRequests) =>
        string.IsNullOrWhiteSpace(overall) ? string.Join("\n", pageRequests.Select(r => r.Comment)) : overall.Trim();
}
