using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Chapters.Commands.CreateChapter;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.SeriesCollaborations;
using PanelForge.Application.Features.Workspaces.Commands.CreatePersonalWorkspace;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.SeriesCollaborations;

/// <summary>Spec V3 §15 COL-03: đề nghị, rút, từ chối, Producer đọc chương mẫu (COL-02, COL-06, COL-09, COL-15).</summary>
public class SeriesCollaborationTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _writer = User.Create("writer@test.com", "Writer");
    private readonly User _producer = User.Create("producer@test.com", "Producer");
    private readonly StudioWorkspace _studio;
    private Guid _seriesId;
    private Guid _sampleId;
    private Guid _otherChapterId;
    private Guid _sampleVersionId;

    public SeriesCollaborationTests()
    {
        _studio = StudioWorkspace.Create("Koma Studio", _producer.Id);
        _db.Users.AddRange(_writer, _producer);
        _db.StudioWorkspaces.Add(_studio);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, _producer.Id, WorkspaceRole.Producer));
        _db.SaveChanges();

        var ws = new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default).Result;
        _seriesId = new CreateSeriesCommandHandler(_db).Handle(new CreateSeriesCommand(ws.Value!.Id, _writer.Id, "Nguyên tác"), default).Result.Value!.Id;
        _sampleId = Chapter(1);
        _otherChapterId = Chapter(2);
        _sampleVersionId = Version(_sampleId, 1, """{"rows":[]}""");
        Version(_otherChapterId, 1, """{"rows":[]}""");
    }

    private Guid Chapter(decimal number) =>
        new CreateChapterCommandHandler(_db).Handle(new CreateChapterCommand(_seriesId, _writer.Id, number), default).Result.Value!.Id;

    private Guid Version(Guid chapterId, int number, string rowsJson)
    {
        var version = ScriptVersion.Create(chapterId, number, null, _writer.Id, $"hash-{number}", rowsJson, 0);
        _db.ScriptVersions.Add(version);
        _db.SaveChanges();
        return version.Id;
    }

    private SeriesCollaborationCommandHandlers Commands => new(_db);
    private SeriesCollaborationQueryHandlers Queries => new(_db);

    private Task<Result<SeriesCollaborationDto>> Propose(bool terms = true, Guid? userId = null) =>
        Commands.Handle(new ProposeSeriesCollaborationCommand(
            _seriesId, userId ?? _writer.Id, "Producer@Test.com", [_sampleId], terms, "Mời đọc thử"), default);

    [Fact]
    public async Task Propose_CapturesLatestVersion_AndNotifiesProducer()
    {
        var newer = Version(_sampleId, 2, """{"rows":[]}""");

        var result = await Propose();

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Status.Should().Be(SeriesCollaborationStatus.Pending);
        result.Value.StudioWorkspaceId.Should().Be(_studio.Id);
        result.Value.Samples.Should().ContainSingle(s => s.ChapterId == _sampleId && s.ScriptVersionId == newer);
        _db.Notifications.Should().ContainSingle(n => n.UserId == _producer.Id && n.Type == NotificationType.CollaborationProposed);
    }

    [Fact]
    public async Task Propose_WithoutTerms_Is400()
    {
        var result = await Propose(terms: false);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _db.SeriesCollaborations.Should().BeEmpty();
    }

    [Fact]
    public async Task Propose_ByNonOwner_IsForbidden()
    {
        var result = await Propose(userId: _producer.Id);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Propose_WhilePendingOrActive_Is409()
    {
        (await Propose()).IsSuccess.Should().BeTrue();

        (await Propose()).ErrorCode.Should().Be(ResultErrorCodes.Conflict);

        _db.SeriesCollaborations.Single().Accept(_producer.Id, Guid.NewGuid());
        await _db.SaveChangesAsync();
        (await Propose()).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Propose_ProducerOfSeveralStudios_RequiresStudioChoice()
    {
        var second = StudioWorkspace.Create("Second", _producer.Id);
        _db.StudioWorkspaces.Add(second);
        await _db.SaveChangesAsync();

        var ambiguous = await Propose();
        ambiguous.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        ambiguous.ErrorDetails.Should().BeAssignableTo<IEnumerable<CollaborationStudioOptionDto>>().Which.Should().HaveCount(2);

        var chosen = await Commands.Handle(new ProposeSeriesCollaborationCommand(
            _seriesId, _writer.Id, "producer@test.com", [_sampleId], true, null, second.Id), default);
        chosen.Value!.StudioWorkspaceId.Should().Be(second.Id);
    }

    [Fact]
    public async Task Producer_ReadsOnlyTheCapturedSample_WhilePending()
    {
        var proposed = (await Propose()).Value!;
        Version(_sampleId, 2, """{"rows":[]}""");

        var sample = await Queries.Handle(new GetCollaborationSampleQuery(proposed.Id, _sampleId, _producer.Id), default);
        sample.IsSuccess.Should().BeTrue(sample.ErrorMessage);
        sample.Value!.ScriptVersionId.Should().Be(_sampleVersionId);

        (await Queries.Handle(new GetCollaborationSampleQuery(proposed.Id, _otherChapterId, _producer.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        (await Queries.Handle(new GetCollaborationSampleQuery(proposed.Id, _sampleId, Guid.NewGuid()), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);

        await Commands.Handle(new DeclineSeriesCollaborationCommand(proposed.Id, _producer.Id, "Chưa hợp"), default);
        (await Queries.Handle(new GetCollaborationSampleQuery(proposed.Id, _sampleId, _producer.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task Withdraw_OnlyWhilePending()
    {
        var proposed = (await Propose()).Value!;

        var withdrawn = await Commands.Handle(new WithdrawSeriesCollaborationCommand(proposed.Id, _writer.Id), default);
        withdrawn.Value!.Status.Should().Be(SeriesCollaborationStatus.Withdrawn);

        (await Commands.Handle(new WithdrawSeriesCollaborationCommand(proposed.Id, _writer.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Decline_NeedsReason_ProducerOnly_AndNotifiesWriter()
    {
        var proposed = (await Propose()).Value!;

        (await Commands.Handle(new DeclineSeriesCollaborationCommand(proposed.Id, _producer.Id, "  "), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await Commands.Handle(new DeclineSeriesCollaborationCommand(proposed.Id, _writer.Id, "Không"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.NotFound);

        var declined = await Commands.Handle(new DeclineSeriesCollaborationCommand(proposed.Id, _producer.Id, "Lịch kín"), default);
        declined.Value!.Status.Should().Be(SeriesCollaborationStatus.Declined);
        declined.Value.DeclineReason.Should().Be("Lịch kín");
        _db.Notifications.Should().ContainSingle(n => n.UserId == _writer.Id && n.Type == NotificationType.CollaborationDeclined);

        (await Propose()).IsSuccess.Should().BeTrue("đề nghị bị từ chối không còn chặn COL-06");
    }

    [Fact]
    public async Task Lists_WriterSeesOwn_InboxIsProducerOnly()
    {
        await Propose();

        (await Queries.Handle(new GetMySeriesCollaborationsQuery(_writer.Id), default)).Value.Should().ContainSingle();
        (await Queries.Handle(new GetStudioCollaborationInboxQuery(_studio.Id, _producer.Id), default)).Value.Should()
            .ContainSingle(c => c.SeriesTitle == "Nguyên tác" && c.ProposedByName == "Writer");
        (await Queries.Handle(new GetStudioCollaborationInboxQuery(_studio.Id, _writer.Id), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Lists_SkipProposals_WhenSourceSeriesIsDeleted()
    {
        var proposal = (await Propose()).Value!;
        _db.ChangeTracker.Clear();
        _db.Series.Remove(await _db.Series.SingleAsync(s => s.Id == proposal.SourceSeriesId));
        await _db.SaveChangesAsync();

        (await Queries.Handle(new GetMySeriesCollaborationsQuery(_writer.Id), default)).Value.Should().BeEmpty();
        (await Queries.Handle(new GetStudioCollaborationInboxQuery(_studio.Id, _producer.Id), default)).Value.Should().BeEmpty();
        (await _db.SeriesCollaborations.CountAsync()).Should().Be(1);
    }
}
