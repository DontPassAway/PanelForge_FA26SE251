using FluentAssertions;
using PanelForge.Application.Features.TaskGrid.Queries.GetAutoAssignPlan;
using PanelForge.Application.Features.Workspaces.Common;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using Xunit;

namespace PanelForge.UnitTests.Workspaces;

/// <summary>SWS-D18: hạn và ngưỡng nhắc việc đếm theo ngày làm việc của Studio (giờ Việt Nam, UTC+7).</summary>
public class StudioCalendarTests
{
    private static readonly TimeZoneInfo Vietnam = TimeZoneInfo.FindSystemTimeZoneById(StudioWorkspace.DefaultTimeZone);

    private static StudioCalendar Calendar(bool skipWeekends = true, params DateOnly[] holidays) =>
        new(Vietnam, skipWeekends, holidays.ToHashSet());

    private static DateTime Local(int year, int month, int day, int hour, int minute = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified), Vietnam);

    [Fact]
    public void AddWorkdays_FridayPlusOne_IsMonday()
    {
        Calendar().AddWorkdays(Local(2027, 1, 8, 10), 1).Should().Be(Local(2027, 1, 11, 10));
    }

    [Fact]
    public void WorkingHoursBetween_SkipsWeekend()
    {
        Calendar().WorkingHoursBetween(Local(2027, 1, 8, 18), Local(2027, 1, 11, 9)).Should().BeApproximately(15, 0.001);
    }

    [Fact]
    public void Holiday_IsSkipped()
    {
        var calendar = Calendar(true, new DateOnly(2026, 5, 1));

        calendar.IsWorkday(new DateOnly(2026, 5, 1)).Should().BeFalse();
        calendar.AddWorkdays(Local(2026, 4, 30, 10), 1).Should().Be(Local(2026, 5, 4, 10));
        calendar.WorkdaysBetween(Local(2026, 4, 30, 10), Local(2026, 5, 4, 10)).Should().Be(1);
    }

    [Fact]
    public void SkipWeekendsOff_CountsSaturday()
    {
        var calendar = Calendar(skipWeekends: false);

        calendar.IsWorkday(new DateOnly(2027, 1, 9)).Should().BeTrue();
        calendar.AddWorkdays(Local(2027, 1, 8, 10), 1).Should().Be(Local(2027, 1, 9, 10));
        calendar.WorkingHoursBetween(Local(2027, 1, 8, 18), Local(2027, 1, 11, 9)).Should().BeApproximately(63, 0.001);
    }

    [Fact]
    public void PreviousWorkdayEnd_SundayDue_MovesBackToFriday2359()
    {
        Calendar().PreviousWorkdayEnd(Local(2027, 1, 10, 23, 59)).Should().Be(Local(2027, 1, 8, 23, 59));
        Calendar().PreviousWorkdayEnd(Local(2027, 1, 7, 23, 59)).Should().Be(Local(2027, 1, 7, 23, 59));
    }

    [Fact]
    public void DefaultDueDate_OnSunday_MovesBackToFriday2359StudioTime()
    {
        var review = PipelineStage.Create(Guid.NewGuid(), "Review", "review", 1, estimatedDurationDays: 1);

        GetAutoAssignPlanQueryHandler.SuggestedDueDate(new DateOnly(2027, 1, 10), review, [review], Calendar())
            .Should().Be(Local(2027, 1, 8, 23, 59));
    }

    [Fact]
    public void SuggestedDueDate_CountsWorkdaysBackFromRelease()
    {
        var definition = Guid.NewGuid();
        var pencil = PipelineStage.Create(definition, "Pencil", "pencil", 1, estimatedDurationDays: 2);
        var ink = PipelineStage.Create(definition, "Ink", "ink", 2, estimatedDurationDays: 2);

        // Thứ 2 11/1 lùi 2 ngày làm việc ra thứ 5 7/1, không phải thứ 7 9/1.
        GetAutoAssignPlanQueryHandler.SuggestedDueDate(new DateOnly(2027, 1, 11), pencil, [pencil, ink], Calendar())
            .Should().Be(Local(2027, 1, 7, 23, 59));
    }
}
