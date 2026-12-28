using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.MemberWork.Common;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.SeriesWork.Common;

/// <summary>
/// Quyền trong Series tính từ việc người đó giữ (plan 41, SWS-D2). Studio chỉ còn Producer, Publisher, Member.
/// <list type="bullet">
/// <item>Quyền đọc và góp ý theo vai nghề (<see cref="WorkTypesOfAsync"/>): mọi dòng <c>series_work_slots</c> của người đó,
/// kể cả đã kết thúc, vì hết việc vẫn xem và góp ý được (SWS-D12).</item>
/// <item>Quyền ghi theo vai nghề (<see cref="HoldsActiveWorkAsync"/>): khe mặc định còn hiệu lực và việc còn mở.</item>
/// <item>Luật xung đột (<see cref="HeldWorkTypesAsync"/>): khe mặc định còn hiệu lực và việc còn mở, cộng <see cref="HasEverReviewedAsync"/>.</item>
/// </list>
/// </summary>
public static class SeriesCapabilities
{
    /// <summary>Thứ tự chọn một vai khi chỗ gọi còn đọc một vai duy nhất.</summary>
    private static readonly WorkType[] RolePriority =
        [WorkType.Review, WorkType.Script, WorkType.Artwork, WorkType.Lettering, WorkType.Translation];

    private static IQueryable<SeriesWorkSlot> SlotsOfActiveMembers(IPanelForgeDbContext db, Guid workspaceId, Guid seriesId) =>
        db.SeriesWorkSlots.AsNoTracking().Where(s =>
            s.SeriesId == seriesId &&
            db.WorkspaceMembers.Any(m => m.WorkspaceId == workspaceId && m.UserId == s.UserId
                                         && m.Status == WorkspaceMemberStatus.Active));

