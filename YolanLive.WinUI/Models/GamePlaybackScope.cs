using System.Collections.Generic;
using System.Linq;
using YolanLive.Core.Models;

namespace YolanLive.WinUI.Models;

internal sealed class GamePlaybackScope
{
    internal GamePlaybackScope(string gameName, string platformLabel, IEnumerable<LiveGameSource> sources, IEnumerable<LiveRoomItem> rooms)
    {
        GameName = gameName;
        PlatformLabel = platformLabel;
        Sources = sources.ToArray();
        Rooms = Filter(rooms);
    }

    internal string GameName { get; }
    internal string PlatformLabel { get; }
    internal LiveGameSource[] Sources { get; }
    internal LiveRoomItem[] Rooms { get; }

    internal LiveRoomItem[] Filter(IEnumerable<LiveRoomItem> rooms) => rooms
        .Where(room => room.IsLive == true && !string.IsNullOrWhiteSpace(room.RoomID) &&
            Sources.Any(source => ReferenceEquals(source.Site, room.Source)))
        .DistinctBy(room => (room.Source, room.RoomID)).ToArray();
}
