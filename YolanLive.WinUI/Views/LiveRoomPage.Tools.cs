using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using YolanLive.WinUI.Helper;
using Windows.System;
using YolanLive.Core.Models;

namespace YolanLive.WinUI.Views;

public sealed partial class LiveRoomPage
{
    private static bool HasShortcutModifier()
    {
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        return Down(VirtualKey.Control) || Down(VirtualKey.Menu) || Down(VirtualKey.Shift) ||
               Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows);
    }

    private void SetMute(bool muted)
    {
        mediaPlayer.IsMuted = muted;
        NormalAudioIcon.Glyph = MiniAudioIcon.Glyph = muted ? "\uE74F" : "\uE15D";
        VolumeLabel.Text = muted ? "静音" : "音量";
        ToolTipService.SetToolTip(PlayBtnVolume, muted ? "已静音，调整音量可恢复" : "调节音量");
    }

    internal async Task RunShortcutAsync(PlayerAction action)
    {
        if (!IsLoaded || closingWindow || mediaPlayer == null) return;
        switch (action)
        {
            case PlayerAction.Mute:
                SetMute(!mediaPlayer.IsMuted);
                ShowControl(true);
                return;
            case PlayerAction.Fullscreen:
                SetFullScreen(PlayBtnFullScreen.Visibility == Visibility.Visible);
                return;
            case PlayerAction.Capture:
                if (mediaPlayer.Source != null) await CaptureVideo();
                else Utils.ShowMessageToast("当前没有可截取的画面");
                return;
        }
        if (sameGameSwitch != null || randomSwitchOperation != null) return;
        var next = action == PlayerAction.Next;
        if (randomSession is { Ended: false })
        {
            if (!next && !randomSession.CanGoPrevious) Utils.ShowMessageToast("已经是第一间");
            else RandomBrowse_Click(next ? RandomNext : RandomPrevious, null);
            return;
        }
        var current = pageArgs.Data as LiveRoomItem;
        var rooms = sameGameCandidates?.Where(r => r.IsLive != false).ToArray() ?? Array.Empty<LiveRoomItem>();
        var index = Array.FindIndex(rooms, r => SameRoom(current,r));
        if (rooms.Length > 0 && (rooms.Length > 1 || index < 0))
        {
            var target = index < 0 ? (next ? 0 : rooms.Length - 1) : (index + (next ? 1 : -1) + rooms.Length) % rooms.Length;
            await SelectSameGameRoomAsync(rooms[target]);
            if (IsLoaded && !sameGameOpen && !string.IsNullOrEmpty(sameGameNotice)) Utils.ShowMessageToast(sameGameNotice);
        }
        else Utils.ShowMessageToast("请在随便逛逛或同游戏直播中换房");
    }

    private bool sleepExpired;

    private void ArrangeRecoveryActions()
    {
        // Preserve touch targets and font size even in a 480px mini at 200% scaling.
        var compact = VideoSurface.ActualWidth < 288;
        RetryStream.Content = sleepExpired ? "继续播放" : compact ? "重试" : "重新播放";
        RetryLine.Content = compact ? "线路" : "选择线路";
    }

    private void ShowPlaybackProblem(string message)
    {
        if (!IsLoaded || closingWindow) return;
        if (!sleepExpired && mediaPlayer?.Source != null &&
            mediaPlayer.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing)
        {
            Utils.ShowMessageToast(message + "，继续当前播放");
            return;
        }
        PlayerLoading.Visibility = Visibility.Collapsed;
        PlaybackFailureText.Text = message;
        ArrangeRecoveryActions();
        RetryLine.Visibility = !sleepExpired && liveRoomVM.Living && liveRoomVM.Lines?.Count > 1
            ? Visibility.Visible : Visibility.Collapsed;
        RetryOther.Visibility = !sleepExpired && (randomSession is { Ended: false } ||
            pageArgs?.GameScope != null || WatchLater.Items.Count > 0) ? Visibility.Visible : Visibility.Collapsed;
        PlaybackFailure.Visibility = Visibility.Visible;
    }

    private void RetryLine_Click(object sender, RoutedEventArgs args)
    {
        var menu = new MenuFlyout();
        foreach (var line in liveRoomVM.Lines ?? new())
        {
            var option = new ToggleMenuFlyoutItem { Text = line.Name, IsChecked = line == liveRoomVM.CurrentLine };
            option.Click += (_, _) =>
            {
                if (liveRoomVM.Lines?.Contains(line) != true || sleepExpired) return;
                if (line == liveRoomVM.CurrentLine) LiveRoomVM_ChangedPlayUrl(this, line.Url);
                else liveRoomVM.CurrentLine = line;
            };
            menu.Items.Add(option);
        }
        if (menu.Items.Count > 0) menu.ShowAt(RetryLine);
    }

    private void RetryOther_Click(object sender, RoutedEventArgs args)
    {
        if (randomSession is { Ended: false }) RandomBrowse_Click(RandomNext, args);
        else OpenRoomDrawer(pageArgs?.GameScope == null);
    }

    private void PopulateSleepMenu(MenuFlyoutSubItem menu)
    {
        menu.Items.Clear();
        var remaining = Math.Max(1, Math.Ceiling((sleepUntil - DateTime.UtcNow).TotalMinutes));
        menu.Text = sleepTimer == null ? "定时停止" : $"定时停止 · 剩余 {remaining} 分钟";
        foreach (int minutes in new[] { 30, 60, 90, 0 })
        {
            var option = new MenuFlyoutItem { Text = minutes == 0 ? "取消定时" : $"{minutes} 分钟后停止",
                IsEnabled = minutes > 0 || sleepTimer != null };
            option.Click += (_, _) => _ = ScheduleStopAsync(TimeSpan.FromMinutes(minutes));
            menu.Items.Add(option);
        }
    }

    private void CancelSleep()
    {
        sleepTimer?.Cancel();
        sleepTimer = null;
    }

    internal async Task ScheduleStopAsync(TimeSpan delay)
    {
        CancelSleep();
        if (delay <= TimeSpan.Zero || !IsLoaded || closingWindow) return;
        using var timer = new CancellationTokenSource();
        sleepTimer = timer;
        sleepUntil = DateTime.UtcNow + delay;
        try { await Task.Delay(delay, timer.Token); }
        catch (OperationCanceledException) when (timer.IsCancellationRequested) { return; }
        if (sleepTimer != timer || closingWindow || !IsLoaded) return;
        sleepTimer = null;
        sleepExpired = true;
        sameGameSwitch?.Cancel();
        randomSwitchOperation?.Cancel();
        DismissUndo();
        StopPlay(false);
        PlayBtnPause.Visibility = Visibility.Collapsed;
        PlayBtnPlay.Visibility = Visibility.Visible;
        ShowPlaybackProblem("已按定时停止播放");
    }
}
