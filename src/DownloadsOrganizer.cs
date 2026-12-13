using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

[assembly: System.Reflection.AssemblyTitle("Downloads Organizer")]
[assembly: System.Reflection.AssemblyProduct("Downloads Organizer")]
[assembly: System.Reflection.AssemblyVersion("3.3.2.0")]
[assembly: System.Reflection.AssemblyFileVersion("3.3.2.0")]

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using (var mutex = new Mutex(false, InstanceNames.App))
        {
            bool showWindow = args.Contains("--show");
            bool exit = args.Contains("--exit");
            bool scheduled = args.Contains("--scheduled");
            try
            {
                if (!mutex.WaitOne(0))
                {
                    if (exit) OrganizerTray.RequestEvent(InstanceNames.Exit);
                    else if (showWindow) OrganizerTray.RequestEvent(InstanceNames.Show);
                    return;
                }
            }
            catch (AbandonedMutexException) { }
            try
            {
                if (exit) return;
                var sessionStop = new SessionStop();
                if (scheduled && sessionStop.IsStopped()) return;
                if (showWindow) sessionStop.Clear();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string home = AppDomain.CurrentDomain.BaseDirectory;
                using (var organizer = new Organizer(WindowsFiles.Downloads(), home,
                    Path.Combine(home, "icons"), TimeSpan.FromSeconds(5), WindowsFiles.Downloads))
                using (var app = new OrganizerTray(organizer, showWindow))
                    Application.Run(app);
            }
            catch (Exception error)
            {
                Environment.ExitCode = 1;
                if (showWindow) MessageBox.Show(error.Message, "Downloads Organizer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { mutex.ReleaseMutex(); }
        }
    }
}

