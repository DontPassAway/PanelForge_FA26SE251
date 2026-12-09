using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using PanelForge.AI.Agents;
using PanelForge.AI.Clients;
using PanelForge.AI.Contracts;
using PanelForge.AI.Demo;
using PanelForge.AI.Gateway;
using PanelForge.AI.Workflows;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Bible;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Integration.Http.Api;

public sealed class AiApiSuiteFixture : IAsyncLifetime
{
    public const string ServiceKey = "test-ai-service-key-panelforge";
    public const string GeminiModel = "gemini-3.8-flash";

    private readonly PanelForgeApiFactory _baseFactory = new();
    public WebApplicationFactory<Program> App { get; private set; } = null!;
    public StubAiClient StubAi { get; } = new();

    public User Producer { get; private set; } = null!;
    public User Writer { get; private set; } = null!;
    public User Editor { get; private set; } = null!;
    public User Artist { get; private set; } = null!;
    public User Letterer { get; private set; } = null!;
    public User Reader { get; private set; } = null!;
    public User Admin { get; private set; } = null!;

    public HttpClient ProducerClient { get; private set; } = null!;
    public HttpClient WriterClient { get; private set; } = null!;
    public HttpClient EditorClient { get; private set; } = null!;
    public HttpClient ArtistClient { get; private set; } = null!;
    public HttpClient LettererClient { get; private set; } = null!;
    public HttpClient ReaderClient { get; private set; } = null!;
    public HttpClient AdminClient { get; private set; } = null!;
    public HttpClient InternalClient { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _baseFactory.InitializeAsync();
        App = _baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AiService:ServiceKey", ServiceKey);
            builder.ConfigureTestServices(services =>
            {
                // Chạy trước SocketRemoteIpStartupFilter để TestServer có RemoteIpAddress = 127.0.0.1 cho InternalAiController
                services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter>(new LoopbackIpStartupFilter()));

                foreach (var d in services.Where(d => d.ServiceType == typeof(IAiClient)).ToList())
                    services.Remove(d);
                services.AddSingleton<IAiClient>(StubAi);
            });
        });

        Producer = await SeedUserAsync("AI Producer");
        Writer = await SeedUserAsync("AI Writer");
        Editor = await SeedUserAsync("AI Editor");
        Artist = await SeedUserAsync("AI Artist");
        Letterer = await SeedUserAsync("AI Letterer");
        Reader = await SeedUserAsync("AI Reader");
        Admin = await SeedUserAsync("AI Platform Admin", SystemRole.Admin);

        ProducerClient = await LoginWithCsrfAsync(Producer);
        WriterClient = await LoginWithCsrfAsync(Writer);
        EditorClient = await LoginWithCsrfAsync(Editor);
        ArtistClient = await LoginWithCsrfAsync(Artist);
        LettererClient = await LoginWithCsrfAsync(Letterer);
        ReaderClient = await LoginWithCsrfAsync(Reader);
        AdminClient = await LoginWithCsrfAsync(Admin);

        InternalClient = App.CreateClient();
        InternalClient.DefaultRequestHeaders.Add(AiProtocol.ServiceKeyHeader, ServiceKey);
    }

    public async Task DisposeAsync()
    {
        foreach (var c in new[]
                 {
                     ProducerClient, WriterClient, EditorClient, ArtistClient, LettererClient,
                     ReaderClient, AdminClient, InternalClient
                 })
        {
            c?.Dispose();
        }

        await App.DisposeAsync();
        await ((IAsyncLifetime)_baseFactory).DisposeAsync();
    }

    private async Task<User> SeedUserAsync(string name, SystemRole role = SystemRole.User)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        var user = User.Create($"ai-{Guid.NewGuid():N}@panelforge.test", name, hasher.HashPassword(PanelForgeApiFactory.Password), role: role);
        user.ConfirmEmail();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<HttpClient> LoginWithCsrfAsync(User user)
    {
        var client = App.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = PanelForgeApiFactory.Password });
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        return client;
    }

    public async Task WithDbAsync(Func<PanelForgeDbContext, Task> action)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        await action(db);
    }

    public async Task<T> WithDbAsync<T>(Func<PanelForgeDbContext, Task<T>> action)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        return await action(db);
    }

    public sealed record AiSceneSeed(Guid WorkspaceId, Guid SeriesId, Guid ChapterId, Guid SceneId, Guid CredentialId);

    /// <summary>
    /// Dựng Studio + Series + Chapter 3 + Scene 1 + SeriesBible khớp MockChatClient + WorkspaceAiConfig + AiProviderCredential thật.
    /// </summary>
    public async Task<AiSceneSeed> SeedAiSceneAsync(long monthlyTokenQuota = 1_000_000, long usedTokens = 0)
    {
        using var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PanelForgeDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IAiKeyProtector>();

        var studio = StudioWorkspace.Create($"AI Studio {Guid.NewGuid():N}", Producer.Id);
        var series = Series.Create(studio.Id, $"AI Manga {Guid.NewGuid():N}", ReadingDirection.RightToLeft);
        var chapter = Chapter.Create(series.Id, 3, "Đêm ở tiệm đồng hồ");
        var scene = Scene.Create(chapter.Id, 1, "Cảnh 1 — Tiệm đồng hồ lúc nửa đêm");

        var cred = AiProviderCredential.Create(
            $"Gemini Test {Guid.NewGuid():N}", AiProviderCredential.Gemini, null,
            protector.Protect("test-gemini-api-key"), GeminiModel, null);
        var aiConfig = WorkspaceAiConfig.Create(studio.Id, monthlyTokenQuota: monthlyTokenQuota);
        if (usedTokens > 0)
            aiConfig.RecordUsage(usedTokens);

        var bible = SeriesBible.Create(series.Id, studio.Id, "Series Bible – Thành phố mưa");
        void AddEntry(BibleEntryCategory cat, string code, string name, string desc)
        {
            var entry = bible.AddEntry(cat, code, name, desc);
            var snapshot = JsonSerializer.Serialize(new { Code = code, Name = name, Description = desc });
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot))).ToLowerInvariant();
            var rev = entry.AddRevision("Khởi tạo (dữ liệu mẫu demo AI)", snapshot, hash, authorId: Writer.Id, isInitialVersion: true);
            if (entry.IsVisualDesign)
                rev.Lock(Producer.Id);
            db.BibleEntries.Add(entry);
            db.BibleEntryRevisions.Add(rev);
        }

        AddEntry(BibleEntryCategory.Character, "AN", "An",
            "An (17 tuổi) là thợ học việc ở tiệm đồng hồ trên phố Mưa, có thói quen đếm tiếng mưa trên mái. " +
            "An chỉ nhận được chìa khóa bạc từ Chương 5; trước Chương 5, An chưa từng sở hữu hay nhìn thấy chiếc chìa khóa này.");
        AddEntry(BibleEntryCategory.Character, "BA_LAN", "Bà Lan",
            "Bà Lan (60 tuổi) là chủ quán trà Giọt Mưa đối diện tiệm đồng hồ. Bà là người giữ chiếc chìa khóa bạc cho tới khi trao nó cho An ở Chương 5.");
        AddEntry(BibleEntryCategory.Prop, "KHOA_BAC", "Chìa khóa bạc",
            "Chiếc chìa khóa bạc khắc hình giọt mưa. Từ đầu truyện đến hết Chương 4 nó nằm trong tay bà Lan; chỉ chuyển sang An ở Chương 5.");
        AddEntry(BibleEntryCategory.Location, "QUAN_TRA", "Quán trà Giọt Mưa",
            "Quán trà nhỏ có mái hiên thấp, lúc nào cũng nghe tiếng mưa rơi trên mái.");
        AddEntry(BibleEntryCategory.PlotFact, "MOC_CK5", "Mốc timeline chìa khóa bạc",
            "Chìa khóa bạc chỉ chuyển sang An ở Chương 5. Các chương 1–4 không được mô tả An cầm, dùng hoặc sở hữu chìa khóa bạc.");

        db.StudioWorkspaces.Add(studio);
        db.Series.Add(series);
        db.Chapters.Add(chapter);
        db.Scenes.Add(scene);
        db.AiProviderCredentials.Add(cred);
        db.WorkspaceAiConfigs.Add(aiConfig);
        // Spec Q50: tuyến AI dùng chung cả nền tảng, mỗi loại việc một dòng; seed sau ghi đè tuyến Text về credential của mình
        var textRoute = await db.AiRoutes.SingleOrDefaultAsync(r => r.Capability == AiCapability.Text);
        if (textRoute is null)
            db.AiRoutes.Add(AiRoute.Create(AiCapability.Text, cred.Id, null, null, DateTime.UtcNow));
        else
            textRoute.Change(cred.Id, null, null, DateTime.UtcNow);
        db.SeriesBibles.Add(bible);

        db.WorkspaceMembers.AddRange(
            WorkspaceMember.Create(studio.Id, Producer.Id, WorkspaceRole.Producer),
            WorkspaceMember.Create(studio.Id, Writer.Id, WorkspaceRole.Writer),
            WorkspaceMember.Create(studio.Id, Editor.Id, WorkspaceRole.Editor),
            WorkspaceMember.Create(studio.Id, Artist.Id, WorkspaceRole.Artist),
            WorkspaceMember.Create(studio.Id, Letterer.Id, WorkspaceRole.Letterer));
        db.SeriesMembers.AddRange(
            SeriesMember.Create(series.Id, Producer.Id, WorkspaceRole.Producer),
            SeriesMember.Create(series.Id, Writer.Id, WorkspaceRole.Writer),
            SeriesMember.Create(series.Id, Editor.Id, WorkspaceRole.Editor),
            SeriesMember.Create(series.Id, Artist.Id, WorkspaceRole.Artist),
            SeriesMember.Create(series.Id, Letterer.Id, WorkspaceRole.Letterer));

        await db.SaveChangesAsync();
        return new AiSceneSeed(studio.Id, series.Id, chapter.Id, scene.Id, cred.Id);
    }

    public async Task ExecuteWorkflowOverHttpAsync(AiRunJob job, IChatClient? chat = null)
    {
        var options = Options.Create(new ProviderOptions());
        var probeFactory = Mock.Of<IHttpClientFactory>(
            f => f.CreateClient(It.IsAny<string>()) == new HttpClient(new ModelProbeOk()));
        var chatFactory = new ChatClientFactory(options, probeFactory);
        var workflow = new MultiAgentWorkflow(new BackendClient(InternalClient), chatFactory, options, NullLogger<MultiAgentWorkflow>.Instance);
        await workflow.RunAsync(job, chat ?? new MockChatClient(), CancellationToken.None);
    }

    public sealed class StubAiClient : IAiClient
    {
        public int StartRunCalls { get; private set; }
        public AiRunJob? LastJob { get; private set; }

        public void Reset()
        {
            StartRunCalls = 0;
            LastJob = null;
        }

        public Task<AiRunAck> StartRunAsync(AiRunJob job, CancellationToken cancellationToken = default)
        {
            StartRunCalls++;
            LastJob = job;
            return Task.FromResult(new AiRunAck(true));
        }

        public Task<CopilotResponse> RunCopilotAsync(CopilotRequest request, CancellationToken cancellationToken = default)
        {
            var agent = new CopilotAgent(new AgentRunner(new MockChatClient(), Options.Create(new ProviderOptions())));
            return agent.RunAsync(request, cancellationToken);
        }

        public Task<ImageGenResponse> GenerateImageAsync(ImageGenRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new ImageGenResponse(false, null, null, false, null, null, DateTime.UtcNow, DateTime.UtcNow, "NOT_USED", "Not used in text tests"));

        public Task<VisionCompareResponse> CompareImagesAsync(VisionCompareRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new VisionCompareResponse(false, null, [], null, "", null, null, DateTime.UtcNow, DateTime.UtcNow, "NOT_USED", "Not used in text tests", false));
    }

    private sealed class LoopbackIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (ctx, nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                await nextMiddleware();
            });
            next(app);
        };
    }

    private sealed class ModelProbeOk : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
    }
}

