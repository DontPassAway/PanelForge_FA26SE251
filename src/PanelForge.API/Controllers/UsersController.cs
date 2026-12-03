using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Features.Users.Models;
using PanelForge.Application.Features.Users.Commands.SoftDeleteUser;
using PanelForge.Application.Features.Users.Commands.UpdateUserProfile;
using PanelForge.Application.Features.Users.Commands.SetMyAvatar;
using PanelForge.Application.Features.Users.Commands.SetMyProfileCover;
using PanelForge.Application.Features.Users.Queries.GetUserAvatar;
using PanelForge.Application.Features.Users.Queries.GetUserProfile;
using PanelForge.API.Common;
using PanelForge.Application.Common;

namespace PanelForge.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class UsersController : ControllerBase
{
    private readonly ISender _sender;

    public UsersController(ISender sender)
    {
        _sender = sender;
    }

    private string GetCallerFirebaseUid()
    {
        return User.FindFirstValue("firebase_uid")
            ?? User.FindFirstValue("user_id")
            ?? User.FindFirstValue("sub")
            ?? string.Empty;
    }

    private string? GetCallerUserIdStr()
    {
        return User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");
    }

    private bool IsCallerAdmin()
    {
        return User.IsInRole("Admin") || User.FindFirstValue(ClaimTypes.Role) == "Admin";
    }

    private ObjectResult ProfileForbidden() =>
        StatusCode(StatusCodes.Status403Forbidden, new { message = "Bạn không có quyền xem hồ sơ của người dùng này." });

    /// <summary>
    /// Lấy thông tin hồ sơ của chính người dùng đang đăng nhập
    /// </summary>
    [HttpGet("me")]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMyProfile(CancellationToken cancellationToken)
    {
        var userIdStr = GetCallerUserIdStr();
        var firebaseUid = GetCallerFirebaseUid();

        Guid? guid = Guid.TryParse(userIdStr, out var parsedGuid) ? parsedGuid : null;
        var query = new GetUserProfileQuery(Id: guid, FirebaseUid: firebaseUid);

        var result = await _sender.Send(query, cancellationToken);
        if (result is null)
        {
            return NotFound(new { message = "Không tìm thấy thông tin hồ sơ của bạn." });
        }

        return Ok(result);
    }

