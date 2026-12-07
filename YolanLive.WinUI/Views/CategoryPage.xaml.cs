using YolanLive.Core.Models;
using YolanLive.WinUI.Helper;
using YolanLive.WinUI.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Navigation;
using System.Linq;
namespace YolanLive.WinUI.Views;
public sealed partial class CategoryPage : Page
{
    readonly CategoryVM categoryVM = new(combined: true);
    public CategoryPage()
    {
        InitializeComponent();
        Unloaded += (_, _) => { GameFilterFlyout.Hide(); categoryVM.CancelPending(); };
        NavigationCacheMode = NavigationCacheMode.Enabled;
        categoryVM.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(CategoryVM.FilterText)) return;
            var query = categoryVM.FilterText;
            FilterMarker.Visibility = string.IsNullOrWhiteSpace(query) ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(CompactSearch, string.IsNullOrWhiteSpace(query)
                ? "筛选游戏或搜索直播" : "正在筛选游戏：" + query);
        };
        Loaded += (_, _) =>
        {
            if (!categoryVM.HasDirectory) _ = categoryVM.LoadAsync();
        };
    }

    private void GameFilterFlyout_Opened(object sender, object args) => CompactQuery.Focus(FocusState.Programmatic);

    private async void CompactQuery_Submitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        GameFilterFlyout.Hide();
        await PageDesign.SubmitSearchAsync(this, args.QueryText);
    }

    private void GamesGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.ItemContainer.ContextFlyout = null;
        // Preserve the URL binding when recycling. DecodedImage releases pixels on Unloaded.
        if (args.InRecycleQueue) return;
        if (args.Item is not LiveGameCategory game || game.Sources == null || game.Sources.Count == 0) return;
        var menu = new MenuFlyout();
        foreach (var site in MainVM.Sites.Where(site => game.Sources.Any(source => source.Site == site.LiveSite)))
        {
            var platformGame = BrowsePreferences.ForSite(site, game);
            var action = new MenuFlyoutItem();
            menu.Items.Add(action);
            menu.Opening += (_, _) =>
                action.Text = site.Label + "：" + (BrowsePreferences.IsPinned(site, platformGame) ? "取消固定" : "固定到首页");
            action.Click += (_, _) =>
            {
                if (!BrowsePreferences.TogglePin(site, platformGame)) Utils.ShowMessageToast("每个平台最多固定 6 个游戏，请先移除已有入口");
                if (args.ItemContainer.ContentTemplateRoot is FrameworkElement root) GameCard.Refresh(root);
            };
        }
        args.ItemContainer.ContextFlyout = menu;
    }
    private void GridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LiveGameCategory category) MessageCenter.NavigatePage(typeof(CategoryDetailPage), category);
    }
}
