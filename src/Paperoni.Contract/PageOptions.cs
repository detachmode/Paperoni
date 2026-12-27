namespace Paperoni.Contract;

public sealed record PageOptions(bool Full = false, CropPoint[]? Corners = null);