    /// <summary>Loại việc người đó từng giữ ở Series (cổng quyền theo vai). Không kiểm tra tư cách thành viên Studio.</summary>
    public static async Task<HashSet<WorkType>> WorkTypesOfAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, CancellationToken ct) =>
        (await db.SeriesWorkSlots.AsNoTracking()
            .Where(s => s.SeriesId == seriesId && s.UserId == userId)
            .Select(s => s.WorkType).Distinct().ToListAsync(ct)).ToHashSet();

    public static bool Satisfies(IReadOnlySet<WorkType> types, IEnumerable<WorkspaceRole> roles) =>
        roles.Any(r => WorkTypes.SatisfyingRole(r).Any(types.Contains));

    /// <summary>
    /// Một vai cho chỗ gọi còn đọc một vai (ưu tiên Review > Script > Artwork > Lettering > Translation).
    /// </summary>
    // ponytail: vai trả về chỉ là tạm cho người kiêm nhiều việc; chuyển chỗ gọi sang HasRoleAsync/WorkTypesOfAsync khi sửa tới.
    public static WorkspaceRole? PrimaryRole(IReadOnlySet<WorkType> types) =>
        RolePriority.Where(types.Contains).Select(t => (WorkspaceRole?)t.ToRole()).FirstOrDefault();

    public static async Task<WorkspaceRole?> RoleOfAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, Guid userId, CancellationToken ct) =>
        PrimaryRole((await SlotsOfActiveMembers(db, workspaceId, seriesId).Where(s => s.UserId == userId)
            .Select(s => s.WorkType).ToListAsync(ct)).ToHashSet());

    public static Task<bool> HasRoleAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, Guid userId, WorkspaceRole role, CancellationToken ct)
    {
        var types = WorkTypes.SatisfyingRole(role);
        return SlotsOfActiveMembers(db, workspaceId, seriesId).AnyAsync(s => s.UserId == userId && types.Contains(s.WorkType), ct);
    }

    /// <summary>Người đang ở khe hoặc đang được giao loại việc ứng với vai (gợi ý người duyệt, thông báo theo vai).</summary>
    public static Task<List<Guid>> UserIdsWithRoleAsync(
        IPanelForgeDbContext db, Guid workspaceId, Guid seriesId, WorkspaceRole role, CancellationToken ct)
    {
        var types = WorkTypes.SatisfyingRole(role);
        return SlotsOfActiveMembers(db, workspaceId, seriesId)
            .Where(s => s.EndedAt == null && types.Contains(s.WorkType))
            .Select(s => s.UserId).Distinct().ToListAsync(ct);
    }

    /// <summary>
    /// Người nhận việc được ở Series của Studio: thành viên Active trừ Publisher (Q-6), cộng Owner, tài khoản chưa khoá.
    /// Luật xung đột kiểm riêng ở <see cref="WorkConflictValidator"/>.
    /// </summary>
    public static async Task<HashSet<Guid>> AssignableUserIdsAsync(IPanelForgeDbContext db, Guid workspaceId, CancellationToken ct)
    {
        var ids = (await db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && m.Status == WorkspaceMemberStatus.Active && m.Role != WorkspaceRole.Publisher)
            .Select(m => m.UserId).ToListAsync(ct)).ToHashSet();
        ids.UnionWith(await db.StudioWorkspaces.AsNoTracking()
            .Where(w => w.Id == workspaceId && w.Kind == WorkspaceKind.Studio).Select(w => w.OwnerId).ToListAsync(ct));
        ids.ExceptWith(await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && !u.IsActive).Select(u => u.Id).ToListAsync(ct));
        return ids;
    }

    /// <summary>
    /// Người còn làm việc được trong Studio. Ngoài danh sách này thì không giao việc, không gắn phiếu sửa, không nhắc (UHC-P2, UHC-P5).
    /// </summary>
    public static Task<HashSet<Guid>> ActiveUserIdsAsync(IPanelForgeDbContext db, Guid workspaceId, CancellationToken ct) =>
        AssignableUserIdsAsync(db, workspaceId, ct);

    /// <summary>
    /// Quyền ghi theo vai (SWS-D12): người đó đang giữ việc ứng với một trong các vai, tức khe mặc định còn hiệu lực hoặc việc còn mở.
    /// Không tính khe đã kết thúc và khe không mặc định thêm lúc giao (không bao giờ kết thúc).
    /// Đọc khe trước, chỉ đọc việc còn mở khi khe chưa đủ.
    /// </summary>
    public static async Task<bool> HoldsActiveWorkAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, IEnumerable<WorkspaceRole> roles, CancellationToken ct)
    {
        var roleList = roles as IReadOnlyCollection<WorkspaceRole> ?? roles.ToList();
        var active = await ActiveSlotTypesAsync(db, seriesId, userId, ct);
        if (Satisfies(active, roleList)) return true;
        await AddOpenWorkTypesAsync(db, seriesId, userId, active, ct);
        return Satisfies(active, roleList);
    }

    /// <summary>
    /// Loại việc đang giữ ở Series, dùng cho luật xung đột: khe mặc định còn hiệu lực, việc còn mở (ô lưới, phiếu sửa, bản dịch,
    /// thiết kế Bible). Đã duyệt thật thì xét riêng ở <see cref="HasEverReviewedAsync"/> (SWS-D14).
    /// </summary>
    public static async Task<HashSet<WorkType>> HeldWorkTypesAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, CancellationToken ct)
    {
        var held = await ActiveSlotTypesAsync(db, seriesId, userId, ct);
        await AddOpenWorkTypesAsync(db, seriesId, userId, held, ct);
        return held;
    }

    private static async Task<HashSet<WorkType>> ActiveSlotTypesAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, CancellationToken ct) =>
        (await db.SeriesWorkSlots.AsNoTracking()
            .Where(s => s.SeriesId == seriesId && s.UserId == userId && s.IsDefault && s.EndedAt == null)
            .Select(s => s.WorkType).ToListAsync(ct)).ToHashSet();

    private static async Task AddOpenWorkTypesAsync(
        IPanelForgeDbContext db, Guid seriesId, Guid userId, HashSet<WorkType> types, CancellationToken ct)
    {
        foreach (var item in await MemberWorkItems.HeldAsync(db, db.Series.Where(s => s.Id == seriesId), userId, ct))
            if (WorkTypeOf(item) is { } type) types.Add(type);
    }

    /// <summary>
    /// SWS-D14: đã duyệt thật ở Series (quyết định bài nộp, mở yêu cầu sửa, khoá Canon, duyệt trang dịch).
    /// Chỉ được gán khe Duyệt rồi gỡ thì chưa tính. Bài tự thông qua ghi người nộp làm người quyết định nên bỏ qua.
    /// </summary>
    public static async Task<bool> HasEverReviewedAsync(IPanelForgeDbContext db, Guid seriesId, Guid userId, CancellationToken ct)
    {
        var chapters = db.Chapters.Where(c => c.SeriesId == seriesId).Select(c => c.Id);
        return await db.StageTaskSubmissions.AnyAsync(s => s.DecidedByUserId == userId && s.SubmittedByUserId != userId
                   && chapters.Contains(s.ChapterId), ct)
               || await db.ChangeRequests.AnyAsync(c => c.CreatedByUserId == userId && chapters.Contains(c.ChapterId), ct)
               || await db.PageTranslationReviews.AnyAsync(r => r.ReviewedByUserId == userId && chapters.Contains(r.ChapterId), ct)
               || await (from revision in db.BibleEntryRevisions
                   join entry in db.BibleEntries on revision.BibleEntryId equals entry.Id
                   join bible in db.SeriesBibles on entry.SeriesBibleId equals bible.Id
                   where revision.LockedById == userId && bible.SeriesId == seriesId
                   select revision.Id).AnyAsync(ct);
    }

    /// <summary>
    /// SWS-D15: chương đã có hành động duyệt thật của người đó (cùng ba nguồn có chương như <see cref="HasEverReviewedAsync"/>).
    /// Khoá Canon của Bible không thuộc chương nào nên không có mặt ở đây.
    /// </summary>
    public static async Task<HashSet<Guid>> ReviewedChapterIdsAsync(IPanelForgeDbContext db, Guid seriesId, Guid userId, CancellationToken ct)
    {
        var chapters = db.Chapters.Where(c => c.SeriesId == seriesId).Select(c => c.Id);
        var ids = new HashSet<Guid>();
        ids.UnionWith(await db.StageTaskSubmissions.Where(s => s.DecidedByUserId == userId && s.SubmittedByUserId != userId
            && chapters.Contains(s.ChapterId)).Select(s => s.ChapterId).Distinct().ToListAsync(ct));
        ids.UnionWith(await db.ChangeRequests.Where(c => c.CreatedByUserId == userId && chapters.Contains(c.ChapterId))
            .Select(c => c.ChapterId).Distinct().ToListAsync(ct));
        ids.UnionWith(await db.PageTranslationReviews.Where(r => r.ReviewedByUserId == userId && chapters.Contains(r.ChapterId))
            .Select(r => r.ChapterId).Distinct().ToListAsync(ct));
        return ids;
    }
    private static WorkType? WorkTypeOf(MemberWorkItemDto item) => item.ItemType switch
    {
        MemberWorkItemType.Edition or MemberWorkItemType.TranslationPage => WorkType.Translation,
        MemberWorkItemType.BibleEntry or MemberWorkItemType.BibleRevision => WorkType.Artwork,
        _ => item.ReceiverRoles.Count > 0 ? WorkTypes.FromRole(item.ReceiverRoles[0]) : null
    };

    /// <summary>Producer của Studio (vai Producer ở cấp Studio).</summary>
    public static Task<List<Guid>> StudioProducerIdsAsync(IPanelForgeDbContext db, Guid workspaceId, CancellationToken ct) =>
        db.WorkspaceMembers.AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && m.Role == WorkspaceRole.Producer && m.Status == WorkspaceMemberStatus.Active)
            .Select(m => m.UserId).ToListAsync(ct);

    /// <summary>Producer của Studio chứa Series, cộng Owner.</summary>
    public static async Task<List<Guid>> GetSeriesAndStudioProducerIdsAsync(IPanelForgeDbContext db, Guid seriesId, CancellationToken ct)
    {
        // Giữ như SeriesRoles cũ: bảng chưa khai báo (DbSet giả trong test) thì bỏ qua nguồn đó.
        if (db.Series is null) return [];
        var series = await db.Series.AsNoTracking().FirstOrDefaultAsync(s => s.Id == seriesId, ct);
        if (series is null) return [];
        var ids = db.WorkspaceMembers is null ? new HashSet<Guid>() : (await StudioProducerIdsAsync(db, series.WorkspaceId, ct)).ToHashSet();
        if (db.StudioWorkspaces is null) return [.. ids];
        var ownerId = await db.StudioWorkspaces.AsNoTracking()
            .Where(w => w.Id == series.WorkspaceId).Select(w => (Guid?)w.OwnerId).FirstOrDefaultAsync(ct);
        if (ownerId is { } o && o != Guid.Empty) ids.Add(o);
        return [.. ids];
    }
}
