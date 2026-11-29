using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.IO.Compression;
using System.Threading;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace StickyNotes;

internal sealed record QueryTaskTarget(int OutputLine, string Path, int Line, string Hash);
internal sealed record TasksOutput(string? Markdown, string? Error, QueryTaskTarget[]? Tasks = null);
internal sealed record TasksResponse(string Version, TasksOutput[] Results);

internal static class ObsidianTasksClient
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private const string Marker = "STICKY_TASKS_PREVIEW:";
    private static readonly string Script = Compress(ReadScript("TasksCompatibility") + " " + ReadScript("QueryTaskTargets") + " " + ReadScript("TasksBridge"));
    private static readonly string DataviewScript = Compress(ReadScript("QueryTaskTargets") + " " + ReadScript("DataviewBridge"));
    private static readonly string NotesScript = Compress(ReadScript("TasksCompatibility") + " " + ReadScript("NotesBridge"));
    private static readonly string TaskCheckboxScript = Compress(ReadScript("TasksCompatibility") + " " + ReadScript("TaskCheckboxBridge"));
    private static readonly string DailyScript = Compress(ReadScript("DailyBridge"));
    private static readonly string FoldersScript = Compress(ReadScript("FoldersBridge"));
    private static string Compress(string value)
    {
        using var output = new MemoryStream();
        using (var zip = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
            zip.Write(Encoding.UTF8.GetBytes(value));
        return Convert.ToBase64String(output.ToArray());
    }

    private static string ReadScript(string name)
    {
        using var stream = typeof(ObsidianTasksClient).Assembly.GetManifestResourceStream("StickyNotes." + name + ".js")!;
        using var reader = new StreamReader(stream);
        // The bridge deliberately uses no inline comments, so whole-line comments can be removed.
        return string.Join(" ", reader.ReadToEnd().Split('\n').Select(s => s.Trim()).Where(s => !s.StartsWith("//")));
    }

    internal static string RelativeNotePath(string root, string note)
    {
        if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(note))
            throw new InvalidOperationException(L10n.Text("TasksPreview.VaultRequired"));
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(note));
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar) ||
            !relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L10n.Text("TasksPreview.OutsideVault"));
        return relative.Replace('\\', '/');
    }

    internal static string BuildCode(string root, string path, string[] queries)
    {
        if (queries.Length > 20 || queries.Sum(q => q.Length) > 8000)
            throw new InvalidOperationException(L10n.Text("TasksPreview.QueryLimit"));
        return BuildRequestCode(new { root, path, queries }, Script, enforceLimit: false);
    }

    internal static string BuildRequestCode(object request, bool notes = false)
        => BuildRequestCode(request, notes ? NotesScript : Script);

    internal static string BuildDataviewCode(string root, string path, string[] queries)
    {
        if (queries.Length > 20 || queries.Sum(q => q.Length) > 8000)
            throw new InvalidOperationException(L10n.Text("DataviewPreview.QueryLimit"));
        return BuildRequestCode(new { root, path, queries }, DataviewScript, enforceLimit: false);
    }

    private static string? DataviewError(string? error) => error switch
    {
        "STICKY_DATAVIEW_MissingPlugin" => L10n.Text("DataviewPreview.MissingPlugin"),
        "STICKY_DATAVIEW_UnsupportedApi" => L10n.Text("DataviewPreview.UnsupportedApi"),
        "STICKY_DATAVIEW_Loading" => L10n.Text("DataviewPreview.Loading"),
        "STICKY_DATAVIEW_UnsupportedQuery" => L10n.Text("DataviewPreview.UnsupportedQuery"),
        "STICKY_DATAVIEW_InvalidResponse" => L10n.Text("DataviewPreview.InvalidResponse"),
        "STICKY_DATAVIEW_OutputLimit" => L10n.Text("DataviewPreview.OutputLimit"),
        "STICKY_DATAVIEW_QueryLimit" => L10n.Text("DataviewPreview.QueryLimit"),
        _ => error
    };

    internal static TasksResponse ParseDataviewResponse(string output, int count)
    {
        var response = ParseResponse(output, count);
        return response with { Results = response.Results.Select(r => r with { Error = DataviewError(r.Error) }).ToArray() };
    }

    internal static async Task<TasksResponse> QueryDataviewAsync(Settings settings, string note, string[] queries, CancellationToken token)
    {
        var relative = RelativeNotePath(settings.ObsidianVaultFolder, note);
        var root = Path.GetFullPath(settings.ObsidianVaultFolder).TrimEnd('\\', '/');
        using var command = PrepareQueryCommand(settings, root, relative, queries, dataview: true);
        return ParseDataviewResponse(await ExecuteAsync(settings, command.Code, token).ConfigureAwait(false), queries.Length);
    }

    internal static string BuildDailyCode(object request) => BuildRequestCode(request, DailyScript);
    internal static NoteCommand PrepareFolderCommand(Settings settings, object request)
        => PrepareCommand(settings, request, FoldersScript);

    private static string BuildRequestCode(object request, string script, bool enforceLimit = true)
    {
        var payload = Compress(JsonSerializer.Serialize(request));
        // Only the shipped adapter is evaluated as code. Note text stays compressed JSON data.
        var code = "(async()=>{try{const request=JSON.parse(require('zlib').inflateSync(Buffer.from('" + payload +
            "','base64')).toString('utf8'));const run=eval(require('zlib').inflateSync(Buffer.from('" + script +
            "','base64')).toString('utf8')+';stickyTasksPreview');return '" + Marker + "'+JSON.stringify(await run(request));}" +
            "catch(e){return '" + Marker + "'+JSON.stringify({error:String(e.message||e)});}})()";
        if (enforceLimit && code.Length > 3500) throw new InvalidOperationException(L10n.Text("CliNote.CommandLimit"));
        return code;
    }

    internal sealed class NoteCommand(string code, FileStream? transfer = null, string? temporaryPath = null) : IDisposable
    {
        internal string Code { get; } = code;
        internal string? TemporaryPath { get; } = temporaryPath;
        public void Dispose() => transfer?.Dispose();
    }

    internal static NoteCommand PrepareNoteCommand(Settings settings, object request)
        => PrepareCommand(settings, request, NotesScript);

    internal static NoteCommand PrepareTaskCheckboxCommand(Settings settings, object request)
        => PrepareCommand(settings, request, TaskCheckboxScript);

    internal static NoteCommand PrepareQueryCommand(Settings settings, string root, string path, string[] queries, bool dataview)
    {
        if (queries.Length > 20 || queries.Sum(q => q.Length) > 8000)
            throw new InvalidOperationException(L10n.Text(dataview ? "DataviewPreview.QueryLimit" : "TasksPreview.QueryLimit"));
        return PrepareCommand(settings, new { root, path, queries }, dataview ? DataviewScript : Script);
    }

    private static NoteCommand PrepareCommand(Settings settings, object request, string script)
    {
        var vault = VaultName(settings);
        var inline = BuildRequestCode(request, script, enforceLimit: false);
        if (inline.Length <= 3500 && CommandFits(vault, inline)) return new(inline);

        // Only this user's Obsidian can read the transfer. CreateNew prevents replacement,
        // read-only sharing prevents modification, and DeleteOnClose also covers process exit.
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        var path = Path.Combine(Path.GetTempPath(), "StickyNotes-CLI-" + Guid.NewGuid().ToString("N") + ".tmp");
        var transfer = new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl,
            FileShare.Read, 4096, FileOptions.DeleteOnClose, security);
        try
        {
            // The request remains JSON data. Only the bundled bridge is evaluated, after
            // verifying the exact bytes produced here; no note content enters the CLI arguments.
            var bytes = Convert.FromBase64String(Compress(JsonSerializer.Serialize(new { request, script })));
            transfer.Write(bytes);
            transfer.Flush();
            var location = Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var code = "(async()=>{try{const bytes=require('fs').readFileSync(Buffer.from('" + location +
                "','base64').toString('utf8'));if(require('crypto').createHash('sha256').update(bytes).digest('hex')!=='" + hash +
                "')throw Error('Invalid note transfer');const data=JSON.parse(require('zlib').inflateSync(bytes).toString('utf8'));" +
                "const run=eval(require('zlib').inflateSync(Buffer.from(data.script,'base64')).toString('utf8')+';stickyTasksPreview');" +
                "return '" + Marker + "'+JSON.stringify(await run(data.request));}catch(e){return '" + Marker +
                "'+JSON.stringify({error:String(e.message||e)});}})()";
            ValidateCommand(vault, code);
            return new(code, transfer, path);
        }
        catch { transfer.Dispose(); throw; }
    }

    internal static string VaultName(Settings settings)
    {
        var root = string.IsNullOrWhiteSpace(settings.ObsidianVaultFolder) ? "" : Path.GetFullPath(settings.ObsidianVaultFolder).TrimEnd('\\', '/');
        return string.IsNullOrWhiteSpace(settings.ObsidianVaultId) ? (root.Length == 0 ? "" : new DirectoryInfo(root).Name) : settings.ObsidianVaultId.Trim();
    }

    private static bool CommandFits(string vault, string code)
        => Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(new[] { "vault=" + vault, "eval", "code=" + code })) + 512 <= 4000;

    internal static void ValidateCommand(string vault, string code)
    {
        // Obsidian 1.14.4 can parse partial pipe data as a complete JSON message.
        // Budget the serialized arguments plus framing below 4 KiB; reject before launching CLI.
        if (!CommandFits(vault, code))
            throw new InvalidOperationException(L10n.Text("CliNote.CommandLimit"));
    }

    internal static TasksResponse ParseResponse(string output, int count)
    {
        using var doc = ParseEnvelope(output);
        var response = doc.RootElement.Deserialize<TasksResponse>(Json);
        if (response is null || string.IsNullOrWhiteSpace(response.Version) || response.Results is null || response.Results.Length != count ||
            response.Results.Any(r => r is null || (r.Markdown is null && r.Error is null)))
            throw new InvalidOperationException(L10n.Text("TasksPreview.NoResponse"));
        foreach (var result in response.Results)
        {
            var outputLines = result.Markdown?.Count(c => c == '\n') + 1 ?? 0;
            if (result.Tasks is { } targets && (targets.Length > 1000 || targets.Any(t => t is null ||
                t.OutputLine < 0 || t.OutputLine >= outputLines || t.Line < 0 || t.Line > 2000000 ||
                string.IsNullOrEmpty(t.Path) || StickyFolderPath.Normalize(t.Path) != t.Path || !t.Path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
                t.Hash is null || !System.Text.RegularExpressions.Regex.IsMatch(t.Hash, "^cli:[0-9a-f]{64}$"))))
                throw new InvalidOperationException(L10n.Text("TasksPreview.NoResponse"));
        }
        return response with { Results = response.Results.Select(r => r with { Error = TasksError(r.Error) }).ToArray() };
    }

    private static string? TasksError(string? error)
    {
        const string update = "STICKY_TASKS_UPDATE_REQUIRED:";
        if (error?.StartsWith(update, StringComparison.Ordinal) == true)
            return L10n.Format("TasksPreview.UpdateRequired", error[update.Length..]);
        return error == "STICKY_TASKS_UNSUPPORTED_API" ? L10n.Text("TasksPreview.UnsupportedApi") : error;
    }

    internal static JsonDocument ParseEnvelope(string output)
    {
        // Obsidian may write startup diagnostics before its single-line eval result.
        var line = output.Split('\n').LastOrDefault(l => l.StartsWith("=> " + Marker, StringComparison.Ordinal) || l.StartsWith(Marker, StringComparison.Ordinal));
        if (line is null) throw new InvalidOperationException(L10n.Text("TasksPreview.NoResponse"));
        var json = line[(line.IndexOf(Marker, StringComparison.Ordinal) + Marker.Length)..].Trim();
        var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("error", out var error))
        {
            var message = error.GetString(); doc.Dispose();
            if (message == "STICKY_CONFLICT") throw new ConflictException(L10n.Text("NoteStore.Text01"));
            if (message is "STICKY_DAILY_DISABLED" or "STICKY_DAILY_UNSUPPORTED" or "STICKY_DAILY_PATH")
                throw new InvalidOperationException(L10n.Text("CliDaily." + message[13..]));
            throw new InvalidOperationException(TasksError(DataviewError(message)));
        }
        return doc;
    }

    public static async Task<TasksResponse> QueryAsync(Settings settings, string note, string[] queries, CancellationToken token)
    {
        var relative = RelativeNotePath(settings.ObsidianVaultFolder, note);
        var root = Path.GetFullPath(settings.ObsidianVaultFolder).TrimEnd('\\', '/');
        using var command = PrepareQueryCommand(settings, root, relative, queries, dataview: false);
        return ParseResponse(await ExecuteAsync(settings, command.Code, token).ConfigureAwait(false), queries.Length);
    }

    internal static async Task<string> ExecuteAsync(Settings settings, string code, CancellationToken token)
    {
        var cli = settings.ObsidianCli.Trim();
        var vault = VaultName(settings);
        ValidateCommand(vault, code);
        if (!Path.IsPathFullyQualified(cli) || !File.Exists(cli) ||
            !Path.GetFileName(cli).Equals("Obsidian.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L10n.Text("TasksPreview.CliRequired"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        await Gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            // CLI can launch Obsidian itself. This preview requires an already running app.
            var running = Process.GetProcessesByName("Obsidian");
            try { if (running.Length == 0) throw new InvalidOperationException(L10n.Text("TasksPreview.NotRunning")); }
            finally { foreach (var process in running) process.Dispose(); }
            var start = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            if (vault.Length > 0) start.ArgumentList.Add("vault=" + vault);
            start.ArgumentList.Add("eval");
            start.ArgumentList.Add("code=" + code);
            using var child = Process.Start(start) ?? throw new InvalidOperationException(L10n.Text("TasksPreview.NoResponse"));
            using var stop = timeout.Token.Register(() => { try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
            var stdout = ReadBounded(child.StandardOutput, timeout.Token);
            var stderr = ReadBounded(child.StandardError, timeout.Token);
            try
            {
                await Task.WhenAll(stdout, stderr).WaitAsync(timeout.Token).ConfigureAwait(false);
                await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (child.ExitCode != 0) throw new InvalidOperationException(L10n.Text("TasksPreview.NoResponse") + "\n" + (await stderr)[..Math.Min((await stderr).Length, 2000)]);
                return await stdout.ConfigureAwait(false);
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
            }
        }
        finally { Gate.Release(); }
    }

    private static async Task<string> ReadBounded(StreamReader reader, CancellationToken token)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            if (result.Length + count > 4_500_000) throw new InvalidOperationException(L10n.Text("TasksPreview.OutputLimit"));
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }
}
