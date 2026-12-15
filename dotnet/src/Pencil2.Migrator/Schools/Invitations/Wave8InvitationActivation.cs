using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>
/// Wave-8 destination for one invitation activation attempt: the school the
/// normalized login code resolved to, its already-verified school-database
/// factory, and the operator attestation that the school database holds no
/// school records yet. The resolver that produces this record is the
/// restricted destination component (see the wave-8 coordinator patch list):
/// it must never accept a client-supplied connection string, database name
/// or tenant id, and it must verify the physical database identity before
/// handing out a factory.
/// </summary>
public sealed record Wave8InvitationDestination(
    Guid TenantId,
    string LoginCodeNormalized,
    IDbContextFactory<Pencil2DbContext> SchoolFactory,
    bool SchoolDatabaseVerifiedEmpty,
    SchoolDatabaseEmptinessProof? EmptinessProof = null);

/// <summary>
/// Resolves a normalized login code to a <see cref="Wave8InvitationDestination"/>
/// for the invitation flow only. Unlike the ordinary tenant router this
/// resolution deliberately does <b>not</b> require the tenant to be
/// <c>Active</c> (it is normally <c>AwaitingActivation</c>); it still fails
/// closed (<c>null</c>) for unknown codes and for any destination whose
/// physical identity does not match the registry tenant.
/// </summary>
public interface IWave8InvitationDestinationResolver
{
    Task<Wave8InvitationDestination?> ResolveAsync(string normalizedLoginCode, CancellationToken ct);
}

/// <summary>
/// Wave-8 backend surface between the HTTP invitation endpoints and the
/// registry store. Identical in shape to the server-side
/// <c>IInvitationActivationPort</c> (Contracts DTOs in, Contracts DTOs out,
/// <c>null</c> means uniformly invalid) so the coordinator can bind either
/// implementation behind the same registration.
/// </summary>
public interface IWave8InvitationActivationBackend
{
    Task<InvitationPreviewResponse?> PreviewAsync(
        string normalizedLoginCode, string invitationToken, CancellationToken ct);

    Task<InvitationActivationResponse?> ActivateAsync(
        string normalizedLoginCode, InvitationActivationRequest request, CancellationToken ct);
}

/// <summary>
/// Thin wave-8 wrapper over the existing <see cref="RegistryInvitationStore"/>
/// and <see cref="FirstDirectorActivationService"/> (neither is modified):
/// it resolves the tenant through the restricted destination resolver,
/// delegates preview to the store and activation to the service, and maps
/// the service outcome onto the wire response. A completed activation and a
/// same-operation resume both map to the stable
/// <see cref="InvitationTenantStatuses.Active"/> receipt carrying the same
/// user id; every rejection maps to <c>null</c> (the HTTP layer answers the
/// uniform 401) and never touches the stored account.
/// </summary>
public sealed class Wave8InvitationActivationBackend : IWave8InvitationActivationBackend
{
    internal const string DefaultActor = "invitation-activation";
    internal const string DefaultReason = FirstDirectorActivationService.ActivatedReason;

    private readonly RegistryInvitationStore _store;
    private readonly IWave8InvitationDestinationResolver _resolver;
    private readonly PasswordHasher _hasher;
    private readonly TimeProvider _clock;
    private readonly SchoolDatabaseEmptinessProofAuthority _proofAuthority;
    private readonly string _actor;
    private readonly string _reason;

    public Wave8InvitationActivationBackend(
        RegistryInvitationStore store,
        IWave8InvitationDestinationResolver resolver,
        PasswordHasher hasher,
        TimeProvider clock,
        string? actor = null,
        string? reason = null,
        SchoolDatabaseEmptinessProofAuthority? proofAuthority = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _proofAuthority = proofAuthority ?? SchoolDatabaseEmptinessProofAuthority.ProcessDefault;
        _actor = RequireReference(actor ?? DefaultActor, nameof(actor));
        _reason = RequireReference(reason ?? DefaultReason, nameof(reason));
    }

    public async Task<InvitationPreviewResponse?> PreviewAsync(
        string normalizedLoginCode, string invitationToken, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedLoginCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(invitationToken);

        Wave8InvitationDestination? destination =
            await _resolver.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
        if (destination is null)
        {
            return null;
        }

        RegistryInvitationPreviewResult preview = await _store.TryPreviewAsync(
            destination.TenantId, invitationToken, _clock.GetUtcNow().ToUniversalTime(), ct)
            .ConfigureAwait(false);
        return preview.IsValid && preview.Preview is not null
            ? new InvitationPreviewResponse(
                preview.Preview.TenantId,
                preview.Preview.LoginCodeNormalized,
                preview.Preview.SchoolDisplayName,
                preview.Preview.InvitationId,
                preview.Preview.ExpiresAtUtc)
            : null;
    }

    public async Task<InvitationActivationResponse?> ActivateAsync(
        string normalizedLoginCode, InvitationActivationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedLoginCode);

        Wave8InvitationDestination? destination =
            await _resolver.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
        if (destination is null)
        {
            return null;
        }

        var service = new FirstDirectorActivationService(
            _store, destination.SchoolFactory, _hasher, _clock, proofAuthority: _proofAuthority);
        FirstDirectorActivationResult result;
        try
        {
            result = await service.ActivateAsync(new FirstDirectorActivationRequest(
                TenantId: destination.TenantId,
                InvitationToken: request.InvitationToken,
                OperationId: request.OperationId,
                UserName: request.UserName,
                FullName: request.FullName,
                Email: request.Email,
                NewPassword: request.NewPassword,
                Actor: _actor,
                Reason: _reason,
                SchoolDatabaseVerifiedEmpty: destination.SchoolDatabaseVerifiedEmpty,
                EmptinessProof: destination.EmptinessProof,
                DocumentSchoolName: request.DocumentSchoolName), ct)
                .ConfigureAwait(false);
        }
        catch (ArgumentException)
        {
            // Malformed wire input (blank identifiers, over-long operation
            // id, short password): uniformly invalid, never a 500 oracle.
            return null;
        }

        return result.Outcome == FirstDirectorActivationOutcome.Rejected
            ? null
            : new InvitationActivationResponse(
                result.TenantId,
                destination.LoginCodeNormalized,
                InvitationTenantStatuses.Active,
                result.UserId ?? throw new InvalidOperationException(
                    "A successful activation must carry the created user id."),
                result.UserName ?? throw new InvalidOperationException(
                    "A successful activation must carry the created user name."));
    }

    private static string RequireReference(string? value, string paramName)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > 256 || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("A non-empty audit reference within the allowed length is required.", paramName);
        }

        return trimmed;
    }
}
