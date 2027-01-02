namespace Orsetto.Core.Domain;

/// <summary>A destination and the exact text proposed for review.</summary>
/// <remarks>This value does not validate paths or grant access to them.</remarks>
public sealed record DraftProposal
{
    /// <summary>Creates a proposal without performing any file access.</summary>
    public DraftProposal(string destination, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(text);

        Destination = destination;
        Text = text;
    }

    /// <summary>Gets the proposed destination, exactly as supplied.</summary>
    public string Destination { get; }

    /// <summary>Gets the proposed text, exactly as supplied.</summary>
    public string Text { get; }
}
