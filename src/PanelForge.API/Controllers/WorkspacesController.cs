using System.Security.Claims;
using MediatR;
using PanelForge.Application.Features.Readership;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.MemberWork.Commands.ReassignMemberWork;
using PanelForge.Application.Features.MemberWork.Models;
using PanelForge.Application.Features.MemberWork.Queries.GetMemberOpenWork;
using PanelForge.Application.Features.MemberWork.Queries.GetUnassignedMemberWork;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Application.Features.AiConfig.Queries.GetWorkspaceAiConfig;
using PanelForge.Application.Features.Audit.Queries.GetAuditLogs;
using PanelForge.Application.Features.Workspaces.Commands.AddMember;
using PanelForge.Application.Features.Workspaces.Commands.CreateWorkspace;
using PanelForge.Application.Features.Workspaces.Commands.CreatePersonalWorkspace;
using PanelForge.Application.Features.Workspaces.Commands.DeleteWorkspace;
using PanelForge.Application.Features.Workspaces.Commands.RemoveMember;
using PanelForge.Application.Features.Workspaces.Commands.ResendInvitation;
using PanelForge.Application.Features.Workspaces.Commands.UpdateMemberRole;
using PanelForge.Application.Features.Workspaces.Queries.GetAutomationActivity;
using PanelForge.Application.Features.Workspaces.Commands.UpdateWorkspace;
using PanelForge.Application.Features.Workspaces.Queries.GetMyWorkspaces;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceById;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceMembers;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceUsage;
using PanelForge.Application.Features.Workspaces.Queries.GetReaderTimeseries;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceActiveSessions;
using PanelForge.Application.Features.Workspaces.Commands.RevokeWorkspaceSession;
using PanelForge.Application.Features.Workspaces.Commands.AcceptInvitation;
using PanelForge.Application.Features.Workspaces.Commands.RejectInvitation;
using PanelForge.Application.Features.Workspaces.Queries.GetPendingInvitations;
using PanelForge.Application.Features.AiConfig.Models;
using PanelForge.Application.Features.Audit.Models;
using PanelForge.Domain.Enums;
using PanelForge.API.Common;
using PanelForge.Application.Features.Workspaces.Commands.SetWorkspaceCover;
using PanelForge.Application.Features.Workspaces.Schedule;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceCover;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceReaderStats;
using PanelForge.Application.Features.Quotas.Models;
using PanelForge.Application.Features.StudioResources.Commands.AllocateStudioResources;
using PanelForge.Application.Features.StudioResources.Models;
using PanelForge.Application.Features.StudioResources.Queries.GetMyStudioResources;

namespace PanelForge.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class WorkspacesController : ControllerBase
{
    private readonly IMediator _mediator;

