using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ModifyItemAttributes;

internal sealed class MiaText
{
    private const string EnglishFile = "en_us.json";
    private const string ChineseFile = "zh_cn.json";
    private const string EnglishResource = "Lang/" + EnglishFile;
    private const string ChineseResource = "Lang/" + ChineseFile;
    private static readonly char[] FormatBraces = { '{', '}' };
    private static readonly Lazy<MiaText> Default = new(() => Load(Path.GetDirectoryName(typeof(MiaText).Assembly.Location)));
    private static MiaText current;

    private readonly IReadOnlyDictionary<string, string> english, chinese, fallbackEnglish, fallbackChinese;

    private MiaText(
        IReadOnlyDictionary<string, string> english,
        IReadOnlyDictionary<string, string> chinese,
        IReadOnlyDictionary<string, string> fallbackEnglish,
        IReadOnlyDictionary<string, string> fallbackChinese)
    {
        this.english = english;
        this.chinese = chinese;
        this.fallbackEnglish = fallbackEnglish;
        this.fallbackChinese = fallbackChinese;
    }

    internal static bool IsChinese
    {
        get
        {
            try
            {
                var lang = Locale.currentLangName;
                if (!string.IsNullOrWhiteSpace(lang))
                    return lang.IndexOf("zh", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           lang.Contains("中文") ||
                           lang.IndexOf("chinese", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
            }
            return CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal static void Initialize(string pluginDirectory, Action<string> warn) => current = Load(pluginDirectory, warn);

    internal static string Get(string key, params object[] args) => Get(key, IsChinese, args);

    internal static string Get(string key, bool chinese, params object[] args) =>
        (current ?? Default.Value).Resolve(key, chinese, args);

    internal static MiaText Load(string pluginDirectory, Action<string> warn = null)
    {
        var embeddedEn = ReadEmbedded(EnglishResource, warn);
        var embeddedZh = ReadEmbedded(ChineseResource, warn);
        string directory = string.IsNullOrWhiteSpace(pluginDirectory) ? null : Path.Combine(pluginDirectory, "Lang");
        return new MiaText(
            ReadFile(directory, EnglishFile, warn),
            ReadFile(directory, ChineseFile, warn),
            embeddedEn,
            embeddedZh);
    }

    internal string Resolve(string key, bool preferChinese, params object[] args)
    {
        if (preferChinese)
        {
            if (TryFormat(chinese, key, args, out var zh)) return zh;
            if (TryFormat(fallbackChinese, key, args, out var zhFallback)) return zhFallback;
            if (TryFormat(english, key, args, out var en)) return en;
            return TryFormat(fallbackEnglish, key, args, out var enFallback) ? enFallback : key;
        }
        if (TryFormat(english, key, args, out var looseEn)) return looseEn;
        if (TryFormat(fallbackEnglish, key, args, out var builtInEn)) return builtInEn;
        if (TryFormat(chinese, key, args, out var looseZh)) return looseZh;
        return TryFormat(fallbackChinese, key, args, out var builtInZh) ? builtInZh : key;
    }

    private static Dictionary<string, string> ReadEmbedded(string resourceName, Action<string> warn)
    {
        try
        {
            using var stream = typeof(MiaText).Assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return new Dictionary<string, string>(StringComparer.Ordinal);
            using var reader = new StreamReader(stream);
            return Read(reader, resourceName, warn);
        }
        catch (Exception ex)
        {
            warn?.Invoke($"无法读取内置语言资源 '{resourceName}'：{ex.Message}");
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static Dictionary<string, string> ReadFile(string directory, string file, Action<string> warn)
    {
        if (directory != null)
        {
            string path = Path.Combine(directory, file);
            try
            {
                using var reader = File.OpenText(path);
                return Read(reader, path, warn);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                warn?.Invoke($"无法读取语言文件 '{path}'：{ex.Message}");
            }
        }
        return new Dictionary<string, string>(StringComparer.Ordinal);
    }

    internal static Dictionary<string, string> Read(TextReader input, string source, Action<string> warn)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        using var json = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
        var data = JObject.Load(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (json.Read()) throw new JsonReaderException("语言文件只能包含单个 JSON 对象。");
        foreach (var property in data.Properties())
        {
            if (property.Value.Type == JTokenType.String && property.Value.Value<string>() is { } text && !string.IsNullOrWhiteSpace(text))
                entries.Add(property.Name, text);
            else
                warn?.Invoke($"忽略无效语言键 '{property.Name}' ({source})：需要非空字符串。");
        }
        return entries;
    }

    private static bool TryFormat(IReadOnlyDictionary<string, string> entries, string key, object[] args, out string result)
    {
        if (entries.TryGetValue(key, out var text))
        {
            try
            {
                result = args.Length == 0 && text.IndexOfAny(FormatBraces) < 0
                    ? text : string.Format(CultureInfo.CurrentCulture, text, args);
                return true;
            }
            catch (FormatException) { }
        }
        result = string.Empty;
        return false;
    }
}
