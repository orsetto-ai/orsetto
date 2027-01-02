namespace Desktop;

internal sealed class TargetExistsException : Exception { }

internal enum ReportOperation { Create }
internal enum TargetState { Absent, Exists, Unverified }

internal sealed record Proposal(Guid Run, string Agent, string Project, Guid Selection, ReportOperation Operation,
    string Destination, string Content, TargetState Target)
{
    internal const string FixtureAgent = "Orsetto / WeeklyReport";

    internal static Proposal For(DraftRun run, ReportGrant grant, TargetState target)
    {
        if (run.Last != RunEvent.Pending || run.Draft is null || run.Destination != grant.Destination)
            throw new InvalidTransitionException();
        return new(run.Id, FixtureAgent, grant.Project, grant.SelectionId, ReportOperation.Create,
            run.Destination, run.Draft, target);
    }
}

// Created only on an explicit click. A rejected attempt also consumes it.
internal sealed class ExactApproval(Proposal preview, ReportGrant selection)
{
    private int consumed;

    internal Proposal Requested => preview;

    internal ReportGrant Consume(Proposal requested, DraftRun current)
    {
        if (Interlocked.Exchange(ref consumed, 1) != 0 || requested != preview ||
            requested != Proposal.For(current, selection, TargetState.Absent))
            throw new InvalidTransitionException();

        return selection;
    }
}

internal enum WritePoint { BeforeCreate, Created, Flushed, Saved, Receipt }

// Test observation only. Never consulted by recovery.
internal sealed class RecordingWriter(Action<WritePoint>? observe = null)
{
    internal int Count { get; private set; }
    internal Proposal? Last { get; private set; }

    internal void Checkpoint(WritePoint point) => observe?.Invoke(point);

    internal void Created(Proposal proposal)
    {
        Last = proposal;
        Count++;
        Checkpoint(WritePoint.Created);
    }
}
