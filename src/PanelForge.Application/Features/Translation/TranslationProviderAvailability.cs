using Microsoft.EntityFrameworkCore;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Platform;
using PanelForge.Domain.Enums;

namespace PanelForge.Application.Features.Translation;

public sealed record TranslationProviderStatus(
    TranslationProvider Provider, bool Enabled, bool SecretConfigured, bool Available, QuotaResourceType? Meter);

public sealed class TranslationProviderAvailability(IPanelForgeDbContext db, IEnumerable<ITranslationProvider> providers)
{
    public async Task<IReadOnlyList<TranslationProviderStatus>> ListAsync(CancellationToken ct)
    {
        var overrides = await db.TranslationProviderFlags.AsNoTracking().ToDictionaryAsync(f => f.Provider, f => f.Enabled, ct);
        return providers.Select(p => Status(p, overrides.GetValueOrDefault(p.Provider, p.IsEnabled))).ToArray();
    }

    public async Task<Result<TranslationProviderStatus>> SetEnabledAsync(TranslationProvider id, bool enabled, CancellationToken ct)
    {
        var provider = providers.FirstOrDefault(p => p.Provider == id);
        if (provider is null)
            return Result<TranslationProviderStatus>.Failure("Không tìm thấy nhà cung cấp dịch.", ResultErrorCodes.NotFound);
        if (enabled && !provider.IsConfigured)
            return Result<TranslationProviderStatus>.Failure("Nhà cung cấp chưa có đủ cấu hình máy chủ.", ResultErrorCodes.Validation);

        var flag = await db.TranslationProviderFlags.SingleOrDefaultAsync(f => f.Provider == id, ct);
        if (flag is null) db.TranslationProviderFlags.Add(TranslationProviderFlag.Create(id, enabled));
        else flag.SetEnabled(enabled);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (flag is null)
        {
            return Result<TranslationProviderStatus>.Failure("Cấu hình vừa thay đổi. Hãy tải lại.", ResultErrorCodes.Conflict);
        }
        return Result<TranslationProviderStatus>.Success(Status(provider, enabled));
    }

    private static TranslationProviderStatus Status(ITranslationProvider provider, bool enabled) =>
        new(provider.Provider, enabled, provider.HasSecret, enabled && provider.IsConfigured,
            provider.IsConfigured ? provider.Meter : null);
}
