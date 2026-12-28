using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using YolanLive.Core.Models;
using YolanLive.WinUI.ViewModels;

namespace YolanLive.WinUI.Helper;

// The transfer format deliberately has no account, arbitrary settings, URL or history fields.
internal static class LocalBackup
{
    internal sealed record Follow(string Platform, string Room, string Name);
    internal sealed record Partition(string Parent, string Id);
    internal sealed record Pin(string Name, Partition[] Parts);
    internal sealed record PlatformOptions(string Platform, string Group, string Quality, Pin[] Games);
    internal sealed record Data(string Format, int Theme, int Navigation, string Size, bool NewWindow,
        bool MouseBack, int Decoder, double Volume, double Dimming, string[] Keys, string LastPlatform,
        PlatformOptions[] Platforms, Follow[] Favorites);

    internal const int MaxBytes = 4 * 1024 * 1024;
    private const string Format = "YolanLive.preferences.1";
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, MaxDepth = 12, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false
    };

    internal static async System.Threading.Tasks.Task<byte[]> ExportAsync()
    {
        var follows = await DatabaseHelper.GetFavorites();
        var platforms = MainVM.Sites.Select(site => new PlatformOptions(site.SiteType.ToString(),
            SettingHelper.GetValue(BrowsePreferences.GroupKey(site),""),
            SettingHelper.GetValue(SettingHelper.PREFERRED_QUALITY + site.Name,""),
            BrowsePreferences.ReadPins(site).Select(pin => new Pin(pin.Name, pin.Sources
                .Select(p => new Partition(p.ParentID,p.ID)).ToArray())).ToArray())).ToArray();
        var data = new Data(Format, SettingHelper.GetValue(SettingHelper.THEME,0),
            SettingHelper.GetValue(SettingHelper.PANE_DISPLAY_MODE,0), MainWindow.GetSavedWindowSize(),
            SettingHelper.GetValue(SettingHelper.NEW_WINDOW_LIVEROOM,false),
            SettingHelper.GetValue(SettingHelper.MOUSE_BACK,true), SettingHelper.GetValue(SettingHelper.VIDEO_DECODER,0),
            SettingHelper.GetValue(SettingHelper.PLAYER_VOLUME,1d), SettingHelper.GetValue(SettingHelper.PLAYER_BRIGHTNESS,0d),
            PlayerKeys.Read(), BrowsePreferences.ReadPlatform().SiteType.ToString(), platforms,
            follows.Select(f => new Follow(f.SiteName,f.RoomID,string.IsNullOrWhiteSpace(f.UserName) ? f.RoomID : f.UserName)).ToArray());
        Validate(data);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException();
        return bytes;
    }

    internal static Data Parse(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) throw new InvalidDataException();
        var data = JsonSerializer.Deserialize<Data>(bytes,Options);
        Validate(data);
        return data;
    }

    private static void Validate(Data data)
    {
        static bool Text(string s) => !string.IsNullOrWhiteSpace(s) && s.Length <= 256 && !s.Any(char.IsControl);
        static bool Id(string s) => Text(s) && s.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.');
        static bool Unit(double n) => double.IsFinite(n) && n is >= 0 and <= 1;
        var allowed = MainVM.Sites.Select(s => s.SiteType.ToString()).ToHashSet();
        if (data == null || data.Format != Format || data.Theme is < 0 or > 2 ||
            data.Navigation is < 0 or > 1 || data.Decoder is < 0 or > 2 || !MainWindow.WindowSizeOptions.Contains(data.Size) ||
            !Unit(data.Volume) || !Unit(data.Dimming) || !PlayerKeys.Valid(data.Keys) || !allowed.Contains(data.LastPlatform) ||
            data.Platforms == null || data.Platforms.Length != allowed.Count || data.Favorites == null || data.Favorites.Length > 10000 ||
            data.Favorites.Any(f => f == null || !Id(f.Room) || !Text(f.Name) || !MainVM.Sites.Any(s => s.Name == f.Platform)))
            throw new InvalidDataException();
        foreach (var p in data.Platforms)
        {
            if (p == null || !allowed.Remove(p.Platform) || (p.Group != "" && !Text(p.Group)) ||
                (p.Quality != "" && !Text(p.Quality)) || p.Games == null || p.Games.Length > 6 ||
                p.Games.Any(g => g == null || !Text(g.Name) || g.Parts == null || g.Parts.Length is 0 or > 128 ||
                    g.Parts.Any(part => part == null || !Id(part.Parent) || !Id(part.Id)))) throw new InvalidDataException();
        }
    }

    internal static (int Follows, int Games, int Skipped) Apply(Data data)
    {
        Validate(data);
        int added = 0, skipped = 0;
        var follows = DatabaseHelper.MergeFavorites(data.Favorites, () =>
        {
            SettingHelper.SetValue(SettingHelper.THEME,data.Theme,true);
            SettingHelper.SetValue(SettingHelper.PANE_DISPLAY_MODE,data.Navigation,true);
            SettingHelper.SetValue(SettingHelper.WINDOW_SIZE,data.Size,true);
            SettingHelper.SetValue(SettingHelper.NEW_WINDOW_LIVEROOM,data.NewWindow,true);
            SettingHelper.SetValue(SettingHelper.MOUSE_BACK,data.MouseBack,true);
            SettingHelper.SetValue(SettingHelper.VIDEO_DECODER,data.Decoder,true);
            SettingHelper.SetValue(SettingHelper.PLAYER_VOLUME,data.Volume,true);
            SettingHelper.SetValue(SettingHelper.PLAYER_BRIGHTNESS,data.Dimming,true);
            SettingHelper.SetValue(PlayerKeys.Key,data.Keys,true);
            SettingHelper.SetValue(BrowsePreferences.PlatformKey,data.LastPlatform,true);
            foreach (var p in data.Platforms)
            {
                var site = MainVM.Sites.Single(s => s.SiteType.ToString() == p.Platform);
                SettingHelper.SetValue(BrowsePreferences.GroupKey(site),p.Group,true);
                SettingHelper.SetValue(SettingHelper.PREFERRED_QUALITY+site.Name,p.Quality,true);
                var pins = BrowsePreferences.ReadPins(site);
                foreach (var game in p.Games)
                {
                    var sources = game.Parts.Select(part => new LiveSubCategory { ParentID = part.Parent, ID = part.Id }).ToList();
                    var key = BrowsePreferences.GameKey(sources);
                    if (pins.Any(pin => BrowsePreferences.GameKey(pin.Sources) == key)) continue;
                    if (pins.Count >= 6) { skipped++; continue; }
                    pins.Add(new PinnedGame { Name = game.Name, Sources = sources });
                    added++;
                }
                SettingHelper.SetValue(BrowsePreferences.PinsKey(site),pins,true);
            }
        });
        PlayerKeys.Save(data.Keys);
        return (follows,added,skipped);
    }
}

public static partial class DatabaseHelper
{
    internal static int MergeFavorites(LocalBackup.Follow[] favorites, Action preferences)
    {
        using var transaction = db.BeginTransaction();
        using var command = new SqliteCommand(@"INSERT INTO Favorite (user_name,site_name,photo,room_id)
            SELECT @name,@site,'',@room WHERE NOT EXISTS
            (SELECT 1 FROM Favorite WHERE site_name=@site AND room_id=@room)", db, transaction);
        var name = command.Parameters.Add("@name",SqliteType.Text);
        var site = command.Parameters.Add("@site",SqliteType.Text);
        var room = command.Parameters.Add("@room",SqliteType.Text);
        int added = 0;
        foreach (var item in favorites)
        {
            name.Value = item.Name;
            site.Value = item.Platform;
            room.Value = item.Room;
            added += command.ExecuteNonQuery();
        }
        SettingHelper.ImportPreferences(preferences,transaction.Commit);
        return added;
    }
}
