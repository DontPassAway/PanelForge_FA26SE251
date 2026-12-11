using FluentAssertions;
using PanelForge.Application.Features.Auth.Commands.Logout;
using PanelForge.Application.Features.Auth.Common;
using PanelForge.Domain.Entities.Identity;
using PanelForge.UnitTests.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Auth;

public class LogoutCommandTests
{
    [Fact]
    public async Task Logout_WithoutRefreshToken_RevokesCurrentSessionOnly()
    {
        await using var db = InMemoryDb.Create();
        var user = User.Create("u@test.com", "U");
        db.Users.Add(user);
        var current = RefreshToken.Create(user.Id, "hash-current", DateTime.UtcNow.AddDays(1));
        var otherDevice = RefreshToken.Create(user.Id, "hash-other", DateTime.UtcNow.AddDays(1));
        db.RefreshTokens.AddRange(current, otherDevice);
        await db.SaveChangesAsync();

        await new LogoutCommandHandler(db)
            .Handle(new LogoutCommand(user.Id, RefreshToken: null, SessionId: current.SessionId), CancellationToken.None);

        current.RevokedAt.Should().NotBeNull();
        otherDevice.RevokedAt.Should().BeNull();
    }

    [Fact]
    public async Task Logout_WithSessionOfAnotherUser_RevokesNothing()
    {
        await using var db = InMemoryDb.Create();
        var victim = User.Create("v@test.com", "V");
        db.Users.Add(victim);
        var victimSession = RefreshToken.Create(victim.Id, "hash-v", DateTime.UtcNow.AddDays(1));
        db.RefreshTokens.Add(victimSession);
        await db.SaveChangesAsync();

        await new LogoutCommandHandler(db)
            .Handle(new LogoutCommand(Guid.NewGuid(), RefreshToken: null, SessionId: victimSession.SessionId), CancellationToken.None);

        victimSession.RevokedAt.Should().BeNull();
    }

    [Fact]
    public async Task Logout_WithRefreshToken_RevokesThatToken()
    {
        await using var db = InMemoryDb.Create();
        var user = User.Create("u@test.com", "U");
        db.Users.Add(user);
        var token = RefreshToken.Create(user.Id, AuthSecrets.HashToken("raw-token"), DateTime.UtcNow.AddDays(1));
        db.RefreshTokens.Add(token);
        await db.SaveChangesAsync();

        await new LogoutCommandHandler(db).Handle(new LogoutCommand(user.Id, "raw-token"), CancellationToken.None);

        token.RevokedAt.Should().NotBeNull();
    }
}
