using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.IO;
using Windows.UI;

namespace Souvenir;

/// <summary>
/// Lightweight in-app folder browser. Unlike the shell FolderPicker, "select this folder"
/// is always enabled for the folder currently being viewed.
/// </summary>
internal static class FolderPickerDialog
{
    private static readonly SolidColorBrush IconBrush = new(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush LabelBrush = new(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush MutedBrush = new(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));

    public static async Task<string?> ShowAsync(XamlRoot xamlRoot, string? startPath)
    {
        string? current = NormalizeStart(startPath);

        var pathText = new TextBlock
        {
            Text = "此电脑",
            FontSize = 12.5,
            Foreground = LabelBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var upButton = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Colors.Transparent),
            Style = Application.Current.Resources["GhostButtonStyle"] as Style,
            Content = new FontIcon { Glyph = "\uE74A", FontSize = 13, Foreground = IconBrush },
            IsEnabled = false,
        };
        ToolTipService.SetToolTip(upButton, "上一级");
        AutomationProperties.SetName(upButton, "上一级");

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            MinHeight = 300,
            MaxHeight = 340,
            Padding = new Thickness(0, 4, 0, 4),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
        if (Application.Current.Resources["PlaylistItemStyle"] is Style itemStyle)
        {
            list.ItemContainerStyle = itemStyle;
        }

        var emptyText = new TextBlock
        {
            Text = "此文件夹下没有子文件夹",
            FontSize = 12,
            Foreground = MutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        var pathRow = new Grid { ColumnSpacing = 10 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.Children.Add(upButton);
        Grid.SetColumn(pathText, 1);
        pathRow.Children.Add(pathText);

        var content = new Grid { MinWidth = 460, RowSpacing = 12 };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var listArea = new Grid();
        listArea.Children.Add(list);
        listArea.Children.Add(emptyText);
        content.Children.Add(pathRow);
        Grid.SetRow(listArea, 1);
        content.Children.Add(listArea);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "选择音乐文件夹",
            Content = content,
            PrimaryButtonText = "选择此文件夹",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = current != null,
            RequestedTheme = ElementTheme.Dark,
        };

        DialogTheme.Apply(dialog);

        void Load()
        {
            list.Items.Clear();
            emptyText.Visibility = Visibility.Collapsed;

            if (current == null)
            {
                pathText.Text = "此电脑";
                upButton.IsEnabled = false;

                foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                {
                    string label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                        ? drive.Name.TrimEnd('\\')
                        : $"{drive.VolumeLabel} ({drive.Name.TrimEnd('\\')})";
                    list.Items.Add(CreateRow(label, drive.RootDirectory.FullName, "\uE7B8"));
                }
            }
            else
            {
                pathText.Text = current;
                upButton.IsEnabled = true;

                List<string> folders;
                try
                {
                    folders = Directory.EnumerateDirectories(current)
                        .Where(IsVisibleFolder)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                catch
                {
                    folders = new List<string>();
                    emptyText.Text = "无法访问此文件夹";
                    emptyText.Visibility = Visibility.Visible;
                }

                foreach (var folder in folders)
                {
                    list.Items.Add(CreateRow(Path.GetFileName(folder), folder, "\uE8B7"));
                }

                if (folders.Count == 0 && emptyText.Visibility != Visibility.Visible)
                {
                    emptyText.Text = "此文件夹下没有子文件夹，可直接选择此文件夹";
                    emptyText.Visibility = Visibility.Visible;
                }
            }

            dialog.IsPrimaryButtonEnabled = current != null;
        }

        void Enter(string? path)
        {
            current = path;
            Load();
            list.SelectedIndex = -1;
        }

        upButton.Click += (_, _) =>
        {
            if (current == null) return;
            var parent = Directory.GetParent(current);
            Enter(parent?.FullName);
        };

        list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is ListViewItem { Tag: string path })
            {
                Enter(path);
            }
        };

        Load();

        var result = await dialog.ShowAsync();
        return result == ContentDialogResult.Primary ? current : null;
    }

    private static bool IsVisibleFolder(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return (attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static ListViewItem CreateRow(string label, string path, string glyph)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Height = 40,
            VerticalAlignment = VerticalAlignment.Center,
        };

        row.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 14,
            Foreground = IconBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });

        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            Foreground = LabelBrush,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        return new ListViewItem { Content = row, Tag = path, Padding = new Thickness(10, 0, 10, 0) };
    }

    private static string? NormalizeStart(string? startPath)
    {
        if (!string.IsNullOrWhiteSpace(startPath) && Directory.Exists(startPath))
        {
            return startPath;
        }

        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (Directory.Exists(music)) return music;

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(profile) ? profile : null;
    }
}
