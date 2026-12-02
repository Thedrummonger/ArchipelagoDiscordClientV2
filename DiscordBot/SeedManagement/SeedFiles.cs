using ArchipelagoDiscordClientLegacy.Data;
using Discord;
using System.IO.Compression;

namespace ArchipelagoDiscordClientLegacy.SeedManagement
{
    public static class SeedFiles
    {
        public static readonly string BaseDirectory = Path.Combine(Constants.Paths.BaseFilePath, "UniversalTracker");
        private static readonly HttpClient Downloads = new();
        public static event Action<string>? OnFilesChanged;

        internal static void NotifyFilesChanged(string directory) => OnFilesChanged?.Invoke(directory);

        public static string GetSeedDirectory(string seed)
        {
            seed = seed.Replace('/', '_').Replace('\\', '_');
            var directory = Path.Combine(BaseDirectory, "Seeds", "seed-" + seed);
            Directory.CreateDirectory(directory);
            return directory;
        }

        public static string[] GetFiles(string directory) => Directory.GetFiles(directory)
            .Where(IsSupportedFile)
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToArray();

        public static async Task<string[]> Upload(string directory, IEnumerable<IAttachment> attachments)
        {
            List<string> uploaded = [];
            async Task Save(Stream input, string name)
            {
                using var output = File.Create(Path.Combine(directory, name));
                await input.CopyToAsync(output);
                uploaded.Add(name);
            }
            foreach (var attachment in attachments)
            {
                var name = Path.GetFileName(attachment.Filename);
                var isZip = Path.GetExtension(name).Equals(".zip", StringComparison.OrdinalIgnoreCase);
                if (!isZip && !IsSupportedFile(name)) continue;
                using var input = await Downloads.GetStreamAsync(attachment.Url);
                if (isZip)
                {
                    using var zip = new ZipArchive(input, ZipArchiveMode.Read);
                    foreach (var entry in zip.Entries)
                    {
                        var entryName = Path.GetFileName(entry.FullName.Replace('\\', '/'));
                        if (!IsSupportedFile(entryName)) continue;
                        using var contents = entry.Open();
                        await Save(contents, entryName);
                    }
                }
                else
                    await Save(input, name);
            }
            if (uploaded.Count > 0) NotifyFilesChanged(directory);
            return uploaded.Distinct().ToArray();
        }

        private static bool IsSupportedFile(string name) => Path.GetExtension(name).ToLowerInvariant() is ".apworld" or ".yaml" or ".yml";
    }
}
