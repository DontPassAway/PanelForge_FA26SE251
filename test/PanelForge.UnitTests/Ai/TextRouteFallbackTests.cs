using System.ClientModel;
using System.ClientModel.Primitives;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Moq;
using Polly.Timeout;
using PanelForge.AI.Contracts;
using PanelForge.AI.Gateway;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Common;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Application.Features.AiConfig.Common;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Ai;

/// <summary>
/// Plan 24 quy tắc 2–5 (spec Q50), tuyến Chữ: lỗi tạm thời hoặc key bị từ chối thì chuyển sang API dự phòng;
/// chặn an toàn, lỗi nội dung, model không tồn tại thì không chuyển; lượt đã chuyển chỉ ghi sổ một lần theo API trả lời.
/// </summary>
public class TextRouteFallbackTests
{
    private static readonly AiEndpoint Primary = new("Gemini", "gemini-3.8-flash", "k1", null);
    private static readonly AiEndpoint Backup = new(AiProtocol.ProviderOpenAi, "gpt-5-mini", "k2", null);
    private static readonly ChatMessage[] Messages = [new(ChatRole.User, "hi")];

    private sealed class ScriptedClient(Func<Exception?> next) : IChatClient
    {
        public int Calls { get; private set; }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            var error = next();
            return error is null
                ? Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")))
                : Task.FromException<ChatResponse>(error);
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static ClientResultException Http(int status)
    {
        var response = new Mock<PipelineResponse> { DefaultValue = DefaultValue.Mock };
        response.SetupGet(r => r.Status).Returns(status);
        return new ClientResultException($"HTTP {status}", response.Object);
    }

    private static (FallbackChatClient Client, ScriptedClient Primary, ScriptedClient Backup) Route(Func<Exception?> primaryError)
    {
        var primary = new ScriptedClient(primaryError);
        var backup = new ScriptedClient(() => null);
        return (new FallbackChatClient(Primary, primary, Backup, backup), primary, backup);
    }

    public static TheoryData<Exception, bool> SwitchingErrors() => new()
    {
        { Http(401), true },
        { Http(403), true },
        { Http(408), false },
        { Http(429), false },
        { Http(500), false },
        { Http(503), false },
        { new TimeoutRejectedException(), false },
        { new HttpRequestException("connection reset"), false },
        { new ProviderPausedException("không kết nối được", 30), false },
    };

    [Theory]
    [MemberData(nameof(SwitchingErrors))]
    public async Task TransientOrRejectedKey_SwitchesToFallbackApi_AndFlagsOnlyAuthFailures(Exception primaryError, bool authFailed)
    {
        var (client, primary, backup) = Route(() => primaryError);

        var response = await client.GetResponseAsync(Messages);

        response.Text.Should().Be("ok");
        primary.Calls.Should().Be(1);
        backup.Calls.Should().Be(1);
        client.UsedFallback.Should().BeTrue();
        client.ActiveProvider.Should().Be(AiProtocol.ProviderOpenAi);
        client.ActiveModel.Should().Be("gpt-5-mini");
        client.PrimaryAuthFailed.Should().Be(authFailed, "chỉ 401/403 là key bị từ chối, cần báo Admin (quy tắc 8)");
    }

    public static TheoryData<Exception> NonSwitchingErrors() => new()
    {
        Http(400), // lỗi nội dung yêu cầu: API khác cũng trả 400
        Http(404), // model không tồn tại: lỗi cấu hình, không che đi bằng dự phòng
        new InvalidOperationException("Nội dung bị chặn bởi bộ lọc an toàn"),
    };

