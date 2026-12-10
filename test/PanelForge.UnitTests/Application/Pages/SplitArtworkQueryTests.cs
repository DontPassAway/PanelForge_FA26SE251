using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Pages.Queries.SplitArtwork;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Pages;

public class SplitArtworkQueryTests
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
    private static readonly byte[] JpegHeader = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
    private static readonly byte[] WebpHeader = "RIFF\0\0\0\0WEBP"u8.ToArray();

    private readonly Page _page = Page.CreateNew(Guid.NewGuid(), 1, default, 1200, 1800, 300);
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly Mock<IPanelSplitter> _splitter = new();

    public SplitArtworkQueryTests()
    {
        _db.Setup(d => d.Pages).Returns(DbSetMockHelper.CreateDbSetMock(new List<Page> { _page }));
        _db.Setup(d => d.UploadLimitPolicies).Returns(DbSetMockHelper.CreateDbSetMock(new List<UploadLimitPolicy>()));
    }

    private Task<Result<PanelSplitResult>> Handle(
        Guid pageId,
        byte[]? bytes = null,
        bool rightToLeft = true,
        ReadingDirection? readingDirection = null) =>
        new SplitArtworkQueryHandler(_db.Object, _splitter.Object)
            .Handle(
                new SplitArtworkQuery(pageId, new MemoryStream(bytes ?? PngHeader), "p.png", rightToLeft, ReadingDirection: readingDirection),
                CancellationToken.None);

    [Fact]
    public async Task UnknownPage_ReturnsNotFound_WithoutCallingSplitter()
    {
        var result = await Handle(Guid.NewGuid());

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        _splitter.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task OverArtworkLimit_ReturnsFileTooLarge_WithoutCallingSplitter()
    {
        var result = await new SplitArtworkQueryHandler(_db.Object, _splitter.Object).Handle(
            new SplitArtworkQuery(_page.Id, new MemoryStream(PngHeader), "p.png", true, UploadLimitPolicy.DefaultArtworkMaxBytes + 1),
            CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.FileTooLarge);
        _splitter.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SpoofedImageMagicBytes_ReturnsValidation_WithoutCallingSplitter()
    {
        var result = await Handle(_page.Id, bytes: "not a real png"u8.ToArray());

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _splitter.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task InvalidImage_ReturnsValidation()
    {
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), It.IsAny<string>(), ReadingDirection.RightToLeft, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidImageException("File không phải ảnh hợp lệ."));

        var result = await Handle(_page.Id);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task ValidImage_ReturnsSplitterResult()
    {
        var expected = new PanelSplitResult(10, 20, [new SplitPanelDto(1, [0, 0, 10, 20])], []);
        _splitter.Setup(s => s.SplitAsync(
                It.Is<Stream>(st => st.Position == 0),
                "p.png",
                ReadingDirection.RightToLeft,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var result = await Handle(_page.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeSameAs(expected);
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("webp")]
    public async Task ValidJpegAndWebpMagicBytes_ReachSplitter(string kind)
    {
        var header = kind == "jpeg" ? JpegHeader : WebpHeader;
        var expected = new PanelSplitResult(10, 20, [], []);
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), "p.png", ReadingDirection.LeftToRight, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var result = await Handle(_page.Id, bytes: header, rightToLeft: false);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeSameAs(expected);
    }

    [Fact]
    public async Task VerticalReadingDirection_OverridesRightToLeftFlag()
    {
        var expected = new PanelSplitResult(10, 20, [], []);
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), "p.png", ReadingDirection.Vertical, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var result = await Handle(_page.Id, rightToLeft: true, readingDirection: ReadingDirection.Vertical);

        result.IsSuccess.Should().BeTrue();
        _splitter.Verify(s => s.SplitAsync(It.IsAny<Stream>(), "p.png", ReadingDirection.Vertical, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UnexpectedSplitterFailure_IsNotSwallowed()
    {
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), It.IsAny<string>(), ReadingDirection.RightToLeft, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("native crash"));

        await FluentActions.Awaiting(() => Handle(_page.Id)).Should().ThrowAsync<InvalidOperationException>();
    }
}
