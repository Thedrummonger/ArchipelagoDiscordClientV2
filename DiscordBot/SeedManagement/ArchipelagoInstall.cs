using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

namespace ArchipelagoDiscordClientLegacy.SeedManagement
{
    public static class ArchipelagoInstall
    {
        public static readonly string InstallDirectory = Path.Combine(SeedFiles.BaseDirectory, "Archipelago");
        private static string? Launcher;
        private static string? Bubblewrap;
        public static string? LauncherPath => Launcher;

        public static void Initialize()
        {
            Directory.CreateDirectory(InstallDirectory);
            if (!OperatingSystem.IsLinux()) return;

            Bubblewrap = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(path => Path.Combine(path, "bwrap")).FirstOrDefault(File.Exists);
            Launcher = Directory.EnumerateFiles(InstallDirectory, "ArchipelagoLauncher", SearchOption.AllDirectories).FirstOrDefault();
            if (Launcher is not null) return;

            var archive = Directory.EnumerateFiles(InstallDirectory, "*", SearchOption.AllDirectories)
                .FirstOrDefault(path => path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase));
            if (archive is null) return;

            using var input = File.OpenRead(archive);
            if (archive.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
                TarFile.ExtractToDirectory(input, InstallDirectory, true);
            else
            {
                using var gzip = new GZipStream(input, CompressionMode.Decompress);
                TarFile.ExtractToDirectory(gzip, InstallDirectory, true);
            }
            Launcher = Directory.EnumerateFiles(InstallDirectory, "ArchipelagoLauncher", SearchOption.AllDirectories).FirstOrDefault();
        }

        public static string? UnavailableReason => !OperatingSystem.IsLinux() ? "This feature requires Linux."
            : Bubblewrap is null ? "Bubblewrap (bwrap) is not installed."
            : Launcher is null ? $"Place the Archipelago install or tarball in {InstallDirectory} and restart the bot."
            : null;

        internal static ProcessStartInfo CreateSandbox(string directory, string work)
        {
            var profile = Path.Combine(work, "Archipelago");
            var worlds = Path.Combine(profile, "worlds");
            var players = Path.Combine(profile, "Players");
            Directory.CreateDirectory(worlds);
            Directory.CreateDirectory(players);
            foreach (var file in SeedFiles.GetFiles(directory))
            {
                var folder = Path.GetExtension(file).Equals(".apworld", StringComparison.OrdinalIgnoreCase) ? worlds : players;
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
            var install = Path.GetDirectoryName(Launcher!)!;
            var manifest = Path.Combine(install, "manifest.json");
            if (File.Exists(manifest)) File.Copy(manifest, Path.Combine(profile, "manifest.json"));
            var start = new ProcessStartInfo(Bubblewrap!)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            void Add(params string[] arguments)
            {
                foreach (var argument in arguments) start.ArgumentList.Add(argument);
            }
            Add("--die-with-parent", "--new-session", "--unshare-user", "--unshare-pid", "--unshare-ipc", "--unshare-uts",
                "--cap-drop", "ALL", "--clearenv", "--setenv", "PATH", "/usr/bin:/bin", "--setenv", "LANG", "C.UTF-8",
                "--setenv", "HOME", "/work", "--setenv", "XDG_DATA_HOME", "/work");
            foreach (var path in new[] { "/usr", "/bin", "/lib", "/lib64", "/etc/ssl", "/etc/resolv.conf", "/etc/hosts", "/etc/nsswitch.conf", "/etc/ld.so.cache" })
                if (Directory.Exists(path) || File.Exists(path)) Add("--ro-bind", path, path);
            Add("--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp",
                "--ro-bind", install, "/ap", "--ro-bind", worlds, "/ap/custom_worlds",
                "--ro-bind", players, "/ap/Players",
                "--bind", work, "/work", "--ro-bind", worlds, "/work/Archipelago/worlds",
                "--ro-bind", players, "/work/Archipelago/Players", "--chdir", "/work",
                "/ap/ArchipelagoLauncher");
            return start;
        }
    }
}