    public WorkspacesController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpPost]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateWorkspace([FromBody] CreateWorkspaceRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(
            new CreateWorkspaceCommand(userId, request.Name, request.StorageQuotaBytes), cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetWorkspaceById), new { id = result.Value!.Id }, result.Value)
            : ToError(result);
    }

    /// <summary>POST /api/workspaces/personal — "Viết riêng": tạo không gian viết riêng (COL-01), tối đa một mỗi người (409).</summary>
    [HttpPost("personal")]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreatePersonalWorkspace([FromBody] CreatePersonalWorkspaceRequest? request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new CreatePersonalWorkspaceCommand(userId, request?.Name), cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetWorkspaceById), new { id = result.Value!.Id }, result.Value)
            : ToError(result);
    }

    /// <summary>
    /// GET /api/workspaces/resources — kho tài nguyên (dung lượng, token AI mua một lần) của người đang đăng nhập,
    /// phần đã chia cho từng Studio họ sở hữu và phần còn lại (D12).
    /// </summary>
    [HttpGet("resources")]
    [ProducesResponseType(typeof(StudioResourcesDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyResources(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetMyStudioResourcesQuery(userId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>PUT /api/workspaces/{id}/resources — chủ Studio chia lại dung lượng từ kho cho Studio này (D12). Token dùng chung kho.</summary>
    [HttpPut("{id:guid}/resources")]
    [ProducesResponseType(typeof(StudioResourcesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AllocateResources(
        Guid id, [FromBody] AllocateStudioResourcesRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(
            new AllocateStudioResourcesCommand(userId, id, request.StorageQuotaBytes), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<WorkspaceDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyWorkspaces(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetMyWorkspacesQuery(userId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>GET /api/workspaces/pending-invitations — danh sách lời mời đang chờ người dùng hiện tại chấp nhận.</summary>
    [HttpGet("pending-invitations")]
    [ProducesResponseType(typeof(IReadOnlyList<PendingInvitationDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPendingInvitations(CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetMyPendingInvitationsQuery(userId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkspaceById(Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetWorkspaceByIdQuery(userId, id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpPut("{id:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(WorkspaceDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateWorkspace(Guid id, [FromBody] UpdateWorkspaceRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new UpdateWorkspaceCommand(userId, id, request.Name), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteWorkspace(Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new DeleteWorkspaceCommand(userId, id), cancellationToken);
        return result.IsSuccess ? Ok(new { message = "Xóa Workspace thành công." }) : ToError(result);
    }

    /// <summary>
    /// PUT /api/workspaces/{id}/cover (multipart/form-data: file) — Producer đặt ảnh bìa Studio (PNG/JPEG/WebP, giới hạn theo upload-limits).
    /// </summary>
    [HttpPut("{id:guid}/cover")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = PanelForge.Domain.Entities.Workspaces.UploadLimitPolicy.ImageCeilingBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetCover([FromRoute] Guid id, IFormFile? file, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "Thiếu file ảnh bìa." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        var result = await _mediator.Send(new SetWorkspaceCoverCommand(id, userId, buffer.ToArray()), cancellationToken);
        return result.IsSuccess
            ? Ok(new TextValueResponse(result.Value))
            : ToError(result);
    }

    /// <summary>
    /// DELETE /api/workspaces/{id}/cover — Producer xoá ảnh bìa (quay về bìa mặc định).
    /// </summary>
    [HttpDelete("{id:guid}/cover")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ClearCover([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new SetWorkspaceCoverCommand(id, userId, null), cancellationToken);
        return result.IsSuccess
            ? Ok(new TextValueResponse(result.Value))
            : ToError(result);
    }

    /// <summary>
    /// GET /api/workspaces/{id}/cover — Ảnh bìa Studio hiện tại.
    /// </summary>
    [HttpGet("{id:guid}/cover")]
    [RequireWorkspaceRole]
    [AllowPublisherRead]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCover([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetWorkspaceCoverQuery(id), cancellationToken);
        if (!result.IsSuccess)
            return NotFound(new { message = result.ErrorMessage });

        Response.Headers.CacheControl = "private, max-age=86400";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(result.Value!.Content, result.Value.ContentType);
    }

    [HttpGet("{id:guid}/members")]
    [ProducesResponseType(typeof(IReadOnlyList<WorkspaceMemberDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMembers(Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetWorkspaceMembersQuery(userId, id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpPost("{id:guid}/members")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(WorkspaceMemberDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> AddMember(Guid id, [FromBody] AddWorkspaceMemberRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(
            new AddWorkspaceMemberCommand(actorId, id, request.Email, request.Role), cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetMembers), new { id }, result.Value)
            : ToError(result, notFoundStatus: StatusCodes.Status400BadRequest);
    }

    /// <summary>Gửi lại email mời cho thành viên chưa chấp nhận lời mời / chưa kích hoạt tài khoản (503 khi không gửi được mail).</summary>
    [HttpPost("{id:guid}/members/{userId:guid}/resend-invitation")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [EnableRateLimiting("auth")]
    [ProducesResponseType(typeof(WorkspaceMemberDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ResendInvitation(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(new ResendWorkspaceInvitationCommand(actorId, id, userId), cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ToError(result, notFoundStatus: StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// POST /api/workspaces/{id}/accept-invitation
    /// Thành viên được mời chấp nhận lời mời tham gia Workspace.
    /// </summary>
    [HttpPost("{id:guid}/accept-invitation")]
    [ProducesResponseType(typeof(WorkspaceMemberDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> AcceptInvitation(Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new AcceptWorkspaceInvitationCommand(userId, id), cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ToError(result, notFoundStatus: StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// POST /api/workspaces/{id}/reject-invitation
    /// Thành viên từ chối lời mời tham gia Workspace.
    /// </summary>
    [HttpPost("{id:guid}/reject-invitation")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RejectInvitation(Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new RejectWorkspaceInvitationCommand(userId, id), cancellationToken);
        return result.IsSuccess
            ? Ok(new { message = "Đã từ chối lời mời tham gia Workspace." })
            : ToError(result, notFoundStatus: StatusCodes.Status400BadRequest);
    }

    [HttpPut("{id:guid}/members/{userId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(WorkspaceMemberDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateMemberRole(Guid id, Guid userId, [FromBody] UpdateMemberRoleRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(
            new UpdateMemberRoleCommand(actorId, id, userId, request.NewRole), cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ToError(result, notFoundStatus: StatusCodes.Status400BadRequest);
    }

    /// <summary>GET /api/workspaces/{id}/members/{userId}/open-work?seriesId= — việc chưa xong của một người, chia bốn nhóm (UHC-07).</summary>
    [HttpGet("{id:guid}/members/{userId:guid}/open-work")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(MemberOpenWorkDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMemberOpenWork(Guid id, Guid userId, [FromQuery] Guid? seriesId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(new GetMemberOpenWorkQuery(actorId, id, userId, seriesId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>GET /api/workspaces/{id}/unassigned-work — card "Việc chưa giao": mỗi người đã rời một dòng kèm số việc.</summary>
    [HttpGet("{id:guid}/unassigned-work")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<UnassignedMemberWorkDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUnassignedWork(Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(new GetUnassignedMemberWorkQuery(actorId, id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// POST /api/workspaces/{id}/members/{userId}/open-work/reassign — giao việc còn lại của người đã rời, tất cả hoặc không.
    /// 409 khi người này vẫn trong đội ngũ của Series hoặc việc vừa có người nhận.
    /// </summary>
    [HttpPost("{id:guid}/members/{userId:guid}/open-work/reassign")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(MemberWorkResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReassignMemberWork(
        Guid id, Guid userId, [FromBody] MemberWorkReassignmentsRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(new ReassignMemberWorkCommand(actorId, id, userId, request.Reassignments ?? []), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// DELETE /api/workspaces/{id}/members/{userId} — gỡ thành viên, kèm danh sách giao lại việc nếu có (UHC-07).
    /// Dòng giao lại hỏng thì không gỡ (409).
    /// </summary>
    [HttpDelete("{id:guid}/members/{userId:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveMember(
        Guid id, Guid userId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] MemberWorkReassignmentsRequest? request,
        CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(new RemoveWorkspaceMemberCommand(actorId, id, userId, request?.Reassignments), cancellationToken);
        return result.IsSuccess
            ? Ok(new
            {
                message = "Xóa thành viên khỏi Workspace thành công.",
                reassignedCount = result.Value!.ReassignedCount,
                unassignedCount = result.Value.UnassignedCount
            })
            : ToError(result, notFoundStatus: StatusCodes.Status400BadRequest);
    }

    /// <summary>
    /// GET /api/workspaces/{id}/ai-config
    /// Lấy cấu hình AI Provider, Models và Token Quota của Workspace (UC-02).
    /// </summary>
    [HttpGet("{id:guid}/ai-config")]
    [RequireWorkspaceRole]
    [ProducesResponseType(typeof(WorkspaceAiConfigDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAiConfig(Guid id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetWorkspaceAiConfigQuery(id), cancellationToken);
        if (!result.IsSuccess)
            return BadRequest(new { message = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>
    /// GET /api/workspaces/{id}/usage
    /// Mức dùng storage và token AI so với giới hạn của Workspace (NFR Workspace Resource Governance).
    /// </summary>
    [HttpGet("{id:guid}/usage")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(WorkspaceUsageDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUsage(Guid id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetWorkspaceUsageQuery(id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// GET /api/workspaces/{id}/reader-stats
    /// Producer xem lượt đọc / số người đọc theo bộ truyện và chương (không kèm doanh thu — thuộc Publisher).
    /// </summary>
    [HttpGet("{id:guid}/reader-stats")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(WorkspaceReaderStatsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetReaderStats(Guid id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetWorkspaceReaderStatsQuery(id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// GET /api/workspaces/{id}/readership-dashboard?seriesId&amp;chapterId&amp;language&amp;from&amp;to
    /// RDR-06 Owner 360° Dashboard (BR-32): lượt xem, độc giả thực, tỷ lệ đọc hết, thời gian đọc TB, Web/Mobile,
    /// phân bố ngôn ngữ, đánh giá, lượt mở khóa, doanh thu VNĐ và RPM. Producer của Studio; Publisher của Studio chỉ xem.
    /// </summary>
    [HttpGet("{id:guid}/readership-dashboard")]
    [AllowPublisherRead]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ReadershipDashboardDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetReadershipDashboard(
        Guid id,
        [FromQuery] Guid? seriesId = null,
        [FromQuery] Guid? chapterId = null,
        [FromQuery] string? language = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GetReadershipDashboardQuery(id, seriesId, chapterId, language, from, to), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpGet("{id:guid}/studio-sales")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    public async Task<IActionResult> GetStudioSales(Guid id, CancellationToken ct)
        => Ok(await _mediator.Send(new GetStudioSalesQuery(id), ct));

    /// <summary>
    /// BR-32: Lượt đọc theo kỳ và ngôn ngữ trong Studio.
    /// </summary>
    [HttpGet("{id:guid}/reader-stats/timeseries")]
    [AllowPublisherRead]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(ReaderTimeseriesDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetReaderTimeseries(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] TimeseriesGranularity granularity = TimeseriesGranularity.Day,
        [FromQuery] Guid? seriesId = null,
        CancellationToken cancellationToken = default,
        [FromQuery] string? language = null)
    {
        var result = await _mediator.Send(
            new GetReaderTimeseriesQuery(id, seriesId, from, to, granularity, IncludeRevenue: false, Language: language),
            cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// GET /api/workspaces/{id}/sessions
    /// Danh sách thiết bị và phiên làm việc đồng thời của các thành viên Studio (UC-15, NFR Resource Governance).
    /// </summary>
    [HttpGet("{id:guid}/sessions")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<WorkspaceSessionDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetActiveSessions(Guid id, CancellationToken cancellationToken)
    {
        Guid? currentSessionId = Guid.TryParse(User.FindFirstValue("session_id"), out var sid) ? sid : null;

        var result = await _mediator.Send(new GetWorkspaceActiveSessionsQuery(id, currentSessionId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>
    /// DELETE /api/workspaces/{id}/sessions/{sessionId}
    /// Producer thu hồi phiên làm việc bất thường của thành viên trong Studio.
    /// </summary>
    [HttpDelete("{id:guid}/sessions/{sessionId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RevokeSession(Guid id, Guid sessionId, CancellationToken cancellationToken)
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(userIdStr, out var currentUserId);

        var result = await _mediator.Send(new RevokeWorkspaceSessionCommand(id, sessionId, currentUserId), cancellationToken);
        return result.IsSuccess ? Ok(new { message = "Thu hồi phiên làm việc thành công." }) : ToError(result);
    }

    /// <summary>
    /// GET /api/workspaces/{id}/audit-logs
    /// Tra cứu lịch sử Audit Log của Workspace (UC-15, BR-18).
    /// </summary>
    [HttpGet("{id:guid}/audit-logs")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AuditLogsPagedResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkspaceAuditLogs(
        Guid id,
        [FromQuery] string? action,
        [FromQuery] Guid? userId,
        [FromQuery] string? entityName,
        [FromQuery] string? entityId,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 30,
        CancellationToken cancellationToken = default)
    {
        // WorkspaceId luôn lấy từ route (đã qua RequireWorkspaceRole), Producer không xem được workspace khác
        var query = new GetAuditLogsQuery(
            WorkspaceId: id, Action: action, Page: page, PageSize: pageSize,
            UserId: userId, EntityName: entityName, EntityId: entityId, From: from, To: to);
        var result = await _mediator.Send(query, cancellationToken);
        if (!result.IsSuccess)
            return BadRequest(new { message = result.ErrorMessage });

        return Ok(result.Value);
    }

    /// <summary>Assign Automation: nhật ký gần đây (lô tự giao, ô bỏ qua, lô báo trễ) + số đếm 7 ngày (Producer, Editor).</summary>
    [HttpGet("{workspaceId:guid}/automation-activity")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(AutomationActivityDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAutomationActivity(Guid workspaceId, [FromQuery] int take = 20, CancellationToken cancellationToken = default)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetAutomationActivityQuery(userId, workspaceId, take), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>PUT /api/workspaces/{id}/schedule — Plan 43 D4: múi giờ, giờ bản tin, bỏ cuối tuần (Owner/Producer).</summary>
    [HttpPut("{id:guid}/schedule")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(WorkspaceScheduleDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateSchedule(Guid id, [FromBody] UpdateWorkspaceScheduleRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(
            new UpdateWorkspaceScheduleCommand(userId, id, request.TimeZone, request.DigestHour, request.SkipWeekends), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpGet("{id:guid}/holidays")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<StudioHolidayDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHolidays(Guid id, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetStudioHolidaysQuery(userId, id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpPost("{id:guid}/holidays")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(StudioHolidayDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AddHoliday(Guid id, [FromBody] AddStudioHolidayRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new AddStudioHolidayCommand(userId, id, request.Date, request.Name), cancellationToken);
        if (result.ErrorCode == ResultErrorCodes.Conflict)
            return Conflict(new { message = result.ErrorMessage, code = result.ErrorCode });
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    [HttpDelete("{id:guid}/holidays/{holidayId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteHoliday(Guid id, Guid holidayId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new DeleteStudioHolidayCommand(userId, id, holidayId), cancellationToken);
        return result.IsSuccess ? NoContent() : ToError(result);
    }

    /// <summary>POST /api/workspaces/{id}/holidays/fill-vietnam?year= — thêm lễ Việt Nam của năm, bỏ qua ngày đã có.</summary>
    [HttpPost("{id:guid}/holidays/fill-vietnam")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<StudioHolidayDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> FillVietnamHolidays(Guid id, [FromQuery] int year, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new FillVietnamHolidaysCommand(userId, id, year), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    private Guid? GetCurrentUserId()
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(userIdStr, out var userId) ? userId : null;
    }

    private IActionResult UnknownUser()
        => Unauthorized(new { message = "Không xác định được danh tính người dùng." });

    /// <summary>
    /// UNAUTHORIZED → 401, FORBIDDEN → 403, NOT_FOUND → <paramref name="notFoundStatus"/>, còn lại → 400.
    /// Các endpoint thành viên trả 400 cho "không tồn tại" như hành vi trước đây.
    /// </summary>
    private IActionResult ToError<T>(Result<T> result, int notFoundStatus = StatusCodes.Status404NotFound)
    {
        var body = new { message = result.ErrorMessage };
        return result.ErrorCode switch
        {
            ResultErrorCodes.Unauthorized => Unauthorized(body),
            ResultErrorCodes.Forbidden => StatusCode(StatusCodes.Status403Forbidden, body),
            ResultErrorCodes.NotFound => StatusCode(notFoundStatus, body),
            ResultErrorCodes.FileTooLarge => StatusCode(StatusCodes.Status413PayloadTooLarge, new { message = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.InsufficientStudioResources or ResultErrorCodes.StudioLimitReached or ResultErrorCodes.PersonalWorkspaceExists
                => Conflict(new { message = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.EmailDeliveryFailed => StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(body)
        };
    }
}
