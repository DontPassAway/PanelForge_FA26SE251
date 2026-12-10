using System.Runtime.CompilerServices;
using FluentAssertions;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Content;
using PanelForge.Infrastructure.Exports;
using SkiaSharp;
using Xunit;

namespace PanelForge.UnitTests.Infrastructure.Exports;

/// <summary>
/// Plan 14 §3.2 (TASK-14.2 #3): ảnh golden cho 7 dáng SFX. So từng điểm ảnh với dung sai khử răng cưa.
/// Đổi công thức hoặc cách vẽ có chủ đích thì chạy lại với biến môi trường PANELFORGE_UPDATE_GOLDEN=1,
/// xem bằng mắt các file trong TestData/sfx-golden rồi commit kèm.
/// </summary>
public class SkiaSfxWarpGoldenTests
{
    private const int PageW = 600, PageH = 300;

    /// <summary>Một điểm ảnh coi là khác khi lệch kênh quá ngưỡng này (khử răng cưa khác nhau giữa máy).</summary>
    private const int ChannelTolerance = 48;

    /// <summary>Tỉ lệ điểm ảnh khác tối đa trên toàn ảnh.</summary>
    private const double MaxDiffRatio = 0.002;

    private static readonly string[] AllWarps = ["none", "arc", "arch", "wave", "bulge", "flag", "rise"];

    public static IEnumerable<object[]> Warps => AllWarps.Select(w => new object[] { w });

    private static string GoldenDir([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "TestData", "sfx-golden");

    private static byte[] Render(string warp)
    {
        using var bmp = new SKBitmap(PageW, PageH);
        bmp.Erase(SKColors.White);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        var style = new TextStyle("Bangers", 64, Color: "#111111", StrokeColor: "#FFFFFF", StrokeWidth: 2,
            BalloonShape: "none", FillOpacity: 0, BorderWidth: 0,
            OuterStrokeColor: "#E11D48", OuterStrokeWidth: 3,
            Warp: warp == "none" ? null : warp, WarpAmount: warp == "none" ? null : 0.6, Skew: 8);
        return new SkiaPageLetteringCompositor().Compose(
            new ExportPageImage(1, data.ToArray(), "image/png"), PageW, PageH,
            [new ExportLetteringElement("SOUND_EFFECT", 150, 75, 300, 150, 0, 1, "BOOOOM", style)]).Content;
    }

    [Theory]
    [MemberData(nameof(Warps))]
    public void Warp_MatchesGoldenImage(string warp)
    {
        var actual = Render(warp);
        var path = Path.Combine(GoldenDir(), $"{warp}.png");
        if (Environment.GetEnvironmentVariable("PANELFORGE_UPDATE_GOLDEN") == "1")
        {
            Directory.CreateDirectory(GoldenDir());
            File.WriteAllBytes(path, actual);
        }
        File.Exists(path).Should().BeTrue($"thiếu ảnh golden {path}; chạy với PANELFORGE_UPDATE_GOLDEN=1");

        using var expected = SKBitmap.Decode(File.ReadAllBytes(path));
        using var got = SKBitmap.Decode(actual);
        got.Width.Should().Be(expected.Width);
        got.Height.Should().Be(expected.Height);

        var diff = 0;
        for (var y = 0; y < got.Height; y++)
        for (var x = 0; x < got.Width; x++)
        {
            SKColor a = got.GetPixel(x, y), b = expected.GetPixel(x, y);
            if (Math.Abs(a.Red - b.Red) > ChannelTolerance || Math.Abs(a.Green - b.Green) > ChannelTolerance
                || Math.Abs(a.Blue - b.Blue) > ChannelTolerance)
                diff++;
        }
        ((double)diff / (got.Width * got.Height)).Should().BeLessThanOrEqualTo(MaxDiffRatio, $"dáng {warp} lệch ảnh golden");
    }

    [Fact]
    public void Goldens_DifferFromEachOther()
    {
        var hashes = AllWarps.Select(w => Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(GoldenDir(), $"{w}.png")))));
        hashes.Should().OnlyHaveUniqueItems();
    }
}
