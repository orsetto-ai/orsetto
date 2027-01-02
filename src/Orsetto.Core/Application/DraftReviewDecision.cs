namespace Orsetto.Core.Application;

/// <summary>The in-memory decision on an exact draft proposal.</summary>
public enum DraftReviewDecision
{
    /// <summary>No decision has been made.</summary>
    Pending,

    /// <summary>The proposal was explicitly approved.</summary>
    Approved,

    /// <summary>The proposal was explicitly declined.</summary>
    Declined
}
