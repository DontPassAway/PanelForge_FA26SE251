using System.Globalization;
using System.Text.Json;
using PanelForge.Application.Common;
using PanelForge.Application.Features.AiImages.Common;
using PanelForge.Domain.Entities.Content;
using Xunit;

namespace PanelForge.UnitTests.Ai;

public sealed class PageGeometryTests
{
    private static readonly PageCanvas[] Canvases =
    [
        new(1024, 1024), new(832, 1248), new(1248, 832), new(864, 1184), new(1184, 864),
        new(896, 1152), new(1152, 896), new(768, 1344), new(1344, 768), new(1536, 672)
    ];

    private static Panel Make(string json, int order = 1) => Panel.Create(Guid.NewGuid(), order, order, json);

    private static Panel Px(double x = 100, double y = 100, double width = 300, double height = 300, int order = 1) =>
        Make(JsonSerializer.Serialize(new { x, y, width, height, unit = "px" }), order);

    private static Result<PageGeometry> Read(params Panel[] panels) => PageGeometry.Read(1000, 1000, panels, Canvases);

    private static void Error(Result<PageGeometry> result, string code, params Panel[] panels)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(code, result.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        if (panels.Length > 0)
            Assert.Equal(panels.Select(p => p.Id).Order(), Assert.IsType<Guid[]>(result.ErrorDetails).Order());
    }

    [Theory]
    [InlineData("""{"unit":"px","x":200,"y":50,"width":600,"height":150,"pageWidthPx":2000,"pageHeightPx":500}""")]
    [InlineData("""{"coordinateSpace":"page-normalized","x":0.1,"y":0.1,"w":0.3,"h":0.3}""")]
    [InlineData("""{"unit":"%","x":10,"y":10,"w":30,"h":30,"corners":[]}""")]
    [InlineData("""{"unit":"percent","x":10,"y":10,"width":30,"height":30}""")]
    [InlineData("""{"normalized":{"coordinateSpace":"page-normalized","x":0.1,"y":0.1,"w":0.3,"h":0.3}}""")]
    [InlineData("""{"x":101.5,"y":100,"width":300,"height":300,"unit":"px","pageWidthPx":1000,"pageHeightPx":1000,"normalized":{"coordinateSpace":"page","x":0.1,"y":0.1,"w":0.3,"h":0.3},"corners":null,"borderless":false}""")]
    public void EquivalentBoxesProduceSameSlotAndHash(string json)
    {
        var panel = Px();
        var before = Read(panel).Value!;
        panel.UpdateBoundingBox(json);
        var after = Read(panel).Value!;
        Assert.Equal(new PageSlot(panel.Id, 1, .1, .1, .3, .3), Assert.Single(after.Slots));
        Assert.Equal(PageGeometry.Hash(before), PageGeometry.Hash(after));
    }

