namespace ultra_browser;

internal sealed class FavoriteEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime AddedAt { get; set; } = DateTime.Now;
}
