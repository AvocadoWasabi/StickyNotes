using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using StickyNotes;
using StickyNotes.Core;

internal static partial class Program
{
    private static void InstallerSetupTests(string root)
    {
        var app = App.Current;
        var originalSource = app.NoteSources;
        var originalDirectory = App.DataDirectory;
        var dataDirectory = typeof(App).GetProperty(nameof(App.DataDirectory))!;
        var vault = Path.Combine(root, "setup-vault");
        var envelope = "STICKY_TASKS_PREVIEW:" + JsonSerializer.Serialize(new { root = vault, name = "My Vault" });
        try
        {
            foreach (var mode in new[] { -1, 0, 1, 2 })
            {
                var directory = Directory.CreateDirectory(Path.Combine(root, "setup-" + mode)).FullName;
                dataDirectory.SetValue(null, directory);
                var path = Path.Combine(directory, "settings.json");
                var response = new TaskCompletionSource<string>();
                app.NoteSources = settings => new NoteSource(settings, true, (_, _, _) => response.Task);
                var window = new ObsidianSetupWindow(app);
                var controls = LogicalDescendants(window).ToArray();
                var fetch = controls.OfType<Button>().Single(b => Equals(b.Content, L10n.Text("Setup.Check")));
                var save = controls.OfType<Button>().Single(b => Equals(b.Content, L10n.Text("Setup.Save")));
                var inputs = controls.OfType<TextBox>().ToArray();
                var target = inputs[1];
                var choice = controls.OfType<ComboBox>().Single();
                void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var options = controls.OfType<Expander>().Single();
                window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Check(!options.IsExpanded && !fetch.IsEnabled && !save.IsEnabled, "installer: first display looks up the vault with advanced fields collapsed");
                if (mode == 0)
                {
                    response.SetResult(envelope);
                    WaitFor(() => save.IsEnabled, "installer: automatic lookup enables confirmation without input");
                    Check(!options.IsExpanded && fetch.Visibility == Visibility.Collapsed && !File.Exists(path),
                        "installer: default vault only needs confirmation");
                }
                else
                {
                    options.IsExpanded = true;
                    target.Text = "changed";
                    response.SetResult(envelope);
                    Check(!save.IsEnabled && !File.Exists(path), "installer: changing the target invalidates the pending lookup");
                    response = new TaskCompletionSource<string>();
                    Click(fetch);
                    options.IsExpanded = false;
                    response.SetException(new IOException("offline"));
                    WaitFor(() => fetch.IsEnabled, "installer: failed lookup allows retry");
                    Check(!save.IsEnabled && fetch.Visibility == Visibility.Visible && controls.OfType<TextBlock>().Any(t => t.Text.Contains("offline")), "installer: connection error and retry are visible");
                    options.IsExpanded = true;
                    target.Text = mode == 2 ? "explicit-id" : "";
                    response = new TaskCompletionSource<string>();
                    Click(fetch);
                    response.SetResult(envelope);
                    WaitFor(() => save.IsEnabled, "installer: confirmed vault enables save");
                }
                Check(!File.Exists(path) && !Directory.Exists(vault), "installer: lookup is read-only");
                if (mode < 0)
                {
                    window.Close();
                    Check(!File.Exists(path), "installer: closing discards settings");
                    continue;
                }
                choice.SelectedIndex = mode;
                if (mode == 2)
                {
                    inputs.Last().Text = "Work/Sticky";
                    options.IsExpanded = false;
                    Check(controls.OfType<TextBlock>().Any(t => t.Text == L10n.Format("StickyFolder.Current", "Work/Sticky")),
                        "installer: collapsed form identifies the selected custom folder");
                    options.IsExpanded = true;
                    Click(save);
                    Check(!Directory.Exists(vault) && !File.Exists(path), "installer: a missing custom folder can be corrected without creating files");
                    Directory.CreateDirectory(Path.Combine(vault, "Work", "Sticky"));
                }
                window.Dispatcher.BeginInvoke(new Action(() => Click(save)));
                window.ShowDialog();
                var saved = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))!;
                Check(saved.MainVaultName == "My Vault" && saved.ObsidianVaultFolder == vault &&
                    saved.DefaultDailyVaultId == Settings.MainVaultId && saved.ObsidianVaultId == (mode == 2 ? "explicit-id" : "My Vault") &&
                    saved.ObsidianNotesFolder == (mode == 0 ? null : mode == 1 ? "." : "Work/Sticky"),
                    "installer: persists confirmed main vault and folder choice " + mode);
                var before = File.ReadAllBytes(path);
                try { App.WriteSettings(new Settings(), overwrite: false); } catch (IOException) { }
                Check(File.ReadAllBytes(path).SequenceEqual(before) && (!Directory.Exists(vault) || !Directory.EnumerateFiles(vault, "*", SearchOption.AllDirectories).Any()),
                    "installer: protects existing profile and vault contents");
            }
            var existing = new Settings {
                MainVaultName = "Work", ObsidianVaultId = "work-id", ObsidianVaultFolder = vault,
                ObsidianNotesFolder = "Work/Sticky", ShowInTaskbar = true, Language = "ja",
                Windows = [new() { Path = "note.md" }], RecentlyClosedWindows = [new() { Daily = true }],
                AdditionalVaults = [new() { Id = "other", Name = "Other", Folder = Path.Combine(root, "other") }],
                DefaultDailyVaultId = "other"
            };
            App.WriteSettings(existing, overwrite: true);
            var configPath = Path.Combine(App.DataDirectory, "settings.json");
            var original = File.ReadAllBytes(configPath);
            var manual = new ObsidianSetupWindow(app, existing);
            manual.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            var fields = LogicalDescendants(manual).ToArray();
            WaitFor(() => fields.OfType<ComboBox>().Single().IsEnabled, "manual setup: lookup completes");
            Check(fields.OfType<TextBox>().Any(t => t.Text == "work-id") &&
                fields.OfType<ComboBox>().Single().SelectedIndex == 2 && fields.OfType<TextBox>().Any(t => t.Text == "Work/Sticky"),
                "manual setup: current target and note folder are prefilled");
            manual.Close();
            Check(File.ReadAllBytes(configPath).SequenceEqual(original), "manual setup: preview leaves the existing file byte-for-byte intact");
            var edit = new Settings { MainVaultName = "My Vault", ObsidianVaultFolder = vault, ObsidianVaultId = "work-id", ObsidianNotesFolder = "." };
            using var acquired = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var running = Task.Run(() =>
            {
                using var mutex = new Mutex(true, App.DesktopMutexName);
                acquired.Set(); release.Wait(); mutex.ReleaseMutex();
            });
            acquired.Wait();
            try
            {
                App.SaveSetup(edit, existing);
                throw new Exception("Expected running app to keep ownership of settings");
            }
            catch (InvalidOperationException ex) { Check(ex.Message == L10n.Text("Setup.CloseApp") && File.ReadAllBytes(configPath).SequenceEqual(original),
                "manual setup: explains how to exit the running app without changing its settings"); }
            finally { release.Set(); running.GetAwaiter().GetResult(); }
            App.SaveSetup(edit, existing);
            var updated = JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath))!;
            Check(updated.MainVaultName == "Work" && updated.ShowInTaskbar && updated.Language == "ja" &&
                updated.DefaultDailyVaultId == "other" && updated.AdditionalVaults.Single().Id == "other" &&
                updated.ObsidianNotesFolder == "." && updated.Windows.Single().Path == "note.md" &&
                updated.RecentlyClosedWindows.Single().Daily, "manual setup: saving preserves unrelated preferences, windows and history");
            try { App.SaveSetup(edit, existing); throw new Exception("Expected a stale settings error"); }
            catch (InvalidOperationException) { }
            edit.ObsidianVaultFolder = Path.Combine(root, "new-vault"); edit.ObsidianVaultId = "new-id";
            App.SaveSetup(edit, updated);
            var switched = JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath))!;
            Check(switched.ForVault(switched.Windows.Single().VaultId).ObsidianVaultFolder == vault &&
                switched.ForVault(switched.RecentlyClosedWindows.Single().VaultId).ObsidianVaultId == "work-id",
                "manual setup: existing note links keep their original vault after switching");
        }
        finally { dataDirectory.SetValue(null, originalDirectory); app.NoteSources = originalSource; }
    }
}
