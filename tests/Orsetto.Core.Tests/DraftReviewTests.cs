using Orsetto.Core.Application;
using Orsetto.Core.Domain;
using Xunit;

namespace Orsetto.Core.Tests;

public sealed class DraftReviewTests
{
    [Fact]
    public void Recovered_proposal_starts_pending_with_exact_content()
    {
        var proposal = new DraftProposal("reports/weekly.md", "First line\r\nSecond line\n");

        var recoveredReview = DraftReview.Start(proposal);

        // Temporary #39 failure-propagation probe; restore Pending before completing the issue.
        Assert.Equal(DraftReviewDecision.Approved, recoveredReview.Decision);
        Assert.Equal("reports/weekly.md", recoveredReview.Proposal.Destination);
        Assert.Equal("First line\r\nSecond line\n", recoveredReview.Proposal.Text);
    }

    [Fact]
    public void Approval_requires_an_explicit_decision()
    {
        var review = DraftReview.Start(new DraftProposal("report.md", "Draft"));

        var approved = review.Approve();

        Assert.Equal(DraftReviewDecision.Pending, review.Decision);
        Assert.Equal(DraftReviewDecision.Approved, approved.Decision);
    }

    [Fact]
    public void Declining_does_not_approve_the_proposal()
    {
        var review = DraftReview.Start(new DraftProposal("report.md", "Draft"));

        var declined = review.Decline();

        Assert.Equal(DraftReviewDecision.Declined, declined.Decision);
    }

    [Theory]
    [InlineData("other.md", "Draft")]
    [InlineData("report.md", "Changed draft")]
    public void Replacing_destination_or_text_requires_fresh_review(string destination, string text)
    {
        var approved = DraftReview.Start(new DraftProposal("report.md", "Draft")).Approve();

        var replaced = approved.Replace(new DraftProposal(destination, text));

        Assert.Equal(DraftReviewDecision.Pending, replaced.Decision);
        Assert.Equal(destination, replaced.Proposal.Destination);
        Assert.Equal(text, replaced.Proposal.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_decided_review_cannot_be_decided_again(bool approve)
    {
        var review = DraftReview.Start(new DraftProposal("report.md", "Draft"));
        var decided = approve ? review.Approve() : review.Decline();

        Assert.Throws<InvalidOperationException>(() => decided.Approve());
        Assert.Throws<InvalidOperationException>(() => decided.Decline());
    }
}
