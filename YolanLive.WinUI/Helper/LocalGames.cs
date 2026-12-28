using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YolanLive.Core.Helper;
using YolanLive.Core.Models;
using YolanLive.WinUI.Models;
using YolanLive.WinUI.ViewModels;

namespace YolanLive.WinUI.Helper;

// Only retain names, IDs and partitions. Never persist playback URLs or login data here.
internal static class LocalGames
{
    private const string RecentKey = "RecentGameNames", WatchedKey = "WatchedGames";
    private sealed record Watch(string SiteName, string RoomId, string Game, string Parent, string Category);
    private static List<Watch> Watched() => SettingHelper.GetValue(WatchedKey, new List<Watch>());
    internal static List<string> Recent() => SettingHelper.GetValue(RecentKey, new List<string>());
    internal static void Visit(string game)
    {
        if (string.IsNullOrWhiteSpace(game)) return;
        SettingHelper.SetValue(RecentKey, Recent().Prepend(GameLookup.Key(game)).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList(), true);
    }
    internal static void Played(LiveRoomItem room, GamePlaybackScope scope)
    {
        var source = scope?.Sources.FirstOrDefault(s => s.Site == room?.Source);
        if (source == null || string.IsNullOrWhiteSpace(room.RoomID)) return;
        var saved = Watched();
        saved.RemoveAll(s => s.RoomId == room.RoomID && s.SiteName == room.Source.Name);
        saved.Insert(0, new(room.Source.Name,room.RoomID,scope.GameName,source.Category.ParentID,source.Category.ID));
        SettingHelper.SetValue(WatchedKey, saved.Take(24).ToList(),true);
    }
    internal static void Forget(HistoryItem item)
    {
        if (item == null)
        {
            SettingHelper.SetValue(RecentKey,new List<string>(),true);
            SettingHelper.SetValue(WatchedKey,new List<Watch>(),true);
        }
        else SettingHelper.SetValue(WatchedKey,Watched().Where(s => s.RoomId != item.RoomID || s.SiteName != item.SiteName).ToList(),true);
    }
    internal static async Task<LiveGameSource[]> PinnedAsync(CancellationToken token)
    {
        var requests = MainVM.Sites.Select(async site =>
        {
            var pins = BrowsePreferences.ReadPins(site);
            if (pins.Count == 0) return Array.Empty<LiveGameSource>();
            try
            {
                var catalog = await GameCatalog.LoadAsync(site.LiveSite,token);
                return pins.Select(p => BrowsePreferences.ResolvePin(site,p,catalog)).Where(g => g != null)
                    .SelectMany(g => g.Sources).ToArray();
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                LogHelper.Log("常看游戏目录加载失败",LogType.DEBUG,ex);
                return Array.Empty<LiveGameSource>();
            }
        });
        return (await Task.WhenAll(requests)).SelectMany(x => x).ToArray();
    }
    internal static async Task<List<LiveGameSource>> DiscoverAsync(CancellationToken token)
    {
        var sites = MainVM.Sites.ToArray();
        var choices = Watched().GroupBy(x => (x.SiteName,x.Parent,x.Category))
            .OrderByDescending(g => g.Count()).Select(g => g.First())
            .Concat(sites.SelectMany(s => BrowsePreferences.ReadPins(s).SelectMany(p => p.Sources.Select(c =>
                new Watch(s.Name, "", p.Name, c.ParentID, c.ID)))))
            .DistinctBy(w => (w.SiteName,w.Parent,w.Category)).Take(4).ToArray();
        var requests = sites.Where(s => choices.Any(c => c.SiteName == s.Name)).Select(async site =>
        {
            try
            {
                var catalog = await GameCatalog.LoadAsync(site.LiveSite,token);
                return catalog.Where(s => choices.Any(c => c.SiteName == site.Name && s.Category.ID == c.Category &&
                    s.Category.ParentID == c.Parent && string.Equals(GameLookup.Key(s.Category.Name),GameLookup.Key(c.Game),StringComparison.OrdinalIgnoreCase))).ToList();
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            { LogHelper.Log(site.Label + "推荐游戏目录加载失败",LogType.DEBUG,ex); return new List<LiveGameSource>(); }
        });
        var selected = (await Task.WhenAll(requests)).SelectMany(x => x).ToList();
        token.ThrowIfCancellationRequested();
        if (selected.Count > 0) return selected;
        return GameBrowse.OverviewSources(await GameCatalog.LoadAsync(MainVM.BrowseSite.LiveSite,token));
    }
}
