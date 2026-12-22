using Sankrav.Identity.Client;
using Sankrav.Identity.Contracts;

namespace Sankrav.Garage.Infrastructure.Identity;

/// <summary>
/// The registration that Sankrav Identity's Publisher assigned to this server. It can be missing at startup and change
/// later, so look it up on every call. A missing registration fails like an unreachable provider, which callers retry.
/// </summary>
internal sealed class AssignedAccount(IdentityRuntime runtime) : IProductIdentityClient, IInvitationClient
{
    private IdentityRuntimeConnection? _signedIn;
    private long _reported;

    /// <summary>Null until Publisher activates exactly one Garage registration.</summary>
    internal IdentityRuntimeConnection? Current =>
        runtime.Active.Where(c => c.Product == "garage" && c.ClientId.StartsWith("garage-web-", StringComparison.Ordinal))
            .Take(2).ToArray() is [var only] ? only : null;

    private IdentityRuntimeConnection Required => Current ?? throw new IdentityClientException("unavailable");

    /// <summary>Publisher opens a registration fully only after a real sign-in worked. The worker sends the report.</summary>
    internal void SignedIn()
    {
        if (Current is { } connection && connection.Generation != Interlocked.Read(ref _reported))
        {
            Volatile.Write(ref _signedIn, connection);
        }
    }

    internal async Task ReportAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _signedIn) is not { } connection)
        {
            return;
        }

        try
        {
            await runtime.ReportSmokeAsync(connection, true, ct);
            Interlocked.Exchange(ref _reported, connection.Generation);
        }
        catch (IdentityClientException ex) when (ex.Code == "stale_evidence")
        {
            // The registration changed after this sign-in. The next sign-in proves the new one.
        }

        Interlocked.CompareExchange(ref _signedIn, null, connection);
    }

    public Task<StatusCheck> CheckAsync(StatusRequest request, CancellationToken cancellationToken) =>
        Required.ProductClient.CheckAsync(request, cancellationToken);

    public Task<Receipt> SignalAsync(Signal request, CancellationToken cancellationToken) =>
        Required.ProductClient.SignalAsync(request, cancellationToken);

    public Task<Receipt> TerminateAsync(Binding request, CancellationToken cancellationToken) =>
        Required.ProductClient.TerminateAsync(request, cancellationToken);

    public Task<Snapshot> ReadSnapshotAsync(SnapshotRequest request, CancellationToken cancellationToken) =>
        Required.ProductClient.ReadSnapshotAsync(request, cancellationToken);

    public Task ApplyReceiptAsync(ApplicationReceipt request, CancellationToken cancellationToken) =>
        Required.ProductClient.ApplyReceiptAsync(request, cancellationToken);

    public Task<InvitationStatus> RegisterAsync(RegisterInvitation request, CancellationToken ct) =>
        Required.Invitations.RegisterAsync(request, ct);

    public Task<InvitationStatus> CancelOfferAsync(InvitationReference offer, CancellationToken ct) =>
        Required.Invitations.CancelOfferAsync(offer, ct);

    public Task<InvitationStatus> CancelAsync(InvitationLookup request, CancellationToken ct) =>
        Required.Invitations.CancelAsync(request, ct);

    public Task<InvitationStatus> StatusAsync(InvitationLookup request, CancellationToken ct) =>
        Required.Invitations.StatusAsync(request, ct);

    public Task<InvitationEvidence> ResolveAsync(ResolveInvitation request, CancellationToken ct) =>
        Required.Invitations.ResolveAsync(request, ct);
}
