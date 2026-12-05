using FluentAssertions;
using PanelForge.Application.Features.CanvasElements.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Application.CanvasElements;

/// <summary>Plan 14 §3.4 (TASK-14.7): SFX cách mép khung 0 &lt; d &lt; 6px thì cảnh báo, không chặn.</summary>
public class SfxNearPanelEdgeTests
{
    private static readonly Guid PanelId = Guid.NewGuid();
    private static readonly Dictionary<Guid, (double X, double Y, double W, double H)> Panels = new()
    {
        [PanelId] = (100, 100, 500, 400)
    };

    private static List<ElementWarningDto> Warn(double x, double y, string type = "SOUND_EFFECT") =>
        LetteringWarningRules.Evaluate(
            [new ElementState { ElementId = Guid.NewGuid(), ElementType = type, X = x, Y = y, Width = 100, Height = 60, Content = "BÙM", PanelId = PanelId }],
            ReadingDirection.LeftToRight, new Dictionary<Guid, (int, int)>(), panelRects: Panels);

    [Theory]
    [InlineData(103, 200)] // cách mép trái 3px
    [InlineData(300, 437)] // cách mép dưới 3px
    public void SfxJustInsideEdge_IsWarned(double x, double y) =>
        Warn(x, y).Should().ContainSingle(w => w.Code == LetteringWarningRules.SfxNearPanelEdge);

    [Theory]
    [InlineData(200, 200)] // ở giữa khung
    [InlineData(100, 200)] // sát mép đúng 0px
    [InlineData(80, 200)]  // đè hẳn ra ngoài khung
    public void SfxClearOfEdgeOrOverlapping_IsNotWarned(double x, double y) =>
        Warn(x, y).Should().NotContain(w => w.Code == LetteringWarningRules.SfxNearPanelEdge);

    [Fact]
    public void SpeechBalloonNearEdge_IsNotWarned() =>
        Warn(103, 200, "SPEECH_BALLOON").Should().NotContain(w => w.Code == LetteringWarningRules.SfxNearPanelEdge);
}
