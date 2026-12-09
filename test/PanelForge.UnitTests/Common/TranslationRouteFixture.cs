using Moq;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Ai;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.UnitTests.Common;

/// <summary>Tuyến Dịch cho test (plan 24): Gemini chính, OpenAI dự phòng. Khoá "enc:x" giải mã thành "x".</summary>
public static class TranslationRouteFixture
{
    public static IAiKeyProtector Protector()
    {
        var protector = new Mock<IAiKeyProtector>();
        protector.Setup(p => p.Unprotect(It.IsAny<string>())).Returns<string>(k => k.StartsWith("enc:") ? k[4..] : "");
        return protector.Object;
    }

    public static (AiProviderCredential Gemini, AiProviderCredential OpenAi) Seed(PanelForgeDbContext db, bool withFallback = true)
    {
        var gemini = AiProviderCredential.Create("Gemini dịch", AiProviderCredential.Gemini, null, "enc:g", "gemini-2.5-flash", null);
        var openAi = AiProviderCredential.Create("OpenAI dịch", AiProviderCredential.OpenAi, null, "enc:o", "gpt-4o-mini", null);
        db.AiProviderCredentials.AddRange(gemini, openAi);
        db.AiRoutes.Add(AiRoute.Create(AiCapability.Translation, gemini.Id, withFallback ? openAi.Id : null, null, DateTime.UtcNow));
        db.SaveChanges();
        return (gemini, openAi);
    }
}
