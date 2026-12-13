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

/// <summary>
/// ADR 0004: only a Directeur may read the user directory. The factory accounts
/// keep their historical usernames (principal/supervisor/guardian) while holding
/// the directeur/censeur/surveillant roles, and spécialiste is denied as well.
/// </summary>
public sealed class UserDirectoryEndpointsTests(Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task OnlyDirecteursCanReadUserDirectory()
    {
        const string adminName = "synthetic-directory-admin";
        await using (Pencil2DbContext db = factory.CreateUnguardedDbContext())
        {
            string? hash = await db.Users.Where(user => user.Id == factory.PrincipalUserId)
                .Select(user => user.PasswordHash).SingleAsync();
            Assert.NotNull(hash);
            db.Users.Add(new UserAccount
            {
                Name = adminName,
                FullName = adminName,
                Email = "directory-admin@example.test",
                Role = Roles.Directeur,
                PasswordHash = hash,
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using HttpClient adminHttp = factory.CreateClient();
        var admin = new Pencil2HttpPilotClient(adminHttp);
        await admin.LoginAsync(new LoginRequest(adminName, Pencil2ServerTestFactory.TestPassword));
        IReadOnlyList<UserAdminDto> directory = await admin.GetUserDirectoryAsync();
        Assert.Contains(directory, row => row.Name == adminName && row.Role == Roles.Directeur);
        Assert.Contains(directory, row => row.Id == factory.PrincipalUserId && row.Role == Roles.Directeur);
        Assert.Contains(directory, row => row.Id == factory.SupervisorUserId && row.Role == Roles.Censeur);
        Assert.Contains(directory, row => row.Id == factory.GuardianUserId && row.Role == Roles.Surveillant);
        Assert.Contains(directory, row => row.Id == factory.SpecialisteUserId && row.Role == Roles.Specialiste);

        // The factory "principal" is the Directeur and may read the directory too.
        await AssertDirectoryDeniedAsync(Pencil2ServerTestFactory.SupervisorUserName);
        await AssertDirectoryDeniedAsync(Pencil2ServerTestFactory.GuardianUserName);
        await AssertDirectoryDeniedAsync(Pencil2ServerTestFactory.SpecialisteUserName);
    }

    private async Task AssertDirectoryDeniedAsync(string userName)
    {
        using HttpClient http = factory.CreateClient();
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new LoginRequest(userName, Pencil2ServerTestFactory.TestPassword));
        Pencil2ApiException forbidden = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.GetUserDirectoryAsync());
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, forbidden.ErrorCode);
    }
}
