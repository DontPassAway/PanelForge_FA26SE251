using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace PanelForge.Infrastructure.Persistence;

public sealed class PanelForgeDbContextFactory : IDesignTimeDbContextFactory<PanelForgeDbContext>
{
    public PanelForgeDbContext CreateDbContext(string[] args)
    {
        var currentDir = Directory.GetCurrentDirectory();
        var apiPath = currentDir;

        if (Directory.Exists(Path.Combine(currentDir, "src", "PanelForge.API")))
        {
            apiPath = Path.Combine(currentDir, "src", "PanelForge.API");
        }
        else if (currentDir.EndsWith("PanelForge.API", StringComparison.OrdinalIgnoreCase))
        {
            apiPath = currentDir;
        }
        else if (Directory.Exists(Path.Combine(currentDir, "..", "PanelForge.API")))
        {
            apiPath = Path.GetFullPath(Path.Combine(currentDir, "..", "PanelForge.API"));
        }

        var configuration = new ConfigurationBuilder()
            .SetBasePath(apiPath)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddJsonFile("appsettings.Example.json", optional: true)
            .AddJsonFile("appsettings.Development.Example.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        string connectionString;
        try
        {
            connectionString = DatabaseConnection.Resolve(configuration);
        }
        catch
        {
            connectionString = configuration.GetConnectionString("PostgreSQL")
                ?? configuration.GetConnectionString("PostgreSQLDocker")
                ?? "Host=localhost;Port=5432;Database=panelforge_dev;Username=postgres;Password=postgres";
        }

        var optionsBuilder = new DbContextOptionsBuilder<PanelForgeDbContext>();
        optionsBuilder.UseNpgsql(connectionString, npgsql =>
            npgsql.MigrationsAssembly(typeof(PanelForgeDbContext).Assembly.FullName));

        return new PanelForgeDbContext(optionsBuilder.Options);
    }
}