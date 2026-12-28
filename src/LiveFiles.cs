using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ModifyItemAttributes;

// Poll a small slice per frame. Unity's Mono does not reliably send rename notifications for editor saves.
internal sealed class LiveFiles
{
    private readonly Dictionary<string, long> stamps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> pending = new(StringComparer.OrdinalIgnoreCase);
    private string[] paths;
    private int cursor;

    internal LiveFiles(IEnumerable<string> files) => Track(files);

    internal void Track(IEnumerable<string> files)
    {
        paths = files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        cursor = 0;
        foreach (var path in paths) if (!stamps.ContainsKey(path)) Accept(path);
    }

    private static long Stamp(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.LastWriteTimeUtc.Ticks ^ file.Length : -1L;
    }

    internal void Accept(string path)
    {
        stamps[path] = Stamp(path);
        pending.Remove(path);
    }

    internal IEnumerable<string> Poll(int budget = 48)
    {
        for (int i = 0; i < Math.Min(paths.Length, budget); i++)
        {
            string path = paths[cursor];
            cursor = (cursor + 1) % paths.Length;
            long now = Stamp(path);
            if (stamps[path] == now) { pending.Remove(path); continue; }
            if (!pending.TryGetValue(path, out var last) || last != now) { pending[path] = now; continue; }
            pending.Remove(path);
            stamps[path] = now;
            yield return path;
        }
    }
}
