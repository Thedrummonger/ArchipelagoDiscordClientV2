using System.Diagnostics;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Helpers;
using Archipelago.MultiClient.Net.MessageLog.Messages;
using Archipelago.MultiClient.Net.Packets;
using ArchipelagoDiscordClientLegacy.Data;
using Discord;
using Discord.WebSocket;
using TDMUtils;
using static ArchipelagoDiscordClientLegacy.Data.DiscordBotData;

namespace ArchipelagoDiscordClientLegacy.Helpers
{
    public static class ArchipelagoConnectionHelpers
    {
        /// <summary>
        /// Event triggered when CleanAndCloseChannel is about to start.
        /// </summary>
        public static event Action<Sessions.ActiveBotSession>? OnChannelClosing;
        /// <summary>
        /// Event triggered when CleanAndCloseChannel has completed.
        /// </summary>
        public static event Action<Sessions.ActiveBotSession>? OnChannelClosed;
        /// <summary>
        /// Event triggered when a new session is successfully created.
        /// </summary>
        public static event Action<Sessions.ActiveBotSession>? OnSessionCreated;
        /// <summary>
        /// Event triggered when new Auxiliary sessions are successfully created.
        /// </summary>
        public static event Action<Sessions.ActiveBotSession, IEnumerable<string>>? OnAuxSessionCreated;
        /// <summary>
        /// Event triggered when Auxiliary sessions are closed.
        /// </summary>
        public static event Action<Sessions.ActiveBotSession, IEnumerable<string>>? OnAuxSessionClosed;

        /// <summary>
        /// Cleans up and closes an active Archipelago session associated with a specific Discord channel.
        /// </summary>
        /// <param name="bot">The Discord bot managing the session.</param>
        /// <param name="channelId">The Discord channel ID linked to the session.</param>
        public static async Task CleanAndCloseChannel(this DiscordBot bot, ulong channelId)
        {
            if (!bot.ActiveSessions.TryGetValue(channelId, out var session)) { return; }

            Console.WriteLine($"Disconnecting Channel {session.DiscordChannel.Name} from server {session.ArchipelagoSession.Socket.Uri}");
            OnChannelClosing?.Invoke(session);
            bot.ActiveSessions.Remove(channelId, out _);
            if (session.ArchipelagoSession.Socket.Connected) { await session.ArchipelagoSession.Socket.DisconnectAsync(); }

            foreach (var A in session.GetAuxiliarySlotNames())
            {
                var auxSession = session.GetAuxiliarySession(A)!;
                if (auxSession.Socket.Connected) { await auxSession.Socket.DisconnectAsync(); }
            }

            OnChannelClosed?.Invoke(session);
        }

        /// <summary>
        /// Sets up message handlers for the primary Archipelago session connection.
        /// </summary>
        /// <param name="botSession">The active bot session.</param>
        public static void CreateArchipelagoHandlers(this Sessions.ActiveBotSession botSession)
        {
            botSession.ArchipelagoSession.MessageLog.OnMessageReceived += MessageLog_OnMessageReceived;
            botSession.ArchipelagoSession.Socket.SocketClosed += async (reason) =>
            {
                // Note: This event is not reliably triggered when the AP server closes,
                // as it primarily fires when the bot disconnects manually.
                // Server closures are currently handled in `CheckServerConnection`.
                if (!botSession.ParentBot.ActiveSessions.ContainsKey(botSession.DiscordChannel.Id)) { return; } //Bot was disconnected already
                await HandleServerClosed(botSession.ParentBot, botSession.DiscordChannel.Id, botSession);
            };
            void MessageLog_OnMessageReceived(Archipelago.MultiClient.Net.MessageLog.Messages.LogMessage message)
            {
                if (!ArchipelagoMessageHelper.ShouldIgnoreMessage(message, botSession, botSession.ArchipelagoSession))
                    botSession.QueueMessageForChannel(message.FormatLogMessage(botSession));

                RecentItemTrackingHelper.CacheItemSendMessage(botSession, message);
            }
        }

