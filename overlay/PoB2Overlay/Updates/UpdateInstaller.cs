using System.Diagnostics;
using System.IO;

namespace PoB2Overlay.Updates;

/// <summary>
/// Swaps a verified, unpacked release into the install folder. The running overlay starts the NEW build's exe
/// with <c>--apply-update</c>; that process waits for the old one to exit, replaces the files, and starts the
/// updated overlay. Settings, builds and login tokens live in %LOCALAPPDATA%\PoB2Overlay and are never touched,
/// and files in the install folder that aren't part of the release are left alone.
/// </summary>
public static class UpdateInstaller
{
    public const string ApplyArg = "--apply-update";
    public const string UpdatedArg = "--updated";
    public const string BackupDirName = "_update_backup";

    /// <summary>True when the overlay can replace its own files in <paramref name="installDir"/>.</summary>
    public static bool CanWriteTo(string installDir)
    {
        try
        {
            string probe = Path.Combine(installDir, ".update-write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Starts the staged build in apply mode. The caller must shut the overlay down right after.</summary>
    public static void LaunchApply(string stagedDir, string installDir)
    {
        string exe = Path.Combine(stagedDir, UpdateService.ExeName);
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            WorkingDirectory = stagedDir
        };
        psi.ArgumentList.Add(ApplyArg);
        psi.ArgumentList.Add(Path.GetFullPath(installDir));
        psi.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Process.Start(psi);
    }

    /// <summary>
    /// Runs inside the staged build: <c>--apply-update &lt;installDir&gt; &lt;pid&gt;</c>. Returns the process exit code.
    /// </summary>
    public static int RunApply(string[] args, Action<string> showError)
    {
        int idx = Array.IndexOf(args, ApplyArg);
        if (idx < 0 || idx + 2 >= args.Length)
        {
            showError("The update was started without an install folder.");
            return 2;
        }
        string installDir = args[idx + 1];
        _ = int.TryParse(args[idx + 2], out int pid);
        string stagedDir = AppContext.BaseDirectory;

        WaitForExit(pid, TimeSpan.FromSeconds(30));

        string backupDir = Path.Combine(installDir, BackupDirName);
        try
        {
            ApplyFiles(stagedDir, installDir, backupDir);
        }
        catch (Exception ex)
        {
            showError($"The update could not be installed, so the previous version was kept.\n\n{ex.Message}");
            StartOverlay(installDir, null);
            return 1;
        }

        try
        {
            Directory.Delete(backupDir, recursive: true);
        }
        catch
        {
            // Removed on the next update.
        }
        StartOverlay(installDir, UpdatedArg);
        return 0;
    }

    /// <summary>
    /// Replaces every top-level file and folder of <paramref name="stagedDir"/> in <paramref name="installDir"/>.
    /// Replaced items go to <paramref name="backupDir"/> first and are put back if anything fails.
    /// </summary>
    public static void ApplyFiles(string stagedDir, string installDir, string backupDir)
    {
        stagedDir = Path.GetFullPath(stagedDir);
        installDir = Path.GetFullPath(installDir);
        if (Directory.Exists(backupDir))
        {
            Directory.Delete(backupDir, recursive: true);
        }
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(installDir);

        var entries = Directory.GetFileSystemEntries(stagedDir)
            .Select(p => Path.GetFileName(p))
            .Where(name => !string.Equals(name, BackupDirName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var movedToBackup = new List<string>();
        var copied = new List<string>();
        try
        {
            foreach (string name in entries)
            {
                string target = Path.Combine(installDir, name);
                if (File.Exists(target) || Directory.Exists(target))
                {
                    Retry(() => MoveEntry(target, Path.Combine(backupDir, name)));
                    movedToBackup.Add(name);
                }
                copied.Add(name);
                CopyEntry(Path.Combine(stagedDir, name), target);
            }
        }
        catch
        {
            foreach (string name in copied)
            {
                TryDeleteEntry(Path.Combine(installDir, name));
            }
            foreach (string name in movedToBackup)
            {
                try { MoveEntry(Path.Combine(backupDir, name), Path.Combine(installDir, name)); } catch { }
            }
            throw;
        }
    }

    private static void StartOverlay(string installDir, string? arg)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(installDir, UpdateService.ExeName))
            {
                UseShellExecute = false,
                WorkingDirectory = installDir
            };
            if (arg is not null)
            {
                psi.ArgumentList.Add(arg);
            }
            Process.Start(psi);
        }
        catch
        {
            // The user can start it again by hand.
        }
    }

    private static void WaitForExit(int pid, TimeSpan timeout)
    {
        if (pid <= 0)
        {
            return;
        }
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (ArgumentException)
        {
            // Already gone.
        }
    }

    private static void MoveEntry(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to, overwrite: true);
        }
    }

    private static void CopyEntry(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.CreateDirectory(to);
            foreach (string dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
            }
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
            }
        }
        else
        {
            File.Copy(from, to, overwrite: true);
        }
    }

    private static void TryDeleteEntry(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    // Antivirus scanners and the exiting overlay can hold files for a moment.
    private static void Retry(Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(500);
            }
        }
    }
}
