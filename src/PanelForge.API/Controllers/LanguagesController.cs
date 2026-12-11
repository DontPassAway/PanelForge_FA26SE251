using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PanelForge.Application.Features.Languages;

namespace PanelForge.API.Controllers;

/// <summary>Danh mục ngôn ngữ nội dung (BR-34, Q49). Mở cho khách vì Catalog công khai cũng cần tên ngôn ngữ.</summary>
[ApiController]
[AllowAnonymous]
[Route("api/languages")]
public sealed class LanguagesController(ISender sender) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ContentLanguageDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await sender.Send(new GetContentLanguagesQuery(), ct));
}
