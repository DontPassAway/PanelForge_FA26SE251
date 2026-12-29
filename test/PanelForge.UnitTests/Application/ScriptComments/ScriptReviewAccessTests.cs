using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.ScriptComments;
using PanelForge.Application.Features.ScriptLines.Queries.GetChapterScriptLines;
using PanelForge.Application.Features.ScriptVersions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.ScriptComments;

/// <summary>R-BE3 + STY-17 (spec V3 §5.7 GY-1..6): một luật quyền đọc bản gửi và góp ý kịch bản.</summary>
public class ScriptReviewAccessTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IWorkspaceAuthorizationService> _auth = new();
    private readonly ScriptCommentHandlers _comments;
    private readonly ScriptVersionQueryHandlers _versions;

    private readonly DomainSeries _series;
    private readonly Chapter _chapter;
    private readonly Chapter _unsubmitted;
    private readonly ScriptLine _line;
    private readonly ScriptVersion _submitted;
    private readonly ScriptVersion _savedOnly;

    private readonly Guid _writerId = Guid.NewGuid();
    private readonly Guid _writer2Id = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _artistId = Guid.NewGuid();
    private readonly Guid _outsiderId = Guid.NewGuid();

    public ScriptReviewAccessTests()
    {
        var studio = StudioWorkspace.Create("Studio", _producerId);
        _series = DomainSeries.Create(studio.Id, "Series", ReadingDirection.RightToLeft);
        _chapter = Chapter.Create(_series.Id, 1, "Chương 1");
        _unsubmitted = Chapter.Create(_series.Id, 2, "Chương 2");
        _line = ScriptLine.Create(_chapter.Id, 1, dialogueText: "Lời thoại");
        _submitted = ScriptVersion.Create(_chapter.Id, 3, "v3", _writerId, "hash3", ScriptSnapshotBuilder.Serialize([]), 1);
        _submitted.MarkSubmitted(_writerId);
        _savedOnly = ScriptVersion.Create(_chapter.Id, 4, "v4", _writerId, "hash4", ScriptSnapshotBuilder.Serialize([]), 1);
        _chapter.SubmitScript(_writerId, _submitted.Id);

        _db.AddRange(studio, _series, _chapter, _unsubmitted, _line, _submitted, _savedOnly);
        _db.SaveChanges();

        Role(_writerId, WorkspaceRole.Writer);
        Role(_writer2Id, WorkspaceRole.Writer);
        Role(_editorId, WorkspaceRole.Editor);
        Role(_producerId, WorkspaceRole.Producer);
        Role(_artistId, WorkspaceRole.Artist);
        Role(_outsiderId, null);

        _comments = new ScriptCommentHandlers(_db, _auth.Object);
        _versions = new ScriptVersionQueryHandlers(_db, _auth.Object);
    }

    private void Role(Guid userId, WorkspaceRole? role) =>
        _auth.Setup(a => a.GetSeriesMemberRoleAsync(userId, _series.Id, It.IsAny<CancellationToken>())).ReturnsAsync(role);

    private Guid User(string key) => key switch
    {
        "editor" => _editorId,
        "producer" => _producerId,
        "writer" => _writerId,
        "artist" => _artistId,
        _ => _outsiderId
    };

    private Task<Result<ScriptCommentDto>> Add(Guid userId, Guid? chapterId = null) =>
        _comments.Handle(new AddScriptCommentCommand(chapterId ?? _chapter.Id, userId, _line.Id, null, "Câu này dài quá"), default);

    private async Task<ScriptComment> SeedComment()
    {
        var comment = ScriptComment.Create(_chapter.Id, _line.Id, null, "Góp ý", _editorId, _submitted.Id);
        _db.ScriptComments.Add(comment);
        await _db.SaveChangesAsync();
        return comment;
    }

    private void Freeze()
    {
        _chapter.StartProduction(_producerId, "hash3");
        _db.SaveChanges();
    }

    [Theory]
    [InlineData("editor", null)]
    [InlineData("producer", null)]
    [InlineData("writer", ResultErrorCodes.Forbidden)]
    [InlineData("artist", ResultErrorCodes.Forbidden)]
    [InlineData("outsider", ResultErrorCodes.Forbidden)]
    public async Task AddComment_PermissionMatrix(string user, string? expectedError)
    {
        var result = await Add(User(user));

        if (expectedError is null)
        {
            result.IsSuccess.Should().BeTrue(result.ErrorMessage);
            result.Value!.ScriptVersionId.Should().Be(_submitted.Id, "GY-2: gắn bản gửi đang đọc");
            result.Value.ScriptVersionNumber.Should().Be(3);
            result.Value.Status.Should().Be("Open");
        }
        else
        {
            result.ErrorCode.Should().Be(expectedError);
        }
    }

    [Fact]
    public async Task StudioMemberWithoutWork_CanComment_ButNotReadLive_SwsD16()
    {
        _auth.Setup(a => a.HasSeriesReadRoleAsync(_outsiderId, _series.Id, It.IsAny<WorkspaceRole[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await Add(_outsiderId);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        (await ScriptReviewAccess.CheckAsync(_db, _auth.Object, _chapter.Id, _outsiderId, ScriptReviewAction.ReadLive, default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task NoSubmittedVersion_AddAndReadSubmitted_Return409()
    {
        (await Add(_editorId, _unsubmitted.Id)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await _versions.Handle(new GetScriptVersionsQuery(_unsubmitted.Id, _producerId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await _versions.Handle(new GetScriptVersionsQuery(_unsubmitted.Id, _writerId), default))
            .IsSuccess.Should().BeTrue("Writer đọc phiên bản của mình");
    }

    [Fact]
    public async Task Reviewer_ReadsOnlySubmittedVersions_NotTheWritersWorkInProgress()
    {
        var list = await _versions.Handle(new GetScriptVersionsQuery(_chapter.Id, _editorId), default);
        list.Value!.Select(v => v.Id).Should().Equal(_submitted.Id);

        (await _versions.Handle(new GetScriptVersionQuery(_chapter.Id, _savedOnly.Id, _editorId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _versions.Handle(new GetScriptVersionQuery(_chapter.Id, _submitted.Id, _editorId), default))
            .IsSuccess.Should().BeTrue();
        (await _versions.Handle(new GetScriptVersionsQuery(_chapter.Id, _writerId), default))
            .Value!.Should().HaveCount(2);

        var lines = new GetChapterScriptLinesQueryHandler(_db, _auth.Object);
        (await lines.Handle(new GetChapterScriptLinesQuery(_chapter.Id, _editorId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _versions.Handle(new GetScriptWorkingCopyQuery(_chapter.Id, _producerId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await lines.Handle(new GetChapterScriptLinesQuery(_chapter.Id, _writerId), default))
            .IsSuccess.Should().BeTrue();

        Freeze();
        (await lines.Handle(new GetChapterScriptLinesQuery(_chapter.Id, _artistId), default))
            .IsSuccess.Should().BeTrue("sau Frozen bản sống là bản khoá");
    }

    [Fact]
    public async Task Frozen_EveryCommentCommand_Returns409()
    {
        var comment = await SeedComment();
        Freeze();

        (await Add(_editorId)).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await _comments.Handle(new CloseScriptCommentCommand(
            _chapter.Id, comment.Id, _writerId, ScriptCommentResolution.Fixed, null), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await _comments.Handle(new ReopenScriptCommentCommand(_chapter.Id, comment.Id, _editorId, "Lý do"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        (await _comments.Handle(new WithdrawScriptCommentCommand(_chapter.Id, comment.Id, _editorId), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }

    [Fact]
    public async Task Close_RecordsResolvedVersion_AndNotifiesAuthorAndEarlierReplier()
    {
        var comment = await SeedComment();
        (await _comments.Handle(new CloseScriptCommentCommand(
            _chapter.Id, comment.Id, _writerId, ScriptCommentResolution.Kept, "Giữ vì hợp giọng nhân vật"), default))
            .Value!.ResolvedInVersionId.Should().Be(_submitted.Id);
        _db.Notifications.Should().ContainSingle(n => n.Type == NotificationType.ScriptCommentClosed
            && n.UserId == _editorId && n.Message == "Giữ vì hợp giọng nhân vật");

        (await _comments.Handle(new ReopenScriptCommentCommand(_chapter.Id, comment.Id, _editorId, "Vẫn quá dài"), default))
            .IsSuccess.Should().BeTrue();
        await _comments.Handle(new CloseScriptCommentCommand(
            _chapter.Id, comment.Id, _writer2Id, ScriptCommentResolution.Fixed, "Đã rút gọn"), default);

        _db.Notifications.Where(n => n.Type == NotificationType.ScriptCommentClosed && n.Message == "Đã rút gọn")
            .Select(n => n.UserId).Should().BeEquivalentTo([_editorId, _writerId]);
    }

    [Fact]
    public async Task Reopen_OnlyAuthor_Once_WithReason_AndNotifiesWriter()
    {
        var comment = await SeedComment();
        await _comments.Handle(new CloseScriptCommentCommand(
            _chapter.Id, comment.Id, _writerId, ScriptCommentResolution.Kept, null), default);

        (await _comments.Handle(new ReopenScriptCommentCommand(_chapter.Id, comment.Id, _producerId, "Lý do"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        (await _comments.Handle(new ReopenScriptCommentCommand(_chapter.Id, comment.Id, _editorId, "  "), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
        (await _comments.Handle(new ReopenScriptCommentCommand(_chapter.Id, comment.Id, _editorId, new string('x', 501)), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);

        var reopened = await _comments.Handle(new ReopenScriptCommentCommand(_chapter.Id, comment.Id, _editorId, "Vẫn quá dài"), default);
        reopened.Value!.Status.Should().Be("Reopened");
        reopened.Value.ReopenCount.Should().Be(1);
        reopened.Value.PreviousResolution.Should().Be("Kept");
        _db.Notifications.Should().Contain(n => n.Type == NotificationType.ScriptCommentReopened
            && n.UserId == _writerId && n.Message == "Vẫn quá dài");

        await _comments.Handle(new CloseScriptCommentCommand(
            _chapter.Id, comment.Id, _writerId, ScriptCommentResolution.Kept, null), default);
        (await _comments.Handle(new ReopenScriptCommentCommand(_chapter.Id, comment.Id, _editorId, "Lần hai"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }
}
