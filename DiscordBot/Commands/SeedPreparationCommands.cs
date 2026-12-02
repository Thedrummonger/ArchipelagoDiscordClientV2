using ArchipelagoDiscordClientLegacy.Data;
using ArchipelagoDiscordClientLegacy.Helpers;
using ArchipelagoDiscordClientLegacy.SeedManagement;
using Discord;
using Discord.WebSocket;
using static ArchipelagoDiscordClientLegacy.Data.DiscordBotData;

namespace ArchipelagoDiscordClientLegacy.Commands
{
    public static class SeedPreparationCommands
    {
        public class PrepSeedCommand : ICommand
        {
            public string Name => "prep_seed";
            public SlashCommandProperties Properties => new SlashCommandBuilder().WithName(Name)
                .WithDescription("Puts this channel in prep mode for uploading seed files").Build();

            public async Task ExecuteCommand(SocketSlashCommand command, DiscordBot discordBot)
            {
                if (!command.Validate(discordBot, false, out var data, out var error))
                {
                    await command.RespondAsync(error, ephemeral: true);
                    return;
                }
                if (ArchipelagoInstall.UnavailableReason is string unavailable)
                {
                    await command.RespondAsync(unavailable, ephemeral: true);
                    return;
                }
                if (SeedPreparation.IsPreparing(data.ChannelId))
                {
                    await command.RespondAsync("This channel is already in prep mode.", ephemeral: true);
                    return;
                }
                Directory.CreateDirectory(SeedPreparation.GetDirectory(data.ChannelId));
                await command.RespondAsync("Prep mode enabled. Use /upload_files to add APWorlds and YAMLs.");
            }
        }

        public class CancelPrepCommand : ICommand
        {
            public string Name => "cancel_prep";
            public SlashCommandProperties Properties => new SlashCommandBuilder().WithName(Name)
                .WithDescription("Cancels prep mode and deletes all prepared files for this channel").Build();

            public async Task ExecuteCommand(SocketSlashCommand command, DiscordBot discordBot)
            {
                var data = command.GetCommandData();
                if (!SeedPreparation.IsPreparing(data.ChannelId))
                {
                    await command.RespondAsync("This channel is not in prep mode.", ephemeral: true);
                    return;
                }
                if (SeedPreparation.IsBusy(data.ChannelId))
                {
                    await command.RespondAsync("Wait for the current file operation to finish.", ephemeral: true);
                    return;
                }
                var directory = SeedPreparation.GetDirectory(data.ChannelId);
                Directory.Delete(directory, true);
                SeedFiles.NotifyFilesChanged(directory);
                await command.RespondAsync("Seed Prep cancelled.");
            }
        }

        public class GenerateSeedCommand : ICommand
        {
            public string Name => "generate_seed";
            public SlashCommandProperties Properties => new SlashCommandBuilder().WithName(Name)
                .WithDescription("Generates a seed or sends the prepared files to you by DM")
                .AddOption("generate", ApplicationCommandOptionType.Boolean, "Generate a seed; false sends only the uploaded files", true).Build();

            public async Task ExecuteCommand(SocketSlashCommand command, DiscordBot discordBot)
            {
                var data = command.GetCommandData();
                if (!SeedPreparation.IsPreparing(data.ChannelId))
                {
                    await command.RespondAsync("This channel must be in prep mode. Use /prep_seed first.", ephemeral: true);
                    return;
                }
                bool generate = data.GetArg("generate")?.GetValue<bool>() ?? false;
                if (generate && ArchipelagoInstall.UnavailableReason is string unavailable)
                {
                    await command.RespondAsync(unavailable, ephemeral: true);
                    return;
                }
                if (SeedFiles.GetFiles(SeedPreparation.GetDirectory(data.ChannelId)).Length == 0)
                {
                    await command.RespondAsync("No files uploaded. Use /upload_files first.", ephemeral: true);
                    return;
                }
                if (!SeedPreparation.TryBegin(data.ChannelId))
                {
                    await command.RespondAsync("Wait for the current file operation to finish.", ephemeral: true);
                    return;
                }

                ulong responseId;
                try
                {
                    await command.RespondAsync(generate ? "Generating seed..." : "Preparing file archive...");
                    responseId = (await command.GetOriginalResponseAsync()).Id;
                }
                catch { SeedPreparation.End(data.ChannelId); throw; }
                async Task Update(string message) => await data.TextChannel!.ModifyMessageAsync(responseId, x => x.Content = message);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var recipient = await command.User.CreateDMChannelAsync();
                        await SeedPreparation.Finish(data.ChannelId, generate, recipient, Update);
                        await Update(generate ? "Seed has been generated, Check your DM's" : "Player files sent to your DM's");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine(ex);
                        await Update(SeedPreparation.IsPreparing(data.ChannelId)
                            ? "Could not finish generation or DM delivery, check the bot log and your DM settings."
                            : "Prep mode finished, check your DMs for the archive.");
                    }
                    finally { SeedPreparation.End(data.ChannelId); }
                });
            }
        }
    }
}
