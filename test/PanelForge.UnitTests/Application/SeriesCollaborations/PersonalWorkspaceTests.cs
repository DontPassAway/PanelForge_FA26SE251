using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Assets.Common;
using PanelForge.Application.Features.Assignments.Commands.StartChapterProduction;
using PanelForge.Application.Features.Bible.Commands.CreateBibleEntry;
using PanelForge.Application.Features.Chapters.Commands.CreateChapter;
using PanelForge.Application.Features.Chapters.Commands.FreezeScript;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptLines.Common;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.Story.Commands.CreateStoryArc;
using PanelForge.Application.Features.Workspaces.Commands.AddMember;
using PanelForge.Application.Features.Workspaces.Commands.CreatePersonalWorkspace;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.SeriesCollaborations;

/// <summary>Spec V3 §15 COL-01: không gian viết riêng, chủ là Writer, chỉ có chữ.</summary>
public class PersonalWorkspaceTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _writer = User.Create("writer@test.com", "Writer");
    private WorkspaceAuthorizationService Auth => new(_db);

    public PersonalWorkspaceTests()
    {
        _db.Users.Add(_writer);
        _db.SaveChanges();
    }

    private async Task<(Guid WorkspaceId, Guid SeriesId)> PersonalSeriesAsync()
    {
        var ws = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default);
        var series = await new CreateSeriesCommandHandler(_db).Handle(new CreateSeriesCommand(ws.Value!.Id, _writer.Id, "Nguyên tác"), default);
        series.IsSuccess.Should().BeTrue(series.ErrorMessage);
        return (ws.Value.Id, series.Value!.Id);
    }

    [Fact]
    public async Task CreatePersonal_WithoutCanCreateStudio_OwnerIsWriter_SecondIs409()
    {
        var first = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default);

        first.IsSuccess.Should().BeTrue(first.ErrorMessage);
        first.Value!.Kind.Should().Be(WorkspaceKind.Personal);
        first.Value.CurrentUserRole.Should().Be(WorkspaceRole.Writer);
        _db.WorkspaceMembers.Single(m => m.WorkspaceId == first.Value.Id).Role.Should().Be(WorkspaceRole.Member, "plan 41: Studio chỉ có Producer, Publisher, Member");
        (await Auth.GetMemberRoleAsync(_writer.Id, first.Value.Id)).Should().Be(WorkspaceRole.Writer);

        var second = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default);
        second.ErrorCode.Should().Be(ResultErrorCodes.PersonalWorkspaceExists);
    }

    [Fact]
    public async Task PersonalOwner_PassesWriterGate_NotProducerOnlyGate()
    {
        var ws = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default);

        (await Auth.HasWorkspaceRoleAsync(_writer.Id, ws.Value!.Id, [WorkspaceRole.Producer, WorkspaceRole.Writer])).Should().BeTrue();
        (await Auth.HasWorkspaceRoleAsync(_writer.Id, ws.Value.Id, [WorkspaceRole.Producer])).Should().BeFalse();
    }

    [Fact]
    public async Task CreatePersonal_ByAdmin_IsRejected()
    {
        var admin = User.Create("admin@test.com", "Admin", role: SystemRole.Admin);
        _db.Users.Add(admin);
        await _db.SaveChangesAsync();

        var result = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(admin.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task OwnerCreatesSeries_AndIsItsWriter_NotProducer()
    {
        var (_, seriesId) = await PersonalSeriesAsync();

        _db.SeriesWorkSlots.Single(m => m.SeriesId == seriesId).Should().Match<PanelForge.Domain.Entities.Content.SeriesWorkSlot>(
            m => m.UserId == _writer.Id && m.WorkType == WorkType.Script && m.IsDefault);
        (await Auth.GetSeriesMemberRoleAsync(_writer.Id, seriesId)).Should().Be(WorkspaceRole.Writer);
        (await Auth.HasSeriesRoleAsync(_writer.Id, seriesId, [WorkspaceRole.Producer])).Should().BeFalse();
    }

    [Fact]
    public async Task StudioWriter_StillCannotCreateSeries()
    {
        var studio = StudioWorkspace.Create("Studio", Guid.NewGuid());
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(studio.Id, _writer.Id, WorkspaceRole.Writer));
        await _db.SaveChangesAsync();

        var result = await new CreateSeriesCommandHandler(_db).Handle(new CreateSeriesCommand(studio.Id, _writer.Id, "S"), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Flow1_OwnerWritesArcsBibleChaptersAndScript()
    {
        var (_, seriesId) = await PersonalSeriesAsync();

        // Bộ lọc RequireWorkspaceRole của các endpoint arc, tuyến, Bible, lưu và khôi phục kịch bản (Writer) và tạo chương (Producer, Writer)
        (await Auth.HasSeriesRoleAsync(_writer.Id, seriesId, [WorkspaceRole.Writer])).Should().BeTrue();
        (await Auth.HasSeriesRoleAsync(_writer.Id, seriesId, [WorkspaceRole.Producer, WorkspaceRole.Writer])).Should().BeTrue();

        var arc = await new CreateStoryArcCommandHandler(_db, Auth).Handle(new CreateStoryArcCommand(seriesId, _writer.Id, "Arc 1", null), default);
        arc.IsSuccess.Should().BeTrue(arc.ErrorMessage);

        var entry = await new CreateBibleEntryCommandHandler(_db, Auth).Handle(
            new CreateBibleEntryCommand(seriesId, _writer.Id, BibleEntryCategory.Character, "Lan", "Nhân vật chính"), default);
        entry.IsSuccess.Should().BeTrue(entry.ErrorMessage);

        var chapter = await new CreateChapterCommandHandler(_db).Handle(new CreateChapterCommand(seriesId, _writer.Id, 1, "Chương 1"), default);
        chapter.IsSuccess.Should().BeTrue(chapter.ErrorMessage);

        // Lưu và khôi phục kịch bản cùng đi qua luật quyền này
        var script = await ScriptLineRules.AuthorizeAsync(_db, Auth, _writer.Id, chapter.Value!.Id, null, default);
        script.IsSuccess.Should().BeTrue(script.ErrorMessage);
    }

    [Fact]
    public async Task AddMember_InPersonalWorkspace_IsRejected()
    {
        var (workspaceId, _) = await PersonalSeriesAsync();
        var auth = new Mock<IWorkspaceAuthorizationService>();
        auth.Setup(a => a.IsOwnerOrProducerAsync(It.IsAny<Guid>(), workspaceId, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await new AddWorkspaceMemberCommandHandler(_db, auth.Object, Mock.Of<IEmailService>(),
                NullLogger<AddWorkspaceMemberCommandHandler>.Instance)
            .Handle(new AddWorkspaceMemberCommand(_writer.Id, workspaceId, "artist@test.com", WorkspaceRole.Member), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        _db.WorkspaceMembers.Count(m => m.WorkspaceId == workspaceId).Should().Be(1);
        (await Auth.IsOwnerOrProducerAsync(_writer.Id, workspaceId)).Should().BeFalse();
    }

    [Fact]
    public async Task Gate1_InPersonalWorkspace_IsRejected()
    {
        var (_, seriesId) = await PersonalSeriesAsync();
        var chapter = await new CreateChapterCommandHandler(_db).Handle(new CreateChapterCommand(seriesId, _writer.Id, 1), default);

        var result = await new StartChapterProductionCommandHandler(_db, new PassThroughUnitOfWork(), Mock.Of<IChapterCastGate>())
            .Handle(new StartChapterProductionCommand(chapter.Value!.Id, _writer.Id, Guid.NewGuid()), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await Auth.HasSeriesRoleAsync(_writer.Id, seriesId, [WorkspaceRole.Producer])).Should().BeFalse();
    }

    [Fact]
    public async Task Upload_InPersonalWorkspace_IsRejected()
    {
        var (workspaceId, _) = await PersonalSeriesAsync();
        var storage = new Mock<IAssetStorage>();

        var error = await StorageQuota.ReserveAsync(_db, storage.Object, workspaceId, "key", 10, default);

        error.Should().Be(StudioWorkspace.PersonalTextOnlyMessage);
        _db.StudioWorkspaces.Single(w => w.Id == workspaceId).TryReserveStorage(10).Should().BeFalse();
    }

    private ScriptLifecycleCommandHandler Lifecycle()
    {
        var resolver = new ChapterCastInheritanceResolver(_db);
        var castService = new ChapterCastService(_db, resolver);
        return new ScriptLifecycleCommandHandler(_db, Auth, new ChapterCastGate(_db, castService, resolver), castService);
    }

    [Fact]
    public async Task SubmitScript_InPersonalWorkspace_Is403_AndStaysDraft()
    {
        var (_, seriesId) = await PersonalSeriesAsync();
        var chapter = await new CreateChapterCommandHandler(_db).Handle(new CreateChapterCommand(seriesId, _writer.Id, 1), default);
        _db.ScriptLines.Add(ScriptLine.Create(chapter.Value!.Id, 1, stageDirection: "Lan mở cửa."));
        await _db.SaveChangesAsync();

        var result = await Lifecycle().Handle(new SubmitScriptCommand(chapter.Value.Id, _writer.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Be(ScriptSubmitRules.PersonalNoSubmitMessage);
        var saved = _db.Chapters.Single(c => c.Id == chapter.Value.Id);
        saved.ScriptStatus.Should().Be(ScriptStatus.Draft);
        saved.LastSubmittedVersionId.Should().BeNull();
        _db.SubmittedScriptManifests.Should().BeEmpty();
    }

    [Fact]
    public async Task RecallScript_InPersonalWorkspace_StillWorks_ForChapterLeftInReview()
    {
        var (_, seriesId) = await PersonalSeriesAsync();
        var created = await new CreateChapterCommandHandler(_db).Handle(new CreateChapterCommand(seriesId, _writer.Id, 1), default);
        var chapter = _db.Chapters.Single(c => c.Id == created.Value!.Id);
        chapter.SubmitScript(_writer.Id, Guid.NewGuid());
        await _db.SaveChangesAsync();

        var result = await Lifecycle().Handle(new RecallScriptCommand(chapter.Id, _writer.Id), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.ScriptStatus.Should().Be(ScriptStatus.Draft);
    }

    [Fact]
    public async Task FreezeScript_InPersonalWorkspace_Is403_EvenForChapterLeftInReview()
    {
        var (_, seriesId) = await PersonalSeriesAsync();
        var created = await new CreateChapterCommandHandler(_db).Handle(new CreateChapterCommand(seriesId, _writer.Id, 1), default);
        var chapter = _db.Chapters.Single(c => c.Id == created.Value!.Id);
        chapter.SubmitScript(_writer.Id, Guid.NewGuid());
        await _db.SaveChangesAsync();

        var result = await new FreezeChapterScriptCommandHandler(_db, Mock.Of<IChapterCastGate>())
            .Handle(new FreezeChapterScriptCommand(chapter.Id, _writer.Id), default);

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Be(StudioWorkspace.PersonalTextOnlyMessage);
        _db.Chapters.Single(c => c.Id == chapter.Id).ScriptStatus.Should().Be(ScriptStatus.InReview);
    }
}