        /// <summary>
        /// Monitors active Archipelago sessions and closes any that are disconnected.
        /// </summary>
        /// <param name="discordBot">The Discord bot instance managing the sessions.</param>
        public static async Task MonitorAndHandleAPServerClose(this DiscordBot discordBot)
        {
            while (true)
            {
                ulong[] CurrentSessions = [.. discordBot.ActiveSessions.Keys];
                foreach (var i in CurrentSessions)
                {
                    if (!discordBot.ActiveSessions.TryGetValue(i, out var session)) continue;
                    if (session.ArchipelagoSession.Socket.Connected) continue;
                    await HandleServerClosed(discordBot, i, session);
                }
                await Task.Delay(500);
            }
        }

        public static async Task HandleServerClosed(DiscordBot discordBot, ulong ChannelID, Sessions.ActiveBotSession session)
        {
            await discordBot.CleanAndCloseChannel(ChannelID);
            var DisconnectEmbed = new EmbedBuilder()
                .WithColor(Color.Orange)
                .WithTitle("Session Disconnected")
                .WithFields(
                    new EmbedFieldBuilder().WithName("Server").WithValue(session.ConnectionInfo.ToFormattedJson()),
                    new EmbedFieldBuilder().WithName("Reason").WithValue("Archipelago server closed")
                ).Build();
            discordBot.QueueAPIAction(session.DiscordChannel, new MessageQueueData.QueuedMessage(DisconnectEmbed));
            Console.WriteLine($"Reconnecting: {session.Settings.AutoReconnect}");
            if (session.Settings.AutoReconnect)
                _ = OpenReconnectionThread(discordBot, session.DiscordChannel, session.ConnectionInfo);
        }

        /// <summary>
        /// Disconnects all active Archipelago clients and clears the bot's session list.
        /// </summary>
        /// <param name="discordBot">The Discord bot instance managing the sessions.</param>
        public static async Task DisconnectAllClients(this DiscordBot discordBot)
        {
            Console.WriteLine("Disconnecting all clients...");
            foreach (var session in discordBot.ActiveSessions.Values)
            {
                Console.WriteLine(session.DiscordChannel.Name);
                await CleanAndCloseChannel(discordBot, session.DiscordChannel.Id);
                var DisconnectEmbed = new EmbedBuilder()
                    .WithColor(Color.Orange)
                    .WithTitle("Session Disconnected")
                    .WithFields(
                        new EmbedFieldBuilder().WithName("Server").WithValue(session.ConnectionInfo.ToFormattedJson()),
                        new EmbedFieldBuilder().WithName("Reason").WithValue("Bot has exited")
                    ).Build();
                discordBot.QueueAPIAction(session.DiscordChannel, new MessageQueueData.QueuedMessage(DisconnectEmbed));
            }
            Console.WriteLine("Waiting for Queue to clear...");
            int MaxWait = 5000;
            int CurrentWait = 0;
            while (discordBot.DiscordAPIQueue.Queue.Count > 0 && CurrentWait < MaxWait)
            {
                await Task.Delay(200);
                CurrentWait += 200;
            }
            discordBot.DiscordAPIQueue.IsProcessing = false;
            await Task.Delay(2000);
        }

