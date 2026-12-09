using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PanelForge.Application.Common.Email;
using PanelForge.Application.Common.Interfaces.Persistence;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Domain.Entities.Platform;

namespace PanelForge.Infrastructure.ExternalServices.Email;

public class EmailService : IEmailService
{
    /// <summary>SendMailAsync không tự dừng theo SmtpClient.Timeout; cổng sai có thể treo rất lâu.</summary>
    internal static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(30);

    private readonly IConfiguration _config;
    private readonly ILogger<EmailService> _logger;
    private readonly IPanelForgeDbContext _db;
    private readonly IAiKeyProtector _protector;
    private readonly IServiceScopeFactory _scopeFactory;

    public EmailService(
        IConfiguration config, ILogger<EmailService> logger, IPanelForgeDbContext db,
        IAiKeyProtector protector, IServiceScopeFactory scopeFactory)
    {
        _config = config;
        _logger = logger;
        _db = db;
        _protector = protector;
        _scopeFactory = scopeFactory;
    }

    private sealed record SmtpSettings(
        string Source, string Server, int Port, string SenderName, string? SenderEmail, string? Password, bool PasswordUnreadable);

    /// <summary>Cấu hình Admin lưu trong app (bản ghi mới nhất) được ưu tiên; chưa có thì dùng EmailConfiguration.</summary>
    private async Task<SmtpSettings> ResolveSettingsAsync(CancellationToken ct)
    {
        var saved = await _db.PlatformEmailSettings.AsNoTracking()
            .Where(s => !s.IsDeleted)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (saved is not null)
        {
            string? password = null;
            var unreadable = false;
            try
            {
                password = _protector.Unprotect(saved.ProtectedPassword);
            }
            catch (CryptographicException ex)
            {
                // Khoá Data Protection đổi (container dựng lại không giữ DataProtection__KeysPath): Admin cần nhập lại mật khẩu.
                _logger.LogError(ex, "Không giải mã được mật khẩu SMTP đã lưu; Admin cần nhập lại mật khẩu trong Cấu hình email.");
                unreadable = true;
            }
            return new SmtpSettings("app", saved.SmtpServer, saved.SmtpPort, saved.SenderName, saved.SenderEmail, password, unreadable);
        }

        return new SmtpSettings(
            "config",
            _config["EmailConfiguration:SmtpServer"] ?? "smtp.gmail.com",
            int.TryParse(_config["EmailConfiguration:SmtpPort"], out var port) ? port : 587,
            _config["EmailConfiguration:SenderName"] ?? "PanelForge Studio",
            _config["EmailConfiguration:SenderEmail"],
            _config["EmailConfiguration:Password"],
            false);
    }

    private static string? ConfigurationProblem(SmtpSettings s)
        => s.PasswordUnreadable ? EmailFailureReasons.PasswordUnreadable
            : string.IsNullOrWhiteSpace(s.SenderEmail) || string.IsNullOrWhiteSpace(s.Password) ? EmailFailureReasons.NotConfigured
            : null;

    public async Task<EmailConfigurationStatus> GetConfigurationStatusAsync(CancellationToken cancellationToken = default)
    {
        var settings = await ResolveSettingsAsync(cancellationToken);
        var problem = ConfigurationProblem(settings);
        return new EmailConfigurationStatus(problem is null, settings.Source, settings.Server, settings.Port, problem);
    }

    public async Task<bool> SendEmailAsync(string toEmail, string subject, string htmlBody, CancellationToken cancellationToken = default)
        => (await SendAsync(toEmail, subject, htmlBody, EmailMailTypes.Other, cancellationToken)).Succeeded;

    public Task<EmailSendResult> SendTestEmailAsync(string toEmail, CancellationToken cancellationToken = default)
        => SendAsync(
            toEmail,
            "[PanelForge] Email thử cấu hình SMTP",
            "<p>Đây là email thử từ PanelForge. Cấu hình SMTP của hệ thống đang hoạt động.</p>",
            EmailMailTypes.Test,
            cancellationToken);

    private async Task<EmailSendResult> SendAsync(
        string toEmail, string subject, string htmlBody, string mailType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(toEmail);
        ArgumentNullException.ThrowIfNull(subject);

        var settings = await ResolveSettingsAsync(cancellationToken);
        EmailSendResult result;

        if (ConfigurationProblem(settings) is { } problem)
        {
            _logger.LogError("Không gửi được email tới {ToEmail}: chưa cấu hình SMTP ({Problem}).", toEmail, problem);
            result = new EmailSendResult(false, problem);
        }
        else
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(SendTimeout);
            try
            {
                using var client = new SmtpClient(settings.Server, settings.Port)
                {
                    Credentials = new NetworkCredential(settings.SenderEmail, settings.Password),
                    EnableSsl = true
                };

                using var mailMessage = new MailMessage
                {
                    From = new MailAddress(settings.SenderEmail!, settings.SenderName),
                    Subject = subject,
                    Body = htmlBody,
                    IsBodyHtml = true
                };
                mailMessage.To.Add(toEmail);

                await client.SendMailAsync(mailMessage, timeout.Token);

                _logger.LogInformation("Đã gửi email {MailType} thành công tới {ToEmail}", mailType, toEmail);
                result = EmailSendResult.Ok;
            }
            catch (Exception ex) when (
                ex is SmtpException or InvalidOperationException or FormatException or IOException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // Trả lỗi để handler báo cho người dùng (EMAIL_DELIVERY_FAILED) thay vì báo "đã gửi" sai sự thật.
                var reason = SmtpFailureClassifier.Classify(ex);
                _logger.LogError(ex, "Gửi email {MailType} tới {ToEmail} thất bại ({Reason}): {Message}", mailType, toEmail, reason, ex.Message);
                result = new EmailSendResult(false, reason, SmtpFailureClassifier.Describe(ex));
            }
        }

