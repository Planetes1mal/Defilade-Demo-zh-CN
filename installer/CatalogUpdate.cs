using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;

internal static class CatalogUpdate
{
    private static readonly Lazy<Dictionary<string, object>> Bundled =
        new Lazy<Dictionary<string, object>>(ReadBundled);

    private static Dictionary<string, object> ReadBundled()
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DefiladePayload.zip"))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
        using (var entry = archive.GetEntry(InstallerCore.TranslationPath).Open())
        using (var result = new MemoryStream())
        {
            entry.CopyTo(result);
            return Parse(result.ToArray());
        }
    }

    private static Dictionary<string, object> Parse(byte[] bytes)
    {
        return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 32 }
            .Deserialize<Dictionary<string, object>>(InstallerCore.Utf8.GetString(bytes));
    }

    private static bool Same(object a, object b)
    {
        var obj = a as IDictionary<string, object>;
        if (obj != null)
        {
            var other = b as IDictionary<string, object>;
            return other != null && obj.Count == other.Count &&
                obj.All(kv => other.ContainsKey(kv.Key) && Same(kv.Value, other[kv.Key]));
        }
        var arr = a as IList;
        if (arr == null) return Object.Equals(a, b);
        var rest = b as IList;
        return rest != null && arr.Count == rest.Count && arr.Cast<object>().Zip(rest.Cast<object>(), Same).All(x => x);
    }

    internal static void Verify(byte[] bytes)
    {
        var table = Parse(bytes);
        var original = Bundled.Value;
        if (table == null || table.Count != original.Count || !original.Keys.All(table.ContainsKey))
            throw new InvalidDataException("译表与本安装器的数据格式不同。");
        foreach (var kv in original)
        {
            if (kv.Key == "ui")
            {
                var items = table[kv.Key] as IDictionary<string, object>;
                if (items == null || items.Any(item => item.Key.Length == 0 || !(item.Value is string)))
                    throw new InvalidDataException("译文条目必须包含原文和译文。");
            }
            else if (kv.Key == "tutorial_clips")
            {
                var was = (IDictionary<string, object>)kv.Value;
                var now = table[kv.Key] as IDictionary<string, object>;
                if (now == null || now.Count != was.Count || !was.Keys.All(k => now.ContainsKey(k) && now[k] is string))
                    throw new InvalidDataException("教程字幕与当前游戏的音频清单不符。");
            }
            else if (kv.Key == "licenses")
            {
                var was = (IDictionary<string, object>)kv.Value;
                var now = table[kv.Key] as IDictionary<string, object>;
                if (now == null || now.Count != was.Count || !was.Keys.All(now.ContainsKey))
                    throw new InvalidDataException("许可条目与当前引擎不符。");
                foreach (var item in was)
                {
                    var before = (IDictionary<string, object>)item.Value;
                    var after = now[item.Key] as IDictionary<string, object>;
                    if (after == null || before.Count != after.Count ||
                        !before.All(p => after.ContainsKey(p.Key) && (p.Key == "translation" || p.Key == "source" ? after[p.Key] is string : Same(p.Value, after[p.Key]))))
                        throw new InvalidDataException("许可原文或格式与当前引擎不符。");
                }
            }
            else if (kv.Key == "patterns")
            {
                var oldPatterns = kv.Value as IList;
                var newPatterns = table[kv.Key] as IList;
                if (oldPatterns == null || newPatterns == null || oldPatterns.Count != newPatterns.Count)
                    throw new InvalidDataException("此版本修改了匹配规则，需要新版安装器。");
                for (int i = 0; i < oldPatterns.Count; i++)
                {
                    var was = oldPatterns[i] as IDictionary<string, object>;
                    var now = newPatterns[i] as IDictionary<string, object>;
                    if (was == null || now == null || was.Count != now.Count ||
                        !was.All(p => now.ContainsKey(p.Key) && (p.Key == "replace" ? now[p.Key] is string : Same(now[p.Key], p.Value))))
                        throw new InvalidDataException("此版本修改了匹配规则，需要新版安装器。");
                }
            }
            else if (kv.Key == "entries")
            {
                var oldRows = kv.Value as IList;
                var rows = table[kv.Key] as IList;
                if (oldRows == null || rows == null || rows.Count != oldRows.Count)
                    throw new InvalidDataException("此版本修改了菜单结构，需要新版安装器。");
                for (int i = 0; i < rows.Count; i++)
                {
                    var was = oldRows[i] as IDictionary<string, object>;
                    var now = rows[i] as IDictionary<string, object>;
                    if (was == null || now == null || was.Count != now.Count ||
                        !was.All(p => now.ContainsKey(p.Key) && (p.Key == "target" ? now[p.Key] is string || now[p.Key] == null : Same(now[p.Key], p.Value))))
                        throw new InvalidDataException("菜单标识或原文与安装器绑定的版本不符。");
                }
            }
            else if (!Same(kv.Value, table[kv.Key]))
                throw new InvalidDataException("更新包修改了语言资源以外的结构，需要相应版本的安装器。");
        }
    }
}