        public static bool ConnectToAPServer(
            DiscordBot discordBot, 
            ISocketMessageChannel channel, 
            Sessions.SessionConstructor sessionConstructor,
            out string Message)
        {
            if (SeedManagement.SeedPreparation.IsPreparing(channel.Id))
            {
                Message = "This channel is in prep mode. Use /cancel_prep or /generate_seed before connecting.";
                return false;
            }
            try
            {
                var session = ArchipelagoSessionFactory.CreateSession(sessionConstructor.ArchipelagoConnectionInfo!.IP, sessionConstructor.ArchipelagoConnectionInfo!.Port);

                LoginResult result = session.TryConnectAndLogin(
                    null, //Game is not needed since we connect with the TextOnly Tag
                    sessionConstructor.ArchipelagoConnectionInfo!.Name,
                    ItemsHandlingFlags.AllItems,
                    Constants.APVersion,
                    [Constants.ArchipelagoTags.TextOnly.ToString()], null,
                    sessionConstructor.ArchipelagoConnectionInfo!.Password,
                    true);

                if (result is LoginFailure failure)
                {
                    var errors = string.Join("\n", failure.Errors);
                    Message =
                        $"Failed to connect to Archipelago server at " +
                        $"{sessionConstructor.ArchipelagoConnectionInfo!.IP}:" +
                        $"{sessionConstructor.ArchipelagoConnectionInfo!.Port} as " +
                        $"{sessionConstructor.ArchipelagoConnectionInfo!.Name}.\n" +
                        $"{errors}";
                    return false;
                }

                var NewSession = new Sessions.ActiveBotSession(sessionConstructor, discordBot, channel, session);
                discordBot.ActiveSessions[channel.Id] = NewSession;

                discordBot.UpdateConnectionCache(channel.Id, sessionConstructor);

                NewSession.CreateArchipelagoHandlers();
                _ = NewSession.MessageQueue.ProcessChannelMessages();

                OnSessionCreated?.Invoke(NewSession);

                Message = $"Successfully connected channel {channel.Name} to Archipelago server at " +
                    $"{NewSession.ArchipelagoSession.Socket.Uri.Host}:" +
                    $"{NewSession.ArchipelagoSession.Socket.Uri.Port} as " +
                    $"{NewSession.ArchipelagoSession.Players.ActivePlayer.Name} playing " +
                    $"{NewSession.ArchipelagoSession.Players.ActivePlayer.Game}.";
                return true;
            }
            catch (Exception ex)
            {
                Message = $"Failed to connect to Archipelago server at " +
                    $"{sessionConstructor.ArchipelagoConnectionInfo!.IP}:" +
                    $"{sessionConstructor.ArchipelagoConnectionInfo!.Port} as " +
                    $"{sessionConstructor.ArchipelagoConnectionInfo!.Name}.\n" +
                    $"{ex}";
                return false;
            }
        }

        public static void ConnectAuxiliarySessions(this Sessions.ActiveBotSession session, HashSet<string> Slots, out HashSet<string> FailedLogins, out HashSet<string> CreatedSessions)
        {
            FailedLogins = [];
            CreatedSessions = [];
            var connectionCount = session.ParentBot.ActiveSessions.Values.Sum(s => 1 + s.GetAuxiliarySlotNames().Length);
            ThreadPool.GetMinThreads(out var workerThreads, out var completionPortThreads);
            ThreadPool.SetMinThreads(Math.Max(workerThreads,
                Math.Max(ThreadPool.ThreadCount, connectionCount) + Math.Max(8, Environment.ProcessorCount)), completionPortThreads);

            foreach (var slot in Slots)
            {
                var AuxConnection = session.GetAuxiliarySession(slot);
                if (AuxConnection is null)
                {
                    FailedLogins.Add(slot);
                    continue;
                }

                var loginCompleted = new TaskCompletionSource<LoginResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnLoginPacket(ArchipelagoPacketBase packet)
                {
                    if (packet is ConnectedPacket or ConnectionRefusedPacket)
                        loginCompleted.TrySetResult(LoginResult.FromPacket(packet));
                }
                AuxConnection.Socket.PacketReceived += OnLoginPacket;
                try
                {
                    var ConnectionResult = AuxConnection.TryConnectAndLogin(
                        null,
                        slot,
                        ItemsHandlingFlags.AllItems,
                        Constants.APVersion,
                        [Constants.ArchipelagoTags.TextOnly.ToString()],
                        null,
                        session.ConnectionInfo.Password);

                    if (ConnectionResult is LoginFailure timeout && timeout.Errors.Contains("Connection timed out.")
                        && AuxConnection.Socket.Connected)
                    {
                        try { ConnectionResult = loginCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult(); }
                        catch (TimeoutException) { }
                    }

                    if (ConnectionResult is LoginSuccessful)
                    {
                        CreatedSessions.Add(slot);
                        continue;
                    }
                    if (ConnectionResult is LoginFailure failure)
                        Console.WriteLine($"Auxiliary login failed for {slot}: {string.Join("; ", failure.Errors)}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Auxiliary login failed for {slot}: {ex.Message}");
                }
                finally
                {
                    AuxConnection.Socket.PacketReceived -= OnLoginPacket;
                }

                try
                {
                    if (AuxConnection.Socket.Connected)
                        AuxConnection.Socket.DisconnectAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                }
                catch (Exception ex) { Console.WriteLine($"Auxiliary disconnect failed for {slot}: {ex.Message}"); }
                FailedLogins.Add(slot);
            }

            OnAuxSessionCreated?.Invoke(session, CreatedSessions);
        }

