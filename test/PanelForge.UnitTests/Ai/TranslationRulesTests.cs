using FluentAssertions;
using PanelForge.AI.Contracts;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>Plan 28: AI service và Backend dùng chung luật kiểm kết quả dịch.</summary>
public sealed class TranslationRulesTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid();
    private static readonly TranslationText[] Input = [new(A, "Xin chào"), new(B, "Tạm biệt")];

    [Fact]
    public void Match_ReordersToInputAndTrims()
    {
        var matched = TranslationRules.Match(Input, [new(B, " Goodbye. "), new(A, "Hello.")]);
        matched.Should().NotBeNull();
        matched!.Select(t => (t.ElementId, t.Text)).Should().Equal((A, "Hello."), (B, "Goodbye."));
    }

    [Fact]
    public void Match_RejectsMissingDuplicateOrEmpty()
    {
        TranslationRules.Match(Input, [new(A, "Hello.")]).Should().BeNull();
        TranslationRules.Match(Input, [new(A, "Hello."), new(A, "Hi.")]).Should().BeNull();
        TranslationRules.Match(Input, [new(A, "Hello."), new(B, " ")]).Should().BeNull();
        TranslationRules.Match(Input, null).Should().BeNull();
    }

    [Fact]
    public void SfxHint_Normalized_DropsLongOptionsAndNeedsOne()
    {
        new SfxHint("x", "m", ["SLASH", "WAYTOOLONGOPTION"], "g").Normalized()!.Options.Should().Equal("SLASH");
        new SfxHint("x", "m", ["WAYTOOLONGOPTION"], "g").Normalized().Should().BeNull();
    }

    [Fact]
    public void CopilotTasks_TranslationIsATaskNotALineTask()
    {
        CopilotTasks.All.Should().Contain([CopilotTasks.TranslationBatch, CopilotTasks.TranslationSfx]);
        CopilotTasks.IsLineTask(CopilotTasks.TranslationBatch).Should().BeFalse();
    }
}
