using System.ComponentModel.DataAnnotations;

namespace PanelForge.Application.Features.Users.Models;

public record UpdateUserProfileRequest
{
    [Required(ErrorMessage = "Username là bắt buộc.")]
    [MaxLength(30, ErrorMessage = "Username không được vượt quá 30 ký tự.")]
    public string Username { get; init; } = default!;

    [MaxLength(2048, ErrorMessage = "Đường dẫn Avatar không được vượt quá 2048 ký tự.")]
    public string? Avatar { get; init; }

    /// <summary>null = giữ số hiện tại; chuỗi rỗng = xoá số.</summary>
    [RegularExpression(@"^[+(]?[0-9][0-9\s().-]{6,18}$", ErrorMessage = "Số điện thoại không đúng định dạng.")]
    public string? PhoneNumber { get; init; }
}
