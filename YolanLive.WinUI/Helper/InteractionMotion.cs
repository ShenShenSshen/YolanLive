using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using System;
using System.Numerics;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using YolanLive.Core.Models;
using Windows.UI.ViewManagement;

namespace YolanLive.WinUI.Helper;

// One-shot composition feedback; no timers or media preview instances.
public static class InteractionMotion
{
    public static readonly DependencyProperty RoomCardProperty = DependencyProperty.RegisterAttached(
        "RoomCard", typeof(bool), typeof(InteractionMotion), new PropertyMetadata(false, CardChanged));
    public static bool GetRoomCard(DependencyObject value) => (bool)value.GetValue(RoomCardProperty);
    public static void SetRoomCard(DependencyObject value, bool enabled) => value.SetValue(RoomCardProperty, enabled);
    private static void CardChanged(DependencyObject value, DependencyPropertyChangedEventArgs args)
    {
        if (value is not FrameworkElement root) return;
        root.Loaded -= CardLoaded; root.Unloaded -= CardUnloaded;
        if ((bool)args.NewValue) { root.Loaded += CardLoaded; root.Unloaded += CardUnloaded; }
        else CardUnloaded(root, null);
    }
    private static void CardLoaded(object sender, RoutedEventArgs args)
    {
        var root = (FrameworkElement)sender;
        root.PointerEntered -= Entered; root.PointerEntered += Entered;
        root.PointerExited -= Exited; root.PointerExited += Exited;
        root.PointerCanceled -= Exited; root.PointerCanceled += Exited;
        foreach (var name in new[] { "QuickFollow","QuickLater" })
        if (root.FindName(name) is Button follow)
        {
            follow.Click -= ToggleFollow;
            follow.Click += ToggleFollow;
            follow.GotFocus -= FollowFocused;
            follow.GotFocus += FollowFocused;
            follow.LostFocus -= FollowBlurred;
            follow.LostFocus += FollowBlurred;
            follow.Opacity = 0;
            follow.IsHitTestVisible = false;
        }
        if (root.FindName("RoomHover") is FrameworkElement overlay)
        {
            overlay.Opacity = 1;
            Reset(overlay, 0);
        }
    }
    private static void CardUnloaded(object sender, RoutedEventArgs args)
    {
        var root = (FrameworkElement)sender;
        root.PointerEntered -= Entered; root.PointerExited -= Exited; root.PointerCanceled -= Exited;
        foreach (var name in new[] { "QuickFollow","QuickLater" })
        if (root.FindName(name) is Button follow)
        {
            follow.Click -= ToggleFollow;
            follow.GotFocus -= FollowFocused;
            follow.LostFocus -= FollowBlurred;
        }
        if (root.FindName("RoomHover") is FrameworkElement overlay) Reset(overlay, 0);
    }
    private static void FollowFocused(object sender,RoutedEventArgs e) => ShowFollow((Button)sender, true);
    private static void FollowBlurred(object sender,RoutedEventArgs e) => ShowFollow((Button)sender, false);
    private static void ShowFollow(Button button,bool visible)
    {
        button.IsHitTestVisible = visible;
        button.Opacity = visible ? 1 : 0;
        if (!visible || button.DataContext is not LiveRoomItem room || room.Source == null) return;
        if (button.Name == "QuickLater")
        {
            var queued = WatchLater.Find(room) != null;
            var hint = queued ? "移出待看" : "加入待看";
            ((FontIcon)button.Content).Glyph = queued ? "\uE73E" : "\uE710";
            ToolTipService.SetToolTip(button,hint);
            AutomationProperties.SetName(button,hint+" "+room.UserName);
            return;
        }
        var active = DatabaseHelper.CheckFavorite(room.RoomID,room.Source.Name) != null;
        var label = active ? "取消关注" : "关注";
        ((FontIcon)button.Content).Glyph = active ? "\uEB52" : "\uEB51";
        ToolTipService.SetToolTip(button,label);
        AutomationProperties.SetName(button,label+" "+room.UserName);
    }
    private static void ToggleFollow(object sender,RoutedEventArgs args)
    {
        var button = (Button)sender;
        if (button.DataContext is not LiveRoomItem room || room.Source == null) return;
        if (button.Name == "QuickLater")
        {
            if (WatchLater.Find(room) != null) WatchLater.Remove(room);
            else
            {
                if (room.IsLive == false) { Utils.ShowMessageToast("该直播已结束"); return; }
                DependencyObject parent = button;
                while (parent != null && parent is not Views.CategoryDetailPage)
                    parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
                WatchLater.Add(room, (parent as Views.CategoryDetailPage)?.CaptureGameScope());
            }
            ShowFollow(button,true);
            return;
        }
        var id = DatabaseHelper.CheckFavorite(room.RoomID,room.Source.Name);
        if (id.HasValue) DatabaseHelper.DeleteFavorite(id.Value);
        else DatabaseHelper.AddFavorite(new() { RoomID = room.RoomID, SiteName = room.Source.Name, UserName = room.UserName ?? room.RoomID, Photo = room.UserAvatar ?? "" });
        ShowFollow(button,true);
        if (!id.HasValue && button.Content is FontIcon heart) Pulse(heart);
        MessageCenter.UpdateFavorite();
        Utils.ShowMessageToast(id.HasValue ? "已取消关注" : "已关注");
    }
    private static void Entered(object sender, PointerRoutedEventArgs args) => Hover((FrameworkElement)sender, 1);
    private static void Exited(object sender, PointerRoutedEventArgs args) => Hover((FrameworkElement)sender, 0);
    private static void Hover(FrameworkElement root, float target)
    {
        if (root.FindName("QuickLater") is Button later) ShowFollow(later,target > 0 || later.FocusState == FocusState.Keyboard);
        if (root.FindName("QuickFollow") is Button button) ShowFollow(button,target > 0 || button.FocusState == FocusState.Keyboard);
        if (root.FindName("RoomHover") is FrameworkElement overlay)
        {
            var visual = ElementCompositionPreview.GetElementVisual(overlay);
            Animate(overlay, visual.Opacity, target, 120);
        }
    }
    internal static void Slide(FrameworkElement element, float distance, int milliseconds)
    {
        if (!new UISettings().AnimationsEnabled || Math.Abs(distance) < 1) return;
        // Translation is independent of Offset, which belongs to WinUI layout.
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var move = visual.Compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new Vector3(distance, 0, 0));
        move.InsertKeyFrame(1, Vector3.Zero);
        move.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation("Translation", move);
    }

    internal static void Pulse(FrameworkElement icon)
    {
        if (!new UISettings().AnimationsEnabled) return;
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        visual.CenterPoint = new Vector3(visual.Size / 2, 0);
        var beat = visual.Compositor.CreateVector3KeyFrameAnimation();
        beat.InsertKeyFrame(0, Vector3.One);
        beat.InsertKeyFrame(.4f, new Vector3(1.16f, 1.16f, 1));
        beat.InsertKeyFrame(1, Vector3.One);
        beat.Duration = TimeSpan.FromMilliseconds(180);
        visual.StartAnimation("Scale", beat);
    }
    internal static void Reveal(FrameworkElement element, int milliseconds) => Animate(element, .65f, 1, milliseconds);
    internal static void Reset(FrameworkElement element, float opacity = 1)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity"); visual.Opacity = opacity;
    }
    private static void Animate(FrameworkElement element, float from, float to, int milliseconds)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity"); visual.Opacity = to;
        if (!new UISettings().AnimationsEnabled) return;
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, from); fade.InsertKeyFrame(1, to);
        fade.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation("Opacity", fade);
    }
}
