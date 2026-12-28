using FFmpegInteropX;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Playback;
using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using YolanLive.WinUI.Models;
using YolanLive.WinUI.ViewModels;

namespace YolanLive.WinUI.Views;

public sealed partial class LiveRoomPage
{
    private LiveRoomItem[] sameGameCandidates;
    private CategoryDetailVM sameGameRefresh;
    private CancellationTokenSource sameGameSwitch;
    private bool sameGameOpen;
    private string sameGameNotice;
    private LiveRoomItem previousRoom;
    private CancellationTokenSource undoDelay;

    private void DismissUndo()
    {
        undoDelay?.Cancel();
        undoDelay = null;
        previousRoom = null;
        previousScope = null;
        previousCandidates = null;
        UndoSwitch.Visibility = Visibility.Collapsed;
        DecodedImage.SetUrl(PreviousCover, null);
        if (!closingWindow) playbackWindow?.SetVideoDragExclusion(sameGameOpen ? RoomDrawer : PlaybackFailure);
    }

    private async void OfferUndo(LiveRoomItem previous, GamePlaybackScope scope, LiveRoomItem[] candidates)
    {
        DismissUndo();
        if (previous == null || closingWindow || !IsLoaded) return;
        previousRoom = previous;
        previousScope = scope;
        previousCandidates = candidates;
        PreviousName.Text = string.IsNullOrWhiteSpace(previous.UserName) ? previous.Title ?? previous.RoomID : previous.UserName;
        PreviousName.MaxWidth = Math.Clamp(VideoSurface.ActualWidth - 255, 0, 128);
        DecodedImage.SetUrl(PreviousCover, previous.Cover);
        UndoSwitch.Visibility = Visibility.Visible;
        playbackWindow?.SetVideoDragExclusion(UndoSwitch);
        using var delay = undoDelay = new CancellationTokenSource();
        try { await Task.Delay(5500, delay.Token); }
        catch (OperationCanceledException) { return; }
        if (undoDelay == delay) DismissUndo();
    }

    private async void UndoSwitch_Click(object sender, RoutedEventArgs args)
    {
        if (previousRoom == null || sameGameSwitch != null || randomSwitchOperation != null) return;
        var room = previousRoom;
        var scope = previousScope;
        var candidates = previousCandidates;
        DismissUndo();
        await SelectSameGameRoomAsync(room, returning: true, scope, candidates);
        if (IsLoaded && !closingWindow && !SameRoom(pageArgs.Data as LiveRoomItem, room))
            Utils.ShowMessageToast(sameGameNotice ?? "上一间暂时不可用，保留当前播放");
    }

    private sealed class SameGameEntry
    {
        internal SameGameEntry(LiveRoomItem room)
        {
            Room = room;
            Title = string.IsNullOrWhiteSpace(room.Title) ? room.UserName ?? room.RoomID : room.Title;
            var platform = MainVM.Sites.FirstOrDefault(site => site.LiveSite == room.Source)?.Label ?? room.Source.Name;
            Subtitle = string.IsNullOrWhiteSpace(room.UserName) ? platform : room.UserName + " · " + platform;
        }

        internal LiveRoomItem Room { get; }
        public string ActionGlyph => WatchLater.Find(Room) == null ? "\uE710" : "\uE73E";
        public string ActionLabel => WatchLater.Find(Room) == null ? "加入待看" : "移出待看";
        public string Picture => Room.Cover;
        public int Popularity => Room.Online;
        public string Title { get; }
        public string Subtitle { get; }
    }

    private bool showLater;
    private bool Docked => PinDrawer.IsChecked == true && PinDrawer.Visibility == Visibility.Visible;
    private GamePlaybackScope previousScope;
    private LiveRoomItem[] previousCandidates;

