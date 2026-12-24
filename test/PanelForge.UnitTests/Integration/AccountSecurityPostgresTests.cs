using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using PanelForge.Application.Common.Interfaces.Authentication;
using PanelForge.Application.Features.Account.Queries.GetAccountOverview;
using PanelForge.Application.Features.Account.Queries.GetAccountRoles;
using PanelForge.Application.Features.Account.Queries.GetAccountStatistics;
using PanelForge.Application.Features.Account.Queries.GetLoginHistory;
using PanelForge.Application.Features.Account.Queries.GetRecentProjects;
using PanelForge.Application.Features.Account.Queries.GetSecurityActivities;
using PanelForge.Application.Features.Auth.Commands.RefreshToken;
using PanelForge.Application.Features.Auth.Commands.RevokeSessions;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Domain.Entities.Content;
using PanelForge.Domain.Entities.Identity;
using PanelForge.Domain.Entities.Workspaces;
using PanelForge.Domain.Enums;
using PanelForge.Infrastructure.Persistence;
using Xunit;
using DomainSeries = PanelForge.Domain.Entities.Content.Series;

namespace PanelForge.UnitTests.Integration;

/// <summary>Migration, SQL của các truy vấn /api/account và khoá giữa làm mới token với thu hồi phiên, trên Postgres thật.</summary>
[Collection(PostgresCollection.Name)]
public class AccountSecurityPostgresTests
{
    [Fact]
    public async Task AccountQueriesRun_AndRevokeAllAlwaysBeatsConcurrentRefresh()
    {
        var dbName = $"panelforge_it_{Guid.NewGuid():N}";
        await ExecuteAdminAsync($"CREATE DATABASE \"{dbName}\";");
        var options = new DbContextOptionsBuilder<PanelForgeDbContext>().UseNpgsql(PostgresTestConnection.ForDatabase(dbName)).Options;
        try
        {
            var user = User.Create("owner@panelforge.local", "Owner", "hash");
            await using (var db = new PanelForgeDbContext(options))
            {
                await db.Database.MigrateAsync();
                db.Database.HasPendingModelChanges().Should().BeFalse();
                var studio = StudioWorkspace.Create("Studio", user.Id);
                var series = DomainSeries.Create(studio.Id, "Series", ReadingDirection.RightToLeft);
                db.AddRange(user, studio, series, Chapter.Create(series.Id, 1));
                db.AuditLogs.Add(SecurityAudit.Event(SecurityAudit.Login, user, "Đăng nhập.", "10.0.0.1", null, LoginMethod.Password));
                await db.SaveChangesAsync();
            }

            await using (var db = new PanelForgeDbContext(options))
            {
                var overview = (await new GetAccountOverviewQueryHandler(db).Handle(new GetAccountOverviewQuery(user.Id, null), default)).Value!;
                overview.Security.LastSuccessfulLoginAt.Should().NotBeNull();
                overview.Security.LastPasswordChangedAt.Should().NotBeNull();
                (await new GetLoginHistoryQueryHandler(db).Handle(
                    new GetLoginHistoryQuery(user.Id, From: DateTime.Now.AddDays(-1), To: new DateTime(2100, 1, 1)), default))
                    .Value!.Items.Should().ContainSingle();
                (await new GetSecurityActivitiesQueryHandler(db).Handle(new GetSecurityActivitiesQuery(user.Id), default))
                    .Value!.Items.Should().ContainSingle();
                (await new GetAccountRolesQueryHandler(db).Handle(new GetAccountRolesQuery(user.Id), default))
                    .Value!.Workspaces.Should().ContainSingle();
                (await new GetRecentProjectsQueryHandler(db).Handle(new GetRecentProjectsQuery(user.Id), default))
                    .Value!.Should().ContainSingle().Which.ChapterCount.Should().Be(1);
                (await new GetAccountStatisticsQueryHandler(db).Handle(new GetAccountStatisticsQuery(user.Id), default))
                    .Value!.Producer.ManagedSeries.Should().Be(1);
            }

            var jwt = new Mock<IJwtTokenGenerator>();
            jwt.Setup(j => j.GenerateToken(It.IsAny<User>(), It.IsAny<Guid>())).Returns(("jwt", DateTime.UtcNow.AddMinutes(30)));
            for (var round = 0; round < 15; round++)
            {
                var token = $"token-{round}";
                await using (var db = new PanelForgeDbContext(options))
                {
                    db.RefreshTokens.Add(RefreshToken.Create(user.Id, AuthSecrets.HashToken(token), DateTime.UtcNow.AddDays(1)));
                    await db.SaveChangesAsync();
                }

                await Task.WhenAll(
                    InTransactionAsync(options, db => new RefreshTokenCommandHandler(db, jwt.Object).Handle(new RefreshTokenCommand(token), default)),
                    InTransactionAsync(options, db => new RevokeSessionsCommandHandler(db).Handle(new RevokeSessionsCommand(user.Id, null), default)));

                await using var check = new PanelForgeDbContext(options);
                (await check.RefreshTokens.CountAsync(t => t.RevokedAt == null)).Should().Be(0, "không phiên nào sống sót sau khi đăng xuất tất cả");
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAdminAsync($"DROP DATABASE IF EXISTS \"{dbName}\" WITH (FORCE);");
        }
    }

    private static async Task InTransactionAsync<T>(DbContextOptions<PanelForgeDbContext> options, Func<PanelForgeDbContext, Task<T>> action)
    {
        await using var db = new PanelForgeDbContext(options);
        await new UnitOfWork(db).ExecuteInTransactionAsync(_ => action(db));
    }

    private static async Task ExecuteAdminAsync(string sql)
    {
        await using var admin = new NpgsqlConnection(PostgresTestConnection.Admin);
        await admin.OpenAsync();
        await new NpgsqlCommand(sql, admin).ExecuteNonQueryAsync();
    }
}
