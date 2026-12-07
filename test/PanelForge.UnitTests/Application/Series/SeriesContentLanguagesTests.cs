using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Languages;
using PanelForge.Application.Features.Series.Commands.UpdateSeriesLanguages;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.SeriesTests;

/// <summary>TASK-56.1 (Q48): ngôn ngữ nội dung vi/en/ja, gốc cố định vi, ngôn ngữ phát hành en/ja.</summary>
public class SeriesContentLanguagesTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producerId = Guid.NewGuid();
    private readonly Guid _writerId = Guid.NewGuid();
    private readonly DomainSeries _series;
    private readonly Chapter _chapter;

    public SeriesContentLanguagesTests()
    {
        var studio = StudioWorkspace.Create("Studio Moon", _producerId);
        _db.StudioWorkspaces.Add(studio);
        _db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, _producerId, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, _writerId, WorkspaceRole.Writer));
        _series = DomainSeries.Create(studio.Id, "Moon Blade", ReadingDirection.RightToLeft);
        _series.SetLanguages("vi", ["vi", "en"]);
        _db.Series.Add(_series);
        _chapter = Chapter.Create(_series.Id, 1, "Khởi đầu");
        _db.Chapters.Add(_chapter);
        _db.SaveChanges();
    }

    private Task<Result<PanelForge.Application.Features.Series.Models.SeriesDto>> Update(
        IReadOnlyList<string> releases, string? original = "vi", Guid? userId = null) =>
        new UpdateSeriesLanguagesCommandHandler(_db).Handle(
            new UpdateSeriesLanguagesCommand(_series.Id, userId ?? _producerId, original, releases), default);

    [Fact]
    public void Catalog_IsVietnameseEnglishJapanese_WithVietnameseAsOriginal()
    {
        ContentLanguages.All.Should().Equal("vi", "en", "ja");
        ContentLanguages.Translations.Should().Equal("en", "ja");
        ContentLanguages.Normalize(" JA ").Should().Be("ja");
        ContentLanguages.Normalize("ko").Should().BeNull();
        ContentLanguages.IsTranslation("vi").Should().BeFalse();
    }

    [Fact]
    public async Task LanguagesQuery_ReturnsCatalogWithNames()
    {
        var result = await new GetContentLanguagesQueryHandler().Handle(new GetContentLanguagesQuery(), default);

        result.Select(l => l.Code).Should().Equal("vi", "en", "ja");
        result.Should().ContainSingle(l => l.IsOriginal).Which.Code.Should().Be("vi");
        result.Single(l => l.Code == "ja").NativeName.Should().Be("日本語");
    }

    [Theory]
    [InlineData(new[] { "en" }, new[] { "vi", "en" })]
    [InlineData(new[] { "ja" }, new[] { "vi", "ja" })]
    [InlineData(new[] { "en", "ja" }, new[] { "vi", "en", "ja" })]
    public async Task Producer_SavesEnglishJapaneseOrBoth(string[] releases, string[] expected)
    {
        var result = await Update(releases);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.OriginalLanguage.Should().Be("vi");
        result.Value.ReleaseLanguages.Should().Equal(expected);
        _db.ChapterEditions.Where(e => e.ChapterId == _chapter.Id).Select(e => e.LanguageCode)
            .Should().Contain(expected);
    }

    [Fact]
    public async Task MissingOriginal_DefaultsToVietnamese()
    {
        var result = await Update(["ja"], original: null);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.OriginalLanguage.Should().Be("vi");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public async Task TranslationLanguage_CannotBecomeOriginal(string original)
    {
        var result = await Update(["vi", "en", "ja"], original);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _series.OriginalLanguage.Should().Be("vi");
        FluentActions.Invoking(() => _series.SetLanguages(original, ["vi"])).Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("ko")]
    [InlineData("")]
    public async Task UnknownCode_IsRejectedAsValidation(string code)
    {
        var result = await Update(["en", code]);

        result.ErrorCode.Should().Be(ResultErrorCodes.Validation);
        _series.ReleaseLanguages.Should().Equal("vi", "en");
    }

    [Fact]
    public async Task NonProducer_IsForbidden()
    {
        (await Update(["en", "ja"], userId: _writerId)).ErrorCode.Should().Be(ResultErrorCodes.Forbidden);
    }

    [Fact]
    public async Task RemovingLanguage_WithUnopenedDraftEdition_IsAllowed()
    {
        _db.ChapterEditions.Add(ChapterEdition.Create(_chapter.Id, "en"));
        await _db.SaveChangesAsync();

        var result = await Update(["ja"]);

        result.IsSuccess.Should().BeTrue(result.ErrorMessage);
        result.Value!.ReleaseLanguages.Should().Equal("vi", "ja");
    }

    [Fact]
    public async Task RemovingLanguage_WithOpenedEdition_IsConflict()
    {
        var en = ChapterEdition.Create(_chapter.Id, "en");
        en.Open(Guid.NewGuid(), null, _producerId);
        _db.ChapterEditions.Add(en);
        await _db.SaveChangesAsync();

        var result = await Update(["ja"]);

        result.ErrorCode.Should().Be(ResultErrorCodes.Conflict);
        result.ErrorMessage.Should().Contain("en");
        _series.ReleaseLanguages.Should().Equal("vi", "en");
    }

    [Fact]
    public async Task RemovingLanguage_WithPublishedEdition_IsConflict()
    {
        _db.ChapterEditions.Add(ChapterEdition.Create(_chapter.Id, "en", EditionStatus.Published));
        await _db.SaveChangesAsync();

        (await Update(["vi"])).ErrorCode.Should().Be(ResultErrorCodes.Conflict);
    }
}
