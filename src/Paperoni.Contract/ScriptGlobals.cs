using Microsoft.Extensions.Logging;

public record ScriptGlobals(List<string> UserInstructions, DateTime CurrentDate)
{
    public ILogger Logger { get; set; } = null!;
    public Action<object> Log { get; set; } = null!;
}
