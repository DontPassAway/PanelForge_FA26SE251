using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using PanelForge.API.Controllers;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Application.Features.Chapters.Models;
using PanelForge.Domain.Enums;
using System.Security.Claims;

namespace PanelForge.UnitTests.API;

public sealed class TranslationPageReviewApiTests
{
    private readonly Mock<IMediator> _mediator = new(MockBehavior.Strict);
    private readonly Guid _chapter = Guid.NewGuid();
    private readonly Guid _page = Guid.NewGuid();
    private readonly Guid _caller = Guid.NewGuid();

    private ChapterEditionsController Controller() => new(_mediator.Object)
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, _caller.ToString())], "test"))
            }
        }
    };

    [Fact]
    public async Task SubmitPageReturns200WithPageReview()
    {
        var submitted = new PageTranslationReviewDto(Guid.NewGuid(), Guid.NewGuid(), _chapter, _page, "en",
            PageTranslationStatus.Submitted, _caller, null, DateTime.UtcNow, null, null, null, null);
        _mediator.Setup(m => m.Send(new SubmitPageTranslationCommand(_chapter, "en", _page, _caller), default))
            .ReturnsAsync(Result<PageTranslationReviewDto>.Success(submitted));

        var result = await Controller().SubmitPageTranslation(_chapter, "en", _page, default);

        result.Should().BeOfType<OkObjectResult>().Which.Value.Should().Be(submitted);
    }

    [Fact]
    public async Task SelfReviewReturns403()
    {
        _mediator.Setup(m => m.Send(new ReviewPageTranslationCommand(_chapter, "en", _page, _caller,
                PageTranslationReviewAction.Approve, null, null), default))
            .ReturnsAsync(Result<PageTranslationReviewDto>.Failure("Self review", ResultErrorCodes.Forbidden));

        var result = await Controller().ReviewPageTranslation(_chapter, "en", _page, new(PageTranslationReviewAction.Approve), default);

        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
    }

    [Fact]
    public async Task ApproveBeforePagesAreReadyReturns409()
    {
        _mediator.Setup(m => m.Send(new ApproveEditionCommand(_chapter, "en", _caller), default))
            .ReturnsAsync(Result<ChapterEditionDto>.Failure("Pages still pending", ResultErrorCodes.Conflict));

        var result = await Controller().ApproveEdition(_chapter, "en", default);

        result.Should().BeOfType<ConflictObjectResult>();
    }
}
