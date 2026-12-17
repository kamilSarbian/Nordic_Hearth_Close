using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace NordicHearthClose.Api.Data;

/// <summary>Lets dotnet-ef build the model without starting the web host or reading secrets.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CloseDbContext>
{
    public CloseDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default")
            ?? "Host=localhost;Port=5432;Database=nordic_hearth_close;Username=postgres";
        var options = new DbContextOptionsBuilder<CloseDbContext>().UseNpgsql(connectionString).Options;
        return new CloseDbContext(options);
    }
}
