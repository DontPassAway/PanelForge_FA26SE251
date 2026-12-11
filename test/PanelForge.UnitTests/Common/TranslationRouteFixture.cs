using Moq;
using PanelForge.AI.Contracts;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Application.Features.AiAgents.Models;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Common;

/// <summary>AI service giả cho dịch: dịch đi qua cổng Copilot chung (plan 28).</summary>
public sealed record TranslationAi(Mock<IAiClient> Client, Mock<IAiUsageService> Usage, AiAgentSettings Settings,
    IAiKeyProtector Protector)
{
    public List<CopilotRequest> Requests { get; } = [];
}

/// <summary>Tuyến AI cho test dịch (plan 28): Gemini chính, OpenAI dự phòng. Khoá "enc:x" giải mã thành "x".</summary>
public static class TranslationRouteFixture
{
    public static IAiKeyProtector Protector()
    {
        var protector = new Mock<IAiKeyProtector>();
        protector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns<string>(k => k.StartsWith("enc:") ? k[4..] : "");
        return protector.Object;
    }

    /// <summary>Đặt tuyến AI (Text) và cấu hình AI cho mọi Studio đã có trong DB.</summary>
    public static (AiProviderCredential Gemini, AiProviderCredential OpenAi) Seed(PanelForgeDbContext db, bool withFallback = true)
    {
        var gemini = AiProviderCredential.Create("Gemini", AiProviderCredential.Gemini, null, "enc:g", "gemini-2.5-flash", null);
        var openAi = AiProviderCredential.Create("OpenAI", AiProviderCredential.OpenAi, null, "enc:o", "gpt-4o-mini", null);
        db.AiProviderCredentials.AddRange(gemini, openAi);
        db.AiRoutes.Add(AiRoute.Create(AiCapability.Text, gemini.Id, withFallback ? openAi.Id : null, null, DateTime.UtcNow));
        var studios = db.StudioWorkspaces.Local.Select(w => w.Id).Concat(db.StudioWorkspaces.Select(w => w.Id)).Distinct().ToList();
        var configured = db.WorkspaceAiConfigs.Local.Select(c => c.WorkspaceId).Concat(db.WorkspaceAiConfigs.Select(c => c.WorkspaceId)).ToHashSet();
        foreach (var id in studios.Where(id => !configured.Contains(id)))
            db.WorkspaceAiConfigs.Add(WorkspaceAiConfig.Create(id));
        db.SaveChanges();
        return (gemini, openAi);
    }

    /// <summary>AI service trả lời bằng <paramref name="respond"/>; kho token và lượt gọi luôn còn.</summary>
    public static TranslationAi Ai(Func<CopilotRequest, CopilotResponse> respond)
    {
        var usage = new Mock<IAiUsageService>();
        usage.Setup(u => u.CheckAvailabilityAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(AiAvailability.Available());
        usage.Setup(u => u.TryStartRequestAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AiAvailability.Available());
        usage.Setup(u => u.RecordAsync(It.IsAny<AiUsageEntry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AiUsageEntry e, CancellationToken _) => AiUsageRecord.Create(e.WorkspaceId, e.Feature, e.Provider ?? "Gemini", e.Status));
        var client = new Mock<IAiClient>();
        var ai = new TranslationAi(client, usage, new AiAgentSettings(), Protector());
        client.Setup(c => c.RunCopilotAsync(It.IsAny<CopilotRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CopilotRequest r, CancellationToken _) => { ai.Requests.Add(r); return respond(r); });
        return ai;
    }

    public static CopilotResponse Ok(string provider = AiProviderCredential.Gemini, bool fallback = false,
        IReadOnlyList<TranslationText>? translations = null, SfxHint? sfx = null) =>
        new(true, null, null, "1", "test", 10, 30, 0, DateTime.UtcNow, DateTime.UtcNow, null, null,
            Provider: provider, Model: "m", IsFallbackUsed: fallback, Translations: translations, Sfx: sfx);

    /// <summary>Dịch mọi bóng của lô bằng <paramref name="translate"/>, trả lời từ API dự phòng OpenAI.</summary>
    public static Func<CopilotRequest, CopilotResponse> Translate(Func<string, string> translate, bool fallback = true) =>
        r => Ok(fallback ? AiProviderCredential.OpenAi : AiProviderCredential.Gemini, fallback,
            r.Translation!.Elements.Select(e => e with { Text = translate(e.Text) }).ToArray());
}
