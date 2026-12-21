using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CardLoyalty.Infrastructure.Persistence;

/// <summary>
/// Used only by `dotnet ef` (migrations). The connection string here never matters for
/// generating migrations; set CARDLOYALTY_DB to point `dotnet ef database update` elsewhere.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("CARDLOYALTY_DB")
                         ?? "Server=(localdb)\\MSSQLLocalDB;Database=CardLoyalty;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True";

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connection, sql => sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
            .Options;

        return new AppDbContext(options);
    }
}
