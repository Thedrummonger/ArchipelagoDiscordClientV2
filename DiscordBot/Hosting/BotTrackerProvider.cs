using Archipelago.MultiClient.Net;
using Archipelago.WebTracker;
using ArchipelagoDiscordClientLegacy.Data;
using ArchipelagoDiscordClientLegacy.Helpers;
using static ArchipelagoDiscordClientLegacy.Data.DiscordBotData;

namespace ArchipelagoDiscordClientLegacy.Hosting;

/// <summary>Adapts the bot's existing main and auxiliary sessions without changing their ownership.</summary>
public sealed class BotTrackerProvider : IDisposable
{
    private readonly object gate = new();
    private readonly DiscordBot bot;
    private readonly ITrackerSessionProvider tracker;
    private readonly Dictionary<ArchipelagoSession, IDisposable> leases = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ArchipelagoSession> closedAuxiliaries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ArchipelagoSession, string> failures = new(ReferenceEqualityComparer.Instance);
    private bool disposed;

    public BotTrackerProvider(DiscordBot bot, ITrackerSessionProvider tracker)
    {
        this.bot = bot;
        this.tracker = tracker;
        ArchipelagoConnectionHelpers.OnSessionCreated += SessionChanged;
        ArchipelagoConnectionHelpers.OnChannelClosed += SessionChanged;
        ArchipelagoConnectionHelpers.OnAuxSessionCreated += AuxiliaryCreated;
        ArchipelagoConnectionHelpers.OnAuxSessionClosed += AuxiliaryClosed;
        Synchronize();
    }

    private void SessionChanged(Sessions.ActiveBotSession session)
    {
        if (ReferenceEquals(session.ParentBot, bot)) Synchronize();
    }

    private void AuxiliaryCreated(Sessions.ActiveBotSession session, IEnumerable<string> slots)
    {
        if (!ReferenceEquals(session.ParentBot, bot)) return;
        lock (gate)
            foreach (var slot in slots)
                if (session.GetAuxiliarySession(slot) is { } auxiliary) closedAuxiliaries.Remove(auxiliary);
        Synchronize();
    }

    private void AuxiliaryClosed(Sessions.ActiveBotSession session, IEnumerable<string> slots)
    {
        if (!ReferenceEquals(session.ParentBot, bot)) return;
        // The bot raises this event before its asynchronous socket close is guaranteed to complete.
        lock (gate)
            foreach (var slot in slots)
                if (session.GetAuxiliarySession(slot) is { } auxiliary) closedAuxiliaries.Add(auxiliary);
        Synchronize();
    }

    /// <summary>Also called periodically to cover delayed authentication and socket closes without events.</summary>
    public void Synchronize()
    {
        lock (gate)
        {
            if (disposed) return;
            try
            {
                var owned = bot.ActiveSessions.Values.SelectMany(session =>
                    session.GetAuxiliarySlotNames().Select(session.GetAuxiliarySession)
                        .Append(session.ArchipelagoSession)).OfType<ArchipelagoSession>()
                    .ToHashSet<ArchipelagoSession>(ReferenceEqualityComparer.Instance);
                closedAuxiliaries.RemoveWhere(s => !owned.Contains(s));
                var wanted = owned.Where(s => s.Socket.Connected && !closedAuxiliaries.Contains(s)).ToHashSet();
                foreach (var removed in leases.Keys.Where(s => !wanted.Contains(s)).ToArray())
                {
                    Release(leases[removed]);
                    leases.Remove(removed);
                }
                foreach (var removed in failures.Keys.Where(s => !wanted.Contains(s)).ToArray()) failures.Remove(removed);
                foreach (var session in wanted.Where(s => !leases.ContainsKey(s)))
                {
                    try
                    {
                        leases[session] = tracker.Register(session, "Discord bot");
                        failures.Remove(session);
                    }
                    catch (Exception ex)
                    {
                        if (failures.GetValueOrDefault(session) != ex.Message)
                            Console.WriteLine($"Web tracker could not observe a bot session: {ex.Message}");
                        failures[session] = ex.Message;
                    }
                }
            }
            catch (Exception ex)
            {
                // Never let a tracker error escape the lifecycle event and interrupt other subscribers.
                Console.WriteLine($"Web tracker session update failed: {ex.Message}");
            }
        }
    }

    private static void Release(IDisposable lease)
    {
        try { lease.Dispose(); }
        catch (Exception ex) { Console.WriteLine($"Web tracker cleanup failed: {ex.Message}"); }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            ArchipelagoConnectionHelpers.OnSessionCreated -= SessionChanged;
            ArchipelagoConnectionHelpers.OnChannelClosed -= SessionChanged;
            ArchipelagoConnectionHelpers.OnAuxSessionCreated -= AuxiliaryCreated;
            ArchipelagoConnectionHelpers.OnAuxSessionClosed -= AuxiliaryClosed;
            foreach (var lease in leases.Values) Release(lease);
            leases.Clear();
            failures.Clear();
            closedAuxiliaries.Clear();
        }
    }
}
