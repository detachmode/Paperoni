namespace Paperoni.Telegram;

public class TelegramSettings
{
    public const string SectionName = "Telegram";
    public const string EnabledKey = $"{SectionName}:Enabled";
    public const string BotTokenKey = $"{SectionName}:BotToken";

    public string BotToken { get; set; } = string.Empty;
}
