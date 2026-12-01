using System.Reflection;
using FluentAssertions;
using PanelForge.API.Common.Attributes;
using PanelForge.API.Controllers;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>
/// Bảng phân công của Series (tiến độ UC-16, ô việc đang hoạt động AG-16): mọi vai trong Series
/// đều xem được (chỉ đọc) — Kiên chốt 01/12. Phân công vẫn chỉ Producer.
/// </summary>
public class SeriesProgressEndpointPermissionTests
{
    private static readonly WorkspaceRole[] AllSeriesRoles =
    {
        WorkspaceRole.Producer, WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer, WorkspaceRole.Editor,
    };

    private static WorkspaceRole[] GetAllowedRoles(Type controller, string methodName)
    {
        var method = controller.GetMethod(methodName);
        method.Should().NotBeNull();
        var attr = method!.GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        attr.Should().NotBeNull();
        return attr!.Arguments is { Length: > 0 } && attr.Arguments[0] is WorkspaceRole[] r ? r : Array.Empty<WorkspaceRole>();
    }

    [Fact]
    public void GetSeriesProgress_AllowsEverySeriesRole()
    {
        GetAllowedRoles(typeof(AssignmentsController), nameof(AssignmentsController.GetSeriesProgress))
            .Should().BeEquivalentTo(AllSeriesRoles);
    }

    [Fact]
    public void SeriesActiveTasks_AllowsEverySeriesRole()
    {
        GetAllowedRoles(typeof(TaskGridController), nameof(TaskGridController.ActiveTasks))
            .Should().BeEquivalentTo(AllSeriesRoles);
    }

    [Fact]
    public void AssignmentPlanTemplate_StaysProducerOnly()
    {
        GetAllowedRoles(typeof(AssignmentsController), nameof(AssignmentsController.PlanTemplate))
            .Should().BeEquivalentTo(new[] { WorkspaceRole.Producer });
    }
}
