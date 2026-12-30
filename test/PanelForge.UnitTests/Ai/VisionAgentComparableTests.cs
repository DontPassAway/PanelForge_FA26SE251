using FluentAssertions;
using Microsoft.Extensions.AI;
using PanelForge.AI.Agents;
using PanelForge.AI.Contracts;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>TASK-408: model báo "không so được" thì Vision trả thành công nhưng không có điểm, không đoán điểm lệch.</summary>
public sealed class VisionAgentComparableTests
{
    private sealed class FixedChat(params string[] replies) : IChatClient
    {
        public int Calls;
        public ChatOptions? LastOptions;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, replies[Math.Min(Calls++, replies.Length - 1)])));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static Task<VisionCompareResponse> Run(string json, FixedChat? chat = null,
        string provider = AiProtocol.ProviderGemini, string model = "m")
    {
        var png = new ImageReference("x", "image/png", Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]));
        return new VisionAgent(chat ?? new FixedChat(json)).RunAsync(
            new VisionCompareRequest(provider, model, null, "Rin", png, png), default);
    }

    [Fact]
    public async Task NoDeviationItems_AreDropped_RealOnesKept()
    {
        // TASK-412: model liệt kê cả mục khớp
        var r = await Run("""
            {"score":0.0,"summaryReason":"Tóc sai màu","deviations":[
              {"aspect":"hair","description":"Màu tóc sai (xanh dương thay vì hồng)","regionHint":"đầu","major":true},
              {"aspect":"outfit","description":"Không có sai lệch về trang phục","regionHint":""},
              {"aspect":"accessory","description":"không sai lệch","regionHint":""},
              {"aspect":"face","description":"Khớp với thiết kế","regionHint":""}]}
            """);

        r.Deviations.Should().ContainSingle().Which.Aspect.Should().Be("hair");
    }

    [Fact]
    public async Task MajorDeviation_CapsScoreBelowDefaultThreshold()
    {
        // Đo thật: áo tím thay xanh lá nhưng model vẫn cho 0.8 (trên ngưỡng 0.75)
        var r = await Run("""
            {"score":0.8,"summaryReason":"Áo tím","deviations":[
              {"aspect":"outfit","description":"Áo màu tím thay vì xanh lá","regionHint":"thân","major":true}]}
            """);

        r.Score.Should().Be(0.6m);
        r.Deviations.Should().ContainSingle();
    }

    [Fact]
    public async Task Flags_KnownOnly_AndMonochromeDropsColorDeviations()
    {
        // TASK-453: cờ lạ bị bỏ; bản chì/mực không chấm màu
        const string json = """
            {"score":0.9,"summaryReason":"ok","flags":["ExtraCharacter","hack"],"deviations":[
              {"aspect":"color","description":"Tóc không có màu hồng","major":true}]}
            """;
        var png = new ImageReference("x", "image/png", Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]));
        var request = new VisionCompareRequest(AiProtocol.ProviderGemini, "m", null, "Rin", png, png);

        var color = await new VisionAgent(new FixedChat(json)).RunAsync(request, default);
        color.Flags.Should().Equal(VisionFlags.ExtraCharacter);
        color.Score.Should().Be(0.6m);
        var mono = await new VisionAgent(new FixedChat(json)).RunAsync(request with { Monochrome = true, WholePage = true }, default);
        mono.Score.Should().Be(0.9m);
        mono.Deviations.Should().BeEmpty();
        mono.Flags.Should().BeEmpty("cả trang thì trùng nhân vật tính từ panelCounts, không tin cờ của model");
        foreach (var (counts, duplicated) in new[] { ("[1,1,0]", false), ("[1,2]", true) })
        {
            var page = await new VisionAgent(new FixedChat($$"""{"score":1.0,"deviations":[],"panelCounts":{{counts}}}"""))
                .RunAsync(request with { WholePage = true }, default);
            page.Flags!.Contains(VisionFlags.ExtraCharacter).Should().Be(duplicated);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task MinorOrUnflaggedDeviation_KeepsModelScore(bool? major)
    {
        var flag = major is null ? "" : $",\"major\":{major.Value.ToString().ToLowerInvariant()}";
        var r = await Run($$"""{"score":0.82,"summaryReason":"Lệch nhẹ","deviations":[{"aspect":"outfit","description":"Thiếu một khuy áo","regionHint":"ngực"{{flag}}}]}""");

        r.Score.Should().Be(0.82m);
    }

    [Fact]
    public async Task GeminiModel_KeepsJsonMode()
    {
        var chat = new FixedChat("""{"score":0.8,"deviations":[],"summaryReason":"Khớp"}""");

        await Run("", chat, model: "gemini-2.5-flash");

        chat.LastOptions!.ResponseFormat.Should().Be(ChatResponseFormat.Json);
    }

    [Fact]
    public async Task BrokenJson_IsRepairedOnce_WithTokenCap()
    {
        var chat = new FixedChat("""{"score":0.8,"deviations":[""", """{"score":0.8,"deviations":[],"summaryReason":"Khớp"}""");

        var r = await Run("", chat);

        r.Succeeded.Should().BeTrue(r.ErrorMessage);
        r.Score.Should().Be(0.8m);
        chat.Calls.Should().Be(2);
        chat.LastOptions!.MaxOutputTokens.Should().Be(4096);
        chat.LastOptions.Reasoning!.Effort.Should().Be(ReasoningEffort.Low);
    }

    [Fact]
    public async Task OpenAi_GetsNoReasoningOption()
    {
        var chat = new FixedChat("""{"score":0.8,"deviations":[],"summaryReason":"Khớp"}""");

        await Run("", chat, AiProtocol.ProviderOpenAi);

        chat.LastOptions!.Reasoning.Should().BeNull();
    }

    [Theory]
    [InlineData("[B1] Rin (@RIN): Tóc hồng dài | Ràng buộc: Luôn đeo kính", "Tóc hồng dài Luôn đeo kính")]
    [InlineData("Ràng buộc: Luôn đeo kính", "Luôn đeo kính")]
    [InlineData("Rin | category=Character | description: Tóc hồng dài | details: Luôn đeo kính", "Tóc hồng dài Luôn đeo kính")]
    [InlineData("Tóc hồng dài", "Tóc hồng dài")]
    public void BibleLabels_AreStripped_FromBothBlockFormats(string quote, string expected) =>
        PromptText.StripBibleLabels(quote).Should().Be(expected);

    [Fact]
    public async Task NotComparable_SucceedsWithoutScore_AndKeepsReason()
    {
        var r = await Run("""{"comparable":false,"score":null,"deviations":[],"summaryReason":"Ảnh 1 là hình trừu tượng."}""");

        r.Succeeded.Should().BeTrue();
        r.Comparable.Should().BeFalse();
        r.Score.Should().BeNull();
        r.Deviations.Should().BeEmpty();
        r.SummaryReason.Should().Be("Ảnh 1 là hình trừu tượng.");
    }

    [Theory]
    [InlineData("""{"comparable":true,"score":0.8,"deviations":[],"summaryReason":"Khớp"}""")]
    [InlineData("""{"score":0.8,"deviations":[],"summaryReason":"Khớp"}""")] // model/prompt cũ chưa có field
    public async Task Comparable_OrMissingFlag_ScoresAsBefore(string json)
    {
        var r = await Run(json);

        r.Succeeded.Should().BeTrue();
        r.Comparable.Should().BeTrue();
        r.Score.Should().Be(0.8m);
    }

    [Fact]
    public void OldAiServiceResponse_WithoutComparable_DeserializesAsComparable()
    {
        var json = """{"succeeded":true,"score":0.5,"deviations":[],"summaryReason":"x","model":"m","startedAtUtc":"2026-11-30T00:00:00Z","completedAtUtc":"2026-11-30T00:00:01Z"}""";

        var r = System.Text.Json.JsonSerializer.Deserialize<VisionCompareResponse>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        r!.Comparable.Should().BeTrue();
    }

    [Fact]
    public async Task InvalidBase64_ReturnsInvalidJob_InsteadOfThrowing()
    {
        var bad = new ImageReference("x", "image/png", "not-valid-base64!!!");
        var ok = new ImageReference("y", "image/png", Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]));

        var r = await new VisionAgent(new FixedChat("{}")).RunAsync(
            new VisionCompareRequest(AiProtocol.ProviderGemini, "m", null, "Rin", bad, ok), default);

        r.Succeeded.Should().BeFalse();
        r.ErrorCode.Should().Be("INVALID_JOB");
    }
}
