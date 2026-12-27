namespace Paperoni.Contract;

public sealed class AlbumIdAccessor
{
    private static readonly AsyncLocal<int?> s_current = new();

    public int? Id
    {
        set => s_current.Value = value;
    }

    public static int? GetCurrentId()
    {
        return s_current.Value;
    }
}
