using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

public sealed class SchoolDocumentNameTests
{
    private static readonly ActorContext Admin = new(1, "collegial", new HashSet<string> { Roles.Directeur }, "directeur");

    private sealed class InMemorySchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;
        public int SaveCount { get; private set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            Current = identity;
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class UnusedNormalizerImpl : ISchoolIdentityImageNormalizer
    {
        public SchoolIdentityImageResult ValidateAndNormalizeToPng(ReadOnlySpan<byte> rawBytes) =>
            throw new InvalidOperationException("Not expected in name-only tests.");
    }

    [Fact]
    public async Task PlaceholderAndProvisionalDocumentSchoolNameNormalizeAcrossPersistenceAndBranding()
    {
        var store = new InMemorySchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with
            {
                SchoolName = SchoolIdentity.UnsetDisplayLabel,
                SchoolCode = "12345X",
                IsSchoolNameProvisional = true,
            },
        };

        // Placeholder display label must never be written into persistence or printed on documents,
        // and an unset/empty name clears the provisional flag.
        IReadOnlyDictionary<string, string> mapped = store.Current.ToMap();
        Assert.Equal(string.Empty, mapped[SchoolIdentityKeys.SchoolName]);
        Assert.Equal("false", mapped[SchoolIdentityKeys.SchoolNameProvisional]);

        SchoolIdentity reloaded = SchoolIdentity.FromMap(new Dictionary<string, string>(mapped)
        {
            [SchoolIdentityKeys.SchoolName] = SchoolIdentity.UnsetDisplayLabel,
            [SchoolIdentityKeys.SchoolNameProvisional] = "true",
        });
        Assert.Equal(string.Empty, reloaded.SchoolName);
        Assert.False(reloaded.IsSchoolNameProvisional);

        DocumentBrandingSnapshot unsetBranding = DocumentBrandingSnapshot.FromIdentity(reloaded);
        Assert.Equal(string.Empty, unsetBranding.SchoolName);

        var service = new SchoolIdentityService(store, new StubActorProvider(Admin), new UnusedNormalizerImpl());
        SchoolIdentity savedPlaceholder = await service.SaveAsync(new SchoolIdentitySaveCommand
        {
            Country = "المملكة المغربية",
            Ministry = "وزارة التربية الوطنية",
            Academy = "الرباط",
            Directorate = "الرباط",
            SchoolName = $"  {SchoolIdentity.UnsetDisplayLabel}  ",
            IsSchoolNameProvisional = true,
            SchoolCode = "12345X",
            DirectorName = "مدير",
            DirectorTitle = "مدير المؤسسة",
            City = "الرباط",
            Commune = "الرباط",
            FooterText = string.Empty,
            MinistryLogoBase64 = string.Empty,
            MinistryLogoScale = SchoolIdentity.DefaultScale,
            LogoBase64 = string.Empty,
            LogoScale = SchoolIdentity.DefaultScale,
            SealBase64 = string.Empty,
            SealScale = SchoolIdentity.DefaultScale,
        });

        Assert.Equal(string.Empty, savedPlaceholder.SchoolName);
        Assert.False(savedPlaceholder.IsSchoolNameProvisional);
        Assert.Equal(string.Empty, (await service.CaptureBrandingAsync()).SchoolName);

        // Non-empty provisional name persists both the name and IsSchoolNameProvisional=true.
        SchoolIdentity savedProvisional = await service.SaveAsync(new SchoolIdentitySaveCommand
        {
            Country = "المملكة المغربية",
            Ministry = "وزارة التربية الوطنية",
            Academy = "الرباط",
            Directorate = "الرباط",
            SchoolName = "اسم مؤقت للمؤسسة",
            IsSchoolNameProvisional = true,
            SchoolCode = "12345X",
            DirectorName = "مدير",
            DirectorTitle = "مدير المؤسسة",
            City = "الرباط",
            Commune = "الرباط",
            FooterText = string.Empty,
            MinistryLogoBase64 = string.Empty,
            MinistryLogoScale = SchoolIdentity.DefaultScale,
            LogoBase64 = string.Empty,
            LogoScale = SchoolIdentity.DefaultScale,
            SealBase64 = string.Empty,
            SealScale = SchoolIdentity.DefaultScale,
        });

        Assert.Equal("اسم مؤقت للمؤسسة", savedProvisional.SchoolName);
        Assert.True(savedProvisional.IsSchoolNameProvisional);
        IReadOnlyDictionary<string, string> provisionalMap = savedProvisional.ToMap();
        Assert.Equal("true", provisionalMap[SchoolIdentityKeys.SchoolNameProvisional]);
        SchoolIdentity provisionalReloaded = SchoolIdentity.FromMap(provisionalMap);
        Assert.Equal("اسم مؤقت للمؤسسة", provisionalReloaded.SchoolName);
        Assert.True(provisionalReloaded.IsSchoolNameProvisional);
    }

    [Fact]
    public async Task UpdatingOptionalDocumentNamePreservesOfficialCodeAndPreviouslyIssuedSnapshot()
    {
        var store = new InMemorySchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with
            {
                SchoolName = "الاسم المؤقت",
                IsSchoolNameProvisional = true,
                SchoolCode = "55443A",
            },
        };
        var service = new SchoolIdentityService(
            store,
            new StubActorProvider(Admin),
            new UnusedNormalizerImpl(),
            new StubRegisteredSchoolCodeProvider("55443A"));

        DocumentBrandingSnapshot issuedBeforeUpdate = await service.CaptureBrandingAsync(documentRef: "OLD-01");
        Assert.Equal("الاسم المؤقت", issuedBeforeUpdate.SchoolName);

        SchoolIdentity updated = await service.SaveAsync(new SchoolIdentitySaveCommand
        {
            Country = "المملكة المغربية",
            Ministry = "وزارة التربية الوطنية",
            Academy = "الرباط",
            Directorate = "الرباط",
            SchoolName = "ثانوية النخيل التأهيلية",
            IsSchoolNameProvisional = false,
            SchoolCode = "55443A",
            DirectorName = "مدير",
            DirectorTitle = "مدير المؤسسة",
            City = "الرباط",
            Commune = "الرباط",
            FooterText = string.Empty,
            MinistryLogoBase64 = string.Empty,
            MinistryLogoScale = SchoolIdentity.DefaultScale,
            LogoBase64 = string.Empty,
            LogoScale = SchoolIdentity.DefaultScale,
            SealBase64 = string.Empty,
            SealScale = SchoolIdentity.DefaultScale,
        });

        Assert.Equal("ثانوية النخيل التأهيلية", updated.SchoolName);
        Assert.False(updated.IsSchoolNameProvisional);
        Assert.Equal("55443A", updated.SchoolCode);
        Assert.Equal("الاسم المؤقت", issuedBeforeUpdate.SchoolName);

        DocumentBrandingSnapshot newlyCaptured = await service.CaptureBrandingAsync(documentRef: "NEW-01");
        Assert.Equal("ثانوية النخيل التأهيلية", newlyCaptured.SchoolName);
        Assert.Equal("55443A", newlyCaptured.SchoolCode);
    }

    private sealed class StubRegisteredSchoolCodeProvider(string code) : IRegisteredSchoolCodeProvider
    {
        public Task<string?> GetRegisteredSchoolCodeAsync(CancellationToken ct = default) => Task.FromResult<string?>(code);
    }
}
