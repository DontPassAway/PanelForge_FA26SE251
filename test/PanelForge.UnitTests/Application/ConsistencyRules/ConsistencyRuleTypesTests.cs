using FluentAssertions;
using PanelForge.Application.Features.ConsistencyRules.Commands.CreateConsistencyRule;
using PanelForge.Application.Features.ConsistencyRules.Commands.UpdateConsistencyRule;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.ConsistencyRules;

/// <summary>Luật riêng series: chỉ 4 loại checker thực sự kiểm, thiếu cấu hình thì từ chối thay vì lưu luật "chết".</summary>
public sealed class ConsistencyRuleTypesTests
{
    private readonly PanelForgeDbContext _db = InMemoryDb.Create();
    private readonly Guid _producer = Guid.NewGuid();
    private readonly Series _series;
    private readonly BibleEntry _hero;
    private readonly BibleEntry _sword;
    private readonly BibleEntry _otherSeriesHero;

    public ConsistencyRuleTypesTests()
    {
        var workspace = StudioWorkspace.Create("Studio", _producer, 10_000_000);
        _db.StudioWorkspaces.Add(workspace);
        _db.WorkspaceMembers.Add(WorkspaceMember.Create(workspace.Id, _producer, WorkspaceRole.Producer));
        _series = Series.Create(workspace.Id, "Manga", ReadingDirection.RightToLeft);
        var other = Series.Create(workspace.Id, "Khác", ReadingDirection.RightToLeft);
        _db.Series.AddRange(_series, other);

        var bible = SeriesBible.Create(_series.Id, workspace.Id, "Bible");
        _hero = bible.AddEntry(BibleEntryCategory.Character, "HERO", "Hero", "Nhân vật chính");
        _sword = bible.AddEntry(BibleEntryCategory.Prop, "SWORD", "Kiếm", "Thanh kiếm");
        var otherBible = SeriesBible.Create(other.Id, workspace.Id, "Bible khác");
        _otherSeriesHero = otherBible.AddEntry(BibleEntryCategory.Character, "X", "X", "Nhân vật series khác");
        _db.SeriesBibles.AddRange(bible, otherBible);
        _db.SaveChanges();
    }

    private Task<PanelForge.Application.Common.Result<PanelForge.Application.Features.ConsistencyRules.Models.ConsistencyRuleDto>> Create(
        string type, string? pattern = null, string? config = null, string severity = "Warning") =>
        new CreateConsistencyRuleCommandHandler(_db).Handle(
            new CreateConsistencyRuleCommand(_series.Id, _producer, "Luật", type, Pattern: pattern, Severity: severity,
                ConfigurationJson: config), default);

    [Theory]
    [InlineData("Character")]
    [InlineData("FactCheck")]
    [InlineData("StrictSpelling")]
    public async Task UnknownType_IsRejected_WithTheFourAllowedTypes(string type)
    {
        var r = await Create(type, pattern: "abc");

        r.IsSuccess.Should().BeFalse();
        r.ErrorMessage.Should().Contain("BannedPattern").And.Contain("DialogueOverflow")
            .And.Contain("CharacterDeath").And.Contain("PropAvailability");
    }

    [Fact]
    public async Task BannedPattern_NeedsValidRegex_AndTypeIsNormalized()
    {
        (await Create("BannedPattern")).IsSuccess.Should().BeFalse();
        (await Create("BannedPattern", pattern: "((")).ErrorMessage.Should().Contain("regex");

        var ok = await Create("bannedpattern", pattern: "đồ ngốc|mẹ kiếp", severity: "Error");

        ok.IsSuccess.Should().BeTrue();
        ok.Value!.RuleType.Should().Be("BannedPattern");
    }

    [Fact]
    public async Task PatternOnOtherType_IsRejected()
    {
        var r = await Create("DialogueOverflow", pattern: "abc", config: """{"maxChars":80}""");

        r.IsSuccess.Should().BeFalse();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("""{"maxChars":0}""", false)]
    [InlineData("""{"maxChars":80}""", true)]
    public async Task DialogueOverflow_NeedsPositiveMaxChars(string? config, bool ok)
    {
        (await Create("DialogueOverflow", config: config)).IsSuccess.Should().Be(ok);
    }

    [Fact]
    public async Task CharacterDeath_NeedsCharacterOfThisSeries_AndReviveAfterDeath()
    {
        (await Create("CharacterDeath", config: $$"""{"characterId":"{{_sword.Id}}","diesAtChapter":3}""")).IsSuccess
            .Should().BeFalse("đạo cụ không phải nhân vật");
        (await Create("CharacterDeath", config: $$"""{"characterId":"{{_otherSeriesHero.Id}}","diesAtChapter":3}""")).IsSuccess
            .Should().BeFalse("nhân vật của series khác");
        (await Create("CharacterDeath", config: $$"""{"characterId":"{{_hero.Id}}","diesAtChapter":3,"revivesAtChapter":2}""")).IsSuccess
            .Should().BeFalse("hồi sinh trước khi chết");

        (await Create("CharacterDeath", config: $$"""{"characterId":"{{_hero.Id}}","diesAtChapter":3,"revivesAtChapter":7}""")).IsSuccess
            .Should().BeTrue();
    }

    [Fact]
    public async Task PropAvailability_NeedsEntryOfThisSeries()
    {
        (await Create("PropAvailability", config: """{"notBeforeChapter":2}""")).IsSuccess.Should().BeFalse();
        (await Create("PropAvailability", config: $$"""{"entryId":"{{_otherSeriesHero.Id}}","notBeforeChapter":2}""")).IsSuccess
            .Should().BeFalse();

        (await Create("PropAvailability", config: $$"""{"entryId":"{{_sword.Id}}","notBeforeChapter":2}""")).IsSuccess
            .Should().BeTrue();
    }

    [Fact]
    public async Task InvalidSeverity_IsRejected()
    {
        (await Create("BannedPattern", pattern: "abc", severity: "Critical")).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Update_ValidatesAgainstStoredConfig_WhenConfigOmitted()
    {
        var created = await Create("DialogueOverflow", config: """{"maxChars":80}""");
        var update = new UpdateConsistencyRuleCommandHandler(_db);

        var keepConfig = await update.Handle(new UpdateConsistencyRuleCommand(created.Value!.Id, _series.Id, _producer,
            "Thoại ngắn", "DialogueOverflow", null, true, null, "Info", null), default);
        var switchType = await update.Handle(new UpdateConsistencyRuleCommand(created.Value.Id, _series.Id, _producer,
            "Thoại ngắn", "CharacterDeath", null, true, null, "Info", null), default);

        keepConfig.IsSuccess.Should().BeTrue("cấu hình cũ {maxChars:80} vẫn được giữ");
        switchType.IsSuccess.Should().BeFalse("đổi sang nhân vật chết mà không gửi cấu hình mới");
    }
}
