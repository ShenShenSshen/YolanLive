using YolanLive.Core;
using YolanLive.Core.Interface;
using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using YolanLive.WinUI.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Linq;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Playback;
using FFmpegInteropX;

namespace YolanLive.WinUI;

internal static class RandomBrowseChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        var report = new List<string>();
        var failed = false;
        var original = MainVM.Sites;
        async Task Test(string name, Func<Task> run)
        {
            try { await run(); report.Add("PASS " + name); }
            catch (Exception ex) { failed = true; report.Add("FAIL " + name + "\n" + ex); }
        }
        try
        {
            await DatabaseHelper.InitializeDatabase();
            await Test("Popular and smaller streams use positive scores, ties and platform filters", async () =>
            {
                var site = new FixtureSite { SiteName = "Chosen", GameRooms = new[] { "one","two","three" } };
                var other = new FixtureSite { SiteName = "Other" };
                MainVM.Sites = new() { new() { LiveSite = site, Name = site.SiteName }, new() { LiveSite = other, Name = other.SiteName } };
                var all = new[] { 0,1,2,5,7,9,9 }.Select(n => new LiveRoomItem { Online = n }).ToList();
                Check(new DiscoveryOptions(DiscoveryOrder.Popular).Select(all).Select(r => r.Online).SequenceEqual(new[] { 9,9 }),
                    "Popular discovery included unknown or lower scores.");
                Check(new DiscoveryOptions(DiscoveryOrder.Smaller).Select(all).Select(r => r.Online).SequenceEqual(new[] { 1,2 }),
                    "Smaller discovery treated missing scores as zero.");
                var scope = new[] { new LiveGameSource { Site = site, Category = new() { ID = "test" } },
                    new LiveGameSource { Site = other, Category = new() { ID = "test" } } };
                var first = await RandomLive.PickPreparedAsync(CancellationToken.None,gameScope: scope,options: new(DiscoveryOrder.Popular,site));
                Check(first?.Room.RoomID == "three" && other.RequestedPartitions.Count == 0, "Platform or order restriction lost on first pick.");
                var session = new RandomBrowseSession(first.Room, first, scope, new(DiscoveryOrder.Popular,site));
                try
                {
                    await session.PrefetchNextAsync();
                    session.IgnoreCurrent();
                    var second = await session.FindAsync(true,CancellationToken.None);
                    Check(second?.Room.RoomID == "one" && second.Room.Source == site, "Ignored streamer leaked through prefetch or another room.");
                    session.Commit(second);
                    Check(!session.CanGoPrevious && await session.FindAsync(false,CancellationToken.None) == null, "An ignored streamer reappeared in history.");
                    Check(await session.FindAsync(true,CancellationToken.None) == null && other.DetailCalls == 0, "Exhaustion escaped the chosen platform.");
                }
                finally { session.End(); }
                var retry = await RandomLive.PickPreparedAsync(CancellationToken.None,gameScope: scope,options: new(DiscoveryOrder.Popular,site));
                Check(retry?.Room.RoomID == "three", "Ignore flag leaked into another session.");
            });
            await Test("Game scope bypasses the homepage pool and remains fixed across prefetch and history", async () =>
            {
                var site = new FixtureSite { SiteName = "Scoped platform", GameRooms = new[] { "game-1", "game-2", "game-3" } };
                var other = new FixtureSite { SiteName = "Other platform", GameRooms = new[] { "other-1" } };
                MainVM.Sites = new() { new() { LiveSite = site, Name = site.SiteName } };
                var warm = await RandomLive.PickPreparedAsync(CancellationToken.None);
                Check(warm.Room.RoomID == "next-room", "The ordinary homepage fixture did not warm its own pool.");
                MainVM.Sites.Add(new() { LiveSite = other, Name = other.SiteName });
                var scope = new List<LiveGameSource> { new() { Site = site, Category = new() { ID = "chosen-game", ParentID = "2" } } };
                var first = await RandomLive.PickPreparedAsync(CancellationToken.None, gameScope: scope);
                Check(first.Room.Source == site && site.GameRooms.Contains(first.Room.RoomID), "First scoped pick came from the homepage pool.");
                var session = new RandomBrowseSession(first.Room, first, scope);
                try
                {
                    scope[0] = new() { Site = other, Category = new() { ID = "different-game", ParentID = "2" } };
                    await session.PrefetchNextAsync();
                    var next = await session.FindAsync(true, CancellationToken.None);
                    Check(next.Room.Source == site && next.Room.RoomID != first.Room.RoomID && next.Prepared != null,
                        "Prefetch escaped the original filter or repeated the current room.");
                    session.Commit(next);

                    var back = await session.FindAsync(false, CancellationToken.None);
                    Check(back.Room.RoomID == first.Room.RoomID && !back.IsNew, "Previous did not use the current session history.");
                    session.Commit(back);
                    var forward = await session.FindAsync(true, CancellationToken.None);
                    Check(forward.Room.RoomID == next.Room.RoomID && !forward.IsNew, "Next did not follow history after going back.");
                    session.Commit(forward);

                    var last = await session.FindAsync(true, CancellationToken.None);
                    Check(last.IsNew && last.Room.Source == site && last.Room.RoomID != next.Room.RoomID &&
                          last.Room.RoomID != first.Room.RoomID, "A fresh next escaped the scope or repeated a room.");
                    session.Commit(last);
                    Check(await session.FindAsync(true, CancellationToken.None) == null, "An exhausted game fell back to other rooms.");
                    Check(other.RequestedPartitions.Count == 0 && site.RequestedPartitions.Skip(1).All(id => id == "chosen-game"),
                        "Scoped browsing queried an unrelated platform or partition.");
                }
                finally { session.End(); }
                var home = await RandomLive.PickPreparedAsync(CancellationToken.None, excluded: new HashSet<string> { other.SiteName + ":next-room" });
                Check(home?.Room.RoomID == "next-room", "Scoped candidates polluted the homepage pool.");
            });
            await Test("All-platform game scope includes only matching partitions and survives one platform failure", async () =>
            {
                var first = new FixtureSite { SiteName = "Failing game platform", FailGameRooms = true };
                var second = new FixtureSite { SiteName = "Working game platform", GameRooms = new[] { "same-game" } };
                var unrelated = new FixtureSite { SiteName = "Unmapped platform" };
                MainVM.Sites = new[] { first, second, unrelated }.Select(site => new Site { LiveSite = site, Name = site.SiteName }).ToList();
                var scope = new LiveGameSource[]
                {
                    new() { Site = first, Category = new() { ID = "first-id", ParentID = "2" } },
                    new() { Site = second, Category = new() { ID = "second-id", ParentID = "2" } }
                };
                var picked = await RandomLive.PickPreparedAsync(CancellationToken.None, gameScope: scope);
                Check(picked?.Room.Source == second && second.RequestedPartitions.SequenceEqual(new[] { "second-id" }) &&
                    first.RequestedPartitions.All(id => id == "first-id") && unrelated.RequestedPartitions.Count == 0,
                    "Selecting all platforms discarded the working game partition or queried an unmapped platform.");
                Check(await RandomLive.PickPreparedAsync(CancellationToken.None, gameScope: Array.Empty<LiveGameSource>()) == null,
                    "An empty game scope fell back to homepage results.");
            });
            await Test("Prepared selection reaches the real player view model without a second detail request", async () =>
            {
                var site = new FixtureSite();
                MainVM.Sites = new() { new Site { LiveSite = site, Name = site.Name } };
                var room = new LiveRoomItem { RoomID = "fixture-room", Source = site };
                var selected = await RandomLive.PrepareAsync(room, CancellationToken.None);
                var vm = new LiveRoomVM();
                var address = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.ChangedPlayUrl += (_, url) => address.TrySetResult(url);
                try
                {
                    await vm.LoadDataAsync(site, room.RoomID, CancellationToken.None, selected);
                    await address.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    Check(site.DetailCalls == 1 && site.QualityCalls == 1 && site.UrlCalls == 1,
                        "Expected one detail, quality and URL call; got " + site.DetailCalls + "," + site.QualityCalls + "," + site.UrlCalls);
                    Check(vm.RoomID == room.RoomID && vm.Title == "Isolated game live", "Prepared room data did not populate the player.");
                }
                finally { vm.CancelPendingPlayback(); }
            });
            await Test("Ordinary opens and expired snapshots still fetch current details", async () =>
            {
                var site = new FixtureSite();
                MainVM.Sites = new() { new Site { LiveSite = site, Name = site.Name } };
                var room = new LiveRoomItem { RoomID = "fixture-room", Source = site };
                var selected = await RandomLive.PrepareAsync(room, CancellationToken.None);
                var vm = new LiveRoomVM();
                try
                {
                    await vm.LoadDataAsync(site, room.RoomID, prepared: selected with { PreparedAt = Environment.TickCount64 - 16_000 });
                    Check(site.DetailCalls == 2, "Expired snapshot prevented a fresh detail request.");
                    await vm.LoadDataAsync(site, room.RoomID);
                    Check(site.DetailCalls == 3, "Ordinary open reused random-room data.");
                }
                finally { vm.CancelPendingPlayback(); }
            });
            await Test("Canceled prepared navigation cannot start quality or stream requests", async () =>
            {
                var site = new FixtureSite();
                MainVM.Sites = new() { new Site { LiveSite = site, Name = site.Name } };
                var room = new LiveRoomItem { RoomID = "fixture-room", Source = site };
                var selected = await RandomLive.PrepareAsync(room, CancellationToken.None);
                var vm = new LiveRoomVM();
                using var stop = new CancellationTokenSource(); stop.Cancel();
                try
                {
                    await vm.LoadDataAsync(site, room.RoomID, stop.Token, selected);
                    Check(site.QualityCalls == 0 && site.UrlCalls == 0, "Canceled prepared navigation still started playback requests.");
                }
                finally { vm.CancelPendingPlayback(); }
            });
            await Test("Real player page starts one metadata prefetch after playing and cancels it on unload", async () =>
            {
                var path = await PlayerPerformanceChecks.MediaAsync(Path.Combine(AppPaths.EnsureDirectory(), "random-prefetch-720p.mp4"));
                using var server = new PlayerPerformanceChecks.LocalMediaServer(path);
                var site = new FixtureSite { StreamUrl = server.Url, HoldNext = true };
                MainVM.Sites = new() { new Site { LiveSite = site, Name = site.Name, Logo = "ms-appx:///Assets/Placeholder/Placeholder1x1.png" } };
                var room = new LiveRoomItem { RoomID = "fixture-room", Source = site };
                var prepared = await RandomLive.PrepareAsync(room, CancellationToken.None);
                var session = new RandomBrowseSession(room, prepared);
                try
                {
                    window.Activate();
                    for (var wait = 0; wait < 40 && !window.Root.IsLoaded; wait++) await Task.Delay(25);
                    Check(window.Root.IsLoaded, "Playback host was not loaded.");
                    window.Root.Navigate(typeof(Views.LiveRoomPage), new Models.PageArgs { Site = site, Data = room, RandomSession = session });
                    try { await site.NextStarted.Task.WaitAsync(TimeSpan.FromSeconds(6)); }
                    catch (TimeoutException error)
                    {
                        var page = (Views.LiveRoomPage)window.Root.Content;
                        var view = (MediaPlayerElement)page.FindName("player");
                        throw new InvalidOperationException("Prefetch did not start: loaded=" + page.IsLoaded + ", source=" + (view.MediaPlayer?.Source != null) + ", state=" + view.MediaPlayer?.PlaybackSession.PlaybackState + ", width=" + view.MediaPlayer?.PlaybackSession.NaturalVideoWidth + ", url_calls=" + site.UrlCalls, error);
                    }
                    Check(site.DetailCalls == 2 && site.QualityCalls == 1 && site.UrlCalls == 1,
                        "Playing did not start exactly one metadata-only prefetch.");
                    window.Root.Content = null;
                    await site.NextCanceled.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    Check(session.Ended, "Leaving the actual page did not end its random session.");
                }
                finally { window.Root.Content = null; session.End(); await Task.Delay(150); }
            });
            await Test("Same-game panel respects scope and preserves one playing media player on failure and switch", () => SameGamePlaybackAsync(window));
            await Test("Previous and next recover after real player room switches", async () =>
            {
                var path = await PlayerPerformanceChecks.MediaAsync(Path.Combine(AppPaths.EnsureDirectory(), "random-prefetch-720p.mp4"));
                using var server = new PlayerPerformanceChecks.LocalMediaServer(path);
                var site = new FixtureSite { StreamUrl = server.Url };
                MainVM.Sites = new() { new Site { LiveSite = site, Name = site.Name, Logo = "ms-appx:///Assets/Placeholder/Placeholder1x1.png" } };
                var room = new LiveRoomItem { RoomID = "fixture-room", Source = site };
                var session = new RandomBrowseSession(room, await RandomLive.PrepareAsync(room, CancellationToken.None));
                try
                {
                    window.Root.Navigate(typeof(Views.LiveRoomPage), new Models.PageArgs { Site = site, Data = room, RandomSession = session });
                    var page = (Views.LiveRoomPage)window.Root.Content;
                    var previous = (Button)page.FindName("RandomPrevious");
                    var next = (Button)page.FindName("RandomNext");
                    await Task.Delay(300);
                    Check(next.IsEnabled && !previous.IsEnabled, "Initial next is unavailable, or previous incorrectly enabled.");
                    void Click(Button button) => ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)
                        new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button)
                            .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
                    Click(next);
                    for (var i = 0; i < 100 && (!session.CanGoPrevious || !next.IsEnabled); i++) await Task.Delay(30);
                    Check(session.CanGoPrevious && next.IsEnabled && previous.IsEnabled,
                        "After next completed, previous/next remained disabled.");
                    Click(previous);
                    for (var i = 0; i < 100 && (session.CanGoPrevious || !next.IsEnabled); i++) await Task.Delay(30);
                    Check(!session.CanGoPrevious && !previous.IsEnabled && next.IsEnabled,
                        "After previous completed, next did not recover.");
                    Click(next);
                    for (var i = 0; i < 100 && (!session.CanGoPrevious || !next.IsEnabled); i++) await Task.Delay(30);
                    Check(session.CanGoPrevious && previous.IsEnabled && next.IsEnabled,
                        "Returning through forward history left navigation disabled.");
                }
                finally { window.Root.Content = null; session.End(); await Task.Delay(150); }
            });
            await Test("Switch deadline restores buttons even when the platform ignores cancellation", async () =>
            {
                var path = await PlayerPerformanceChecks.MediaAsync(Path.Combine(AppPaths.EnsureDirectory(), "random-prefetch-720p.mp4"));
                using var server = new PlayerPerformanceChecks.LocalMediaServer(path);
                var site = new FixtureSite { StreamUrl = server.Url, HoldNextQuality = true };
                MainVM.Sites = new() { new Site { LiveSite = site, Name = site.Name, Logo = "ms-appx:///Assets/Placeholder/Placeholder1x1.png" } };
                var room = new LiveRoomItem { RoomID = "fixture-room", Source = site };
                var session = new RandomBrowseSession(room, await RandomLive.PrepareAsync(room, CancellationToken.None));
                try
                {
                    window.Root.Navigate(typeof(Views.LiveRoomPage), new Models.PageArgs { Site = site, Data = room, RandomSession = session });
                    var page = (Views.LiveRoomPage)window.Root.Content;
                    var previous = (Button)page.FindName("RandomPrevious");
                    var next = (Button)page.FindName("RandomNext");
                    await Task.Delay(200);
                    ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(next)
                        .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
                    await site.NextQualityStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    Check(!next.IsEnabled && !previous.IsEnabled, "Switch did not prevent overlapping operations.");
                    await site.NextQualityCanceled.Task.WaitAsync(TimeSpan.FromSeconds(62));
                    await Task.Delay(200);
                    Check(next.IsEnabled && previous.IsEnabled, "Platform received cancellation, but both buttons stayed locked beyond the deadline.");
                    var urlCalls = site.UrlCalls;
                    site.ReleaseQuality.TrySetResult();
                    await Task.Delay(200);
                    Check(site.UrlCalls == urlCalls, "Late platform response started an expired stream.");
                }
                finally { site.ReleaseQuality.TrySetResult(); window.Root.Content = null; session.End(); await Task.Delay(150); }
            });
        }
        finally { MainVM.Sites = original; }
        File.WriteAllLines(Path.Combine(AppPaths.EnsureDirectory(), "random-browse-checks.log"), report);
        Environment.ExitCode = failed ? 1 : 0;
    }
    internal static async Task LiveAsync(MainWindow window)
    {
        var report = new List<string>();
        var original = MainVM.Sites;
        var douyin = (Douyin)original.First(s => s.LiveSite is Douyin).LiveSite;
        if (douyin.CancellableWebRequestAsync == null)
        {
            var browser = new DouyinWebRequest();
            douyin.WebRequestAsync = browser.GetAsync;
            douyin.CancellableWebRequestAsync = browser.GetAsync;
        }
        var failed = false;
        try
        {
            foreach (var platform in original)
            {
                var watch = Stopwatch.StartNew();
                var stage = "selection including details";
                try
                {
                    MainVM.Sites = new() { platform };
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var selected = await RandomLive.PickPreparedAsync(timeout.Token);
                    Check(selected != null, "No candidate");
                    var pickMs = watch.ElapsedMilliseconds;
                    stage = "quality"; watch.Restart();
                    var qualities = await platform.LiveSite.GetPlayQuality(selected.Detail, timeout.Token);
                    Check(qualities?.Count > 0, "No quality");
                    var qualityMs = watch.ElapsedMilliseconds;
                    stage = "stream address"; watch.Restart();
                    var quality = LiveRoomVM.GetPreferredQuality(platform.LiveSite, qualities);
                    var urls = await platform.LiveSite.GetPlayUrls(selected.Detail, quality, timeout.Token);
                    Check(urls?.Count > 0, "No stream address");
                    var addressMs = watch.ElapsedMilliseconds;
                    stage = "decode readiness"; watch.Restart();
                    Exception lineError = null;
                    var decoded = false;
                    foreach (var (url, index) in urls.Take(3).Select((url, index) => (url, index)))
                    {
                        try
                        {
                            await DecodeReadyAsync(window, url, selected.Detail.Url ?? "", timeout.Token);
                            report.Add("PASS " + platform.Name + " decoded_line=" + (index + 1) + " available_lines=" + urls.Count);
                            decoded = true; break;
                        }
                        catch (Exception error)
                        {
                            lineError = error;
                            report.Add("FAIL " + platform.Name + " line=" + (index + 1) + " hresult=" + error.HResult.ToString("X8") + " " + await ProbeStreamAsync(url, selected.Detail.Url, timeout.Token));
                        }
                    }
                    if (!decoded) throw lineError ?? new InvalidOperationException("No line decoded");
                    report.Add("PASS " + platform.Name + " selection_with_details_ms=" + pickMs + " quality_ms=" + qualityMs +
                        " address_ms=" + addressMs + " decode_ready_ms=" + watch.ElapsedMilliseconds);
                }
                catch (Exception ex)
                {
                    failed = true;
                    report.Add("FAIL " + platform.Name + " stage=" + stage + " elapsed_ms=" + watch.ElapsedMilliseconds + " error=" + ex.GetType().Name + " inner=" + ex.InnerException?.GetType().Name);
                }
                File.WriteAllLines(Path.Combine(AppPaths.EnsureDirectory(), "random-browse-live.log"), report);
            }
        }
        finally { MainVM.Sites = original; }
        report.Add("INFO isolated guest profiles only; decode readiness means Playing with video dimensions, not measured visible first pixels; no baseline live-stream comparison.");
        File.WriteAllLines(Path.Combine(AppPaths.EnsureDirectory(), "random-browse-live.log"), report);
        Environment.ExitCode = failed ? 1 : 0;
    }
    private static async Task DecodeReadyAsync(MainWindow window, string url, string referer, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var config = new MediaSourceConfig();
        config.FFmpegOptions.Add("rw_timeout", "15000000");
        config.FFmpegOptions.Add("referer", referer);
        if (referer.Contains("bilibili.com", StringComparison.OrdinalIgnoreCase))
            config.FFmpegOptions.Add("user_agent", "Mozilla/5.0 BiliDroid/1.12.0 (bbcallen@gmail.com)");
        using var source = await FFmpegMediaSource.CreateFromUriAsync(url, config).AsTask(timeout.Token);
        using var player = new MediaPlayer { IsMuted = true, AutoPlay = true };
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decodingEnded = false;
        void Failed(MediaPlayer sender, MediaPlayerFailedEventArgs e) => ready.TrySetException(new InvalidOperationException("Decoder " + e.Error));
        void StateChanged(MediaPlaybackSession session, object args)
        {
            if (!decodingEnded && session.PlaybackState == MediaPlaybackState.Playing && session.NaturalVideoWidth > 0) ready.TrySetResult();
        }
        player.MediaFailed += Failed;
        player.PlaybackSession.PlaybackStateChanged += StateChanged;
        var view = new MediaPlayerElement { AreTransportControlsEnabled = false };
        view.SetMediaPlayer(player); window.Root.Content = view; window.Activate();
        try { player.Source = source.CreateMediaPlaybackItem(); await ready.Task.WaitAsync(timeout.Token); }
        finally
        {
            decodingEnded = true;
            player.PlaybackSession.PlaybackStateChanged -= StateChanged;
            player.MediaFailed -= Failed;
            player.Pause(); player.Source = null; view.SetMediaPlayer(null); window.Root.Content = null;
        }
    }
    private static async Task<string> ProbeStreamAsync(string url, string referer, CancellationToken cancellation)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var client = new System.Net.Http.HttpClient();
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
            if (!string.IsNullOrEmpty(referer)) request.Headers.Referrer = new Uri(referer);
            using var response = await client.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return "http=" + (int)response.StatusCode + " content_type=" + response.Content.Headers.ContentType?.MediaType;
        }
        catch (Exception error) { return "http_probe=" + error.GetType().Name; }
    }
    internal static async Task SameGamePlaybackAsync(MainWindow window)
    {
        var path = await PlayerPerformanceChecks.MediaAsync(Path.Combine(AppPaths.EnsureDirectory(), "random-prefetch-720p.mp4"));
        using var server = new PlayerPerformanceChecks.LocalMediaServer(path);
        var site = new FixtureSite { StreamUrl = server.Url, SiteName = "测试平台直播" };
        var other = new FixtureSite { StreamUrl = server.Url, SiteName = "其他平台直播" };
        MainVM.Sites = new[] { site, other }.Select(source => new Site
        {
            LiveSite = source, Name = ((ILiveSite)source).Name, Logo = "ms-appx:///Assets/Placeholder/Placeholder1x1.png"
        }).ToList();
        var current = new LiveRoomItem { Source = site, RoomID = "current", IsLive = true, Title = "正在观看" };
        var next = new LiveRoomItem { Source = site, RoomID = "alternate", IsLive = true, Title = "同游戏房间" };
        var excluded = new LiveRoomItem { Source = other, RoomID = "alternate", IsLive = true };
        var scope = new Models.GamePlaybackScope("测试游戏", "测试平台",
            new[] { new LiveGameSource { Site = site, Category = new() { ID = "test-game" } } }, new[] { current, next, excluded });
        var args = new Models.PageArgs { Site = site, Data = current, GameScope = scope };

        static async Task Until(Func<bool> ready, string error)
        {
            for (var i = 0; i < 160 && !ready(); i++) await Task.Delay(35);
            Check(ready(), error);
        }

        try
        {
            window.ApplyWindowSize("1280×720");
            window.Activate();
            window.Root.Navigate(typeof(Views.LiveRoomPage), args);
            var page = (Views.LiveRoomPage)window.Root.Content;
            var button = (Button)page.FindName("SameGameButton");
            var list = (ListView)page.FindName("SameGameRooms");
            var view = (MediaPlayerElement)page.FindName("player");
            try
            {
                await Until(() => view.MediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing &&
                    button.Visibility == Microsoft.UI.Xaml.Visibility.Visible, "Wide playback did not show the same-game entry.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Wide: loaded={page.IsLoaded}, button={button.Visibility}, width={page.ActualWidth}, playback={view.MediaPlayer?.PlaybackSession.PlaybackState}, source={view.MediaPlayer?.Source != null}, requests={site.UrlCalls}", ex);
            }
            var player = view.MediaPlayer;
            var firstSource = player.Source;
            var watch = Stopwatch.StartNew();
            void Trace(string stage) => File.AppendAllText(Path.Combine(AppPaths.EnsureDirectory(),"drawer-check.log"),
                $"{watch.ElapsedMilliseconds} {stage} room={((LiveRoomItem)args.Data).RoomID} playback={player.PlaybackSession.PlaybackState} detail={site.DetailCalls} urls={site.UrlCalls} status={((TextBlock)page.FindName("SameGameStatus")).Text}\n");
            Trace("ready");
            void Click(Button target) => ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)
                new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(target)
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            Click(button);
            await Until(() => list.Items.Count == 1 && list.ActualWidth > 0, "The panel included the current room or a different platform.");
            var drawer = page.FindName("RoomDrawer") as Border;
            Check(drawer?.Visibility == Microsoft.UI.Xaml.Visibility.Visible && drawer.ActualWidth >= 300, "Missing room sidebar at 1280.");
            Check(page.FindName("PinDrawer") is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Visibility: Microsoft.UI.Xaml.Visibility.Visible }, "Wide room sidebar cannot be pinned.");
            Check(player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing && ReferenceEquals(player.Source, firstSource),
                "Opening the picker interrupted playback.");
            var pin = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)page.FindName("PinDrawer");
            void Toggle() => ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)new Microsoft.UI.Xaml.Automation.Peers.ToggleButtonAutomationPeer(pin)
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle)).Toggle();
            var originalWidth = view.ActualWidth;
            Toggle();
            await Task.Delay(120);
            Trace($"pin={pin.IsChecked} before={originalWidth} now={view.ActualWidth} margin={view.Margin.Right} panel={drawer.ActualWidth}");
            await Until(() => view.ActualWidth + drawer.ActualWidth <= originalWidth, "Pinned drawer covers video.");
            Check(((Grid)page.FindName("VideoSurface")).ActualWidth == originalWidth, "Pinning changed window dimensions.");
            window.SetWindowMode(Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen);
            await Until(() => drawer.RequestedTheme == Microsoft.UI.Xaml.ElementTheme.Dark && pin.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed &&
                view.Margin.Right == 0, "Fullscreen drawer did not switch to a dark overlay.");
            window.SetWindowMode(Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
            await Until(() => pin.Visibility == Microsoft.UI.Xaml.Visibility.Visible && view.Margin.Right > 0, "Pin lost on restore.");
            Toggle();
            await Until(() => view.Margin.Right == 0, "Unpin did not restore video width.");
            await page.SelectSameGameRoomAsync(excluded);
            Check(other.DetailCalls == 0, "A room outside the platform scope started a request.");

            site.PendingUrls = Task.FromResult(new List<string> { new Uri(new Uri(server.Url), "/unavailable").AbsoluteUri });
            await page.SelectSameGameRoomAsync(next);
            Check(ReferenceEquals(player.Source, firstSource) && ReferenceEquals(args.Data, current),
                "An unplayable candidate replaced the active source.");

            Trace("failed-url");
            var held = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            site.PendingUrls = held.Task;
            var switching = page.SelectSameGameRoomAsync(next);
            Check(!switching.IsCompleted && ReferenceEquals(player.Source, firstSource), "The player stopped while waiting for the candidate.");
            held.SetResult(new() { server.Url });
            await switching;
            Trace("switched");
            await Until(() => ReferenceEquals(args.Data, next) && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing,
                "The selected same-game room did not start.");
            Check(ReferenceEquals(window.Root.Content, page) && ReferenceEquals(view.MediaPlayer, player) &&
                !ReferenceEquals(player.Source, firstSource), "Switching navigated away or created another player.");

            window.ApplyWindowSize("960×540");
            var compact = (MenuFlyoutItem)page.FindName("MiniSameGame");
            var overflow = (MenuFlyoutItem)page.FindName("OverflowSameGame");
            await Until(() => button.Visibility == Microsoft.UI.Xaml.Visibility.Visible && button.Width <= 44 &&
                overflow.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed && compact.Visibility == Microsoft.UI.Xaml.Visibility.Collapsed,
                "At 960 the player should keep a dedicated compact same-game button.");
            var undo = page.FindName("UndoSwitch") as Button;
            Check(undo?.Visibility == Microsoft.UI.Xaml.Visibility.Visible, "Switch did not offer an immediate return.");
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(undo)
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Until(() => ReferenceEquals(args.Data,current) && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing,
                "Returning to the last live room failed.");
            Check(ReferenceEquals(view.MediaPlayer,player) && ReferenceEquals(window.Root.Content,page), "Undo replaced the current player.");
            Trace("returned");
            Check(WatchLater.Add(excluded) && !WatchLater.Add(excluded) && WatchLater.Add(next, scope) && WatchLater.Items.Count == 2, "Queue did not deduplicate within each platform.");
            Click(button);
            await Until(() => drawer.Visibility == Microsoft.UI.Xaml.Visibility.Visible && drawer.ActualWidth <= 328, "Narrow layout did not reopen as a floating panel");
            Click((Button)page.FindName("LaterTab"));
            await Until(() => list.Items.Count == 2, "Watch list did not show both platforms.");
            await page.SelectLaterRoomAsync(excluded);
            await Until(() => ReferenceEquals(args.Data,excluded) && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing, "Queued switch failed.");
            Check(args.GameScope == null && ReferenceEquals(view.MediaPlayer, player), "Queued rooms inherited a different game.");
            Click(undo);
            await Until(() => ReferenceEquals(args.Data,current) && player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing, "Queued room undo failed.");
            Check(ReferenceEquals(args.GameScope,scope), "Undo did not restore the original filtered game.");
            WatchLater.Remove(next);
            Check(WatchLater.Items.Count == 1 && WatchLater.Find(excluded) != null, "Removing one room also removed the second platform.");
            WatchLater.Clear();
            window.SetWindowMode(Microsoft.UI.Windowing.AppWindowPresenterKind.CompactOverlay);
            await Until(() => compact.Visibility == Microsoft.UI.Xaml.Visibility.Visible, "Mini mode lacked a room menu.");
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(compact)
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
            await Until(() => drawer.Visibility == Microsoft.UI.Xaml.Visibility.Visible && drawer.ActualWidth <= 307 && list.ActualHeight >= 60, "Mini room list was clipped.");
            window.SetWindowMode(Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
            window.Root.Content = null;
            await Task.Delay(150);
            // Simulate a local or pre-resolved URL completing before the frame is attached.
            var host = new Frame();
            host.Navigate(typeof(Views.LiveRoomPage), new Models.PageArgs { Site = site, Data = current, GameScope = scope });
            var delayed = (Views.LiveRoomPage)host.Content;
            await Task.Delay(350);
            window.Root.Content = host;
            var delayedVideo = (MediaPlayerElement)delayed.FindName("player");
            await Until(() => delayedVideo.MediaPlayer?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing,
                "A pre-resolved stream was lost when the video page joined the window after navigation.");
            File.AppendAllText(Path.Combine(AppPaths.EnsureDirectory(),"drawer-check.log"),"PASS delayed attachment starts playback\n");
            File.WriteAllText(Path.Combine(AppPaths.EnsureDirectory(), "return-check.log"), "PASS 1280 sidebar, dock, full screen, mini, 960 overlay, scope, failure, switch, queued cross-platform switch and undo with one playing player");
            Environment.ExitCode = 0;
        }
        finally { window.Root.Content = null; await Task.Delay(150); }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    internal sealed class FixtureSite : BiliBili, ILiveSite
    {
        internal int DetailCalls, QualityCalls, UrlCalls;
        internal string SiteName = "哔哩哔哩直播";
        internal string QualityLabel = "fixture";
        string ILiveSite.Name => SiteName;
        internal string[] GameRooms = Array.Empty<string>();
        internal bool FailGameRooms;
        internal readonly List<string> RequestedPartitions = new();
        internal string StreamUrl = "https://example.invalid/not-downloaded.flv";
        internal bool HoldNext, HoldNextQuality;
        internal Task<List<string>> PendingUrls;
        internal readonly TaskCompletionSource UrlStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource NextQualityStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource NextQualityCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseQuality = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource NextStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource NextCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public new Task<List<LiveCategory>> GetCategores(CancellationToken cancellationToken)
            => Task.FromResult(new List<LiveCategory> { new() { ID = "2", Children = new() { new() { ID = "0", ParentID = "2", Name = "Game" } } } });
        public new Task<LiveCategoryResult> GetCategoryRooms(LiveSubCategory category, int page, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedPartitions.Add(category.ID);
            if (category.ID != "0" && FailGameRooms) throw new InvalidOperationException("Isolated partition failure");
            var ids = category.ID == "0" ? new[] { "next-room" } : GameRooms;
            return Task.FromResult(new LiveCategoryResult { Rooms = ids.Select((id,i) => new LiveRoomItem { RoomID = id, IsLive = true, Online = i+1, UserName = id is "two" or "three" ? "shared" : id }).ToList() });
        }
        public new async Task<LiveRoomDetail> GetRoomDetail(object roomId, CancellationToken cancellationToken)
        {
            DetailCalls++;
            if (HoldNext && roomId.ToString() == "next-room")
            {
                NextStarted.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                catch (OperationCanceledException) { NextCanceled.TrySetResult(); throw; }
            }
            return new LiveRoomDetail { RoomID = roomId.ToString(), Title = "Isolated game live", UserName = "Fixture", Status = true };
        }
        public new async Task<List<LivePlayQuality>> GetPlayQuality(LiveRoomDetail detail, CancellationToken cancellationToken)
        {
            QualityCalls++;
            if (HoldNextQuality && detail.RoomID == "next-room")
            {
                using var canceled = cancellationToken.Register(() => NextQualityCanceled.TrySetResult());
                NextQualityStarted.TrySetResult();
                await ReleaseQuality.Task;
            }
            return new List<LivePlayQuality> { new() { Quality = QualityLabel } };
        }
        public new Task<List<string>> GetPlayUrls(LiveRoomDetail detail, LivePlayQuality quality, CancellationToken cancellationToken)
        { UrlCalls++; UrlStarted.TrySetResult(); return PendingUrls ?? Task.FromResult(new List<string> { StreamUrl }); }
    }
}
