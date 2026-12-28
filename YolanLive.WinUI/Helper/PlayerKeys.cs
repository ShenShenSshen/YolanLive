using System;
using System.Linq;
using Windows.System;

namespace YolanLive.WinUI.Helper;

internal enum PlayerAction { Previous, Next, Mute, Fullscreen, Capture }
internal static class PlayerKeys
{
    internal const string Key = "PlayerKeys";
    internal static readonly string[] Defaults = ["PageUp", "PageDown", "M", "F", "F10"];
    internal static readonly string[] Labels = ["上一间", "下一间", "静音", "全屏", "截图"];
    internal static readonly string[] Choices = new[] { "PageUp", "PageDown" }
        .Concat("ABCDEFGHIJKLMNOPQRSUVXYZ".Select(c => c.ToString()))
        .Concat(Enumerable.Range(1,10).Where(i => i != 8).Select(i => "F" + i)).ToArray();

    internal static bool Valid(string[] keys) => keys?.Length == Defaults.Length &&
        keys.All(k => Choices.Contains(k)) && keys.Distinct().Count() == keys.Length;
    internal static string[] Read()
    {
        var keys = SettingHelper.GetValue(Key, Defaults);
        return Valid(keys) ? keys : Defaults;
    }
    private static string[] current;
    internal static void Save(string[] keys, bool defer = false)
    {
        if (!Valid(keys)) throw new ArgumentException("按键重复或不可用");
        SettingHelper.SetValue(Key, keys, defer);
        current = keys.ToArray();
    }

    internal static PlayerAction? Resolve(VirtualKey key)
    {
        current ??= Read();
        int index = Array.IndexOf(current,key.ToString());
        return index < 0 ? null : (PlayerAction)index;
    }
}
