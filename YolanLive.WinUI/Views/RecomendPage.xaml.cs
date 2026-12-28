using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using YolanLive.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation;
namespace YolanLive.WinUI.Views;
public sealed partial class RecomendPage : Page
{
    readonly RecomendVM recomendVM = new();
    private int shortcutGeneration;
    private CancellationTokenSource recentRequest;
    private CancellationTokenSource pinArtworkRequest;
    private sealed record ResumeItem(LiveRoomItem Room, string Title, string Cover, string Meta);
    private readonly System.Collections.Generic.List<ResumeItem> recents = new(3);
    private bool headerCompact;
    private int currentRecent;
    public RecomendPage()
    {
        InitializeComponent(); NavigationCacheMode = NavigationCacheMode.Enabled;
        RoomsGrid.CompactHeaderChanged += value => { headerCompact = value; UpdateQuickBrowse(); };
        PlatformPicker.ItemsSource = MainVM.Sites;
        PlatformPicker.SelectedItem = MainVM.BrowseSite;
        Loaded += async (_, _) =>
        {
            RefreshPinnedGames();
            _ = RefreshRecentAsync();
            if (recomendVM.Discover) { recomendVM.Reset(); await recomendVM.LoadAsync(); }
            else if (PlatformPicker.SelectedItem != MainVM.BrowseSite) PlatformPicker.SelectedItem = MainVM.BrowseSite;
            else if (!recomendVM.HasLoaded) await recomendVM.LoadAsync();
            else await recomendVM.HideStoppedAsync();

        };
        Unloaded += (_, _) => { shortcutGeneration++; recentRequest?.Cancel(); pinArtworkRequest?.Cancel(); recomendVM.CancelPending(); };
        _ = new PageStatusRefresh(this, () => recomendVM.HasLoaded ? recomendVM.HideStoppedAsync() : recomendVM.LoadAsync(), recomendVM.CancelPending);
    }
    private async void Discovery_Click(object sender, RoutedEventArgs e)
    {
        if (recomendVM.Discover) return;
        recomendVM.Discover = true;
        PlatformPicker.SelectedIndex = -1;
        Discovery.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AppSelectionBrush"];
        Discovery.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AppAccentBrush"];
        PinsTitle.Text = MainVM.BrowseSite.Label + "常看游戏";
        RoomsGrid.ResetScroll();
        recomendVM.Reset();
        await recomendVM.LoadAsync();
    }

