using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Moq;
using PanelForge.API.Common.Attributes;
using PanelForge.API.Controllers;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Series.Commands.SetSeriesSchedulePolicy;
using PanelForge.Application.Features.Series.Models;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.SeriesTests;

/// <summary>SWS-D15 / SWS-D17: đặt chính sách khoá duyệt và nhịp nhắc việc cho Series.</summary>
public class SetSeriesSchedulePolicyTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _memberId = Guid.NewGuid();
    private readonly Guid _publisherId = Guid.NewGuid();
    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _series;
    private readonly WorkspaceAuthorizationService _auth;

    public SetSeriesSchedulePolicyTests()
    {
        _studio = StudioWorkspace.Create("Studio", _producerId);
        _series = DomainSeries.Create(_studio.Id, "S", ReadingDirection.RightToLeft);
        _db.StudioWorkspaces.Add(_studio);
        _db.Series.Add(_series);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(_studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(_studio.Id, _memberId, WorkspaceRole.Member),
            WorkspaceMember.Create(_studio.Id, _publisherId, WorkspaceRole.Publisher));
        _db.SeriesWorkSlots.Add(TestSlot.Of(_series.Id, _memberId, WorkspaceRole.Editor));
        _db.SaveChanges();
        _auth = new WorkspaceAuthorizationService(_db);
    }

    [Fact]
    public async Task Handle_AsProducer_SetsBothPoliciesAndReturnsSeriesDto()
    {
        var handler = new SetSeriesSchedulePolicyCommandHandler(_db, _auth);

        var result = await handler.Handle(
            new SetSeriesSchedulePolicyCommand(_series.Id, _producerId, ReviewerLockPolicy.ChapterScoped, SlaPreset.Weekly),
            default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.ReviewerLockPolicy.Should().Be(ReviewerLockPolicy.ChapterScoped);
        result.Value.SlaPreset.Should().Be(SlaPreset.Weekly);

        var saved = await _db.Series.AsNoTracking().SingleAsync(s => s.Id == _series.Id);
        saved.ReviewerLockPolicy.Should().Be(ReviewerLockPolicy.ChapterScoped);
        saved.SlaPreset.Should().Be(SlaPreset.Weekly);
    }

    [Theory]
    [InlineData("member")]
    [InlineData("publisher")]
    public async Task Handle_AsNonProducer_ReturnsForbidden(string role)
    {
        var userId = role == "member" ? _memberId : _publisherId;
        var handler = new SetSeriesSchedulePolicyCommandHandler(_db, _auth);

        var result = await handler.Handle(
            new SetSeriesSchedulePolicyCommand(_series.Id, userId, ReviewerLockPolicy.ChapterScoped, SlaPreset.BiWeekly),
            default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Handle_UnknownEnumValue_ReturnsValidation()
    {
        var handler = new SetSeriesSchedulePolicyCommandHandler(_db, _auth);

        var result = await handler.Handle(
            new SetSeriesSchedulePolicyCommand(_series.Id, _producerId, (ReviewerLockPolicy)999, SlaPreset.Monthly),
            default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Endpoint_RequiresProducerRole_AndRejectsInvalidValues()
    {
        var method = typeof(SeriesController).GetMethod(nameof(SeriesController.SetSchedulePolicy), BindingFlags.Public | BindingFlags.Instance);
        var roles = (WorkspaceRole[])method!.GetCustomAttribute<RequireWorkspaceRoleAttribute>()!.Arguments![0]!;
        roles.Should().Equal(WorkspaceRole.Producer);

        async Task<IActionResult?> RunFilter(Guid userId)
        {
            var routeData = new RouteData();
            routeData.Values.Add("seriesId", _series.Id.ToString());
            var httpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "Test"))
            };
            var context = new ActionExecutingContext(
                new ActionContext(httpContext, routeData, new ActionDescriptor()),
                new List<IFilterMetadata>(), new Dictionary<string, object?>(), new object());
            var filter = new RequireWorkspaceRoleFilter(roles, _auth);
            await filter.OnActionExecutionAsync(context, () => Task.FromResult<ActionExecutedContext>(null!));
            return context.Result;
        }

        (await RunFilter(_producerId)).Should().BeNull();
        (await RunFilter(_memberId)).Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        var controller = new SeriesController(Mock.Of<IMediator>());
        var bad = await controller.SetSchedulePolicy(_series.Id, new SetSeriesSchedulePolicyRequest(null, SlaPreset.Weekly), default);
        bad.Should().BeOfType<BadRequestObjectResult>();

        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        jsonOptions.Converters.Add(new JsonStringEnumConverter());
        var parsed = JsonSerializer.Deserialize<SetSeriesSchedulePolicyRequest>(
            """{"reviewerLockPolicy":"ChapterScoped","slaPreset":"BiWeekly"}""", jsonOptions);
        parsed.Should().Be(new SetSeriesSchedulePolicyRequest(ReviewerLockPolicy.ChapterScoped, SlaPreset.BiWeekly));

        var invalidJson = () => JsonSerializer.Deserialize<SetSeriesSchedulePolicyRequest>(
            """{"reviewerLockPolicy":"Bogus","slaPreset":"Weekly"}""", jsonOptions);
        invalidJson.Should().Throw<JsonException>();
    }
}
