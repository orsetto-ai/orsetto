namespace Orsetto.Desktop.Hosting;

/// <summary>Category-only failure; service exceptions may contain private paths or provider text.</summary>
public sealed class DesktopHostException(DesktopHostFailure failure)
    : Exception($"Desktop host failure: {failure}.")
{
    public DesktopHostFailure Failure { get; } = failure;
}
