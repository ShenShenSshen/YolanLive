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
using YolanLive.WinUI.ViewModels;

namespace YolanLive.WinUI.Views;

public sealed partial class LiveRoomPage
{
    private LiveRoomItem[] sameGameCandidates;
    private CategoryDetailVM sameGameRefresh;
    private CancellationTokenSource sameGameSwitch;
    private bool sameGameOpen;
    private string sameGameNotice;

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
        public string Title { get; }
        public string Subtitle { get; }
    }

    private void SameGameOverflow_Click(object sender, RoutedEventArgs e)
    {
        var anchor = ReferenceEquals(sender, MiniSameGame) ? MiniMoreButton : PlayerMoreButton;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && !closingWindow && pageArgs?.GameScope != null) SameGameFlyout.ShowAt(anchor);
        });
    }

    private void SameGameFlyout_Opening(object sender, object e)
    {
        var scope = pageArgs.GameScope;
        sameGameOpen = true;
        SameGamePanel.Width = Math.Clamp(VideoSurface.ActualWidth - 52, 172, 330);
        SameGameRooms.MaxHeight = Math.Clamp(VideoSurface.ActualHeight - 116, 76, 264);
        SameGameHeading.Text = scope.GameName + " · " + scope.PlatformLabel;
        SameGamePanel.RequestedTheme = control.RequestedTheme;
        PopulateSameGameRooms();
        UpdateSameGamePanel();
        ToolbarPopupOpened();
    }

    private void SameGameFlyout_Closed(object sender, object e)
    {
        sameGameOpen = false;
        sameGameSwitch?.Cancel();
        var refresh = sameGameRefresh;
        sameGameRefresh = null;
        refresh?.CancelPending();
        sameGameNotice = null;
        ToolbarPopupClosed();
    }

    private void EndSameGameBrowse()
    {
        sameGameSwitch?.Cancel();
        if (sameGameOpen) SameGameFlyout.Hide();
    }

    private static bool SameRoom(LiveRoomItem first, LiveRoomItem second) =>
        first?.Source == second?.Source && first?.RoomID == second?.RoomID;

    private void PopulateSameGameRooms() => SameGameRooms.ItemsSource = (sameGameCandidates ?? Array.Empty<LiveRoomItem>())
        .Where(room => !SameRoom(room, pageArgs.Data as LiveRoomItem)).Select(room => new SameGameEntry(room)).ToArray();

    private void UpdateSameGamePanel()
    {
        SameGameRooms.IsEnabled = sameGameSwitch == null;
        SameGameRefreshButton.IsEnabled = sameGameSwitch == null && sameGameRefresh == null;
        var message = sameGameNotice ?? (SameGameRooms.Items.Count == 0 ? "暂无其他直播间，可以刷新列表。" : "");
        SameGameStatus.Text = message;
        SameGameStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void SameGameRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (!sameGameOpen || sameGameRefresh != null || sameGameSwitch != null) return;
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
        if (e.ClickedItem is SameGameEntry entry) await SelectSameGameRoomAsync(entry.Room);
    }

    internal async Task SelectSameGameRoomAsync(LiveRoomItem room)
    {
        if (!IsLoaded || closingWindow || mediaPlayer == null || sameGameSwitch != null || randomSwitchOperation != null ||
            sameGameCandidates?.Any(candidate => SameRoom(candidate, room)) != true ||
            SameRoom(room, pageArgs.Data as LiveRoomItem)) return;

        if (liveRoomVM.Loading)
        {
            sameGameNotice = "当前房间正在加载，请稍后切换。";
            UpdateSameGamePanel();
            return;
        }

        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(25));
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
                sameGameCandidates = sameGameCandidates.Where(candidate => !SameRoom(candidate, room)).ToArray();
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

            recovery.Reset();
            playGeneration++;
            healthySince = default;
            var previousSource = interopMSS;
            mediaPlayer.AutoPlay = true;
            mediaPlayer.Source = nextItem;
            interopMSS = nextSource;
            nextSource = null;
            previousSource?.Dispose();
            player.SetMediaPlayer(mediaPlayer);
            pageArgs.Site = room.Source;
            pageArgs.Data = room;
            liveRoomVM.SiteLogo = site.Logo;
            liveRoomVM.SiteName = site.Name;
            liveRoomVM.CommitPreparedPlayback(room, prepared, selectedLine);
            if (randomSession is { Ended: false }) randomSession.CommitManual(room);
            PlaybackFailure.Visibility = Visibility.Collapsed;
            SameGameFlyout.Hide();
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
