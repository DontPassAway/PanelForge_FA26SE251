using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.Chapters.Queries.GetChapterReadiness;
using PanelForge.Application.Features.Chapters.Services;
using PanelForge.Application.Features.ScriptComments;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.Infrastructure.Services;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

public class ScriptCommentWorkflowTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly ScriptCommentHandlers _handlers;

    private readonly StudioWorkspace _studio;
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Scene _scene;
    private readonly ScriptLine _line1;

    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();

    public ScriptCommentWorkflowTests()
    {
        _studio = StudioWorkspace.Create("Test Studio", _producerId);
        _series = DomainSeries.Create(_studio.Id, "Test Series", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1, "Chương 1");
        _scene = Scene.Create(_chapter.Id, 1, "Cảnh 1");
        _line1 = ScriptLine.Create(_scene.Id, 1, dialogueText: "Lời thoại gốc");

        _db.StudioWorkspaces.Add(_studio);
        _db.Series.Add(_series);
        _db.Chapters.Add(_chapter);
        _db.Scenes.Add(_scene);
        _db.ScriptLines.Add(_line1);

        var writerUser = User.Create("writer@panelforge.local", "Writer");
        var editorUser = User.Create("editor@panelforge.local", "Editor");
        var producerUser = User.Create("producer@panelforge.local", "Producer");
        _db.Users.AddRange(writerUser, editorUser, producerUser);

        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _writerId, WorkspaceRole.Writer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor),
            SeriesMember.Create(_series.Id, _producerId, WorkspaceRole.Producer)
        );

        _db.SaveChanges();

        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_writerId, _series.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Writer);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_editorId, _series.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Editor);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_producerId, _series.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(WorkspaceRole.Producer);
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(_otherUserId, _series.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkspaceRole?)null);

        _handlers = new ScriptCommentHandlers(_db, _auth.Object);
    }

    [Fact]
    public async Task Close_Fixed_ByWriter_Succeeds_AndRecordsResolution()
    {
        var comment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Cần sửa câu này", _editorId);
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();

        var cmd = new CloseScriptCommentCommand(_chapter.Id, comment.Id, _writerId, ScriptCommentResolution.Fixed, "Đã sửa thành lời thoại mới");
        var result = await _handlers.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Resolution.Should().Be("Fixed");
        result.Value.ResolutionReply.Should().Be("Đã sửa thành lời thoại mới");
        result.Value.ResolvedAt.Should().NotBeNull();
        result.Value.ResolvedById.Should().Be(_writerId);

        var inDb = await _db.ScriptComments.FindAsync(comment.Id);
        inDb!.IsClosed.Should().BeTrue();
        inDb.Resolution.Should().Be(ScriptCommentResolution.Fixed);
        inDb.ResolutionReply.Should().Be("Đã sửa thành lời thoại mới");
    }

    [Fact]
    public async Task Close_Kept_ByWriter_Succeeds_AndRecordsResolution()
    {
        var comment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Cần đổi giọng văn", _producerId);
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();

        var cmd = new CloseScriptCommentCommand(_chapter.Id, comment.Id, _writerId, ScriptCommentResolution.Kept, "Giữ nguyên vì hợp tính cách nhân vật");
        var result = await _handlers.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Resolution.Should().Be("Kept");
        result.Value.ResolutionReply.Should().Be("Giữ nguyên vì hợp tính cách nhân vật");
    }

    [Fact]
    public async Task Close_ByEditor_ReturnsForbidden()
    {
        var comment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Góp ý kịch bản", _editorId);
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();

        var cmd = new CloseScriptCommentCommand(_chapter.Id, comment.Id, _editorId, ScriptCommentResolution.Fixed, null);
        var result = await _handlers.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Contain("Chỉ Writer");
    }

    [Fact]
    public async Task Withdraw_ByAuthor_SetsWithdrawnAt_AndDoesNotHardDelete()
    {
        var comment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Nhầm ý, rút lại", _editorId);
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();

        var cmd = new WithdrawScriptCommentCommand(_chapter.Id, comment.Id, _editorId);
        var result = await _handlers.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.WithdrawnAt.Should().NotBeNull();

        var inDb = await _db.ScriptComments.FindAsync(comment.Id);
        inDb.Should().NotBeNull();
        inDb!.IsWithdrawn.Should().BeTrue();
        inDb.WithdrawnAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Withdraw_ByNonAuthor_ReturnsForbidden()
    {
        var comment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Góp ý của Editor", _editorId);
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();

        var cmd = new WithdrawScriptCommentCommand(_chapter.Id, comment.Id, _writerId);
        var result = await _handlers.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        result.ErrorMessage.Should().Contain("Chỉ tác giả");
    }

    [Fact]
    public async Task Close_WhenAlreadyWithdrawn_ReturnsConflict()
    {
        var comment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Góp ý đã rút", _editorId);
        comment.Withdraw(_editorId);
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();

        var cmd = new CloseScriptCommentCommand(_chapter.Id, comment.Id, _writerId, ScriptCommentResolution.Fixed, null);
        var result = await _handlers.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("đã được rút");
    }

    [Fact]
    public async Task Withdraw_WhenAlreadyClosed_ReturnsConflict()
    {
        var comment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Góp ý đã đóng", _editorId);
        comment.Close(_writerId, ScriptCommentResolution.Fixed, "Đã sửa");
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();

        var cmd = new WithdrawScriptCommentCommand(_chapter.Id, comment.Id, _editorId);
        var result = await _handlers.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("đã đóng");
    }

    [Fact]
    public async Task GetScriptComments_WhenLineDeleted_ReturnsIsLineDeletedTrue()
    {
        var commentOnLive = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, "live", "Góp ý dòng còn sống", _editorId);
        var deletedLineId = Guid.NewGuid();
        var commentOnDeleted = ScriptComment.Create(_chapter.Id, _scene.Id, deletedLineId, "dead", "Góp ý dòng đã bị xóa", _editorId);

        _db.ScriptComments.AddRange(commentOnLive, commentOnDeleted);
        await _db.SaveChangesAsync();

        var query = new GetScriptCommentsQuery(_chapter.Id, _writerId);
        var result = await _handlers.Handle(query, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var dtos = result.Value!;
        var liveDto = dtos.Single(d => d.Id == commentOnLive.Id);
        var deletedDto = dtos.Single(d => d.Id == commentOnDeleted.Id);

        liveDto.IsLineDeleted.Should().BeFalse();
        deletedDto.IsLineDeleted.Should().BeTrue();
    }

    [Fact]
    public async Task GetChapterReadiness_ExcludesClosedAndWithdrawnComments_FromOpenCount()
    {
        var openComment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Góp ý mở 1", _editorId);
        var closedComment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Góp ý đã đóng", _editorId);
        closedComment.Close(_writerId, ScriptCommentResolution.Fixed, "Fixed");
        var withdrawnComment = ScriptComment.Create(_chapter.Id, _scene.Id, _line1.Id, null, "Góp ý đã rút", _editorId);
        withdrawnComment.Withdraw(_editorId);

        _db.ScriptComments.AddRange(openComment, closedComment, withdrawnComment);

        var pipeline = PipelineDefinition.Create(_studio.Id, "Default", seriesId: _series.Id);
        var pencil = pipeline.AddStage("Pencil", "pencil", 1, allowedRole: WorkspaceRole.Artist, isInitial: true);
        _db.PipelineDefinitions.Add(pipeline);
        _db.PipelineStages.Add(pencil);

        var bible = SeriesBible.Create(_series.Id, _studio.Id, "Bible");
        _db.SeriesBibles.Add(bible);

        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(_studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(_studio.Id, _writerId, WorkspaceRole.Writer),
            WorkspaceMember.Create(_studio.Id, _editorId, WorkspaceRole.Editor)
        );
        await _db.SaveChangesAsync();

        var resolver = new ChapterCastInheritanceResolver(_db);
        var castService = new ChapterCastService(_db, resolver);
        var castGate = new ChapterCastGate(_db, castService, resolver);

        var readinessHandler = new GetChapterReadinessQueryHandler(_db, _auth.Object, castGate);
        var readiness = await readinessHandler.Handle(new GetChapterReadinessQuery(_chapter.Id, _producerId), CancellationToken.None);

        readiness.IsSuccess.Should().BeTrue();
        var dto = readiness.Value!;
        dto.Script.OpenScriptCommentCount.Should().Be(1);
        dto.Script.UnresolvedCommentsCount.Should().Be(1);
        dto.Warnings.Should().Contain(w => w.Code == "UNRESOLVED_SCRIPT_COMMENTS" && w.Message.Contains("Còn 1 góp ý"));
    }
}
