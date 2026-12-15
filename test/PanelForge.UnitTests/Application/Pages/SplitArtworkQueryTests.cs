using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Pages.Queries.SplitArtwork;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Pages;

public class SplitArtworkQueryTests
{
    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
    private static readonly byte[] JpegHeader = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10];
    private static readonly byte[] WebpHeader = "RIFF\0\0\0\0WEBP"u8.ToArray();

    private readonly DomainSeries _series = DomainSeries.Create(Guid.NewGuid(), "S", ReadingDirection.RightToLeft);
    private readonly Page _page;
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly Mock<IPanelSplitter> _splitter = new();

    public SplitArtworkQueryTests()
    {
        var chapter = Chapter.Create(_series.Id, 1);
        _page = Page.CreateNew(chapter.Id, 1, default, 1200, 1800, 300);
        _db.Setup(d => d.Series).Returns(DbSetMockHelper.CreateDbSetMock(new List<DomainSeries> { _series }));
        _db.Setup(d => d.Chapters).Returns(DbSetMockHelper.CreateDbSetMock(new List<Chapter> { chapter }));
        _db.Setup(d => d.Pages).Returns(DbSetMockHelper.CreateDbSetMock(new List<Page> { _page }));
        _db.Setup(d => d.UploadLimitPolicies).Returns(DbSetMockHelper.CreateDbSetMock(new List<UploadLimitPolicy>()));
    }

    private Task<Result<PanelSplitResult>> Handle(Guid pageId, byte[]? bytes = null) =>
        new SplitArtworkQueryHandler(_db.Object, _splitter.Object)
            .Handle(new SplitArtworkQuery(pageId, new MemoryStream(bytes ?? PngHeader), "p.png"), CancellationToken.None);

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
            new SplitArtworkQuery(_page.Id, new MemoryStream(PngHeader), "p.png", UploadLimitPolicy.DefaultArtworkMaxBytes + 1),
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
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidImageException("File không phải ảnh hợp lệ."));

        var result = await Handle(_page.Id);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task ValidImage_ReturnsSplitterResult()
    {
        _splitter.Setup(s => s.SplitAsync(It.Is<Stream>(st => st.Position == 0), "p.png", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PanelSplitResult(10, 20, [new SplitPanelDto(1, [0, 0, 10, 20])], []));

        var result = await Handle(_page.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Panels.Should().ContainSingle().Which.Bbox.Should().Equal(0, 0, 10, 20);
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("webp")]
    public async Task ValidJpegAndWebpMagicBytes_ReachSplitter(string kind)
    {
        var header = kind == "jpeg" ? JpegHeader : WebpHeader;
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), "p.png", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PanelSplitResult(10, 20, [], []));

        var result = await Handle(_page.Id, bytes: header);

        result.IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(ReadingDirection.RightToLeft, new[] { 600, 0, 0 })]
    [InlineData(ReadingDirection.LeftToRight, new[] { 0, 600, 0 })]
    public async Task OrdersPanelsBySeriesDirection_AndRemapsBubbles(ReadingDirection direction, int[] expectedX)
    {
        _series.UpdateDetails("S", null, direction);
        // Bộ tách trả trên → dưới, trái → phải; bong bóng nằm ở khung bên phải hàng trên (số hiệu 2)
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), "p.png", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PanelSplitResult(1200, 1800,
                [
                    new SplitPanelDto(1, [0, 0, 580, 800]),
                    new SplitPanelDto(2, [600, 0, 600, 800]),
                    new SplitPanelDto(3, [0, 900, 1200, 800]),
                ],
                [new SplitBubbleDto(2, [700, 100, 100, 60], [])]));

        var result = await Handle(_page.Id);

        result.Value!.Panels.Select(p => p.Order).Should().Equal(1, 2, 3);
        result.Value.Panels.Select(p => p.Bbox[0]).Should().Equal(expectedX);
        result.Value.Bubbles.Should().ContainSingle().Which.PanelOrder
            .Should().Be(direction == ReadingDirection.RightToLeft ? 1 : 2);
    }

    [Fact]
    public async Task UnexpectedSplitterFailure_IsNotSwallowed()
    {
        _splitter.Setup(s => s.SplitAsync(It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("native crash"));

        await FluentActions.Awaiting(() => Handle(_page.Id)).Should().ThrowAsync<InvalidOperationException>();
    }
}
