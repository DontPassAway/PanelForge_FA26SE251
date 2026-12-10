using System.Security.Cryptography;
using System.Text;

namespace PanelForge.Application.Features.Auth.Common;

/// <summary>Sinh / băm các mã bí mật của luồng Auth (chỉ dùng BCL, không phụ thuộc thư viện ngoài).</summary>
internal static class AuthSecrets
{
    public static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(15);

    public const string EmailDeliveryFailedMessage = "Hệ thống chưa gửi được email chứa mã xác thực. Vui lòng thử lại sau ít phút.";
    public static readonly TimeSpan RememberDeviceLifetime = TimeSpan.FromDays(30);
    public static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(30);

    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>OTP 6 chữ số gửi qua email.</summary>
    public static string NewEmailOtp() => RandomNumberGenerator.GetInt32(100000, 999999).ToString();

    public static string NewRefreshToken() => NewRememberDeviceToken();

    /// <summary>Token ghi nhớ thiết bị: 32 byte ngẫu nhiên, hex 64 ký tự.</summary>
    public static string NewRememberDeviceToken()
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Chỉ lưu hash SHA-256 của token ghi nhớ thiết bị.</summary>
    public static string HashToken(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    /// <summary>Băm SHA-256 cho mã OTP trước khi lưu vào DB (không lưu plaintext).</summary>
    public static string HashOtp(string otp) => HashToken("otp:" + otp.Trim());

    /// <summary>So khớp mã OTP đã lưu theo thời gian hằng (constant-time).</summary>
    public static bool OtpMatches(string? stored, string? provided)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrWhiteSpace(provided))
            return false;

        var trimmed = provided.Trim();
        var expected = stored.Length == 64 ? HashOtp(trimmed) : trimmed;
        var storedBytes = Encoding.UTF8.GetBytes(stored);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        return storedBytes.Length == expectedBytes.Length
               && CryptographicOperations.FixedTimeEquals(storedBytes, expectedBytes);
    }

    /// <summary>
    /// OTP đổi mật khẩu dùng chung cột với OTP đặt lại mật khẩu / lời mời; gắn tiền tố khi lưu và khi so khớp để
    /// mã xin cho luồng này không dùng được ở luồng kia.
    /// ponytail: chung một ô lưu nên xin mã luồng này vẫn ghi đè mã đang chờ của luồng kia; tách cột riêng nếu cần cả hai cùng lúc.
    /// </summary>
    public static string ChangePasswordOtp(string otp) => "cp:" + otp.Trim();

    public static bool IsExpired(DateTime? expiresAt) => !expiresAt.HasValue || expiresAt.Value < DateTime.UtcNow;

    public const int RecoveryCodeCount = 10;

    // Bỏ ký tự dễ nhầm (0/O, 1/I/L): 31 ký tự × 10 vị trí ≈ 49 bit, đủ vì mỗi mã chỉ dùng một lần và có giới hạn tần suất
    private const string RecoveryAlphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    /// <summary>Bộ mã khôi phục 2FA dạng "ABCDE-FGHJK" (chỉ trả cho người dùng một lần, DB lưu hash).</summary>
    public static IReadOnlyList<string> NewRecoveryCodes()
        => Enumerable.Range(0, RecoveryCodeCount)
            .Select(_ =>
            {
                var raw = RandomNumberGenerator.GetString(RecoveryAlphabet, 10);
                return $"{raw[..5]}-{raw[5..]}";
            })
            .ToList();

    /// <summary>Chuẩn hoá mã khôi phục người dùng nhập: bỏ khoảng trắng / gạch nối, viết hoa. Null nếu sai định dạng.</summary>
    public static string? NormalizeRecoveryCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var normalized = new string(code.Where(c => c != '-' && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        return normalized.Length == 10 && normalized.All(char.IsAsciiLetterOrDigit) ? normalized : null;
    }

    public static string HashRecoveryCode(string normalizedCode) => HashToken("rc:" + normalizedCode);

    /// <summary>Chia secret thành cụm 4 ký tự để người dùng nhập tay.</summary>
    public static string FormatSharedKey(string key)
    {
        var sb = new StringBuilder();
        var position = 0;
        while (position + 4 < key.Length)
        {
            sb.Append(key.AsSpan(position, 4)).Append(' ');
            position += 4;
        }
        if (position < key.Length)
            sb.Append(key.AsSpan(position));
        return sb.ToString().ToLowerInvariant();
    }
}