        await RecordAsync(EmailDeliveryLog.Create(
            toEmail, mailType, subject, result.Succeeded, result.FailureReason, result.Detail, settings.Server, settings.Port));
        return result;
    }

    /// <summary>
    /// Ghi nhật ký bằng DbContext riêng: handler gọi gửi mail thường còn thay đổi chưa lưu trên DbContext của request,
    /// SaveChanges ở đây không được lưu hộ (hoặc làm hỏng) giao dịch đó. Ghi nhật ký lỗi không được chặn việc gửi mail.
    /// </summary>
    private async Task RecordAsync(EmailDeliveryLog log)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IPanelForgeDbContext>();
            db.EmailDeliveryLogs.Add(log);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không ghi được nhật ký gửi email tới {ToEmail}", log.ToEmail);
        }
    }

    public Task<bool> SendEmailVerificationAsync(string toEmail, string token, string recipientName, TimeSpan validFor, CancellationToken cancellationToken = default)
        => SendTemplateAsync(toEmail, EmailTemplateCatalog.EmailVerification, EmailMailTypes.Verification,
            new() { ["name"] = recipientName, ["code"] = token, ["validFor"] = ValidityText(validFor) }, cancellationToken);

    public Task<bool> SendPasswordResetEmailAsync(string toEmail, string token, string recipientName, TimeSpan validFor, CancellationToken cancellationToken = default)
        => SendTemplateAsync(toEmail, EmailTemplateCatalog.PasswordReset, EmailMailTypes.PasswordReset,
            new() { ["name"] = recipientName, ["code"] = token, ["validFor"] = ValidityText(validFor) }, cancellationToken);

    public Task<bool> SendChangePasswordOtpAsync(string toEmail, string otp, string recipientName, TimeSpan validFor, CancellationToken cancellationToken = default)
        => SendTemplateAsync(toEmail, EmailTemplateCatalog.ChangePasswordOtp, EmailMailTypes.ChangePasswordOtp,
            new() { ["name"] = recipientName, ["code"] = otp, ["validFor"] = ValidityText(validFor) }, cancellationToken);

    private async Task<bool> SendTypedAsync(string toEmail, string subject, string body, string mailType, CancellationToken ct)
        => (await SendAsync(toEmail, subject, body, mailType, ct)).Succeeded;

    private static string ValidityText(TimeSpan validFor)
        => validFor.TotalMinutes >= 60 && validFor.TotalMinutes % 60 == 0
            ? $"{(int)validFor.TotalHours} giờ"
            : $"{(int)validFor.TotalMinutes} phút";

    public Task<bool> SendWorkspaceInvitationAsync(
        string toEmail,
        string recipientName,
        string workspaceName,
        string role,
        string? inviteOtp,
        TimeSpan otpLifetime,
        CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string>
        {
            ["name"] = SanitizeInlineText(recipientName),
            ["studio"] = SanitizeInlineText(workspaceName),
            ["role"] = SanitizeInlineText(role)
        };
        if (inviteOtp is not null)
        {
            values["code"] = inviteOtp;
            values["validFor"] = ValidityText(otpLifetime);
        }

        return SendTemplateAsync(
            toEmail,
            inviteOtp is not null ? EmailTemplateCatalog.StudioInviteNewAccount : EmailTemplateCatalog.StudioInviteExistingAccount,
            inviteOtp is not null ? EmailMailTypes.WorkspaceInvitation : EmailMailTypes.WorkspaceAdded,
            values,
            cancellationToken);
    }

    /// <summary>Nội dung Admin sửa trong app (bản mới nhất của loại email) được ưu tiên; chưa sửa thì dùng nội dung mặc định.</summary>
    private async Task<bool> SendTemplateAsync(
        string toEmail, string templateKey, string mailType, Dictionary<string, string> values, CancellationToken ct)
    {
        var definition = EmailTemplateCatalog.Find(templateKey)
                         ?? throw new InvalidOperationException($"Chưa khai báo mẫu email '{templateKey}'.");

        var saved = await _db.PlatformEmailTemplates.AsNoTracking()
            .Where(t => t.TemplateKey == templateKey && !t.IsDeleted)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new EmailTemplateContent(t.Subject, t.Greeting, t.Intro, t.Note, t.Signature))
            .FirstOrDefaultAsync(ct);

        var (subject, body) = EmailTemplateCatalog.Render(definition, saved ?? definition.Default, values);
        return await SendTypedAsync(toEmail, SanitizeInlineText(subject), body, mailType, ct);
    }

    /// <summary>Loại bỏ CR/LF và ký tự điều khiển khỏi tiêu đề/giá trị một dòng để chống header injection.</summary>
    private static string SanitizeInlineText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var chars = value.Where(c => !char.IsControl(c)).ToArray();
        return new string(chars).Trim();
    }
}
