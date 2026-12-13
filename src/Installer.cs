using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Downloads Organizer Setup")]
[assembly: AssemblyVersion("3.3.2.0")]
[assembly: AssemblyFileVersion("3.3.2.0")]

internal static class Installer
{
    private const string Title = "Downloads Organizer";
    private const string ApplicationFile = "DownloadsOrganizer.exe";
    private const string Shortcut = Title + ".lnk";
    private static readonly string[] Payload = {
        ApplicationFile, ApplicationFile + ".config",
        @"icons\Documents.ico", @"icons\Images.ico", @"icons\Audio.ico", @"icons\Videos.ico",
        @"icons\Archives.ico", @"icons\Other.ico", @"icons\Folders.ico", @"icons\Folders-fit.ico"
    };

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DownloadsOrganizer");
        string application = Path.Combine(root, ApplicationFile);
        using (var installer = new Mutex(false, InstanceNames.App + ".Setup"))
        {
            try
            {
                try { if (!installer.WaitOne(0)) return; }
                catch (AbandonedMutexException) { }
                if (File.Exists(Path.Combine(Path.GetDirectoryName(root), "IndirilenlerDuzenleyici", "IndirilenlerDuzenleyici.exe"))) // keep legacy names
                    throw new IOException("The Turkish edition is already installed. Setup stopped to avoid sorting the same Downloads folder twice.");
                string description = File.Exists(application) ?
                    "Setup will update Downloads Organizer and keep your settings and move history." :
                    "Downloads Organizer starts at sign-in. It will immediately sort existing downloads into seven folders inside Downloads, leaving the latest five eligible items in place.\r\n\r\nMoving files can break links in other apps. Back up important files first.";
                if (MessageBox.Show(description + "\r\n\r\nContinue with setup?", Title, MessageBoxButtons.YesNo,
                    MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

                Apply(root);
                string notice = StartApplication(root);
                MessageBox.Show(notice, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
        }
    }

    internal static void Apply(string root)
    {
        string app = Path.Combine(root, ApplicationFile);
        if (Directory.Exists(root)) RequirePlainDirectory(root);
        StopInstalledApplication(app);
        string staging = Path.Combine(Path.GetDirectoryName(root), ".downloads-setup-" + Guid.NewGuid().ToString("N"));
        var applied = new Stack<KeyValuePair<string, string>>();
        bool keepBackups = false;
        try
        {
            Directory.CreateDirectory(staging);
            Directory.CreateDirectory(Path.Combine(staging, "icons"));
            for (int index = 0; index < Payload.Length; index++)
            {
                using (Stream resource = typeof(Installer).Assembly.GetManifestResourceStream("Payload" + index))
                using (var file = File.Create(Path.Combine(staging, Payload[index])))
                    resource.CopyTo(file);
            }
            if (!Directory.Exists(root))
            {
                Directory.Move(staging, root);
                return;
            }
            RequirePlainDirectory(root);
            string iconDirectory = Path.Combine(root, "icons");
            Directory.CreateDirectory(iconDirectory);
            RequirePlainDirectory(iconDirectory);
            // Apply the executable last so shortcuts cannot start a new build with an old config.
            for (int index = Payload.Length - 1; index >= 0; index--)
            {
                string destination = Path.Combine(root, Payload[index]);
                string source = Path.Combine(staging, Payload[index]);
                string backup = null;
                if (File.Exists(destination))
                {
                    if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Setup found a linked file: " + Payload[index]);
                    backup = source + ".previous";
                    File.Replace(source, destination, backup);
                }
                else File.Move(source, destination);
                applied.Push(new KeyValuePair<string, string>(destination, backup));
            }
        }
        catch
        {
            try
            {
                foreach (var file in applied)
                {
                    if (file.Value == null) File.Delete(file.Key);
                    else File.Replace(file.Value, file.Key, null);
                }
            }
            catch (Exception error)
            {
                keepBackups = true;
                throw new IOException("Update failed. Recovery files are in " + staging, error);
            }
            bool wasInstalled = File.Exists(app);
            if (wasInstalled) TryStartDirect(app, "");
            throw;
        }
        finally
        {
            // Failed rollbacks keep their backup files for recovery.
            if (!keepBackups) RemoveStaging(staging);
        }
    }

    private static void RemoveStaging(string staging)
    {
        if (!Directory.Exists(staging)) return;
        try
        {
            foreach (string name in Payload)
            {
                string path = Path.Combine(staging, name);
                File.Delete(path);
                File.Delete(path + ".previous");
            }
            Directory.Delete(Path.Combine(staging, "icons"));
            Directory.Delete(staging);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void RequirePlainDirectory(string directory)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The installation folder is a link: " + directory);
    }

    private static void StopInstalledApplication(string application)
    {
        var running = new List<Process>();
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ApplicationFile)))
        {
            try
            {
                if (string.Equals(process.MainModule.FileName, application, StringComparison.OrdinalIgnoreCase)) running.Add(process);
                else process.Dispose();
            }
            catch (System.ComponentModel.Win32Exception) { process.Dispose(); }
            catch (InvalidOperationException) { process.Dispose(); }
        }
        try
        {
            if (running.Count == 0) return;
            var elapsed = Stopwatch.StartNew();
            foreach (Process process in running)
                WaitForShutdown(process, InstanceNames.Exit, 60000 - (int)elapsed.ElapsedMilliseconds);
        }
        finally { foreach (Process process in running) process.Dispose(); }
    }

    // The scheduled application may still be starting when the installer finds it.
    // Retry the request until it is received, without terminating a move in progress.
    private static void WaitForShutdown(Process process, string eventName, int timeoutMs)
    {
        var elapsed = Stopwatch.StartNew();
        while (!process.HasExited)
        {
            int remaining = timeoutMs - (int)elapsed.ElapsedMilliseconds;
            if (remaining <= 0)
                throw new IOException("The app did not close in time. No files were changed. Choose Exit from the tray menu and run setup again.");
            Signal(eventName);
            if (process.WaitForExit(Math.Min(1000, remaining))) return;
        }
    }

    private static bool Signal(string name)
    {
        EventWaitHandle handle;
        if (!EventWaitHandle.TryOpenExisting(name, out handle)) return false;
        using (handle) return handle.Set();
    }

    internal static object RegisterTask(string root, string taskName)
    {
        string sid;
        using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        service.Connect(null, null, null, null);
        dynamic folder = service.GetFolder(@"\");
        dynamic definition = service.NewTask(0);
        definition.RegistrationInfo.Description = Title;
        definition.Principal.UserId = sid;
        definition.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN
        definition.Principal.RunLevel = 0; // TASK_RUNLEVEL_LUA
        definition.Settings.MultipleInstances = 2; // TASK_INSTANCES_IGNORE_NEW
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.ExecutionTimeLimit = "PT0S";
        definition.Settings.StartWhenAvailable = true;
        definition.Settings.RestartCount = 3;
        definition.Settings.RestartInterval = "PT1M";
        dynamic trigger = definition.Triggers.Create(9); // TASK_TRIGGER_LOGON
        trigger.UserId = sid;
        trigger.Delay = "PT10S";
        dynamic recovery = definition.Triggers.Create(1); // TASK_TRIGGER_TIME
        recovery.StartBoundary = DateTime.Now.AddSeconds(20).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        recovery.Repetition.Interval = "PT1M";
        dynamic action = definition.Actions.Create(0); // TASK_ACTION_EXEC
        action.Path = Path.Combine(root, ApplicationFile);
        action.WorkingDirectory = root;
        action.Arguments = "--scheduled";
        return folder.RegisterTaskDefinition(taskName, definition, 6, sid, null, 3, null);
    }

    internal static string StartApplication(string root)
    {
        string app = Path.Combine(root, ApplicationFile);
        string menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Shortcut);
        string startup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Shortcut);
        SaveShortcut(menu, app, "--show");
        new SessionStop().Clear();
        string sid;
        using (var identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
        dynamic task = null;
        try { task = RegisterTask(root, "DownloadsOrganizer-" + sid); }
        catch (COMException) { }
        if (task != null)
        {
            if (File.Exists(startup) && IsOwnedShortcut(startup, app)) File.Delete(startup);
            try
            {
                task.Run(null);
                for (int attempt = 0; attempt < 50; attempt++)
                {
                    if (Signal(InstanceNames.Show))
                        return "Downloads Organizer is ready. It will start automatically when you sign in.";
                    Thread.Sleep(200);
                }
            }
            catch (COMException) { }
            Process.Start(new ProcessStartInfo(app, "--show") { WorkingDirectory = root, UseShellExecute = true });
            return "Setup complete. Downloads Organizer will start the next time you sign in.";
        }
        SaveShortcut(startup, app, "");
        Process.Start(new ProcessStartInfo(app, "--show") { WorkingDirectory = root, UseShellExecute = true });
        return "Setup complete. Task Scheduler was unavailable, so setup added a Windows Startup shortcut instead.";
    }

    private static void TryStartDirect(string app, string arguments)
    {
        try { Process.Start(new ProcessStartInfo(app, arguments) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static bool IsOwnedShortcut(string path, string app)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic link = shell.CreateShortcut(path);
        string target = link.TargetPath;
        return string.Equals(target, app, StringComparison.OrdinalIgnoreCase);
    }

    private static void SaveShortcut(string path, string app, string arguments)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = app;
        link.Arguments = arguments;
        link.WorkingDirectory = Path.GetDirectoryName(app);
        link.Description = Title;
        link.IconLocation = app + ",0";
        link.Save();
    }
}
