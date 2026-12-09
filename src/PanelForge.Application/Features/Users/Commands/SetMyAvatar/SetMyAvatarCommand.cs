using MediatR;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Users.Commands.SetMyAvatar;

/// <summary>
/// Đặt ảnh đại diện từ file người dùng tải lên. Ảnh được thu nhỏ và mã hoá lại thành WebP (bỏ luôn EXIF/vị trí chụp).
/// Trả URL tuyệt đối vì AvatarUrl được FE và mobile dùng thẳng trong thẻ ảnh.
/// </summary>
public sealed record SetMyAvatarCommand(Guid? CurrentUserId, string? CurrentFirebaseUid, byte[] Content, string ApiBaseUrl)
    : IRequest<Result<string>>;

public sealed class SetMyAvatarCommandHandler(IPanelForgeDbContext db, IAssetStorage storage, IImageThumbnailer thumbnailer)
    : IRequestHandler<SetMyAvatarCommand, Result<string>>
{
    public const int MaxBytes = 5 * 1024 * 1024;
    private const int Width = 400;

    public static string StorageKey(Guid userId, string sha256) => $"avatars/{userId:N}/{sha256}";

    public async Task<Result<string>> Handle(SetMyAvatarCommand cmd, CancellationToken ct)
    {
        var uid = cmd.CurrentFirebaseUid?.Trim();
        var user = cmd.CurrentUserId is { } id ? await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) : null;
        if (user is null && !string.IsNullOrEmpty(uid))
            user = await db.Users.FirstOrDefaultAsync(u => u.FirebaseUid == uid, ct);
        if (user is null)
            return Result<string>.Failure("Không tìm thấy thông tin hồ sơ của bạn.", ResultErrorCodes.NotFound);
        if (user.Role == SystemRole.Admin)
            return Result<string>.Failure("Tài khoản Admin không chỉnh sửa hồ sơ cá nhân tại đây.", ResultErrorCodes.Forbidden);

        if (cmd.Content.Length > MaxBytes)
            return Result<string>.Failure("Ảnh đại diện tối đa 5 MB.", ResultErrorCodes.FileTooLarge);
        if (AssetRules.DetectImageContentType(cmd.Content) is null)
            return Result<string>.Failure("Chỉ nhận ảnh PNG, JPEG hoặc WebP.", ResultErrorCodes.Validation);
        if (AssetRules.ExceedsPixelLimit(cmd.Content))
            return Result<string>.Failure(AssetRules.ImageTooLargeMessage, ResultErrorCodes.Validation);
        using var source = new MemoryStream(cmd.Content);
        if (thumbnailer.CreateWebp(source, Width) is not { } webp)
            return Result<string>.Failure("Không đọc được ảnh này. Hãy chọn ảnh khác.", ResultErrorCodes.Validation);

        var sha = AssetRules.ComputeSha256(webp);
        await storage.SaveAsync(StorageKey(user.Id, sha), webp,
            new AssetObjectInfo("image/webp", new Dictionary<string, string> { ["kind"] = "avatar" }), ct);

        var url = $"{cmd.ApiBaseUrl}/api/users/{user.Id}/avatar/{sha}";
        user.UpdateProfile(user.FullName, user.PhoneNumber, url);
        await db.SaveChangesAsync(ct);
        return Result<string>.Success(url);
    }
}
