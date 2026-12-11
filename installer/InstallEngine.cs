using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using Microsoft.Win32;

internal static class InstallEngine
{
    internal const string Marker = ".nightframe-install";
    private const string MarkerText = "Nightframe desktop setup v1";
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Nightframe";
    private const string WebViewClient = @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

    internal static string DefaultPath()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath))
        {
            var previous = key == null ? null : key.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(previous)) return previous;
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Nightframe");
    }

    internal static bool HasWebView()
    {
        using (var user = Registry.CurrentUser.OpenSubKey(WebViewClient))
        using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
        using (var installed = machine.OpenSubKey(WebViewClient))
            return HasVersion(user) || HasVersion(installed);
    }

    private static bool HasVersion(RegistryKey key)
    {
        Version version;
        return key != null && Version.TryParse(key.GetValue("pv") as string, out version) && version.Major > 0;
    }

    private static string Normalize(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new IOException("Choose an installation folder.");
        var expanded = Environment.ExpandEnvironmentVariables(raw.Trim());
        if (expanded.Length < 4 || expanded[1] != ':' || (expanded[2] != '\\' && expanded[2] != '/'))
            throw new IOException("Use an absolute installation path on a local drive.");
        var path = Path.GetFullPath(expanded).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (path.Length <= 3 || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Choose a folder on a local drive.");
        for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
        {
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a folder outside redirected folders or symbolic links.");
        }
        return path;
    }

    private static bool Managed(string path)
    {
        var marker = Path.Combine(path, Marker);
        return File.Exists(marker) && File.ReadAllText(marker) == MarkerText;
    }

    private static void VerifyTree(string root, string directory)
    {
        var prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var item in Directory.EnumerateFileSystemEntries(directory))
        {
            if (!Path.GetFullPath(item).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The installation contains a linked file or directory.");
            if (Directory.Exists(item)) VerifyTree(root, item);
        }
    }

    internal static string Install(string rawPath, bool startMenu, bool desktop, bool register,
        Action<string, double> progress, Action saveCredential = null)
    {
        var target = Normalize(rawPath);
        var existed = Directory.Exists(target);
        if (existed && !Managed(target))
        {
            using (var entries = Directory.EnumerateFileSystemEntries(target).GetEnumerator())
                if (entries.MoveNext()) throw new IOException("That folder is not empty and was not created by Nightframe Setup.");
        }

        if (existed) VerifyTree(target, target);
        EnsureAppClosed(target);
        var suffix = Guid.NewGuid().ToString("N");
        var stage = target + ".stage-" + suffix;
        var backup = target + ".previous-" + suffix;
        Directory.CreateDirectory(stage);
        try
        {
            Extract(stage, progress);
            File.WriteAllText(Path.Combine(stage, Marker), MarkerText);
            progress("Preparing Nightframe", 91);
            if (existed) Directory.Move(target, backup);
            try
            {
                Directory.Move(stage, target);
                if (saveCredential != null) saveCredential();
            }
            catch
            {
                if (!Directory.Exists(stage) && Directory.Exists(target)) Directory.Move(target, stage);
                if (Directory.Exists(backup) && !Directory.Exists(target)) Directory.Move(backup, target);
                throw;
            }
        }
        finally { DeleteStaging(stage); }
        if (existed) progress("Cleaning up the previous version", 95);
        DeleteStaging(backup);

        if (register)
        {
            try { Register(target, startMenu, desktop); }
            catch (Exception)
            {
                progress("Installed. Windows could not register the shortcuts or uninstall entry.", 100);
                return target;
            }
        }
        progress("Nightframe is ready.", 100);
        return target;
    }

    internal static string Update(string path, int parent, Action<string, double> progress)
    {
        var target = Normalize(path);
        if (!Managed(target)) throw new IOException("Nightframe Setup could not locate the installed copy.");
        progress("Waiting for Nightframe to close", 3);
        Process app;
        try { app = Process.GetProcessById(parent); }
        catch (ArgumentException) { app = null; }
        if (app != null)
        {
            using (app)
            {
                if (!app.HasExited && app.ProcessName == "Streamer" && !app.WaitForExit(15000))
                    throw new IOException("Nightframe is still running. Close it, then try the update again.");
            }
        }
        Install(target, false, false, false, progress);
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath, true))
            {
                if (key != null && string.Equals(key.GetValue("InstallLocation") as string, target, StringComparison.OrdinalIgnoreCase))
                    key.SetValue("DisplayVersion", SetupProgram.Version);
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        return target;
    }

    private static void DeleteStaging(string directory)
    {
        if (!Directory.Exists(directory)) return;
        try
        {
            VerifyTree(directory, directory);
            Directory.Delete(directory, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void Extract(string target, Action<string, double> progress)
    {
        using (var archive = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nightframe.Payload"))
        {
            if (archive == null) throw new IOException("The installer payload is missing.");
            using (var zip = new ZipArchive(archive, ZipArchiveMode.Read))
            {
                var prefix = target.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var total = Math.Max(1L, zip.Entries.Sum(entry => entry.Length));
                var done = 0L;
                var buffer = new byte[256 * 1024];
                var clock = Stopwatch.StartNew();
                progress("Installing Nightframe", 5);
                foreach (var entry in zip.Entries)
                {
                    var output = Path.GetFullPath(Path.Combine(target, entry.FullName));
                    if (entry.FullName.IndexOf(':') >= 0 || !output.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The installer contains an invalid file path.");
                    if (string.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(output);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(output));
                        using (var input = entry.Open())
                        using (var file = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length))
                        {
                            for (var count = input.Read(buffer, 0, buffer.Length); count > 0; count = input.Read(buffer, 0, buffer.Length))
                            {
                                file.Write(buffer, 0, count);
                                done += count;
                                if (clock.ElapsedMilliseconds < 150) continue;
                                progress("Installing Nightframe", 5 + 84d * done / total);
                                clock.Restart();
                            }
                        }
                    }
                }
            }
        }
        foreach (var required in new[] { "Streamer.exe", "coreclr.dll", "Microsoft.UI.Xaml.dll", "App.xbf", "MainWindow.xbf", "Streamer.pri" })
            if (!File.Exists(Path.Combine(target, required))) throw new IOException("The installer payload is incomplete.");
    }

    private static void EnsureAppClosed(string target)
    {
        var app = Path.Combine(target, "Streamer.exe");
        foreach (var process in Process.GetProcessesByName("Streamer"))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule.FileName, app, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Close this installed copy of Nightframe before continuing.");
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
    }

    private static string Link(Environment.SpecialFolder folder)
    {
        return Path.Combine(Environment.GetFolderPath(folder), "Nightframe.lnk");
    }

    private static void Register(string path, bool startMenu, bool desktop)
    {
        var maintenanceFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nightframe", "Maintenance");
        Directory.CreateDirectory(maintenanceFolder);
        var maintenance = Path.Combine(maintenanceFolder, "Nightframe Maintenance.exe");
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Nightframe.Maintenance"))
        using (var target = File.Create(maintenance)) resource.CopyTo(target);

        var app = Path.Combine(path, "Streamer.exe");
        if (startMenu) WriteLink(Link(Environment.SpecialFolder.Programs), app, path);
        if (desktop) WriteLink(Link(Environment.SpecialFolder.DesktopDirectory), app, path);
        using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
        {
            key.SetValue("DisplayName", "Nightframe");
            key.SetValue("DisplayVersion", SetupProgram.Version);
            key.SetValue("DisplayIcon", app);
            key.SetValue("InstallLocation", path);
            key.SetValue("UninstallString", "\"" + maintenance + "\" --uninstall \"" + path + "\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    private static void WriteLink(string location, string app, string folder)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) throw new IOException("Windows shortcut service is unavailable.");
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic link = shell.CreateShortcut(location);
        link.TargetPath = app;
        link.WorkingDirectory = folder;
        link.Description = "Nightframe";
        link.Save();
    }

    private static void RemoveLink(string location, string app)
    {
        if (!File.Exists(location)) return;
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return;
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic link = shell.CreateShortcut(location);
        if (string.Equals((string)link.TargetPath, app, StringComparison.OrdinalIgnoreCase)) File.Delete(location);
    }

    internal static void Uninstall(string rawPath, bool unregister, Action<string, double> progress)
    {
        var target = Normalize(rawPath);
        if (!Managed(target)) throw new IOException("The selected folder is not a managed Nightframe installation.");
        VerifyTree(target, target);
        EnsureAppClosed(target);
        progress("Removing Nightframe application files", 45);
        Directory.Delete(target, true);
        if (unregister)
        {
            var app = Path.Combine(target, "Streamer.exe");
            RemoveLink(Link(Environment.SpecialFolder.Programs), app);
            RemoveLink(Link(Environment.SpecialFolder.DesktopDirectory), app);
            using (var key = Registry.CurrentUser.OpenSubKey(RegistryPath))
            {
                var registered = key == null ? "" : key.GetValue("InstallLocation") as string;
                if (!string.Equals(registered, target, StringComparison.OrdinalIgnoreCase)) return;
            }
            Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, false);
        }
        progress("Application removed. Your library and settings are still saved.", 100);
    }
}
