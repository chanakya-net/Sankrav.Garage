using Sankrav.Garage.Application.Features.Approvals.Abstractions;
using Sankrav.Garage.Application.Features.Work.Abstractions;

namespace Sankrav.Garage.Application.Abstractions.Approvals;

public enum ApprovalPageKind
{
    Unavailable = 1,
    Replaced = 2,
    Identity = 3,
    Decide = 4,
    Confirm = 5,
    Answered = 6,
    Locked = 7,
    StaffBrowser = 8,
}

/// <summary>
/// One server-rendered approval page. The page carries no script; every step is a plain form post.
/// Draft holds the customer's choices between the decide and confirm steps.
/// </summary>
public sealed record ApprovalPageModel(
    ApprovalPageKind Kind,
    string Token,
    string Language,
    string? WorkshopName = null,
    PublicApprovalView? View = null,
    IReadOnlyList<ItemDecisionInput>? Draft = null,
    string? Comment = null,
    string? ErrorKey = null)
{
    public override string ToString() => nameof(ApprovalPageModel);
}

public interface IApprovalPageRenderer
{
    string Render(ApprovalPageModel model);
}
