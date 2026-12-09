using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class UserDirectoryEndpointsTests(Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task OnlyAdministratorsCanReadUserDirectory()
    {
        const string adminName = "synthetic-directory-admin";
        await using (Pencil2DbContext db = factory.CreateUnguardedDbContext())
        {
            string? hash = await db.Users.Where(user => user.Id == factory.PrincipalUserId)
                .Select(user => user.PasswordHash).SingleAsync();
            Assert.NotNull(hash);
            db.Users.Add(new UserAccount
            {
                Name = adminName, Email = "directory-admin@example.test", Role = Roles.Admin,
                PasswordHash = hash, CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using HttpClient adminHttp = factory.CreateClient();
        var admin = new Pencil2HttpPilotClient(adminHttp);
        await admin.LoginAsync(new LoginRequest(adminName, Pencil2ServerTestFactory.TestPassword));
        IReadOnlyList<UserAdminDto> directory = await admin.GetUserDirectoryAsync();
        Assert.Contains(directory, row => row.Name == adminName && row.Role == Roles.Admin);
        Assert.Contains(directory, row => row.Id == factory.PrincipalUserId);

        using HttpClient principalHttp = factory.CreateClient();
        var principal = new Pencil2HttpPilotClient(principalHttp);
        await principal.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        Pencil2ApiException forbidden = await Assert.ThrowsAsync<Pencil2ApiException>(() => principal.GetUserDirectoryAsync());
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
