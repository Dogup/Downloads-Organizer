using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Microsoft.Win32.SafeHandles;

internal static class Routes
{
    internal const string Other = "Other";
    internal static readonly string[] Groups = {
        "Programs", "AI Models", "3D Models", "Configuration", "Miscellaneous"
    };
    private static readonly Dictionary<string,string> ByType = Map();
    private static Dictionary<string,string> Map()
    {
        var types = new[] {
            "exe msi msix msixbundle appx appxbundle msu msp apk aab",
            "safetensors gguf ggml onnx ckpt pt pth tflite torchscript lora h5 keras",
            "glb gltf obj mtl fbx blend stl dae 3ds 3mf ply usdz usd usda usdc step stp",
            "json jsonc jsonl yaml yml ini conf config cfg toml xml properties jinja jinja2"
        };
        var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<types.Length;i++)
            foreach(string type in types[i].Split(' ')) result.Add("."+type,Groups[i]);
        return result;
    }

    internal static string Group(string name)
    {
        string group;
        return ByType.TryGetValue(Path.GetExtension(name), out group) ? group : Groups[4];
    }

    internal static bool Same(string first, string second)
    {
        return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool PlainPath(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) ||
            path.IndexOf(':', 2) >= 0 || !Same(Path.GetFullPath(path), path)) return false;
        string leaf = Path.GetFileName(path);
        return leaf.Length > 0 && leaf.TrimEnd(' ','.') == leaf && leaf.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    internal static bool ValidMove(string root, string from, string to)
    {
        try
        {
            if (!PlainPath(from) || !PlainPath(to)) return false;
            string parent = Path.GetDirectoryName(from), dest = Path.GetDirectoryName(to);
            string other = Path.Combine(root,Other);
            bool nested = Same(Path.GetDirectoryName(dest),other) && Groups.Contains(Path.GetFileName(dest)) &&
                Same(Group(from), Path.GetFileName(dest));
            if (Same(parent, other)) return nested && Same(Path.GetFileName(from), Path.GetFileName(to));
            return Same(parent,root) && (nested || (Same(Path.GetDirectoryName(dest), root) &&
                Organizer.Categories.Contains(Path.GetFileName(dest))));
        }
        catch(ArgumentException) { return false; }
        catch(NotSupportedException) { return false; }
        catch(IOException) { return false; }
    }

    internal static bool Companion(string path)
    {
        if (Path.GetFileName(path).Length > 249) return false;
        string key;
        if (!WindowsFiles.TryIdentity(path + ".aria2", out key))
            throw new IOException("Could not access the download control file.");
        return key != null;
    }
}

// Keep every parent pinned, including Other when opening a subcategory.
internal sealed class FolderGuard : IDisposable
{
    private readonly Stack<SafeFileHandle> handles = new Stack<SafeFileHandle>();
    internal uint Volume { get; private set; }

    internal FolderGuard(string root, string folder, bool createLeaf = false)
    {
        try
        {
            Pin(root);
            if (Routes.Same(root,folder)) return;
            string parent = Path.GetDirectoryName(folder);
            if (!Routes.Same(parent,root))
            {
                if (!Routes.Same(parent,Path.Combine(root,Routes.Other)) ||
                    !Routes.Groups.Contains(Path.GetFileName(folder))) throw new IOException("Unrecognized subfolder.");
                Pin(parent);
            }
            else if (!Organizer.Categories.Contains(Path.GetFileName(folder))) throw new IOException("Unrecognized category.");
            if (createLeaf) Directory.CreateDirectory(folder);
            Pin(folder);
        }
        catch { Dispose(); throw; }
    }

    private void Pin(string path)
    {
        var handle = WindowsFiles.OpenDirectory(path);
        handles.Push(handle);
        WindowsFiles.Info info;
        if (!WindowsFiles.TryPlainDirectory(handle,out info)) throw new IOException("Could not safely access the folder.");
        Volume = info.Volume;
    }
    public void Dispose() { while(handles.Count>0) handles.Pop().Dispose(); }
}
