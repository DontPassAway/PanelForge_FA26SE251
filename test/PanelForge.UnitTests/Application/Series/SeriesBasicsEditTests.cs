using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Series.Commands.CreateSeries;
using PanelForge.Application.Features.Series.Commands.UpdateSeries;
using PanelForge.Application.Features.Workspaces.Commands.CreatePersonalWorkspace;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.SeriesTests;

/// <summary>COL-16: Writer sửa tên, giới thiệu khi là chủ không gian viết riêng hoặc nguyên tác của Series CoProduced.</summary>
public class SeriesBasicsEditTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly User _writer = User.Create("writer@test.com", "Writer");
    private readonly User _producer = User.Create("producer@test.com", "Producer");
    private readonly StudioWorkspace _studio;

    public SeriesBasicsEditTests()
    {
        _studio = StudioWorkspace.Create("Koma Studio", _producer.Id);
        _db.Users.AddRange(_writer, _producer);
        _db.StudioWorkspaces.Add(_studio);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(_studio.Id, _writer.Id, WorkspaceRole.Writer));
        _db.SaveChanges();
    }

    private DomainSeries StudioSeries(bool coProduced)
    {
        var source = DomainSeries.Create(Guid.NewGuid(), "Nguyên tác", ReadingDirection.RightToLeft);
        var series = coProduced
            ? DomainSeries.CreateCoProduced(source, _studio.Id, _writer.Id, source.ReadingDirection)
            : DomainSeries.Create(_studio.Id, "Của Studio", ReadingDirection.RightToLeft);
        _db.Series.Add(series);
        _db.SeriesMembers.Add(SeriesMember.Create(series.Id, _writer.Id, WorkspaceRole.Writer));
        _db.SaveChanges();
        return series;
    }

    private Task<Result<PanelForge.Application.Features.Series.Models.SeriesDto>> Rename(DomainSeries series, string? genre = null) =>
        new UpdateSeriesCommandHandler(_db).Handle(new UpdateSeriesCommand(
            series.Id, _writer.Id, "Tên mới", "Giới thiệu mới", series.ReadingDirection, Genre: genre), default);

    [Fact]
    public async Task PersonalOwner_RenamesSeries()
    {
        var ws = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default);
        var created = await new CreateSeriesCommandHandler(_db).Handle(new CreateSeriesCommand(ws.Value!.Id, _writer.Id, "Bản nháp"), default);

        var result = await Rename(_db.Series.Single(s => s.Id == created.Value!.Id));

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Title.Should().Be("Tên mới");
        result.Value.CanEditBasics.Should().BeTrue();
    }

    [Fact]
    public async Task OriginAuthor_RenamesCoProducedSeries()
    {
        var series = StudioSeries(coProduced: true);

        var result = await Rename(series);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.Synopsis.Should().Be("Giới thiệu mới");
        result.Value.OriginAuthorName.Should().Be("Writer");
    }

    [Fact]
    public async Task StudioWriter_OnStudioOwnedSeries_IsForbidden()
    {
        var series = StudioSeries(coProduced: false);

        (await Rename(series)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        series.Title.Should().Be("Của Studio");
    }

    [Fact]
    public async Task OriginAuthor_ChangingStudioField_IsForbidden()
    {
        var series = StudioSeries(coProduced: true);

        var result = await Rename(series, genre: "Kinh dị");

        result.ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
        series.Title.Should().Be("Nguyên tác");
        series.Genre.Should().Be("Action");
    }

    [Fact]
    public async Task PersonalSeries_CreatedWithTitleOnly_LeavesGenreBlankThroughImport()
    {
        var ws = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default);
        var created = await new CreateSeriesCommandHandler(_db).Handle(new CreateSeriesCommand(ws.Value!.Id, _writer.Id, "Naruto"), default);

        created.Value!.Genre.Should().BeEmpty();
        created.Value.ChaptersCount.Should().Be(0);
        DomainSeries.CreateCoProduced(
            _db.Series.Single(s => s.Id == created.Value.Id), _studio.Id, _writer.Id, ReadingDirection.LeftToRight).Genre.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public async Task BlankSynopsis_IsStoredAsNull_OnCreateAndEdit(string? blank)
    {
        var ws = await new CreatePersonalWorkspaceCommandHandler(_db).Handle(new CreatePersonalWorkspaceCommand(_writer.Id), default);
        var created = await new CreateSeriesCommandHandler(_db).Handle(
            new CreateSeriesCommand(ws.Value!.Id, _writer.Id, "Naruto", Synopsis: blank), default);
        var series = _db.Series.Single(s => s.Id == created.Value!.Id);
        series.Synopsis.Should().BeNull();

        await Rename(series);
        series.Synopsis.Should().Be("Giới thiệu mới");
        var cleared = await new UpdateSeriesCommandHandler(_db).Handle(
            new UpdateSeriesCommand(series.Id, _writer.Id, "Naruto", blank, series.ReadingDirection), default);

        cleared.IsSuccess.Should().BeTrue(cleared.ErrorMessage);
        series.Synopsis.Should().BeNull();
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task Producer_ChangesReadingDirection_OnlyOnImportedSeriesBeforeProduction(bool coProduced, bool started, bool allowed)
    {
        var series = StudioSeries(coProduced);
        var chapter = Chapter.Create(series.Id, 1, "Chương 1");
        if (started)
        {
            chapter.SubmitScript(_writer.Id);
            chapter.StartProduction(_producer.Id, null);
        }
        _db.Chapters.Add(chapter);
        await _db.SaveChangesAsync();

        var result = await new UpdateSeriesCommandHandler(_db).Handle(new UpdateSeriesCommand(
            series.Id, _producer.Id, series.Title, null, ReadingDirection.LeftToRight), default);

        result.IsSuccess.Should().Be(allowed);
        series.ReadingDirection.Should().Be(allowed ? ReadingDirection.LeftToRight : ReadingDirection.RightToLeft);
        if (!allowed) result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }
}