public sealed class AiWorkflowApiTests(AiApiSuiteFixture fx) : IClassFixture<AiApiSuiteFixture>
{
    private const string DefaultBrief = "Viết cảnh An dọn tiệm đồng hồ lúc nửa đêm thì bà Lan xuất hiện ngoài hiên.";
    private const string LongDialogue = "Bà Lan ơi, con đã dọn xong cả tiệm đồng hồ rồi mà vẫn chưa thấy chiếc chìa khóa đồng đâu cả.";

    private async Task<(AiApiSuiteFixture.AiSceneSeed Seed, Guid RunId, AiSuggestionDto ScriptSuggestion)> StartAndCompleteScriptRunAsync(
        AiWorkflowType workflowType = AiWorkflowType.Script,
        string brief = DefaultBrief)
    {
        fx.StubAi.Reset();
        var seed = await fx.SeedAiSceneAsync();

        var startRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed.ChapterId, seed.SceneId, brief, ReadingDirection.RightToLeft, 0, null, workflowType));
        startRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var started = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(startRes))!;
        fx.StubAi.LastJob.Should().NotBeNull();

        await fx.ExecuteWorkflowOverHttpAsync(fx.StubAi.LastJob!);

        var runRes = await fx.WriterClient.GetAsync($"/api/series/{seed.SeriesId}/ai/runs/{started.RunId}");
        runRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var run = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(runRes))!;
        var script = run.Suggestions.Single(s => s.Kind == AiSuggestionKind.Script);
        return (seed, started.RunId, script);
    }

    private static AgentStepReport MakeStep(
        int stepIndex, string agent, int round, int? parentStepIndex, bool succeeded,
        string? outputJson, string? errorCode = null, string? errorMessage = null, int repairAttempts = 0) => new(
        StepIndex: stepIndex,
        Agent: agent,
        Round: round,
        ParentStepIndex: parentStepIndex,
        Succeeded: succeeded,
        Provider: AiProtocol.ProviderGemini,
        Model: AiApiSuiteFixture.GeminiModel,
        PromptVersion: $"{agent.ToLowerInvariant()}@4",
        PromptRef: $"prompt/{agent.ToLowerInvariant()}#sha256:0123456789abcdef",
        ParametersJson: "{}",
        InputJson: "{}",
        OutputJson: outputJson,
        StartedAtUtc: DateTime.UtcNow.AddSeconds(-2),
        CompletedAtUtc: DateTime.UtcNow,
        PromptTokens: null,
        CompletionTokens: null,
        RepairAttempts: repairAttempts,
        ErrorCode: errorCode,
        ErrorMessage: errorMessage);

    private sealed class InvalidWriterChatClient : IChatClient
    {
        private readonly MockChatClient _fallback = new();

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var user = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            if (user.Contains("[[agent:writer]]", StringComparison.Ordinal))
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "đây không phải JSON hợp lệ")) { ModelId = "invalid-mock" });
            return _fallback.GetResponseAsync(messages, options, cancellationToken);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task TC_F16_06_AcceptSuggestionOnApprovedChapter_Returns409_AndCreatesNoRevisionOrLines()
    {
        var (seed, _, script) = await StartAndCompleteScriptRunAsync();

        // Đặt chapter sang ChapterApproved
        await fx.WithDbAsync(async db =>
        {
            var chapter = await db.Chapters.SingleAsync(c => c.Id == seed.ChapterId);
            chapter.SubmitScript(fx.Writer.Id);
            chapter.StartProduction(fx.Producer.Id, "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");
            chapter.Approve();
            await db.SaveChangesAsync();
        });

        var res = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/accept",
            new ReviewSuggestionRequest(null, 0));

        res.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await res.Content.ReadAsStringAsync()).Should().Contain("ChapterApproved");

        var (revCount, lineCount, status) = await fx.WithDbAsync(async db => (
            await db.ContentRevisions.CountAsync(r => r.SceneId == seed.SceneId),
            await db.ScriptLines.CountAsync(l => l.SceneId == seed.SceneId),
            await db.AiSuggestions.AsNoTracking().Where(s => s.Id == script.Id).Select(s => s.Status).SingleAsync()));
        revCount.Should().Be(0);
        lineCount.Should().Be(0);
        status.Should().Be(AiSuggestionStatus.Pending);
    }

    [Fact]
    public async Task TC_F16_07_ReviewSuggestionByReaderOrArtist_Returns403_AndCreatesNoDecision()
    {
        var (seed, _, script) = await StartAndCompleteScriptRunAsync();

        foreach (var client in new[] { fx.ReaderClient, fx.ArtistClient })
        {
            (await ApiTestSuiteFixture.PostJsonAsync(
                    client, $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/accept", new ReviewSuggestionRequest("ok", 0)))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ApiTestSuiteFixture.PostJsonAsync(
                    client, $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/reject", new ReviewSuggestionRequest("no", 0)))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await ApiTestSuiteFixture.PostJsonAsync(
                    client, $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/request-changes", new ReviewSuggestionRequest("fix", 0)))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        var (status, decisionCount) = await fx.WithDbAsync(async db => (
            await db.AiSuggestions.AsNoTracking().Where(s => s.Id == script.Id).Select(s => s.Status).SingleAsync(),
            await db.AiSuggestionDecisions.CountAsync(d => d.SuggestionId == script.Id)));
        status.Should().Be(AiSuggestionStatus.Pending);
        decisionCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F17_06_AfterContinuityWithBlockingAtMaxRounds_OnlyStopForHumanAllowed_NeverStoryboard()
    {
        // Trường hợp 1: maxRevisionRounds = 2 với [mock:stubborn] -> dừng bằng StopForHuman, AllowedActions = ["StopForHuman"], không có Storyboard
        fx.StubAi.Reset();
        var seed1 = await fx.SeedAiSceneAsync();
        var start1 = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed1.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed1.ChapterId, seed1.SceneId, DefaultBrief + " [mock:stubborn]", ReadingDirection.RightToLeft, 0, null, AiWorkflowType.FullScene));
        start1.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var run1Id = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(start1))!.RunId;

        await fx.ExecuteWorkflowOverHttpAsync(fx.StubAi.LastJob!);

        var run1Dto = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed1.SeriesId}/ai/runs/{run1Id}")))!;
        run1Dto.Status.Should().Be(AiRunStatus.WaitingForHuman);
        run1Dto.Steps.Should().NotContain(s => s.Agent == AiAgentType.Storyboard);
        var lastSup1 = run1Dto.Steps.Where(s => s.Agent == AiAgentType.Supervisor).OrderBy(s => s.StepIndex).Last();
        var dec1 = AiJson.Deserialize<SupervisorDecision>(lastSup1.Output!.Value.GetRawText())!;
        dec1.AllowedActions.Should().Equal(WorkflowRules.ActionStopForHuman);
        dec1.Action.Should().Be(WorkflowRules.ActionStopForHuman);

        // Trường hợp 2: maxRevisionRounds = 0 -> sau Continuity Blocking round 0, chỉ cho phép StopForHuman, không bao giờ có Storyboard
        fx.StubAi.Reset();
        var seed2 = await fx.SeedAiSceneAsync();
        var start2 = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed2.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed2.ChapterId, seed2.SceneId, DefaultBrief, ReadingDirection.RightToLeft, 0, null, AiWorkflowType.FullScene));
        start2.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var run2Id = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(start2))!.RunId;
        await fx.WithDbAsync(db =>
            db.AiWorkflowRuns.Where(r => r.Id == run2Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.MaxRevisionRounds, 0)));

        await fx.ExecuteWorkflowOverHttpAsync(fx.StubAi.LastJob! with { MaxRevisionRounds = 0 });

        var run2Dto = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed2.SeriesId}/ai/runs/{run2Id}")))!;
        run2Dto.Status.Should().Be(AiRunStatus.WaitingForHuman);
        run2Dto.RevisionRounds.Should().Be(0);
        run2Dto.Steps.Should().NotContain(s => s.Agent == AiAgentType.Storyboard);
        var lastSup2 = run2Dto.Steps.Where(s => s.Agent == AiAgentType.Supervisor).OrderBy(s => s.StepIndex).Last();
        var dec2 = AiJson.Deserialize<SupervisorDecision>(lastSup2.Output!.Value.GetRawText())!;
        dec2.AllowedActions.Should().Equal(WorkflowRules.ActionStopForHuman);
        dec2.Action.Should().Be(WorkflowRules.ActionStopForHuman);

        // Xác nhận hàng rào server từ chối 400 nếu Supervisor chọn Storyboard hoặc Writer ở step 5 (maxRevisionRounds = 0)
        var start3 = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed2.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed2.ChapterId, seed2.SceneId, DefaultBrief, ReadingDirection.RightToLeft, 0, null, AiWorkflowType.FullScene));
        start3.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var run3Id = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(start3))!.RunId;
        await fx.WithDbAsync(db =>
            db.AiWorkflowRuns.Where(r => r.Id == run3Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.MaxRevisionRounds, 0)));

        var run2First4 = run2Dto.Steps.OrderBy(s => s.StepIndex).Take(4).ToList();
        var stepIdToIndex = run2First4.ToDictionary(s => s.Id, s => s.StepIndex);
        foreach (var s in run2First4)
        {
            var replayedOutput = s.Output!.Value.GetRawText().Replace(run2Id.ToString(), run3Id.ToString(), StringComparison.OrdinalIgnoreCase);
            var parentIdx = s.ParentStepId.HasValue ? stepIdToIndex[s.ParentStepId.Value] : (int?)null;
            var rep = MakeStep(s.StepIndex, s.Agent.ToString(), s.Round, parentIdx, true, replayedOutput);
            (await fx.InternalClient.PostAsJsonAsync($"/internal/ai/runs/{run3Id}/steps", rep, AiJson.Options))
                .StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var badStoryboard = MakeStep(5, "Supervisor", 0, 4, true, AiJson.Serialize(new SupervisorDecision(1, run3Id, 0, "Storyboard", "Bỏ qua lỗi", null, ["Storyboard"], false)));
        (await fx.InternalClient.PostAsJsonAsync($"/internal/ai/runs/{run3Id}/steps", badStoryboard, AiJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var badWriter = MakeStep(5, "Supervisor", 0, 4, true, AiJson.Serialize(new SupervisorDecision(1, run3Id, 0, "Writer", "Sửa thêm", null, ["Writer"], false)));
        (await fx.InternalClient.PostAsJsonAsync($"/internal/ai/runs/{run3Id}/steps", badWriter, AiJson.Options))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var okStop = MakeStep(5, "Supervisor", 0, 4, true, AiJson.Serialize(new SupervisorDecision(1, run3Id, 0, WorkflowRules.ActionStopForHuman, "Hết vòng sửa", null, [WorkflowRules.ActionStopForHuman], false)));
        var okRes = await fx.InternalClient.PostAsJsonAsync($"/internal/ai/runs/{run3Id}/steps", okStop, AiJson.Options);
        okRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var ack = (await okRes.Content.ReadFromJsonAsync<AgentStepAck>(AiJson.Options))!;
        ack.RunStatus.Should().Be(nameof(AiRunStatus.WaitingForHuman));
        ack.ShouldContinue.Should().BeFalse();
    }

    [Fact]
    public async Task TC_F17_07_StartAiWorkflowByArtistOrEditor_Returns403_ProducerSucceeds202()
    {
        fx.StubAi.Reset();
        var seed = await fx.SeedAiSceneAsync();
        var req = new RunWorkflowRequest(seed.ChapterId, seed.SceneId, DefaultBrief, ReadingDirection.RightToLeft, 0, null, AiWorkflowType.FullScene);

        (await ApiTestSuiteFixture.PostJsonAsync(fx.ArtistClient, $"/api/series/{seed.SeriesId}/ai/workflows/run", req))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ApiTestSuiteFixture.PostJsonAsync(fx.EditorClient, $"/api/series/{seed.SeriesId}/ai/workflows/run", req))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var runsAfterForbidden = await fx.WithDbAsync(db => db.AiWorkflowRuns.CountAsync(r => r.SeriesId == seed.SeriesId));
        runsAfterForbidden.Should().Be(0);

        var producerRes = await ApiTestSuiteFixture.PostJsonAsync(fx.ProducerClient, $"/api/series/{seed.SeriesId}/ai/workflows/run", req);
        producerRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var started = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(producerRes))!;
        started.Status.Should().Be(AiRunStatus.Queued);
    }

    [Fact]
    public async Task TC_F18_06_StartWorkflowOverQuota_Returns429AiQuotaExceeded_NeverCallsModelOrFallsBack()
    {
        fx.StubAi.Reset();
        var seed = await fx.SeedAiSceneAsync(monthlyTokenQuota: 1000, usedTokens: 1000);

        var res = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed.ChapterId, seed.SceneId, DefaultBrief, ReadingDirection.RightToLeft, 0, null, AiWorkflowType.Script));

        res.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await res.Content.ReadAsStringAsync()).Should().Contain("AI_QUOTA_EXCEEDED");

        fx.StubAi.StartRunCalls.Should().Be(0, "hết quota thì không được gọi model hay fallback sang Mock");
        var runCount = await fx.WithDbAsync(db => db.AiWorkflowRuns.CountAsync(r => r.WorkspaceId == seed.WorkspaceId));
        runCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_F18_07_ProducerCannotChangeAiQuotaOrProvider_Returns403_OnlyAdminAllowed()
    {
        var seed = await fx.SeedAiSceneAsync(monthlyTokenQuota: 1_000_000);

        // Producer thử sửa quota AI Studio -> 403
        var producerQuotaRes = await ApiTestSuiteFixture.PutJsonAsync(
            fx.ProducerClient,
            $"/api/admin/workspaces/{seed.WorkspaceId}/resources",
            new { monthlyTokenQuota = 5_000_000L, reason = "Producer thử tự tăng quota" });
        producerQuotaRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Producer thử đổi tuyến AI (API chính dùng chung nền tảng, spec Q50) -> 403, tuyến giữ nguyên
        var producerProviderRes = await ApiTestSuiteFixture.PutJsonAsync(
            fx.ProducerClient,
            "/api/admin/ai-routes/Text",
            new { primaryCredentialId = Guid.NewGuid(), fallbackCredentialId = (Guid?)null, version = (uint?)null });
        producerProviderRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var textPrimary = await fx.WithDbAsync(db =>
            db.AiRoutes.AsNoTracking().Where(r => r.Capability == AiCapability.Text).Select(r => r.PrimaryCredentialId).SingleAsync());
        textPrimary.Should().Be(seed.CredentialId);

        // Producer thử tắt loại việc AI cho mọi Studio -> 403, tuyến vẫn bật
        var producerToggleRes = await ApiTestSuiteFixture.PutJsonAsync(
            fx.ProducerClient,
            "/api/admin/ai-routes/Text/enabled",
            new { isEnabled = false, version = (uint?)null });
        producerToggleRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await fx.WithDbAsync(db => db.AiRoutes.AsNoTracking().Where(r => r.Capability == AiCapability.Text).Select(r => r.IsEnabled).SingleAsync()))
            .Should().BeTrue();

        // Quota trong DB không thay đổi
        var quotaBeforeAdmin = await fx.WithDbAsync(db =>
            db.WorkspaceAiConfigs.AsNoTracking().Where(c => c.WorkspaceId == seed.WorkspaceId).Select(c => c.MonthlyTokenQuota).SingleAsync());
        quotaBeforeAdmin.Should().Be(1_000_000);

        // Admin được phép cập nhật quota AI -> 200
        var adminQuotaRes = await ApiTestSuiteFixture.PutJsonAsync(
            fx.AdminClient,
            $"/api/admin/workspaces/{seed.WorkspaceId}/resources",
            new { monthlyTokenQuota = 2_500_000L, reason = "Admin cấp thêm hạn mức AI" });
        adminQuotaRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var quotaAfterAdmin = await fx.WithDbAsync(db =>
            db.WorkspaceAiConfigs.AsNoTracking().Where(c => c.WorkspaceId == seed.WorkspaceId).Select(c => c.MonthlyTokenQuota).SingleAsync());
        quotaAfterAdmin.Should().Be(2_500_000);
    }

    [Fact]
    public async Task TC_F19_06_CompareRevisionsOfDifferentKinds_Returns400Validation_NoDiffReturned()
    {
        var seed = await fx.SeedAiSceneAsync();

        var (scriptRevId, layoutRevId) = await fx.WithDbAsync(async db =>
        {
            var sRev = ContentRevision.Create(seed.ChapterId, seed.SceneId, ContentRevisionKind.Script, 1, "s1", "[]", "hash-script-1", null, null);
            var lRev = ContentRevision.Create(seed.ChapterId, seed.SceneId, ContentRevisionKind.Layout, 1, "l1", "{}", "hash-layout-1", null, null);
            db.ContentRevisions.AddRange(sRev, lRev);
            await db.SaveChangesAsync();
            return (sRev.Id, lRev.Id);
        });

        var res = await fx.ProducerClient.GetAsync(
            $"/api/series/{seed.SeriesId}/ai/scenes/{seed.SceneId}/revisions/compare?left={scriptRevId}&right={layoutRevId}");

        res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await res.Content.ReadAsStringAsync();
        body.Should().Contain("VALIDATION_FAILED");
        body.Should().NotContain("differences");
    }

    [Fact]
    public async Task TC_F19_07_ProvenanceReport_AllowedForEditorAndWriter200_ForbiddenForArtist403()
    {
        var seed = await fx.SeedAiSceneAsync();
        var url = $"/api/series/{seed.SeriesId}/ai/chapters/{seed.ChapterId}/provenance";

        foreach (var client in new[] { fx.EditorClient, fx.WriterClient })
        {
            var res = await client.GetAsync(url);
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            (await res.Content.ReadAsStringAsync()).Should().Contain(seed.ChapterId.ToString());
        }

        (await fx.ArtistClient.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task TC_TR28_RunMovesQueuedToRunning_OnFirstStepActivity()
    {
        fx.StubAi.Reset();
        var seed = await fx.SeedAiSceneAsync();

        var startRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed.ChapterId, seed.SceneId, DefaultBrief, ReadingDirection.RightToLeft, 0, null, AiWorkflowType.Script));
        startRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var runId = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(startRes))!.RunId;

        var before = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed.SeriesId}/ai/runs/{runId}")))!;
        before.Status.Should().Be(AiRunStatus.Queued);

        var step1 = MakeStep(1, "Supervisor", 0, null, true,
            AiJson.Serialize(new SupervisorDecision(1, runId, 0, "Writer", "Bắt đầu viết", null, ["Writer"], false)));
        var stepRes = await fx.InternalClient.PostAsJsonAsync($"/internal/ai/runs/{runId}/steps", step1, AiJson.Options);
        stepRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var ack = (await stepRes.Content.ReadFromJsonAsync<AgentStepAck>(AiJson.Options))!;
        ack.RunStatus.Should().Be(nameof(AiRunStatus.Running));

        var after = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed.SeriesId}/ai/runs/{runId}")))!;
        after.Status.Should().Be(AiRunStatus.Running);
        after.Steps.Should().ContainSingle();
    }

    [Fact]
    public async Task TC_TR29_RunMovesRunningToCompleted_WithPendingScriptSuggestion()
    {
        var (seed, runId, script) = await StartAndCompleteScriptRunAsync(AiWorkflowType.Script);

        var run = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed.SeriesId}/ai/runs/{runId}")))!;
        run.Status.Should().Be(AiRunStatus.Completed);
        run.RevisionRounds.Should().Be(1);
        run.Steps.Should().NotContain(s => s.Agent == AiAgentType.Storyboard || s.Agent == AiAgentType.Editor);
        script.Kind.Should().Be(AiSuggestionKind.Script);
        script.Status.Should().Be(AiSuggestionStatus.Pending);
        script.HasBlockingFindings.Should().BeFalse();
    }

    [Fact]
    public async Task TC_TR30_RunMovesRunningToFailed_WhenWriterOutputStaysInvalid_NoLaterAgentRuns()
    {
        fx.StubAi.Reset();
        var seed = await fx.SeedAiSceneAsync();

        var startRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed.ChapterId, seed.SceneId, DefaultBrief, ReadingDirection.RightToLeft, 0, null, AiWorkflowType.FullScene));
        startRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var runId = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(startRes))!.RunId;

        await fx.ExecuteWorkflowOverHttpAsync(fx.StubAi.LastJob!, new InvalidWriterChatClient());

        var run = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed.SeriesId}/ai/runs/{runId}")))!;
        run.Status.Should().Be(AiRunStatus.Failed);
        run.Steps.Should().HaveCount(2);
        var writerStep = run.Steps.Single(s => s.Agent == AiAgentType.Writer);
        writerStep.Status.Should().Be(AiStepStatus.Failed);
        writerStep.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        writerStep.RepairAttempts.Should().Be(1);
        run.Steps.Should().NotContain(s => s.Agent == AiAgentType.Continuity || s.Agent == AiAgentType.Storyboard || s.Agent == AiAgentType.Editor);
        run.Suggestions.Should().BeEmpty();
    }

    [Fact]
    public async Task TC_TR31_CopilotShortenSuggestion_PendingToAccepted_CreatesScriptRevisionUnder40Chars()
    {
        var seed = await fx.SeedAiSceneAsync();
        var lineId = await fx.WithDbAsync(async db =>
        {
            var line = ScriptLine.Create(seed.SceneId, 1, LongDialogue);
            db.ScriptLines.Add(line);
            await db.SaveChangesAsync();
            return line.Id;
        });

        // Letterer gọi Copilot rút gọn thoại (maxChars = 40) -> Pending suggestion
        var copilotRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.LettererClient,
            $"/api/series/{seed.SeriesId}/ai/copilot",
            new RunCopilotRequest(CopilotTasks.LettererShorten, LineId: lineId, MaxChars: 40));
        copilotRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var suggestion = (await ApiTestSuiteFixture.ReadJsonAsync<AiSuggestionDto>(copilotRes))!;
        suggestion.Kind.Should().Be(AiSuggestionKind.LineRewrite);
        suggestion.Status.Should().Be(AiSuggestionStatus.Pending);

        // Trước khi Accept: dòng thoại gốc chưa đổi, chưa có ContentRevision
        var (textBefore, revBefore) = await fx.WithDbAsync(async db => (
            await db.ScriptLines.AsNoTracking().Where(l => l.Id == lineId).Select(l => l.DialogueText).SingleAsync(),
            await db.ContentRevisions.CountAsync(r => r.SceneId == seed.SceneId)));
        textBefore.Should().Be(LongDialogue);
        revBefore.Should().Be(0);

        // Writer chấp nhận đề xuất -> Accepted + tạo script revision mới + thoại <= 40 ký tự
        var acceptRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/suggestions/{suggestion.Id}/accept",
            new ReviewSuggestionRequest(null, 0));
        acceptRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var accepted = (await ApiTestSuiteFixture.ReadJsonAsync<ReviewSuggestionResponse>(acceptRes))!;
        accepted.Status.Should().Be(AiSuggestionStatus.Accepted);
        accepted.ResultRevisionId.Should().NotBeNull();

        var (textAfter, revCountAfter, dbSuggestionStatus) = await fx.WithDbAsync(async db => (
            await db.ScriptLines.AsNoTracking().Where(l => l.Id == lineId).Select(l => l.DialogueText).SingleAsync(),
            await db.ContentRevisions.CountAsync(r => r.SceneId == seed.SceneId && r.Kind == ContentRevisionKind.Script),
            await db.AiSuggestions.AsNoTracking().Where(s => s.Id == suggestion.Id).Select(s => s.Status).SingleAsync()));
        textAfter!.Length.Should().BeLessThanOrEqualTo(40);
        revCountAfter.Should().Be(2, "baseline + revision mới (append-only)");
        dbSuggestionStatus.Should().Be(AiSuggestionStatus.Accepted);
    }

    [Fact]
    public async Task TC_TR32_RejectSuggestion_PendingToRejected_AppliesNothing_AndBlocksLaterAccept409()
    {
        var (seed, _, script) = await StartAndCompleteScriptRunAsync();

        var rejectRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.ProducerClient,
            $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/reject",
            new ReviewSuggestionRequest("Không hợp giọng truyện", 0));
        rejectRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var rejected = (await ApiTestSuiteFixture.ReadJsonAsync<ReviewSuggestionResponse>(rejectRes))!;
        rejected.Status.Should().Be(AiSuggestionStatus.Rejected);
        rejected.ResultRevisionId.Should().BeNull();
        rejected.ChapterVersion.Should().Be(0);

        var (revCount, lineCount, chapterVer, status) = await fx.WithDbAsync(async db => (
            await db.ContentRevisions.CountAsync(r => r.SceneId == seed.SceneId),
            await db.ScriptLines.CountAsync(l => l.SceneId == seed.SceneId),
            await db.Chapters.AsNoTracking().Where(c => c.Id == seed.ChapterId).Select(c => c.VersionVector).SingleAsync(),
            await db.AiSuggestions.AsNoTracking().Where(s => s.Id == script.Id).Select(s => s.Status).SingleAsync()));
        revCount.Should().Be(0);
        lineCount.Should().Be(0);
        chapterVer.Should().Be(0);
        status.Should().Be(AiSuggestionStatus.Rejected);

        // Thử Accept sau khi đã Rejected -> 409 Conflict
        var laterAccept = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/accept",
            new ReviewSuggestionRequest(null, 0));
        laterAccept.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task TC_TR33_CompletedRunLeavesSuggestionsPending_AppliesNothingWithoutHumanDecision()
    {
        var (seed, runId, _) = await StartAndCompleteScriptRunAsync(AiWorkflowType.FullScene);

        var run = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed.SeriesId}/ai/runs/{runId}")))!;
        run.Status.Should().Be(AiRunStatus.Completed);
        run.Suggestions.Should().ContainSingle(s => s.Kind == AiSuggestionKind.Script && s.Status == AiSuggestionStatus.Pending);
        run.Suggestions.Should().ContainSingle(s => s.Kind == AiSuggestionKind.Layout && s.Status == AiSuggestionStatus.Pending);

        var (lineCount, revCount, chapterStatus) = await fx.WithDbAsync(async db => (
            await db.ScriptLines.CountAsync(l => l.SceneId == seed.SceneId),
            await db.ContentRevisions.CountAsync(r => r.SceneId == seed.SceneId),
            await db.Chapters.AsNoTracking().Where(c => c.Id == seed.ChapterId).Select(c => c.Status).SingleAsync()));
        lineCount.Should().Be(0);
        revCount.Should().Be(0);
        chapterStatus.Should().Be(ChapterStatus.PreProduction);
    }

    [Fact]
    public async Task TC_TR34_DecidedSuggestionCannotBeDecidedAgain_Returns409_AndCreatesNoSecondDecision()
    {
        var (seed, _, script) = await StartAndCompleteScriptRunAsync();

        // Quyết định lần 1: Reject -> 200
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ProducerClient,
                $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/reject",
                new ReviewSuggestionRequest("Từ chối lần 1", 0)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Quyết định lần 2 (Accept / Reject / RequestChanges) đều trả 409 Conflict
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.WriterClient,
                $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/accept",
                new ReviewSuggestionRequest(null, 0)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.ProducerClient,
                $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/reject",
                new ReviewSuggestionRequest("Từ chối lần 2", 0)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ApiTestSuiteFixture.PostJsonAsync(
                fx.EditorClient,
                $"/api/series/{seed.SeriesId}/ai/suggestions/{script.Id}/request-changes",
                new ReviewSuggestionRequest("Yêu cầu sửa sau khi đã đóng", 0)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        var (status, decisionCount, revCount) = await fx.WithDbAsync(async db => (
            await db.AiSuggestions.AsNoTracking().Where(s => s.Id == script.Id).Select(s => s.Status).SingleAsync(),
            await db.AiSuggestionDecisions.CountAsync(d => d.SuggestionId == script.Id),
            await db.ContentRevisions.CountAsync(r => r.SceneId == seed.SceneId)));
        status.Should().Be(AiSuggestionStatus.Rejected);
        decisionCount.Should().Be(1);
        revCount.Should().Be(0);
    }

    [Fact]
    public async Task TC_TR35_FailedRunAcceptsNoNewStep_Returns409_AndStoresNoSuggestions()
    {
        fx.StubAi.Reset();
        var seed = await fx.SeedAiSceneAsync();

        var startRes = await ApiTestSuiteFixture.PostJsonAsync(
            fx.WriterClient,
            $"/api/series/{seed.SeriesId}/ai/workflows/run",
            new RunWorkflowRequest(seed.ChapterId, seed.SceneId, DefaultBrief, ReadingDirection.RightToLeft, 0, null, AiWorkflowType.Script));
        startRes.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var runId = (await ApiTestSuiteFixture.ReadJsonAsync<RunWorkflowResponse>(startRes))!.RunId;

        // Báo bước 1 thất bại -> lưu step Failed, đánh dấu run Failed, không tạo suggestion
        var failedStep = MakeStep(1, "Writer", 0, null, succeeded: false, outputJson: null,
            errorCode: "INVALID_OUTPUT", errorMessage: "Model trả JSON hỏng.", repairAttempts: 1);
        var failRes = await fx.InternalClient.PostAsJsonAsync($"/internal/ai/runs/{runId}/steps", failedStep, AiJson.Options);
        failRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var ack = (await failRes.Content.ReadFromJsonAsync<AgentStepAck>(AiJson.Options))!;
        ack.ShouldContinue.Should().BeFalse();
        ack.RunStatus.Should().Be(nameof(AiRunStatus.Failed));

        // Gửi bước 2 vào run đã Failed -> 409 Conflict
        var nextStep = MakeStep(2, "Continuity", 0, 1, succeeded: true, outputJson: "{}");
        var nextRes = await fx.InternalClient.PostAsJsonAsync($"/internal/ai/runs/{runId}/steps", nextStep, AiJson.Options);
        nextRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var run = (await ApiTestSuiteFixture.ReadJsonAsync<AiRunDto>(
            await fx.WriterClient.GetAsync($"/api/series/{seed.SeriesId}/ai/runs/{runId}")))!;
        run.Status.Should().Be(AiRunStatus.Failed);
        run.Steps.Should().ContainSingle().Which.Status.Should().Be(AiStepStatus.Failed);
        run.Suggestions.Should().BeEmpty();
    }
}
