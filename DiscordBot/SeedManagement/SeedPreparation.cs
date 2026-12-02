using Discord;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace ArchipelagoDiscordClientLegacy.SeedManagement
{
    public static class SeedPreparation
    {
        private static readonly ConcurrentDictionary<ulong, byte> BusyChannels = new();

        public static string GetDirectory(ulong channelId) => Path.Combine(SeedFiles.BaseDirectory, "Prep", channelId.ToString());
        public static bool IsPreparing(ulong channelId) => Directory.Exists(GetDirectory(channelId));
        public static bool IsBusy(ulong channelId) => BusyChannels.ContainsKey(channelId);
        public static bool TryBegin(ulong channelId) => BusyChannels.TryAdd(channelId, 0);
        public static void End(ulong channelId) => BusyChannels.TryRemove(channelId, out _);

        public static async Task<string> Generate(string directory, string work, Func<string, Task> update)
        {
            var start = ArchipelagoInstall.CreateSandbox(directory, work);
            foreach (var argument in new[] { "Generate", "--", "--player_files_path", "/work/Archipelago/Players", "--outputpath", "/work/output", "--spoiler", "3" })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var error = process.StandardError.ReadToEndAsync();
            var output = new StringBuilder();
            string[] stages = ["Creating MultiWorld.", "Creating Items.", "Calculating Access Rules.",
                "Filling the multiworld", "Balancing multiworld", "Beginning output...", "Generating output files", "Calculating playthrough."];
            try
            {
                while (await process.StandardOutput.ReadLineAsync() is string line)
                {
                    output.AppendLine(line);
                    if (stages.Any(stage => line.StartsWith(stage, StringComparison.Ordinal)))
                        await update($"Generating seed: {line}");
                }
                await process.WaitForExitAsync();
            }
            finally { if (!process.HasExited) process.Kill(true); }
            var errors = await error;
            var outputDirectory = Path.Combine(work, "output");
            var archive = Directory.Exists(outputDirectory) ? Directory.GetFiles(outputDirectory, "AP_*.zip").SingleOrDefault() : null;
            if (process.ExitCode != 0 || archive is null)
            {
                Console.WriteLine($"Seed generation exited with code {process.ExitCode}.\n{output}\n{errors}");
                throw new InvalidOperationException("Seed generation failed. Check the bot log for details.");
            }
            return archive;
        }

        public static async Task SendArchive(IMessageChannel channel, string archive)
        {
            const int partSize = 19 * 1024 * 1024;
            using var input = File.OpenRead(archive);
            if (input.Length <= partSize)
            {
                await channel.SendFileAsync(input, Path.GetFileName(archive));
                return;
            }

            var count = (input.Length + partSize - 1) / partSize;
            await channel.SendMessageAsync($"This archive has {count} parts. Download every part into the same folder, then open the .001 file with 7-Zip to extract it.");
            var buffer = new byte[partSize];
            for (int part = 1; input.Position < input.Length; part++)
            {
                var length = await input.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false);
                using var contents = new MemoryStream(buffer, 0, length, writable: false);
                await channel.SendFileAsync(contents, $"{Path.GetFileName(archive)}.{part:D3}", $"Part {part} of {count}");
            }
        }

        public static async Task Finish(ulong channelId, bool generate, IMessageChannel recipient, Func<string, Task> update)
        {
            var directory = GetDirectory(channelId);
            var work = Path.Combine(SeedFiles.BaseDirectory, "Work", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                string archive;
                if (generate)
                    archive = await Generate(directory, work, update);
                else
                {
                    archive = Path.Combine(work, $"Prep_{channelId}.zip");
                    ZipFile.CreateFromDirectory(directory, archive);
                }

                await update("Sending archive by DM...");
                await SendArchive(recipient, archive);

                if (generate)
                {
                    var seed = Path.GetFileNameWithoutExtension(archive)[3..];
                    var destination = SeedFiles.GetSeedDirectory(seed);
                    foreach (var file in SeedFiles.GetFiles(directory))
                        File.Move(file, Path.Combine(destination, Path.GetFileName(file)), true);
                    SeedFiles.NotifyFilesChanged(destination);
                }
                Directory.Delete(directory, true);
                SeedFiles.NotifyFilesChanged(directory);
            }
            finally { Directory.Delete(work, true); }
        }
    }
}
