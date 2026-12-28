using YolanLive.Core.Interface;
using YolanLive.Core.Models;

namespace YolanLive.WinUI.Models;

internal sealed class SearchRoomItem : LiveRoomItem
{
    private readonly bool showStatus;
    internal SearchRoomItem(LiveRoomItem room, ILiveSite site, bool showStatus = true)
    {
        this.showStatus = showStatus;
        Source = site;
        RoomID = room.RoomID;
        Title = room.Title;
        Cover = room.Cover;
        UserName = room.UserName;
        UserAvatar = room.UserAvatar;
        GameLabel = room.GameLabel;
        Online = room.Online;
        IsLive = room.IsLive;
    }
    internal string PlatformLabel => Source.Name.Replace("直播", "");
    internal string StatusLabel => showStatus && IsLive.HasValue ? IsLive.Value ? "直播中" : "未开播" : null;
}
