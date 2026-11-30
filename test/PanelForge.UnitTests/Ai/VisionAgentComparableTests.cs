using FluentAssertions;
using Microsoft.Extensions.AI;
using PanelForge.AI.Agents;
using PanelForge.AI.Contracts;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>TASK-408: model báo "không so được" thì Vision trả thành công nhưng không có điểm, không đoán điểm lệch.</summary>
public sealed class VisionAgentComparableTests
{
    private sealed class FixedChat(string json) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, json)));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static Task<VisionCompareResponse> Run(string json)
    {
        var png = new ImageReference("x", "image/png", Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47]));
        return new VisionAgent(new FixedChat(json)).RunAsync(
            new VisionCompareRequest(AiProtocol.ProviderGemini, "m", null, "Rin", png, png), default);
    }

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
}
