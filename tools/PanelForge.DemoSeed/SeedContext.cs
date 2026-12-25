using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using PanelForge.Application.Common;
using PanelForge.Application.Common.Interfaces.Services;
using PanelForge.Infrastructure.Persistence;

namespace PanelForge.DemoSeed;

public sealed record SeedOptions(bool Apply, bool LoginAccounts, bool Studio, int Days, DateTime Now);

/// <summary>Người thực hiện của lệnh đang chạy: audit ghi đúng UserId/email như khi người đó thao tác trên web.</summary>
public sealed class SeedActor : ICurrentUserService
{
    public Guid? UserId { get; private set; }
    public string? Email { get; private set; }
    public string? IpAddress => null;

    public void Set(Guid? userId, string? email) => (UserId, Email) = (userId, email);
}

/// <summary>Seed không gửi email thật (lời mời Studio, OTP) tới hộp thư của tài khoản demo.</summary>
public sealed class NoEmailService : IEmailService
{
    public Task<bool> SendEmailAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default) => Task.FromResult(true);
    public Task<bool> SendEmailVerificationAsync(string toEmail, string token, string recipientName, TimeSpan validFor, CancellationToken ct = default) => Task.FromResult(true);
    public Task<bool> SendPasswordResetEmailAsync(string toEmail, string token, string recipientName, TimeSpan validFor, CancellationToken ct = default) => Task.FromResult(true);
    public Task<bool> SendChangePasswordOtpAsync(string toEmail, string otp, string recipientName, TimeSpan validFor, CancellationToken ct = default) => Task.FromResult(true);
    public Task<EmailSendResult> SendTestEmailAsync(string toEmail, CancellationToken ct = default) => Task.FromResult(EmailSendResult.Ok);
    public Task<EmailConfigurationStatus> GetConfigurationStatusAsync(CancellationToken ct = default) =>
        Task.FromResult(new EmailConfigurationStatus(false, "demo-seed", null, null, "Seed demo không gửi email"));
    public Task<bool> SendWorkspaceInvitationAsync(string toEmail, string recipientName, string workspaceName, string role,
        string? inviteOtp, TimeSpan otpLifetime, CancellationToken ct = default) => Task.FromResult(true);
}

public sealed class SeedContext(PanelForgeDbContext db, ISender mediator, SeedActor actor, SeedOptions options, IServiceProvider services)
{
    public PanelForgeDbContext Db { get; } = db;
    public ISender Mediator { get; } = mediator;
    public SeedActor Actor { get; } = actor;
    public SeedOptions Options { get; } = options;
    public IServiceProvider Services { get; } = services;
    public DateTime Now => Options.Now;

    /// <summary>Ngày phát hành mới của chương (Releases), để bản chạy thử tính các bước sau theo đúng ngày sẽ ghi.</summary>
    public Dictionary<Guid, DateTime> PlannedPublish { get; } = [];
    public Dictionary<(Guid ChapterId, string Language), DateTime> PlannedEditionPublish { get; } = [];

    /// <summary>Gửi lệnh với tư cách <paramref name="userId"/>; lỗi nghiệp vụ dừng seed thay vì bỏ qua.</summary>
    public async Task<T> SendAs<T>(Guid userId, IRequest<Result<T>> command)
    {
        var email = await Db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync();
        Actor.Set(userId, email);
        try
        {
            var result = await Mediator.Send(command);
            if (!result.IsSuccess)
                throw new InvalidOperationException($"{command.GetType().Name} thất bại: {result.ErrorMessage}");
            return result.Value!;
        }
        finally
        {
            Actor.Set(null, null);
        }
    }

