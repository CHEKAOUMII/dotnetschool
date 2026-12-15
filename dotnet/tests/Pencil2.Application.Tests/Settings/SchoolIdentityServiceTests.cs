using System.Buffers.Binary;
using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

public sealed class SchoolIdentityServiceTests
{
    private static readonly ActorContext Admin = new(1, "collegial", new HashSet<string> { Roles.Directeur }, "directeur");
    private static readonly ActorContext Principal = new(2, "collegial", new HashSet<string> { Roles.Directeur }, "directeur2");
    private static readonly ActorContext Teacher = new(3, "collegial", new HashSet<string> { Roles.Specialiste }, "specialiste");

    private sealed class InMemorySchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;
        public int SaveCount { get; private set; }
        public bool FailNextSave { get; set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            if (FailNextSave)
            {
                throw new InvalidOperationException("Simulated storage failure");
            }

            Current = identity;
            SaveCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeNormalizer(Func<byte[], SchoolIdentityImageResult> handler) : ISchoolIdentityImageNormalizer
    {
        public SchoolIdentityImageResult ValidateAndNormalizeToPng(ReadOnlySpan<byte> rawBytes) =>
            handler(rawBytes.ToArray());
    }

    private static readonly ISchoolIdentityImageNormalizer UnusedNormalizer = new FakeNormalizer(
        _ => throw new InvalidOperationException("This scenario does not replace an image."));

    internal static byte[] CreateMinimalPngHeaderBytes(int width = 120, int height = 80)
    {
        byte[] bytes =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D,
            (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0, 0, 0, 0,
            0, 0, 0, 0,
            8, 6, 0, 0, 0,
            0, 0, 0, 0,
            0, 0, 0, 0,
            (byte)'I', (byte)'E', (byte)'N', (byte)'D',
            0xAE, 0x42, 0x60, 0x82,
        ];
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        return bytes;
    }

    internal static byte[] CreateMinimalJpegHeaderBytes(int width = 200, int height = 100)
    {
        byte[] bytes =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x06, 0x4A, 0x46, 0x49, 0x46,
            0xFF, 0xC0, 0x00, 0x0B, 0x08,
            0, 0,
            0, 0,
            0x03, 0x01, 0x11, 0x00,
            0xFF, 0xD9,
        ];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(15, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(17, 2), (ushort)width);
        return bytes;
    }

    [Fact]
    public void InspectorAcceptsValidPngAndJpegBoundsAndRejectsOversizedOrMalformedAssets()
    {
        byte[] png = CreateMinimalPngHeaderBytes(320, 180);
        SchoolIdentityImageInspection pngResult = SchoolIdentityImageInspector.Inspect(png);
        Assert.True(pngResult.IsValid);
        Assert.Equal("PNG", pngResult.Format);
        Assert.Equal(320, pngResult.Width);
        Assert.Equal(180, pngResult.Height);

        byte[] jpeg = CreateMinimalJpegHeaderBytes(640, 480);
        SchoolIdentityImageInspection jpegResult = SchoolIdentityImageInspector.Inspect(jpeg);
        Assert.True(jpegResult.IsValid);
        Assert.Equal("JPEG", jpegResult.Format);
        Assert.Equal(640, jpegResult.Width);
        Assert.Equal(480, jpegResult.Height);

        byte[] oversizedPng = CreateMinimalPngHeaderBytes(4097, 100);
        SchoolIdentityImageInspection oversizedResult = SchoolIdentityImageInspector.Inspect(oversizedPng);
        Assert.False(oversizedResult.IsValid);
        Assert.Contains("4096", oversizedResult.ErrorMessage, StringComparison.Ordinal);

        byte[] oversizedJpeg = CreateMinimalJpegHeaderBytes(100, 4097);
        Assert.False(SchoolIdentityImageInspector.Inspect(oversizedJpeg).IsValid);

        byte[] over2MiB = new byte[SchoolIdentityImageInspector.MaxFileBytes + 1];
        Array.Copy(png, over2MiB, png.Length);
        SchoolIdentityImageInspection sizeResult = SchoolIdentityImageInspector.Inspect(over2MiB);
        Assert.False(sizeResult.IsValid);
        Assert.Contains("2", sizeResult.ErrorMessage, StringComparison.Ordinal);

        Assert.False(SchoolIdentityImageInspector.Inspect([1, 2, 3, 4]).IsValid);
        Assert.False(SchoolIdentityImageInspector.TryDecodeBase64("not-base64!!!", out _));

        string dataUri = "data:image/png;base64," + Convert.ToBase64String(png);
        Assert.True(SchoolIdentityImageInspector.TryDecodeBase64(dataUri, out byte[] decodedFromUri));
        Assert.Equal(png, decodedFromUri);
    }

