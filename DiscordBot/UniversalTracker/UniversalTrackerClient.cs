using Archipelago.MultiClient.Net;
using ArchipelagoDiscordClientLegacy.Data;
using ArchipelagoDiscordClientLegacy.SeedManagement;
using System.Diagnostics;
using System.IO.Compression;

namespace ArchipelagoDiscordClientLegacy.UniversalTracker
{
    public static class UniversalTrackerClient
    {
        public const string MissingWorldMessage = "Upload the Universal Tracker APWorld for this seed before requesting in-logic checks.";

        public static bool HasTrackerWorld(string directory)
        {
            if (!Directory.Exists(directory)) return false;
            foreach (var file in Directory.EnumerateFiles(directory).Where(path => Path.GetExtension(path).Equals(".apworld", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    using var world = ZipFile.OpenRead(file);
                    if (world.GetEntry("tracker/__init__.py") is not null) return true;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { }
            }
            return false;
        }

        public static async Task<string[]> GetInLogic(Sessions.ActiveBotSession session, ArchipelagoSession player)
        {
            var directory = SeedFiles.GetSeedDirectory(session.ArchipelagoSession.RoomState.Seed);
            if (!HasTrackerWorld(directory)) throw new InvalidOperationException(MissingWorldMessage);
            var work = Path.Combine(SeedFiles.BaseDirectory, "Work", Guid.NewGuid().ToString("N"));
            try
            {
                var start = ArchipelagoInstall.CreateSandbox(directory, work);
                await File.WriteAllTextAsync(Path.Combine(work, "host.yaml"),
                    "universal_tracker:\n  player_files_path: /work/Archipelago/Players\n  include_region_name: false\n  include_location_name: true\n");
                var address = player.Socket.Uri.Scheme == "unspecified" ? player.Socket.Uri.Authority
                    : player.Socket.Uri.GetLeftPart(UriPartial.Authority);
                foreach (var argument in new[] { "Universal Tracker", "--", "--nogui", "--list", "--connect", address, "--name", player.Players.ActivePlayer.Name })
                    start.ArgumentList.Add(argument);
                if (!string.IsNullOrEmpty(session.ConnectionInfo.Password))
                {
                    start.ArgumentList.Add("--password");
                    start.ArgumentList.Add(session.ConnectionInfo.Password);
                }

                using var process = Process.Start(start)!;
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                try { await process.WaitForExitAsync(timeout.Token); }
                finally { if (!process.HasExited) process.Kill(true); }
                var text = await output;
                var errors = await error;
                if (process.ExitCode != 0) throw new InvalidOperationException($"UT exited with code {process.ExitCode}.\n{text}\n{errors}");

                var locations = player.Locations.AllMissingLocations
                    .Select(id => player.Locations.GetLocationNameFromId(id, player.Players.ActivePlayer.Game)).ToHashSet();
                return (text + "\n" + errors).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim())
                    .Select(line => locations.Contains(line) ? line : line.Contains(" | ") ? line[(line.IndexOf(" | ", StringComparison.Ordinal) + 3)..].Trim() : line)
                    .Where(locations.Contains).Distinct().ToArray();
            }
            finally { Directory.Delete(work, true); }
        }
    }
}
