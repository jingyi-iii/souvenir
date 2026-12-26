using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Souvenir.Models;

/// <summary>UI-only state for a track (thumbnail + now-playing indicator). Not part of the tag parser model.</summary>
public sealed partial class Track : INotifyPropertyChanged
{
    private BitmapImage? _coverThumb;
    private bool _isCurrent;

    public BitmapImage? CoverThumb
    {
        get => _coverThumb;
        set
        {
            if (ReferenceEquals(_coverThumb, value)) return;
            _coverThumb = value;
            OnPropertyChanged();
        }
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IndicatorVisibility));
        }
    }

    public Visibility IndicatorVisibility => _isCurrent ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
