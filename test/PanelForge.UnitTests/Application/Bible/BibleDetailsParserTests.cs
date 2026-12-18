using FluentAssertions;
using PanelForge.Application.Features.Bible.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Bible;

public class BibleDetailsParserTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{}")]
    public void Parse_EmptyOrWhitespace_ReturnsEmptyDetails(string? input)
    {
        var details = BibleDetailsParser.Parse(input);
        details.Age.Should().BeNull();
        details.ArtistNotes.Should().BeNull();
        details.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Parse_NewFormat_ExtractsDirectFields()
    {
        var json = """
        {
            "age": "17 tuổi",
            "artistNotes": "Nhân vật thiếu niên, tóc đen ngắn, ánh mắt cương nghị."
        }
        """;

        var details = BibleDetailsParser.Parse(json);
        details.Age.Should().Be("17 tuổi");
        details.ArtistNotes.Should().Be("Nhân vật thiếu niên, tóc đen ngắn, ánh mắt cương nghị.");
    }

    [Fact]
    public void Parse_Legacy4Groups_ExtractsAgeAndCombinesIntoArtistNotes()
    {
        var json = """
        {
            "body": {
                "age": "18 tuổi",
                "height": "1m78",
                "build": "Gầy gò"
            },
            "face": {
                "hair": "Tóc bạch kim",
                "eyes": "Mắt đỏ",
                "marks": "Vết sẹo chéo qua mắt phải"
            },
            "costume": {
                "outfit": "Áo choàng rách",
                "accessories": "Dây chuyền khắc gia huy"
            },
            "art": {
                "inkTone": "Đổ bóng tương phản mạnh",
                "expressions": "Lạnh lùng, hiếm khi cười",
                "forbidden": "Tuyệt đối không vẽ mắt màu xanh"
            }
        }
        """;

        var details = BibleDetailsParser.Parse(json);
        details.Age.Should().Be("18 tuổi");
        details.ArtistNotes.Should().NotBeNullOrWhiteSpace();
        details.ArtistNotes.Should().Contain("- Chiều cao: 1m78");
        details.ArtistNotes.Should().Contain("- Vóc dáng / Thể chất: Gầy gò");
        details.ArtistNotes.Should().Contain("- Kiểu tóc / Màu tóc: Tóc bạch kim");
        details.ArtistNotes.Should().Contain("- Lưu ý cấm kỵ / Tránh vẽ sai: Tuyệt đối không vẽ mắt màu xanh");
    }

    [Fact]
    public void Parse_LegacyAttributesFormat_ExtractsAgeAndBullets()
    {
        var json = """
        {
            "turnaroundGallery": ["https://cdn.example.com/sheet.png"],
            "attributes": {
                "age": "25-28",
                "height": "1m85",
                "forbidden": "Không vẽ trang sức vàng"
            }
        }
        """;

        var details = BibleDetailsParser.Parse(json);
        details.Age.Should().Be("25-28");
        details.ArtistNotes.Should().Contain("- Chiều cao: 1m85");
        details.ArtistNotes.Should().Contain("- Lưu ý cấm kỵ / Tránh vẽ sai: Không vẽ trang sức vàng");
        details.ArtistNotes.Should().NotContain("turnaroundGallery");
    }

    [Fact]
    public void Parse_UnifiedBriefInAttributes_DoesNotExposeTechnicalFieldOrDuplicateText()
    {
        var json = """
        {
            "artistNotes": "Tự tin, tóc xanh buộc gọn.",
            "attributes": {
                "artistNotes": "Tự tin, tóc xanh buộc gọn.",
                "height": "1m68"
            }
        }
        """;

        var details = BibleDetailsParser.Parse(json);

        details.ArtistNotes.Should().Be(
            "Tự tin, tóc xanh buộc gọn.\n\n- Chiều cao: 1m68");
        details.ArtistNotes.Should().NotContain("artistNotes:");
        details.ArtistNotes!.Split(
            "Tự tin, tóc xanh buộc gọn.",
            StringSplitOptions.None).Should().HaveCount(2);
    }

    [Fact]
    public void Parse_IgnoresDeliverablesFields()
    {
        var json = """
        {
            "attributes": {
                "age": "16",
                "charTurnaround": "turnaround_image",
                "charExpressions": "expression_sheet",
                "appearance": "Áo sơ mi trắng"
            }
        }
        """;

        var details = BibleDetailsParser.Parse(json);
        details.Age.Should().Be("16");
        details.ArtistNotes.Should().Contain("- Đặc điểm ngoại hình: Áo sơ mi trắng");
        details.ArtistNotes.Should().NotContain("charTurnaround");
        details.ArtistNotes.Should().NotContain("charExpressions");
    }

    [Fact]
    public void Serialize_ProducesCleanJson()
    {
        var json = BibleDetailsParser.Serialize("20 tuổi", "Ghi chú mẫu");
        json.Should().Contain("\"age\":\"20 tuổi\"");
        json.Should().Contain("\"artistNotes\":\"Ghi chú mẫu\"");
    }

    [Fact]
    public void NormalizeJson_ConvertsLegacyToCleanFormat()
    {
        var legacy = """
        {
            "body": { "age": "15" },
            "face": { "hair": "Xanh lam" }
        }
        """;

        var normalized = BibleDetailsParser.NormalizeJson(legacy);
        normalized.Should().Contain("\"age\":\"15\"");
        normalized.Should().Contain("Kiểu tóc / Màu tóc: Xanh lam");
    }

    [Fact]
    public void RevisionDto_ReadsAgeAndNotesFromSnapshotDetailsJson()
    {
        var snapshot = """
        {"Id":"852514d9-3822-40f1-881d-ec4b9f683805","Name":"GOKU","Description":"Võ phục","DetailsJson":"{\"age\":\"15\",\"artistNotes\":\"Tóc dài hơn\"}","StageName":"Thiếu niên"}
        """;
        var dto = new PanelForge.Application.Features.Bible.Models.BibleEntryRevisionDto(
            Guid.NewGuid(), Guid.NewGuid(), 1, "s", snapshot, "h", null, null, false, DateTime.UtcNow);

        dto.Age.Should().Be("15");
        dto.ArtistNotes.Should().Be("Tóc dài hơn");
    }

    // F4 (TASK-87.4): ba luật kiểm mạch truyện đọc các mốc chương trong DetailsJson; lưu qua API không được làm mất chúng.
    [Fact]
    public void NormalizeJson_KeepsContinuityMarkers()
    {
        var raw = """
        {"age":"30","diesAtChapter":2,"revivesAtChapter":9,"availableFromChapter":5,
         "revealedFromChapter":4,"knownBy":[{"character":"Arthur","fromChapter":3}],
         "appearance":"Áo choàng đỏ"}
        """;

        var normalized = BibleDetailsParser.NormalizeJson(raw);

        using var doc = System.Text.Json.JsonDocument.Parse(normalized);
        var root = doc.RootElement;
        root.GetProperty("diesAtChapter").GetInt32().Should().Be(2);
        root.GetProperty("revivesAtChapter").GetInt32().Should().Be(9);
        root.GetProperty("availableFromChapter").GetInt32().Should().Be(5);
        root.GetProperty("revealedFromChapter").GetInt32().Should().Be(4);
        root.GetProperty("knownBy")[0].GetProperty("fromChapter").GetInt32().Should().Be(3);
        root.GetProperty("age").GetString().Should().Be("30");
        root.GetProperty("artistNotes").GetString().Should().Contain("Áo choàng đỏ");
    }

    [Fact]
    public void Serialize_FormFields_CarriesMarkersFromSource()
    {
        var json = BibleDetailsParser.Serialize("31", "Tóc bạc", """{"age":"30","diesAtChapter":2}""");

        BibleDetailsParser.Parse(json).Should().Be(new BibleDetails("31", "Tóc bạc"));
        json.Should().Contain("\"diesAtChapter\":2");
    }

    [Fact]
    public void Parse_StringMarker_IsNotFoldedIntoArtistNotes()
    {
        BibleDetailsParser.Parse("""{"diesAtChapter":"2","hair":"Đen"}""").ArtistNotes
            .Should().NotContain("diesAtChapter").And.Contain("Đen");
    }

    [Fact]
    public void NormalizedMarkers_StillTriggerCharacterAfterDeath()
    {
        var speakerId = Guid.NewGuid();
        var details = BibleDetailsParser.NormalizeJson("""{"age":"30","diesAtChapter":2}""");
        var entries = new Dictionary<Guid, PanelForge.Application.Features.Consistency.Common.CheckEntry>
        {
            [speakerId] = new(speakerId, "Arthur", PanelForge.Domain.Enums.BibleEntryCategory.Character, 1, detailsJson: details)
        };
        var lines = new List<PanelForge.Application.Features.Consistency.Common.CheckLine>
        {
            new(Guid.NewGuid(), 1, "Ta trở lại rồi.", null, speakerId, [])
        };

        PanelForge.Application.Features.Consistency.Common.ConsistencyChecker.Check(3, lines, entries)
            .Should().Contain(x => x.RuleCode == PanelForge.Application.Features.Consistency.Common.ConsistencyChecker.CharacterAfterDeath);
    }
}