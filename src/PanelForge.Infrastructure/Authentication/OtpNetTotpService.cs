using OtpNet;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Infrastructure.Persistence.Seeders;

namespace PanelForge.Infrastructure.Authentication;

/// <param name="acceptDemoCode">
/// Chỉ bật ở bản test (Seed:Demo) / Development: tài khoản demo seed sẵn (<see cref="DevUserSeeder.DemoTwoFactorSecret"/>)
/// nhận mã cố định <see cref="DevUserSeeder.DemoTwoFactorCode"/>. Bản chính thức không bật.
/// </param>
public sealed class OtpNetTotpService(bool acceptDemoCode = false) : ITotpService
{
    private const string Issuer = "PanelForge";

    public string GenerateSecret()
        => Base32Encoding.ToString(KeyGeneration.GenerateRandomKey(20));

    public string BuildAuthenticatorUri(string accountEmail, string secret)
        => $"otpauth://totp/{Issuer}:{Uri.EscapeDataString(accountEmail)}?secret={secret}&issuer={Issuer}&digits=6&period=30";

    public long? MatchTimeStep(string secret, string code)
    {
        var trimmed = code?.Trim() ?? string.Empty;
        if (trimmed.Length != 6 || !trimmed.All(char.IsAsciiDigit))
            return null;

        // Bước luôn tăng (giây Unix > bước 30 giây) để mã cố định dùng lại được giữa các lần lưu.
        if (acceptDemoCode && secret == DevUserSeeder.DemoTwoFactorSecret && trimmed == DevUserSeeder.DemoTwoFactorCode)
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var totp = new Totp(Base32Encoding.ToBytes(secret));
        return totp.VerifyTotp(trimmed, out var timeStep, new VerificationWindow(previous: 1, future: 1))
            ? timeStep
            : null;
    }
}
