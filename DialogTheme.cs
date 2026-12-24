using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Souvenir;

/// <summary>Applies the player's monochrome look to ContentDialogs.</summary>
internal static class DialogTheme
{
    public static void Apply(ContentDialog dialog)
    {
        dialog.RequestedTheme = ElementTheme.Dark;

        if (Application.Current.Resources["DialogPrimaryButtonStyle"] is Style primary)
        {
            dialog.PrimaryButtonStyle = primary;
        }

        if (Application.Current.Resources["DialogSecondaryButtonStyle"] is Style secondary)
        {
            dialog.CloseButtonStyle = secondary;
            dialog.SecondaryButtonStyle = secondary;
        }

        dialog.Resources["ContentDialogBackground"] = new SolidColorBrush(Color.FromArgb(0xFF, 0x14, 0x14, 0x17));
        dialog.Resources["AccentButtonBackground"] = new SolidColorBrush(Colors.White);
        dialog.Resources["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(0xFF, 0xEC, 0xEC, 0xEC));
        dialog.Resources["AccentButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(0xFF, 0xD9, 0xD9, 0xD9));
        dialog.Resources["AccentButtonForeground"] = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x0B, 0x0D));
        dialog.Resources["AccentButtonForegroundPointerOver"] = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x0B, 0x0D));
        dialog.Resources["AccentButtonForegroundPressed"] = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x0B, 0x0D));
        dialog.Resources["AccentButtonBorderBrush"] = new SolidColorBrush(Colors.Transparent);
    }
}
