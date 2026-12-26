using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Rules;

namespace PanelForge.Application.Features.SeriesWork.Common;

/// <summary>Người được giao bị luật xung đột chặn (plan 41 §3.3). Trả HTTP 409 mã <see cref="ResultErrorCodes.WorkConflict"/>.</summary>
public sealed record WorkConflict(Guid UserId, WorkType WorkType, string BlockedReason)
{
    public string Message => BlockedReason == WorkConflictRules.HoldsProductionWork
        ? "Người này đang giữ việc Vẽ, Chữ hoặc Dịch ở Series này nên chưa nhận việc Duyệt được."
        : "Người này đã nhận việc Duyệt ở Series này nên không nhận việc Vẽ, Chữ hoặc Dịch được nữa.";

    public Result<T> ToFailure<T>() =>
        Result<T>.Failure(Message, ResultErrorCodes.WorkConflict, new { blockedReason = BlockedReason, userId = UserId, workType = WorkType.ToString() });
}

/// <summary>
/// Lớp chặn lúc giao việc (SWS-D4/D5). Gọi ở mọi lệnh giao hoặc đổi người. Lớp chặn lúc duyệt (BR-06, 403 tự duyệt) giữ nguyên.
/// Việc đã giao trước đó không bị gỡ: chỉ kiểm khi giao mới.
/// </summary>
public static class WorkConflictValidator
{
    /// <summary>
    /// Kiểm các loại việc sắp giao cho một người trong cùng lần giao (giao một lúc Vẽ và Duyệt cũng bị chặn). Qua thì thêm dòng
    /// khe (không mặc định) cho loại việc chưa có, lưu cùng SaveChanges của handler.
    /// </summary>
    public static async Task<WorkConflict?> EnsureCanTakeAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, IReadOnlyCollection<WorkType> types, Guid assignedById, CancellationToken ct)
    {
        var requested = types.Distinct().ToList();
        if (requested.Count == 0) return null;
        var held = await SeriesCapabilities.HeldWorkTypesAsync(db, seriesId, userId, ct);
        var everReviewed = held.Contains(WorkType.Review) || await SeriesCapabilities.HasEverReviewedAsync(db, seriesId, userId, ct);
        foreach (var type in requested)
        {
            var others = requested.Where(t => t != type).ToHashSet();
            var heldWithOthers = held.Union(others).ToHashSet();
            if (WorkConflictRules.Check(heldWithOthers, everReviewed || others.Contains(WorkType.Review), type) is { } reason)
                return new WorkConflict(userId, type, reason);
        }
        await AddSlotsAsync(db, seriesId, userId, requested, isDefault: false, assignedById, ct);
        return null;
    }

    public static Task<WorkConflict?> EnsureCanTakeAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, WorkType type, Guid assignedById, CancellationToken ct) =>
        EnsureCanTakeAsync(db, seriesId, userId, [type], assignedById, ct);

    /// <summary>Lý do chặn nếu giao <paramref name="type"/> cho người này, không ghi gì (dropdown, gợi ý tự giao).</summary>
    public static async Task<string?> BlockedReasonAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, WorkType type, CancellationToken ct)
    {
        var held = await SeriesCapabilities.HeldWorkTypesAsync(db, seriesId, userId, ct);
        return WorkConflictRules.Check(held, held.Contains(WorkType.Review) || await SeriesCapabilities.HasEverReviewedAsync(db, seriesId, userId, ct), type);
    }

    /// <summary>Những người trong <paramref name="userIds"/> nhận được việc của vai <paramref name="role"/> ở Series (vai không có loại việc: tất cả).</summary>
    // ponytail: mỗi người vài truy vấn; Studio lớn thì gộp HeldWorkTypes theo lô người.
    public static async Task<HashSet<Guid>> EligibleUserIdsAsync(
        IPanelForgeDbContext db, Guid seriesId, IEnumerable<Guid> userIds, WorkspaceRole role, CancellationToken ct)
    {
        var eligible = new HashSet<Guid>();
        var type = WorkTypes.FromRole(role);
        foreach (var userId in userIds)
            if (type is null || await BlockedReasonAsync(db, seriesId, userId, type.Value, ct) is null) eligible.Add(userId);
        return eligible;
    }

    /// <summary>Thêm dòng khe cho loại việc chưa có dòng còn hiệu lực (xét cả dòng vừa thêm chưa lưu). <paramref name="isDefault"/> thì đánh dấu khe mặc định.</summary>
    internal static async Task AddSlotsAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, IEnumerable<WorkType> types, bool isDefault, Guid assignedById, CancellationToken ct)
    {
        var active = await db.SeriesWorkSlots
            .Where(s => s.SeriesId == seriesId && s.UserId == userId && s.EndedAt == null).ToListAsync(ct);
        // Local: dòng vừa thêm trong cùng lệnh chưa lưu (giao nhiều lô một lúc). DbSet giả trong test không có Local.
        if (db.SeriesWorkSlots.Local is { } local)
            active.AddRange(local.Where(s => s.SeriesId == seriesId && s.UserId == userId && s.IsActive && !active.Contains(s)));
        foreach (var type in types)
        {
            var slot = active.FirstOrDefault(s => s.WorkType == type);
            if (slot is null)
            {
                slot = SeriesWorkSlot.Create(seriesId, userId, type, isDefault, assignedById);
                db.SeriesWorkSlots.Add(slot);
                active.Add(slot);
            }
            else if (isDefault) slot.MarkDefault();
        }
    }
}
