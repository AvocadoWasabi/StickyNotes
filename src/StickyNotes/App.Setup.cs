using System.Text.Json;
using System.Threading;

namespace StickyNotes;

public partial class App
{
    private static Settings ReadSetupSettings() =>
        JsonSerializer.Deserialize<Settings>(File.ReadAllText(ConfigPath)) ?? throw new InvalidDataException(L10n.Text("App.xaml.Text04"));

    internal static void SaveSetup(Settings selected, Settings? previous)
    {
        using var guard = new Mutex(false, DesktopMutexName);
        try { if (!guard.WaitOne(0)) throw new InvalidOperationException(L10n.Text("Setup.CloseApp")); }
        catch (AbandonedMutexException) { /* This thread acquired the abandoned mutex. */ }
        try
        {
            Directory.CreateDirectory(DataDirectory);
            if (previous is null)
            {
                if (File.Exists(ConfigPath)) throw new InvalidOperationException(L10n.Text("NoteBrowser.SettingsChanged"));
                WriteSettings(selected, overwrite: false);
                return;
            }
            var current = ReadSetupSettings();
            if (!Settings.SameSource(previous, current) || previous.ObsidianCli != current.ObsidianCli ||
                previous.ObsidianNotesFolder != current.ObsidianNotesFolder)
                throw new InvalidOperationException(L10n.Text("NoteBrowser.SettingsChanged"));
            bool SameRoot(string a, string b) => string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            if (current.AdditionalVaults.Any(v => SameRoot(v.Folder, selected.ObsidianVaultFolder)))
                throw new InvalidOperationException(L10n.Text("Vault.Duplicate"));
            var sameVault = current.ObsidianTasksEnabled && SameRoot(current.ObsidianVaultFolder, selected.ObsidianVaultFolder);
            var linked = current.Windows.Concat(current.RecentlyClosedWindows).Where(w => w.VaultId == Settings.MainVaultId).ToArray();
            if (!sameVault && linked.Length > 0)
            {
                // Existing notes (including relative daily links) must still resolve against their original source.
                var old = current.GetVaultProfiles()[0];
                old.Id = Guid.NewGuid().ToString("N");
                if (old.UseCli && string.IsNullOrWhiteSpace(old.CliTarget))
                    old.CliTarget = ObsidianTasksClient.VaultName(current);
                current.AdditionalVaults.Add(old);
                foreach (var placement in linked) placement.VaultId = old.Id;
            }
            if (!sameVault || string.IsNullOrWhiteSpace(current.MainVaultName)) current.MainVaultName = selected.MainVaultName;
            current.ObsidianTasksEnabled = true;
            current.ObsidianCli = selected.ObsidianCli;
            current.ObsidianVaultFolder = selected.ObsidianVaultFolder;
            current.ObsidianVaultId = selected.ObsidianVaultId;
            current.ObsidianNotesFolder = selected.ObsidianNotesFolder;
            WriteSettings(current, overwrite: true);
        }
        finally { guard.ReleaseMutex(); }
    }
}
