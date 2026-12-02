using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace PanelForge.API.Controllers;

/// <summary>
/// Endpoint tương thích cho nút dịch nhanh cũ trong lúc chuyển sang luồng gợi ý dịch.
/// </summary>
[ApiController]
[Authorize]
[Route("api/[controller]")]
public sealed class TranslationsController : ControllerBase
{
    private const int MaxTextLength = 4000;
    private static readonly HashSet<string> SupportedLanguages = new(StringComparer.OrdinalIgnoreCase) { "en", "vi" };

    /// <summary>
    /// POST /api/translations/translate — Dịch văn bản giữa tiếng Anh và tiếng Việt.
    /// </summary>
    [HttpPost("translate")]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public IActionResult Translate([FromBody] TranslateRequest? request)
    {
        if (request is null)
        {
            return BadRequest(new { error = "Yêu cầu dịch không hợp lệ.", message = "Yêu cầu dịch không hợp lệ." });
        }

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return BadRequest(new { error = "Văn bản cần dịch không được để trống.", message = "Văn bản cần dịch không được để trống." });
        }

        if (request.Text.Length > MaxTextLength)
        {
            return BadRequest(new { error = $"Văn bản vượt quá giới hạn độ dài ({MaxTextLength} ký tự).", message = $"Văn bản vượt quá giới hạn độ dài ({MaxTextLength} ký tự)." });
        }

        if (string.IsNullOrWhiteSpace(request.SourceLanguage) || !SupportedLanguages.Contains(request.SourceLanguage.Trim()))
        {
            return BadRequest(new { error = "Ngôn ngữ nguồn không được hỗ trợ. Chỉ hỗ trợ 'en' và 'vi'.", message = "Ngôn ngữ nguồn không được hỗ trợ. Chỉ hỗ trợ 'en' và 'vi'." });
        }

        if (string.IsNullOrWhiteSpace(request.TargetLanguage) || !SupportedLanguages.Contains(request.TargetLanguage.Trim()))
        {
            return BadRequest(new { error = "Ngôn ngữ đích không được hỗ trợ. Chỉ hỗ trợ 'en' và 'vi'.", message = "Ngôn ngữ đích không được hỗ trợ. Chỉ hỗ trợ 'en' và 'vi'." });
        }

        const string message = "Dịch máy hiện chưa khả dụng. Bạn vẫn có thể nhập bản dịch thủ công.";
        return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = message, message });
    }
}

public sealed record TranslateRequest(
    string? Text,
    string? SourceLanguage,
    string? TargetLanguage);
