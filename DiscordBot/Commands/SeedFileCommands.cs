using ArchipelagoDiscordClientLegacy.Data;
using ArchipelagoDiscordClientLegacy.Helpers;
using ArchipelagoDiscordClientLegacy.SeedManagement;
using Discord;
using Discord.WebSocket;
using static ArchipelagoDiscordClientLegacy.Data.DiscordBotData;

namespace ArchipelagoDiscordClientLegacy.Commands
{
    public static class SeedFileCommands
    {
        private static bool ValidateFiles(SocketSlashCommand command, DiscordBot bot, out string directory,
            out CommandData.CommandDataModel data, out string error)
        {
            data = command.GetCommandData();
            directory = "";
            error = "This channel must be connected to a seed or in prep mode. Use /connect or /prep_seed first.";
            if (data.TextChannel is null) return false;
            if (bot.ActiveSessions.TryGetValue(data.ChannelId, out var session))
                directory = SeedFiles.GetSeedDirectory(session.ArchipelagoSession.RoomState.Seed);
            else if (SeedPreparation.IsPreparing(data.ChannelId))
                directory = SeedPreparation.GetDirectory(data.ChannelId);
            else
                return false;
            error = ArchipelagoInstall.UnavailableReason ?? "";
            return error.Length == 0;
        }

        public class UploadFilesCommand : ICommand
        {
            public string Name => "upload_files";
            public SlashCommandProperties Properties
            {
                get
                {
                    var builder = new SlashCommandBuilder().WithName(Name)
                        .WithDescription("Uploads APWorlds, YAMLs, or ZIPs for this channel's seed or prep room");
                    for (int i = 1; i <= 10; i++)
                        builder.AddOption(i == 1 ? "file" : $"file{i}", ApplicationCommandOptionType.Attachment,
                            "APWorld, YAML, or ZIP file", i == 1);
                    return builder.Build();
                }
            }

            public async Task ExecuteCommand(SocketSlashCommand command, DiscordBot discordBot)
            {
                if (!ValidateFiles(command, discordBot, out var directory, out var data, out var error))
                {
                    await command.RespondAsync(error, ephemeral: true);
                    return;
                }
                if (!SeedPreparation.TryBegin(data.ChannelId))
                {
                    await command.RespondAsync("Wait for the current file operation to finish.", ephemeral: true);
                    return;
                }
                try
                {
                    var attachments = data.Arguments.Values.Select(option => option.Value).OfType<IAttachment>().ToArray();
                    await command.RespondAsync(embed: attachments.Select(file => file.Filename).CreateEmbedResultsList("Attempting to upload files"));

                    var files = await SeedFiles.Upload(directory, attachments);
                    var result = CommandHelpers.CreateCommandResultEmbed("Upload Files Results",
                        null,
                        ColorHelpers.GetResultEmbedStatusColor(files.Length, 0),
                        ("Files Uploaded", files));
                    await command.ModifyOriginalResponseAsync(x => x.Embed = result.Build());
                }
                finally { SeedPreparation.End(data.ChannelId); }
            }
        }

        public class ViewFilesCommand : ICommand
        {
            public string Name => "view_files";
            public SlashCommandProperties Properties => new SlashCommandBuilder().WithName(Name)
                .WithDescription("Lists uploaded files and their deletion indices for this channel's seed or prep room").Build();

            public async Task ExecuteCommand(SocketSlashCommand command, DiscordBot discordBot)
            {
                if (!ValidateFiles(command, discordBot, out var directory, out _, out var error))
                {
                    await command.RespondAsync(error, ephemeral: true);
                    return;
                }
                var files = SeedFiles.GetFiles(directory);
                await command.RespondAsync(embed: files.Select((file, index) => $"{index + 1}. {Path.GetFileName(file)}")
                    .CreateEmbedResultsList("Uploaded Files"));
            }
        }

        public class DeleteFileCommand : ICommand
        {
            public string Name => "delete_file";
            public SlashCommandProperties Properties => new SlashCommandBuilder().WithName(Name)
                .WithDescription("Deletes uploaded files for this channel's seed or prep room")
                .AddOption("index", ApplicationCommandOptionType.Integer, "File index from view_files; leave blank to delete all files", false).Build();

            public async Task ExecuteCommand(SocketSlashCommand command, DiscordBot discordBot)
            {
                if (!ValidateFiles(command, discordBot, out var directory, out var data, out var error))
                {
                    await command.RespondAsync(error, ephemeral: true);
                    return;
                }
                if (!SeedPreparation.TryBegin(data.ChannelId))
                {
                    await command.RespondAsync("Wait for the current file operation to finish.", ephemeral: true);
                    return;
                }
                try
                {
                    var files = SeedFiles.GetFiles(directory);
                    var index = data.GetArg("index")?.GetValue<long>();
                    if (index < 1 || index > files.Length)
                    {
                        await command.RespondAsync("Invalid file index. Use /view_files to see the current indices.", ephemeral: true);
                        return;
                    }
                    var targetFiles = index is null ? files : [files[(int)index.Value - 1]];
                    var filenames = targetFiles.Select(file => Path.GetFileName(file)).ToArray();
                    await command.RespondAsync(embed: filenames.CreateEmbedResultsList("Attempting to delete files"));

                    foreach (var file in targetFiles) File.Delete(file);
                    if (targetFiles.Length > 0) SeedFiles.NotifyFilesChanged(directory);

                    var result = CommandHelpers.CreateCommandResultEmbed("Delete Files Results",
                        null,
                        ColorHelpers.GetResultEmbedStatusColor(targetFiles.Length, 0),
                        ("Files Deleted", filenames));
                    await command.ModifyOriginalResponseAsync(x => x.Embed = result.Build());
                }
                finally { SeedPreparation.End(data.ChannelId); }
            }
        }
    }
}
