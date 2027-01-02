using System;
using System.Globalization;
using System.Resources;

namespace Orsetto.Desktop;

public sealed class MainWindowViewModel
{
    private static readonly ResourceManager Messages = new(
        "Orsetto.Desktop.Resources.Preview", typeof(MainWindowViewModel).Assembly);

    public string WindowTitle { get; } = Message(nameof(WindowTitle));
    public string Heading { get; } = Message(nameof(Heading));
    public string LocalCapabilities { get; } = Message(nameof(LocalCapabilities));
    public string CloudFallback { get; } = Message(nameof(CloudFallback));

    private static string Message(string key) =>
        Messages.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new InvalidOperationException($"Missing preview resource: {key}");
}
