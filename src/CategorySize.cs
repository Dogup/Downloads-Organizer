using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Text;

internal struct CategorySize
{
    private static readonly CultureInfo DisplayCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB", "EB" };
    internal readonly long Bytes;
    internal readonly bool Complete;
    internal readonly bool Available;

    private CategorySize(long bytes, bool complete)
    {
        Bytes = bytes;
        Complete = complete;
        Available = true;
    }

    internal string Display
    {
        get
        {
            if (!Available) return "Unavailable";
            decimal value = Bytes;
            int unit = 0;
            while (value >= 1000 && unit < Units.Length - 1)
            {
                value /= 1000;
                unit++;
            }
            if (unit < Units.Length - 1 && Math.Round(value, 1, MidpointRounding.AwayFromZero) >= 1000)
            {
                value /= 1000;
                unit++;
            }
            return (Complete ? "" : "≥ ") + Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.#", DisplayCulture)
                + " " + Units[unit];
        }
    }

    internal static CategorySize Measure(string root, string category, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string rootPath = WindowsFiles.ExtendedPath(root);
        string categoryPath = Path.Combine(rootPath, category);
        if (!IsPlainDirectory(rootPath) || !IsPlainDirectory(categoryPath)) return default(CategorySize);

        long bytes = 0;
        bool complete = true;
        var directories = new Stack<DirectoryInfo>();
        directories.Push(new DirectoryInfo(categoryPath));
        while (directories.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            DirectoryInfo directory = directories.Pop();
            bool top = directory.FullName.Equals(categoryPath, StringComparison.OrdinalIgnoreCase);
            try
            {
                FileAttributes attributes = File.GetAttributes(directory.FullName);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (top) return default(CategorySize);
                    continue;
                }
                foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos("*", SearchOption.TopDirectoryOnly))
                {
                    cancellation.ThrowIfCancellationRequested();
                    try
                    {
                        FileAttributes entryAttributes = entry.Attributes;
                        if ((entryAttributes & FileAttributes.ReparsePoint) != 0) continue;
                        var child = entry as DirectoryInfo;
                        if (child != null)
                        {
                            directories.Push(child);
                            continue;
                        }
                        if (top && entry.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        long length = ((FileInfo)entry).Length;
                        if (length > long.MaxValue - bytes)
                        {
                            bytes = long.MaxValue;
                            complete = false;
                        }
                        else bytes += length;
                    }
                    catch (IOException) { complete = false; }
                    catch (UnauthorizedAccessException) { complete = false; }
                    catch (SecurityException) { complete = false; }
                }
            }
            catch (IOException) { if (top) return default(CategorySize); complete = false; }
            catch (UnauthorizedAccessException) { if (top) return default(CategorySize); complete = false; }
            catch (SecurityException) { if (top) return default(CategorySize); complete = false; }
        }
        return new CategorySize(bytes, complete);
    }

    private static bool IsPlainDirectory(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (SecurityException) { return false; }
    }
}
internal sealed class CategorySizeMonitor : IDisposable
{
    private readonly Organizer organizer;
    private readonly Action<int, string> showSize;
    private readonly string[] captions = new string[Organizer.Categories.Length];
    private readonly long[] measuredAt = new long[Organizer.Categories.Length];
    private readonly long[] retryAt = new long[Organizer.Categories.Length];
    private readonly int[] measureDelay = new int[Organizer.Categories.Length];
    private readonly bool[] shellRetry = new bool[Organizer.Categories.Length];
    private CancellationTokenSource active;
    private string root;
    private long watchVersion;
    private bool disposed;

    internal CategorySizeMonitor(Organizer organizer, Action<int, string> showSize)
    {
        this.organizer = organizer;
        this.showSize = showSize;
    }

    internal string Text(int index)
    {
        return captions[index] ?? "Measuring…";
    }

