using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Windows.Storage.Pickers;
using YolanLive.WinUI.Helper;

namespace YolanLive.WinUI.Views;

public sealed partial class SettingsPage
{
    private async void EditKeys_Click(object sender, RoutedEventArgs args)
    {
        var keys = PlayerKeys.Read();
        var panel = new StackPanel { Spacing = 8, MinWidth = 240 };
        var boxes = new List<ComboBox>();
        for (int i = 0; i < keys.Length; i++)
        {
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = PlayerKeys.Labels[i], VerticalAlignment = VerticalAlignment.Center,
                Style = (Style)App.Current.Resources["BodyTextStyle"] });
            var box = new ComboBox { ItemsSource = PlayerKeys.Choices, SelectedItem = keys[i], MinWidth = 132, CornerRadius = new(10) };
            Grid.SetColumn(box,1);
            AutomationProperties.SetName(box,PlayerKeys.Labels[i]);
            boxes.Add(box);
            row.Children.Add(box);
            panel.Children.Add(row);
        }
        var hint = new TextBlock { Style = (Style)App.Current.Resources["SecondaryTextStyle"], TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(hint);
        var reset = new Button { Content = "恢复默认按键", Style = (Style)App.Current.Resources["PageActionButtonStyle"] };
        reset.Click += (_,_) => { for (int i = 0; i < boxes.Count; i++) boxes[i].SelectedItem = PlayerKeys.Defaults[i]; };
        panel.Children.Add(reset);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "播放快捷键", PrimaryButtonText = "保存", CloseButtonText = "取消",
            Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(140,XamlRoot.Size.Height-225) } };
        string[] Selection() => boxes.Select(box => box.SelectedItem as string).ToArray();
        void Update()
        {
            dialog.IsPrimaryButtonEnabled = PlayerKeys.Valid(Selection());
            hint.Text = dialog.IsPrimaryButtonEnabled ? "换房适用于随便逛逛和同游戏直播。F11 仍可切换全屏。" : "每项操作需使用不同按键";
        }
        foreach (var box in boxes) box.SelectionChanged += (_,_) => Update();
        Update();
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            PlayerKeys.Save(Selection());
            Utils.ShowMessageToast("快捷键已生效");
        }
    }

    private async void ExportSettings_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var bytes = await LocalBackup.ExportAsync();
            var picker = new FileSavePicker { SuggestedFileName = $"YolanLive-{DateTime.Now:yyyyMMdd}", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add("游岚本地备份", new[] { ".json" });
            Utils.InitializeWithWindow(picker);
            var file = await picker.PickSaveFileAsync();
            if (file == null) return;
            if (!file.Path.EndsWith(".json",StringComparison.OrdinalIgnoreCase) ||
                Path.GetFullPath(file.Path).StartsWith(Path.GetFullPath(AppPaths.DataDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                Utils.ShowMessageToast("请在应用数据目录外保存 JSON 文件");
                return;
            }
            await Windows.Storage.FileIO.WriteBytesAsync(file, bytes);
            Utils.ShowMessageToast("已导出偏好、关注和常看游戏");
        }
        catch (Exception) { Utils.ShowMessageToast("备份未导出，请检查保存位置及本地数据"); }
    }

    private async void ImportSettings_Click(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".json");
            Utils.InitializeWithWindow(picker);
            var file = await picker.PickSingleFileAsync();
            if (file == null || !IsLoaded) return;
            LocalBackup.Data data;
            using (var input = await file.OpenStreamForReadAsync())
            {
                if (input.Length is 0 or > LocalBackup.MaxBytes) throw new InvalidDataException();
                var bytes = new byte[(int)input.Length];
                await input.ReadExactlyAsync(bytes);
                data = LocalBackup.Parse(bytes);
            }
            if (!IsLoaded) return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "导入游岚备份", PrimaryButtonText = "合并并应用", CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
                Content = $"将替换当前偏好与快捷键，合并 {data.Favorites.Length} 个关注和 {data.Platforms.Sum(p => p.Games.Length)} 个常看游戏。\n\n已有关注和常看游戏优先保留，每个平台最多固定 6 个。登录信息、历史和开播提醒不变。"
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !IsLoaded) return;
            var result = LocalBackup.Apply(data);
            cbWindowSize.SelectedItem = data.Size;
            cbTheme.SelectedIndex = data.Theme;
            cbPaneDisplayMode.SelectedIndex = data.Navigation;
            swMouseClosePage.IsOn = data.MouseBack;
            cbDecoder.SelectedIndex = data.Decoder;
            swNewWindow.IsOn = data.NewWindow;
            MessageCenter.UpdateFavorite();
            string skipped = result.Skipped == 0 ? "" : $"，已满跳过 {result.Skipped} 个";
            Utils.ShowMessageToast($"已新增 {result.Follows} 个关注、{result.Games} 个游戏{skipped}。重启后全部生效", 6);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        { Utils.ShowMessageToast("备份格式或内容不受支持，未导入"); }
        catch (Exception) { Utils.ShowMessageToast("未能完成导入，请检查文件与存储权限"); }
    }
}
