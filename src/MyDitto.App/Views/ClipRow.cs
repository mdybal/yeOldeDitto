using System.Windows;
using System.Windows.Media;
using MyDitto.App.Services;
using MyDitto.Core;

namespace MyDitto.App.Views;

/// <summary>One row of the popup list. Bindings are OneTime; a new row is made for every search.</summary>
public sealed class ClipRow
{
    private readonly ThumbnailCache _thumbnails;

    public ClipRow(ClipItem item, string number, ThumbnailCache thumbnails)
    {
        Item = item;
        Number = number;
        _thumbnails = thumbnails;
    }

    public ClipItem Item { get; }

    /// <summary>"1"…"9" for the first nine rows (Ctrl+1…9), empty otherwise.</summary>
    public string Number { get; }

    public string Text => Item.Preview;

    public string Label => Item.Label;

    public Visibility TextVisibility => Item.Kind == ClipKind.Image ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ImageVisibility => Item.Kind == ClipKind.Image ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource? Thumbnail => Item.Kind == ClipKind.Image ? _thumbnails.Get(Item) : null;
}
