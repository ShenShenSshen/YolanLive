using System;
using System.Collections.Generic;
using System.Linq;
using YolanLive.Core.Models;
using YolanLive.WinUI.Models;

namespace YolanLive.WinUI.Helper;

// Session only. Keep the room and partition IDs, never a page, media source or its full candidate list.
internal static class WatchLater
{
    internal sealed record Entry(LiveRoomItem Room, GamePlaybackScope Scope);
    private static readonly List<Entry> entries = new();
    internal static IReadOnlyList<Entry> Items => entries;
    internal static event Action Changed;
    internal static Entry Find(LiveRoomItem room) => entries.FirstOrDefault(e =>
        e.Room.Source.Name == room?.Source?.Name && e.Room.RoomID == room.RoomID);
    internal static bool Add(LiveRoomItem room, GamePlaybackScope scope = null)
    {
        if (room?.Source == null || string.IsNullOrWhiteSpace(room.RoomID) || room.IsLive == false || Find(room) != null) return false;
        entries.Add(new(room, scope == null ? null : new GamePlaybackScope(scope.GameName, scope.PlatformLabel, scope.Sources, Array.Empty<LiveRoomItem>())));
        Changed?.Invoke();
        return true;
    }
    internal static void Remove(LiveRoomItem room)
    {
        if (entries.Remove(Find(room))) Changed?.Invoke();
    }
    internal static void Clear() { entries.Clear(); Changed?.Invoke(); }
}
