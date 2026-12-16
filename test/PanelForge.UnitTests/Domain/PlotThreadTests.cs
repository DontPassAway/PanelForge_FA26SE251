using FluentAssertions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Story;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.Domain;

/// <summary>Spec V3 §7.4–7.5: ngữ pháp S (H|E|R)* P?, L1, L3–L7, L9–L11, B1–B4, §11-A1, §11-A2.</summary>
public class PlotThreadTests
{
    private static readonly Guid SeriesId = Guid.NewGuid();
    private static readonly Guid Writer = Guid.NewGuid();
    private readonly Chapter _ch1 = Chapter.Create(SeriesId, 1);
    private readonly Chapter _ch2 = Chapter.Create(SeriesId, 2);
    private readonly Chapter _ch3 = Chapter.Create(SeriesId, 3);

    private Func<PlotThreadBeat, ReadingPosition> Positions(params ScriptLine[] lines) => b => new(
        new[] { _ch1, _ch2, _ch3 }.Single(c => c.Id == b.ChapterId).ChapterNumber,
        lines.FirstOrDefault(l => l.Id == b.ScriptLineId)?.LineOrder);

    private PlotThread NewThread(PlotThreadKind kind = PlotThreadKind.Subplot, Chapter? setupIn = null) =>
        PlotThread.Create(SeriesId, "Chiếc nhẫn", kind, Writer, new BeatAnchor(setupIn ?? _ch1), null);

    [Fact]
    public void Create_OpensWithOneSetup()
    {
        var t = NewThread();
        t.Status.Should().Be(PlotThreadStatus.Open);
        t.Beats.Should().ContainSingle(b => b.BeatKind == PlotBeatKind.Setup);
        t.OpenedInChapterId.Should().Be(_ch1.Id);
    }

    [Fact]
    public void L5_SecondSetup_AndFirstBeatNotSetup_AreBlocked()
    {
        var t = NewThread();
        FluentActions.Invoking(() => t.AddBeat(PlotBeatKind.Setup, new(_ch2), Writer, Positions()))
            .Should().Throw<InvalidOperationException>().WithMessage("L5*");

        t.RetractBeat(t.Beats.Single().Id, Writer, "neo nhầm");
        FluentActions.Invoking(() => t.AddBeat(PlotBeatKind.Hint, new(_ch2), Writer, Positions()))
            .Should().Throw<InvalidOperationException>().WithMessage("L5*");
        t.AddBeat(PlotBeatKind.Setup, new(_ch2), Writer, Positions());
        t.OpenedInChapterId.Should().Be(_ch2.Id);
    }

    [Fact]
    public void Payoff_Resolves_ThenL4BlocksMoreBeats_RetractReopens()
    {
        var t = NewThread();
        t.AddBeat(PlotBeatKind.Payoff, new(_ch3), Writer, Positions());
        (t.Status, t.ResolvedInChapterId).Should().Be((PlotThreadStatus.Resolved, _ch3.Id));

        FluentActions.Invoking(() => t.AddBeat(PlotBeatKind.Hint, new(_ch3), Writer, Positions()))
            .Should().Throw<InvalidOperationException>().WithMessage("L4*");

        var payoff = t.Beats.Single(b => b.BeatKind == PlotBeatKind.Payoff);
        FluentActions.Invoking(() => t.RetractBeat(payoff.Id, Writer, " ")).Should().Throw<ArgumentException>();
        t.RetractBeat(payoff.Id, Writer, "ghi nhầm P");
        (t.Status, t.ResolvedInChapterId).Should().Be((PlotThreadStatus.Open, (Guid?)null));
        payoff.IsLive.Should().BeFalse();
    }

