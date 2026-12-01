using System.Reflection;
using FluentAssertions;
using PanelForge.API.Common.Attributes;
using PanelForge.API.Controllers;
using PanelForge.Domain.Enums;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>
/// Tiến độ Series (UC-16): Editor của Series được xem (chỉ đọc) cùng Producer — Kiên chốt 01/12.
/// Các vai sản xuất khác không xem khối lượng việc của cả nhóm.
/// </summary>
public class SeriesProgressEndpointPermissionTests
{
    [Fact]
    public void GetSeriesProgress_AllowsProducerAndEditor_Only()
    {
        var method = typeof(AssignmentsController).GetMethod(nameof(AssignmentsController.GetSeriesProgress));
        method.Should().NotBeNull();
        var attr = method!.GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        attr.Should().NotBeNull();
        var roles = attr!.Arguments is { Length: > 0 } && attr.Arguments[0] is WorkspaceRole[] r ? r : Array.Empty<WorkspaceRole>();

        roles.Should().BeEquivalentTo(new[] { WorkspaceRole.Producer, WorkspaceRole.Editor });
        roles.Should().NotContain(new[] { WorkspaceRole.Writer, WorkspaceRole.Artist, WorkspaceRole.Letterer });
    }
}
