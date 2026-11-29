using System.Text.Json;
using System.Threading;

namespace StickyNotes;

public partial class App
{
    private static Settings ReadSetupSettings() =>
        JsonSerializer.Deserialize<Settings>(File.ReadAllText(ConfigPath)) ?? throw new InvalidDataException(L10n.Text("App.xaml.Text04"));

    internal static async Task<bool> SaveSetupAsync(Settings selected, Settings? previous, Func<bool> confirmExit,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (TrySaveSetup(selected, previous)) return true;
        // Another setup window may only hold the write lock for a moment.
        await Task.Delay(200, token);
        token.ThrowIfCancellationRequested();
        if (TrySaveSetup(selected, previous)) return true;
        if (!confirmExit()) return false;
        try
        {
            await AppCommandPipe.Send(CommandPipeName, AppCommands.All.Single(c => c.Id == "exit"));
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            if (TrySaveSetup(selected, previous)) return true;
            throw new InvalidOperationException(L10n.Text("Setup.CloseApp"), ex);
        }
        // The pipe acknowledges receipt before the app has saved notes and released its mutex.
        for (var attempt = 0; attempt < 32; attempt++)
        {
            await Task.Delay(250, token);
            token.ThrowIfCancellationRequested();
            if (TrySaveSetup(selected, previous)) return true;
        }
        throw new InvalidOperationException(L10n.Text("Setup.CloseApp"));
    }

    internal static bool TrySaveSetup(Settings selected, Settings? previous)
    {
        using var guard = new Mutex(false, DesktopMutexName);
        bool AlreadySaved(Settings current) => current.ObsidianTasksEnabled &&
            SamePath(current.ObsidianVaultFolder, selected.ObsidianVaultFolder) && SamePath(current.ObsidianCli, selected.ObsidianCli) &&
            ObsidianTasksClient.VaultName(current) == selected.ObsidianVaultId && current.ObsidianNotesFolder == selected.ObsidianNotesFolder;
        try { if (!guard.WaitOne(0)) return File.Exists(ConfigPath) && AlreadySaved(ReadSetupSettings()); }
        catch (AbandonedMutexException) { /* This thread acquired the abandoned mutex. */ }
        try
        {
            Directory.CreateDirectory(DataDirectory);
            if (!File.Exists(ConfigPath))
            {
                if (previous is not null) throw new InvalidOperationException(L10n.Text("NoteBrowser.SettingsChanged"));
                WriteSettings(selected, overwrite: false);
                return true;
            }
            var current = ReadSetupSettings();
            if (AlreadySaved(current)) return true;
            if (previous is null || !Settings.SameSource(previous, current) || previous.ObsidianCli != current.ObsidianCli ||
                previous.ObsidianNotesFolder != current.ObsidianNotesFolder)
                throw new InvalidOperationException(L10n.Text("NoteBrowser.SettingsChanged"));
            if (current.AdditionalVaults.Any(v => SamePath(v.Folder, selected.ObsidianVaultFolder)))
                throw new InvalidOperationException(L10n.Text("Vault.Duplicate"));
            var sameVault = current.ObsidianTasksEnabled && SamePath(current.ObsidianVaultFolder, selected.ObsidianVaultFolder);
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
            return true;
        }
        finally { guard.ReleaseMutex(); }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
