using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using YolanLive.Core.Models;
using YolanLive.WinUI.ViewModels;
using YolanLive.WinUI.Views;

namespace YolanLive.WinUI.Helper;

internal static class BrowseSearch
{
    private sealed record Suggestion(string Label, string Text, LiveGameCategory Game = null, LiveRoomItem Room = null)
    {
        public override string ToString() => Label;
    }
    private const string SearchHistory = "RecentTextSearch";
    private static List<string> Recent => SettingHelper.GetValue(SearchHistory, new List<string>());
    internal static void Remember(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 50 || query.Contains('/') || query.Contains('?') || query.Contains('=')) return;
        SettingHelper.SetValue(SearchHistory, Recent.Prepend(query.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList(), true);
    }
    internal static void Setup(AutoSuggestBox box)
    {
        box.UpdateTextOnSelect = false;
        box.TextChanged += Changed;
        box.GotFocus += Focused;
        box.QuerySubmitted += Submit;
    }
    internal static void Detach(AutoSuggestBox box)
    {
        box.TextChanged -= Changed;
        box.GotFocus -= Focused;
        box.QuerySubmitted -= Submit;
    }
    private static MainPage Shell(AutoSuggestBox box) => PageDesign.GetShell(box.Tag as FrameworkElement ?? box);
    private static void Focused(object sender, RoutedEventArgs args)
    {
        var box = (AutoSuggestBox)sender;
        if (string.IsNullOrWhiteSpace(box.Text) && Shell(box)?.ActivePage is RecomendPage)
        {
            var recent = Recent.Select(q => new Suggestion("最近搜过　" + q, q)).ToArray();
            box.ItemsSource = recent;
            box.IsSuggestionListOpen = recent.Length > 0;
        }
    }
    private static async void Changed(AutoSuggestBox box, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput || !args.CheckCurrent()) return;
        var shell = Shell(box);
        if (shell == null) return;
        var text = box.Text.Trim();
        var query = GameLookup.Key(text);
        if (query.Length == 0 || text.Contains('/') || shell.ActivePage is CategoryPage)
        { box.ItemsSource = null; return; }
        var options = new List<Suggestion>();
        bool local = shell.ActivePage is HistoryPage or FavoritePage;
        options.Add(new("搜索全部平台　" + text, text));
        if (!local)
        {
            try
            {
                await Task.Delay(110);
                if (!args.CheckCurrent() || !box.IsLoaded) return;
                var games = GameCatalog.Snapshot();
                var names = games.Select(g => g.Category.Name).Distinct().ToArray();
                if (GameLookup.NeedsIndex(query,names))
                {
                    await Task.Run(() => GameLookup.Index(names,default));
                    if (!args.CheckCurrent() || !box.IsLoaded || box.Text.Trim() != text) return;
                }
                var matches = games.GroupBy(g => GameLookup.Key(g.Category.Name),StringComparer.OrdinalIgnoreCase)
                    .Where(group => GameLookup.Match(group.First().Category.Name,query)).Take(3);
                foreach (var group in matches)
                {
                    var game = new LiveGameCategory { Name = group.First().Category.Name, Pic = group.FirstOrDefault(g => !string.IsNullOrWhiteSpace(g.Category.Pic))?.Category.Pic, Sources = group.ToList() };
                    options.Add(new("游戏　" + game.Name, game.Name, game));
                }
                var recent = await DatabaseHelper.GetHistory(30);
                var favorite = await DatabaseHelper.GetFavorites();
                var rooms = favorite.Select(r => (r.RoomID, r.SiteName, r.UserName)).Concat(recent.Select(r => (r.RoomID, r.SiteName, r.UserName)));
                foreach (var r in rooms.DistinctBy(r => (r.SiteName,r.RoomID))
                    .Where(r => ListProjection.Matches(text,r.UserName,r.RoomID)).Take(3))
                {
                    var site = MainVM.Sites.FirstOrDefault(s => s.Name == r.SiteName);
                    if (site == null) continue;
                    options.Add(new("主播　" + r.UserName + " · " + site.Label,r.UserName,null,
                        new() { Source = site.LiveSite, RoomID = r.RoomID, UserName = r.UserName }));
                }
            }
            catch (Exception ex) { LogHelper.Log("本地搜索提示不可用", LogType.DEBUG, ex); }
        }
        if (args.CheckCurrent() && box.IsLoaded && box.Text.Trim() == text)
        {
            box.ItemsSource = options;
            box.IsSuggestionListOpen = true;
        }
    }
    private static async void Submit(AutoSuggestBox box, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var shell = Shell(box);
        if (shell == null) return;
        if (box.Tag is Button button) button.Flyout?.Hide();
        if (args.ChosenSuggestion is Suggestion s)
        {
            if (s.Game != null) { MessageCenter.NavigatePage(typeof(CategoryDetailPage),s.Game); return; }
            if (s.Room != null) { MessageCenter.OpenLiveRoom(s.Room.Source,s.Room); return; }
            await shell.SubmitSearchAsync(s.Text);
            return;
        }
        await shell.SubmitSearchAsync(args.QueryText);
    }
}
