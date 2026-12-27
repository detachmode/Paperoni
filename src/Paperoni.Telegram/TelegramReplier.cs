using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Paperoni.Contract;
using Paperoni.Diagnostics;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Paperoni.Telegram;

public interface ITelegramReplier : IAlbumNotifications
{
    Task ShowDiagnostic(int albumId);
}

public class TelegramReplier(
    ITelegramBotClient bot,
    WorkingDirectory workingDirectory,
    ILogRetriever logRetriever) : ITelegramReplier
{
    private static readonly Regex s_timestampRegex = new(
        @"(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3})",
        RegexOptions.Compiled);

    private static readonly JsonSerializerOptions s_jsonOptions = new() { WriteIndented = true };
    private readonly Dictionary<int, AlbumStatusCard> _albumStatuses = new();

    private readonly SemaphoreSlim _lock = new(1, 1);
    private DashboardMetadata? _cached;

    private string MetadataPath => Path.Combine(workingDirectory.BasePath, "Metadata.json");

    public async Task EditReply(int msgId, string text)
    {
        var metadata = await workingDirectory.RequireData<MetaData>(msgId);
        if (metadata.Telegram is not { ChatId: not 0, ReplyMessageId: { } replyMessageId } telegram)
        {
            return;
        }

        var markup = BuildAlbumMarkup(msgId);
        await bot.EditMessageText(telegram.ChatId, replyMessageId, text, replyMarkup: markup);
    }

    public async Task ReplyError(int albumId, string errorMessage)
    {
        try
        {
            await EditReply(albumId, errorMessage);
            return;
        }
        catch
        {
        }

        long chatId = 0;
        try
        {
            var metadata = await workingDirectory.RequireData<MetaData>(albumId);
            chatId = metadata.Telegram?.ChatId ?? 0;
        }
        catch
        {
            await _lock.WaitAsync();
            try
            {
                var dashboard = await GetOrCreateMetadata();
                chatId = dashboard.ChatId;
            }
            finally
            {
                _lock.Release();
            }
        }

        if (chatId != 0)
        {
            await bot.SendMessage(chatId, errorMessage);
        }
    }

    public async Task SetReaction(int albumMsgId, string emoji)
    {
        var metadata = await workingDirectory.RequireData<MetaData>(albumMsgId);
        if (metadata.Telegram is not { ChatId: not 0 } telegram)
        {
            return;
        }

        var messageId = telegram.MessageId != 0 ? telegram.MessageId : albumMsgId;
        await bot.SetMessageReaction(telegram.ChatId, messageId, [emoji]);
    }

    public async Task UpdateDashboard(int albumId, string stage, int queueDepth)
    {
        await _lock.WaitAsync();
        try
        {
            var metadata = await workingDirectory.RequireData<MetaData>(albumId);
            if (metadata.Telegram is not { ReplyMessageId: { } replyMessageId } telegram)
            {
                return;
            }

            var card = GetStatusCard(albumId, IsStartStage(stage));
            card.Apply(stage, queueDepth);
            try
            {
                await bot.EditMessageText(telegram.ChatId, replyMessageId, card.Render(),
                    replyMarkup: BuildAlbumMarkup(albumId));
            }
            catch
            {
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task ShowDiagnostic(int albumId)
    {
        long chatId = 0;
        await _lock.WaitAsync();
        try
        {
            chatId = (await GetOrCreateMetadata()).ChatId;
        }
        catch
        {
        }
        finally
        {
            _lock.Release();
        }

        if (chatId == 0)
        {
            try
            {
                var albumMeta = await workingDirectory.RequireData<MetaData>(albumId);
                chatId = albumMeta.Telegram?.ChatId ?? 0;
            }
            catch
            {
                return;
            }
        }

        var lines = new List<string> { $"📊 Album {albumId} — Diagnosis" };

        var aiResult = await workingDirectory.GetData<PipelineResult>(albumId);
        if (aiResult?.Filename is not null)
        {
            lines.Add($"Title: \"{aiResult.Filename}\"");
        }

        var duration = await GetTraceDuration(albumId);
        if (duration.HasValue)
        {
            lines.Add($"Completed in {duration.Value.TotalSeconds:F1}s");
        }

        lines.Add("---");

        var logContent = logRetriever.GetLogContent(albumId);
        if (!string.IsNullOrEmpty(logContent))
        {
            var logLines = logContent.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            lines.AddRange(logLines.Skip(1));
        }
        else
        {
            lines.Add("No logs found.");
        }

        var text = string.Join("\n", lines);

        const int textLimit = 3900;
        if (text.Length > textLimit)
        {
            text = text[..textLimit] + "\n...(truncated)";
        }

        var encoded = WebUtility.HtmlEncode(text);

        await _lock.WaitAsync();
        try
        {
            var dm = await GetOrCreateMetadata();

            if (dm.DiagnosticMessageId is { } oldDiagId)
            {
                await SafeDeleteMessage(chatId, oldDiagId);
            }

            var markup = new InlineKeyboardMarkup([
                [InlineKeyboardButton.WithCallbackData("✖️ Close", TelegramCallbacks.CloseDiagnostic)]
            ]);

            var sent = await bot.SendMessage(chatId, $"<pre>{encoded}</pre>", ParseMode.Html,
                replyMarkup: markup);
            dm.DiagnosticMessageId = sent.MessageId;
            dm.ChatId = chatId;
            await SaveMetadata(dm);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<DashboardMetadata> GetOrCreateMetadata()
    {
        if (_cached is null)
        {
            var path = MetadataPath;
            if (File.Exists(path))
            {
                var json = await File.ReadAllTextAsync(path);
                _cached = JsonSerializer.Deserialize<DashboardMetadata>(json);
            }

            _cached ??= new DashboardMetadata();
        }

        return _cached;
    }

    private AlbumStatusCard GetStatusCard(int albumId, bool reset = false)
    {
        if (reset || !_albumStatuses.TryGetValue(albumId, out var card))
        {
            card = new AlbumStatusCard(albumId);
            _albumStatuses[albumId] = card;
        }

        return card;
    }

    private static bool IsStartStage(string stage)
    {
        return stage.StartsWith("🤖 AI is reading", StringComparison.Ordinal);
    }

    private static InlineKeyboardMarkup BuildAlbumMarkup(int albumId)
    {
        return new InlineKeyboardMarkup([
            [
                InlineKeyboardButton.WithCallbackData("🔄 Retry", $"retry:{albumId}"),
                InlineKeyboardButton.WithCallbackData("📋 Logs", $"logs:{albumId}")
            ]
        ]);
    }

    private async Task SaveMetadata(DashboardMetadata dm)
    {
        _cached = dm;
        var json = JsonSerializer.Serialize(dm, s_jsonOptions);
        await File.WriteAllTextAsync(MetadataPath, json);
    }

    private async Task SafeDeleteMessage(long chatId, int messageId)
    {
        try
        {
            await bot.DeleteMessage(chatId, messageId);
        }
        catch
        {
        }
    }

    private async Task<TimeSpan?> GetTraceDuration(int albumId)
    {
        var traceDir = workingDirectory.GetAlbumDirectory(albumId);
        var tracePath = Path.Combine(traceDir, "traces.log");
        if (!File.Exists(tracePath))
        {
            return null;
        }

        var lines = await File.ReadAllLinesAsync(tracePath);
        if (lines.Length < 2)
        {
            return null;
        }

        var first = ParseTimestamp(lines[0]);
        var last = ParseTimestamp(lines[^1]);
        if (first is null || last is null)
        {
            return null;
        }

        return last.Value - first.Value;
    }

    private static DateTime? ParseTimestamp(string line)
    {
        var match = s_timestampRegex.Match(line);
        if (!match.Success)
        {
            return null;
        }

        if (DateTime.TryParseExact(match.Value, "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            return dt;
        }

        return null;
    }

    private sealed class AlbumStatusCard(int albumId)
    {
        private readonly DateTime _startedAt = DateTime.Now;
        private string _current = "";
        private string _pdf = "⬜";
        private string _publish = "⬜";
        private int _queueDepth;
        private string _summary = "⬜";

        public void Apply(string stage, int queueDepth)
        {
            _queueDepth = queueDepth;
            _current = FormatStage(stage);

            if (stage.StartsWith("🤖", StringComparison.Ordinal))
            {
                _summary = "⏳";
            }
            else if (stage.StartsWith("📄", StringComparison.Ordinal) ||
                     stage.StartsWith("✂️", StringComparison.Ordinal))
            {
                _summary = "✅";
                _pdf = "⏳";
            }
            else if (stage.StartsWith("📤", StringComparison.Ordinal))
            {
                _summary = "✅";
                _pdf = "✅";
                _publish = "⏳";
            }
            else if (stage.StartsWith("❌", StringComparison.Ordinal))
            {
                _current = stage;
            }
        }

        public string Render()
        {
            var elapsed = DateTime.Now - _startedAt;
            var lines = new List<string>
            {
                _current,
                $"Album {albumId} • {FormatDuration(elapsed)}",
                "",
                "✅ Downloaded",
                $"{_summary} AI summary",
                $"{_pdf} PDF",
                $"{_publish} Publish"
            };

            if (_queueDepth > 0)
            {
                lines.Add($"Queue: {_queueDepth} pending");
            }

            return string.Join("\n", lines);
        }

        private static string FormatStage(string stage)
        {
            return stage switch
            {
                var s when s.StartsWith("📄", StringComparison.Ordinal) || s.StartsWith("✂️", StringComparison.Ordinal)
                    => "📄 Creating PDF..",
                var s when s.StartsWith("📤", StringComparison.Ordinal) => "📤 Publishing files..",
                _ => stage.Replace(" ..", "..", StringComparison.Ordinal)
            };
        }

        private static string FormatDuration(TimeSpan duration)
        {
            if (duration.TotalMinutes >= 1)
            {
                return $"{(int)duration.TotalMinutes}m {duration.Seconds}s";
            }

            return $"{duration.Seconds}s";
        }
    }
}
