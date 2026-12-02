using ArchipelagoDiscordClientLegacy.Commands;
using ArchipelagoDiscordClientLegacy.Handlers;
using ArchipelagoDiscordClientLegacy.Hosting;
using Discord;
using Discord.WebSocket;
using System.Collections.Concurrent;
using TDMUtils;
using static ArchipelagoDiscordClientLegacy.Data.Sessions;

namespace ArchipelagoDiscordClientLegacy.Data
{
    public class DiscordBotData
    {
        /// <summary>
        /// Represents the core Discord bot instance, managing active sessions, command handling, and API interactions.
        /// </summary>
        public class DiscordBot
        {
            public bool LogToConsole = true;
            public ConcurrentDictionary<ulong, ActiveBotSession> ActiveSessions = [];
            public ConcurrentDictionary<ulong, SessionConstructor> ConnectionCache = [];
            public AppSettings appSettings;
            public CommandRegistry commandRegistry;
            public SlashCommandHandlers CommandHandler;
            public DiscordMessageHandlers DiscordMessageHandler;
            public BotAPIRequestQueue DiscordAPIQueue;
            /// <summary>
            /// A dictionary that allows external code to store arbitrary data associated with this object.
            /// </summary>
            /// <remarks>
            /// This dictionary acts as an extensibility point, enabling external processes to attach custom data.
            /// </remarks>
            public Dictionary<string, object> Metadata { get; private set; } = [];
            /// <summary>
            /// Initializes a new instance of the <see cref="DiscordBot"/> class.
            /// </summary>
            /// <param name="Settings">The application settings used for bot configuration.</param>
            public DiscordBot(AppSettings Settings)
            {
                appSettings = Settings;
                CommandHandler = new SlashCommandHandlers(this);
                commandRegistry = new CommandRegistry(this);
                DiscordMessageHandler = new DiscordMessageHandlers(this);
                DiscordAPIQueue = new BotAPIRequestQueue(this);
                Client = new DiscordSocketClient(BotSocketConfig.GetConfig());
            }

            public DiscordSocketClient Client { get; private set; }
            private readonly SemaphoreSlim trackerLifecycle = new(1, 1);
            private BotWebTracker? webTracker;
            public IReadOnlyCollection<string> WebTrackerAddresses => webTracker?.Addresses ?? [];

            public async Task StartWebTrackerAsync(CancellationToken cancellationToken = default)
            {
                await trackerLifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (webTracker is not null || appSettings.WebTracker?.Enabled == false) return;
                    BotWebTracker? tracker = null;
                    try
                    {
                        tracker = new BotWebTracker(this);
                        await tracker.StartAsync(cancellationToken).ConfigureAwait(false);
                        webTracker = tracker;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Web tracker could not start: {ex.Message}. The bot will continue running.");
                        if (tracker is not null)
                            try { await tracker.DisposeAsync().ConfigureAwait(false); }
                            catch (Exception cleanup) { Console.WriteLine($"Web tracker cleanup failed: {cleanup.Message}"); }
                    }
                }
                finally { trackerLifecycle.Release(); }
            }

            public async Task StopWebTrackerAsync()
            {
                await trackerLifecycle.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (webTracker is null) return;
                    var tracker = webTracker;
                    webTracker = null;
                    try { await tracker.DisposeAsync().ConfigureAwait(false); }
                    catch (Exception ex) { Console.WriteLine($"Web tracker shutdown failed: {ex.Message}"); }
                }
                finally { trackerLifecycle.Release(); }
            }
            /// <summary>
            /// Starts the Discord bot by logging in and connecting to Discord.
            /// </summary>
            public async Task Start()
            {
                await Client!.LoginAsync(TokenType.Bot, appSettings.BotToken.Trim());
                await StartWebTrackerAsync();
                try { await Client.StartAsync(); }
                catch { await StopWebTrackerAsync(); throw; }
            }
            /// <summary>
            /// Creates cached session data for the given channel. Should be used when a new session is created.
            /// </summary>
            /// <param name="ChannelID">The Discord channel ID associated with the session.</param>
            /// <param name="NewCachedSession">The new session data to store in the cache.</param>
            public void UpdateConnectionCache(ulong ChannelID, SessionConstructor NewCachedSession)
            {
                ConnectionCache[ChannelID] = NewCachedSession;
                UpdateConnectionCache();
            }
            /// <summary>
            /// Updates the cached session data for active session for the given channel.
            /// </summary>
            /// <param name="ChannelID">The Discord channel ID associated with the active session.</param>
            public void UpdateConnectionCache(ulong ChannelID)
            {
                var ActiveSession = ActiveSessions[ChannelID];
                var CachedSession = ConnectionCache[ChannelID];
                CachedSession.Settings = ActiveSession.Settings;
                CachedSession.AuxiliarySessions = [.. ActiveSession.GetAuxiliarySlotNames(true)];
                UpdateConnectionCache();
            }
            private void UpdateConnectionCache() => File.WriteAllText(Constants.Paths.ConnectionCache, ConnectionCache.ToFormattedJson());
        }
        /// <summary>
        /// Configures the Discord bot's settings, including logging levels and gateway intents.
        /// </summary>
        public static class BotSocketConfig
        {
            private static LogSeverity _LogSeverity = LogSeverity.Info;
            public static void SetLogLevel(LogSeverity logLevel) => _LogSeverity = logLevel;

            public static DiscordSocketConfig GetConfig() => new()
            {
                LogLevel = _LogSeverity,
                GatewayIntents = GatewayIntents.GuildMessages |
                                GatewayIntents.DirectMessages |
                                GatewayIntents.Guilds |
                                GatewayIntents.MessageContent |
                                GatewayIntents.GuildIntegrations,
                UseInteractionSnowflakeDate = false
            };
        }
    }
}
