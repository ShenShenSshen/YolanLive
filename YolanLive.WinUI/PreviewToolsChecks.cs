using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;
using Windows.System;
using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using YolanLive.WinUI.Models;
using YolanLive.WinUI.ViewModels;
using YolanLive.WinUI.Views;

namespace YolanLive.WinUI;

internal static class PreviewToolsChecks
{
    private static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
        File.AppendAllText(Path.Combine(AppPaths.EnsureDirectory(),"tools-check.log"),"PASS " + message + "\n");
    }

    internal static async Task RunAsync(MainWindow window)
    {
        if (!Environment.GetCommandLineArgs().Contains("--smoke-test") ||
            !Path.GetFullPath(AppPaths.DataDirectory).StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Requires isolated test storage");
        await DatabaseHelper.InitializeDatabase();
        var site = MainVM.Sites.First();
        var follow = new FavoriteItem { RoomID = "sample-23", SiteName = site.Name, UserName = "本地测试", Photo = "private-avatar-marker" };
        DatabaseHelper.AddFavorite(follow);
        follow = (await DatabaseHelper.GetFavorites()).Single();
        var state = new LiveAlerts.State(follow);
        Check(!follow.AlertEnabled && !state.Update(true) && !state.Update(false) && !state.Update(null) && state.Update(true) &&
            !state.Update(true), "Only an explicitly confirmed offline-to-live transition fires once");
        LiveAlerts.Set(follow,true);
        Check(follow.AlertEnabled && (await DatabaseHelper.ReadFavorites(true)).Single().ID == follow.ID, "Opt-in persists for exactly one streamer");

        SettingHelper.SetValue(SettingHelper.BILI_COOKIE,"private-login-marker");
        PlayerKeys.Save(["P","N","Q","F","S"]);
        Check(PlayerKeys.Resolve(VirtualKey.Q) == PlayerAction.Mute && PlayerKeys.Resolve(VirtualKey.S) == PlayerAction.Capture &&
            PlayerKeys.Resolve(VirtualKey.M) == null && !PlayerKeys.Valid(["P","N","N","F","S"]), "Rebindings take effect and conflicts are rejected");
        SettingHelper.SetValue(BrowsePreferences.PinsKey(site), new[] { new PinnedGame
        {
            Name = "测试游戏", Sources = new() { new() { ID = "12", ParentID = "2" } }
        } });
        DatabaseHelper.AddHistory(new() { RoomID = "private-history-marker", UserName = "History", SiteName = site.Name, Photo = "" });
        var clock = new ViewingClock();
        clock.Begin("private-history-marker",site.Name,"private-stat-marker");
        await Task.Delay(65);
        clock.End();
        var measured = ViewingClock.Report().Single().Milliseconds;
        await Task.Delay(65);
        Check(measured > 0 && ViewingClock.Report().Single().Milliseconds == measured, "Paused time not counted");
        var bytes = await LocalBackup.ExportAsync();
        var path = Path.Combine(AppPaths.EnsureDirectory(),"test-backup.json");
        await File.WriteAllBytesAsync(path,bytes);
        var data = LocalBackup.Parse(await File.ReadAllBytesAsync(path));
        Check(!Encoding.UTF8.GetString(bytes).Contains("private-") && data.Favorites.Length == 1 &&
            data.Platforms.Sum(p => p.Games.Length) == 1, "JSON excludes credentials, avatars, stats and history");
        bool unknownRejected = false;
        try { LocalBackup.Parse(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Insert(1, "\"UnexpectedCredential\":\"no\","))); }
        catch (System.Text.Json.JsonException) { unknownRejected = true; }
        Check(unknownRejected, "Unknown credential field is rejected");
        DatabaseHelper.DeleteHistory();
        Check(ViewingClock.Report().Count == 0, "History deletion removes duration");
        DatabaseHelper.DeleteFavorite(follow.ID);
        Check(!follow.AlertEnabled && (await DatabaseHelper.ReadFavorites(true)).Count == 0, "Unfollowing also removes opt-in");
        SettingHelper.SetValue(SettingHelper.BILI_COOKIE,"keep-local");
        SettingHelper.SetValue(BrowsePreferences.PinsKey(site),new List<PinnedGame>());
        PlayerKeys.Save(PlayerKeys.Defaults);
        bool rejected = false;
        try { LocalBackup.Apply(data with { Theme = -1 }); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && (await DatabaseHelper.GetFavorites()).Count == 0, "Invalid import rejected before mutation");
        DatabaseHelper.AddFavorite(new() { SiteName = site.Name, RoomID = "existing", UserName = "已有关注", Photo = "" });
        Check(LocalBackup.Apply(data) == (1,1,0) && LocalBackup.Apply(data) == (0,0,0) &&
            (await DatabaseHelper.GetFavorites()).Count == 2 && (await DatabaseHelper.ReadFavorites(true)).Count == 0 &&
            PlayerKeys.Resolve(VirtualKey.P) == PlayerAction.Previous && BrowsePreferences.ReadPins(site).Single().Name == "测试游戏" &&
            SettingHelper.GetValue(SettingHelper.BILI_COOKIE,"") == "keep-local", "Reimport deduplicates, preserves local account and follows, restores pins and keys only");
        var firstPlatform = data.Platforms[0];
        var atLimit = firstPlatform with { Games = Enumerable.Range(1,6).Select(i => new LocalBackup.Pin("游戏"+i,
            [new LocalBackup.Partition("2","pin-"+i)])).ToArray() };
        var overflow = data with { Platforms = data.Platforms.Select(p => p == firstPlatform ? atLimit : p).ToArray() };
        Check(LocalBackup.Apply(overflow) == (0,5,1) && BrowsePreferences.ReadPins(site).Count == 6 &&
            BrowsePreferences.ReadPins(site)[0].Name == "测试游戏","Full pin slots keep the original game and report overflow");
        SettingHelper.SetValue(SettingHelper.BILI_COOKIE,"");

        foreach (var width in new[] { 480, 960 })
        {
            var settings = new SettingsPage { Width = width };
            window.Root.Content = settings; window.Activate(); await Task.Delay(250); settings.UpdateLayout();
            Check(settings.SettingRows.Count() == 16 && settings.SettingRows.All(row =>
                row.Visibility == Visibility.Collapsed || (Grid.GetRow((FrameworkElement)row.Children[1]) == (row.ActualWidth < 640 ? 1 : 0))),
                "All settings rows reflow at " + width);
            foreach (var name in new[] { "EditPlayerKeys", "ExportSettings", "ImportSettings" })
            {
                var button = (Button)settings.FindName(name);
                var left = button.TransformToVisual(settings).TransformPoint(default).X;
                Check(button.ActualWidth >= 64 && left >= 0 && left+button.ActualWidth <= settings.ActualWidth, name+" fits at "+width);
            }
        }
        window.Root.Content = null;
        await CheckPlayback(window,site);
        await WatchingChecks.RecoveryAsync();
        Check(true,"Recovery respects the three-attempt budget, cancellation and stop");
    }

    private static async Task CheckPlayback(MainWindow window, Site site)
    {
        using var server = new PlayerPerformanceChecks.LocalMediaServer(await PlayerPerformanceChecks.MediaAsync(
            Path.Combine(AppPaths.EnsureDirectory(),"local-720p.mp4")));
        var fake = new RandomBrowseChecks.FixtureSite { SiteName = site.Name, StreamUrl = server.Url };
        site.LiveSite = fake;
        var room = new LiveRoomItem { RoomID = "one", Source = fake, IsLive = true };
        var other = new LiveRoomItem { RoomID = "two", Source = fake, IsLive = true };
        var scope = new GamePlaybackScope("测试游戏","测试平台",
            new[] { new LiveGameSource { Site = fake, Category = new() { ID = "12", ParentID="2" } } },new[] { room,other });
        var request = new PageArgs { Site = fake, Data = room, GameScope = scope };
        var vm = new LiveRoomVM();
        await vm.LoadDataAsync(fake, "test-quality");
        var workingLine = vm.CurrentLine;
        var originalQuality = vm.CurrentQuality;
        var saved = SettingHelper.GetValue(SettingHelper.PREFERRED_QUALITY + site.Name,"");
        fake.PendingUrls = Task.FromResult(new List<string>());
        vm.PlaybackProblem += _ => { };
        vm.CurrentQuality = new LivePlayQuality { Quality = "unavailable" };
        Check(vm.CurrentQuality == originalQuality && vm.CurrentLine == workingLine &&
            SettingHelper.GetValue(SettingHelper.PREFERRED_QUALITY + site.Name,"") == saved,
            "A failed quality selection retains the working line, label and stored preference");
        fake.PendingUrls = null;
        fake.QualityLabel = "lower";
        int before = fake.UrlCalls;
        bool refused = false;
        try { await vm.RefreshStreamAsync(default); }
        catch (QualityUnavailableException) { refused = true; }
        Check(refused && vm.CurrentQuality == null && vm.Qualities.Single().Quality == "lower" && fake.UrlCalls == before,
            "No silent downgrade if the original quality disappears");
        fake.QualityLabel = "fixture";
        fake.PendingUrls = Task.FromResult(new List<string> { server.Url.Replace("720p30.mp4","unavailable"), server.Url });
        window.Root.Navigate(typeof(LiveRoomPage),request);
        try
        {
            var page = (LiveRoomPage)window.Root.Content;
            var video = (MediaPlayerElement)page.FindName("player");
            async Task Playing()
            {
                for (int i = 0; i < 280 && video.MediaPlayer?.PlaybackSession.PlaybackState != MediaPlaybackState.Playing; i++) await Task.Delay(50);
                Check(video.MediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing, "Local 720p player started");
                video.MediaPlayer.IsLoopingEnabled = true;
            }
            await Playing();
            Check(((ComboBox)page.FindName("PlayLine")).SelectedIndex == 1 && fake.UrlCalls == before+1,
                "First URL 404 recovers on the same-quality backup line without refetch");
            fake.PendingUrls = null;
            await page.RunShortcutAsync(PlayerAction.Next);
            await Playing();
            Check(request.Data == other, "Next shortcut switches within the filtered game");
            await page.RunShortcutAsync(PlayerAction.Previous);
            await Playing();
            Check(request.Data == room, "Previous shortcut returns in the same player");
            await Task.Delay(150);
            Check(ViewingClock.Report().Any(v => v.Game == "测试游戏" && v.Milliseconds > 0), "Real playback accumulates time under its game");
            var baselineMute = video.MediaPlayer.IsMuted;
            await page.RunShortcutAsync(PlayerAction.Mute);
            Check(video.MediaPlayer.IsMuted != baselineMute, "Mute shortcut toggles only its own player");
            await page.RunShortcutAsync(PlayerAction.Mute);
            var pending = page.ScheduleStopAsync(TimeSpan.FromMilliseconds(120));
            await page.ScheduleStopAsync(TimeSpan.Zero);
            await pending; await Task.Delay(160);
            Check(video.MediaPlayer.Source != null, "Cancelled sleep timer leaves playback intact");
            var countdown = page.ScheduleStopAsync(TimeSpan.FromMilliseconds(450));
            await page.RunShortcutAsync(PlayerAction.Next);
            await countdown;
            await Task.Delay(120);
            var retry = (Button)page.FindName("RetryStream");
            Check(video.MediaPlayer.Source == null && retry.Content.ToString() == "继续播放", "Sleep stops and releases the stream across switches without closing");
            ((IInvokeProvider)new ButtonAutomationPeer(retry).GetPattern(PatternInterface.Invoke)).Invoke();
            await Playing();

            // 480 physical pixels with a 200 percent display scale.
            var surface = (Grid)page.FindName("VideoSurface");
            surface.Width = 240;
            var errorUrl = server.Url.Replace("720p30.mp4","unavailable");
            fake.PendingUrls = Task.FromResult(new List<string> { errorUrl,errorUrl });
            ((IInvokeProvider)new ButtonAutomationPeer((Button)page.FindName("BottomBtnRefresh"))
                .GetPattern(PatternInterface.Invoke)).Invoke();
            var failure = (StackPanel)page.FindName("PlaybackFailure");
            for (int i = 0; i < 240 && failure.Visibility != Visibility.Visible; i++) await Task.Delay(100);
            page.UpdateLayout();
            Check(failure.Visibility == Visibility.Visible && failure.ActualWidth > 0, "Exhausted recovery shows manual actions");
            foreach (var name in new[] { "RetryStream", "RetryLine", "RetryOther" })
            {
                var button = (Button)page.FindName(name);
                var left = button.TransformToVisual(failure).TransformPoint(default).X;
                Check(button.Visibility == Visibility.Visible && button.ActualWidth > 0 && left >= 4 &&
                    left + button.ActualWidth <= failure.ActualWidth - 4, $"{name} fits narrow panel ({left} + {button.ActualWidth} of {failure.ActualWidth})");
            }
        }
        finally { window.Root.Content = null; }
    }
}
