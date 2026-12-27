namespace Paperoni.Contract;

public sealed record CropPoint(double X, double Y);

public sealed record PageOptions(bool Full = false, CropPoint[]? Corners = null);

public class MetaData
{
    public DateTime Date { get; set; }
    public List<string?> Caption { get; set; } = [];
    public int MessageId { get; set; }
    public long ChatId { get; set; }
    public int? ReplyMessageId { get; set; }
    public List<int> AlbumMessageIds { get; set; } = [];
    public bool KeepOriginal { get; set; }
    public Dictionary<int, PageOptions> Pages { get; set; } = [];
}
