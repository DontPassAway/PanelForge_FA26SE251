using FluentAssertions;
using Moq;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Features.Chapters.Commands.Editions;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.Chapters;

/// <summary>TASK-56.2 (Q49b): mở nhiều ấn bản dịch của một chương trong một lần.</summary>
public class OpenEditionsCommandTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Mock<IPageRepository> _pages = new();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _editorId = Guid.NewGuid();
    private readonly Guid _letterer1 = Guid.NewGuid();
    private readonly Guid _letterer2 = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;

    public OpenEditionsCommandTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _editorId, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, _letterer1, WorkspaceRole.Letterer),
            WorkspaceMember.Create(studio.Id, _letterer2, WorkspaceRole.Letterer));
        _series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft);
        _series.SetLanguages("vi", ["vi", "en", "ja"]);
        _db.Series.Add(_series);
        _db.SeriesMembers.AddRange(
            SeriesMember.Create(_series.Id, _letterer1, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _letterer2, WorkspaceRole.Letterer),
            SeriesMember.Create(_series.Id, _editorId, WorkspaceRole.Editor));
        _chapter = Chapter.Create(_series.Id, 1, "Khởi đầu").InProduction();
        _db.Chapters.Add(_chapter);
        _db.SaveChanges();
    }

    private Task<Result<IReadOnlyList<PanelForge.Application.Features.Chapters.Models.ChapterEditionDto>>> Open(
        Guid? userId = null, params OpenEditionItem[] items) =>
        new OpenEditionsCommandHandler(_db, _pages.Object)
            .Handle(new OpenEditionsCommand(_chapter.Id, items, userId ?? _producerId), default);

    private ChapterEdition? Edition(string lang) =>
        _db.ChapterEditions.SingleOrDefault(e => e.ChapterId == _chapter.Id && e.LanguageCode == lang);

    private static DateTime Due(int days) => DateTime.UtcNow.AddDays(days);

    [Fact]
    public async Task OpensEnglishAndJapanese_WithDifferentTranslatorsAndDueDates()
    {
        var result = await Open(null,
            new("en", _letterer1, Due(3)),
            new("ja", _letterer2, Due(5)));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Select(e => e.LanguageCode).Should().Equal("en", "ja");
        Edition("en")!.AssigneeUserId.Should().Be(_letterer1);
        Edition("ja")!.AssigneeUserId.Should().Be(_letterer2);
        Edition("en")!.DueDate!.Value.Date.Should().Be(Due(3).Date);
        Edition("ja")!.DueDate!.Value.Date.Should().Be(Due(5).Date);
        new[] { Edition("en")!, Edition("ja")! }.Should().OnlyContain(e => e.IsOpened && e.Status == EditionStatus.Draft);
        _db.Notifications.Where(n => n.Type == NotificationType.AssignmentAssigned).Select(n => n.UserId)
            .Should().BeEquivalentTo([_letterer1, _letterer2]);
    }

    [Fact]
    public async Task SameTranslatorForBothLanguages_GetsOneTaskAndNoticePerLanguage()
    {
        var result = await Open(null, new("en", _letterer1), new("ja", _letterer1));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Edition("en")!.AssigneeUserId.Should().Be(_letterer1);
        Edition("ja")!.AssigneeUserId.Should().Be(_letterer1);
        Edition("en")!.Id.Should().NotBe(Edition("ja")!.Id);
        var notices = _db.Notifications.Where(n => n.UserId == _letterer1).Select(n => n.Title).ToList();
        notices.Should().HaveCount(2);
        notices.Should().Contain(t => t.Contains("EN")).And.Contain(t => t.Contains("JA"));

        var tasks = await new PanelForge.Application.Features.Chapters.Queries.GetMyEditionTasks.GetMyEditionTasksQueryHandler(_db)
            .Handle(new PanelForge.Application.Features.Chapters.Queries.GetMyEditionTasks.GetMyEditionTasksQuery(_letterer1), default);
        tasks.Value!.Select(t => t.LanguageCode).Should().BeEquivalentTo(["en", "ja"]);
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("vi")]
    public async Task InvalidLanguage_OpensNothing_AndNamesTheLanguage(string bad)
    {
        var result = await Open(null, new("en", _letterer1), new(bad, _letterer2));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        var errors = result.ErrorDetails.Should().BeAssignableTo<IReadOnlyList<OpenEditionError>>().Subject;
        errors.Should().ContainSingle().Which.LanguageCode.Should().Be(bad);
        Edition("en").Should().BeNull();
        _db.Notifications.Should().BeEmpty();
    }

    [Fact]
    public async Task LanguageOutsideSeriesReleaseLanguages_OpensNothing()
    {
        _series.SetLanguages("vi", ["vi", "en"]);
        await _db.SaveChangesAsync();

        var result = await Open(null, new("en", _letterer1), new("ja", _letterer2));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        ((IReadOnlyList<OpenEditionError>)result.ErrorDetails!).Single().LanguageCode.Should().Be("ja");
        Edition("en").Should().BeNull();
    }

    [Fact]
    public async Task TranslatorWithWrongRole_OpensNothing()
    {
        var result = await Open(null, new("en", _letterer1), new("ja", _editorId));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        ((IReadOnlyList<OpenEditionError>)result.ErrorDetails!).Single().LanguageCode.Should().Be("ja");
        Edition("en").Should().BeNull();
    }

    [Fact]
    public async Task PastDueDate_OpensNothing()
    {
        var result = await Open(null, new("en", _letterer1, Due(-1)), new("ja", _letterer2, Due(2)));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        ((IReadOnlyList<OpenEditionError>)result.ErrorDetails!).Single().LanguageCode.Should().Be("en");
        Edition("ja").Should().BeNull();
    }

    [Fact]
    public async Task AlreadyOpenedLanguage_IsConflict_AndOtherLanguageStaysClosed()
    {
        var en = ChapterEdition.Create(_chapter.Id, "en");
        en.Open(_letterer1, null, _producerId);
        _db.ChapterEditions.Add(en);
        await _db.SaveChangesAsync();

        var result = await Open(null, new("en", _letterer2), new("ja", _letterer2));

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        ((IReadOnlyList<OpenEditionError>)result.ErrorDetails!).Single().LanguageCode.Should().Be("en");
        Edition("en")!.AssigneeUserId.Should().Be(_letterer1);
        Edition("ja").Should().BeNull();
    }

    [Fact]
    public async Task DuplicateLanguage_IsRejected()
    {
        var result = await Open(null, new("ja", _letterer1), new("JA", _letterer2));

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        Edition("ja").Should().BeNull();
    }

    [Fact]
    public async Task EmptyList_IsRejected() =>
        (await Open(null)).ErrorCode.Should().Be(ResultErrorCodes.Validation);

    [Theory]
    [MemberData(nameof(NonProducers))]
    public async Task OnlyProducerCanOpen(Func<OpenEditionsCommandTests, Guid> user)
    {
        var result = await Open(user(this), new("en", _letterer1), new("ja", _letterer2));

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        Edition("en").Should().BeNull();
    }

    public static TheoryData<Func<OpenEditionsCommandTests, Guid>> NonProducers =>
        new() { t => t._editorId, t => t._letterer1, _ => Guid.NewGuid() };

    [Fact]
    public async Task SingleLanguageEndpoint_StillOpensOneEdition()
    {
        var result = await new OpenEditionCommandHandler(_db, _pages.Object)
            .Handle(new OpenEditionCommand(_chapter.Id, "ja", _letterer1, _producerId, Due(2)), default);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        Edition("ja")!.IsOpened.Should().BeTrue();
        Edition("en").Should().BeNull();
    }
}