    [Theory]
    [InlineData("{", "PANEL_BOX_INVALID")]
    [InlineData("null", "PANEL_BOX_INVALID")]
    [InlineData("{}", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":100,"y":100,"width":300,"unit":"px"}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":1e500,"y":100,"width":300,"height":300,"unit":"px"}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":100,"y":100,"w":300,"h":300,"unit":"px","pageHeightPx":0}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":100,"y":100,"w":-1,"h":300,"unit":"px"}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":100,"y":100,"w":300,"h":300,"unit":"px","corners":{}}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":100,"y":100,"w":300,"h":300,"unit":"px","borderless":"true"}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"normalized":{"coordinateSpace":"page","x":0.1,"y":0.1,"w":0.3}}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":0,"y":0,"w":101,"h":50,"unit":"%"}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":0,"y":0,"w":2,"h":1,"coordinateSpace":"page-normalized"}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"normalized":{"x":0,"y":0,"w":20,"h":30,"coordinateSpace":"page"}}""", "PANEL_BOX_INVALID")]
    [InlineData("""{"x":0,"y":0,"width":100,"height":100}""", "PANEL_UNIT_AMBIGUOUS")]
    [InlineData("""{"x":0.1,"y":0.1,"w":0.3,"h":0.3}""", "PANEL_UNIT_AMBIGUOUS")]
    [InlineData("""{"normalized":{"x":0.1,"y":0.1,"w":0.3,"h":0.3}}""", "PANEL_UNIT_AMBIGUOUS")]
    [InlineData("""{"unit":"px","x":100,"y":100,"w":300,"h":300,"coordinateSpace":"page-normalized"}""", "PANEL_UNIT_AMBIGUOUS")]
    [InlineData("""{"unit":"px","x":101,"y":100,"w":301,"h":300,"normalized":{"coordinateSpace":"page","x":0.1,"y":0.1,"w":0.3,"h":0.3}}""", "PANEL_UNIT_AMBIGUOUS")]
    [InlineData("""{"unit":"px","x":100,"y":100,"w":0,"h":300}""", "PANEL_ZERO_AREA")]
    [InlineData("""{"unit":"px","x":100,"y":100,"w":300,"h":0,"normalized":{"coordinateSpace":"page","x":0.1,"y":0.1,"w":0.3,"h":0.001}}""", "PANEL_ZERO_AREA")]
    [InlineData("""{"unit":"px","x":100,"y":100,"w":300,"h":300,"corners":[{"x":1,"y":2}]}""", "PANEL_NOT_RECTANGULAR")]
    [InlineData("""{"unit":"px","x":0,"y":0,"w":1000,"h":1000,"borderless":true}""", "PANEL_BORDERLESS")]
    public void RejectsInvalidBox(string json, string code)
    {
        var panel = Make(json);
        Error(Read(panel), code, panel);
    }

    [Fact]
    public void ReportsOnlyHighestPriorityAndAllItsPanels()
    {
        var a = Make("{}");
        var b = Make("[]", 3);
        Error(Read(Px(0), Px(width: 0), a, b), "PANEL_BOX_INVALID", a, b);
        var left = Px(.49);
        var bottom = Px(y: 699.6);
        var outside = Px(701);
        Error(Read(left, bottom, outside, Px()), "PANEL_TOUCHES_PAGE_EDGE", left, bottom, outside);
    }

    [Fact]
    public void ChecksBothAxesAfterRoundingEdges()
    {
        var a = Px(width: 300.4);
        var b = Px(403.49);
        var c = Px(y: 400);
        Error(Read(a, b, c), "PANEL_GUTTER_TOO_NARROW", a, b, c);
        Assert.True(Read(a, Px(403.51), Px(401, 404)).IsSuccess);
        var inside = Px(150, 150, 200, 200);
        var overlap = Px(399, 399);
        Error(Read(a, inside, overlap, Px(y: 701, height: 200)), "PANEL_OVERLAP", a, inside, overlap);
    }

    [Fact]
    public void RequiresSizePanelsAndCompatibleCanvas()
    {
        Error(PageGeometry.Read(0, 100, [], Canvases), "PAGE_SIZE_MISSING");
        Error(Read(), "PAGE_NO_PANELS");
        Error(PageGeometry.Read(1000, 5000, [Px()], Canvases), "PAGE_ASPECT_UNSUPPORTED");
        Error(PageGeometry.Read(1000, 1000, [Px()], []), "PAGE_ASPECT_UNSUPPORTED");
        Assert.True(PageGeometry.Read(750, 1000, [Px()], [new(1024, 1024)]).IsSuccess);
        Error(PageGeometry.Read(749, 1000, [Px()], [new(1024, 1024)]), "PAGE_ASPECT_UNSUPPORTED");
    }

    [Fact]
    public void FitsPageInsideClosestCanvasBeforeCheckingShortSide()
    {
        var portrait = PageGeometry.Read(1000, 1500, [Px()], Canvases).Value!;
        Assert.Equal(new PageCanvas(832, 1248), portrait.Canvas);
        var a = Px(width: 319);
        var b = Px(500, height: 319);
        Error(PageGeometry.Read(2048, 1600, [a, b], [new(1024, 1024)]), "PANEL_TOO_SMALL", a, b);
        Assert.True(PageGeometry.Read(2048, 1600, [Px(width: 320, height: 320)], [new(1024, 1024)]).IsSuccess);
    }

    [Fact]
    public void SnapshotAndHashAreStableAcrossCultureOrderCanvasAndSubprecisionChanges()
    {
        var a = Px(order: 2);
        var b = Px(500);
        var geometry = Read(a, b).Value!;
        Assert.Equal(b.Id, geometry.Slots[0].PanelId);
        var hash = PageGeometry.Hash(geometry);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        var copy = JsonSerializer.Deserialize<PageGeometry>(JsonSerializer.Serialize(geometry))!;
        Assert.Equal(hash, PageGeometry.Hash(copy with { Canvas = new(900, 900), Slots = copy.Slots.Reverse().ToArray() }));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
            Assert.Equal(hash, PageGeometry.Hash(Read(b, a).Value!));
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Assert.NotEqual(hash, PageGeometry.Hash(geometry with { PageHeightPx = 1001 }));
        Assert.NotEqual(hash, PageGeometry.Hash(Read(a, Px(500)).Value!));
        a.UpdateBoundingBox(Px(100.01).BoundingBox);
        Assert.Equal(hash, PageGeometry.Hash(Read(a, b).Value!));
        a.UpdateBoundingBox(Px(101).BoundingBox);
        Assert.NotEqual(hash, PageGeometry.Hash(Read(a, b).Value!));
        a.UpdateBoundingBox(Px().BoundingBox);
        a.UpdateReadingOrder(3);
        Assert.NotEqual(hash, PageGeometry.Hash(Read(a, b).Value!));
    }
}