        public static void DisconnectAuxiliarySessions(this Sessions.ActiveBotSession session, HashSet<string> Slots, out HashSet<string> FailedLogouts, out HashSet<string> RemovedSessions)
        {
            //Results
            FailedLogouts = [];
            RemovedSessions = [];
            foreach (var slot in Slots)
            {
                var AuxConnection = session.GetAuxiliarySession(slot);
                if (AuxConnection is null)
                {
                    FailedLogouts.Add(slot);
                    continue;
                }
                try
                {
                    AuxConnection!.Socket.DisconnectAsync();
                    RemovedSessions.Add(slot);
                }
                catch
                {
                    FailedLogouts.Add(slot);
                }
            }

            OnAuxSessionClosed?.Invoke(session, RemovedSessions);
        }

        public static async Task OpenReconnectionThread(DiscordBot Bot, ISocketMessageChannel Channel, Sessions.ArchipelagoConnectionInfo data)
        {
            await Channel.SendMessageAsync(embed: new EmbedBuilder().WithDescription($"Attempting Reconnection when server is rebooted..").Build());
            var startTime = DateTime.UtcNow;
            var maxDuration = TimeSpan.FromHours(48);
            bool ServerUp = false;
            var Constructor = Bot.ConnectionCache.TryGetValue(Channel.Id, out var Value) ? Value
                : new Sessions.SessionConstructor { ArchipelagoConnectionInfo = data, Settings = Bot.appSettings.AppDefaultSettings };
            Console.WriteLine($"{Channel.Id} Starting Reconnection Thread");
            Thread.Sleep(15000);
            while (DateTime.UtcNow - startTime < maxDuration && !Bot.ActiveSessions.ContainsKey(Channel.Id) && !ServerUp)
            {
                if (Program.ShowHeartbeat) Console.WriteLine($"{Channel.Id} Checking Server {data.IP}:{data.Port}");
                try
                {
                    var session = ArchipelagoSessionFactory.CreateSession(data.IP, data.Port);
                    await session.ConnectAsync();
                    if (session.Socket.Connected)
                    {
                        if (Program.ShowHeartbeat) Console.WriteLine($"{Channel.Id} Server Up reconnecting");
                        ServerUp = true;
                    }
                }
                catch (Exception e)
                {
                    if (Program.ShowHeartbeat) Console.WriteLine($"{Channel.Id} Server did not respond {e.Message}");
                }
                Thread.Sleep(15000);
            }

            if (ServerUp)
            {
                var ReconnectNotif = await Channel.SendMessageAsync(embed: new EmbedBuilder().WithDescription($"Server restarted, attempting reconnect..").Build());
                if (ConnectToAPServer(Bot, Channel, Constructor, out var Message))
                {
                    await ReconnectNotif.ModifyAsync(x => x.Embed = new EmbedBuilder().WithDescription(Message).WithColor(Color.Green).Build());
                    if (Constructor.AuxiliarySessions.Count > 0)
                    {
                        var AuxNotif = await Channel.SendMessageAsync(embed: new EmbedBuilder().WithDescription($"Reconnecting Aux Sessions...").Build());
                        Bot.ActiveSessions[Channel.Id].ConnectAuxiliarySessions(Constructor.AuxiliarySessions, out var failedLogins, out var createdSessions);
                        await AuxNotif.ModifyAsync(x => x.Embed = new EmbedBuilder().WithDescription($"Aux Sessions Reconnected").Build());
                    }
                }
                else
                    await ReconnectNotif.ModifyAsync(x => x.Embed = new EmbedBuilder().WithDescription(Message).WithColor(Color.Red).Build());
            }
            else if (DateTime.UtcNow - startTime < maxDuration) 
                await Channel.SendMessageAsync(embed: new EmbedBuilder().WithColor(Color.Orange)
                    .WithDescription($"Server reconnection time out, server has been down for 48 hours. Manual reconnection required.").Build());
            
        }
    }
}
