using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using PanelForge.API.Controllers;
using Xunit;

namespace PanelForge.UnitTests.API;

public class TranslationsControllerTests
{
    private readonly TranslationsController _controller = new();

    [Fact]
    public void Translate_ValidRequest_ReturnsServiceUnavailable()
    {
        var result = _controller.Translate(new TranslateRequest("Hello", "en", "vi"));

        var response = result.Should().BeOfType<ObjectResult>().Subject;
        response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
    }

    [Theory]
    [InlineData(null, "en", "vi")]
    [InlineData(" ", "en", "vi")]
    [InlineData("Hello", null, "vi")]
    [InlineData("Hello", "en", null)]
    [InlineData("Hello", "xx", "vi")]
    [InlineData("Hello", "en", "xx")]
    public void Translate_InvalidRequest_ReturnsBadRequest(string? text, string? source, string? target)
    {
        _controller.Translate(new TranslateRequest(text, source, target))
            .Should().BeOfType<BadRequestObjectResult>();
    }

    [Fact]
    public void Translate_MissingOrOversizedRequest_ReturnsBadRequest()
    {
        _controller.Translate(null).Should().BeOfType<BadRequestObjectResult>();
        _controller.Translate(new TranslateRequest(new string('a', 4001), "en", "vi"))
            .Should().BeOfType<BadRequestObjectResult>();
    }
}
