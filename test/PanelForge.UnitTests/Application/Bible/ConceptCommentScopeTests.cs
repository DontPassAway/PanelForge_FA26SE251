using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Bible.Commands.ConceptComments;
using PanelForge.Application.Features.Bible.Models;
using PanelForge.Application.Features.Bible.Queries.GetBibleConceptComments;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Workflow;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Bible;

/// <summary>
/// TASK-63: bình luận concept chỉ gắn RevisionId. Bộ lọc vai trò kiểm theo seriesId và handler kiểm entry thuộc series đó,
/// nên revisionId trên route phải thuộc đúng entry; nếu không, thành viên series A đọc/trả lời/đánh dấu bình luận của series B.
/// </summary>
public class ConceptCommentScopeTests
{
    private readonly Guid _seriesA = Guid.NewGuid();
    private readonly Guid _memberOfA = Guid.NewGuid();
    private readonly List<BibleConceptComment> _comments = [];
    private readonly Mock<IPanelForgeDbContext> _db = new();
    private readonly BibleEntry _entryA;
    private readonly BibleEntryRevision _revisionA;
    private readonly BibleEntryRevision _revisionB;
    private readonly BibleConceptComment _commentB;

    public ConceptCommentScopeTests()
    {
        var bibleA = SeriesBible.Create(_seriesA, Guid.NewGuid(), "Bible A");
        _entryA = bibleA.AddEntry(BibleEntryCategory.Character, "HERO", "Hero A", "Nhân vật series A");
        _revisionA = _entryA.AddRevision("v1", "{}", "hash-a", isInitialVersion: true);
        _revisionA.SubmitConcept(Guid.NewGuid(), "https://r2/a.png", "v1");

        var bibleB = SeriesBible.Create(Guid.NewGuid(), Guid.NewGuid(), "Bible B");
        var entryB = bibleB.AddEntry(BibleEntryCategory.Character, "VILLAIN", "Villain B", "Nhân vật series B");
        _revisionB = entryB.AddRevision("v1", "{}", "hash-b", isInitialVersion: true);
        _revisionB.SubmitConcept(Guid.NewGuid(), "https://r2/b.png", "v1");
        _commentB = BibleConceptComment.Create(_revisionB.Id, _revisionB.CurrentConceptEventId!.Value, Guid.NewGuid(), "Góp ý nội bộ B");
        _comments.Add(_commentB);

        _db.Setup(d => d.SeriesBibles).Returns(DbSetMockHelper.CreateDbSetMock(new List<SeriesBible> { bibleA, bibleB }));
        _db.Setup(d => d.BibleEntries).Returns(DbSetMockHelper.CreateDbSetMock(new List<BibleEntry> { _entryA, entryB }));
        _db.Setup(d => d.BibleEntryRevisions).Returns(DbSetMockHelper.CreateDbSetMock(new List<BibleEntryRevision> { _revisionA, _revisionB }));
        _db.Setup(d => d.BibleConceptComments).Returns(DbSetMockHelper.CreateDbSetMock(_comments));
        _db.Setup(d => d.Notifications).Returns(DbSetMockHelper.CreateDbSetMock(new List<Notification>()));
        _db.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
    }

    [Fact]
    public async Task GetComments_WithRevisionOfAnotherSeries_IsNotFound()
    {
        var result = await new GetBibleConceptCommentsQueryHandler(_db.Object)
            .Handle(new GetBibleConceptCommentsQuery(_seriesA, _entryA.Id, _revisionB.Id), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
    }

    [Fact]
    public async Task GetComments_WithOwnRevision_Succeeds()
    {
        var result = await new GetBibleConceptCommentsQueryHandler(_db.Object)
            .Handle(new GetBibleConceptCommentsQuery(_seriesA, _entryA.Id, _revisionA.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task Reply_ToCommentOfAnotherSeries_IsNotFound_AndWritesNothing()
    {
        var result = await new ReplyBibleConceptCommentCommandHandler(_db.Object).Handle(
            new ReplyBibleConceptCommentCommand(_seriesA, _entryA.Id, _revisionB.Id, _commentB.Id, _memberOfA,
                new ReplyConceptCommentRequest("chen ngang")),
            CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        _comments.Should().ContainSingle();
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Resolve_CommentOfAnotherSeries_IsNotFound_AndLeavesItOpen()
    {
        var result = await new ResolveBibleConceptCommentCommandHandler(_db.Object).Handle(
            new ResolveBibleConceptCommentCommand(_seriesA, _entryA.Id, _revisionB.Id, _commentB.Id, _memberOfA),
            CancellationToken.None);

        result.ErrorCode.Should().Be(ResultErrorCodes.NotFound);
        _commentB.ResolvedAt.Should().BeNull();
        _db.Verify(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
