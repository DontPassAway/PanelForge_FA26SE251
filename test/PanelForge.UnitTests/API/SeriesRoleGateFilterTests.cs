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
using PanelForge.Domain.Entities.Bible;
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
    private readonly Guid _formerArtistId = Guid.NewGuid();
    private readonly Guid _formerEditorId = Guid.NewGuid();
    private readonly Guid _memberWithoutSlotId = Guid.NewGuid();
    private readonly StudioWorkspace _workspace;
    private readonly Series _series;
    private readonly Chapter _chapter;

    public SeriesRoleGateFilterTests()
    {
        var workspace = _workspace = StudioWorkspace.Create("Studio", _ownerId);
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
            WorkspaceMember.Create(workspace.Id, _editorId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _formerArtistId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _formerEditorId, WorkspaceRole.Member),
            WorkspaceMember.Create(workspace.Id, _memberWithoutSlotId, WorkspaceRole.Member));
        // SWS-D12: Producer gỡ khỏi khe thì khe kết thúc, dòng vẫn còn
        var endedArtwork = TestSlot.Of(_series.Id, _formerArtistId, WorkspaceRole.Artist);
        endedArtwork.End();
        var endedReview = TestSlot.Of(_series.Id, _formerEditorId, WorkspaceRole.Editor);
        endedReview.End();
        _db.SeriesWorkSlots.AddRange(
            TestSlot.Of(_series.Id, _producerWriterId, WorkspaceRole.Writer),
            TestSlot.Of(_series.Id, _writerId, WorkspaceRole.Writer),
            TestSlot.Of(_series.Id, _editorId, WorkspaceRole.Editor),
            endedArtwork,
            endedReview);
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

    private async Task<IActionResult?> RunAsync(Type controller, string action, Guid userId, string routeKey, Guid routeId,
        string httpMethod = "POST", bool withActionMetadata = false)
    {
        var routeData = new RouteData();
        routeData.Values.Add(routeKey, routeId.ToString());
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "Test"))
        };
        httpContext.Request.Method = httpMethod;
        var metadata = withActionMetadata
            ? controller.GetMethod(action, BindingFlags.Public | BindingFlags.Instance)!.GetCustomAttributes(true).ToList()
            : new List<object>();
        var context = new ActionExecutingContext(
            new ActionContext(httpContext, routeData, new ActionDescriptor { EndpointMetadata = metadata }),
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

    private Task<IActionResult?> RunBibleAsync(string action, Guid userId, string httpMethod = "POST", bool withActionMetadata = false) =>
        RunAsync(typeof(BibleController), action, userId, "seriesId", _series.Id, httpMethod, withActionMetadata);

    [Fact]
    public async Task EndedArtworkSlot_CanRead_ButCannotWrite()
    {
        (await RunBibleAsync(nameof(BibleController.StartBibleDesign), _formerArtistId, HttpMethods.Get)).Should().BeNull();
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.StartBibleDesign), _formerArtistId, withActionMetadata: true));
    }

    [Fact]
    public async Task EndedReviewSlot_CannotLockCanon()
    {
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.ConfirmBibleEntryRevision), _formerEditorId));
    }

    [Fact]
    public async Task EndedSlot_WithOpenWork_CanWrite()
    {
        var bible = SeriesBible.Create(_series.Id, _workspace.Id, "Bible");
        var entry = BibleEntry.Create(bible.Id, BibleEntryCategory.Character, "Goku", "Main");
        entry.SetDesignAssignee(_formerArtistId, new DateOnly(2027, 1, 5), _editorId);
        _db.AddRange(bible, entry);
        _db.SaveChanges();

        (await RunBibleAsync(nameof(BibleController.StartBibleDesign), _formerArtistId, withActionMetadata: true)).Should().BeNull();
    }

    [Fact]
    public async Task CommentEndpointWithFlag_FormerHolderCanStillComment()
    {
        (await RunBibleAsync(nameof(BibleController.ReplyConceptComment), _formerArtistId, withActionMetadata: true)).Should().BeNull();
        (await RunBibleAsync(nameof(BibleController.CreateConceptComment), _formerEditorId, withActionMetadata: true)).Should().BeNull();
        // Cùng endpoint, không đọc cờ thì là thao tác ghi thường
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.ReplyConceptComment), _formerArtistId));
    }

    [Fact]
    public async Task MemberWithoutSlot_CanReadAndComment_ButCannotWrite()
    {
        // SWS-D16: thành viên Studio xem và góp ý mọi Series, ghi vẫn đòi việc đang giữ
        (await RunBibleAsync(nameof(BibleController.StartBibleDesign), _memberWithoutSlotId, HttpMethods.Get)).Should().BeNull();
        (await RunBibleAsync(nameof(BibleController.CreateConceptComment), _memberWithoutSlotId, withActionMetadata: true)).Should().BeNull();
        (await RunBibleAsync(nameof(BibleController.CreateConceptComment), _producerId, withActionMetadata: true)).Should().BeNull();
        ShouldBeForbidden(await RunBibleAsync(nameof(BibleController.StartBibleDesign), _memberWithoutSlotId, withActionMetadata: true));
    }

    private static void ShouldBeForbidden(IActionResult? result) =>
        result.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

    [Theory]
    [InlineData(nameof(BibleController.CreateBibleEntry))]
    [InlineData(nameof(BibleController.AddBibleEntryRevision))]
    [InlineData(nameof(BibleController.CreateBibleVariant))]
    [InlineData(nameof(BibleController.SetDefaultStage))]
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
