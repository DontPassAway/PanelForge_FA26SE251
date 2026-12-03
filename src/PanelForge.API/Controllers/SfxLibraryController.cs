using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Common;
using PanelForge.Application.Features.SfxLibrary.Commands;
using PanelForge.Application.Features.SfxLibrary.Models;
using PanelForge.Application.Features.SfxLibrary.Queries;
using PanelForge.Domain.Enums;

namespace PanelForge.API.Controllers;

/// <summary>Kho SFX dùng chung và danh mục font (plan 14 §3.0, §3.7). Mọi người đăng nhập đọc, chỉ Admin sửa.</summary>
[ApiController]
[Authorize]
[Route("api/sfx-library")]
public sealed class SfxLibraryController(ISender sender) : ControllerBase
{
    public sealed record SfxEntryRequest(
        string? Key, SfxCategory Category, int Intensity, string? UsageNote,
        IReadOnlyList<SfxVariantRequest>? Variants, int? ExpectedVersion);

    public sealed record SetArchivedRequest(bool Archived, int ExpectedVersion);

    [HttpGet("entries")]
    public async Task<IActionResult> Search(
        [FromQuery] string? q, [FromQuery] SfxCategory? category, [FromQuery] string? language,
        [FromQuery] bool includeArchived = false, [FromQuery] int limit = 20, CancellationToken ct = default)
    {
        var result = await sender.Send(new SearchSfxEntriesQuery(
            q, category, language, includeArchived && User.IsInRole("Admin"), limit), ct);
        return ToAction(result);
    }

    [HttpGet("fonts")]
    public async Task<IActionResult> Fonts(CancellationToken ct) => Ok(await sender.Send(new GetFontCatalogQuery(), ct));

    [HttpPost("entries")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Create(SfxEntryRequest request, CancellationToken ct) =>
        ToAction(await sender.Send(new CreateSfxEntryCommand(
            request.Key ?? string.Empty, request.Category, request.Intensity, request.UsageNote,
            request.Variants ?? []), ct));

    [HttpPut("entries/{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Update(Guid id, SfxEntryRequest request, CancellationToken ct)
    {
        if (request.ExpectedVersion is not { } version)
            return BadRequest(new { message = "Cần phiên bản đang sửa (expectedVersion)." });
        return ToAction(await sender.Send(new UpdateSfxEntryCommand(
            id, version, request.Category, request.Intensity, request.UsageNote, request.Variants ?? []), ct));
    }

    [HttpPut("entries/{id:guid}/archived")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> SetArchived(Guid id, SetArchivedRequest request, CancellationToken ct) =>
        ToAction(await sender.Send(new SetSfxEntryArchivedCommand(id, request.ExpectedVersion, request.Archived), ct));

    private IActionResult ToAction<T>(Result<T> result)
    {
        if (result.IsSuccess) return Ok(result.Value);
        var body = new { message = result.ErrorMessage, code = result.ErrorCode };
        return result.ErrorCode switch
        {
            ResultErrorCodes.NotFound => NotFound(body),
            ResultErrorCodes.Conflict => Conflict(body),
            _ => BadRequest(body)
        };
    }
}
