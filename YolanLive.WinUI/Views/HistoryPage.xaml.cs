using YolanLive.WinUI.Helper;
using YolanLive.WinUI.Models;
using YolanLive.WinUI.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace YolanLive.WinUI.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class HistoryPage : Page
    {
        readonly HistoryVM historyVM;
        public HistoryPage()
        {
            historyVM = new HistoryVM();
            this.InitializeComponent();
            var anchor = new ListViewportAnchor(HistoryList);
            Loaded += (_, _) => { historyVM.ProjectionChanging += anchor.Capture; historyVM.ProjectionChanged += anchor.Restore; };
            Unloaded += (_, _) => { historyVM.ProjectionChanging -= anchor.Capture; historyVM.ProjectionChanged -= anchor.Restore; };
        }
        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            historyVM.LoadData();
        }

        private async void ViewingReport_Click(object sender, RoutedEventArgs args)
        {
            var rows = ViewingClock.Report();
            var panel = new StackPanel { Spacing = 8, MinWidth = 230 };
            void Line(string label, string style) => panel.Children.Add(new TextBlock
            {
                Style = (Style)App.Current.Resources[style], Text = label, TextWrapping = TextWrapping.Wrap
            });
            void Group(string title, IEnumerable<IGrouping<string, ViewingTotal>> groups)
            {
                var sorted = groups.Select(g => (g.Key, Total: g.Sum(v => v.Milliseconds)))
                    .OrderByDescending(v => v.Total).Take(5).ToList();
                if (sorted.Count == 0) return;
                Line(title, "SectionTitleStyle");
                foreach (var entry in sorted) Line($"{entry.Key}    {ViewingClock.Format(entry.Total)}", "BodyTextStyle");
            }
            Line("累计观看   " + ViewingClock.Format(rows.Sum(v => v.Milliseconds)), "SectionTitleStyle");
            Group("直播平台", rows.GroupBy(v => v.Site));
            Group("常看游戏", rows.Where(v => v.Game.Length > 0).GroupBy(v => v.Game));
            Line("仅统计本版实际播放的时间。能识别游戏时才计入常看游戏，删除历史会移除对应统计。", "SecondaryTextStyle");
            await new ContentDialog { XamlRoot = XamlRoot, Title = "观看统计", CloseButtonText = "关闭",
                Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, XamlRoot.Size.Height - 220) } }.ShowAsync();
        }

        private void ls_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is not HistoryItem item) return;
            var site = MainVM.Sites.FirstOrDefault(x => x.Name == item.SiteName);
            if (site?.LiveSite == null) { Utils.ShowMessageToast("该记录的平台不可用"); return; }
            MessageCenter.OpenLiveRoom(site.LiveSite, new Core.Models.LiveRoomItem()
            {
                RoomID = item.RoomID
            });
        }

        private void MenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as MenuFlyoutItem).DataContext as HistoryItem;
            historyVM.RemoveItem(item);
        }
    }
}
