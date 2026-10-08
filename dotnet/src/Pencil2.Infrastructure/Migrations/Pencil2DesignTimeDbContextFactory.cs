// Design-time factory for `dotnet ef migrations` (plaintext dev database, no key needed).

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Pencil2.Domain.Common;

namespace Pencil2.Infrastructure.Data;

public sealed class Pencil2DesignTimeDbContextFactory : IDesignTimeDbContextFactory<Pencil2DbContext>
{
    public Pencil2DbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite("Data Source=pencil2-design-time.db")
            .Options;

        return new Pencil2DbContext(options, TimeProvider.System, SystemCurrentUser.Instance);
    }
}
