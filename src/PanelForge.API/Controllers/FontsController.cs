using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Features.Fonts;

namespace PanelForge.API.Controllers;

/// <summary>Danh mục font chữ thoại và SFX (plan 14 §3.7). Mọi người đăng nhập đều đọc được.</summary>
[ApiController]
[Authorize]
[Route("api/fonts")]
public sealed class FontsController(ISender sender) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await sender.Send(new GetFontCatalogQuery(), ct));
}
