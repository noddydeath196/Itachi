using System.Diagnostics;
using System.Text;
using Itachi.Core.Guardian;

namespace Itachi.Hands;

/// <summary>Running code and writing its files, inside the owner's own folders. Every call still passes the guardian first.</summary>
public static class Code
{
    static readonly HashSet<string> Text = [.. ".py .pyw .js .mjs .cjs .ts .tsx .jsx .cs .csx .c .h .cpp .hpp .cc .java .kt .go .rs .rb .php .swift .lua .pl .r .sql .html .htm .css .scss .sass .less .vue .svelte .json .jsonc .md .txt .yml .yaml .toml .ini .cfg .conf .xml .csv .tsv .sh .bash .bat .cmd .ps1 .csproj .sln .props .targets .gitignore .editorconfig .dockerfile".Split(' ', StringSplitOptions.RemoveEmptyEntries)];
    public const int MaxText = 400_000;
    public const int MaxOutput = 6000;

    public static bool TextFile(string path) => Text.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>True when the full path is inside one of the owner's folders.</summary>
    public static bool Allowed(string path, IEnumerable<string> roots, out string full)
    {
        full = Path.GetFullPath(path);
        foreach (var r in roots)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(r));
            if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <param name="was">The old text, or null when the file is new. Used to undo the write.</param>
    public static Outcome Write(string path, string content, out string? was)
    {
        was = null;
        if (content.Length > MaxText) return new(false, "That is too much text for one file.");
        if (!TextFile(path)) return new(false, $"I only save text and code files, not {Path.GetExtension(path)} files.");
        if (Directory.Exists(path)) return new(false, "That path is a folder, not a file.");
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (File.Exists(path)) was = File.ReadAllText(path);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            var len = new FileInfo(path).Length;
            return new(true, $"Saved {path} ({len} bytes).", content.Length == 0 || len > 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            was = null;
            return new(false, $"I couldn't save {path}. {e.Message}");
        }
    }

    public static Outcome Restore(string path, string? was)
    {
        try
        {
            if (was == null) { if (File.Exists(path)) File.Delete(path); }
            else File.WriteAllText(path, was, new UTF8Encoding(false));
            return new(true, "Restored.", true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(false, e.Message); }
    }

    /// <summary>Runs one command through the Windows shell in the given folder, with a time limit, and returns what it printed.</summary>
    public static async Task<Outcome> Run(string command, string folder, TimeSpan timeout, CancellationToken c)
    {
        if (string.IsNullOrWhiteSpace(command)) return new(false, "No command was given.");
        if (!Directory.Exists(folder)) return new(false, $"The folder {folder} doesn't exist.");
        // cmd.exe does not read backslash-escaped quotes, so the whole line is handed over as it is, inside one pair of quotes.
        var i = new ProcessStartInfo("cmd.exe") { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, Arguments = "/d /s /c \"" + command + "\"" };
        using var p = Process.Start(i);
        if (p == null) return new(false, "The terminal didn't start.");
        var output = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
        using var give = CancellationTokenSource.CreateLinkedTokenSource(c);
        give.CancelAfter(timeout);
        try { await p.WaitForExitAsync(give.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception) { }
            await Task.WhenAny(Task.WhenAll(output, error), Task.Delay(800));
            if (c.IsCancellationRequested) throw;
            return new(false, $"The command was still running after {timeout.TotalSeconds:0} seconds, so I stopped it.");
        }
        var text = ((await output) + "\n" + (await error)).Trim();
        var cut = text.Length > MaxOutput ? text[..MaxOutput] + "\n…(output shortened)" : text;
        var code = p.ExitCode;
        var head = code == 0 ? "The command finished. (exit code 0)" : $"The command failed. (exit code {code})";
        return new(code == 0, $"{head}\n{(cut.Length == 0 ? "(no output)" : cut)}", code == 0);
    }
}
