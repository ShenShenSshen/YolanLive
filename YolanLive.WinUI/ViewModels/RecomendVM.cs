using YolanLive.Core.Helper;
using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
namespace YolanLive.WinUI.ViewModels;
public class RecomendVM : LiveRoomListVM
{
    public bool Discover { get; set; }
    protected override LiveRoomItem DisplayRoom(LiveRoomItem room) => new Models.SearchRoomItem(room, room.Source, false);
    protected override async Task<LiveCategoryResult> FetchAsync(LiveGameSource source, int page, CancellationToken cancellationToken)
    {
        var result = await base.FetchAsync(source,page,cancellationToken);
        if (Discover && result?.Rooms != null && source.Category.ID != "0")
            foreach (var room in result.Rooms) room.GameLabel = source.Category.Name;
        return result;
    }
    protected override string PlatformName => MainVM.BrowseSite.Name;
    protected override async Task<List<LiveGameSource>> GetSourcesAsync(CancellationToken cancellationToken) =>
        Discover ? await LocalGames.DiscoverAsync(cancellationToken) :
        GameBrowse.OverviewSources(await GameCatalog.LoadAsync(MainVM.BrowseSite.LiveSite, cancellationToken));
    public override Task RefreshAsync()
    {
        if (Loading) return Task.CompletedTask;
        GameCatalog.Invalidate(MainVM.BrowseSite.LiveSite);
        return base.RefreshAsync();
    }
}