    private async void PlatformPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        if (PlatformPicker.SelectedItem is not Site site) return;
        PlatformTabAnimation.Play(PlatformPicker, e);
        recomendVM.Discover = false;
        Discovery.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Discovery.ClearValue(Control.ForegroundProperty);
        PinsTitle.Text = "常看游戏";
        MainVM.BrowseSite = site;
        shortcutGeneration++;
        RefreshPinnedGames();
        RoomsGrid.ResetScroll();
        recomendVM.Reset();
        await recomendVM.LoadAsync();
    }

    private void QuickBrowse_SizeChanged(object sender, SizeChangedEventArgs args) => UpdateQuickBrowse();

    private void UpdateQuickBrowse()
    {
        var n = recents.Count;
        bool hasPins = PinnedGamesSection.Visibility == Visibility.Visible;
        QuickBrowse.Visibility = !headerCompact && (n > 0 || hasPins) ? Visibility.Visible : Visibility.Collapsed;
        ResumeButton.Visibility = ResumeStrip.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        int count = Math.Min(n, RoomsGrid.ActualWidth >= 890 ? 3 : RoomsGrid.ActualWidth >= 670 ? 2 : 1);
        NextColumn.Width = new GridLength(count > 1 ? 1 : 0, GridUnitType.Star);
        LastColumn.Width = new GridLength(count > 2 ? 1 : 0, GridUnitType.Star);
        CycleRecent.Visibility = count < n ? Visibility.Visible : Visibility.Collapsed;
        NextRecent.Visibility = count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        LastRecent.Visibility = count >= 3 ? Visibility.Visible : Visibility.Collapsed;
        NextRecent.Content = count >= 2 ? recents[(currentRecent + 1) % n] : null;
        LastRecent.Content = count >= 3 ? recents[(currentRecent + 2) % n] : null;
        if (n == 0) { ResumeButton.Tag = null; DecodedImage.SetUrl(RecentCover, null); return; }
        var first = recents[currentRecent];
        ResumeButton.Tag = first;
        RecentTitle.Text = first.Title;
        RecentMeta.Text = first.Meta;
        DecodedImage.SetUrl(RecentCover, first.Cover);
        AutomationProperties.SetName(ResumeButton, "接着看：" + first.Title);
    }

    private void CycleRecent_Click(object sender, RoutedEventArgs e)
    {
        if (recents.Count == 0) return;
        currentRecent = (currentRecent + 1) % recents.Count;
        UpdateQuickBrowse();
    }

    private async Task RefreshRecentAsync()
    {
        recentRequest?.Cancel();
        using var request = recentRequest = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        currentRecent = 0;
        recents.Clear();
        UpdateQuickBrowse();
        try
        {
            var items = await DatabaseHelper.GetHistory(8);
            foreach (var batch in items.DistinctBy(i => (i.SiteName, i.RoomID)).Chunk(2))
            {
                request.Token.ThrowIfCancellationRequested();
                var found = await Task.WhenAll(batch.Select(i => CheckRecentAsync(i, request.Token)));
                if (request.IsCancellationRequested || !IsLoaded || request != recentRequest) return;
                recents.AddRange(found.Where(r => r != null).Take(3 - recents.Count));
                UpdateQuickBrowse();
                if (recents.Count == 3) break;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { LogHelper.Log("接着看状态读取失败", LogType.DEBUG, error); }
        finally { if (recentRequest == request) recentRequest = null; }
    }

    private static async Task<ResumeItem> CheckRecentAsync(Models.HistoryItem item, CancellationToken token)
    {
        var site = MainVM.Sites.FirstOrDefault(candidate => candidate.Name == item.SiteName);
        if (site == null || string.IsNullOrWhiteSpace(item.RoomID)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var room = await site.LiveSite.GetRoomDetail(item.RoomID, timeout.Token).WaitAsync(timeout.Token);
            if (room?.Status != true || room.IsRecord) return null;
            var title = string.IsNullOrWhiteSpace(room.Title) ? item.UserName : room.Title;
            var cover = string.IsNullOrWhiteSpace(room.Cover) ? room.UserAvatar ?? item.Photo : room.Cover;
            var data = new LiveRoomItem { RoomID = item.RoomID, Source = site.LiveSite, Title = title, UserName = room.UserName ?? item.UserName, Cover = cover, IsLive = true };
            return new(data, title, cover, site.Label + " · " + data.UserName);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) { LogHelper.Log("跳过未确认开播的房间", LogType.DEBUG, error); return null; }
    }

    private async void ResumeRefresh_Click(object sender, RoutedEventArgs args) => await RefreshRecentAsync();
    private void ResumeButton_Click(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        if ((button.Tag ?? button.Content) is ResumeItem item) MessageCenter.OpenLiveRoom(item.Room.Source, item.Room);
    }

    private async Task LoadPinnedArtworkAsync(Site site, System.Collections.Generic.List<PinnedGame> pins)
    {
        pinArtworkRequest?.Cancel();
        if (pins.Count == 0) return;
        using var request = pinArtworkRequest = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var catalog = await GameCatalog.LoadAsync(site.LiveSite, request.Token);
            if (request.IsCancellationRequested || !IsLoaded || site != MainVM.BrowseSite || PinnedGamesList.ItemsSource != pins) return;
            foreach (var pin in pins)
            {
                var picture = BrowsePreferences.ResolvePin(site, pin, catalog)?.Pic;
                pin.Picture = picture?.StartsWith("//", StringComparison.Ordinal) == true ? "https:" + picture : picture;
            }
            PinnedGamesList.ItemsSource = pins.ToArray();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) { LogHelper.Log("常看游戏图片读取失败", LogType.DEBUG, error); }
        finally { if (pinArtworkRequest == request) pinArtworkRequest = null; }
    }

    internal void RefreshPinnedGames()
    {
        var site = MainVM.BrowseSite;
        var pins = BrowsePreferences.ReadPins(site);
        PinnedGamesList.ItemsSource = pins;
        PinnedGamesSection.Visibility = pins.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateQuickBrowse();
        if (IsLoaded) _ = LoadPinnedArtworkAsync(site, pins);
    }
    private void PinnedGamesList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.ItemContainer.ContextFlyout = null;
        if (args.InRecycleQueue || args.Item is not PinnedGame pin) return;
        var site = MainVM.BrowseSite;
        var menu = new MenuFlyout();
        var remove = new MenuFlyoutItem { Text = "取消固定" };
        remove.Click += (_, _) => { BrowsePreferences.RemovePin(site, pin); RefreshPinnedGames(); };
        menu.Items.Add(remove);
        args.ItemContainer.ContextFlyout = menu;
    }
    private async void PinnedGamesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not PinnedGame pin) return;
        var current = ++shortcutGeneration;
        var site = MainVM.BrowseSite;
        try
        {
            var catalog = await GameCatalog.LoadAsync(site.LiveSite);
            if (!IsLoaded || current != shortcutGeneration || MainVM.BrowseSite != site) return;
            var game = BrowsePreferences.ResolvePin(site, pin, catalog);
            if (game == null) Utils.ShowMessageToast("这个游戏分类已不可用，请在游戏分类中重新选择并固定");
            else MessageCenter.NavigatePage(typeof(CategoryDetailPage), game);
        }
        catch (Exception ex)
        {
            if (IsLoaded && current == shortcutGeneration) Utils.ShowMessageToast(RequestErrorMessage.Report(ex, site.Name));
        }
    }
    private void MyAdaptiveGridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LiveRoomItem room) MessageCenter.OpenLiveRoom(room.Source, room);
    }
}