    internal async void Refresh()
    {
        if (disposed || active != null) return;
        string currentRoot = organizer.Root;
        long currentVersion = organizer.CategoryWatchVersion;
        if (currentVersion == 0) return;
        bool changedRoot = !string.Equals(root, currentRoot, StringComparison.OrdinalIgnoreCase);
        if (changedRoot || watchVersion != currentVersion)
        {
            root = currentRoot;
            watchVersion = currentVersion;
            for (int i = 0; i < measuredAt.Length; i++)
            {
                measuredAt[i] = -1;
                retryAt[i] = 0;
                measureDelay[i] = 0;
                shellRetry[i] = false;
                if (changedRoot)
                {
                    captions[i] = null;
                    showSize(i, Text(i));
                }
            }
        }

        long now = Stopwatch.GetTimestamp();
        long quietBefore = now - Stopwatch.Frequency;
        CancellationTokenSource cancellation = null;
        try
        {
            for (int i = 0; i < measuredAt.Length; i++)
            {
                long change = organizer.CategoryChangedAt(i);
                bool changed = measuredAt[i] != change;
                bool retry = retryAt[i] != 0 && retryAt[i] <= now;
                if (!(changed || retry) || change > quietBefore) continue;
                bool measure = changed || measureDelay[i] != 0;
                if (organizer.Root != currentRoot || organizer.CategoryWatchVersion != currentVersion) break;
                if (cancellation == null) active = cancellation = new CancellationTokenSource();
                CancellationToken token = cancellation.Token;
                int index = i;
                string category = Organizer.Categories[index];
                string previous = captions[index];
                var result = await Task.Run(() =>
                {
                    var size = measure ? CategorySize.Measure(currentRoot, category, token) : default(CategorySize);
                    string caption = measure ? size.Display : previous;
                    token.ThrowIfCancellationRequested();
                    bool current = organizer.Root == currentRoot && organizer.CategoryWatchVersion == currentVersion
                        && organizer.CategoryChangedAt(index) == change;
                    bool written = current && ExplorerSizeLabel.TryUpdate(currentRoot, organizer.IconDirectory, category, caption,
                        previous == null || shellRetry[index]);
                    return new { Caption = caption, Written = written, Incomplete = measure && !size.Complete };
                }, token);
                if (disposed || organizer.Root != currentRoot || organizer.CategoryWatchVersion != currentVersion) break;
                if (organizer.CategoryChangedAt(index) != change) continue;
                measuredAt[index] = change;
                // Access can return without a change event. Back off per category,
                // and avoid rescanning a complete tree just to retry a Shell write.
                int delay = result.Incomplete ? (changed ? 30 : Math.Min(300, measureDelay[index] * 2)) : 0;
                measureDelay[index] = delay;
                shellRetry[index] = !result.Written;
                int seconds = delay > 0 ? delay : (result.Written ? 0 : 30);
                retryAt[index] = seconds == 0 ? 0 : Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;
                if (result.Caption == captions[index]) continue;
                captions[index] = result.Caption;
                showSize(index, result.Caption);
            }
        }
        catch (OperationCanceledException)
        {
            if (cancellation == null || !cancellation.IsCancellationRequested) throw;
        }
        finally
        {
            active = null;
            if (cancellation != null) cancellation.Dispose();
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (active != null) active.Cancel();
    }
}

internal static class ExplorerSizeLabel
{
    private const string Section = ".ShellClassInfo";
    private const string NameKey = "LocalizedResourceName";

    internal static bool TryUpdate(string root, string iconDirectory, string category, string size, bool needsRefresh = false)
    {
        string directory = Path.Combine(root, category);
        string config = Path.Combine(directory, "desktop.ini");
        using (var rootHandle = WindowsFiles.OpenDirectory(root))
        using (var folderHandle = WindowsFiles.OpenDirectory(directory))
        using (var configHandle = WindowsFiles.OpenDirectory(config))
        {
            WindowsFiles.Info rootInfo, folderInfo, configInfo;
            if (!WindowsFiles.TryPlainDirectory(rootHandle, out rootInfo) ||
                !WindowsFiles.TryPlainDirectory(folderHandle, out folderInfo) ||
                !WindowsFiles.TryInfo(configHandle, out configInfo) ||
                (configInfo.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return false;

            string icon = ReadValue(config, "IconFile");
            string standard = Path.Combine(iconDirectory, category + ".ico");
            string revised = category == Organizer.FolderCategory ? Path.Combine(iconDirectory, "Folders-fit.ico") : standard;
            if (!string.Equals(icon, standard, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(icon, revised, StringComparison.OrdinalIgnoreCase))
                return true;

            string resource = ReadValue(config, "IconResource");
            if (resource.Length > 0 && !string.Equals(resource, icon + ",0", StringComparison.OrdinalIgnoreCase)) return true;
            string oldName = ReadValue(config, NameKey);
            string prefix = category + " · ";
            if (oldName.Length > 0 && !oldName.StartsWith(prefix, StringComparison.Ordinal))
                return true;
            string label = prefix + (size == "Unavailable" ? "?" : size);
            if (oldName == label && !needsRefresh) return true;
            if (oldName != label && !WritePrivateProfileString(Section, NameKey, label, config)) return false;
            // Reapply only the managed icon via Shell. A raw INI edit leaves Explorer's
            // localized folder name cached even when SHCNE_UPDATEITEM is delivered.
            var settings = new FolderSettings {
                Size = (uint)Marshal.SizeOf(typeof(FolderSettings)), Mask = 0x10, Icon = icon
            };
            int hr = SHGetSetFolderCustomSettings(ref settings, directory, 2); // FCS_FORCEWRITE
            WindowsFiles.NotifyDirectory(directory);
            return hr >= 0;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FolderSettings
    {
        public uint Size, Mask;
        public IntPtr ViewId, WebTemplate;
        public uint WebTemplateLength;
        public IntPtr TemplateVersion, InfoTip;
        public uint InfoTipLength;
        public IntPtr ClassId;
        public uint Flags;
        public string Icon;
        public uint IconLength;
        public int IconIndex;
        public IntPtr Logo;
        public uint LogoLength;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHGetSetFolderCustomSettings(ref FolderSettings settings, string path, uint mode);

    private static string ReadValue(string path, string key)
    {
        var buffer = new StringBuilder(4096);
        GetPrivateProfileString(Section, key, "", buffer, (uint)buffer.Capacity, path);
        return buffer.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetPrivateProfileString(string section, string key, string fallback,
        StringBuilder value, uint capacity, string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool WritePrivateProfileString(string section, string key, string value, string path);
}
