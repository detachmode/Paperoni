namespace Paperoni.Web;

public class WebSettings
{
    public const string SectionName = "Web";

    public int Port { get; set; } = 5080;
    public string? Address { get; set; }
    public bool Container { get; set; }
    public string? AllowedHosts { get; set; }
}