    /// <summary>
    /// Lùi cột thời điểm sau khi lưu: SaveChangesAsync luôn ghi CreatedAt = now cho bản ghi mới.
    /// Chỉ dùng cho cột thời điểm của entity không append-only (plan 29 §4.3).
    /// </summary>
    public Task<int> SetTimesAsync<T>(Guid id, DateTime at, params string[] properties) where T : class
    {
        var entity = Db.Model.FindEntityType(typeof(T))!;
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        string Column(string property) => entity.FindProperty(property)?.GetColumnName(table)
            ?? throw new InvalidOperationException($"{typeof(T).Name} không có cột {property}");
        // Mặc định CreatedAt + UpdatedAt; bảng không có UpdatedAt (users) thì chỉ CreatedAt.
        var names = properties.Length > 0 ? properties
            : new[] { "CreatedAt", "UpdatedAt" }.Where(n => entity.FindProperty(n)?.GetColumnName(table) is not null).ToArray();
        var sets = string.Join(", ", names.Select(n => $"\"{Column(n)}\" = @at"));
        return Db.Database.ExecuteSqlRawAsync($"UPDATE \"{table.Name}\" SET {sets} WHERE \"{Column("Id")}\" = @id",
            new NpgsqlParameter("at", at), new NpgsqlParameter("id", id));
    }

    /// <summary>
    /// Chèn hàng loạt lượt đọc / phiên đọc mà không qua SaveChanges: mỗi dòng qua SaveChanges sinh một dòng AuditLog,
    /// vài nghìn lượt đọc giả sẽ lấp màn Nhật ký của Admin. Entity vẫn được tạo bằng factory của Domain.
    /// </summary>
    public async Task BulkInsertAsync<T>(IReadOnlyList<T> rows) where T : class
    {
        if (rows.Count == 0) return;
        var entity = Db.Model.FindEntityType(typeof(T))!;
        var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
        var props = entity.GetProperties().Where(p => p.GetColumnName(table) is not null).ToList();
        var columns = string.Join(", ", props.Select(p => $"\"{p.GetColumnName(table)}\""));
        const int batchSize = 500;
        for (var start = 0; start < rows.Count; start += batchSize)
        {
            var sql = new StringBuilder($"INSERT INTO \"{table.Name}\" ({columns}) VALUES ");
            var parameters = new List<object>();
            foreach (var row in rows.Skip(start).Take(batchSize))
            {
                if (parameters.Count > 0) sql.Append(", ");
                sql.Append('(');
                for (var i = 0; i < props.Count; i++)
                {
                    var p = props[i];
                    var value = p.PropertyInfo?.GetValue(row) ?? p.FieldInfo?.GetValue(row);
                    if (value is not null && p.GetTypeMapping().Converter is { } converter) value = converter.ConvertToProvider(value);
                    var name = $"@p{parameters.Count}";
                    parameters.Add(new NpgsqlParameter(name, value ?? DBNull.Value));
                    sql.Append(i == 0 ? name : $", {name}");
                }
                sql.Append(')');
            }
            await Db.Database.ExecuteSqlRawAsync(sql.ToString(), parameters);
        }
    }

    /// <summary>Random ổn định theo khoá: chạy lại cho cùng số liệu (HashCode của .NET đổi theo tiến trình).</summary>
    public static Random Rng(string key) =>
        new(BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0));

    public void Log(string line) => Console.WriteLine(line);
}

/// <summary>Định danh cố định của dữ liệu demo (plan 29 §4.8): tiền tố Id d5d…, email @demo.panelforge.local, mã đơn PFDSD.</summary>
public static class DemoIds
{
    public const int ReaderCount = 30;
    public const string EmailDomain = "demo.panelforge.local";
    public const string OrderPrefix = "PFDSD";

    public static Guid Reader(int n) => Guid.Parse($"d5d00000-0000-4000-8000-{n:D12}");
    public static string ReaderEmail(int n) => $"reader{n:D2}@{EmailDomain}";
    public static string UserKey(Guid userId) => $"u:{userId:N}";

    /// <summary>Khách chưa đăng nhập: khoá "a:" như RecordChapterView, nhận ra được bằng tiền tố d5d.</summary>
    public static string AnonKey(int n) => $"a:d5d{n:D8}";
    public const int AnonCount = 300;

    public static readonly Guid LoginReader = Guid.Parse("88888888-8888-8888-8888-888888888888");
}
