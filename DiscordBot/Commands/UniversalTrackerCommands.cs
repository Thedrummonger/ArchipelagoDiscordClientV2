using Archipelago.MultiClient.Net;
using ArchipelagoDiscordClientLegacy.Data;
using ArchipelagoDiscordClientLegacy.Helpers;
using ArchipelagoDiscordClientLegacy.SeedManagement;
using ArchipelagoDiscordClientLegacy.UniversalTracker;
using Discord;
using Discord.WebSocket;
using static ArchipelagoDiscordClientLegacy.Data.DiscordBotData;
using static ArchipelagoDiscordClientLegacy.Data.MessageQueueData;
using static ArchipelagoDiscordClientLegacy.Data.Sessions;

namespace ArchipelagoDiscordClientLegacy.Commands
{
    public static class UniversalTrackerCommands
    {
        private static bool Validate(SocketSlashCommand command, DiscordBot bot, out ActiveBotSession? session,
            out CommandData.CommandDataModel data, out string error)
        {
            if (!command.Validate(bot, out session, out data, out error)) return false;
            error = ArchipelagoInstall.UnavailableReason ?? "";
            if (error.Length == 0 && !UniversalTrackerClient.HasTrackerWorld(SeedFiles.GetSeedDirectory(session!.ArchipelagoSession.RoomState.Seed)))
                error = UniversalTrackerClient.MissingWorldMessage;
            return error.Length == 0;
        }

        public class InLogicCommand : ICommand
        {
            public string Name => "in_logic";
            public SlashCommandProperties Properties => new SlashCommandBuilder().WithName(Name)
                .WithDescription("Shows unchecked locations currently in logic")
                .AddOption("slot", ApplicationCommandOptionType.String, "Player to get checks for", false).Build();

            public async Task ExecuteCommand(SocketSlashCommand command, DiscordBot discordBot)
            {
                if (!Validate(command, discordBot, out var session, out var data, out var error))
                {
                    await command.RespondAsync(error, ephemeral: true);
                    return;
                }
                var slot = data.GetArg("slot")?.GetValue<string>();
                var auxiliary = session!.GetAuxiliarySession(slot);
                ArchipelagoSession player;
                if (string.IsNullOrWhiteSpace(slot) || slot == session.ArchipelagoSession.Players.ActivePlayer.Name)
                    player = session.ArchipelagoSession;
                else if (auxiliary is not null && auxiliary.Socket.Connected)
                    player = auxiliary;
                else
                {
                    await command.RespondAsync("The given slot did not have an active auxiliary connection", ephemeral: true);
                    return;
                }

                await command.RespondAsync("Getting in logic checks");
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var locations = await UniversalTrackerClient.GetInLogic(session, player);
                        await command.ModifyOriginalResponseAsync(x => x.Content = $"In logic checks for {player.Players.ActivePlayer.Game} ({locations.Length})");
                        foreach (var location in locations)
                            session.QueueMessageForChannel(new CombinableMessage(typeof(InLogicCommand), location));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(ex);
                        var message = $"Universal Tracker failed: {ex.Message}";
                        await command.ModifyOriginalResponseAsync(x => x.Content = message[..Math.Min(message.Length, 2000)]);
                    }
                });
            }
        }
    }
}
