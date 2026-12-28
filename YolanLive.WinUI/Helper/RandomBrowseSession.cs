using YolanLive.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YolanLive.WinUI.Helper;

internal sealed record RandomRoomChoice(LiveRoomItem Room, int Index, bool IsNew, RandomRoomSelection Prepared = null);

internal sealed class RandomBrowseSession
{
    private readonly List<LiveRoomItem> rooms;
    private readonly IReadOnlyList<LiveGameSource> gameScope;
    private readonly DiscoveryOptions options;
    private readonly HashSet<int> ignored = new();
    private readonly HashSet<(string,string)> skipped = new();
    private readonly object prefetchGate = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource prefetchOperation;
    private Task<RandomRoomSelection> prefetched;
    private RandomRoomSelection initialSelection;
    private int position;
    internal bool Ended { get; private set; }
    internal bool CanGoPrevious => !Ended && Enumerable.Range(0,position).Any(i => !ignored.Contains(i));

    internal void IgnoreCurrent()
    {
        if (Ended) return;
        CancelPrefetch();
        var current = rooms[position];
        if (!string.IsNullOrWhiteSpace(current.UserName)) skipped.Add((current.Source.Name,current.UserName));
        for (int i = 0; i < rooms.Count; i++)
            if (i == position || skipped.Contains((rooms[i].Source.Name,rooms[i].UserName))) ignored.Add(i);
    }

    internal RandomBrowseSession(LiveRoomItem first, RandomRoomSelection prepared = null, IReadOnlyList<LiveGameSource> gameScope = null, DiscoveryOptions options = null)
    {
        rooms = new() { first };
        initialSelection = prepared;
        this.gameScope = gameScope?.ToArray();
        this.options = options;
    }

    internal RandomRoomSelection TakeInitialSelection()
    { var selected = initialSelection; initialSelection = null; return selected; }

    // Called once playback is running; completed work is kept until consumed or navigation changes.
    internal Task PrefetchNextAsync()
    {
        lock (prefetchGate)
        {
            if (Ended || position != rooms.Count - 1 || rooms.Any(r => r.Source == null)) return Task.CompletedTask;
            if (prefetched != null) return prefetched;
            var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            operation.CancelAfter(TimeSpan.FromSeconds(60));
            prefetchOperation = operation;
            prefetched = PrepareNextAsync(operation, rooms.Select(r => r.Source.Name + ":" + r.RoomID).ToHashSet());
            return prefetched;
        }
    }
    private async Task<RandomRoomSelection> PrepareNextAsync(CancellationTokenSource operation, HashSet<string> excluded)
    {
        try { return await RandomLive.PickPreparedAsync(operation.Token, excluded, gameScope, options, skipped.ToHashSet()); }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { return null; }
        catch (Exception ex)
        {
            // Speculative failure must not disturb the room currently playing or change login state.
            LogHelper.Log("随便逛逛：下一间资料预取未完成（" + ex.GetType().Name + "）", LogType.ERROR, null);
            return null;
        }
        finally
        {
            lock (prefetchGate)
            {
                if (prefetchOperation == operation) prefetchOperation = null;
                operation.Dispose();
            }
        }
    }
    private void CancelPrefetch()
    {
        lock (prefetchGate)
        {
            var operation = prefetchOperation;
            prefetchOperation = null;
            prefetched = null;
            operation?.Cancel();
        }
    }
    internal async Task<RandomRoomChoice> FindAsync(bool forward, CancellationToken cancellation)
    {
        if (Ended) throw new OperationCanceledException(cancellation);
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        lookup.CancelAfter(TimeSpan.FromSeconds(60));
        var token = lookup.Token;
        try
        {
            if (!forward || position < rooms.Count - 1) CancelPrefetch();
            var step = forward ? 1 : -1;
            for (var index = position + step; index >= 0 && index < rooms.Count; index += step)
            {
                token.ThrowIfCancellationRequested();
                if (ignored.Contains(index)) continue;
                var room = rooms[index];
                RandomRoomSelection selected;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    selected = await RandomLive.PrepareAsync(room, timeout.Token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                { throw new InvalidOperationException(RequestErrorMessage.Describe(ex, room.Source.Name), ex); }
                token.ThrowIfCancellationRequested();
                if (selected != null) return new RandomRoomChoice(room, index, false, selected);
            }
            if (!forward) return null;
            Task<RandomRoomSelection> pending;
            lock (prefetchGate) pending = prefetched;
            var next = pending == null ? null : await pending.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (next != null && !next.IsFresh)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                next = await RandomLive.PrepareAsync(next.Room, timeout.Token);
            }
            next ??= await RandomLive.PickPreparedAsync(token, rooms.Select(r => r.Source.Name + ":" + r.RoomID).ToHashSet(), gameScope, options, skipped.ToHashSet());
            token.ThrowIfCancellationRequested();
            return next == null ? null : new RandomRoomChoice(next.Room, rooms.Count, true, next);
        }
        catch (OperationCanceledException) { CancelPrefetch(); throw; }
    }
    internal void Commit(RandomRoomChoice choice)
    {
        if (Ended) throw new InvalidOperationException("本轮随机浏览已结束");
        CancelPrefetch();
        if (choice.IsNew) rooms.Add(choice.Room);
        position = choice.Index;
    }
    internal void CommitManual(LiveRoomItem room)
    {
        var index = rooms.FindIndex(item => item.Source == room.Source && item.RoomID == room.RoomID);
        Commit(new RandomRoomChoice(room, index < 0 ? rooms.Count : index, index < 0));
    }

    internal void End()
    {
        lock (prefetchGate)
        {
            if (Ended) return;
            Ended = true;
            lifetime.Cancel();
            CancelPrefetch();
            lifetime.Dispose();
            initialSelection = null;
            rooms.Clear();
        }
    }
}