    private void ToggleQueuedRoom(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SameGameEntry entry } || sameGameSwitch != null) return;
        if (WatchLater.Find(entry.Room) == null) WatchLater.Add(entry.Room,pageArgs.GameScope);
        else WatchLater.Remove(entry.Room);
    }

    private void WatchListChanged()
    {
        if (!IsLoaded || closingWindow) return;
        UpdateToolbarDensity();
        if (!sameGameOpen) return;
        PopulateSameGameRooms();
        UpdateSameGamePanel();
    }

    private void ShowRooms_Click(object sender, RoutedEventArgs e)
    {
        if (sameGameOpen) CloseRoomDrawer();
        else OpenRoomDrawer(pageArgs?.GameScope == null);
    }

    private void SameGameOverflow_Click(object sender, RoutedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() => OpenRoomDrawer(false));
    private void ShowLater_Click(object sender, RoutedEventArgs e) =>
        DispatcherQueue.TryEnqueue(() => OpenRoomDrawer(true));
    private void PinDrawer_Click(object sender, RoutedEventArgs e) { if (sameGameOpen) ArrangeRoomDrawer(); }
    private void CloseDrawer_Click(object sender, RoutedEventArgs e) => CloseRoomDrawer();
    private void DrawerTab_Click(object sender, RoutedEventArgs e) => OpenRoomDrawer(ReferenceEquals(sender, LaterTab));

    private void OpenRoomDrawer(bool later)
    {
        if (!IsLoaded || closingWindow || sameGameSwitch != null) return;
        DismissUndo();
        var opening = !sameGameOpen;
        if (sameGameOpen) CancelRoomRefresh();
        sameGameOpen = true;
        showLater = later || pageArgs.GameScope == null;
        sameGameNotice = null;
        RoomDrawer.Visibility = Visibility.Visible;
        ArrangeRoomDrawer();
        PopulateSameGameRooms();
        UpdateSameGamePanel();
        ToolbarPopupOpened();
        if (opening)
        {
            InteractionMotion.Slide(RoomDrawer, 40, 180);
            InteractionMotion.Reveal(RoomDrawer, 180);
        }
        if (!showLater && SameGameRooms.Items.Count == 0) SameGameRefresh_Click(null,null);
    }

    private void ArrangeRoomDrawer()
    {
        var full = screenFullscreen;
        var width = VideoSurface.ActualWidth;
        PinDrawer.Visibility = !full && !isMini && !isFullWindow && width >= 1060 ? Visibility.Visible : Visibility.Collapsed;
        var inset = isMini ? 6 : 12;
        RoomDrawer.Width = Math.Clamp(width - 2 * inset, 200, isMini ? 307 : width < 1060 ? 328 : 364);
        RoomDrawer.Padding = new Thickness(isMini ? 8 : 14);
        RoomDrawer.Margin = new Thickness(inset,inset,inset,full ? 84 : inset);
        RoomDrawer.RequestedTheme = full ? ElementTheme.Dark : ElementTheme.Default;
        if (full) RoomDrawer.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(234,23,30,44));
        else RoomDrawer.Background = (Microsoft.UI.Xaml.Media.Brush)App.Current.Resources["PlayerToolbarSurfaceBrush"];
        player.Margin = Docked ? new Thickness(0,0,RoomDrawer.Width + 12,0) : new Thickness(0);
        playbackWindow?.SetVideoDragExclusion(RoomDrawer);
    }

    private void CancelRoomRefresh()
    {
        var refresh = sameGameRefresh;
        sameGameRefresh = null;
        refresh?.CancelPending();
    }

    private void CloseRoomDrawer(bool cancel = true)
    {
        if (!sameGameOpen) return;
        sameGameOpen = false;
        if (cancel) sameGameSwitch?.Cancel();
        CancelRoomRefresh();
        sameGameNotice = null;
        RoomDrawer.Visibility = Visibility.Collapsed;
        PinDrawer.IsChecked = false;
        player.Margin = new Thickness(0);
        if (!closingWindow) playbackWindow?.SetVideoDragExclusion(PlaybackFailure);
        ToolbarPopupClosed();
    }

    private void EndSameGameBrowse()
    {
        DismissUndo();
        sameGameSwitch?.Cancel();
        CloseRoomDrawer();
    }

    private static bool SameRoom(LiveRoomItem first, LiveRoomItem second) =>
        first?.Source == second?.Source && first?.RoomID == second?.RoomID;

    private void PopulateSameGameRooms()
    {
        var scope = pageArgs.GameScope;
        if (scope == null) showLater = true;
        GameTab.Visibility = scope == null ? Visibility.Collapsed : Visibility.Visible;
        LaterTab.Content = WatchLater.Items.Count == 0 ? "待看" : $"待看 {WatchLater.Items.Count}";
        GameTab.Style = (Style)App.Current.Resources[showLater ? "PageActionButtonStyle" : "AccentButtonStyle"];
        LaterTab.Style = (Style)App.Current.Resources[showLater ? "AccentButtonStyle" : "PageActionButtonStyle"];
        SameGameHeading.Text = showLater ? "临时待看 · 退出后清空" : scope.GameName + " · " + scope.PlatformLabel;
        SameGameRefreshButton.Visibility = showLater ? Visibility.Collapsed : Visibility.Visible;
        if (showLater && sameGameSwitch == null) sameGameNotice = null;
        var available = showLater ? WatchLater.Items.Select(e => e.Room) : sameGameCandidates ?? Array.Empty<LiveRoomItem>();
        SameGameRooms.ItemsSource = available.Where(room => !SameRoom(room, pageArgs.Data as LiveRoomItem))
            .Select(room => new SameGameEntry(room)).ToArray();
    }

    private void UpdateSameGamePanel()
    {
        SameGameRooms.IsEnabled = GameTab.IsEnabled = LaterTab.IsEnabled = sameGameSwitch == null && randomSwitchOperation == null;
        SameGameRefreshButton.IsEnabled = sameGameSwitch == null && sameGameRefresh == null;
        var empty = showLater ? "没有其他待看的直播，悬停直播封面点「＋」即可加入。" : "暂无其他直播间，可以刷新列表。";
        var message = sameGameNotice ?? (SameGameRooms.Items.Count == 0 ? empty : "");
        SameGameStatus.Text = message;
        SameGameStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void SameGameRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (!sameGameOpen || showLater || sameGameRefresh != null || sameGameSwitch != null) return;
        var scope = pageArgs.GameScope;
        var refresh = sameGameRefresh = new CategoryDetailVM();
        sameGameNotice = "正在刷新直播间…";
        UpdateSameGamePanel();
        try
        {
            await refresh.LoadCategoryAsync(new LiveGameCategory { Name = scope.GameName, Sources = scope.Sources.ToList() });
            if (!sameGameOpen || sameGameRefresh != refresh) return;
            // Preserve the last visible choices if every request failed.
            if (!refresh.CanRetry || refresh.Items.Count > 0)
            {
                sameGameCandidates = scope.Filter(refresh.Items);
                PopulateSameGameRooms();
            }
            sameGameNotice = refresh.CanRetry ? "部分平台暂未加载，稍后可刷新重试。" : null;
        }
        finally
        {
            if (sameGameRefresh == refresh)
            {
                sameGameRefresh = null;
                UpdateSameGamePanel();
            }
        }
    }

    private async void SameGameRoom_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SameGameEntry entry) return;
        if (showLater) await SelectLaterRoomAsync(entry.Room);
        else await SelectSameGameRoomAsync(entry.Room);
    }

    internal Task SelectSameGameRoomAsync(LiveRoomItem room) => SelectSameGameRoomAsync(room, false);

    internal Task SelectLaterRoomAsync(LiveRoomItem room)
    {
        var entry = WatchLater.Find(room);
        return entry == null ? Task.CompletedTask : SelectSameGameRoomAsync(entry.Room,false,entry.Scope,entry.Scope?.Rooms,true);
    }

    private async Task SelectSameGameRoomAsync(LiveRoomItem room, bool returning, GamePlaybackScope targetScope = null,
        LiveRoomItem[] targetCandidates = null, bool queued = false)
    {
        if (!IsLoaded || closingWindow || mediaPlayer == null || sameGameSwitch != null || randomSwitchOperation != null ||
            room?.Source == null || pageArgs == null ||
            (!returning && !queued && (pageArgs.GameScope?.Sources.Any(s => s.Site == room.Source) != true ||
                sameGameCandidates?.Any(candidate => SameRoom(candidate,room)) != true)) ||
            SameRoom(room, pageArgs.Data as LiveRoomItem)) return;

        if (liveRoomVM.Loading)
        {
            sameGameNotice = "当前房间正在加载，请稍后切换。";
            UpdateSameGamePanel();
            return;
        }

        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        CancelRoomRefresh();
        sameGameSwitch = operation;
        sameGameNotice = "正在连接所选直播间…";
        UpdateSameGamePanel();
        UpdateRandomBrowseControls();
        FFmpegMediaSource nextSource = null;
        try
        {
            var prepared = await LiveRoomVM.PreparePlaybackAsync(room, operation.Token);
            if (prepared == null)
            {
                sameGameCandidates = sameGameCandidates?.Where(candidate => !SameRoom(candidate, room)).ToArray();
                if (queued) WatchLater.Remove(room);
                PopulateSameGameRooms();
                sameGameNotice = "该直播间已结束，请选择其他房间。";
                return;
            }

            // Open the selected source while the current media player keeps its original source.
            MediaPlaybackItem nextItem = null;
            var site = MainVM.Sites.First(site => site.LiveSite == room.Source);
            var selectedLine = prepared.Lines.FirstOrDefault();
            foreach (var line in prepared.Lines.Take(2))
            {
                operation.Token.ThrowIfCancellationRequested();
                try
                {
                    nextSource = await OpenMediaSourceAsync(line.Url, site.Name);
                    nextItem = nextSource.CreateMediaPlaybackItem();
                    selectedLine = line;
                    break;
                }
                catch (Exception ex)
                {
                    nextSource?.Dispose();
                    nextSource = null;
                    LogHelper.Log("同游戏直播候选线路打开失败", LogType.DEBUG, ex);
                }
            }

            operation.Token.ThrowIfCancellationRequested();
            if (!IsLoaded || closingWindow || mediaPlayer == null) return;
            if (nextItem == null)
            {
                sameGameNotice = "暂时无法播放该房间，当前直播继续播放。";
                return;
            }

            sleepExpired = false;
            recovery.Reset();
            playGeneration++;
            healthySince = default;
            var previousSource = interopMSS;
            mediaPlayer.AutoPlay = true;
            mediaPlayer.Source = nextItem;
            viewing.End();
            interopMSS = nextSource;
            nextSource = null;
            previousSource?.Dispose();
            player.SetMediaPlayer(mediaPlayer);
            var previous = pageArgs.Data as LiveRoomItem;
            var oldScope = pageArgs.GameScope;
            var oldCandidates = sameGameCandidates;
            if (queued || returning)
            {
                if (queued) EndRandomBrowse();
                pageArgs.GameScope = targetScope;
                sameGameCandidates = targetCandidates;
            }
            pageArgs.Site = room.Source;
            pageArgs.Data = room;
            liveRoomVM.SiteLogo = site.Logo;
            liveRoomVM.SiteName = site.Name;
            liveRoomVM.CommitPreparedPlayback(room, prepared, selectedLine);
            if (randomSession is { Ended: false }) randomSession.CommitManual(room);
            PlaybackFailure.Visibility = Visibility.Collapsed;
            sameGameNotice = null;
            if (sameGameOpen && !Docked) CloseRoomDrawer(false);
            if (sameGameOpen) PopulateSameGameRooms();
            OfferUndo(previous,oldScope,oldCandidates);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (sameGameOpen) sameGameNotice = "未完成切换，可重新选择直播间。";
        }
        catch (Exception ex)
        {
            LogHelper.Log("同游戏直播切换失败", LogType.DEBUG, ex);
            sameGameNotice = RequestErrorMessage.Describe(ex, room.Source.Name);
        }
        finally
        {
            nextSource?.Dispose();
            sameGameSwitch = null;
            UpdateSameGamePanel();
            if (!closingWindow) UpdateRandomBrowseControls();
        }
    }
}
