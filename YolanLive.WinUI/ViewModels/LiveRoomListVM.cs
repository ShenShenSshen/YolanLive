using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YolanLive.WinUI.ViewModels;
public abstract class LiveRoomListVM : BaseViewModel
{
    private const int MaxCachedRooms = 300;
    public ObservableCollection<LiveRoomItem> Items { get; } = new();
    private List<LiveGameSource> sources;
    private readonly Dictionary<LiveGameSource, int> pages = new();
    private readonly HashSet<LiveGameSource> finished = new();
    private int generation;
    private CancellationTokenSource requests = new();
    private bool checkingStatus;
    public bool HasLoaded { get; private set; }
    private string emptyMessage = "暂无已开播的直播";
    public string EmptyMessage { get => emptyMessage; private set { emptyMessage = value; DoPropertyChanged(nameof(EmptyMessage)); } }
    protected virtual bool LiveOnly => true;
    protected virtual string NoRoomsMessage => LiveOnly ? "当前没有已开播的直播" : "没有找到相关直播";
    protected virtual LiveRoomItem DisplayRoom(LiveRoomItem room) => room;
    protected virtual string PlatformName => "直播平台";
    protected abstract Task<List<LiveGameSource>> GetSourcesAsync(CancellationToken cancellationToken);
    protected virtual Task<LiveCategoryResult> FetchAsync(LiveGameSource source, int page, CancellationToken cancellationToken) => source.Site.GetCategoryRooms(source.Category, page, cancellationToken);
    public Task LoadAsync() => LoadCoreAsync(false);
    public virtual async Task RefreshAsync()
    {
        if (Loading) return;
        foreach (var site in MainVM.Sites.Select(s => s.LiveSite).OfType<YolanLive.Core.Douyin>()) site.ClearLiveStatusCache();
        CancelPending();
        await LoadCoreAsync(true);
    }
    private async Task LoadCoreAsync(bool replace)
    {
        if (Loading || (!replace && Items.Count >= MaxCachedRooms)) return;
        var current = generation;
        var cancellation = requests.Token;
        IsEmpty = Items.Count == 0;
        CanRetry = false;
        StatusMessage = Items.Count > 0 ? replace ? "正在刷新…" : "正在加载更多…" : "";
        Loading = true;
        try
        {
            var activeSources = replace ? null : sources;
            if (activeSources == null)
            {
                var loaded = await GetSourcesAsync(cancellation);
                if (current != generation) return;
                activeSources = loaded;
                if (!replace) sources = loaded;
            }
            if (current != generation) return;
            if (replace)
            {
                sources = activeSources;
                pages.Clear();
                finished.Clear();
            }

            var pending = activeSources.Where(source => !finished.Contains(source))
                .GroupBy(source => source.Site)
                .Select(platform => Task.WhenAll(platform.Select(source => FetchBatchAsync(
                    source, pages.GetValueOrDefault(source, 1), cancellation)))).ToList();
            var activePlatforms = activeSources.Select(source => source.Site.Name).ToHashSet();
            var previous = replace ? Items.Where(room => activePlatforms.Contains(room.Source.Name)).ToList() : new List<LiveRoomItem>();
            if (replace && pending.Count == 0) Items.Clear();
            var fresh = new List<LiveRoomItem>();
            var keys = (replace ? Enumerable.Empty<LiveRoomItem>() : Items).Select(RoomKey).ToHashSet();
            var failedPlatforms = new List<string>();
            string failureMessage = null;

            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(cancellation);
                pending.Remove(completed);
                var batches = await completed;
                if (current != generation) return;

                var platform = batches[0].Source.Site;
                var available = new List<LiveRoomItem>();
                var stopped = new HashSet<string>();
                Exception error = null;
                var hasUnknown = false;
                foreach (var batch in batches)
                {
                    if (batch.Result == null || !batch.Result.HasMore) finished.Add(batch.Source);
                    error ??= batch.Error ?? batch.Result?.Error;
                    if (batch.Result == null) continue;
                    pages[batch.Source] = batch.Page + 1;
                    foreach (var room in batch.Result.Rooms)
                    {
                        if (LiveOnly && room.IsLive != true)
                        {
                            if (room.IsLive == false) stopped.Add(room.RoomID);
                            else hasUnknown = true;
                            continue;
                        }
                        room.Source = platform;
                        available.Add(DisplayRoom(room));
                    }
                }

                var failed = error != null || (available.Count == 0 && hasUnknown);
                if (failed)
                {
                    failedPlatforms.Add(platform.Name);
                    failureMessage ??= error != null ? RequestErrorMessage.Report(error, platform.Name)
                        : "部分开播状态查询失败，请稍后重试";
                }

                if (replace)
                {
                    previous.RemoveAll(room => room.Source.Name == platform.Name && (!failed || stopped.Contains(room.RoomID)));
                    foreach (var room in available.OrderByDescending(room => room.Online))
                        if (fresh.Count < MaxCachedRooms && keys.Add(RoomKey(room))) fresh.Add(room);
                    ListProjection.Sync(Items, fresh.Concat(previous.Where(room => !keys.Contains(RoomKey(room)))).Take(MaxCachedRooms));
                }
                else
                {
                    foreach (var room in available.OrderByDescending(room => room.Online))
                        if (Items.Count < MaxCachedRooms && keys.Add(RoomKey(room))) Items.Add(room);
                }
                IsEmpty = Items.Count == 0;
            }

            CanRetry = failedPlatforms.Count > 0;
            EmptyMessage = failureMessage ?? NoRoomsMessage;
            StatusMessage = failedPlatforms.Count > 0 && Items.Count > 0
                ? (replace && previous.Count > 0 ? "部分平台刷新失败，保留上次内容。" : "部分平台暂未加载。")
                    + string.Join("、", failedPlatforms) + "：" + failureMessage
                : "";
            CanLoadMore = Items.Count < MaxCachedRooms && sources.Any(source => !finished.Contains(source));
            if (Items.Count >= MaxCachedRooms)
                Utils.ShowMessageToast("已加载 300 个直播间，可刷新列表或缩小分类、搜索范围");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (current == generation)
            {
                CanLoadMore = false;
                EmptyMessage = RequestErrorMessage.Report(ex, PlatformName); CanRetry = true;
                StatusMessage = Items.Count > 0 ? "加载失败，保留上次内容。" + EmptyMessage : "";
                LogHelper.Log("直播列表读取失败", LogType.ERROR, ex);
            }
        }
        finally
        {
            if (current == generation) { IsEmpty = Items.Count == 0; Loading = false; HasLoaded = true; }
        }
    }
    private static (string Platform, string Id) RoomKey(LiveRoomItem room) => (room.Source.Name, room.RoomID);

    private async Task<(LiveGameSource Source, int Page, LiveCategoryResult Result, Exception Error)> FetchBatchAsync(
        LiveGameSource source, int page, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var result = await FetchAsync(source, page, timeout.Token).WaitAsync(timeout.Token);
            return (source, page, result, result == null ? new InvalidOperationException("直播列表为空响应") : null);
        }
        catch (Exception error)
        {
            if (!cancellation.IsCancellationRequested) LogHelper.Log(source.Site.Name + "直播列表读取失败", LogType.ERROR, error);
            return (source, page, null, error);
        }
    }

    public async Task HideStoppedAsync()
    {
        if (!LiveOnly || checkingStatus || Loading) return;
        checkingStatus = true;
        var current = generation;
        var cancellation = requests.Token;
        try
        {
            using var limit = new SemaphoreSlim(4);
            var checks = await Task.WhenAll(Items.ToArray().Select(async room =>
            {
                await limit.WaitAsync(cancellation);
                if (current != generation) { limit.Release(); return (room, live: (bool?)true, error: (Exception)null); }
                try { using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation); timeout.CancelAfter(TimeSpan.FromSeconds(10)); return (room, live: (bool?)await room.Source.GetLiveStatus(room.RoomID, timeout.Token), error: (Exception)null); }
                catch (Exception ex) when (!cancellation.IsCancellationRequested) { return (room, live: (bool?)null, error: ex); }
                finally { limit.Release(); }
            }));
            if (current != generation) return;
            foreach (var check in checks.Where(c => c.live == false)) Items.Remove(check.room);
            if (checks.Length > 0)
            {
                var failed = checks.FirstOrDefault(c => c.error != null);
                EmptyMessage = failed.error != null ? RequestErrorMessage.Report(failed.error, failed.room.Source.Name) : "当前没有已开播的直播";
            }
            IsEmpty = Items.Count == 0;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { checkingStatus = false; }
    }
    public void Reset()
    {
        CancelPending();
        sources = null;
        pages.Clear();
        finished.Clear();
        Items.Clear();
        CanLoadMore = false;
        IsEmpty = false;
        HasLoaded = false;
        CanRetry = false; StatusMessage = "";
    }
    public void CancelPending() { generation++; requests.Cancel(); requests.Dispose(); requests = new(); if (Loading) StatusMessage = ""; Loading = false; }
    public override async void Refresh() => await RefreshAsync();
    public override async void LoadMore() { if (CanLoadMore) await LoadAsync(); }
}
