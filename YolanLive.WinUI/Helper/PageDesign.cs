using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Windowing;
using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.ViewManagement;

namespace YolanLive.WinUI.Helper;

// Shared browsing insets and native integrated headers; player chrome is separate.
public static class PageDesign
{
    public static readonly DependencyProperty SearchProperty = DependencyProperty.RegisterAttached(
        "Search", typeof(bool), typeof(PageDesign), new PropertyMetadata(false, OnSearchChanged));
    public static bool GetSearch(DependencyObject value) => (bool)value.GetValue(SearchProperty);
    public static void SetSearch(DependencyObject value, bool enabled) => value.SetValue(SearchProperty, enabled);
    private static void OnSearchChanged(DependencyObject value, DependencyPropertyChangedEventArgs change)
    {
        if (value is not AutoSuggestBox search) return;
        BrowseSearch.Detach(search);
        if ((bool)change.NewValue) BrowseSearch.Setup(search);
    }

    internal static Task SubmitSearchAsync(DependencyObject source, string query)
        => GetShell(source)?.SubmitSearchAsync(query) ?? Task.CompletedTask;
    public static readonly DependencyProperty CompactSearchProperty = DependencyProperty.RegisterAttached(
        "CompactSearch", typeof(bool), typeof(PageDesign), new PropertyMetadata(false, OnCompactSearchChanged));
    public static bool GetCompactSearch(DependencyObject value) => (bool)value.GetValue(CompactSearchProperty);
    public static void SetCompactSearch(DependencyObject value, bool enabled) => value.SetValue(CompactSearchProperty, enabled);
    private static void OnCompactSearchChanged(DependencyObject value, DependencyPropertyChangedEventArgs args)
    {
        if (value is not Button button) return;
        button.Click -= CompactSearchClicked;
        if ((bool)args.NewValue) button.Click += CompactSearchClicked;
    }
    private static void CompactSearchClicked(object sender, RoutedEventArgs args) => OpenSearch((Button)sender);
    internal static void OpenSearch(Button button)
    {
        if (button == null) return;
        if (GetPage(button) is Views.CategoryPage)
        {
            button.Flyout?.ShowAt(button);
            return;
        }
        var shell = GetShell(button);
        var local = shell?.ActivePage is Views.FavoritePage or Views.HistoryPage;
        var header = shell?.ActivePage?.FindName("HeaderSearch") as AutoSuggestBox;
        if (button.Flyout == null)
        {
            var input = new AutoSuggestBox { Width = 280, PlaceholderText = "全平台搜索或粘贴链接", QueryIcon = new SymbolIcon(Symbol.Find), Style = (Style)App.Current.Resources["BrowseSearchStyle"] };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input, "全平台搜索或直播链接");
            input.Tag = button;
            if (local && header != null)
            {
                input.PlaceholderText = header.PlaceholderText;
                input.TextChanged += (_, _) => { if (input.Text != header.Text) header.Text = input.Text; };
            }
            BrowseSearch.Setup(input);
            var flyout = new Flyout { Content = input, Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
            flyout.Opened += (_, _) => input.Focus(FocusState.Programmatic);
            button.Flyout = flyout;
        }
        ((AutoSuggestBox)((Flyout)button.Flyout).Content).Text = local ? header?.Text ?? "" : shell?.GlobalSearchText ?? "";
        button.Flyout.ShowAt(button);
    }
    public static readonly DependencyProperty InsetsProperty = DependencyProperty.RegisterAttached(
        "Insets", typeof(bool), typeof(PageDesign), new PropertyMetadata(false, OnInsetsChanged));
    public static bool GetInsets(DependencyObject value) => (bool)value.GetValue(InsetsProperty);
    public static void SetInsets(DependencyObject value, bool enabled) => value.SetValue(InsetsProperty, enabled);
    private static void OnInsetsChanged(DependencyObject value, DependencyPropertyChangedEventArgs change)
    {
        if (value is not Grid root) return;
        root.Loaded -= Loaded; root.Unloaded -= Unloaded; root.SizeChanged -= SizeChanged;
        if (!(bool)change.NewValue) return;
        root.Loaded += Loaded; root.Unloaded += Unloaded; root.SizeChanged += SizeChanged;
        ApplyInset(root);
    }
    private static Page GetPage(DependencyObject child)
    {
        for (var current = child; current != null; current = VisualTreeHelper.GetParent(current))
            if (current is Page page) return page;
        return null;
    }
    private static bool UsesMergedHeader(Page page)
    {
        for (DependencyObject current = page; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is MainPage shell && shell.IsTopNavigation) return false;
            if (current is BaseFramePage) return true;
        }
        return false;
    }
    internal static MainPage GetShell(DependencyObject child)
    {
        for (var current = child; current != null; current = VisualTreeHelper.GetParent(current))
            if (current is MainPage shell) return shell;
        return null;
    }
    private static void ApplyInset(Grid root)
    {
        var inset = root.ActualWidth < 640 ? 16 : 24;
        var merged = UsesMergedHeader(GetPage(root));
        root.Padding = new Thickness(inset, merged ? 0 : inset, inset, inset);
        if (root.FindName("SettingsCards") is FrameworkElement settings && root.FindName("PageTitle") is TextBlock title)
            title.Margin = new Thickness(Math.Max(0, (root.ActualWidth - 2 * inset - settings.MaxWidth) / 2), 0, 0, 0);
        if (root.FindName("BrowserTitleBar") is TitleBar bar)
        {
            bar.Margin = new Thickness(0, bar.Margin.Top, merged ? -inset : 0, bar.Margin.Bottom);
            UpdatePlatformLayout(root, bar);
        }
    }
    private static void UpdatePlatformLayout(Grid root, TitleBar bar)
    {
        if (root.FindName("BrowseHeader") is Grid plainHeader &&
            root.FindName("HeaderSearch") is AutoSuggestBox plainSearch &&
            root.FindName("HeaderActions") is StackPanel actions)
        {
            var owner = App.GetWindowFor(root);
            var inset = owner?.AppWindow.TitleBar.RightInset / (root.XamlRoot?.RasterizationScale ?? 1) ?? 138;
            var drag = (double)App.Current.Resources["TitleBarMinDragRegionWidth"];
            var innerWidth = Math.Max(0, bar.ActualWidth - inset - drag - 8);
            var manage = root.FindName("ManageFavorites") as Button;
            if (manage != null)
            {
                var direct = innerWidth >= 348;
                manage.Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
                ((MenuFlyoutItem)root.FindName("ManageFavoritesOverflow")).Visibility = direct ? Visibility.Collapsed : Visibility.Visible;
            }
            // Loading may hide a button; reserve its slot to keep the search position stable.
            var actionItems = actions.Children.OfType<FrameworkElement>().Where(c => c != manage || manage.Visibility == Visibility.Visible).ToArray();
            var actionWidth = actionItems.Sum(c => c.Width) + Math.Max(0, actionItems.Length - 1) * actions.Spacing;
            var availableWidth = innerWidth - actionWidth - 3 * plainHeader.ColumnSpacing - 112;
            var plainShell = GetShell(root);
            var show = availableWidth >= 180 && plainShell?.IsTopNavigation != true;
            plainSearch.Width = Math.Clamp(availableWidth, 180, 320);
            plainSearch.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            var compactSearch = root.FindName("CompactSearch") as Button;
            if (compactSearch != null) compactSearch.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (root.FindName("PageTitle") is TextBlock title) title.MaxWidth = show ? 112 : Math.Max(32, innerWidth - actionWidth - 36 - 3 * plainHeader.ColumnSpacing);
            if (root.IsLoaded && plainShell?.ActivePage == GetPage(root))
                plainShell.SetHeaderSearch(plainSearch, compactSearch, plainShell.ActivePage is Views.CategoryPage or Views.HistoryPage or Views.FavoritePage);
            return;
        }
    }
    private static void HeaderSizeChanged(object sender, SizeChangedEventArgs args)
    {
        for (DependencyObject current = (TitleBar)sender; current != null; current = VisualTreeHelper.GetParent(current))
            if (current is Grid root && GetInsets(root))
            {
                UpdatePlatformLayout(root, (TitleBar)sender);
                break;
            }
    }
    internal static void ActivateHeader(Page page)
    {
        if (page?.Content is not Grid root || root.FindName("BrowserTitleBar") is not TitleBar bar || !UsesMergedHeader(page)) return;
        ApplyInset(root);
        var window = App.GetWindowFor(page);
        if (window == null) return;
        bar.IsBackButtonVisible = page is Views.SearchPage or Views.CategoryDetailPage;
        bar.IsBackButtonEnabled = page.Frame?.CanGoBack == true;
        bar.BackRequested -= BackRequested;
        bar.BackRequested += BackRequested;
        window.AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        bar.AutoRefreshDragRegions = true;
        window.SetTitleBar(bar);
        bar.RecomputeDragRegions();
    }
    internal static void DeactivateHeader(Page page)
    {
        if (page?.Content is Grid root && root.FindName("BrowserTitleBar") is TitleBar bar)
        {
            bar.AutoRefreshDragRegions = false;
            if (root.FindName("HeaderSearch") is AutoSuggestBox search) GetShell(root)?.ClearHeaderSearch(search);
        }
    }
    private static void BackRequested(TitleBar sender, object args)
    {
        var page = GetPage(sender);
        if (page?.Frame?.CanGoBack == true) page.Frame.GoBack();
    }
    private static void SizeChanged(object sender, SizeChangedEventArgs args) => ApplyInset((Grid)sender);
    private static readonly DependencyProperty HasEnteredProperty = DependencyProperty.RegisterAttached(
        "HasEntered", typeof(bool), typeof(PageDesign), new PropertyMetadata(false));
    private static void Loaded(object sender, RoutedEventArgs args)
    {
        var root = (Grid)sender; ApplyInset(root);
        if (root.FindName("BrowserTitleBar") is TitleBar bar)
        {
            bar.SizeChanged -= HeaderSizeChanged; bar.SizeChanged += HeaderSizeChanged;
        }
        ActivateHeader(GetPage(root));
        // Cached navigation restores content directly instead of replaying entry.
        if ((bool)root.GetValue(HasEnteredProperty)) return;
        root.SetValue(HasEnteredProperty, true);
        // Keep native header/search stable while page content enters.
        foreach (var child in root.Children)
            if (child is FrameworkElement content && Grid.GetRow(content) > 0)
                InteractionMotion.Reveal(content, 150);
    }
    private static void Unloaded(object sender, RoutedEventArgs args)
    {
        if (((Grid)sender).FindName("BrowserTitleBar") is TitleBar bar)
        { bar.AutoRefreshDragRegions = false; bar.BackRequested -= BackRequested; bar.SizeChanged -= HeaderSizeChanged; }
        if (((Grid)sender).FindName("HeaderSearch") is AutoSuggestBox search) GetShell((Grid)sender)?.ClearHeaderSearch(search);
        foreach (var child in ((Grid)sender).Children)
            if (child is FrameworkElement content && Grid.GetRow(content) > 0)
                InteractionMotion.Reset(content);
    }
}
