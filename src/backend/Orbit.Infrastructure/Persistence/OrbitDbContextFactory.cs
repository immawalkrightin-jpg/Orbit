using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Orbit.Infrastructure.Persistence;

/// <summary>Used only by "dotnet ef" at design time.</summary>
public class OrbitDbContextFactory : IDesignTimeDbContextFactory<OrbitDbContext>
{
    public OrbitDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<OrbitDbContext>()
            .UseSqlite("Data Source=data/orbit.db")
            .Options);
}
