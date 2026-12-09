using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.Domain.Services;
using Xunit;
using Box = PanelForge.Domain.Services.PanelReadingOrder.Box;

namespace PanelForge.UnitTests.Domain;

public class PanelReadingOrderTests
{
    // Hàng trên: A trái, B phải; hàng dưới: C rộng cả trang
    private static readonly Box[] TwoOverOne =
    [
        new(0.02, 0.02, 0.47, 0.45),
        new(0.51, 0.02, 0.47, 0.45),
        new(0.02, 0.50, 0.96, 0.48),
    ];

    [Fact]
    public void Manga_ReadsRightToLeftWithinRow_ThenNextRow()
    {
        PanelReadingOrder.Compute(TwoOverOne, ReadingDirection.RightToLeft).Should().Equal(2, 1, 3);
    }

    [Fact]
    public void Comic_ReadsLeftToRightWithinRow_ThenNextRow()
    {
        PanelReadingOrder.Compute(TwoOverOne, ReadingDirection.LeftToRight).Should().Equal(1, 2, 3);
    }

    [Theory]
    [InlineData(ReadingDirection.RightToLeft, new[] { 4, 3, 2, 1, 5 })]
    [InlineData(ReadingDirection.LeftToRight, new[] { 1, 2, 3, 4, 5 })]
    public void RowWithManyPanels_GroupsAllIntoOneRow(ReadingDirection direction, int[] expected)
    {
        Box[] boxes =
        [
            new(0.00, 0.0, 0.24, 0.3),
            new(0.25, 0.0, 0.24, 0.3),
            new(0.50, 0.0, 0.24, 0.3),
            new(0.75, 0.0, 0.24, 0.3),
            new(0.00, 0.4, 1.00, 0.5),
        ];

        PanelReadingOrder.Compute(boxes, direction).Should().Equal(expected);
    }

    [Fact]
    public void StaggeredHeights_SameRowWhenCentersCloserThanHalfTheShorterPanel()
    {
        // Khung phải bắt đầu thấp hơn 0.08 nhưng tâm vẫn cùng hàng; khung dưới cách xa → hàng mới
        Box[] boxes =
        [
            new(0.02, 0.10, 0.47, 0.40),
            new(0.51, 0.02, 0.47, 0.40),
            new(0.02, 0.55, 0.96, 0.40),
        ];

        PanelReadingOrder.Compute(boxes, ReadingDirection.RightToLeft).Should().Equal(2, 1, 3);
        PanelReadingOrder.Compute(boxes, ReadingDirection.LeftToRight).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void TallPanelBesideTwoStacked_EachPanelIsItsOwnRow()
    {
        // Khung cao bên phải cạnh 2 khung xếp chồng bên trái: tâm lệch quá nửa chiều cao khung ngắn nên không cùng hàng;
        // hàng xếp theo đỉnh trên (trùng đỉnh thì khung trái trước) — đúng công thức §1.3
        Box[] boxes =
        [
            new(0.51, 0.02, 0.47, 0.96),
            new(0.02, 0.02, 0.47, 0.30),
            new(0.02, 0.68, 0.47, 0.30),
        ];

        PanelReadingOrder.Compute(boxes, ReadingDirection.RightToLeft).Should().Equal(2, 1, 3);
    }

    [Fact]
    public void Apply_UsesPanelBoundingBoxes_AndPutsUnplacedPanelsLast()
    {
        var left = Panel.Create(Guid.NewGuid(), 1, 1, """{"normalized":{"x":0.02,"y":0.02,"w":0.47,"h":0.45}}""");
        var right = Panel.Create(Guid.NewGuid(), 2, 2, """{"x":612,"y":36,"width":564,"height":810,"unit":"px","pageWidthPx":1200,"pageHeightPx":1800}""");
        var unplaced = Panel.Create(Guid.NewGuid(), 3, 3, "{}");

        PanelReadingOrder.Apply([left, right, unplaced], ReadingDirection.RightToLeft);

        right.ReadingOrder.Should().Be(1);
        left.ReadingOrder.Should().Be(2);
        unplaced.ReadingOrder.Should().Be(3);
    }

    [Fact]
    public void VerticalScrollSeries_UsesProductionDirection()
    {
        // Cuộn dọc chỉ là cách hiển thị: series cuộn dọc vẫn đánh số theo hướng sản xuất của nó
        var series = Series.Create(Guid.NewGuid(), "Webtoon", ReadingDirection.LeftToRight, readerLayout: ReaderLayout.VerticalScroll);

        PanelReadingOrder.Compute(TwoOverOne, series.ReadingDirection).Should().Equal(1, 2, 3);
    }
}