    /// <summary>
    /// Đặt bìa hồ sơ của chính mình từ bộ mẫu hệ thống. Body: { "presetId": "profile-cover-manga-studio" | null }.
    /// null = bìa mặc định. ID không hợp lệ → 400.
    /// </summary>
    [HttpPut("me/profile-cover")]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetMyProfileCover([FromBody] SetProfileCoverRequest request, CancellationToken cancellationToken)
    {
        Guid? guid = Guid.TryParse(GetCallerUserIdStr(), out var parsedGuid) ? parsedGuid : null;
        try
        {
            var result = await _sender.Send(
                new SetMyProfileCoverCommand(guid, GetCallerFirebaseUid(), request.PresetId), cancellationToken);
            return result is null
                ? NotFound(new { message = "Không tìm thấy thông tin hồ sơ của bạn." })
                : Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message, code = "INVALID_PROFILE_COVER_PRESET" });
        }
    }

    /// <summary>
    /// PUT /api/users/me/avatar (multipart/form-data: file) — tải ảnh đại diện từ máy (PNG/JPEG/WebP, tối đa 5 MB).
    /// </summary>
    [HttpPut("me/avatar")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(SetMyAvatarCommandHandler.MaxBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(TextValueResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> SetMyAvatar(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "Thiếu file ảnh đại diện." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken);
        Guid? guid = Guid.TryParse(GetCallerUserIdStr(), out var parsedGuid) ? parsedGuid : null;
        var result = await _sender.Send(
            new SetMyAvatarCommand(guid, GetCallerFirebaseUid(), buffer.ToArray(), $"{Request.Scheme}://{Request.Host}{Request.PathBase}"),
            cancellationToken);
        if (result.IsSuccess)
            return Ok(new TextValueResponse(result.Value));

        return StatusCode(result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => StatusCodes.Status404NotFound,
            ResultErrorCodes.Forbidden => StatusCodes.Status403Forbidden,
            ResultErrorCodes.FileTooLarge => StatusCodes.Status413PayloadTooLarge,
            _ => StatusCodes.Status400BadRequest
        }, new { message = result.ErrorMessage });
    }

    /// <summary>
    /// GET /api/users/{id}/avatar/{sha256} — ảnh đại diện đã tải lên. Không cần đăng nhập vì dùng thẳng trong thẻ img;
    /// URL đổi theo nội dung nên cache được lâu.
    /// </summary>
    [HttpGet("{id:guid}/avatar/{sha256:regex(^[[0-9a-f]]{{64}}$)}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetAvatar(Guid id, string sha256, CancellationToken cancellationToken)
    {
        var stream = await _sender.Send(new GetUserAvatarQuery(id, sha256), cancellationToken);
        if (stream is null)
            return NotFound();

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return File(stream, "image/webp");
    }

    /// <summary>
    /// Lấy chi tiết người dùng theo PostgreSQL Id (chỉ chính người đó hoặc Admin, vì có email và số điện thoại)
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (!IsCallerAdmin() && !(Guid.TryParse(GetCallerUserIdStr(), out var callerId) && callerId == id))
        {
            return ProfileForbidden();
        }

        var query = new GetUserProfileQuery(Id: id);
        var result = await _sender.Send(query, cancellationToken);

        if (result is null)
        {
            return NotFound(new { message = $"Không tìm thấy người dùng với Id: {id}" });
        }

        return Ok(result);
    }

    /// <summary>
    /// Lấy chi tiết người dùng theo Firebase Uid (chỉ chính người đó hoặc Admin)
    /// </summary>
    [HttpGet("firebase/{firebaseUid}")]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByFirebaseUid(string firebaseUid, CancellationToken cancellationToken)
    {
        if (!IsCallerAdmin() && !string.Equals(GetCallerFirebaseUid(), firebaseUid.Trim(), StringComparison.Ordinal))
        {
            return ProfileForbidden();
        }

        var query = new GetUserProfileQuery(FirebaseUid: firebaseUid);
        var result = await _sender.Send(query, cancellationToken);

        if (result is null)
        {
            return NotFound(new { message = $"Không tìm thấy người dùng với FirebaseUid: {firebaseUid}" });
        }

        return Ok(result);
    }

    /// <summary>
    /// Cập nhật Username và Avatar theo PostgreSQL Id (xác thực quyền sở hữu qua token)
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateProfile(Guid id, [FromBody] UpdateUserProfileRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var command = new UpdateUserProfileCommand(
                TargetUserId: id,
                TargetFirebaseUid: null,
                CurrentUserFirebaseUid: GetCallerFirebaseUid(),
                CurrentUserIdStr: GetCallerUserIdStr(),
                Username: request.Username,
                Avatar: request.Avatar,
                PhoneNumber: request.PhoneNumber,
                IsAdmin: IsCallerAdmin()
            );

            var result = await _sender.Send(command, cancellationToken);
            if (result is null)
            {
                return NotFound(new { message = $"Không tìm thấy người dùng với Id: {id}" });
            }

            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Cập nhật Username và Avatar theo Firebase Uid (xác thực quyền sở hữu qua token)
    /// </summary>
    [HttpPut("firebase/{firebaseUid}")]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateProfileByFirebaseUid(string firebaseUid, [FromBody] UpdateUserProfileRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var command = new UpdateUserProfileCommand(
                TargetUserId: null,
                TargetFirebaseUid: firebaseUid,
                CurrentUserFirebaseUid: GetCallerFirebaseUid(),
                CurrentUserIdStr: GetCallerUserIdStr(),
                Username: request.Username,
                Avatar: request.Avatar,
                PhoneNumber: request.PhoneNumber,
                IsAdmin: IsCallerAdmin()
            );

            var result = await _sender.Send(command, cancellationToken);
            if (result is null)
            {
                return NotFound(new { message = $"Không tìm thấy người dùng với FirebaseUid: {firebaseUid}" });
            }

            return Ok(result);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Vô hiệu hóa (Soft Delete) người dùng theo PostgreSQL Id
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> SoftDelete(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var command = new SoftDeleteUserCommand(
                TargetUserId: id,
                TargetFirebaseUid: null,
                CurrentUserFirebaseUid: GetCallerFirebaseUid(),
                CurrentUserIdStr: GetCallerUserIdStr(),
                IsAdmin: IsCallerAdmin()
            );

            var result = await _sender.Send(command, cancellationToken);
            if (result is null)
            {
                return NotFound(new { message = $"Không tìm thấy người dùng với Id: {id}" });
            }

            return Ok(new { message = "Vô hiệu hóa (Soft delete) người dùng thành công." });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    /// <summary>
    /// Vô hiệu hóa (Soft Delete) người dùng theo Firebase Uid
    /// </summary>
    [HttpDelete("firebase/{firebaseUid}")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> SoftDeleteByFirebaseUid(string firebaseUid, CancellationToken cancellationToken)
    {
        try
        {
            var command = new SoftDeleteUserCommand(
                TargetUserId: null,
                TargetFirebaseUid: firebaseUid,
                CurrentUserFirebaseUid: GetCallerFirebaseUid(),
                CurrentUserIdStr: GetCallerUserIdStr(),
                IsAdmin: IsCallerAdmin()
            );

            var result = await _sender.Send(command, cancellationToken);
            if (result is null)
            {
                return NotFound(new { message = $"Không tìm thấy người dùng với FirebaseUid: {firebaseUid}" });
            }

            return Ok(new { message = "Vô hiệu hóa (Soft delete) người dùng thành công." });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }
    /// <summary>
    /// Cập nhật ngôn ngữ đọc ưa thích của người dùng đang đăng nhập (BR-34).
    /// </summary>
    [HttpPut("me/reading-language")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> UpdateMyReadingLanguage(
        [FromBody] UpdateReadingLanguageRequest request, CancellationToken ct)
    {
        var userIdStr = GetCallerUserIdStr();
        if (!Guid.TryParse(userIdStr, out var userId))
            return Unauthorized();

        var result = await _sender.Send(
            new PanelForge.Application.Features.Users.Commands.UpdateReadingLanguage.UpdateReadingLanguageCommand(userId, request.LanguageCode), ct);
        return result.IsSuccess
            ? Ok(new { preferredReadingLanguage = result.Value })
            : BadRequest(new { error = result.ErrorMessage });
    }
}

public record SetProfileCoverRequest(string? PresetId);
public record UpdateReadingLanguageRequest(string? LanguageCode);
