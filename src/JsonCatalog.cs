using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace ModifyItemAttributes;

// Keep unknown rows (e.g. temporarily disabled mods) and extra fields intact on save.
internal sealed class JsonCatalog<T> where T : class
{
    private static readonly JsonSerializer Codec = JsonSerializer.Create(new JsonSerializerSettings
    {
        ContractResolver = new DefaultContractResolver { NamingStrategy = new CamelCaseNamingStrategy() },
        NullValueHandling = NullValueHandling.Include,
        DateParseHandling = DateParseHandling.None,
        TypeNameHandling = TypeNameHandling.None,
        MaxDepth = 32
    });

    private readonly string path;
    private readonly JObject rows;
    private string original;
    private bool changed;

    private readonly string singleKey;
    internal string PathName => path;
    internal IEnumerable<string> Keys { get { foreach (var p in rows.Properties()) if (p.Name != "$item") yield return p.Name; } }
    internal void RemoveMarker() { if (rows.Remove("$item")) changed = true; }
    internal bool Contains(string key) => rows.Property(key, StringComparison.Ordinal) != null;
    internal JObject Raw(string key) => (JObject)rows[key];
    internal void Seed(string key, JObject source)
    {
        if (Contains(key)) return;
        rows.Add(key, source.DeepClone());
        changed = true;
    }

    internal JsonCatalog(string path, string singleKey = null)
    {
        this.path = path ?? throw new ArgumentNullException(nameof(path));
        this.singleKey = singleKey;
        if (!File.Exists(path))
        {
            rows = new JObject();
            changed = true;
            return;
        }

        original = File.ReadAllText(path);
        using var reader = new JsonTextReader(new StringReader(original))
        {
            DateParseHandling = DateParseHandling.None, MaxDepth = 32
        };
        var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        rows = singleKey == null ? root : new JObject { [singleKey] = root };
        if (reader.Read()) throw new InvalidDataException("JSON 根对象后还有内容。");
    }

    internal T GetOrAdd(string key, T snapshot)
    {
        if (rows.TryGetValue(key, StringComparison.Ordinal, out var token))
        {
            if (token.Type != JTokenType.Object) throw new InvalidDataException(key + " 必须是对象。");
            return token.ToObject<T>(Codec);
        }
        rows.Add(key, JObject.FromObject(snapshot, Codec));
        changed = true;
        return snapshot;
    }

    internal void SaveIfChanged()
    {
        if (!changed) return;
        var content = (singleKey == null ? rows : rows[singleKey]).ToString(Formatting.Indented) + Environment.NewLine;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            if (original == null) File.Move(temp, path);
            else
            {
                if (File.ReadAllText(path) != original)
                    throw new IOException("文件已被外部修改。请先热重载，核对内容后再保存。");
                File.Replace(temp, path, path + ".bak");
            }
            original = content;
            changed = false;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void SaveRow(string key, T value)
    {
        var previous = rows[key] ?? throw new KeyNotFoundException(key);
        var updated = (JObject)previous.DeepClone();
        foreach (var pair in JObject.FromObject(value, Codec)) updated[pair.Key] = pair.Value;
        rows[key] = updated;
        changed = true;
        try { SaveIfChanged(); }
        catch { rows[key] = previous; changed = false; throw; }
    }

    // Prepare an independent candidate for validation. The live file and its cache change only on commit.
    internal JsonCatalog<T> Stage(string key, T value, bool insert)
    {
        var candidate = new JsonCatalog<T>(path, singleKey);
        if (candidate.original != original) throw new IOException("文件已被外部修改，请先热重载。");
        Check.Require(candidate.Contains(key) != insert, "配方已变更，请先热重载。");
        var row = insert ? new JObject() : candidate.Raw(key);
        foreach (var pair in JObject.FromObject(value, Codec)) row[pair.Key] = pair.Value;
        if (insert) candidate.rows.Add(key, row);
        candidate.changed = true;
        return candidate;
    }
}

internal static class Check
{
    internal static void Range(float? value, string label, float min = 0, float max = float.MaxValue)
    {
        if (value.HasValue && (float.IsNaN(value.Value) || value < min || value > max))
            throw new InvalidDataException(label + " 数值超出范围。");
    }

    internal static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }
}
