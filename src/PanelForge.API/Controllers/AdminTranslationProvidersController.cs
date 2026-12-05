using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Translation;
using PanelForge.Domain.Entities.Content;

namespace PanelForge.API.Controllers;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/admin/translation-providers")]
public sealed class AdminTranslationProvidersController(
    TranslationProviderAvailability availability, TranslationProviderHealthCheck health) : ControllerBase
{
    public sealed record SetProviderStateRequest(bool? Enabled);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(await availability.ListAsync(ct));

    [HttpPut("{provider}")]
    public async Task<IActionResult> SetEnabled(TranslationProvider provider, SetProviderStateRequest request, CancellationToken ct)
    {
        if (request.Enabled is not { } enabled) return BadRequest(new { message = "Cần trạng thái bật hoặc tắt." });
        var result = await availability.SetEnabledAsync(provider, enabled, ct);
        if (result.IsSuccess) return Ok(result.Value);
        var body = new { message = result.ErrorMessage, code = result.ErrorCode };
        return result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(body),
            ResultErrorCodes.Conflict => Conflict(body),
            _ => BadRequest(body)
        };
    }

    [HttpPost("{provider}/test")]
    [EnableRateLimiting("translation-probe")]
    public async Task<IActionResult> Test(TranslationProvider provider, CancellationToken ct)
    {
        if (!Enum.IsDefined(provider)) return NotFound();
        return Ok(await health.CheckAsync(provider, ct, includeDisabled: true));
    }
}
