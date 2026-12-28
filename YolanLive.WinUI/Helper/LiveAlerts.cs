using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using YolanLive.WinUI.Models;
using YolanLive.WinUI.ViewModels;

namespace YolanLive.WinUI.Helper;

public static partial class DatabaseHelper
{
    internal static void SaveAlert(long id, bool enabled)
    {
        using var command = new SqliteCommand(enabled
            ? "INSERT OR IGNORE INTO AlertOptIn SELECT id FROM Favorite WHERE id=@id"
            : "DELETE FROM AlertOptIn WHERE favorite_id=@id", db);
        command.Parameters.AddWithValue("@id", id);
        if (command.ExecuteNonQuery() == 0 && enabled) throw new InvalidOperationException("请先关注主播");
    }
}

// UI-thread service. Only opted-in IDs survive restart. First observation establishes a baseline.
internal static class LiveAlerts
{
    internal sealed class State(FavoriteItem item)
    {
        internal readonly FavoriteItem Favorite = item;
        private bool? previous = item.ConfirmedLiveStatus;
        internal long LastCheck = item.ConfirmedLiveStatus.HasValue ? Environment.TickCount64 : -Interval;
        internal bool Update(bool? live)
        {
            if (!live.HasValue) return false;
            LastCheck = Environment.TickCount64;
            bool started = previous == false && live.Value;
            previous = live;
            return started;
        }
    }

    private const int Interval = 180000;
    private static readonly Dictionary<long, State> subscriptions = new();
    private static CancellationTokenSource loop;
    private static bool running;
    internal static bool Enabled(long id) => subscriptions.ContainsKey(id);

    internal static async void Start()
    {
        running = true;
        try
        {
            var saved = await DatabaseHelper.ReadFavorites(true);
            if (!running) return;
            foreach (var item in saved) subscriptions.TryAdd(item.ID, new State(item));
            EnsureRunning();
        }
        catch (Exception ex) { LogHelper.Log("读取开播提醒失败", LogType.ERROR, ex); }
    }

    internal static void Set(FavoriteItem item, bool enabled)
    {
        if (enabled == Enabled(item.ID)) return;
        DatabaseHelper.SaveAlert(item.ID, enabled);
        if (enabled)
        {
            subscriptions.Add(item.ID, new State(item));
            EnsureRunning();
        }
        else Remove(item.ID);
        item.RefreshAlert();
    }

    internal static void Remove(long id)
    {
        subscriptions.Remove(id);
        if (subscriptions.Count == 0) Cancel();
    }

    internal static void Clear()
    {
        subscriptions.Clear();
        Cancel();
    }

    internal static void Shutdown() { running = false; Clear(); }
    private static void Cancel() { var pending = loop; loop = null; pending?.Cancel(); }

    internal static void Observe(FavoriteItem item, bool? live)
    {
        if (subscriptions.TryGetValue(item.ID, out var state) && state.Update(live))
            Utils.ShowMessageToast($"{item.UserName} 在{item.SiteName}开播了", 6);
    }

    private static async void EnsureRunning()
    {
        if (loop != null || !running || subscriptions.Count == 0) return;
        using var cancellation = new CancellationTokenSource();
        loop = cancellation;
        var token = cancellation.Token;
        try
        {
            while (true)
            {
                foreach (var state in subscriptions.Values.ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    var item = state.Favorite;
                    if (Environment.TickCount64 - state.LastCheck < Interval ||
                        subscriptions.GetValueOrDefault(item.ID) != state) continue;
                    var site = MainVM.Sites.FirstOrDefault(s => s.Name == item.SiteName)?.LiveSite;
                    if (site == null) continue;
                    var started = state.LastCheck;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    try
                    {
                        var live = await site.GetLiveStatus(item.RoomID, timeout.Token).WaitAsync(timeout.Token);
                        if (!token.IsCancellationRequested && state.LastCheck == started && subscriptions.GetValueOrDefault(item.ID) == state)
                            Observe(item, live);
                    }
                    catch (Exception) when (!token.IsCancellationRequested) { /* Unknown status leaves the last confirmed state intact. */ }
                    await Task.Delay(1000, token);
                }
                await Task.Delay(Interval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { LogHelper.Log("开播提醒检查中断", LogType.ERROR, ex); }
        finally { if (loop == cancellation) loop = null; }
    }
}
