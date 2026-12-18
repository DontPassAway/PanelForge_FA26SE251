using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Features.SeriesMembers.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Chapters.Common;

/// <summary>Bước chuyển trạng thái "gửi duyệt kịch bản" (Draft → InReview) dùng chung cho SubmitScript và SubmitChapterScript.</summary>
internal static class ScriptSubmitRules
{
    /// <summary>Đánh dấu chương và phiên bản đã gửi, báo Editor và Producer. Chỉ thêm vào DbContext; người gọi SaveChanges. Trả lỗi 409 hoặc null.</summary>
    public static async Task<string?> ApplySubmitAsync(
        IPanelForgeDbContext db, Chapter chapter, ScriptVersion version, Guid userId, Guid workspaceId, CancellationToken ct,
        bool notify = true)
    {
        var isResubmit = chapter.LastSubmittedVersionId is not null;
        try
        {
            chapter.SubmitScript(userId, version.Id);
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
        version.MarkSubmitted(userId);
        chapter.UpdatedBy = userId.ToString();

        // D2: đóng băng phiên bản Bible chương đang dùng lúc gửi; Gate 1 so lại để chặn chuỗi kế thừa đổi sau khi Editor đọc
        db.SubmittedScriptManifests.Add(await SubmittedScriptManifestBuilder.CreateAsync(db, chapter.Id, version, userId, ct));

        if (!notify) return null;
        // D10: Editor của Series + Producer của Studio
        var recipients = (await SeriesRoles.UserIdsWithRoleAsync(db, workspaceId, chapter.SeriesId, WorkspaceRole.Editor, ct))
            .Concat(await SeriesRoles.StudioProducerIdsAsync(db, workspaceId, ct))
            .Where(id => id != userId).Distinct().ToList();
        // MK-5: một nút Gửi duyệt, nhưng lần gửi lại báo khác để người duyệt biết có bản mới
        var (title, message) = isResubmit
            ? ($"Writer đã cập nhật bản gửi duyệt Chương {chapter.ChapterNumber:0.##}",
                $"Writer đã gửi lại kịch bản Chương {chapter.ChapterNumber:0.##}. Editor xem bản mới để góp ý; Producer bấm Bắt đầu sản xuất khi sẵn sàng.")
            : ($"Kịch bản Chương {chapter.ChapterNumber:0.##} chờ duyệt",
                $"Writer đã gửi duyệt kịch bản Chương {chapter.ChapterNumber:0.##}. Editor góp ý theo dòng; Producer bấm Bắt đầu sản xuất khi sẵn sàng.");
        foreach (var recipientId in recipients)
            await ScriptNotifications.AddOrRefreshAsync(
                db, recipientId, NotificationType.AssignmentSubmitted, chapter.Id, title, message, ct);
        return null;
    }
}
