using System.Text.Json.Serialization;

namespace Paperoni.Contract;

[JsonConverter(typeof(JsonStringEnumConverter<AlbumStatus>))]
public enum AlbumStatus
{
    Queued,
    Processing,
    Ready,
    Failed,
    Incomplete
}
