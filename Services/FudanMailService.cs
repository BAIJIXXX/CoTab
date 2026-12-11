using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CoTab.Models;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace CoTab.Services;

public sealed class MailSyncResult
{
    public int CheckedCount { get; set; }
    public List<string> NewlyProcessedIds { get; } = new();
    public List<PendingMailSchedule> PendingSchedules { get; } = new();
}

public static class FudanMailService
{
    private static readonly Regex HtmlTagRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex ScriptStyleRegex = new(@"<(script|style)\b[^>]*>.*?</\1>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex MultiBlankLinesRegex = new(@"\n{3,}", RegexOptions.Compiled);

    public static string EncryptPassword(string plainText)
    {
        if (string.IsNullOrEmpty(plainText)) return string.Empty;
        var bytes = Encoding.UTF8.GetBytes(plainText);
        var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    public static string DecryptPassword(string encryptedBase64)
    {
        if (string.IsNullOrWhiteSpace(encryptedBase64)) return string.Empty;
        try
        {
            var protectedBytes = Convert.FromBase64String(encryptedBase64);
            var bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return string.Empty;
        }
    }

    public static async Task<string> TestConnectionAsync(SettingsModel settings, string? plainPasswordOverride,
        CancellationToken cancellationToken)
    {
        var (address, password, host, port, sslOption) = ResolveConnection(settings, plainPasswordOverride);
        using var client = new ImapClient { Timeout = 15_000 };
        await ConnectAndAuthenticateAsync(client, address, password, host, port, sslOption, cancellationToken)
            .ConfigureAwait(false);
        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);
        var count = inbox.Count;
        await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        return $"连接成功（收件箱共 {count} 封邮件）";
    }

    public static async Task<MailSyncResult> SyncRecentEmailsAsync(AppState state, string? plainPasswordOverride,
        CancellationToken cancellationToken)
    {
        var settings = state.Settings;
        var (address, password, host, port, sslOption) = ResolveConnection(settings, plainPasswordOverride);
        if (string.IsNullOrWhiteSpace(settings.AiApiKey))
            throw new InvalidOperationException("请先在 AI 助手设置中填写 API Key。");

        var processedSet = new HashSet<string>(state.ProcessedMailIds, StringComparer.OrdinalIgnoreCase);
        var result = new MailSyncResult();

        using var client = new ImapClient { Timeout = 20_000 };
        await ConnectAndAuthenticateAsync(client, address, password, host, port, sslOption, cancellationToken)
            .ConfigureAwait(false);

        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);

        var sinceDate = DateTime.Now.Date.AddDays(-Math.Clamp(settings.MailLookbackDays, 1, 30));
        var uids = await inbox.SearchAsync(SearchQuery.DeliveredAfter(sinceDate), cancellationToken)
            .ConfigureAwait(false);

        if (uids.Count == 0)
        {
            await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
            return result;
        }

        // Fetch summaries first so already-processed emails are skipped without downloading full bodies.
        var summaries = await inbox.FetchAsync(uids,
            MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope,
            cancellationToken).ConfigureAwait(false);

        var candidates = summaries
            .OrderByDescending(s => s.Envelope?.Date ?? DateTimeOffset.MinValue)
            .Where(s => !processedSet.Contains(BuildMailKey(s)))
            .Take(20)
            .ToList();

        var importantKeywords = SplitKeywords(settings.MailImportantKeywords);
        var excludeKeywords = SplitKeywords(settings.MailExcludeKeywords);

        foreach (var summary in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mailKey = BuildMailKey(summary);
            result.CheckedCount++;

            MimeMessage message;
            try
            {
                message = await inbox.GetMessageAsync(summary.UniqueId, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                continue;
            }

            result.NewlyProcessedIds.Add(mailKey);

            var subject = message.Subject ?? string.Empty;
            var from = message.From.ToString();
            var date = message.Date != DateTimeOffset.MinValue ? message.Date : DateTimeOffset.Now;
            var body = ExtractPlainText(message);
            if (string.IsNullOrWhiteSpace(subject) && string.IsNullOrWhiteSpace(body))
                continue;

            var combined = $"{subject}\n{body}";
            var isMemo = combined.Contains("研工备忘", StringComparison.OrdinalIgnoreCase);
            var hitsImportant = isMemo || importantKeywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase));
            var hitsExclude = excludeKeywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase));

            // Exclude filter only skips when no important keyword or 研工备忘 is present.
            if (hitsExclude && !hitsImportant)
                continue;

            var analysis = await AnalyzeEmailWithAiAsync(settings, subject, from, date, body, cancellationToken)
                .ConfigureAwait(false);
            if (analysis == null || !analysis.HasSchedule || analysis.Events.Count == 0)
                continue;

            var now = DateTimeOffset.Now;
            var upcomingEvents = analysis.Events
                .Where(e => IsUpcomingEvent(e.StartAt, e.HasTime, now))
                .ToList();
            if (upcomingEvents.Count == 0)
                continue;

            foreach (var evt in upcomingEvents)
            {
                var sb = new StringBuilder();
                var heading = !string.IsNullOrWhiteSpace(evt.Title)
                    ? evt.Title.Trim()
                    : (!string.IsNullOrWhiteSpace(analysis.NoteTitle) ? analysis.NoteTitle.Trim() : subject.Trim());
                if (!string.IsNullOrWhiteSpace(heading))
                    sb.AppendLine($"### {heading}");

                var timeText = evt.HasTime
                    ? evt.StartAt.ToString("yyyy-MM-dd HH:mm")
                    : evt.StartAt.ToString("yyyy-MM-dd");
                sb.AppendLine($"- 时间：{timeText}");

                if (!string.IsNullOrWhiteSpace(analysis.NoteMarkdown))
                    sb.AppendLine(analysis.NoteMarkdown.Trim());

                if (!string.IsNullOrWhiteSpace(analysis.Reason))
                    sb.AppendLine($"\n> 来源邮件：{from}（{analysis.Reason.Trim()}）");

                var canonicalTime = evt.HasTime
                    ? evt.StartAt.ToString("yyyy-MM-dd HH:mm")
                    : $"{evt.StartAt:yyyy-MM-dd} 全天";
                var canonicalTitle = string.IsNullOrWhiteSpace(evt.Title) ? heading : evt.Title.Trim();
                sb.AppendLine($"\n<!-- @日程 {canonicalTime} {canonicalTitle} -->");

                result.PendingSchedules.Add(new PendingMailSchedule
                {
                    MailKey = mailKey,
                    MailSubject = subject.Trim(),
                    MailFrom = from,
                    Title = evt.Title.Trim(),
                    StartAt = evt.StartAt,
                    HasTime = evt.HasTime,
                    IsImportant = analysis.IsImportant,
                    Reason = analysis.Reason.Trim(),
                    NoteMarkdown = sb.ToString().Trim()
                });
            }
        }

        await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        return result;
    }

    public static bool IsUpcomingEvent(DateTimeOffset startAt, bool hasTime, DateTimeOffset now)
    {
        if (!hasTime)
            return startAt.Date >= now.Date;
        return startAt >= now.AddMinutes(-15);
    }

    private static async Task ConnectAndAuthenticateAsync(ImapClient client, string address, string password,
        string host, int port, SecureSocketOptions sslOption, CancellationToken cancellationToken)
    {
        await client.ConnectAsync(host, port, sslOption, cancellationToken).ConfigureAwait(false);

        // Tencent Exmail (imap.exmail.qq.com) disconnects after repeated SASL fallbacks,
        // masking the actual authentication error as "unexpectedly disconnected".
        // Clearing SASL mechanisms forces a single standard IMAP LOGIN command so any
        // server rejection message is surfaced clearly.
        client.AuthenticationMechanisms.Clear();

        try
        {
            await client.AuthenticateAsync(address, password, cancellationToken).ConfigureAwait(false);
        }
        catch (AuthenticationException ex)
        {
            throw new InvalidOperationException(
                $"登录被拒：{ex.Message}（请在复旦云邮箱网页端确认已开启 IMAP 服务，并使用「客户端专用密码」而非网页登录密码）", ex);
        }

        try
        {
            await client.IdentifyAsync(new ImapImplementation
            {
                Name = "CoTab",
                Version = "1.0"
            }, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Some servers do not support or ignore optional RFC 2971 IMAP ID metadata.
        }
    }

    private static (string Address, string Password, string Host, int Port, SecureSocketOptions SslOption)
        ResolveConnection(SettingsModel settings, string? plainPasswordOverride)
    {
        var address = settings.MailAddress.Trim();
        if (string.IsNullOrWhiteSpace(address))
            throw new InvalidOperationException("请先填写复旦云邮箱账号（如 学号@m.fudan.edu.cn）。");

        var password = !string.IsNullOrEmpty(plainPasswordOverride)
            ? plainPasswordOverride
            : DecryptPassword(settings.MailEncryptedPassword);
        if (string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("请先填写复旦云邮箱密码或客户端授权码。");

        var host = string.IsNullOrWhiteSpace(settings.MailImapHost)
            ? "imap.exmail.qq.com"
            : settings.MailImapHost.Trim();
        var port = settings.MailImapPort is > 0 and <= 65535 ? settings.MailImapPort : 993;
        var ssl = settings.MailUseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable;
        return (address, password, host, port, ssl);
    }

    private static string BuildMailKey(IMessageSummary summary)
    {
        var msgId = summary.Envelope?.MessageId;
        if (!string.IsNullOrWhiteSpace(msgId))
            return msgId.Trim();
        return $"uid:{summary.UniqueId.Validity}:{summary.UniqueId.Id}";
    }

    private static string[] SplitKeywords(string raw)
        => raw.Split(new[] { ',', '，', ';', '；', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(k => k.Trim())
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string ExtractPlainText(MimeMessage message)
    {
        var text = message.TextBody;
        if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            var cleaned = ScriptStyleRegex.Replace(message.HtmlBody, " ");
            cleaned = Regex.Replace(cleaned, @"<\s*(br|p|div|li|tr|h[1-6])\b[^>]*>", "\n", RegexOptions.IgnoreCase);
            cleaned = HtmlTagRegex.Replace(cleaned, " ");
            text = WebUtility.HtmlDecode(cleaned);
        }

        text ??= string.Empty;
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        text = MultiBlankLinesRegex.Replace(text, "\n\n").Trim();
        return text.Length > 3800 ? text[..3800] : text;
    }

    private sealed class AiEmailAnalysis
    {
        public bool HasSchedule { get; set; }
        public bool IsImportant { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string NoteTitle { get; set; } = string.Empty;
        public string NoteMarkdown { get; set; } = string.Empty;
        public List<AiEventItem> Events { get; set; } = new();
    }

    private sealed class AiEventItem
    {
        public string Title { get; set; } = string.Empty;
        public DateTimeOffset StartAt { get; set; }
        public bool HasTime { get; set; } = true;
    }

    private static async Task<AiEmailAnalysis?> AnalyzeEmailWithAiAsync(SettingsModel settings,
        string subject, string from, DateTimeOffset mailDate, string body, CancellationToken cancellationToken)
    {
        var systemPrompt = BuildAiPrompt(settings);
        var userPrompt =
            $"当前时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}\n" +
            $"邮件时间：{mailDate:yyyy-MM-dd HH:mm zzz}\n" +
            $"发件人：{from}\n" +
            $"主题：{subject}\n\n" +
            $"正文：\n{body}";

        var completion = await AiClient.CompleteAsync(
            settings,
            new[]
            {
                new AiClient.Message { Role = "system", Content = systemPrompt },
                AiClient.Message.User(userPrompt)
            },
            tools: null,
            cancellationToken).ConfigureAwait(false);

        return ParseAnalysisJson(completion.Content, mailDate);
    }

    private static string BuildAiPrompt(SettingsModel settings)
    {
        var sb = new StringBuilder();
        sb.AppendLine("你是复旦大学学生的邮件日程分析助手。请分析给定的校园邮件，判断其中是否包含日程安排，并严格区分“普通日程”与“重要日程”。");
        sb.AppendLine();
        sb.AppendLine("【重要日程（is_important = true）的判定标准】");
        sb.AppendLine("1. 课程重要进度：课程报告/Presentation 日期、期末作业/大作业/论文提交日期、平时作业提交提醒、期中/期末考试时间与地点。");
        sb.AppendLine("2. 《研工备忘》类每周汇总邮件：其中重点标出（如加粗、标红、置顶、带【重要】/截止时间）的事项、必须参加的会议/答辩/考核、奖助学金或评优截止节点。");
        sb.AppendLine("3. 其他明确带有截止时间（DDL）且要求本人按时完成或到场的重要学业/科研事项。");
        sb.AppendLine();
        sb.AppendLine("【非重要事项（is_important = false）】");
        sb.AppendLine("- 普通学术讲座宣传、社团招新、无明确个人义务的群发通知、纯广告或已过期事件。");
        if (!string.IsNullOrWhiteSpace(settings.MailImportantKeywords))
            sb.AppendLine($"- 参考重要关键词：{settings.MailImportantKeywords.Trim()}");
        if (!string.IsNullOrWhiteSpace(settings.MailCustomRules))
            sb.AppendLine($"- 用户补充规则：{settings.MailCustomRules.Trim()}");
        sb.AppendLine();
        sb.AppendLine("请只输出纯 JSON（不要输出解释或额外文字），格式如下：");
        sb.AppendLine(@"{
  ""has_schedule"": true,
  ""is_important"": true,
  ""reason"": ""一句话说明为何重要或不重要"",
  ""note_title"": ""便签标题（简明，如：[课程名] 期末报告提交）"",
  ""note_markdown"": ""精简 Markdown 列表，包含截止/开始时间、地点或提交方式、关键要求"",
  ""events"": [
    { ""title"": ""事件简短标题"", ""start_at"": ""2026-12-20T23:59:00+08:00"", ""has_time"": true }
  ]
}");
        sb.AppendLine("注意：若没有明确时间、只是泛泛通知，或事件时间已经早于【当前时间】（已过期），请务必忽略，不要放入 events；若全部事件均已过去，请将 has_schedule 设为 false 且 events 设为空数组。");
        return sb.ToString();
    }

    private static AiEmailAnalysis? ParseAnalysisJson(string raw, DateTimeOffset fallbackDate)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        if (text.StartsWith("```"))
        {
            var firstNewline = text.IndexOf('\n');
            if (firstNewline >= 0) text = text[(firstNewline + 1)..];
            var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0) text = text[..lastFence];
            text = text.Trim();
        }
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        text = text[start..(end + 1)];

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            var analysis = new AiEmailAnalysis
            {
                HasSchedule = root.TryGetProperty("has_schedule", out var hs) && hs.ValueKind == JsonValueKind.True,
                IsImportant = root.TryGetProperty("is_important", out var ii) && ii.ValueKind == JsonValueKind.True,
                Reason = root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "",
                NoteTitle = root.TryGetProperty("note_title", out var nt) && nt.ValueKind == JsonValueKind.String ? nt.GetString() ?? "" : "",
                NoteMarkdown = root.TryGetProperty("note_markdown", out var nm) && nm.ValueKind == JsonValueKind.String ? nm.GetString() ?? "" : ""
            };

            if (root.TryGetProperty("events", out var eventsEl) && eventsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in eventsEl.EnumerateArray())
                {
                    var title = item.TryGetProperty("title", out var tEl) && tEl.ValueKind == JsonValueKind.String
                        ? tEl.GetString()?.Trim() ?? ""
                        : "";
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    var startText = item.TryGetProperty("start_at", out var sEl) && sEl.ValueKind == JsonValueKind.String
                        ? sEl.GetString()
                        : null;
                    if (!DateTimeOffset.TryParse(startText, out var startAt))
                        startAt = fallbackDate;

                    var hasTime = !item.TryGetProperty("has_time", out var htEl) || htEl.ValueKind != JsonValueKind.False;
                    analysis.Events.Add(new AiEventItem
                    {
                        Title = title,
                        StartAt = startAt,
                        HasTime = hasTime
                    });
                }
            }

            return analysis;
        }
        catch
        {
            return null;
        }
    }
}
