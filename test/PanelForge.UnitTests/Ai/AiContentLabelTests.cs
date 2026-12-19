using System.Text;
using FluentAssertions;
using Moq;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Assets;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>TASK-425.19 (KE_HOACH mục 14): nhãn IPTC "ảnh có AI" trong PNG/JPEG, gỡ được đúng về file gốc, ảnh vẫn mở được.</summary>
public sealed class AiContentLabelTests
{
    private static byte[] Encode(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(format, 90).ToArray();
    }

    private static int Count(byte[] bytes, string text)
    {
        var s = Encoding.Latin1.GetString(bytes);
        int n = 0, i = 0;
        while ((i = s.IndexOf(text, i, StringComparison.Ordinal)) >= 0) { n++; i += text.Length; }
        return n;
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    public void Embed_IsReadable_StillDecodes_AndStripRestoresOriginal(SKEncodedImageFormat format)
    {
        var original = Encode(format);

        var labeled = AiContentLabel.Embed(original, AiContentLabel.TrainedAlgorithmicMedia);

        labeled.Should().NotEqual(original);
        AiContentLabel.Read(labeled).Should().Be(AiContentLabel.TrainedAlgorithmicMedia);
        AiContentLabel.Read(original).Should().BeNull();
        using (var decoded = SKBitmap.Decode(labeled)) decoded.Should().NotBeNull("file gắn nhãn vẫn là ảnh hợp lệ");
        AiContentLabel.Strip(labeled).Should().Equal(original);
        AiContentLabel.Strip(original).Should().Equal(original);
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    public void EmbedTwice_KeepsExactlyOneLabel_WithTheLatestType(SKEncodedImageFormat format)
    {
        var original = Encode(format);

        var twice = AiContentLabel.Embed(AiContentLabel.Embed(original, AiContentLabel.TrainedAlgorithmicMedia),
            AiContentLabel.CompositeWithTrainedAlgorithmicMedia);

        Count(twice, AiContentLabel.Marker).Should().Be(1);
        AiContentLabel.Read(twice).Should().Be(AiContentLabel.CompositeWithTrainedAlgorithmicMedia);
        AiContentLabel.Strip(twice).Should().Equal(original);
    }

    [Fact]
    public void WebpAndGarbage_AreReturnedUnchanged()
    {
        var webp = Encode(SKEncodedImageFormat.Webp);
        AiContentLabel.Embed(webp, AiContentLabel.TrainedAlgorithmicMedia).Should().Equal(webp);

        byte[] truncatedPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49];
        AiContentLabel.Embed(truncatedPng, AiContentLabel.TrainedAlgorithmicMedia).Should().Equal(truncatedPng);
        byte[] garbage = [1, 2, 3, 4, 5, 6];
        AiContentLabel.Strip(garbage).Should().Equal(garbage);
    }

    [Theory]
    [InlineData(true, SKEncodedImageFormat.Png)]
    [InlineData(false, SKEncodedImageFormat.Png)]
    [InlineData(true, SKEncodedImageFormat.Jpeg)]
    [InlineData(false, SKEncodedImageFormat.Jpeg)]
    [InlineData(true, SKEncodedImageFormat.Webp)]
    [InlineData(false, SKEncodedImageFormat.Webp)]
    [InlineData(true, SKEncodedImageFormat.Webp, true)]
    [InlineData(false, SKEncodedImageFormat.Webp, true)]
    public async Task PageImage_IsLabeledOnlyWhenAiPixelsAreInFinal(bool aiInFinal, SKEncodedImageFormat format,
        bool labeledWebp = false)
    {
        var workspaceId = Guid.NewGuid();
        var chapterId = Guid.NewGuid();
        var page = Page.CreateNew(chapterId, 1, default, 1200, 1800, 300);
        var ink = PipelineStage.Create(Guid.NewGuid(), "Ink", "ink", 3, allowedRole: WorkspaceRole.Artist);
        ink.SetAiImage(AiImageTool.LineArt, true); // điểm ảnh AI vào bản cuối
        var source = PageImageMetadataTests.Sample(format, true, 6, clean: labeledWebp);
        var stored = AiContentLabel.Embed(source, AiContentLabel.TrainedAlgorithmicMedia, publicPage: labeledWebp);
        if (labeledWebp) Assert.Equal(AiContentLabel.TrainedAlgorithmicMedia, AiContentLabel.Read(stored));
        var original = stored.ToArray();
        var asset = Asset.Create(workspaceId, AssetRules.ComputeSha256(stored), stored.Length, AssetRules.DetectImageContentType(stored)!);
        var artwork = AssetReference.Create(asset.Id, workspaceId, chapterId, page.Id, ink.Id, 1, null, "trang.png", Guid.NewGuid(),
            sourceAiImageDraftId: aiInFinal ? Guid.NewGuid() : null);

        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(d => d.Pages).Returns(DbSetMockHelper.CreateDbSetMock(new List<Page> { page }));
        db.Setup(d => d.AssetReferences).Returns(DbSetMockHelper.CreateDbSetMock(new List<AssetReference> { artwork }));
        db.Setup(d => d.Assets).Returns(DbSetMockHelper.CreateDbSetMock(new List<Asset> { asset }));
        db.Setup(d => d.PipelineStages).Returns(DbSetMockHelper.CreateDbSetMock(new List<PipelineStage> { ink }));
        db.Setup(d => d.ChapterSnapshots).Returns(DbSetMockHelper.CreateDbSetMock(new List<ChapterSnapshot>()));
        var storage = new Mock<IAssetStorage>();
        storage.Setup(s => s.OpenReadAsync(asset.StorageKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(stored));

        var image = await PageImageBuilder.BuildAsync(db.Object, storage.Object, new Mock<IPageRepository>().Object,
            new Mock<IPageLetteringCompositor>().Object, page.Id, [artwork.Id], default, lettering: false);

        AiContentLabel.Read(image!.Content).Should().Be(aiInFinal ? AiContentLabel.CompositeWithTrainedAlgorithmicMedia : null);
        Count(image.Content, AiContentLabel.Marker).Should().Be(aiInFinal ? 1 : 0);
        Count(image.Content, "Artist=").Should().Be(0);
        Count(image.Content, "GPS=").Should().Be(0);
        stored.Should().Equal(original);
        storage.Verify(s => s.OpenReadAsync(asset.StorageKey, It.IsAny<CancellationToken>()), Times.Once);
        storage.VerifyNoOtherCalls();
    }
}