    [Fact]
    public void Reopen_ResolvedNeedsReason_AbandonedIsFinal()
    {
        var t = NewThread();
        t.AddBeat(PlotBeatKind.Payoff, new(_ch2), Writer, Positions());
        FluentActions.Invoking(() => t.Reopen("")).Should().Throw<ArgumentException>();
        t.Reopen("Cú lật: nhẫn là giả");
        t.Status.Should().Be(PlotThreadStatus.Open);
        t.AddBeat(PlotBeatKind.Escalate, new(_ch3), Writer, Positions());

        var abandoned = NewThread();
        FluentActions.Invoking(() => abandoned.Abandon(" ")).Should().Throw<ArgumentException>();
        abandoned.Abandon("Bỏ ý tưởng");
        FluentActions.Invoking(() => abandoned.Reopen("lý do")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => abandoned.AddBeat(PlotBeatKind.Hint, new(_ch2), Writer, Positions()))
            .Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void L6_L7_B1_B2_B3_Anchoring()
    {
        var line = ScriptLine.Create(_ch2.Id, 4, text: "Anh  ấy đeo\tchiếc nhẫn bạc.");
        var t = NewThread();

        // B1: NFC + gộp khoảng trắng; phân biệt hoa thường
        var decomposed = "chie\u0302\u0301c nhẫn";
        t.AddBeat(PlotBeatKind.Hint, new(_ch2, line, "  đeo   " + decomposed + " "), Writer, Positions(line));
        t.Beats.Last().QuotedText.Should().Be("đeo chiếc nhẫn");

        var other = NewThread();
        FluentActions.Invoking(() => other.AddBeat(PlotBeatKind.Hint, new(_ch2, line, "Chiếc nhẫn"), Writer, Positions(line)))
            .Should().Throw<ArgumentException>().WithMessage("L6*");
        FluentActions.Invoking(() => other.AddBeat(PlotBeatKind.Hint, new(_ch3, line), Writer, Positions(line)))
            .Should().Throw<ArgumentException>().WithMessage("L7*");
        FluentActions.Invoking(() => other.AddBeat(PlotBeatKind.Hint, new(_ch2, line, new string('a', 301)), Writer, Positions(line)))
            .Should().Throw<ArgumentException>().WithMessage("B2*");
        FluentActions.Invoking(() => other.AddBeat(PlotBeatKind.Hint, new(_ch2, null, "nhẫn"), Writer, Positions(line)))
            .Should().Throw<ArgumentException>();

        // B3: cùng tuyến, cùng dòng; tuyến khác thì được
        FluentActions.Invoking(() => t.AddBeat(PlotBeatKind.Escalate, new(_ch2, line), Writer, Positions(line)))
            .Should().Throw<InvalidOperationException>().WithMessage("B3*");
        other.AddBeat(PlotBeatKind.Hint, new(_ch2, line), Writer, Positions(line));

        // Rút rồi neo lại cùng dòng được (§11-A1)
        t.RetractBeat(t.Beats.Last().Id, Writer, "sai đoạn");
        t.AddBeat(PlotBeatKind.Hint, new(_ch2, line, "nhẫn bạc"), Writer, Positions(line));
    }

    [Fact]
    public void Warnings_L1_L9_L10_DoNotBlock()
    {
        var foreshadow = NewThread(PlotThreadKind.Foreshadowing, setupIn: _ch2);
        var warnings = foreshadow.AddBeat(PlotBeatKind.Payoff, new(_ch1), Writer, Positions());
        warnings.Select(w => w.Code).Should().BeEquivalentTo("L1", "L10");
        foreshadow.Status.Should().Be(PlotThreadStatus.Resolved);

        var mystery = NewThread(PlotThreadKind.Mystery);
        mystery.AddBeat(PlotBeatKind.RedHerring, new(_ch3), Writer, Positions());
        mystery.AddBeat(PlotBeatKind.Payoff, new(_ch2), Writer, Positions())
            .Select(w => w.Code).Should().Equal("L9");
    }

    [Fact]
    public void B4_PlannedPayoff_NotBeforeLatestLiveBeat()
    {
        var t = NewThread();
        t.AddBeat(PlotBeatKind.Hint, new(_ch3), Writer, Positions());
        FluentActions.Invoking(() => t.MovePlannedPayoff(2m, Positions())).Should().Throw<ArgumentException>().WithMessage("B4*");
        FluentActions.Invoking(() => t.MovePlannedPayoff(3.25m, Positions())).Should().Throw<ArgumentException>();
        t.MovePlannedPayoff(3.5m, Positions());
        t.PlannedPayoffChapter.Should().Be(3.5m);

        t.RetractBeat(t.Beats.Last().Id, Writer, "nhầm chương");
        t.MovePlannedPayoff(2m, Positions());
        t.IsDueIn(new HashSet<decimal> { 2m }).Should().BeTrue();
    }
}
