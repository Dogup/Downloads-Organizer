using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualBasic.FileIO;

internal sealed class MoveJournal
{
    internal readonly string Path;
    private readonly Dictionary<string, string[]> pending = new Dictionary<string, string[]>(StringComparer.Ordinal);
    private readonly List<MovedItem> newest = new List<MovedItem>(10);
    internal MovedItem[] Recent { get; private set; }
    internal bool HasPending { get { return pending.Count != 0; } }
    private bool loaded, legacy;
    private const string Header = "Time,Operation,Status,Source,Destination,FileID";
    private readonly Dictionary<string,DateTime> protections = new Dictionary<string,DateTime>(StringComparer.OrdinalIgnoreCase);
    internal const int ProtectionLimit = 4;
    private static string ProtectionKey(string root, string key) { return root + "|" + key; }
    internal bool Protected(string root, string key, DateTime now)
    {
        DateTime until;
        return protections.Count != 0 && protections.TryGetValue(ProtectionKey(root,key),out until) && now < until;
    }
    internal int ProtectionCount(string root)
    {
        DateTime now = DateTime.UtcNow;
        foreach (var entry in protections.Where(pair => pair.Value <= now).ToList()) protections.Remove(entry.Key);
        var missing = new HashSet<string>(protections.Keys.Where(k =>
            k.StartsWith(root + "|", StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        int count = missing.Count;
        if (count == 0) return 0;

        // Only a user-initiated undo needs a live count. Match identities, including
        // renamed or still settling items, without reading any file contents.
        int unknown = 0;
        using (new FolderGuard(root, root))
        foreach (var entry in new DirectoryInfo(WindowsFiles.ExtendedPath(root)).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            string key;
            if (!WindowsFiles.TryIdentity(entry.FullName, out key)) unknown++;
            else if (key != null) missing.Remove(ProtectionKey(root, key));
            if (missing.Count == 0) return count;
        }
        // A locked item may be protected. Never release its slot on a failed read.
        if (unknown == 0)
            foreach (string key in missing) protections.Remove(key);
        return count - Math.Max(0, missing.Count - unknown);
    }

    internal MoveJournal(string path)
    {
        Path = path;
        Recent = new MovedItem[0];
        if (!File.Exists(path))
            File.WriteAllText(path, "Time,Operation,Status,Source,Destination,FileID,FileStamp\r\n", new UTF8Encoding(true));
    }

    internal void Load()
    {
        if (loaded) return;
        pending.Clear();
        newest.Clear();
        if (File.Exists(Path))
        {
            using (var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
            {
                string line;
                bool first = true;
                while ((line = reader.ReadLine()) != null)
                {
                    if (first) { legacy = line == Header; first = false; }
                    string[] row = ReadRow(line);
                    Guid id;
                    if (row != null && (row.Length == 6 || row.Length == 7) && Guid.TryParseExact(row[1], "N", out id) && row[5].Length == 25)
                        Record(row);
                }
            }
        }
        Recent = newest.ToArray();
        loaded = true;
    }

    internal void Append(string id, string state, string source, string destination, string fileKey, string stamp = "")
    {
        Load();
        // Upgrade the header only when the first extended row is needed. Keep the
        // original log intact in case the user rolls back to the previous build.
        if (legacy && File.Exists(Path))
        {
            string temp = Path + "." + Guid.NewGuid().ToString("N") + ".new";
            bool owned = false;
            try
            {
                using (var input = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owned = true;
                    while (input.Position < input.Length && input.ReadByte() != 10) { }
                    byte[] bytes = Encoding.UTF8.GetBytes("\uFEFF" + Header + ",FileStamp\r\n");
                    output.Write(bytes,0,bytes.Length);
                    input.CopyTo(output);
                    output.Flush(true);
                }
                File.Replace(temp,Path,Path + ".3.2-" + Guid.NewGuid().ToString("N") + ".bak");
            }
            finally { if (owned && File.Exists(temp)) File.Delete(temp); }
            legacy = false;
        }
        string time = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture);
        string row = string.Join(",", time, id, state, Quote(source), Quote(destination), fileKey, stamp) + "\r\n";
        using (var stream = new FileStream(Path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
        {
            const string header = "\uFEFFTime,Operation,Status,Source,Destination,FileID,FileStamp\r\n";
            if (stream.Length == 0)
            {
                byte[] headerBytes = Encoding.UTF8.GetBytes(header);
                stream.Write(headerBytes, 0, headerBytes.Length);
            }
            else
            {
                stream.Seek(-1, SeekOrigin.End);
                if (stream.ReadByte() != '\n') stream.WriteByte((byte)'\n');
            }
            byte[] bytes = Encoding.UTF8.GetBytes(row);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }
        Record(new[] { time, id, state, source, destination, fileKey, stamp });
        if (state == "Moved" || state == "Undone") Recent = newest.ToArray();
    }

    private void Record(string[] row)
    {
        string id = row[1], state = row[2];
        if (state == "Prepared" || state == "Unresolved" || state == "Undo started" || state == "Undo unresolved")
            pending[id] = row;
        else if (state == "Moved" || state == "Undone" || state == "Canceled" || state.StartsWith("Win32 ", StringComparison.Ordinal))
            pending.Remove(id);
        if (state != "Moved" && state != "Undone") return;
        DateTimeOffset time;
        if (!DateTimeOffset.TryParseExact(row[0], "o", CultureInfo.InvariantCulture, DateTimeStyles.None, out time)) return;
        try
        {
            if (!Routes.PlainPath(row[3]) || !Routes.PlainPath(row[4])) return;
            if (string.IsNullOrEmpty(System.IO.Path.GetFileName(row[4]))) return;
        }
        catch (ArgumentException) { return; }
        catch (NotSupportedException) { return; }
        catch (PathTooLongException) { return; }
        newest.RemoveAll(m => m.FileKey == row[5]);
        string protection = ProtectionKey(System.IO.Path.GetDirectoryName(state == "Undone" ? row[4] : row[3]),row[5]);
        if (state == "Undone")
        {
            if (time.UtcDateTime <= DateTime.UtcNow && time.UtcDateTime > DateTime.UtcNow.AddMinutes(-15))
                protections[protection] = time.UtcDateTime.AddMinutes(15);
            return;
        }
        protections.Remove(protection);
        newest.Insert(0, new MovedItem(row[4], row[5], time, row[3], row.Length == 7 ? row[6] : ""));
        if (newest.Count > 10) newest.RemoveAt(10);
    }

    private static string Quote(string value)
    {
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    internal void Recover(string root)
    {
        Load();
        foreach (string[] row in pending.Values.ToArray())
        {
            bool undo = row[2].StartsWith("Undo ",StringComparison.Ordinal);
            string state = undo ? "Undo unresolved" : "Unresolved";
            string source = row[3], destination = row[4], key = row[5];
            string categoryPath = undo ? source : destination;
            if (!Routes.ValidMove(root, undo ? destination : source, categoryPath)) continue;
            try
            {
                using (new FolderGuard(root, System.IO.Path.GetDirectoryName(categoryPath)))
                {
                    string sourceKey, destinationKey;
                    if (WindowsFiles.TryIdentity(source, out sourceKey) &&
                        WindowsFiles.TryIdentity(destination, out destinationKey))
                    {
                        if (sourceKey != key && destinationKey == key) state = undo ? "Undone" : "Moved";
                        else if (sourceKey == key && destinationKey != key) state = "Canceled";
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (state != row[2]) Append(row[1], state, source, destination, key, row.Length == 7 ? row[6] : "");
        }
    }

    private static string[] ReadRow(string line)
    {
        // A torn row must not consume the next record.
        using (var parser = new TextFieldParser(new StringReader(line)))
        {
            parser.SetDelimiters(",");
            parser.HasFieldsEnclosedInQuotes = true;
            parser.TrimWhiteSpace = false;
            try { return parser.ReadFields(); }
            catch (MalformedLineException) { return null; }
        }
    }
}
