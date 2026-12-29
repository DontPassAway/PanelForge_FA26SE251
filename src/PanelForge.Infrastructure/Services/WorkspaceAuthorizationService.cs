using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.SeriesWork.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Infrastructure.Services;

/// <summary>
/// Kiểm tra quyền cấp Workspace và cấp Series (BR-07 two-level access control).
/// Administrator KHÔNG có WorkspaceRole và KHÔNG có quyền nội dung trong bất kỳ Studio nào,
/// nên mọi kiểm tra ở đây đều trả về false cho Admin. Chức năng quản trị đi qua AdminController.
/// </summary>
public class WorkspaceAuthorizationService : IWorkspaceAuthorizationService
{
    private readonly IPanelForgeDbContext _dbContext;

    public WorkspaceAuthorizationService(IPanelForgeDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<bool> IsOwnerAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return false;

        var workspace = await _dbContext.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, cancellationToken);
        return workspace != null && workspace.OwnerId == userId;
    }

    public async Task<bool> IsOwnerOrProducerAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return false;

        var workspace = await _dbContext.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, cancellationToken);
        if (workspace == null) return false;
        if (IsStudioOwner(workspace, userId)) return true;

        var member = await _dbContext.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId, cancellationToken);

        return member is { Status: WorkspaceMemberStatus.Active, Role: WorkspaceRole.Producer };
    }

    public async Task<bool> HasWorkspaceRoleAsync(Guid userId, Guid workspaceId, WorkspaceRole[] allowedRoles, CancellationToken cancellationToken = default)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return false;

        var workspace = await _dbContext.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, cancellationToken);
        if (workspace == null) return false;

        // Chủ Studio luôn có toàn quyền cao nhất
        if (IsStudioOwner(workspace, userId)) return true;
        if (IsPersonalOwner(workspace, userId) && allowedRoles.Contains(WorkspaceRole.Writer)) return true;

        var member = await _dbContext.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId, cancellationToken);

        if (member == null || member.Status != WorkspaceMemberStatus.Active) return false;

        if (allowedRoles.Contains(member.Role)) return true;

        // Plan 41: vai nghề không còn ở cấp Studio; API cấp Studio (vd hàng chờ duyệt, mẫu khung) chấp nhận người
        // từng giữ việc tương ứng ở ít nhất một Series của Studio.
        var types = allowedRoles.SelectMany(WorkTypes.SatisfyingRole).ToList();
        return await _dbContext.SeriesWorkSlots.AnyAsync(s =>
            s.UserId == userId && types.Contains(s.WorkType) &&
            _dbContext.Series.Any(x => x.Id == s.SeriesId && x.WorkspaceId == workspaceId), cancellationToken);
    }

    public async Task<bool> IsMemberAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return false;

        var workspace = await _dbContext.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, cancellationToken);
        if (workspace == null) return false;
        if (workspace.OwnerId == userId) return true;

        return await _dbContext.WorkspaceMembers
            .AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId && m.Status == WorkspaceMemberStatus.Active, cancellationToken);
    }

    public async Task<WorkspaceRole?> GetMemberRoleAsync(Guid userId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return null;

        var workspace = await _dbContext.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, cancellationToken);
        if (workspace == null) return null;

        if (IsStudioOwner(workspace, userId))
        {
            return WorkspaceRole.Producer;
        }

        if (IsPersonalOwner(workspace, userId)) return WorkspaceRole.Writer;

        var member = await _dbContext.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == userId, cancellationToken);

        if (member == null || member.Status != WorkspaceMemberStatus.Active) return null;

        return member.Role;
    }

    public Task<Guid?> GetWorkspaceIdOfSeriesAsync(Guid seriesId, CancellationToken cancellationToken = default)
        => _dbContext.Series
            .Where(s => s.Id == seriesId)
            .Select(s => (Guid?)s.WorkspaceId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetWorkspaceIdOfChapterAsync(Guid chapterId, CancellationToken cancellationToken = default)
        => _dbContext.Chapters
            .Where(c => c.Id == chapterId)
            .Select(c => (Guid?)c.Series.WorkspaceId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetWorkspaceIdOfPageAsync(Guid pageId, CancellationToken cancellationToken = default)
        => _dbContext.Pages
            .Where(p => p.Id == pageId)
            .Select(p => (Guid?)p.Chapter.Series.WorkspaceId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetWorkspaceIdOfPanelAsync(Guid panelId, CancellationToken cancellationToken = default)
        => _dbContext.Panels
            .Where(p => p.Id == panelId)
            .Select(p => (Guid?)p.Page.Chapter.Series.WorkspaceId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetSeriesIdOfChapterAsync(Guid chapterId, CancellationToken cancellationToken = default)
        => _dbContext.Chapters
            .Where(c => c.Id == chapterId)
            .Select(c => (Guid?)c.SeriesId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetSeriesIdOfPageAsync(Guid pageId, CancellationToken cancellationToken = default)
        => _dbContext.Pages
            .Where(p => p.Id == pageId)
            .Select(p => (Guid?)p.Chapter.SeriesId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<Guid?> GetSeriesIdOfPanelAsync(Guid panelId, CancellationToken cancellationToken = default)
        => _dbContext.Panels
            .Where(p => p.Id == panelId)
            .Select(p => (Guid?)p.Page.Chapter.SeriesId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<bool> IsSeriesMemberAsync(Guid userId, Guid seriesId, CancellationToken cancellationToken = default)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return false;

        var workspaceId = await GetWorkspaceIdOfSeriesAsync(seriesId, cancellationToken);
        if (!workspaceId.HasValue) return false;

        // Workspace Owner hoặc Producer luôn có toàn quyền trên các Series của Workspace
        if (await IsOwnerOrProducerAsync(userId, workspaceId.Value, cancellationToken)) return true;

        // Thành viên Active của Workspace được quyền truy cập Series thuộc Workspace
        return await _dbContext.WorkspaceMembers
            .AnyAsync(m => m.WorkspaceId == workspaceId.Value && m.UserId == userId
                           && m.Status == WorkspaceMemberStatus.Active, cancellationToken);
    }

    public Task<bool> HasSeriesRoleAsync(Guid userId, Guid seriesId, WorkspaceRole[] allowedRoles, CancellationToken cancellationToken = default)
        => HasSeriesRoleCoreAsync(userId, seriesId, allowedRoles,
            // SWS-D12: thao tác ghi đòi việc đang giữ (khe mặc định còn hiệu lực hoặc việc còn mở)
            ct => SeriesCapabilities.HoldsActiveWorkAsync(_dbContext, seriesId, userId, allowedRoles, ct), cancellationToken);

    public Task<bool> HasSeriesReadRoleAsync(Guid userId, Guid seriesId, WorkspaceRole[] allowedRoles, CancellationToken cancellationToken = default)
        => HasSeriesRoleCoreAsync(userId, seriesId, allowedRoles,
            // SWS-D16: thành viên Studio (Member/Producer) xem và góp ý mọi Series, không cần khe; Publisher giữ luật cũ
            async ct => await IsStudioReaderAsync(userId, seriesId, ct) || SeriesCapabilities.Satisfies(
                await SeriesCapabilities.WorkTypesOfAsync(_dbContext, seriesId, userId, ct), allowedRoles), cancellationToken);

    private async Task<bool> IsStudioReaderAsync(Guid userId, Guid seriesId, CancellationToken ct) =>
        await _dbContext.WorkspaceMembers.AnyAsync(m =>
            m.UserId == userId && m.Status == WorkspaceMemberStatus.Active
            && (m.Role == WorkspaceRole.Member || m.Role == WorkspaceRole.Producer)
            && _dbContext.Series.Any(s => s.Id == seriesId && s.WorkspaceId == m.WorkspaceId), ct);

    private async Task<bool> HasSeriesRoleCoreAsync(Guid userId, Guid seriesId, WorkspaceRole[] allowedRoles,
        Func<CancellationToken, Task<bool>> holdsWork, CancellationToken cancellationToken)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return false;

        var workspaceId = await GetWorkspaceIdOfSeriesAsync(seriesId, cancellationToken);
        if (!workspaceId.HasValue) return false;

        // IMP-0.1: Owner/Producer chỉ được miễn kiểm tra khi endpoint liệt kê Producer. Endpoint chỉ dành cho
        // vai trò chuyên môn (vd Writer viết Bible, Editor khoá Canon) vẫn đòi đúng vai trò Series, kể cả với Owner
        // (ROLE-04: Owner/Producer giữ thêm vai trò Series thì được quyền theo vai trò đó).
        var isOwnerOrProducer = await IsOwnerOrProducerAsync(userId, workspaceId.Value, cancellationToken);
        if (isOwnerOrProducer && allowedRoles.Contains(WorkspaceRole.Producer)) return true;

        // Plan 41: quyền nghề tính từ việc trong Series (series_work_slots), yêu cầu còn là thành viên Active của Workspace
        var isActiveMember = isOwnerOrProducer || await _dbContext.WorkspaceMembers
            .AnyAsync(m => m.WorkspaceId == workspaceId.Value && m.UserId == userId && m.Status == WorkspaceMemberStatus.Active, cancellationToken);
        if (!isActiveMember) return false;

        return await holdsWork(cancellationToken);
    }

    public async Task<WorkspaceRole?> GetSeriesMemberRoleAsync(Guid userId, Guid seriesId, CancellationToken cancellationToken = default)
    {
        if (await IsAdminAsync(userId, cancellationToken)) return null;

        var workspaceId = await GetWorkspaceIdOfSeriesAsync(seriesId, cancellationToken);
        if (!workspaceId.HasValue) return null;

        var workspace = await _dbContext.StudioWorkspaces.FirstOrDefaultAsync(w => w.Id == workspaceId.Value, cancellationToken);
        if (workspace != null && IsStudioOwner(workspace, userId))
        {
            return WorkspaceRole.Producer;
        }

        var wsMember = await _dbContext.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId.Value && m.UserId == userId && m.Status == WorkspaceMemberStatus.Active, cancellationToken);
        if (wsMember is null) return null;

        if (SeriesCapabilities.PrimaryRole(await SeriesCapabilities.HeldWorkTypesAsync(_dbContext, seriesId, userId, cancellationToken)) is { } role)
            return role;

        // Ngoài việc trong Series chỉ Producer của Studio có vai trò; thành viên chưa được gán vào Series thì không có
        return wsMember.Role == WorkspaceRole.Producer ? WorkspaceRole.Producer : null;
    }

    public async Task<bool> IsStudioPublisherAsync(Guid publisherUserId, Guid workspaceId, CancellationToken cancellationToken = default)
        => await ActivePublisherMemberships(publisherUserId).AnyAsync(m => m.WorkspaceId == workspaceId, cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetPublisherWorkspaceIdsAsync(Guid publisherUserId, CancellationToken cancellationToken = default)
        => await ActivePublisherMemberships(publisherUserId).Select(m => m.WorkspaceId).Distinct().ToListAsync(cancellationToken);

    // Spec Q44: Publisher là thành viên Studio; tài khoản bị khoá thì mất quyền ở mọi Studio.
    private IQueryable<PanelForge.Domain.Entities.Workspaces.WorkspaceMember> ActivePublisherMemberships(Guid publisherUserId)
        => _dbContext.WorkspaceMembers.Where(m => m.UserId == publisherUserId && m.Role == WorkspaceRole.Publisher
            && m.Status == WorkspaceMemberStatus.Active
            && _dbContext.Users.Any(u => u.Id == publisherUserId && u.IsActive));

    // COL-01: chủ không gian viết riêng là Writer (thành viên vai Writer), không được quyền Producer của chủ Studio.
    private static bool IsStudioOwner(PanelForge.Domain.Entities.Workspaces.StudioWorkspace workspace, Guid userId)
        => workspace.OwnerId == userId && workspace.Kind == WorkspaceKind.Studio;

    // COL-01: chủ không gian viết riêng mang vai Writer ở không gian đó (dòng thành viên chỉ là Member sau plan 41).
    private static bool IsPersonalOwner(PanelForge.Domain.Entities.Workspaces.StudioWorkspace workspace, Guid userId)
        => workspace.OwnerId == userId && workspace.Kind == WorkspaceKind.Personal;

    // BR-07: Administrator không bao giờ có quyền cấp Workspace.
    private Task<bool> IsAdminAsync(Guid userId, CancellationToken cancellationToken)
        => _dbContext.Users.AnyAsync(u => u.Id == userId && u.Role == SystemRole.Admin, cancellationToken);
}
