using FluentAssertions;
using PanelForge.Application.Features.TaskGrid.Queries.GetAutoAssignPlan;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Domain.Entities.Workflow;
using Xunit;

namespace PanelForge.UnitTests.Application.TaskGrid;

/// <summary>ASG-09: hạn mặc định theo đường găng, nhánh song song lấy nhánh dài nhất chứ không cộng cả hai.</summary>
public class AutoAssignDueDateTests
{
    private static readonly Guid Definition = Guid.NewGuid();
    // Các ca này kiểm đường găng, không kiểm lịch: đếm cả cuối tuần, giờ UTC.
    private static readonly StudioCalendar CalendarDays = new(TimeZoneInfo.Utc, false, new HashSet<DateOnly>());

    private static PipelineStage Stage(string name, int order, int days, string? track = null)
    {
        var stage = PipelineStage.Create(Definition, name, name.ToLowerInvariant(), order, estimatedDurationDays: days);
        stage.SetTrack(track);
        return stage;
    }

    private static (PipelineStage Pencil, PipelineStage Review, IReadOnlyList<PipelineStage> All) Branched()
    {
        var pencil = Stage("Pencil", 1, 3);
        var review = Stage("Review", 4, 1);
        return (pencil, review, [pencil, Stage("Ink", 2, 2, "A"), Stage("Lettering", 3, 4, "B"), review]);
    }

    [Fact]
    public void DaysAfter_TakesLongestBranch()
    {
        var (pencil, _, all) = Branched();
        GetAutoAssignPlanQueryHandler.DaysAfter(pencil, all).Should().Be(5, "max(2, 4) + 1, không phải 2 + 4 + 1");
    }

    [Fact]
    public void DaysThrough_TakesLongestBranch()
    {
        var (_, review, all) = Branched();
        GetAutoAssignPlanQueryHandler.DaysThrough(review, all).Should().Be(8, "3 + 4 + 1");
    }

    [Fact]
    public void SuggestedDueDate_UsesCriticalPath()
    {
        var (pencil, _, all) = Branched();
        GetAutoAssignPlanQueryHandler.SuggestedDueDate(new DateOnly(2027, 1, 20), pencil, all, CalendarDays)
            .Should().Be(new DateTime(2027, 1, 15, 23, 59, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void LinearPipeline_SumsAllStages()
    {
        var a = Stage("A", 1, 3);
        var b = Stage("B", 2, 2);
        var c = Stage("C", 3, 4);
        PipelineStage[] all = [a, b, c];

        GetAutoAssignPlanQueryHandler.DaysAfter(a, all).Should().Be(6);
        GetAutoAssignPlanQueryHandler.DaysThrough(c, all).Should().Be(9);
        GetAutoAssignPlanQueryHandler.PlanDueDate(null, b, all, new DateTime(2027, 1, 1, 8, 0, 0, DateTimeKind.Utc), CalendarDays)
            .Should().Be(new DateTime(2027, 1, 6, 23, 59, 0, DateTimeKind.Utc));
    }
}
