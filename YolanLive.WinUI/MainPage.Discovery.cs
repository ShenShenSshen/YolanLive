using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System;
using System.Linq;
using YolanLive.Core.Helper;
using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using YolanLive.WinUI.ViewModels;

namespace YolanLive.WinUI;

public sealed partial class MainPage
{
    private MenuFlyout CreateDiscoveryMenu()
    {
        var menu = new MenuFlyout();
        menu.Opening += (_,_) =>
        {
            menu.Items.Clear();
            MenuFlyoutItem Choice(string label, Action start)
            {
                var item = new MenuFlyoutItem { Text = label };
                item.Click += (_,_) => start();
                return item;
            }
            menu.Items.Add(Choice("完全随机", () => _ = BeginDiscoveryAsync()));
            menu.Items.Add(Choice("常看游戏", () => _ = BeginDiscoveryAsync(usePins: true)));
            menu.Items.Add(Choice("热门直播", () => _ = BeginDiscoveryAsync(new(DiscoveryOrder.Popular))));
            menu.Items.Add(Choice("探索小主播", () => _ = BeginDiscoveryAsync(new(DiscoveryOrder.Smaller))));
            menu.Items.Add(new MenuFlyoutSeparator());
            var platforms = new MenuFlyoutSubItem { Text = "指定平台" };
            foreach (var site in MainVM.Sites)
                platforms.Items.Add(Choice(site.Label, () => _ = BeginDiscoveryAsync(new(Platform: site.LiveSite))));
            menu.Items.Add(platforms);
            var games = new MenuFlyoutSubItem { Text = "指定游戏" };
            var recent = LocalGames.Recent();
            foreach (var group in GameCatalog.Snapshot().GroupBy(s => GameLookup.Key(s.Category.Name),StringComparer.OrdinalIgnoreCase)
                .Where(group => recent.Contains(group.Key)).OrderBy(group => recent.IndexOf(group.Key)).Take(6))
            {
                var game = new LiveGameCategory { Name = group.First().Category.Name, Sources = group.ToList() };
                games.Items.Add(Choice(game.Name, () => _ = BeginDiscoveryAsync(game: game)));
            }
            games.Items.Add(Choice("去分类选择游戏…", () => navigationView.SelectedItem = CategoryNav));
            menu.Items.Add(games);
        };
        return menu;
    }

    private void RefreshWatchCount() => WatchLaterItem.Content = WatchLater.Items.Count == 0 ? "待看" : $"待看  {WatchLater.Items.Count}";

    private void ShowWatchList()
    {
        var body = new StackPanel { Spacing = 8, Width = Math.Clamp(ActualWidth - 96,210,348) };
        var flyout = new Flyout { Content = body, Placement = FlyoutPlacementMode.Right };
        void Render()
        {
            body.Children.Clear();
            body.Children.Add(new TextBlock { Text = "待看", Style = (Style)App.Current.Resources["SectionTitleStyle"] });
            var items = new StackPanel { Spacing = 4 };
            foreach (var entry in WatchLater.Items)
            {
                var room = entry.Room;
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new());
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(new TextBlock { Text = room.Title ?? room.UserName ?? room.RoomID, TextTrimming = TextTrimming.CharacterEllipsis });
                content.Children.Add(new TextBlock { Text = $"{room.Source.Name}  ·  {room.UserName}", Style = (Style)App.Current.Resources["SecondaryTextStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
                var open = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(10) };
                open.Click += (_,_) => { flyout.Hide(); MessageCenter.OpenLiveRoom(room.Source, room, null, entry.Scope); };
                var remove = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Width = 32, Height = 32, Padding = new Thickness(0) };
                ToolTipService.SetToolTip(remove,"移出待看");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove,"移出待看 " + room.UserName);
                remove.Click += (_,_) => { WatchLater.Remove(room); Render(); };
                Grid.SetColumn(remove,1);
                row.Children.Add(open);
                row.Children.Add(remove);
                items.Children.Add(row);
            }
            body.Children.Add(new ScrollViewer { Content = items, MaxHeight = Math.Clamp(ActualHeight - 160,120,440) });
            body.Children.Add(new TextBlock {
                Text = WatchLater.Items.Count == 0 ? "悬停直播封面，点「＋」加入待看。退出游岚后自动清空。" : "仅本次使用，退出游岚后自动清空。",
                TextWrapping = TextWrapping.Wrap, Style = (Style)App.Current.Resources["SecondaryTextStyle"]
            });
        }
        Render();
        flyout.ShowAt(WatchLaterItem);
    }
}
