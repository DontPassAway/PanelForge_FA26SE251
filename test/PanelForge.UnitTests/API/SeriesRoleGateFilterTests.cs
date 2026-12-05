using System.Reflection;
using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using PanelForge.API.Common.Attributes;
using PanelForge.API.Controllers;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.API;

/// <summary>
/// IMP-0.1 / SEC-01: chạy RequireWorkspaceRoleFilter thật trên WorkspaceAuthorizationService thật (EF InMemory),
/// với danh sách vai trò lấy từ attribute của action thật. Owner/Producer chỉ qua khi action liệt kê Producer.
/// </summary>
public class SeriesRoleGateFilterTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _producerWriterId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Series _series;
    private readonly Chapter _chapter;

    public SeriesRoleGateFilterTests()
    {
        var workspace = StudioWorkspace.Create("Studio", _ownerId);
        _series = Series.Create(workspace.Id, "S", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1, "Chương 1");
        _db.StudioWorkspaces.Add(workspace);
        _db.Series.Add(_series);
        _db.Chapters.Add(_chapter);

        // CreateWorkspace thêm Owner làm thành viên Producer
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(workspace.Id, _ownerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(workspace.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(workspace.Id, _producerWriterId, WorkspaceRole.Producer),
            WorkspaceMember.Create(workspace.Id, _writerId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _editorId, WorkspaceRole.Member));
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _producerWriterId, WorkspaceRole.Writer),
            SeriesMember.Create(_series.Id, _writerId, WorkspaceRole.Writer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));
        _db.SaveChanges();
    }

    private static WorkspaceRole[] RolesOf(Type controller, string action)
    {
        var method = controller.GetMethod(action, BindingFlags.Public | BindingFlags.Instance);
        method.Should().NotBeNull();
        var attr = method!.GetCustomAttribute<RequireWorkspaceRoleAttribute>();
        attr.Should().NotBeNull();
        return (WorkspaceRole[])attr!.Arguments![0]!;
    }

    private async Task<IActionResult?> RunAsync(Type controller, string action, Guid userId, string routeKey, Guid routeId)
    {
        var routeData = new RouteData();
        routeData.Values.Add(routeKey, routeId.ToString());
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "Test"))
        };
        httpContext.Request.Method = HttpMethods.Post;
        var context = new ActionExecutingContext(
            new ActionContext(httpContext, routeData, new ActionDescriptor { EndpointMetadata = new List<object>() }),
            new List<IFilterMetadata>(), new Dictionary<string, object?>(), new object());

        var filter = new RequireWorkspaceRoleFilter(RolesOf(controller, action), new WorkspaceAuthorizationService(_db));
        var executed = false;
        await filter.OnActionExecutionAsync(context, () =>
        {
            executed = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });

        if (executed) return null;
        return context.Result;
    }

    private Task<IActionResult?> RunBibleAsync(string action, Guid userId) =>
        RunAsync(typeof(BibleController), action, userId, "seriesId", _series.Id);

    private static void ShouldBeForbidden(IActionResult? result) =>
        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

    [Theory]
    [InlineData(nameof(BibleController.CreateBibleEntry))]
    [InlineData(nameof(BibleController.AddBibleEntryRevision))]
    [InlineData(nameof(BibleController.CreateBibleVariant))]
    [InlineData(nameof(BibleController.SupersedeBibleEntryRevision))]
    [InlineData(nameof(BibleController.DefineBibleEntry))]
    [InlineData(nameof(BibleController.SetBibleEntryCrowd))]
    [InlineData(nameof(BibleController.ConfirmBibleEntryRevision))]
    [InlineData(nameof(BibleController.CreateConceptComment))]
    public async Task ProducerAndOwner_WithoutSeriesRole_AreForbidden_OnEndpointsNotListingProducer(string action)
    {
        ShouldBeForbidden(await RunBibleAsync(action, _producerId));
        ShouldBeForbidden(await RunBibleAsync(action, _ownerId));
    }

    [Fact]
    public async Task SetBibleEntryCrowd_OnlySeriesWriterPasses()
    {
        (await RunBibleAsync(nameof(BibleController.SetBibleEntryCrowd), _writerId)).Should().BeNull();
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.SetBibleEntryCrowd), _editorId));
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.SetBibleEntryCrowd), _producerId));
    }

    [Fact]
    public async Task ConfirmCanon_SeriesEditorPasses_WriterIsForbidden()
    {
        (await RunBibleAsync(nameof(BibleController.ConfirmBibleEntryRevision), _editorId)).Should().BeNull();
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.ConfirmBibleEntryRevision), _writerId));
    }

    [Theory]
    [InlineData(nameof(BibleController.RequestReworkBibleEntryRevision))]
    public async Task ProducerAndOwner_StillPass_EndpointsListingProducer(string action)
    {
        (await RunBibleAsync(action, _producerId)).Should().BeNull();
        (await RunBibleAsync(action, _ownerId)).Should().BeNull();
    }

    [Fact]
    public async Task DeleteRevision_OnlySeriesWriterPasses_ProducerIsReadOnly()
    {
        // TASK-41.6 #3 (Q19): Producer chỉ đọc Bible, không xoá revision
        (await RunBibleAsync(nameof(BibleController.DeleteRevision), _writerId)).Should().BeNull();
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.DeleteRevision), _producerId));
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.DeleteRevision), _ownerId));
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.DeleteRevision), _editorId));
    }

    [Theory]
    [InlineData(nameof(ChapterEditionsController.ReviewPageTranslation))]
    [InlineData(nameof(ChapterEditionsController.ReviewEdition))]
    public async Task Producer_PassesTranslationReview_AsBackupReviewer(string action)
    {
        (await RunAsync(typeof(ChapterEditionsController), action, _producerId, "chapterId", _chapter.Id)).Should().BeNull();
        (await RunAsync(typeof(ChapterEditionsController), action, _editorId, "chapterId", _chapter.Id)).Should().BeNull();
        ShouldBeForbidden(await RunAsync(typeof(ChapterEditionsController), action, _writerId, "chapterId", _chapter.Id));
    }

    [Fact]
    public async Task ProducerHoldingSeriesWriterRole_PassesWriterEndpoints()
    {
        (await RunBibleAsync(nameof(BibleController.CreateBibleEntry), _producerWriterId)).Should().BeNull();
        (await RunBibleAsync(nameof(BibleController.SetBibleEntryCrowd), _producerWriterId)).Should().BeNull();
    }
}
