using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Languages;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Application.SeriesTests;

/// <summary>TASK-56.1 (Q49): ngôn ngữ nội dung vi/en/ja, gốc cố định vi, ngôn ngữ phát hành en/ja.</summary>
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
    [InlineData("en")]
    [InlineData("ja")]
    public void TranslationLanguage_CannotBecomeOriginal(string original)
    {
        FluentActions.Invoking(() => _series.SetLanguages(original, ["vi"])).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void NewSeries_ReleasesInVietnameseEnglishJapanese()
    {
        DomainSeries.Create(Guid.NewGuid(), "Sun Blade", ReadingDirection.RightToLeft)
            .ReleaseLanguages.Should().Equal("vi", "en", "ja");
    }
}
