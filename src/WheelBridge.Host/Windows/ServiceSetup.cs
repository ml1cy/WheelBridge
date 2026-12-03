#if WB_WINDOWS
using System.ComponentModel;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using WheelBridge.Core;

namespace WheelBridge.Host;

/// <summary>
/// Installs WheelBridge as a LocalSystem Windows service. Needed because some wheels (the 458 Spider on Windows 11
/// 25H2) are listed by Windows.Gaming.Input only to LocalSystem processes.
///
/// Security: the service runs as SYSTEM, so the exe it runs must not be writable by normal users, or any program
/// could replace it and gain SYSTEM rights. --install therefore copies the exe to Program Files (admin-only) and
/// registers that copy, never the downloaded file. The data folder is locked down the same way.
/// </summary>
internal static class ServiceSetup
{
    public const string Name = "WheelBridge";

    private static string InstallDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WheelBridge");

    private static string InstalledExe => Path.Combine(InstallDir, "WheelBridge.exe");

    public static int Install(Options opts, string[] args)
    {
        if (!IsAdmin()) return RelaunchElevated(args, opts);
        try
        {
            var source = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot tell where WheelBridge.exe is.");
            bool existed = TryGet(out var existing);
            if (existed) StopAndWait(existing!);

            Directory.CreateDirectory(InstallDir);
            if (!SamePath(source, InstalledExe)) CopyWithRetry(source, InstalledExe);

            var bin = $"\"{InstalledExe}\" --service";
            Sc(existed ? "config" : "create", Name, "binPath=", bin, "start=", "auto", "obj=", "LocalSystem", "DisplayName=", "WheelBridge");
            Sc("description", Name, "Makes Xbox racing wheels work in PC games. Settings: http://127.0.0.1:5885/");
            // Restart automatically if it ever crashes (part of "no dropouts that need a restart").
            Sc("failure", Name, "reset=", "86400", "actions=", "restart/2000/restart/5000/restart/30000");

            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WheelBridge");
            SecureDataDir(dataDir);
            MigrateUserConfig(Path.Combine(dataDir, "config.json"));

            using (var sc = new ServiceController(Name))
            {
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
            }

            // The service binds the settings page a moment after it reports Running.
            bool up = false;
            for (int i = 0; i < 40 && !up; i++) { up = Platform.InstanceAnswers(opts.Url, 500); if (!up) Thread.Sleep(250); }
            if (!up)
            {
                Platform.Tell($"The WheelBridge service was installed and started, but its settings page did not answer. Check the log in {dataDir}.", true, opts.Quiet);
                return 1;
            }
            Platform.Tell(
                $"WheelBridge is installed as a Windows service and will start with Windows.\n\nProgram: {InstalledExe}\nSettings and log: {dataDir}\n\nThe settings page opens now: {opts.Url}",
                false, opts.Quiet);
            if (!opts.Quiet) Platform.OpenBrowser(opts.Url);
            return 0;
        }
        catch (Exception ex)
        {
            Platform.Tell("Installing the WheelBridge service failed: " + ex.Message, true, opts.Quiet);
            return 1;
        }
    }

    public static int Uninstall(Options opts, string[] args)
    {
        if (!IsAdmin()) return RelaunchElevated(args, opts);
        try
        {
            if (!TryGet(out var existing))
            {
                Platform.Tell("The WheelBridge service is not installed.", false, opts.Quiet);
                return 0;
            }
            StopAndWait(existing!);
            Sc("delete", Name);

            // Remove the program copy. If this process is that copy it cannot delete itself; leave it to a
            // short-lived cmd that waits for us to exit.
            if (SamePath(Environment.ProcessPath ?? "", InstalledExe))
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{InstallDir}\"")
                { CreateNoWindow = true, UseShellExecute = false });
            else if (Directory.Exists(InstallDir))
                Directory.Delete(InstallDir, recursive: true);

            Platform.Tell("The WheelBridge service was removed. Your settings are kept in %ProgramData%\\WheelBridge.", false, opts.Quiet);
            return 0;
        }
        catch (Exception ex)
        {
            Platform.Tell("Removing the WheelBridge service failed: " + ex.Message, true, opts.Quiet);
            return 1;
        }
    }

    /// <summary>Installed but not running (null when not installed). Used by the per-user launcher.</summary>
    public static ServiceControllerStatus? Status()
    {
        try { return TryGet(out var s) ? s!.Status : null; }
        catch { return null; }
    }

    /// <summary>
    /// Creates (or re-secures) the service's data folder: SYSTEM and Administrators full control, Users read-only,
    /// no inherited entries. %ProgramData% lets any user create folders, so one made in advance by a normal user is
    /// taken back here rather than trusted.
    /// </summary>
    public static void SecureDataDir(string dir)
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        sec.SetOwner(admins);
        sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));

        var di = new DirectoryInfo(dir);
        if (!di.Exists) di.Create(sec);
        else di.SetAccessControl(sec);

        // Files already inside (from an older version, or planted) take the folder's rules again.
        foreach (var f in di.EnumerateFiles())
        {
            try
            {
                var fs = new FileSecurity();
                fs.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
                fs.SetOwner(admins);
                f.SetAccessControl(fs);
            }
            catch (Exception ex) { Log.Info($"Could not re-secure {f.Name}: {ex.Message}"); }
        }
    }

    // The first install starts from the settings the person already made in the per-user version.
    private static void MigrateUserConfig(string machineConfig)
    {
        if (File.Exists(machineConfig)) return;
        var userConfig = ConfigStore.DefaultPath;
        if (!File.Exists(userConfig)) return;
        try
        {
            var cfg = new ConfigStore(userConfig).Load();
            new ConfigStore(machineConfig).Save(cfg);
            Log.Info($"Copied settings from {userConfig}");
        }
        catch (Exception ex) { Log.Info("Could not copy the per-user settings: " + ex.Message); }
    }

    private static bool TryGet(out ServiceController? service)
    {
        service = ServiceController.GetServices().FirstOrDefault(s => s.ServiceName.Equals(Name, StringComparison.OrdinalIgnoreCase));
        return service != null;
    }

    private static void StopAndWait(ServiceController sc)
    {
        sc.Refresh();
        if (sc.Status is ServiceControllerStatus.Stopped) return;
        if (sc.Status is not ServiceControllerStatus.StopPending) sc.Stop();
        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
    }

    private static void CopyWithRetry(string from, string to)
    {
        // Right after the service stops, its process can hold the exe for a moment.
        for (int attempt = 1; ; attempt++)
        {
            try { File.Copy(from, to, overwrite: true); return; }
            catch (IOException) when (attempt < 20) { Thread.Sleep(250); }
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static void Sc(params string[] args)
    {
        var psi = new ProcessStartInfo("sc.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        Log.Info($"sc {string.Join(' ', args)} -> {p.ExitCode}");
        if (p.ExitCode != 0) throw new InvalidOperationException($"sc {args[0]} failed ({p.ExitCode}): {output.Trim()}");
    }

    // Windows command-line quoting for the elevated copy's arguments (no argument we pass ends in a backslash).
    private static string Quote(string a) =>
        a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

    private static bool IsAdmin() =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    // One UAC prompt, then the elevated copy does the work; its exit code is ours.
    private static int RelaunchElevated(string[] args, Options opts)
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!, string.Join(' ', args.Select(Quote)))
            { UseShellExecute = true, Verb = "runas" };
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception)
        {
            Platform.Tell("WheelBridge needs administrator rights to install or remove its service. Nothing was changed.", true, opts.Quiet);
            return 1;
        }
    }
}
#endif
