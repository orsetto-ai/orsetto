using Orsetto.Core.Domain;

namespace Orsetto.Core.Application;

/// <summary>An in-memory decision on one exact proposal.</summary>
/// <remarks>
/// A decision is not a permission grant or authorization to write. These
/// immutable values do not enforce single-use or coordinate concurrent reviews.
/// A recovered proposal must be presented as a new pending review.
/// </remarks>
public sealed class DraftReview
{
    private DraftReview(DraftProposal proposal, DraftReviewDecision decision)
    {
        Proposal = proposal;
        Decision = decision;
    }

    /// <summary>Gets the proposal this review concerns.</summary>
    public DraftProposal Proposal { get; }

    /// <summary>Gets the current in-memory decision.</summary>
    public DraftReviewDecision Decision { get; }

    /// <summary>Starts a pending review, including when a proposal is recovered.</summary>
    public static DraftReview Start(DraftProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        return new DraftReview(proposal, DraftReviewDecision.Pending);
    }

    /// <summary>Records an explicit approval of the current proposal.</summary>
    public DraftReview Approve() => Decide(DraftReviewDecision.Approved);

    /// <summary>Records an explicit decline of the current proposal.</summary>
    public DraftReview Decline() => Decide(DraftReviewDecision.Declined);

    /// <summary>Starts a fresh pending review for a replacement proposal.</summary>
    public DraftReview Replace(DraftProposal proposal) => Start(proposal);

    private DraftReview Decide(DraftReviewDecision decision)
    {
        if (Decision != DraftReviewDecision.Pending)
        {
            throw new InvalidOperationException("The review has already been decided.");
        }

        return new DraftReview(Proposal, decision);
    }
}
