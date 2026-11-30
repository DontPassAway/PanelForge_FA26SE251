using FluentAssertions;
using PanelForge.Application.Common;
using PanelForge.Application.Features.Bible.Commands.Glossary;
using PanelForge.Application.Features.Bible.Queries.GetBibleGlossary;
using PanelForge.Application.Features.Chapters.Common;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;
using G = PanelForge.Application.Features.Chapters.Common.TranslationGlossaryRules.GlossaryEntry;

namespace PanelForge.UnitTests.Application.Editions;

/// <summary>TASK-401 (BR-34): bản dịch dùng đúng tên trong Series Bible; chỉ cảnh báo, không chặn nộp.</summary>
public class TranslationGlossaryTests
{
    private static ElementState Balloon(string source, string translated) =>
        new() { ElementId = Guid.NewGuid(), SourceElementId = Guid.NewGuid(), SourceText = source, Content = translated };

    [Theory]
    [InlineData("Lam ơi, chạy đi!", "Lam, run!", false)]   // tên riêng nhân vật giữ nguyên
    [InlineData("Lam ơi, chạy đi!", "Blue, run!", true)]   // dịch mất tên nhân vật
    [InlineData("Anh ấy chạy đi!", "He runs!", false)]     // "Lam" không có trong bản gốc
    public void Character_WithoutGlossary_KeepsOwnName(string source, string translated, bool warns)
    {
        var warnings = TranslationGlossaryRules.Evaluate([Balloon(source, translated)],
            [new G("Lam", BibleEntryCategory.Character, null)]);

        warnings.Any(w => w.Code == TranslationGlossaryRules.GlossaryMismatch).Should().Be(warns);
    }

    [Theory]
    [InlineData("Về Làng Lá thôi.", "Back to the leaf village.", false)] // khớp không phân biệt hoa thường
    [InlineData("Về Làng Lá thôi.", "Back to Konoha.", true)]
    public void Location_WithGlossary_MustUseAgreedTerm(string source, string translated, bool warns)
    {
        var warnings = TranslationGlossaryRules.Evaluate([Balloon(source, translated)],
            [new G("Làng Lá", BibleEntryCategory.Location, "Leaf Village")]);

        warnings.Should().HaveCount(warns ? 1 : 0);
        if (warns) warnings[0].Message.Should().Contain("Leaf Village");
    }

    [Fact]
    public void Location_WithoutGlossary_IsNotChecked()
    {
        // Địa điểm thường được dịch: chưa chốt thuật ngữ thì không đoán
        TranslationGlossaryRules.Evaluate([Balloon("Về Làng Lá thôi.", "Back to Konoha.")],
            [new G("Làng Lá", BibleEntryCategory.Location, null)]).Should().BeEmpty();
    }

    [Fact]
    public void ShortName_MatchesWholeWordOnly()
    {
        // "An" không được khớp trong "Anh"
        TranslationGlossaryRules.Evaluate([Balloon("Anh ấy đây.", "Here he is.")],
            [new G("An", BibleEntryCategory.Character, null)]).Should().BeEmpty();
        TranslationGlossaryRules.Evaluate([Balloon("An đây.", "Here she is.")],
            [new G("An", BibleEntryCategory.Character, null)]).Should().ContainSingle();
    }

    [Fact]
    public void EmptyTranslation_IsLeftToMissingBalloonCheck()
    {
        TranslationGlossaryRules.Evaluate([Balloon("Lam ơi!", "")],
            [new G("Lam", BibleEntryCategory.Character, null)]).Should().BeEmpty();
    }

    [Fact]
    public async Task Upsert_CreatesThenRenames_AndLoadFeedsTheRule()
    {
        var (db, series, entry) = Seed();
        var upsert = new UpsertBibleGlossaryTermCommandHandler(db);

        (await upsert.Handle(new UpsertBibleGlossaryTermCommand(series.Id, entry.Id, "EN", " Leaf Village "), default))
            .Value!.Term.Should().Be("Leaf Village");
        (await upsert.Handle(new UpsertBibleGlossaryTermCommand(series.Id, entry.Id, "en", "Hidden Leaf"), default))
            .IsSuccess.Should().BeTrue();

        db.BibleGlossaryTerms.Should().ContainSingle(g => g.Term == "Hidden Leaf" && g.LanguageCode == "en");
        var glossary = await TranslationGlossaryRules.LoadAsync(db, series.Id, "en", default);
        glossary.Should().ContainSingle(g => g.Name == "Làng Lá" && g.Term == "Hidden Leaf");

        var rows = (await new GetBibleGlossaryQueryHandler(db).Handle(new GetBibleGlossaryQuery(series.Id, "en"), default)).Value!;
        rows.Should().Contain(r => r.EntryId == entry.Id && r.Term == "Hidden Leaf");
        rows.Should().Contain(r => r.EntryName == "Lam" && r.Term == null, "mục chưa chốt vẫn hiện để điền");
    }

    [Fact]
    public async Task Upsert_RejectsOriginalLanguage_ForeignEntry_AndEmptyTerm()
    {
        var (db, series, entry) = Seed();
        var upsert = new UpsertBibleGlossaryTermCommandHandler(db);

        (await upsert.Handle(new UpsertBibleGlossaryTermCommand(series.Id, entry.Id, "vi", "Làng Lá"), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation, "ngôn ngữ gốc không cần thuật ngữ dịch");
        (await upsert.Handle(new UpsertBibleGlossaryTermCommand(Guid.NewGuid(), entry.Id, "en", "X"), default))
            .IsSuccess.Should().BeFalse();
        (await upsert.Handle(new UpsertBibleGlossaryTermCommand(series.Id, entry.Id, "en", "   "), default))
            .ErrorCode.Should().Be(ResultErrorCodes.Validation);
    }

    [Fact]
    public async Task Delete_RemovesTerm_SoItCanBeCreatedAgain()
    {
        var (db, series, entry) = Seed();
        var upsert = new UpsertBibleGlossaryTermCommandHandler(db);
        await upsert.Handle(new UpsertBibleGlossaryTermCommand(series.Id, entry.Id, "en", "Leaf Village"), default);

        (await new DeleteBibleGlossaryTermCommandHandler(db).Handle(new DeleteBibleGlossaryTermCommand(series.Id, entry.Id, "en"), default))
            .IsSuccess.Should().BeTrue();
        (await upsert.Handle(new UpsertBibleGlossaryTermCommand(series.Id, entry.Id, "en", "Hidden Leaf"), default))
            .IsSuccess.Should().BeTrue();
        db.BibleGlossaryTerms.Should().ContainSingle(g => g.Term == "Hidden Leaf");
    }

    private static (PanelForge.Infrastructure.Persistence.PanelForgeDbContext Db, Series Series, BibleEntry Location) Seed()
    {
        var db = InMemoryDb.Create();
        var series = Series.Create(Guid.NewGuid(), "Đốm Lửa", ReadingDirection.RightToLeft);
        var bible = SeriesBible.Create(series.Id, Guid.NewGuid(), "Master Bible");
        var location = bible.AddEntry(BibleEntryCategory.Location, "LANG_LA", "Làng Lá", "Ngôi làng của nhân vật chính");
        bible.AddEntry(BibleEntryCategory.Character, "LAM", "Lam", "Nhân vật chính");
        db.Series.Add(series);
        db.SeriesBibles.Add(bible);
        db.SaveChanges();
        return (db, series, location);
    }
}
