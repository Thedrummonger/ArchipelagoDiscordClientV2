using Archipelago.WebTracker;
using Archipelago.WebTracker.Hosting;
using ArchipelagoDiscordClientLegacy.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using static ArchipelagoDiscordClientLegacy.Data.DiscordBotData;

namespace ArchipelagoDiscordClientLegacy.Hosting;

/// <summary>Runs the tracker for the bot and releases its resources when the owning application stops it.</summary>
public sealed class BotWebTracker : IAsyncDisposable
{
    private readonly TrackerRegistry registry;
    private readonly BotTrackerProvider provider;
    private readonly WebApplication app;
    private readonly CancellationTokenSource stopping = new();
    private Task? synchronize;
    private bool disposed;
    public IReadOnlyCollection<string> Addresses => app.Urls.ToArray();

    public BotWebTracker(DiscordBot bot)
    {
        var settings = bot.appSettings.WebTracker ?? new WebTrackerSettings();
        var history = Path.IsPathRooted(settings.HistoryDirectory) ? settings.HistoryDirectory
            : Path.Combine(Constants.Paths.BaseFilePath, settings.HistoryDirectory);
        registry = new TrackerRegistry(history);
        app = TrackerApplication.Build(["--urls", settings.Urls], registry, providerOnly: true);
        provider = new BotTrackerProvider(bot, registry);
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        synchronize = SynchronizeAsync(stopping.Token);
        Console.WriteLine("Web tracker listening on " + string.Join(", ", app.Urls));
    }

    private async Task SynchronizeAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false)) provider.Synchronize();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await stopping.CancelAsync().ConfigureAwait(false);
        if (synchronize is not null) await synchronize.ConfigureAwait(false);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await app.StopAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            provider.Dispose();
            await registry.SaveHistoryAsync().ConfigureAwait(false);
            registry.Dispose();
            await app.DisposeAsync().ConfigureAwait(false);
            stopping.Dispose();
        }
    }
}
