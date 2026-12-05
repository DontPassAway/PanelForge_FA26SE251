using System.Security.Claims;
using MediatR;
using PanelForge.Application.Features.Readership;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PanelForge.API.Common.Attributes;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Workspaces.Models;
using PanelForge.Application.Features.AiConfig.Queries.GetWorkspaceAiConfig;
using PanelForge.Application.Features.AiConfig.Commands.SetAiImageBlockedTerms;
using PanelForge.Application.Features.Audit.Queries.GetAuditLogs;
using PanelForge.Application.Features.Workspaces.Commands.AddMember;
using PanelForge.Application.Features.Workspaces.Commands.CreateWorkspace;
using PanelForge.Application.Features.Workspaces.Commands.DeleteWorkspace;
using PanelForge.Application.Features.Workspaces.Commands.RemoveMember;
using PanelForge.Application.Features.Workspaces.Commands.ResendInvitation;
using PanelForge.Application.Features.Workspaces.Commands.UpdateMemberRole;
using PanelForge.Application.Features.Workspaces.Commands.UpdateAutomationSettings;
using PanelForge.Application.Features.Workspaces.Queries.GetAutomationActivity;
using PanelForge.Application.Features.Workspaces.Queries.GetAutomationSettings;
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
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceCover;
using PanelForge.Application.Features.Workspaces.Queries.GetWorkspaceReaderStats;
using PanelForge.Application.Features.Workspaces.Queries.GetStudioPublishers;
using PanelForge.Application.Features.Workspaces.Commands.GrantStudioPublisher;
using PanelForge.Application.Features.Workspaces.Commands.RevokeStudioPublisher;
using PanelForge.Application.Features.Quotas.Models;
using PanelForge.Application.Features.Quotas.Commands.SubmitQuotaIncreaseRequest;
using PanelForge.Application.Features.Quotas.Queries.GetQuotaIncreaseRequests;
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
            new CreateWorkspaceCommand(userId, request.Name, request.StorageQuotaBytes, request.TokenQuota), cancellationToken);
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

    /// <summary>PUT /api/workspaces/{id}/resources — chủ Studio chia lại dung lượng / token từ kho cho Studio này (D12).</summary>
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
            new AllocateStudioResourcesCommand(userId, id, request.StorageQuotaBytes, request.TokenQuota), cancellationToken);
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

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RemoveMember(Guid id, Guid userId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return UnknownUser();

        var result = await _mediator.Send(new RemoveWorkspaceMemberCommand(actorId, id, userId), cancellationToken);
        return result.IsSuccess
            ? Ok(new { message = "Xóa thành viên khỏi Workspace thành công." })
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
    /// PUT /api/workspaces/{id}/ai-config
    /// UC-02: Chỉ Administrator mới có quyền cấu hình AI Provider và Token Quota cho Workspace.
    /// Endpoint này từ chối quyền thao tác của Producer/Member và yêu cầu thực hiện qua /api/admin/workspaces/{id}/ai-config.
    /// </summary>
    [HttpPut("{id:guid}/ai-config")]
    public IActionResult UpdateAiConfig(Guid id)
    {
        return StatusCode(StatusCodes.Status403Forbidden, new
        {
            message = "Theo quy định nghiệp vụ (UC-02), chỉ Administrator mới có quyền cấu hình AI Provider và hạn mức Token cho Workspace. Producer chỉ có quyền xem (Read-Only)."
        });
    }

    /// <summary>
    /// PUT /api/workspaces/{id}/ai-image-blocked-terms — Producer đặt lại danh sách từ cấm cho prompt sinh ảnh (tên hoạ sĩ...),
    /// TASK-425.32. Đọc lại qua GET ai-config (imageBlockedTerms). Mẫu "theo phong cách hoạ sĩ X" cài sẵn luôn áp dụng.
    /// </summary>
    [HttpPut("{id:guid}/ai-image-blocked-terms")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<string>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetAiImageBlockedTerms(Guid id, [FromBody] SetAiImageBlockedTermsRequest body, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new SetAiImageBlockedTermsCommand(id, body.Terms), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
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
    [AllowAdminOversight]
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
    /// phân bố ngôn ngữ, đánh giá, lượt mở khóa, doanh thu VNĐ và RPM. Producer của Studio; Publisher và Admin chỉ xem.
    /// </summary>
    [HttpGet("{id:guid}/readership-dashboard")]
    [AllowAdminOversight]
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

    /// <summary>
    /// GET /api/workspaces/{id}/reader-stats/timeseries?from&amp;to&amp;granularity&amp;seriesId
    /// BR-32: lượt đọc theo ngày/tuần/tháng cho Producer (không kèm doanh thu — thuộc Publisher).
    /// </summary>
    [HttpGet("{id:guid}/reader-stats/timeseries")]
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
        CancellationToken cancellationToken = default)
    {
        var result = await _mediator.Send(
            new GetReaderTimeseriesQuery(id, seriesId, from, to, granularity, IncludeRevenue: false),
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

    /// <summary>Assign Automation: xem cấu hình (Producer, Editor). Chưa lưu lần nào thì trả mặc định, rowVersion = null.</summary>
    [HttpGet("{workspaceId:guid}/automation-settings")]
    [RequireWorkspaceRole(WorkspaceRole.Producer, WorkspaceRole.Editor)]
    [ProducesResponseType(typeof(AutomationSettingsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAutomationSettings(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new GetAutomationSettingsQuery(userId, workspaceId), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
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

    /// <summary>Assign Automation: lưu cấu hình (Owner, Producer). Gửi lại rowVersion từ GET; lệch thì 409.</summary>
    [HttpPut("{workspaceId:guid}/automation-settings")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(AutomationSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateAutomationSettings(
        Guid workspaceId, [FromBody] UpdateAutomationSettingsRequest request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } userId)
            return UnknownUser();

        var result = await _mediator.Send(new UpdateAutomationSettingsCommand(userId, workspaceId, request), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ConflictOrNull(result) ?? ToError(result);
    }

    /// <summary>GET /api/workspaces/{id}/publishers — IMP-0.4: các tài khoản Publisher và trạng thái cấp quyền phát hành của Studio.</summary>
    [HttpGet("{id:guid}/publishers")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<StudioPublisherDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStudioPublishers(Guid id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetStudioPublishersQuery(id), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>POST /api/workspaces/{id}/publishers/{publisherUserId} — IMP-0.4: cấp quyền phát hành mọi Series của Studio. 409 nếu đã cấp.</summary>
    [HttpPost("{id:guid}/publishers/{publisherUserId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GrantStudioPublisher(Guid id, Guid publisherUserId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return Unauthorized(new { message = "Chưa xác thực danh tính người dùng." });

        var result = await _mediator.Send(new GrantStudioPublisherCommand(id, publisherUserId, actorId), cancellationToken);
        return result.IsSuccess ? NoContent() : this.ConflictOrNull(result) ?? ToError(result);
    }

    /// <summary>DELETE /api/workspaces/{id}/publishers/{publisherUserId} — IMP-0.4: thu hồi quyền phát hành của Publisher.</summary>
    [HttpDelete("{id:guid}/publishers/{publisherUserId:guid}")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RevokeStudioPublisher(Guid id, Guid publisherUserId, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } actorId)
            return Unauthorized(new { message = "Chưa xác thực danh tính người dùng." });

        var result = await _mediator.Send(new RevokeStudioPublisherCommand(id, publisherUserId, actorId), cancellationToken);
        return result.IsSuccess ? NoContent() : ToError(result);
    }

    private Guid? GetCurrentUserId()
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(userIdStr, out var userId) ? userId : null;
    }

    /// <summary>GET /api/workspaces/{id}/quota-requests — Producer xem các yêu cầu tăng hạn mức của Studio (OPS-21).</summary>
    [HttpGet("{id:guid}/quota-requests")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(IReadOnlyList<QuotaIncreaseRequestDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetQuotaRequests(Guid id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetQuotaIncreaseRequestsQuery(id, null, 50), cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ToError(result);
    }

    /// <summary>POST /api/workspaces/{id}/quota-requests — Producer xin Admin tăng hạn mức (OPS-21). 409 nếu đã có yêu cầu cùng loại đang chờ.</summary>
    [HttpPost("{id:guid}/quota-requests")]
    [RequireWorkspaceRole(WorkspaceRole.Producer)]
    [ProducesResponseType(typeof(QuotaIncreaseRequestDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> SubmitQuotaRequest(
        Guid id, [FromBody] SubmitQuotaIncreaseRequestBody request, CancellationToken cancellationToken)
    {
        if (GetCurrentUserId() is not { } producerId)
            return UnknownUser();

        var result = await _mediator.Send(new SubmitQuotaIncreaseRequestCommand(
            id, producerId, request.ResourceType, request.RequestedQuota, request.Reason), cancellationToken);
        if (result.IsSuccess)
            return CreatedAtAction(nameof(GetQuotaRequests), new { id }, result.Value);
        return result.ErrorCode == ResultErrorCodes.Conflict
            ? Conflict(new { message = result.ErrorMessage })
            : ToError(result);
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
            ResultErrorCodes.InsufficientStudioResources => Conflict(new { message = result.ErrorMessage, code = result.ErrorCode }),
            ResultErrorCodes.EmailDeliveryFailed => StatusCode(StatusCodes.Status503ServiceUnavailable, new { message = result.ErrorMessage, code = result.ErrorCode }),
            _ => BadRequest(body)
        };
    }
}