    [Fact]
    public void SchoolIdentityMapRoundTripPreservesIndependentLogosScalesAndLegacySignature()
    {
        string ministryBase64 = Convert.ToBase64String(CreateMinimalPngHeaderBytes(64, 64));
        string institutionBase64 = Convert.ToBase64String(CreateMinimalPngHeaderBytes(96, 48));
        string sealBase64 = Convert.ToBase64String(CreateMinimalPngHeaderBytes(72, 72));
        string legacySignature = Convert.ToBase64String(CreateMinimalPngHeaderBytes(120, 40));

        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SchoolIdentityKeys.Country] = "المملكة المغربية",
            [SchoolIdentityKeys.Ministry] = "وزارة التربية الوطنية",
            [SchoolIdentityKeys.SchoolName] = "ثانوية الفارابي",
            [SchoolIdentityKeys.SchoolYear] = "2024/2025",
            [SchoolIdentityKeys.MinistryLogoBase64] = ministryBase64,
            [SchoolIdentityKeys.MinistryLogoScale] = "400",
            [SchoolIdentityKeys.LogoBase64] = institutionBase64,
            [SchoolIdentityKeys.LogoScale] = "85",
            [SchoolIdentityKeys.SealBase64] = sealBase64,
            [SchoolIdentityKeys.SealScale] = "110",
            [SchoolIdentityKeys.SignatureBase64] = legacySignature,
            [SchoolIdentityKeys.SignatureScale] = "75",
        };

        SchoolIdentity loaded = SchoolIdentity.FromMap(map);
        Assert.Equal(ministryBase64, loaded.MinistryLogoBase64);
        Assert.Equal(400, loaded.MinistryLogoScale);
        Assert.Equal(institutionBase64, loaded.LogoBase64);
        Assert.Equal(85, loaded.LogoScale);
        Assert.Equal(sealBase64, loaded.SealBase64);
        Assert.Equal(110, loaded.SealScale);
        Assert.Equal(legacySignature, loaded.SignatureBase64);
        Assert.Equal(75, loaded.SignatureScale);

        IReadOnlyDictionary<string, string> serialized = loaded.ToMap();
        Assert.Equal(ministryBase64, serialized[SchoolIdentityKeys.MinistryLogoBase64]);
        Assert.Equal("400", serialized[SchoolIdentityKeys.MinistryLogoScale]);
        Assert.Equal(institutionBase64, serialized[SchoolIdentityKeys.LogoBase64]);
        Assert.Equal(legacySignature, serialized[SchoolIdentityKeys.SignatureBase64]);

        // Missing keys fall back cleanly to defaults
        SchoolIdentity sparse = SchoolIdentity.FromMap(new Dictionary<string, string>
        {
            [SchoolIdentityKeys.LogoBase64] = institutionBase64,
        });
        Assert.Equal(string.Empty, sparse.MinistryLogoBase64);
        Assert.Equal(institutionBase64, sparse.LogoBase64);
        Assert.Equal(100, sparse.MinistryLogoScale);
        Assert.Equal(100, sparse.LogoScale);
        Assert.Equal(100, sparse.SealScale);
        Assert.Equal(30, SchoolIdentity.ClampScale(5));
        Assert.Equal(250, SchoolIdentity.ClampScale(999));
        Assert.Equal(100, SchoolIdentity.ClampScale(0));
    }

    [Fact]
    public async Task SaveEnforcesSchoolSettingsWriteAndAllowsDirecteur()
    {
        var store = new InMemorySchoolIdentityStore();
        var teacherService = new SchoolIdentityService(store, new StubActorProvider(Teacher), UnusedNormalizer);

        var command = new SchoolIdentitySaveCommand
        {
            Country = "البلد",
            Ministry = "الوزارة",
            Academy = "الأكاديمية",
            Directorate = "المديرية",
            SchoolName = "المؤسسة",
            SchoolCode = "C1",
            DirectorName = "المدير",
            DirectorTitle = "مدير",
            City = "فاس",
            Commune = "فاس",
            FooterText = "تذييل",
            MinistryLogoBase64 = "",
            MinistryLogoScale = 100,
            LogoBase64 = "",
            LogoScale = 100,
            SealBase64 = "",
            SealScale = 100,
        };

        await Assert.ThrowsAsync<AuthorizationException>(() => teacherService.SaveAsync(command));
        Assert.Equal(0, store.SaveCount);

        var principalService = new SchoolIdentityService(store, new StubActorProvider(Principal), UnusedNormalizer);
        SchoolIdentity saved = await principalService.SaveAsync(command);
        Assert.Equal("المؤسسة", saved.SchoolName);
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public async Task FailedValidationOrSaveNeverOverwritesPriorIdentityAndPreservesLegacySignature()
    {
        string oldMinistry = Convert.ToBase64String(CreateMinimalPngHeaderBytes(50, 50));
        string oldLogo = Convert.ToBase64String(CreateMinimalPngHeaderBytes(60, 60));
        string oldSeal = Convert.ToBase64String(CreateMinimalPngHeaderBytes(70, 70));
        string legacySig = Convert.ToBase64String(CreateMinimalPngHeaderBytes(80, 30));

        SchoolIdentity initial = SchoolIdentity.Defaults with
        {
            SchoolName = "المؤسسة الأصلية",
            SchoolYear = "2023/2024",
            MinistryLogoBase64 = oldMinistry,
            MinistryLogoScale = 120,
            LogoBase64 = oldLogo,
            LogoScale = 90,
            SealBase64 = oldSeal,
            SealScale = 110,
            SignatureBase64 = legacySig,
            SignatureScale = 85,
        };

        var store = new InMemorySchoolIdentityStore { Current = initial };
        var normalizer = new FakeNormalizer(_ => new SchoolIdentityImageResult(
            false, string.Empty, [], 0, 0, "ملف الصورة تالف."));
        var service = new SchoolIdentityService(store, new StubActorProvider(Admin), normalizer);

        var badCommand = new SchoolIdentitySaveCommand
        {
            Country = "جديد",
            Ministry = "جديد",
            Academy = "جديد",
            Directorate = "جديد",
            SchoolName = "المؤسسة المعدلة",
            SchoolCode = "999",
            DirectorName = "اسم",
            DirectorTitle = "صفة",
            City = "المدينة",
            Commune = "الجماعة",
            FooterText = "تذييل",
            MinistryLogoBase64 = Convert.ToBase64String(CreateMinimalPngHeaderBytes(51, 50)),
            MinistryLogoScale = 140,
            LogoBase64 = oldLogo,
            LogoScale = 80,
            SealBase64 = oldSeal,
            SealScale = 95,
        };

        ApplicationValidationException validationError =
            await Assert.ThrowsAsync<ApplicationValidationException>(() => service.SaveAsync(badCommand));
        Assert.Equal("INVALID_SCHOOL_IDENTITY_IMAGE", validationError.Code);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(initial, store.Current);

        // Now use passing normalizer and save changes while keeping Signature and SchoolYear untouched.
        var passingNormalizer = new FakeNormalizer(bytes => new SchoolIdentityImageResult(
            true, Convert.ToBase64String(bytes), bytes, 50, 50, null));
        var validService = new SchoolIdentityService(store, new StubActorProvider(Admin), passingNormalizer);

        string newMinistry = Convert.ToBase64String(CreateMinimalPngHeaderBytes(64, 64));
        var updateMinistryOnly = new SchoolIdentitySaveCommand
        {
            Country = initial.Country,
            Ministry = initial.Ministry,
            Academy = initial.Academy,
            Directorate = initial.Directorate,
            SchoolName = "ثانوية التميز",
            SchoolCode = initial.SchoolCode,
            DirectorName = initial.DirectorName,
            DirectorTitle = initial.DirectorTitle,
            City = initial.City,
            Commune = initial.Commune,
            FooterText = initial.FooterText,
            MinistryLogoBase64 = newMinistry,
            MinistryLogoScale = 150,
            LogoBase64 = oldLogo,
            LogoScale = 90,
            SealBase64 = oldSeal,
            SealScale = 110,
        };

        store.FailNextSave = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => validService.SaveAsync(updateMinistryOnly));
        Assert.Equal(initial, store.Current);
        Assert.Equal(0, store.SaveCount);
        store.FailNextSave = false;
        SchoolIdentity saved = await validService.SaveAsync(updateMinistryOnly);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(newMinistry, saved.MinistryLogoBase64);
        Assert.Equal(150, saved.MinistryLogoScale);
        Assert.Equal(oldLogo, saved.LogoBase64);
        Assert.Equal(oldSeal, saved.SealBase64);
        Assert.Equal(legacySig, saved.SignatureBase64);
        Assert.Equal(85, saved.SignatureScale);
        Assert.Equal("2023/2024", saved.SchoolYear);
    }

    private sealed class StubRegisteredSchoolCodeProvider(string? registeredSchoolCode) : IRegisteredSchoolCodeProvider
    {
        public Task<string?> GetRegisteredSchoolCodeAsync(CancellationToken ct = default) =>
            Task.FromResult(registeredSchoolCode);
    }

    private static SchoolIdentitySaveCommand CommandWithCode(string schoolCode, string schoolName)
    {
        SchoolIdentity current = SchoolIdentity.Defaults;
        return new SchoolIdentitySaveCommand
        {
            Country = current.Country,
            Ministry = current.Ministry,
            Academy = current.Academy,
            Directorate = current.Directorate,
            SchoolName = schoolName,
            SchoolCode = schoolCode,
            DirectorName = current.DirectorName,
            DirectorTitle = current.DirectorTitle,
            City = current.City,
            Commune = current.Commune,
            FooterText = current.FooterText,
            MinistryLogoBase64 = string.Empty,
            MinistryLogoScale = 100,
            LogoBase64 = string.Empty,
            LogoScale = 100,
            SealBase64 = string.Empty,
            SealScale = 100,
        };
    }

    [Theory]
    [InlineData("CODE-A")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RegisteredSchoolCodeChangeOrRemovalIsRefusedAndStoreIsUntouched(string submittedCode)
    {
        SchoolIdentity initial = SchoolIdentity.Defaults with
        {
            SchoolName = "مدرسة مسجلة",
            SchoolCode = "CODE-B",
        };
        var store = new InMemorySchoolIdentityStore { Current = initial };
        var service = new SchoolIdentityService(
            store,
            new StubActorProvider(Admin),
            UnusedNormalizer,
            new StubRegisteredSchoolCodeProvider("CODE-B"));

        ApplicationValidationException refusal = await Assert.ThrowsAsync<ApplicationValidationException>(
            () => service.SaveAsync(CommandWithCode(submittedCode, "اسم جديد")));

        Assert.Equal(SchoolIdentityService.RegisteredSchoolCodeErrorCode, refusal.Code);
        Assert.Equal(0, store.SaveCount);
        Assert.Equal(initial, store.Current);
    }

    [Fact]
    public async Task RegisteredSchoolCodeAllowsUnrelatedEditsAndStoresCanonicalCode()
    {
        SchoolIdentity initial = SchoolIdentity.Defaults with
        {
            SchoolName = "مدرسة مسجلة",
            SchoolCode = "CODE-B",
        };
        var store = new InMemorySchoolIdentityStore { Current = initial };
        var service = new SchoolIdentityService(
            store,
            new StubActorProvider(Admin),
            UnusedNormalizer,
            new StubRegisteredSchoolCodeProvider("CODE-B"));

        SchoolIdentity saved = await service.SaveAsync(CommandWithCode(" code-b ", "مدرسة محدثة"));

        Assert.Equal(1, store.SaveCount);
        Assert.Equal("مدرسة محدثة", saved.SchoolName);
        Assert.Equal("CODE-B", saved.SchoolCode);
        Assert.Equal(saved, store.Current);
    }

    [Fact]
    public async Task WithoutRegisteredSchoolCodeProviderCodeEditsKeepSingleSchoolBehaviour()
    {
        var store = new InMemorySchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with { SchoolCode = "OLD-1" },
        };
        var service = new SchoolIdentityService(store, new StubActorProvider(Admin), UnusedNormalizer);

        SchoolIdentity saved = await service.SaveAsync(CommandWithCode("NEW-2", "مدرسة"));

        Assert.Equal(1, store.SaveCount);
        Assert.Equal("NEW-2", saved.SchoolCode);
    }

    [Fact]
    public async Task CaptureBrandingCreatesImmutableSnapshotWithDocumentSchoolYear()
    {
        string ministry = Convert.ToBase64String(CreateMinimalPngHeaderBytes(80, 80));
        string seal = Convert.ToBase64String(CreateMinimalPngHeaderBytes(72, 72));
        var store = new InMemorySchoolIdentityStore
        {
            Current = SchoolIdentity.Defaults with
            {
                SchoolName = "ثانوية الحسن الثاني",
                SchoolYear = "2026/2027",
                MinistryLogoBase64 = ministry,
                MinistryLogoScale = 125,
                SealBase64 = seal,
                SealScale = 90,
            },
        };
        var service = new SchoolIdentityService(store, new StubActorProvider(Admin), UnusedNormalizer);

        DocumentBrandingSnapshot snapshot = await service.CaptureBrandingAsync(
            documentSchoolYear: "2022/2023",
            showSeal: false,
            documentRef: "DOC-01");

        // Mutate stored identity after capture; prior snapshot must remain completely stable.
        store.Current = SchoolIdentity.Defaults with
        {
            SchoolName = "ثانوية أخرى",
            SchoolYear = "2030/2031",
            MinistryLogoBase64 = string.Empty,
            SealBase64 = string.Empty,
        };

        Assert.Equal("ثانوية الحسن الثاني", snapshot.SchoolName);
        Assert.Equal("2022/2023", snapshot.DocumentSchoolYear);
        Assert.Equal("DOC-01", snapshot.DocumentRef);
        Assert.False(snapshot.ShowSeal);
        Assert.True(snapshot.HasMinistryLogo);
        Assert.True(snapshot.HasSeal);
        Assert.False(snapshot.HasInstitutionLogo);
        Assert.Equal(100, DocumentBrandingSnapshot.ResolvePixelSize(80, 125));

        DocumentBrandingSnapshot toggled = snapshot.WithSeal(true);
        Assert.False(snapshot.ShowSeal);
        Assert.True(toggled.ShowSeal);
        Assert.Equal("ثانوية الحسن الثاني", toggled.SchoolName);
    }
}
