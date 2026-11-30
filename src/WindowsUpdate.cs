using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

namespace TableEdit;

public static class WindowsUpdate
{
    public static string? InstalledDirectory(out string reason)
    {
        reason = "";
        var directory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (!File.Exists(Path.Combine(directory, "TableEdit.exe")) ||
            !File.Exists(Path.Combine(directory, "coreclr.dll")))
        {
            reason = "Extract the complete Windows ZIP before installing updates.";
            return null;
        }
        try
        {
            var probe = Path.Combine(Directory.GetParent(directory)!.FullName, ".tableedit-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(probe);
            Directory.Delete(probe);
        }
        catch
        {
            reason = "The application folder's parent is not writable. Download and extract the update manually.";
            return null;
        }
        return directory;
    }

    public static string Stage(string zip, string installed, Version expected, CancellationToken cancel)
    {
        var staged = installed + ".update-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staged);
        try
        {
            // Retain user CSVs and other files beside the portable application.
            CopyDirectory(new DirectoryInfo(installed), staged, cancel);
            using var archive = ZipFile.OpenRead(zip);
            foreach (var required in new[] { "TableEdit.exe", "TableEdit.dll", "coreclr.dll", "hostfxr.dll" })
                if (archive.GetEntry(required) == null) throw new InvalidOperationException("Incomplete Windows update: " + required);
            foreach (var entry in archive.Entries)
            {
                cancel.ThrowIfCancellationRequested();
                var target = Path.GetFullPath(Path.Combine(staged, entry.FullName));
                if (!target.StartsWith(staged + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    || entry.FullName.Contains(':'))
                    throw new InvalidOperationException("Unsafe path in update archive.");
                if (entry.FullName.EndsWith('/')) { Directory.CreateDirectory(target); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
            var actual = AssemblyName.GetAssemblyName(Path.Combine(staged, "TableEdit.dll")).Version!;
            if (new Version(actual.Major, actual.Minor, actual.Build) != expected)
                throw new InvalidOperationException("The update package version does not match the release.");
            return staged;
        }
        catch { Directory.Delete(staged, true); throw; }
    }

    private static void CopyDirectory(DirectoryInfo source, string target, CancellationToken cancel)
    {
        foreach (var entry in source.EnumerateFileSystemInfos())
        {
            cancel.ThrowIfCancellationRequested();
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Automatic update cannot preserve linked files. Please update manually.");
            var destination = Path.Combine(target, entry.Name);
            if (entry is DirectoryInfo directory)
            {
                Directory.CreateDirectory(destination);
                CopyDirectory(directory, destination, cancel);
            }
            else File.Copy(entry.FullName, destination);
        }
    }

    public static void Launch(string staged, string installed)
    {
        var folder = Path.Combine(Path.GetTempPath(), "TableEdit-update", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var script = Path.Combine(folder, "install.ps1");
        using (var resource = typeof(WindowsUpdate).Assembly.GetManifestResourceStream("TableEdit.WindowsInstall.ps1")!)
        using (var output = File.Create(script)) resource.CopyTo(output);
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
            "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script,
            "-AppProcessId", Environment.ProcessId.ToString(), "-Staged", staged, "-Installed", installed })
            start.ArgumentList.Add(arg);
        _ = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Windows updater.");
    }
}
