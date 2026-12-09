using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Assignments.Common;

/// <summary>Nội dung thông báo cho yêu cầu sửa (UC-14, BR-14). Handler thêm vào DbContext cùng lần Save với ChangeRequest.</summary>
internal static class AssignmentNotifications
{
    public static Notification ChangeRequestResolved(ChangeRequest cr) => Notification.Create(
        cr.CreatedByUserId, NotificationType.ChangeRequestResolved, "Yêu cầu sửa đã được báo xong, chờ xác minh",
        cr.ResolutionNote ?? cr.Description, cr.WorkItemId, cr.ChapterId);

    public static Notification ChangeRequestReopened(ChangeRequest cr) => Notification.Create(
        cr.ResponsibleUserId, NotificationType.ChangeRequestReopened, "Yêu cầu sửa bị mở lại, chưa đạt",
        cr.ReviewerComment ?? cr.Description, cr.WorkItemId, cr.ChapterId);

    public static Notification ChangeRequestDueSoon(ChangeRequest cr) => Notification.Create(
        cr.ResponsibleUserId, NotificationType.ChangeRequestDueSoon, "Yêu cầu sửa sắp đến hạn", DescribeChangeRequest(cr), cr.WorkItemId, cr.ChapterId);

    public static Notification ChangeRequestOverdue(ChangeRequest cr) => Notification.Create(
        cr.ResponsibleUserId, NotificationType.ChangeRequestOverdue, "Yêu cầu sửa đã quá hạn", DescribeChangeRequest(cr), cr.WorkItemId, cr.ChapterId);

    private static string DescribeChangeRequest(ChangeRequest cr)
    {
        var brief = cr.Description.Length > 200 ? cr.Description[..200] + "…" : cr.Description;
        return cr.DueDate is { } due ? $"{brief} (hạn {due:yyyy-MM-dd HH:mm} UTC)" : brief;
    }
}
