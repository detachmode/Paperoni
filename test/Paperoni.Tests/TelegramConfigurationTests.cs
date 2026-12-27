using Microsoft.Extensions.Configuration;
using Paperoni.Telegram;

namespace Paperoni.Tests;

public class TelegramConfigurationTests
{
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, " ", false)]
    [InlineData(null, "token", true)]
    [InlineData("false", "token", false)]
    [InlineData("true", null, true)] // Explicit opt-in still triggers token validation.
    public void ExplicitSettingOverridesTokenPresence(string? enabled, string? token, bool expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["Telegram:Enabled"] = enabled;
        config["Telegram:BotToken"] = token;

        Assert.Equal(expected, config.IsTelegramEnabled());
    }
}
