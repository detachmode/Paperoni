using System.Text.Json.Serialization;

namespace Paperoni.Contract;

public class TelegramMetadata
{
    public long ChatId { get; set; }
    public int MessageId { get; set; }
    public int? ReplyMessageId { get; set; }
}

public class MetaData
{
    public int AlbumId { get; set; }
    public DateTime Date { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UserInstruction { get; set; }

    public List<int> PageIds { get; set; } = [];
    public bool KeepOriginal { get; set; }
    public Dictionary<int, PageOptions> Pages { get; set; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TelegramMetadata? Telegram { get; set; }
}
