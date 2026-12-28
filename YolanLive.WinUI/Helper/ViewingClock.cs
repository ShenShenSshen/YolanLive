using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;

namespace YolanLive.WinUI.Helper;

internal sealed record ViewingTotal(string Site, string Game, long Milliseconds);

public static partial class DatabaseHelper
{
    internal static void RecordDuration(long id, string game, long milliseconds)
    {
        // The history entry may have been deleted in another window during playback.
        using var command = new SqliteCommand(@"INSERT INTO WatchDuration
            SELECT id, @game, @ms FROM History WHERE id=@id
            ON CONFLICT(history_id,game_name) DO UPDATE SET elapsed_ms=elapsed_ms+excluded.elapsed_ms", db);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@game", game);
        command.Parameters.AddWithValue("@ms", milliseconds);
        command.ExecuteNonQuery();
    }

    internal static List<ViewingTotal> ReadDurations()
    {
        using var cmd = new SqliteCommand(@"SELECT h.site_name, d.game_name, SUM(d.elapsed_ms)
            FROM WatchDuration d JOIN History h ON h.id=d.history_id GROUP BY h.site_name, d.game_name", db);
        using var reader = cmd.ExecuteReader();
        var rows = new List<ViewingTotal>();
        while (reader.Read()) rows.Add(new(reader.GetString(0),reader.GetString(1),reader.GetInt64(2)));
        return rows;
    }
}

// One per player, on the shared UI thread. No periodic writes or wall-clock adjustments.
internal sealed class ViewingClock
{
    private static readonly HashSet<ViewingClock> active = new();
    private long id, started;
    private string game;
    internal void Begin(string roomId, string platform, string gameName)
    {
        if (active.Contains(this) || string.IsNullOrEmpty(roomId) || string.IsNullOrEmpty(platform)) return;
        if (DatabaseHelper.CheckHistory(roomId,platform) is not long history) return;
        id = history;
        game = gameName ?? "";
        started = Environment.TickCount64;
        active.Add(this);
    }

    internal void End()
    {
        if (active.Remove(this)) Commit();
    }
    private void Commit()
    {
        var now = Environment.TickCount64;
        if (now <= started) return;
        try { DatabaseHelper.RecordDuration(id,game,now-started); }
        catch (SqliteException ex) { LogHelper.Log("更新观看统计失败", LogType.ERROR, ex); }
        started = now;
    }

    internal static List<ViewingTotal> Report()
    {
        foreach (var clock in active) clock.Commit();
        return DatabaseHelper.ReadDurations();
    }
    internal static string Format(long ms) => ms switch
    {
        < 1000 => ms == 0 ? "0 分钟" : "不足 1 秒",
        < 60000 => $"{ms/1000} 秒",
        < 3600000 => $"{ms/60000} 分钟",
        _ => $"{ms/3600000} 小时 {ms/60000%60} 分钟"
    };
}
