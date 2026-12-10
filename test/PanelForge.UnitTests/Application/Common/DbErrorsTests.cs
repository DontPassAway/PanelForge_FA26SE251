using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using PanelForge.Application.Common;
using Xunit;

namespace PanelForge.UnitTests.Application.Common;

public class DbErrorsTests
{
    private static DbUpdateException Wrap(string sqlState, string? constraint = null) =>
        new("save failed", new PostgresException("dup", "ERROR", "ERROR", sqlState, constraintName: constraint));

    [Fact]
    public void IsUniqueViolation_MatchesSqlState23505() =>
        DbErrors.IsUniqueViolation(Wrap("23505")).Should().BeTrue();

    [Fact]
    public void IsUniqueViolation_IgnoresOtherErrors() =>
        DbErrors.IsUniqueViolation(Wrap("23503")).Should().BeFalse();

    [Fact]
    public void IsUniqueViolation_FiltersByIndexName()
    {
        DbErrors.IsUniqueViolation(Wrap("23505", "ix_a"), "ix_a").Should().BeTrue();
        DbErrors.IsUniqueViolation(Wrap("23505", "ix_a"), "ix_b").Should().BeFalse();
    }
}
