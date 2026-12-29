using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.AI.Contracts;
using PanelForge.API.Hubs;
using PanelForge.API.Services;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Queries.CanJoinRunStream;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;

namespace PanelForge.UnitTests.API;

public class AiStreamHubTests
{
    [Fact]
    public void Hub_RequiresAuthentication_AndHasNoSeriesGroups()
    {
        typeof(AiStreamHub).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        typeof(AiStreamHub).GetMethod("JoinSeries").Should().BeNull();
    }

    [Fact]
    public async Task StepPublisherOnlySendsStepIdentityAndStatusToCurrentMembers()
    {
        await using var test = new SignalRTestContext();
        await using var db = test.OpenDatabase();
        var user = User.Create("artist@example.test", "Artist");
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var runId = Guid.Parse("ABCDEF00-0000-0000-0000-000000000001");
        AiStreamHub.RunGroup(runId).Should().Be("run_abcdef00-0000-0000-0000-000000000001");
        var allowed = true;
        test.Sender.Setup(s => s.Send(It.Is<CanJoinRunStreamQuery>(q => q.UserId == user.Id && q.RunId == runId),
            It.IsAny<CancellationToken>())).ReturnsAsync(() => allowed);
        var context = SignalRTestContext.Connection("artist", user.Id);
        var subscriptions = test.Subscriptions<AiStreamHub>();
        var hub = new AiStreamHub(test.Sender.Object, subscriptions) { Context = context.Object };
        await hub.JoinRun(runId.ToString().ToUpperInvariant());

        var proxy = new Mock<IClientProxy>();
        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Clients(It.Is<IReadOnlyList<string>>(ids => ids.SequenceEqual(new[] { "artist" }))))
            .Returns(proxy.Object);
        var hubContext = new Mock<IHubContext<AiStreamHub>>();
        hubContext.SetupGet(h => h.Clients).Returns(clients.Object);
        object?[]? payloads = null;
        proxy.Setup(p => p.SendCoreAsync("StepRecorded", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, object?[], CancellationToken>((_, args, _) => payloads = args)
            .Returns(Task.CompletedTask);

        var report = new AgentStepReport(1, "Writer", 0, null, false, "provider", "model", "v1", "prompt",
            "{}", "{}", "draft content", DateTime.UtcNow, DateTime.UtcNow, null, null, 0, "error", "private detail");
        var publisher = new AiStreamPublisher(hubContext.Object, subscriptions, NullLogger<AiStreamPublisher>.Instance);
        await publisher.PublishStepRecordedAsync(runId, report, "Running");

        var payload = JsonSerializer.SerializeToElement(payloads.Should().ContainSingle().Which);
        payload.EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("runId", "stepIndex", "agent", "round", "succeeded", "runStatus");
        payload.GetProperty("runId").GetGuid().Should().Be(runId);
        payload.GetProperty("runStatus").GetString().Should().Be("Running");

        proxy.Setup(p => p.SendCoreAsync("RunStatusChanged", It.IsAny<object?[]>(), It.Is<CancellationToken>(t => t.CanBeCanceled)))
            .ThrowsAsync(new OperationCanceledException());
        await publisher.Invoking(p => p.PublishRunStatusChangedAsync(runId, "Completed")).Should().NotThrowAsync("bước AI đã lưu xong");
        proxy.Verify(p => p.SendCoreAsync("RunStatusChanged", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), Times.Once);

        allowed = false;
        await publisher.PublishStepRecordedAsync(runId, report, "Running");
        context.Verify(c => c.Abort(), Times.Once);
        proxy.Verify(p => p.SendCoreAsync("StepRecorded", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("not-a-run")]
    [InlineData("a40a9639-b0d5-4fe3-ac20-9605ec42c668")]
    public async Task JoinRun_InvalidOrNotAllowed_Throws(string runId)
    {
        await using var test = new SignalRTestContext();
        test.Sender.Setup(s => s.Send(It.IsAny<CanJoinRunStreamQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var connection = SignalRTestContext.Connection("artist", Guid.NewGuid());
        var subscriptions = test.Subscriptions<AiStreamHub>();
        var hub = new AiStreamHub(test.Sender.Object, subscriptions) { Context = connection.Object };
        await hub.Invoking(h => h.JoinRun(runId)).Should().ThrowAsync<HubException>();
    }

    [Fact]
    public async Task CanJoin_SeriesMember_True_NonMember_False_UnknownRun_False()
    {
        await using var db = InMemoryDb.Create();
        var seriesId = Guid.NewGuid();
        var run = AiWorkflowRun.Create(Guid.NewGuid(), seriesId, Guid.NewGuid(), Guid.NewGuid(), "Gemini", "m",
            "brief", ReadingDirection.RightToLeft, 2, 0, null, "{}", "[]");
        db.AiWorkflowRuns.Add(run);
        await db.SaveChangesAsync();

        var member = Guid.NewGuid();
        var outsider = Guid.NewGuid();
        var auth = new Mock<IWorkspaceAuthorizationService>();
        auth.Setup(a => a.GetSeriesMemberRoleAsync(member, seriesId, It.IsAny<CancellationToken>())).ReturnsAsync(WorkspaceRole.Writer);
        auth.Setup(a => a.GetSeriesMemberRoleAsync(outsider, seriesId, It.IsAny<CancellationToken>())).ReturnsAsync((WorkspaceRole?)null);
        var handler = new CanJoinRunStreamQueryHandler(db, auth.Object);

        (await handler.Handle(new CanJoinRunStreamQuery(run.Id, member), default)).Should().BeTrue();
        (await handler.Handle(new CanJoinRunStreamQuery(run.Id, outsider), default)).Should().BeFalse();
        (await handler.Handle(new CanJoinRunStreamQuery(Guid.NewGuid(), member), default)).Should().BeFalse();
        (await handler.Handle(new CanJoinRunStreamQuery(run.Id, Guid.Empty), default)).Should().BeFalse();
    }
}
