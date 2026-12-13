using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

internal sealed class CatalogEntry
{
    internal readonly string Path, Key, Stamp, Type, Name;
    internal readonly bool IsFolder;
    internal string Target { get { return System.IO.Path.Combine(Routes.Group(Name),Name); } }

    internal CatalogEntry(string path, bool folder, string key, string stamp)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        IsFolder = folder;
        Key = key;
        Stamp = stamp;
        Type = folder ? "Folder" : System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (Type == "") Type = "No extension";
    }
}

internal static class Catalog
{
    // Read just the requested collection. The five owned subfolders belong to the same view.
    internal static List<CatalogEntry> Read(string root, string category, CancellationToken token)
    {
        var entries = new List<CatalogEntry>();
        string dir = Path.Combine(root,category);
        ReadFolder(root,dir,entries,token,category == Routes.Other);
        return entries;
    }

    private static void ReadFolder(string root,string dir,List<CatalogEntry> entries,CancellationToken token,bool other)
    {
        using (new FolderGuard(root,dir))
        foreach (var file in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0 ||
                Routes.Same(file.Name,"desktop.ini")) continue;
            bool folder = file is DirectoryInfo;
            if (other && folder && Routes.Groups.Contains(file.Name))
            {
                ReadFolder(root,file.FullName,entries,token,false);
                continue;
            }
            string key = null, stamp = null;
            if (other && !folder && !Organizer.IgnoredName(file.Name) && !Routes.Companion(file.FullName))
            {
                using (var h = WindowsFiles.OpenDirectory(file.FullName))
                {
                    WindowsFiles.Info info;
                    if (WindowsFiles.TryInfo(h,out info) && (info.Attributes & FileAttributes.ReparsePoint)==0)
                    {
                        key = info.Key;
                        stamp = info.Stamp;
                    }
                }
            }
            entries.Add(new CatalogEntry(file.FullName,folder,key,stamp));
        }
    }
}

internal sealed partial class Organizer
{
    // Commands run on the same serialized worker as automatic moves.
    internal bool Undo(MovedItem item)
    {
        if (!journal.Recent.Contains(item) || !Routes.ValidMove(Root,item.Source,item.Path) ||
            IgnoredName(Path.GetFileName(item.Source)) || CategoryNames.Contains(Path.GetFileName(item.Source))) return false;
        bool toRoot = Routes.Same(Path.GetDirectoryName(item.Source),Root);
        if (toRoot && journal.ProtectionCount(Root) >= MoveJournal.ProtectionLimit)
            return false;
        using (new FolderGuard(Root,Path.GetDirectoryName(item.Path)))
        {
            bool folder = (File.GetAttributes(WindowsFiles.ExtendedPath(item.Path)) & FileAttributes.Directory) != 0;
            using (var file = WindowsFiles.OpenItem(item.Path,folder))
            {
                WindowsFiles.Info info;
                if (!WindowsFiles.TryInfo(file,out info) || info.Key != item.FileKey || (info.Attributes & Ignored) != 0 ||
                    (!string.IsNullOrEmpty(item.Stamp) ? info.Stamp != item.Stamp : info.WriteTicks > item.Time.UtcTicks) ||
                    (folder && HasIncompleteDownload(item.Path,()=>false))) return false;
                if (!Transfer(file,info,item.Path,item.Source,true)) return false;
                if (toRoot) NoteActivity(Path.GetFileName(item.Source),true);
                return true;
            }
        }
    }

    internal bool SortOther(CatalogEntry entry)
    {
        string other = Path.Combine(Root,Routes.Other);
        if (entry.Key == null || entry.IsFolder || !Routes.Same(Path.GetDirectoryName(entry.Path),other) ||
            IgnoredName(entry.Name)) return false;
        string dest = Path.Combine(other,entry.Target);
        if (!Routes.ValidMove(Root,entry.Path,dest)) return false;
        using (new FolderGuard(Root,Path.GetDirectoryName(dest),true))
        using (var file = WindowsFiles.OpenItem(entry.Path,false))
        {
            WindowsFiles.Info info;
            if (!WindowsFiles.TryInfo(file,out info) || info.Key != entry.Key || info.Stamp != entry.Stamp ||
                (info.Attributes & Ignored) != 0 || DateTime.UtcNow.Ticks - info.WriteTicks < settle.Ticks) return false;
            return Transfer(file,info,entry.Path,dest,false);
        }
    }

    private bool Transfer(Microsoft.Win32.SafeHandles.SafeFileHandle file, WindowsFiles.Info info,
        string from, string to, bool undo)
    {
        string existing;
        if (!WindowsFiles.TryIdentity(to,out existing) || existing != null ||
            Routes.Companion(from) || Routes.Companion(to)) return false;
        return RenameLogged(file,info,from,to,undo,null) == 0;
    }

    private int RenameLogged(Microsoft.Win32.SafeHandles.SafeFileHandle file, WindowsFiles.Info info,
        string from, string to, bool undo, Func<bool> cancelled)
    {
        string id = Guid.NewGuid().ToString("N");
        recoverJournal = true;
        journal.Append(id,undo ? "Undo started" : "Prepared",from,to,info.Key,info.Stamp);
        if ((cancelled != null && cancelled()) || Routes.Companion(from) || Routes.Companion(to))
        {
            journal.Append(id,"Canceled",from,to,info.Key,info.Stamp);
            recoverJournal = false;
            return -1;
        }
        int error = WindowsFiles.Rename(file,to);
        journal.Append(id,error == 0 ? (undo ? "Undone" : "Moved") : "Win32 "+error,from,to,info.Key,info.Stamp);
        recoverJournal = false;
        if (error != 0) return error;
        string category = (undo ? from : to).Substring(Root.Length + 1).Split(Path.DirectorySeparatorChar)[0];
        MarkCategoryChanged(CategoryIndices[category]);
        return 0;
    }
}
