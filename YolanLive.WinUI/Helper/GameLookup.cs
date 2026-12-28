using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using YolanLive.Core.Models;

namespace YolanLive.WinUI.Helper;

// Aliases aid search only. They never change platform identifiers or merge editions.
internal static class GameLookup
{
    static readonly Dictionary<string,string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LOL"] = ["英雄联盟"], ["R6"] = ["彩虹六号"], ["R6S"] = ["彩虹六号"],
        ["PUBG"] = ["绝地求生", "吃鸡行动"], ["吃鸡"] = ["绝地求生","吃鸡行动"],
        ["瓦"] = ["无畏契约","瓦罗兰特"], ["瓦罗兰特"] = ["无畏契约"], ["VALORANT"] = ["无畏契约","瓦罗兰特"],
        ["CS2"] = ["反恐精英2","反恐精英全球攻势","CSGO"], ["DNF"] = ["地下城与勇士"],
        ["OW"] = ["守望先锋"], ["WOW"] = ["魔兽世界"], ["TFT"] = ["云顶之弈"], ["CF"] = ["穿越火线"],
        ["APEX"] = ["Apex英雄"], ["MC"] = ["我的世界"], ["GTA5"] = ["侠盗猎车手5"], ["COD"] = ["使命召唤"]
    };
    internal static string Key(string name) => new((name ?? "").Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c) && c != ':').ToArray());
    internal static bool Match(string name, string query)
    {
        var key = Key(name);
        if (key.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (Aliases.TryGetValue(query, out var targets) && targets.Any(t => key.StartsWith(t,StringComparison.OrdinalIgnoreCase))) return true;
        if (query.Length < 2 || !query.All(char.IsAsciiLetterOrDigit)) return false;
        return phonetics.TryGetValue(name, out var pair) &&
            (pair.Full.Contains(query,StringComparison.OrdinalIgnoreCase) || pair.Initials.Contains(query,StringComparison.OrdinalIgnoreCase));
    }

    internal static bool NeedsIndex(string query, IEnumerable<string> names)
        => query.Length >= 2 && query.All(char.IsAsciiLetterOrDigit) && names.Any(n => !phonetics.ContainsKey(n));

    private static volatile Dictionary<string,(string Full,string Initials)> phonetics = new();
    // ICU on Windows runs locally. Build a bounded, immutable snapshot off the UI thread.
    internal static void Index(IEnumerable<string> names, CancellationToken token)
    {
        var prior = phonetics;
        var snapshot = prior.Count < 6000 ? new Dictionary<string,(string,string)>(prior) : new Dictionary<string,(string,string)>();
        IntPtr converter = IntPtr.Zero;
        try
        {
            int error = 0;
            converter = Open("Han-Latin; Latin-ASCII", -1, 0, IntPtr.Zero, 0, IntPtr.Zero, ref error);
            if (error > 0 || converter == IntPtr.Zero) return;
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(name) || name.Length > 128) continue;
                if (prior.TryGetValue(name, out var cached)) { snapshot[name] = cached; continue; }
                var text = new StringBuilder(name, name.Length * 12 + 16);
                int length = name.Length, limit = length;
                error = 0;
                Transform(converter, text, ref length, text.Capacity, 0, ref limit, ref error);
                if (error > 0) continue;
                var words = text.ToString().Split(' ',StringSplitOptions.RemoveEmptyEntries);
                snapshot[name] = (string.Concat(words),new string(words.Select(w => w[0]).ToArray()));
            }
            if (!token.IsCancellationRequested) phonetics = snapshot;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        { LogHelper.Log("系统不支持拼音转换，保留名称与别名检索", LogType.DEBUG, ex); }
        finally { if (converter != IntPtr.Zero) Close(converter); }
    }
    [DllImport("icu.dll", EntryPoint="utrans_openU", ExactSpelling=true, CharSet=CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr Open(string id,int size,int direction,IntPtr rules,int rulesLength,IntPtr parseError,ref int error);
    [DllImport("icu.dll", EntryPoint="utrans_transUChars", ExactSpelling=true, CharSet=CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern void Transform(IntPtr transform,[In,Out] StringBuilder buffer,ref int size,int capacity,int start,ref int limit,ref int error);
    [DllImport("icu.dll", EntryPoint="utrans_close", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern void Close(IntPtr transform);
}
