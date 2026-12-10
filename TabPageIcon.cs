using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ultra_browser;

internal sealed class TabPageIcon : Grid
{
    private const int MaxPngBytes = 32 * 1024;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _fallback = new()
    {
        FontFamily = new FontFamily("Segoe MDL2 Assets"),
        Foreground = Brushes.LightSkyBlue, FontSize = 14,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private string _page = "";
    private string? _faviconUri;
    private string? _savedPng;
    private int _revision;

    public TabPageIcon()
    {
        Width = Height = 16;
        Margin = new Thickness(0, 0, 5, 0);
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        Children.Add(_fallback);
        Children.Add(_image);
    }

    public string? SavedPngFor(string page) => _page == page ? _savedPng : null;

    public void SetPage(string page, bool sameDocument = false)
    {
        _page = page;
        if (sameDocument) return;
        _revision++;
        _faviconUri = null;
        _savedPng = null;
        _image.Source = null;
        _fallback.Visibility = Visibility.Visible;
        _fallback.Text = page switch
        {
            "about:neura-home" or "about:ultra-start" => "\uE80F",
            "about:neura-history" => "\uE81C",
            "about:neura-favorites" => "\uE734",
            "about:neura-settings" => "\uE713",
            "about:neura-help" => "\uE897",
            _ when page.StartsWith("chrome-extension:", StringComparison.OrdinalIgnoreCase) => "\uEA86",
            _ => "\uE774"
        };
    }

    public void Restore(string? savedPng)
    {
        if (string.IsNullOrEmpty(savedPng) || savedPng.Length > (MaxPngBytes + 2) / 3 * 4) return;
        try
        {
            byte[] bytes = Convert.FromBase64String(savedPng);
            using var png = new MemoryStream(bytes, writable: false);
            Display(png);
            _savedPng = savedPng;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* Old or damaged session icon. */ }
    }

    public async Task RefreshAsync(BrowserTab tab, WebView2 view)
    {
        if (tab.IsClosed || tab.WebView != view || tab.IsInternalPage || tab.Url != _page) return;
        int request = _revision;
        try
        {
            var core = view.CoreWebView2;
            string uri = core.FaviconUri;
            if (uri == _faviconUri) return;
            request = ++_revision;
            _faviconUri = uri;
            if (string.IsNullOrEmpty(uri))
            {
                _savedPng = null;
                _image.Source = null;
                _fallback.Visibility = Visibility.Visible;
                return;
            }
            using var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (request != _revision || tab.IsClosed || tab.WebView != view || tab.Url != _page) return;
            byte[] buffer = new byte[MaxPngBytes + 1];
            int count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (count is 0 or > MaxPngBytes) return;
            using var png = new MemoryStream(buffer, 0, count, writable: false);
            Display(png);
            if (!tab.IsPrivate && !tab.IsExtensionPage)
                _savedPng = Convert.ToBase64String(buffer, 0, count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_revision == request) _faviconUri = null;
        }
    }

    private void Display(Stream png)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = 32;
        bitmap.StreamSource = png;
        bitmap.EndInit();
        bitmap.Freeze();
        _image.Source = bitmap;
        _fallback.Visibility = Visibility.Collapsed;
    }
}