    [Theory]
    [MemberData(nameof(NonSwitchingErrors))]
    public async Task ContentOrSafetyErrors_DoNotSwitch_AndSurfaceThePrimaryError(Exception primaryError)
    {
        var (client, primary, backup) = Route(() => primaryError);

        var call = async () => await client.GetResponseAsync(Messages);

        (await call.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(primaryError);
        primary.Calls.Should().Be(1);
        backup.Calls.Should().Be(0);
        client.UsedFallback.Should().BeFalse();
    }

    [Fact]
    public async Task AfterSwitching_LaterCallsOfTheSameTurnGoStraightToFallback()
    {
        var (client, primary, backup) = Route(() => Http(503));

        await client.GetResponseAsync(Messages);
        await client.GetResponseAsync(Messages);

        primary.Calls.Should().Be(1, "lượt đã chuyển không gọi lại API chính đang hỏng");
        backup.Calls.Should().Be(2);
    }

    [Fact]
    public async Task WithoutFallbackApi_TransientErrorPropagates()
    {
        var primary = new ScriptedClient(() => Http(503));
        var client = new FallbackChatClient(Primary, primary);

        var call = async () => await client.GetResponseAsync(Messages);

        await call.Should().ThrowAsync<ClientResultException>();
        client.UsedFallback.Should().BeFalse();
        client.TrySwitchToFallback().Should().BeFalse();
    }

    [Fact]
    public async Task CancelledTurn_DoesNotSwitch()
    {
        using var cts = new CancellationTokenSource();
        var (client, _, backup) = Route(() =>
        {
            cts.Cancel();
            return new TimeoutRejectedException();
        });

        var call = async () => await client.GetResponseAsync(Messages, cancellationToken: cts.Token);

        await call.Should().ThrowAsync<TimeoutRejectedException>();
        backup.Calls.Should().Be(0, "người dùng huỷ lượt thì không tốn thêm lượt gọi API dự phòng");
    }

    private static readonly ResolvedAiCredential PrimaryApi = new(Guid.NewGuid(), "Gemini", "gemini-3.8-flash", null, "k1", null);
    private static readonly ResolvedAiCredential BackupApi =
        new(Guid.NewGuid(), AiProtocol.ProviderOpenAi, "gpt-5-mini", null, "k2", null, IsRouteFallback: true);

    /// <summary>Ghi step + usage của một lượt Copilot trên tuyến cho trước, trả các dòng usage đã ghi.</summary>
    private static async Task<List<AiUsageEntry>> RecordTurnAsync(ResolvedAiRoute route, bool aiServiceUsedFallback)
    {
        var workspaceId = Guid.NewGuid();
        var provider = new CopilotProvider(route, WorkspaceAiConfig.Create(workspaceId), ReservedTokens: 4_000);
        var run = AiWorkflowRun.Create(workspaceId, Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(),
            route.Primary.Provider, route.Primary.TextModel, "brief", ReadingDirection.RightToLeft, 0, 1, null, "{}", "[]",
            AiWorkflowType.Copilot);

        var db = new Mock<IPanelForgeDbContext>();
        db.Setup(d => d.AiAgentSteps).Returns(DbSetMockHelper.CreateDbSetMock(new List<AiAgentStep>()));
        var entries = new List<AiUsageEntry>();
        var usage = new Mock<IAiUsageService>();
        usage.Setup(u => u.RecordAsync(It.IsAny<AiUsageEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AiUsageEntry, CancellationToken>((e, _) => entries.Add(e))
            .ReturnsAsync((AiUsageEntry e, CancellationToken _) =>
                AiUsageRecord.Create(e.WorkspaceId, e.Feature, e.Provider ?? "Gemini", e.Status));

        var now = DateTime.UtcNow;
        var response = new CopilotResponse(true, "Câu thoại", null, "v1", "copilot", 120, 30, 0, now, now, null, null,
            Provider: AiProtocol.ProviderOpenAi, Model: "gpt-5-mini", IsFallbackUsed: aiServiceUsedFallback);

        await CopilotGate.RecordStepAsync(db.Object, usage.Object, new AiAgentSettings(), run, AiAgentType.Writer,
            provider, "next-line", response, new { }, new { }, "{}", Guid.NewGuid(), CancellationToken.None);
        return entries;
    }

    [Fact]
    public async Task FallbackTurn_RecordsUsageOnce_AgainstTheApiThatAnswered()
    {
        var backupApi = BackupApi;
        var entries = await RecordTurnAsync(new ResolvedAiRoute(AiCapability.Text, PrimaryApi, backupApi), aiServiceUsedFallback: true);

        var entry = entries.Should().ContainSingle("lượt chuyển dự phòng vẫn chỉ trừ hạn mức một lần").Subject;
        entry.CredentialId.Should().Be(backupApi.CredentialId);
        entry.Provider.Should().Be(AiProtocol.ProviderOpenAi);
        entry.Model.Should().Be("gpt-5-mini");
        entry.IsFallback.Should().BeTrue();
        entry.Capability.Should().Be(AiCapability.Text);
        entry.ReservedTokens.Should().Be(4_000, "phần token giữ chỗ được trả về đúng một lần");
        entry.PromptTokens.Should().Be(120);
        entry.CompletionTokens.Should().Be(30);
    }

    [Fact]
    public async Task PromotedFallback_PrimaryUnusable_UsageStillCountsAsFallback()
    {
        // API chính tắt/hỏng key: ResolveAsync đôn API dự phòng lên làm chính, AI service không thấy lượt nào "chuyển"
        var entries = await RecordTurnAsync(new ResolvedAiRoute(AiCapability.Text, BackupApi, null), aiServiceUsedFallback: false);

        var entry = entries.Should().ContainSingle().Subject;
        entry.CredentialId.Should().Be(BackupApi.CredentialId);
        entry.IsFallback.Should().BeTrue("số lượt dự phòng 24 giờ và ghi chú \"Đã dùng dự phòng\" phải đếm cả lượt này");
    }

    private static LlmResilience Resilience() => new(Options.Create(new ProviderOptions
    {
        MaxRetries = 3, RetryBaseDelaySeconds = 0, MinCallIntervalMs = 0, CallTimeoutSeconds = 5,
        BreakerMinimumThroughput = 100, RateLimitCooldownSeconds = 30, RateLimitCooldownMaxSeconds = 60
    }));

    [Fact]
    public async Task PrimaryWithFallback_DoesNotRetry_FallbackAnswersRightAway()
    {
        var primary = new ScriptedClient(() => Http(503));
        var backup = new ScriptedClient(() => null);
        var client = new FallbackChatClient(Primary, new LlmGateway(primary, Resilience(), retry: false),
            Backup, new LlmGateway(backup, Resilience()));

        await client.GetResponseAsync(Messages);

        primary.Calls.Should().Be(1, "có API dự phòng thì không chờ thử lại API chính đang lỗi");
        backup.Calls.Should().Be(1);
        client.UsedFallback.Should().BeTrue();
    }

    [Fact]
    public async Task PrimaryRateLimited_NextTurnSkipsPrimaryWhileCoolingDown()
    {
        var resilience = Resilience();
        var primary = new ScriptedClient(() => Http(429));
        var backup = new ScriptedClient(() => null);
        FallbackChatClient Turn() => new(Primary, new LlmGateway(primary, resilience, retry: false), Backup, new LlmGateway(backup, Resilience()));

        await Turn().GetResponseAsync(Messages);
        var second = Turn();
        await second.GetResponseAsync(Messages);

        primary.Calls.Should().Be(1, "API chính đang nghỉ sau 429: lượt sau đi thẳng sang dự phòng, không ngồi chờ");
        backup.Calls.Should().Be(2);
        second.UsedFallback.Should().BeTrue();
    }

    [Fact]
    public async Task PrimaryWithoutFallback_KeepsRetrying()
    {
        var calls = 0;
        var primary = new ScriptedClient(() => ++calls < 3 ? Http(503) : null);

        await new LlmGateway(primary, Resilience()).GetResponseAsync(Messages);

        primary.Calls.Should().Be(3);
    }

    [Theory]
    [InlineData("PROVIDER_UNAVAILABLE", true, ResultErrorCodes.AiProvidersUnavailable)]
    [InlineData("PROVIDER_AUTH_FAILED", true, ResultErrorCodes.AiProvidersUnavailable)]
    [InlineData("RUN_TIMEOUT", true, ResultErrorCodes.AiProvidersUnavailable)]
    [InlineData("PROVIDER_UNAVAILABLE", false, ResultErrorCodes.AiUnavailable)]
    [InlineData("INVALID_OUTPUT", true, ResultErrorCodes.AiInvalidOutput)]
    public void FailureCode_AfterBothApisFailed_IsProvidersUnavailable(string errorCode, bool usedFallback, string expected)
    {
        var now = DateTime.UtcNow;
        var response = new CopilotResponse(false, null, null, "v1", "copilot", null, null, 0, now, now, errorCode, "lỗi",
            IsFallbackUsed: usedFallback);

        CopilotGate.FailureCode(response).Should().Be(expected);
    }
}
