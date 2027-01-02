using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Orsetto.Desktop.Hosting;

internal static class DesktopHostComposition
{
    public static IHost Build()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings
        {
            ApplicationName = "Orsetto",
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Configuration.AddInMemoryCollection(
            [new KeyValuePair<string, string?>("Logging:LogLevel:Default", nameof(LogLevel.Information))]);
        builder.Logging
            .AddConfiguration(builder.Configuration.GetSection("Logging"))
            .AddDebug()
            // Framework service exceptions may contain private paths or provider text.
            .AddFilter("Microsoft", LogLevel.None);
        builder.Services.AddSingleton<IHostLifetime, AvaloniaOwnedLifetime>();
        return builder.Build();
    }

    private sealed class AvaloniaOwnedLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
