using System;
using System.IO;

namespace VibeUsage.App.Shell;

/// <summary>
/// One line per shell decision (tray, open, close and why, activation), so a
/// tester follows the steps and the log explains what happened. Other
/// programs' windows appear by class name only, never by title; no input,
/// settings values or credentials are written.
/// The product's local logs\shell.log rolls over to shell.old.log past 1 MB at start.
/// The caller never waits for the disk (<see cref="WriteQueue"/>, #158): the time is the call's,
/// the line reaches the file a moment later, and the process ending waits for the last ones
/// (<see cref="Flush"/>).
/// </summary>
internal static class ShellLog
{
    private const long MaxBytes = 1024 * 1024;
    private static string dir = Path.Combine(AppIdentity.LocalData, "logs");

    /// <summary>The files written off the UI thread, in order: this log, and the rectangles the CI scripts read.</summary>
    public static WriteQueue Files { get; } = new((what, ms) => Append(dir, Stamp($"file write slow: {what} took {ms:F0} ms")));

    public static string FilePath => Path.Combine(dir, "shell.log");

    public static void UseDirectory(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory)) dir = directory;
        try
        {
            var file = new FileInfo(FilePath);
            if (file.Exists && file.Length > MaxBytes) file.MoveTo(Path.Combine(dir, "shell.old.log"), overwrite: true);
        }
        catch (Exception)
        {
            // Logging never takes the app down.
        }
    }

    public static void Write(string line)
    {
        string folder = dir, text = Stamp(line);
        Files.Post("shell.log", () => Append(folder, text));
    }

    /// <summary>
    /// Before the process ends (normally or on an unhandled exception): gives the lines still
    /// waiting up to a second, so a disk that does not answer cannot keep the app from closing.
    /// </summary>
    public static void Flush() => Files.Flush(TimeSpan.FromSeconds(1));

    private static string Stamp(string line) =>
        $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {line}{Environment.NewLine}";

    private static void Append(string folder, string text)
    {
        // A second start of the exe appends to the same file at the same
        // moment (「asked the running app to open the panel」); the file is
        // held for a few milliseconds, so wait for it rather than drop the line.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder, "shell.log"), text);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                System.Threading.Thread.Sleep(10 * (attempt + 1));
            }
            catch (Exception)
            {
                // Logging never takes the app down.
                return;
            }
        }
    }
}