internal sealed class OrganizerTray : ApplicationContext
{
    private readonly Organizer organizer;
    private readonly CategorySizeMonitor categorySizes;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly ToolStripMenuItem status;
    private readonly ToolStripMenuItem pause;
    private readonly ToolStripMenuItem historyMenu;
    private MovedItem[] menuHistory;
    private readonly Icon warningIcon;
    private readonly EventWaitHandle exitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceNames.Exit);
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    private readonly BackgroundWorker worker = new BackgroundWorker();
    private readonly Icon icon;
    private readonly EventWaitHandle showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceNames.Show);
    private DownloadsWindow window;
    private string[] reasons = new string[0];
    private Func<string> command;
    private RecentItem[] latest = new RecentItem[0];
    private MovedItem[] history = new MovedItem[0];
    private string statusText = "";
    private int severity;
    private int blockedScans;
    private volatile bool paused;
    private volatile bool exiting;

    internal OrganizerTray(Organizer organizer, bool showWindow)
    {
        this.organizer = organizer;
        categorySizes = new CategorySizeMonitor(organizer, (index, size) =>
        {
            if (window != null && !window.IsDisposed) window.UpdateCategorySize(index, size);
        });
        paused = File.Exists(organizer.PausePath);
        icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        warningIcon = MakeWarningIcon(icon);
        status = new ToolStripMenuItem("Checking Downloads…") { Enabled = false };
        pause = new ToolStripMenuItem("", null, (sender, args) => TogglePause());
        menu.Items.Add(status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open Downloads Organizer", null, (sender, args) => ShowWindow());
        menu.Items.Add("Open in File Explorer", null, (sender, args) => OpenPath(organizer.Root));
        historyMenu = new ToolStripMenuItem("Recent moves");
        menu.Items.Add(historyMenu);
        menu.Opening += (sender, args) => RefreshHistoryMenu();
        menu.Items.Add("Open move log", null, (sender, args) => OpenPath(organizer.LogPath));
        menu.Items.Add(pause);
        menu.Items.Add("Exit", null, (sender, args) => ExitFromTray());
        tray = new NotifyIcon { Icon = icon, ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += (sender, args) => ShowWindow();
        worker.DoWork += (sender, args) =>
        {
            Func<string> action = args.Argument as Func<string>;
            string commandResult = null;
            if (action != null && !exiting)
            {
                try
                {
                    organizer.VerifyRoot();
                    commandResult = action();
                }
                catch (Exception error) { commandResult = "Could not complete the action. " + error.Message; }
            }
            var scan = organizer.Scan(DateTime.UtcNow, () => exiting, () => !paused);
            scan.CommandResult = commandResult;
            args.Result = scan;
        };
        worker.RunWorkerCompleted += WorkerCompleted;
        timer.Interval = 2000;
        timer.Tick += (sender, args) =>
        {
            if (exitRequest.WaitOne(0)) { Quit(); return; }
            if (showRequest.WaitOne(0)) ShowWindow();
            if (organizer.ScanDue) StartScan();
            categorySizes.Refresh();
        };
        timer.Start();
        UpdatePauseText();
        StartScan();
        if (showWindow) ShowWindow();
    }

    internal static void RequestEvent(string name)
    {
        EventWaitHandle request;
        if (!EventWaitHandle.TryOpenExisting(name, out request)) return;
        using (request) request.Set();
    }

    private void ShowWindow(bool transfers = false)
    {
        if (window == null || window.IsDisposed)
        {
            window = new DownloadsWindow(() => organizer.Root, icon, OpenPath, RevealMove, QueueUndo, QueueSort);
            window.UpdateItems(latest, history, reasons);
            window.UpdateStatus(statusText, severity);
            for (int i = 0; i < Organizer.Categories.Length; i++) window.UpdateCategorySize(i, categorySizes.Text(i));
        }
        window.ShowFromTray(transfers);
    }

    private void RefreshHistoryMenu()
    {
        if (ReferenceEquals(menuHistory, history)) return;
        while (historyMenu.DropDownItems.Count > 0) historyMenu.DropDownItems[0].Dispose();
        menuHistory = history;
        historyMenu.DropDownItems.Add("View all recent moves", null, (sender, args) => ShowWindow(true));
        if (history.Length > 0) historyMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (MovedItem move in history)
        {
            string title = move.Name.Length <= 50 ? move.Name : move.Name.Substring(0, 47) + "…";
            var item = new ToolStripMenuItem(title.Replace("&", "&&") + "  ·  " + move.Category,
                null, (sender, args) => RevealMove(move)) { ToolTipText = move.Path };
            historyMenu.DropDownItems.Add(item);
        }
    }

    private void RevealMove(MovedItem item)
    {
        try
        {
            if (!WindowsFiles.IsCurrentMove(organizer.Root, item))
            {
                MessageBox.Show("This item is no longer at its recorded location. It may have been moved, deleted or replaced.",
                    "Recent moves", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            WindowsFiles.Reveal(item.Path);
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Recent moves", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static Icon MakeWarningIcon(Icon baseIcon)
    {
        using (var image = new Bitmap(32, 32))
        using (var graphics = Graphics.FromImage(image))
        using (var paint = new SolidBrush(Color.FromArgb(255, 187, 86)))
        using (var edge = new Pen(Color.FromArgb(23, 28, 30), 2F))
        {
            if (baseIcon != null) graphics.DrawIcon(baseIcon, new Rectangle(0, 0, 32, 32));
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.FillEllipse(paint, 15, 15, 16, 16);
            graphics.DrawEllipse(edge, 15, 15, 16, 16);
            graphics.DrawLine(edge, 23, 19, 23, 24);
            graphics.FillEllipse(Brushes.Black, 22, 26, 2, 2);
            IntPtr handle = image.GetHicon();
            try { using (Icon temporary = Icon.FromHandle(handle)) return (Icon)temporary.Clone(); }
            finally { WindowsFiles.DestroyIcon(handle); }
        }
    }

    private void PublishStatus(string text, string tooltip, int level)
    {
        bool changed = text != statusText || level != severity;
        if (severity != level) tray.Icon = level == 2 ? warningIcon : icon;
        severity = level;
        if (changed)
        {
            statusText = text;
            status.Text = text;
            if (window != null && !window.IsDisposed) window.UpdateStatus(text, level);
        }
        if (tray.Text != tooltip) tray.Text = tooltip;
    }

    private void QueueUndo(MovedItem move)
    {
        QueueCommand(() => organizer.Undo(move) ? null :
            "Could not undo this move. The item may have changed, be in use or have a name conflict. You can protect up to four downloads at once.");
    }

    private void QueueSort(CatalogEntry[] entries)
    {
        if (paused) { MessageBox.Show("Resume sorting first.", "Other"); return; }
        QueueCommand(() =>
        {
            int count = 0;
            foreach (var entry in entries)
            {
                if (paused || exiting) break;
                try { if (organizer.SortOther(entry)) count++; }
                catch (IOException) { if (organizer.NeedsRecovery) return "Could not verify the move log. Check the file locations."; }
                catch (UnauthorizedAccessException) { if (organizer.NeedsRecovery) return "Could not access the move log."; }
            }
            return count + " moved. " + (entries.Length - count) +
                " skipped. Files that have changed, are in use or have a name conflict stay in place.";
        });
    }

    private void QueueCommand(Func<string> action)
    {
        if (command != null || exiting)
        {
            MessageBox.Show("Wait for the previous action to finish.", "Downloads");
            return;
        }
        command = action;
        StartScan();
    }

    private void StartScan()
    {
        if (!exiting && !worker.IsBusy)
        {
            worker.RunWorkerAsync(command);
            command = null;
        }
    }

    private void WorkerCompleted(object sender, RunWorkerCompletedEventArgs args)
    {
        if (exiting) { ExitThread(); return; }
        if (command != null) StartScan();
        if (args.Error != null)
        {
            PublishStatus("Scan failed: " + args.Error.Message, "Downloads • Scan failed", 2);
            return;
        }

        var result = (ScanResult)args.Result;
        latest = result.Recent;
        history = result.History;
        reasons = result.Reasons.ToArray();
        if (window != null && !window.IsDisposed) window.UpdateItems(latest, history, reasons);
        blockedScans = result.Blocked > 0 && !paused ? Math.Min(3, blockedScans + 1) : 0;
        bool warning = blockedScans >= 3 || result.UnavailableCategories > 0 || !result.Watching;
        string summary = (paused ? "Paused" : "Sorting is on") +
            string.Format("   ·   {0} ready", result.Ready);
        if (result.Pending > 0) summary += string.Format("   ·   {0} pending", result.Pending);
        if (result.Blocked > 0) summary += string.Format("   ·   {0} blocked", result.Blocked);
        if (result.UnavailableCategories > 0)
            summary += string.Format("   ·   Unavailable folders: {0}", result.UnavailableCategories);
        if (!result.Watching) summary += "   ·   Retrying folder monitoring";
        string tooltip = warning ? "Downloads • Check pending items" :
            paused ? "Downloads • Paused" : string.Format("Downloads • {0} ready", result.Ready);
        PublishStatus(summary, tooltip, warning ? 2 : paused ? 1 : 0);
        if (result.CommandResult != null) MessageBox.Show(result.CommandResult,"Downloads");
    }

    private void OpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Downloads Organizer");
        }
    }

    private void TogglePause()
    {
        try
        {
            if (paused) File.Delete(organizer.PausePath);
            else using (File.Create(organizer.PausePath)) { }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Downloads Organizer");
            return;
        }
        paused = !paused;
        UpdatePauseText();
        StartScan();
    }

    private void UpdatePauseText()
    {
        pause.Text = paused ? "Resume sorting" : "Pause sorting";
        PublishStatus(paused ? "Paused" : "Checking Downloads…",
            paused ? "Downloads • Paused" : "Downloads Organizer", paused ? 1 : 0);
    }

    private void ExitFromTray()
    {
        try { new SessionStop().Stop(); }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "Downloads Organizer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Quit();
    }

    private void Quit()
    {
        exiting = true;
        timer.Stop();
        if (!worker.IsBusy) ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            categorySizes.Dispose();
            showRequest.Dispose();
            exitRequest.Dispose();
            if (window != null) window.Dispose();
            tray.Dispose();
            menu.Dispose();
            worker.Dispose();
            warningIcon.Dispose();
            if (icon != null) icon.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class ScanResult
{
    internal int Ready, Pending, Blocked, Moved;
    internal int UnavailableCategories;
    internal bool Watching;
    internal string CommandResult;
    internal readonly List<string> Reasons = new List<string>();
    internal void Wait(string name, string reason, bool blocked = false)
    {
        if (blocked) Blocked++; else Pending++;
        Reasons.Add(name + "   ·   " + reason);
    }
    internal RecentItem[] Recent = new RecentItem[0];
    internal MovedItem[] History;
}

internal sealed partial class Organizer : IDisposable
{
    internal const string FolderCategory = "Folders";
    internal static readonly string[] Categories = { "Documents", "Images", "Audio", "Videos", "Archives", "Other", FolderCategory };
    private static readonly Dictionary<string, int> CategoryIndices = Categories
        .Select((name, index) => new { name, index })
        .ToDictionary(entry => entry.name, entry => entry.index, StringComparer.OrdinalIgnoreCase);
    private readonly long[] categoryChanges = new long[Categories.Length];
    private static readonly HashSet<string> CategoryNames = new HashSet<string>(Categories, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> LegacyCategories = new HashSet<string>(
        new[] { "Belgeler", "Resimler", "Sesler", "Videolar", "Arşivler", "Diğer", "Klasörler" }, StringComparer.OrdinalIgnoreCase); // keep legacy names
    private static readonly Dictionary<string, string> Extensions = MakeExtensions();
    private static readonly string[] TemporarySuffixes =
        { ".crdownload", ".part", ".partial", ".download", ".opdownload", ".tmp", ".filepart", ".aria2", ".!qb", ".!ut" };
    private static readonly string[] PartialDownloadSuffixes =
        TemporarySuffixes.Where(suffix => suffix != ".tmp").ToArray();
    private const FileAttributes Ignored = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;

    private volatile string root;
    internal string Root { get { return root; } }
    internal readonly string IconDirectory, PausePath;
    private readonly MoveJournal journal;
    internal string LogPath { get { return journal.Path; } }
    private readonly string orderPath;
    private readonly string inventoryPath;
    private readonly Func<string> resolveRoot;
    private TimeSpan nextRootCheck, nextJournalCheck;
    private string savedInventory, inventoryRoot;
    private bool inventoryDirty = true;
    private readonly Dictionary<string, InventoryEntry> priorInventory =
        new Dictionary<string, InventoryEntry>(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan settle;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private volatile FileSystemWatcher watcher;
    private string watchedRoot;
    private long watchedRevision;
    private readonly ConcurrentDictionary<string, long> folderActivity =
        new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> arrivals =
        new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> checkedIcons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private long activityNumber, scannedNumber = -1;
    private TimeSpan nextScan;
    private readonly ConcurrentDictionary<string, string> renamed =
        new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    internal bool ScanDue { get { return clock.Elapsed >= nextScan || scannedNumber != Interlocked.Read(ref activityNumber); } }
    private long changeSequence, watcherReset, arrivalClock;
    private readonly Dictionary<string, Observed> observed = new Dictionary<string, Observed>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> oldOrder = new Dictionary<string, long>(StringComparer.Ordinal);
    private bool initial = true;
    private bool recoverJournal = true;
    internal bool NeedsRecovery { get { return recoverJournal; } }
    private string savedOrder;

    internal Organizer(string root, string stateDirectory, string iconDirectory, TimeSpan settle,
        Func<string> resolveRoot = null)
    {
        this.root = Path.GetFullPath(root);
        this.resolveRoot = resolveRoot;
        nextRootCheck = TimeSpan.FromSeconds(10);
        IconDirectory = iconDirectory;
        this.settle = settle;
        PausePath = Path.Combine(stateDirectory, "paused");
        journal = new MoveJournal(Path.Combine(stateDirectory, "move-log.csv"));
        orderPath = Path.Combine(stateDirectory, "latest-downloads.txt");
        inventoryPath = Path.Combine(stateDirectory, "download-order.txt");
        if (File.Exists(inventoryPath))
        {
            savedInventory = File.ReadAllText(inventoryPath);
            string[] lines = savedInventory.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            inventoryRoot = lines[0];
            foreach (string line in lines.Skip(1))
            {
                string[] fields = line.Split('\t');
                long creation, order;
                if (fields.Length == 4 && TryTicks(fields[1], out creation) && TryTicks(fields[2], out order) &&
                    (fields[3].Length == 0 || fields[3].Length == 25))
                    priorInventory[fields[0]] = new InventoryEntry(creation, order, fields[3]);
            }
        }
        if (File.Exists(orderPath))
        {
            savedOrder = File.ReadAllText(orderPath);
            foreach (string line in savedOrder.Split('\n'))
            {
                string[] fields = line.TrimEnd('\r').Split('\t');
                long order;
                if (fields.Length == 2 && TryTicks(fields[1], out order))
                    oldOrder[fields[0]] = order;
            }
        }
    }

    private static bool TryTicks(string value, out long ticks)
    {
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ticks) &&
            ticks <= DateTime.MaxValue.Ticks;
    }

    internal void VerifyRoot()
    {
        if (resolveRoot != null && !Routes.Same(Root,Path.GetFullPath(resolveRoot())))
            throw new IOException("The Downloads location changed. Reopen the list.");
    }

    private void RefreshRoot()
    {
        if (resolveRoot == null || clock.Elapsed < nextRootCheck) return;
        nextRootCheck = clock.Elapsed.Add(TimeSpan.FromSeconds(10));
        string next = Path.GetFullPath(resolveRoot());
        if (string.Equals(Root, next, StringComparison.OrdinalIgnoreCase)) return;
        var previous = watcher;
        watcher = null;
        if (previous != null) previous.Dispose();
        watchedRoot = null;
        root = next;
        recoverJournal = true;
    }

    private bool EnsureWatcher(string rootKey)
    {
        long revision = Interlocked.Read(ref watcherReset);
        if (watcher != null && watchedRoot == rootKey && watchedRevision == revision && watcher.EnableRaisingEvents)
            return true;
        var previous = watcher;
        watcher = null;
        if (previous != null) previous.Dispose();
        if (watchedRoot != rootKey)
        {
            observed.Clear();
            inventoryDirty = true;
            arrivals.Clear();
            renamed.Clear();
            folderActivity.Clear();
            checkedIcons.Clear();
            initial = true;
            watchedRoot = rootKey;
        }

        try
        {
            watcher = new FileSystemWatcher(Root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024
            };
            watcher.Changed += (sender, args) => { if (ReferenceEquals(sender, watcher)) NoteActivity(args.Name, false, true); };
            watcher.Created += (sender, args) => { if (ReferenceEquals(sender, watcher)) NoteActivity(args.Name, true); };
            watcher.Deleted += (sender, args) => { if (ReferenceEquals(sender, watcher)) NoteActivity(args.Name, false); };
            watcher.Renamed += (sender, args) =>
            {
                if (!ReferenceEquals(sender, watcher)) return;
                if (args.OldName != null && args.Name != null && args.Name.IndexOf('\\') < 0 &&
                    args.OldName.IndexOf('\\') < 0 && !IgnoredName(args.OldName) && !CategoryNames.Contains(args.OldName))
                {
                    string oldName;
                    renamed[args.Name] = renamed.TryRemove(args.OldName, out oldName) ? oldName : args.OldName;
                }
                NoteActivity(args.OldName, false);
                NoteActivity(args.Name, true);
            };
            watcher.Error += (sender, args) =>
            {
                if (ReferenceEquals(sender, watcher))
                {
                    Interlocked.Exchange(ref watcherReset, Interlocked.Increment(ref changeSequence));
                    Interlocked.Increment(ref activityNumber);
                }
            };
            watchedRevision = Interlocked.Increment(ref changeSequence);
            Interlocked.Exchange(ref watcherReset, watchedRevision);
            watcher.EnableRaisingEvents = true;
            return true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (Win32Exception) { }
        if (watcher != null) watcher.Dispose();
        watcher = null;
        return false;
    }

    private void NoteActivity(string path, bool arrival, bool metadataOnly = false)
    {
        if (string.IsNullOrEmpty(path)) return;
        int separator = path.IndexOf(Path.DirectorySeparatorChar);
        string top = separator < 0 ? path : path.Substring(0, separator);
        int category;
        if (CategoryIndices.TryGetValue(top, out category))
        {
            const string folderSettings = @"\desktop.ini";
            bool settingsOnly = separator == path.Length - folderSettings.Length &&
                path.EndsWith(folderSettings, StringComparison.OrdinalIgnoreCase);
            if (!settingsOnly && (separator >= 0 || !metadataOnly)) MarkCategoryChanged(category);
            if (separator < 0 && !metadataOnly) Interlocked.Increment(ref activityNumber);
            return;
        }
        Interlocked.Increment(ref activityNumber);
        if (separator < 0)
        {
            if (arrival)
            {
                long next, prior;
                do
                {
                    prior = Interlocked.Read(ref arrivalClock);
                    next = Math.Max(DateTime.UtcNow.Ticks, prior + 1);
                } while (Interlocked.CompareExchange(ref arrivalClock, next, prior) != prior);
                arrivals.AddOrUpdate(path, next, (name, previous) => Math.Max(previous, next));
            }
            return;
        }
        // NTFS can report a directory metadata change when the scan closes its handle.
        // Child creation, removal, renaming and file-content events are still tracked.
        if (metadataOnly && Directory.Exists(WindowsFiles.ExtendedPath(Root + Path.DirectorySeparatorChar + path))) return;
        long version = Interlocked.Increment(ref changeSequence);
        folderActivity.AddOrUpdate(top, version, (name, previous) => Math.Max(previous, version));
    }

    internal long CategoryChangedAt(int index)
    {
        return Interlocked.Read(ref categoryChanges[index]);
    }

    internal long CategoryWatchVersion { get { return Interlocked.Read(ref watcherReset); } }

    private void MarkCategoryChanged(int index)
    {
        Interlocked.Exchange(ref categoryChanges[index], Stopwatch.GetTimestamp());
    }

    private long Activity(string name)
    {
        long version;
        folderActivity.TryGetValue(name, out version);
        return Math.Max(version, Interlocked.Read(ref watcherReset));
    }

    public void Dispose()
    {
        if (watcher != null) watcher.Dispose();
    }

    internal ScanResult Scan(DateTime utc, Func<bool> stop, Func<bool> canMove = null)
    {
        scannedNumber = Interlocked.Read(ref activityNumber);
        nextScan = clock.Elapsed;
        RefreshRoot();
        using (var handle = WindowsFiles.OpenDirectory(Root))
        {
            WindowsFiles.Info rootInfo;
            if (!WindowsFiles.TryPlainDirectory(handle, out rootInfo))
                throw new IOException("Could not safely access Downloads.");
            if (recoverJournal || (journal.HasPending && clock.Elapsed >= nextJournalCheck))
            {
                journal.Recover(Root);
                recoverJournal = false;
                nextJournalCheck = clock.Elapsed.Add(TimeSpan.FromSeconds(30));
            }
            ScanResult result = ScanRoot(utc, stop, canMove ?? (() => true), EnsureWatcher(rootInfo.Key));
            result.History = journal.Recent;
            // Let the watcher wake an idle organizer. Keep timed retries for settling, locks,
            // missed notifications, a relocated Downloads folder and interrupted transfers.
            if (result.Watching && result.Pending == 0 && result.Blocked == 0 && result.UnavailableCategories == 0)
                nextScan = clock.Elapsed.Add(TimeSpan.FromSeconds(30));
            return result;
        }
    }

    private ScanResult ScanRoot(DateTime utc, Func<bool> stop, Func<bool> canMove, bool watching)
    {
        var candidates = new List<Observed>();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new ScanResult { Watching = watching };
        foreach (string category in Categories)
        {
            if (stop()) return result;
            if (!canMove()) break;
            try { EnsureCategory(category); }
            catch (IOException) { result.UnavailableCategories++; }
            catch (UnauthorizedAccessException) { result.UnavailableCategories++; }
            if (result.UnavailableCategories > result.Reasons.Count) result.Reasons.Add(category + "   ·   Cannot access folder");
        }

        // Keep events that arrived after the enumeration began for the next poll.
        long scanArrival = Interlocked.Read(ref arrivalClock);
        long scanActivity = Interlocked.Read(ref changeSequence);
        foreach (FileSystemInfo entry in new DirectoryInfo(WindowsFiles.ExtendedPath(Root))
            .EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly))
        {
            if (stop()) return result;
            try
            {
                FileAttributes attributes = entry.Attributes;
                if ((attributes & Ignored) != 0) continue;
                var file = entry as FileInfo;
                bool isDirectory = file == null;
                if (isDirectory && LegacyCategories.Contains(entry.Name) &&
                    File.Exists(Path.Combine(entry.FullName, "desktop.ini"))) continue;
                if (isDirectory ? CategoryNames.Contains(entry.Name) : IgnoredName(entry.Name))
                {
                    if (!isDirectory && PartialDownloadSuffixes.Any(x => entry.Name.EndsWith(x,StringComparison.OrdinalIgnoreCase)))
                        result.Reasons.Add(entry.Name + "   ·   Download in progress");
                    continue;
                }
                long creation = entry.CreationTimeUtc.Ticks;
                long write = entry.LastWriteTimeUtc.Ticks;
                long length = isDirectory ? 0 : file.Length;
                long activity = isDirectory ? Activity(entry.Name) : 0;
                long arrival;
                arrivals.TryGetValue(entry.Name, out arrival);
                present.Add(entry.Name);
                Observed item;
                if (!observed.TryGetValue(entry.Name, out item) || item.Creation != creation || item.IsDirectory != isDirectory)
                {
                    long order = arrival > 0 ? arrival : (initial ? creation : utc.Ticks);
                    item = new Observed(entry.Name, isDirectory, creation, write, length, activity, arrival, clock.Elapsed, order);
                    if (arrival == 0 && initial && string.Equals(inventoryRoot, Root, StringComparison.OrdinalIgnoreCase))
                    {
                        InventoryEntry prior;
                        if (priorInventory.TryGetValue(entry.Name, out prior) && prior.Creation == creation)
                        {
                            item.Order = prior.Order;
                            item.BaselineKey = prior.Key;
                        }
                        else item.Order = utc.Ticks;
                    }
                    string original;
                    Observed priorName;
                    if (renamed.TryRemove(entry.Name, out original) && observed.TryGetValue(original, out priorName) &&
                        priorName.Creation == creation && priorName.IsDirectory == isDirectory)
                    {
                        item.RenamedKey = priorName.Key ?? priorName.RenamedKey;
                        item.RenamedOrder = priorName.RenamedKey == null ? priorName.Order : priorName.RenamedOrder;
                    }
                    observed[entry.Name] = item;
                    inventoryDirty = true;
                }
                if (item.LastWrite != write || item.Length != length || item.Activity != activity || item.Arrival != arrival)
                {
                    item.LastWrite = write;
                    item.Length = length;
                    item.Activity = activity;
                    item.Arrival = arrival;
                    item.ChangedAt = clock.Elapsed;
                    item.Ready = false;
                    item.HasPartial = false;
                }
                if (Routes.Companion(entry.FullName))
                {
                    item.Ready = false;
                    item.ChangedAt = clock.Elapsed;
                    result.Wait(entry.Name, "Download control file present (.aria2)");
                    continue;
                }
                if (isDirectory && !watching)
                {
                    result.Wait(entry.Name, "Waiting for folder monitoring");
                    continue;
                }
                if (!item.Ready && !item.HasPartial && clock.Elapsed - item.ChangedAt >= settle)
                {
                    if (isDirectory && HasIncompleteDownload(entry.FullName, stop))
                    {
                        item.HasPartial = true;
                        result.Wait(entry.Name, "Folder contains an incomplete download");
                        continue;
                    }
                    using (var handle = WindowsFiles.OpenItem(entry.FullName, isDirectory))
                    {
                        WindowsFiles.Info info;
                        if (WindowsFiles.TryInfo(handle, out info) && item.Matches(info))
                        {
                            long priorOrder;
                            string previousKey = item.Key;
                            item.Key = info.Key;
                            if (item.RenamedKey == item.Key) item.Order = item.RenamedOrder;
                            else if (arrival > 0 && previousKey == null) item.Order = arrival;
                            else if (!string.IsNullOrEmpty(item.BaselineKey) && item.BaselineKey != item.Key)
                                item.Order = arrival > 0 ? arrival : utc.Ticks;
                            else if (oldOrder.TryGetValue(item.Key, out priorOrder)) item.Order = priorOrder;
                            item.BaselineKey = item.Key;
                            item.Ready = true;
                            if (item.Key != previousKey) inventoryDirty = true;
                        }
                    }
                }
                if (item.Ready) candidates.Add(item);
                else result.Wait(entry.Name, item.HasPartial ? "Folder contains an incomplete download" :
                    clock.Elapsed - item.ChangedAt < settle ? "Waiting for writing to finish" : "In use or access restricted");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (UnauthorizedAccessException) { result.Wait(entry.Name, "Access denied"); }
            catch (IOException) { result.Wait(entry.Name, "Cannot read file"); }
        }

        initial = false;
        foreach (string missing in observed.Keys.Where(name => !present.Contains(name)).ToArray())
            inventoryDirty |= observed.Remove(missing);
        if (!renamed.IsEmpty)
            foreach (var pair in renamed)
                if (!present.Contains(pair.Key) && !arrivals.ContainsKey(pair.Key))
                    ((ICollection<KeyValuePair<string,string>>)renamed).Remove(pair);
        PruneEvents(arrivals, present, scanArrival);
        PruneEvents(folderActivity, present, scanActivity);

        foreach (var item in candidates) item.Protected = journal.Protected(Root,item.Key,utc);
        var ordered = candidates.OrderByDescending(item => item.Protected).ThenByDescending(item => item.Order)
            .ThenByDescending(item => item.Creation).ThenByDescending(item => item.LastWrite)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        Observed[] recent = ordered.Take(5).ToArray();
        SaveOrder(recent, result.Pending > 0);
        Observed next = recent.Length == 5 ? recent.LastOrDefault(item => !item.Protected) : null;
        result.Recent = recent.OrderBy(item => item.Order).Select(item => new RecentItem(Path.Combine(Root, item.Name),
            item.IsDirectory, item.Order, item == next, item.Protected)).ToArray();
        result.Ready = ordered.Length;
        foreach (Observed item in ordered.Skip(5).Reverse())
        {
            if (stop()) break;
            if (item.Protected)
            {
                result.Wait(item.Name,"Protected after undo");
                continue;
            }
            if (!canMove())
            {
                result.Reasons.Add(item.Name + "   ·   Sorting paused");
                continue;
            }
            if (clock.Elapsed < item.TryAfter) { result.Wait(item.Name, "Will try moving again", true); continue; }
            try
            {
                if (Move(item, () => stop() || !canMove()))
                {
                    observed.Remove(item.Name);
                    inventoryDirty = true;
                    result.Moved++;
                    result.Ready--;
                    continue;
                }
            }
            catch (UnauthorizedAccessException) { if (recoverJournal) throw; }
            catch (IOException) { if (recoverJournal) throw; }
            catch (Win32Exception) { }
            item.TryAfter = clock.Elapsed.Add(TimeSpan.FromSeconds(4));
            result.Wait(item.Name, "Source or destination is busy or unavailable", true);
        }
        if (!stop() && inventoryDirty)
        {
            SaveInventory();
            inventoryDirty = false;
        }
        return result;
    }

    internal static bool IgnoredName(string name)
    {
        return name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("~$", StringComparison.Ordinal)
            || TemporarySuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static void PruneEvents(ConcurrentDictionary<string, long> events, ISet<string> present, long cutoff)
    {
        var entries = (ICollection<KeyValuePair<string, long>>)events;
        foreach (var entry in events)
            if (entry.Value <= cutoff && !present.Contains(entry.Key)) entries.Remove(entry);
    }

    private static bool HasIncompleteDownload(string directory, Func<bool> stop)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count != 0)
        {
            if (stop()) return true;
            string path = pending.Pop();
            using (var handle = WindowsFiles.OpenDirectory(path))
            {
                WindowsFiles.Info info;
                if (!WindowsFiles.TryPlainDirectory(handle, out info))
                    throw new IOException("Could not safely check the folder contents.");
                foreach (FileSystemInfo child in new DirectoryInfo(WindowsFiles.ExtendedPath(path)).EnumerateFileSystemInfos())
                {
                    if (stop()) return true;
                    FileAttributes attributes = child.Attributes;
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0) pending.Push(child.FullName);
                    else if (PartialDownloadSuffixes.Any(suffix => child.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                        return true;
                }
            }
        }
        return false;
    }

    private void EnsureCategory(string category)
    {
        string directory = Path.Combine(Root, category);
        Directory.CreateDirectory(directory);
        using (var handle = WindowsFiles.OpenDirectory(directory))
        {
            WindowsFiles.Info info;
            if (!WindowsFiles.TryPlainDirectory(handle, out info))
                throw new IOException("Could not safely access category: " + category);

            string ini = Path.Combine(directory, "desktop.ini");
            string configuredKey;
            if (File.Exists(ini) && checkedIcons.TryGetValue(category, out configuredKey) && configuredKey == info.Key) return;
            string icon = Path.Combine(IconDirectory, category + ".ico");
            string revised = category == FolderCategory ? Path.Combine(IconDirectory, "Folders-fit.ico") : icon;
            if (!File.Exists(ini))
            {
                string selected = File.Exists(revised) ? revised : icon;
                if (!File.Exists(selected)) throw new IOException("Folder icon not found: " + category);
                using (var stream = new FileStream(ini, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                using (var writer = new StreamWriter(stream, Encoding.Unicode))
                    writer.Write("[.ShellClassInfo]\r\nConfirmFileOp=0\r\nIconFile={0}\r\nIconIndex=0\r\n", selected);
            }
            using (var config = WindowsFiles.OpenDirectory(ini))
            {
                WindowsFiles.Info configInfo;
                if (!WindowsFiles.TryInfo(config, out configInfo) ||
                    (configInfo.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new IOException("Could not safely open folder settings: " + category);
                bool managed = File.ReadLines(ini).Any(line =>
                    line.Equals("IconFile=" + icon, StringComparison.OrdinalIgnoreCase) ||
                    line.Equals("IconFile=" + revised, StringComparison.OrdinalIgnoreCase));
                if (managed)
                {
                    File.SetAttributes(ini, configInfo.Attributes | FileAttributes.Hidden | FileAttributes.System);
                    File.SetAttributes(directory, info.Attributes | FileAttributes.ReadOnly);
                    // A Date created view lists the collectors before ordinary downloads.
                    Directory.SetCreationTimeUtc(directory, new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc));
                    WindowsFiles.NotifyDirectory(directory);
                }
            }
            if (category == Routes.Other)
                foreach (string group in Routes.Groups)
                    using (new FolderGuard(Root, Path.Combine(directory,group),true)) { }
            checkedIcons[category] = info.Key;
        }
    }

    internal static string Destination(string name, bool folder)
    {
        if (folder) return FolderCategory;
        string category;
        return Extensions.TryGetValue(Path.GetExtension(name), out category)
            ? category : Path.Combine(Routes.Other, Routes.Group(name));
    }

    private bool Move(Observed item, Func<bool> stop)
    {
        string source = Path.Combine(Root, item.Name);
        if (item.IsDirectory)
        {
            bool verifyAgain;
            try { verifyAgain = HasIncompleteDownload(source, stop); }
            catch (IOException) { verifyAgain = true; }
            catch (UnauthorizedAccessException) { verifyAgain = true; }
            if (verifyAgain)
            {
                item.Ready = false;
                item.ChangedAt = clock.Elapsed;
                return false;
            }
        }
        string route = Destination(item.Name,item.IsDirectory);
        string category = route.Split(Path.DirectorySeparatorChar)[0];
        string directory = Path.Combine(Root,route);
        using (var parent = new FolderGuard(Root, directory, category == Routes.Other))
        using (var file = WindowsFiles.OpenItem(source, item.IsDirectory))
        {
            WindowsFiles.Info sourceInfo;
            if (!WindowsFiles.TryInfo(file, out sourceInfo) || sourceInfo.Key != item.Key || !item.Matches(sourceInfo)
                || (item.IsDirectory && Activity(item.Name) != item.Activity))
            {
                item.Ready = false;
                item.ChangedAt = clock.Elapsed;
                return false;
            }
            if (sourceInfo.Volume != parent.Volume) return false;

            string extension = item.IsDirectory ? "" : Path.GetExtension(item.Name);
            string stem = item.Name.Substring(0, item.Name.Length - extension.Length);
            for (int attempt = 1; attempt <= 9999; attempt++)
            {
                string suffix = attempt == 1 ? "" : " (" + attempt.ToString(CultureInfo.InvariantCulture) + ")";
                int maxStem = 255 - suffix.Length - extension.Length;
                if (maxStem < 1) return false;
                int kept = Math.Min(stem.Length, maxStem);
                if (kept > 0 && char.IsHighSurrogate(stem[kept - 1])) kept--;
                string name = stem.Substring(0, kept) + suffix + extension;
                string destination = Path.Combine(directory, name);
                string extended = WindowsFiles.ExtendedPath(destination);
                if (File.Exists(extended) || Directory.Exists(extended) || Routes.Companion(destination)) continue;

                if (stop()) return false;
                int error = RenameLogged(file,sourceInfo,source,destination,false,
                    () => stop() || (item.IsDirectory && Activity(item.Name) != item.Activity));
                if (error == 0) return true;
                if (error != 80 && error != 183) return false;
            }
            return false;
        }
    }

    private void SaveOrder(IEnumerable<Observed> newest, bool pending)
    {
        var positions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (Observed item in newest) positions[item.Key] = item.Order;
        if (pending)
        {
            foreach (var prior in oldOrder.OrderByDescending(item => item.Value).Take(5))
                if (!positions.ContainsKey(prior.Key)) positions.Add(prior.Key, prior.Value);
        }
        string content = string.Join("\r\n", positions.OrderByDescending(item => item.Value)
            .ThenBy(item => item.Key, StringComparer.Ordinal)
            .Select(item => item.Key + "\t" + item.Value.ToString(CultureInfo.InvariantCulture)));
        if (content == savedOrder) return;
        WriteState(orderPath, content);
        savedOrder = content;
        oldOrder.Clear();
        foreach (var entry in positions) oldOrder.Add(entry.Key, entry.Value);
    }

    private void SaveInventory()
    {
        string content = Root + "\r\n" + string.Join("\r\n", observed.Values
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => string.Join("\t", item.Name, item.Creation.ToString(CultureInfo.InvariantCulture),
                item.Order.ToString(CultureInfo.InvariantCulture), item.Key ?? item.BaselineKey ?? "")));
        if (content == savedInventory) return;
        WriteState(inventoryPath, content);
        savedInventory = content;
        inventoryRoot = Root;
        priorInventory.Clear();
        foreach (Observed item in observed.Values)
            priorInventory.Add(item.Name, new InventoryEntry(item.Creation, item.Order, item.Key ?? item.BaselineKey));
    }

    private static void WriteState(string path, string content)
    {
        string temporary = path + ".new";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] data = Encoding.UTF8.GetBytes(content);
            stream.Write(data, 0, data.Length);
            stream.Flush(true);
        }
        if (File.Exists(path)) File.Replace(temporary, path, null);
        else File.Move(temporary, path);
    }

    private static Dictionary<string, string> MakeExtensions()
    {
        string[] types = {
            "pdf doc docx docm dot dotx odt rtf txt md markdown csv tsv xls xlsx xlsm ods ppt pptx odp epub mobi azw azw3 pages numbers key one pub tex log html htm",
            "jpg jpeg jpe jfif png apng gif webp bmp dib tif tiff avif heic heif ico svg svgz psd psb xcf kra dng raw cr2 cr3 nef arw orf rw2 raf jxl exr hdr tga",
            "mp3 wav wave flac aac m4a m4b aif aiff ogg oga opus wma alac ape amr ac3 dts mka mid midi",
            "mp4 m4v mkv mov avi wmv webm mpeg mpg mpe m2v ts mts m2ts flv ogv 3gp 3g2 vob asf rm rmvb",
            "zip zipx rar 7z tar gz tgz bz2 tbz tbz2 xz txz zst tzst lz lzma cab arj ace sit sitx",
        };
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < types.Length; i++)
            foreach (string extension in types[i].Split(' ')) result.Add("." + extension, Categories[i]);
        return result;
    }

    private sealed class InventoryEntry
    {
        internal readonly long Creation, Order;
        internal readonly string Key;

        internal InventoryEntry(long creation, long order, string key)
        {
            Creation = creation;
            Order = order;
            Key = key;
        }
    }

    private sealed class Observed
    {
        internal readonly string Name;
        internal readonly long Creation;
        internal readonly bool IsDirectory;
        internal long LastWrite, Length, Order, Activity, Arrival;
        internal TimeSpan ChangedAt, TryAfter;
        internal string Key, BaselineKey, RenamedKey;
        internal long RenamedOrder;
        internal bool Ready, HasPartial, Protected;

        internal Observed(string name, bool isDirectory, long creation, long write, long length,
            long activity, long arrival, TimeSpan changedAt, long order)
        {
            Name = name;
            IsDirectory = isDirectory;
            Creation = creation;
            LastWrite = write;
            Length = length;
            ChangedAt = changedAt;
            Order = order;
            Activity = activity;
            Arrival = arrival;
        }

        internal bool Matches(WindowsFiles.Info info)
        {
            return info.CreationTicks == Creation && info.WriteTicks == LastWrite && (IsDirectory || info.Length == Length)
                && (info.Attributes & Ignored) == 0
                && ((info.Attributes & FileAttributes.Directory) != 0) == IsDirectory;
        }
    }
}

internal static class WindowsFiles
{
    private const uint ReadAttributes = 0x80, DeleteAccess = 0x10000;
    private const uint OpenExisting = 3, OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;

    internal static string Downloads()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        IntPtr buffer;
        const uint dontVerify = 0x4000;
        int result = SHGetKnownFolderPath(ref id, dontVerify, IntPtr.Zero, out buffer);
        try
        {
            Marshal.ThrowExceptionForHR(result);
            return Marshal.PtrToStringUni(buffer);
        }
        finally { Marshal.FreeCoTaskMem(buffer); }
    }

    internal static SafeFileHandle OpenItem(string path, bool isDirectory)
    {
        return CreateFileW(ExtendedPath(path), ReadAttributes | DeleteAccess, isDirectory ? 1U : 0U, IntPtr.Zero,
            OpenExisting, OpenReparsePoint | (isDirectory ? BackupSemantics : 0), IntPtr.Zero);
    }

    internal static SafeFileHandle OpenDirectory(string path)
    {
        return CreateFileW(ExtendedPath(path), ReadAttributes, 3, IntPtr.Zero,
            OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
    }

    internal static bool TryInfo(SafeFileHandle handle, out Info info)
    {
        info = new Info();
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out info);
    }

    internal static bool TryPlainDirectory(SafeFileHandle handle, out Info info)
    {
        return TryInfo(handle, out info) &&
            (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == FileAttributes.Directory;
    }

    // A null identity means the path is missing. A false result means its state could not be checked.
    internal static bool TryIdentity(string path, out string identity)
    {
        identity = null;
        using (var handle = CreateFileW(ExtendedPath(path), ReadAttributes, 7, IntPtr.Zero,
            OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero))
        {
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                return error == 2 || error == 3;
            }
            Info info;
            if (!TryInfo(handle, out info) || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            identity = info.Key;
            return true;
        }
    }

    internal static bool IsCurrentMove(string root, MovedItem item)
    {
        if (!Routes.ValidMove(root,item.Source,item.Path)) return false;
        try
        {
            using (new FolderGuard(root,Path.GetDirectoryName(item.Path)))
            {
                string key;
                return TryIdentity(item.Path,out key) && key == item.FileKey;
            }
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static void Reveal(string path)
    {
        IntPtr item = IntPtr.Zero, parent = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out item, 0, IntPtr.Zero));
            parent = ILClone(item);
            if (parent == IntPtr.Zero) throw new OutOfMemoryException();
            if (!ILRemoveLastID(parent)) throw new IOException("Could not locate the destination folder.");
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(parent, 1, new[] { ILFindLastID(item) }, 0));
        }
        finally
        {
            if (parent != IntPtr.Zero) ILFree(parent);
            if (item != IntPtr.Zero) Marshal.FreeCoTaskMem(item);
        }
    }

    [DllImport("user32.dll")]
    internal static extern bool DestroyIcon(IntPtr icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr item, uint flags, IntPtr attrs);
    [DllImport("shell32.dll")]
    private static extern IntPtr ILClone(IntPtr item);
    [DllImport("shell32.dll")]
    private static extern bool ILRemoveLastID(IntPtr item);
    [DllImport("shell32.dll")]
    private static extern IntPtr ILFindLastID(IntPtr item);
    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr item);
    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr[] items, uint flags);

    internal static int Rename(SafeFileHandle file, string destination)
    {
        byte[] name = Encoding.Unicode.GetBytes(ExtendedPath(destination));
        int lengthOffset = 2 * IntPtr.Size;
        int nameOffset = lengthOffset + sizeof(int);
        byte[] input = new byte[nameOffset + name.Length + 2];
        Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, input, lengthOffset, sizeof(int));
        Buffer.BlockCopy(name, 0, input, nameOffset, name.Length);
        const int fileRenameInfo = 3;
        return SetFileInformationByHandle(file, fileRenameInfo, input, (uint)input.Length)
            ? 0 : Marshal.GetLastWin32Error();
    }

    internal static void NotifyDirectory(string directory)
    {
        const uint updateItem = 0x2000, pathW = 0x0005;
        SHChangeNotify(updateItem, pathW, directory, IntPtr.Zero);
    }

    internal static string ExtendedPath(string path)
    {
        if (path.Length < 260 || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Info
    {
        internal FileAttributes Attributes;
        private uint creationLow, creationHigh, accessLow, accessHigh, writeLow, writeHigh;
        internal uint Volume;
        private uint sizeHigh, sizeLow, links, indexHigh, indexLow;

        internal long CreationTicks { get { return DateTime.FromFileTimeUtc(((long)creationHigh << 32) | creationLow).Ticks; } }
        internal long WriteTicks { get { return DateTime.FromFileTimeUtc(((long)writeHigh << 32) | writeLow).Ticks; } }
        internal long Length { get { return ((long)sizeHigh << 32) | sizeLow; } }
        internal string Stamp { get { return string.Format(CultureInfo.InvariantCulture, "{0:X}-{1:X}-{2:X}", CreationTicks, WriteTicks, Length); } }
        internal string Key { get { return string.Format("{0:X8}-{1:X8}{2:X8}", Volume, indexHigh, indexLow); } }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint eventId, uint flags, string item, IntPtr unused);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creationDisposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out Info info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, byte[] info, uint length);
}

