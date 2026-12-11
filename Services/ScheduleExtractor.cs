using System.Globalization;
using System.Text.RegularExpressions;

namespace CoTab.Services;

/// <summary>
/// Lightweight local date/time extraction for Chinese and English sticky-note text.
/// It deliberately stays deterministic and offline: AI extraction is an optional fallback.
/// </summary>
public static class ScheduleExtractor
{
    public sealed record Draft(string Title, DateTimeOffset StartAt, int ReminderMinutes, bool HasTime);

    private static readonly Regex FullDate = new(
        @"(?<!\d)(?<y>\d{4})\s*[-/.年]\s*(?<m>\d{1,2})\s*[-/.月]\s*(?<d>\d{1,2})\s*[日号]?",
        RegexOptions.Compiled);

    private static readonly Regex MonthDay = new(
        @"(?<!\d)(?<m>\d{1,2})\s*月\s*(?<d>\d{1,2})\s*[日号]?",
        RegexOptions.Compiled);

    private static readonly Regex SlashDate = new(
        @"(?<!\d)(?<m>\d{1,2})\s*[/.]\s*(?<d>\d{1,2})(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex HyphenMonthDay = new(
        @"(?<![\d-])(?<m>0?[1-9]|1[0-2])-(?<d>0?[1-9]|[12]\d|3[01])(?![\d-])",
        RegexOptions.Compiled);

    private static readonly Regex WeekHeadingPattern = new(
        @"^第\s*\d+\s*周",
        RegexOptions.Compiled);

    private static readonly Regex GenericLabelTitle = new(
        @"^(?:考试|报告|汇报|答辩|查询|提交|报名|选课)?(?:时间|日期|截止)\b",
        RegexOptions.Compiled);

    private static readonly Regex TitleLeadWeekdayParen = new(
        @"^\s*[（(]\s*(?:周|星期|礼拜)?\s*[一二三四五六日天]\s*[）)]\s*",
        RegexOptions.Compiled);

    private static readonly Regex MarkdownDecor = new(
        @"(\*\*|__|~~|`)",
        RegexOptions.Compiled);

    private static readonly Regex RelativeDate = new(
        @"(?<rel>大后天|后天|明天|今天|今晚|明晚|明早|今早|今早|今晚)",
        RegexOptions.Compiled);

    private static readonly Regex Weekday = new(
        @"(?<prefix>下下|下|本|这)?\s*(?:周|星期|礼拜)\s*(?<day>[一二三四五六日天])",
        RegexOptions.Compiled);

    private static readonly Regex ColonTime = new(
        @"(?<!\d)(?<h>\d{1,2})\s*[:：]\s*(?<m>\d{2})(?!\d)",
        RegexOptions.Compiled);

    private static readonly Regex ChineseTime = new(
        @"(?<h>\d{1,2})\s*(?:点|时)\s*(?<half>半)?\s*(?<m>\d{1,2})?\s*分?",
        RegexOptions.Compiled);

    private static readonly Regex Period = new(
        @"(?<p>凌晨|早上|上午|中午|下午|傍晚|晚上|夜里|夜间|今晚|明晚|明早)",
        RegexOptions.Compiled);

    private static readonly Regex Reminder = new(
        @"提前\s*(?<n>\d{1,3})\s*(?<unit>分钟|分|小时|钟头)",
        RegexOptions.Compiled);

    // Canonical line or invisible Markdown HTML comment syntax:
    //   <!-- @日程 2026-12-06 14:30 产品评审会 -->
    //   <!-- @日程 2026-12-06 全天 交报告 -->
    //   @日程 2026-12-06 14:30 产品评审会
    // Hidden comments render invisibly in Markdown while staying 100% deterministic.
    private static readonly Regex HiddenCanonicalEvent = new(
        @"<!--\s*(?:@|＠)日程\s*[:：]?\s*(?<y>\d{4})\s*[-/.]\s*(?<m>\d{1,2})\s*[-/.]\s*(?<d>\d{1,2})\s*[日号]?(?:\s+(?<hh>\d{1,2})\s*[:：]\s*(?<mm>\d{2}))?(?:\s+(?<allday>全天))?\s+(?<title>.+?)\s*-->",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CanonicalEvent = new(
        @"^\s*(?:(?:[-*+•])\s+)?(?:@|＠)日程\s*[:：]?\s*(?<y>\d{4})\s*[-/.]\s*(?<m>\d{1,2})\s*[-/.]\s*(?<d>\d{1,2})\s*[日号]?(?:\s+(?<hh>\d{1,2})\s*[:：]\s*(?<mm>\d{2}))?(?:\s+(?<allday>全天))?\s+(?<title>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DirectivePrefix = new(
        @"^\s*(?:@|＠)?\s*日程\s*[:：]?\s*",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex TitleLeadDate = new(
        @"^\s*(?:(?:大后天|后天|明天|今天|今晚|明晚|明早|今早)|(?:下下|下|本|这)?\s*(?:周|星期|礼拜)\s*[一二三四五六日天]|(?:\d{4})\s*[-/.年]\s*\d{1,2}\s*[-/.月]\s*\d{1,2}\s*[日号]?|\d{1,2}\s*月\s*\d{1,2}\s*[日号]?|\d{1,2}\s*[/. -]\s*\d{1,2})\s*",
        RegexOptions.Compiled);

    private static readonly Regex TitleLeadTime = new(
        @"^\s*(?:凌晨|早上|上午|中午|下午|傍晚|晚上|夜里|夜间)?\s*\d{1,2}\s*(?:[:：]\s*\d{2}|点\s*(?:半|\d{1,2}\s*分?)?|时\s*(?:半|\d{1,2}\s*分?)?)\s*",
        RegexOptions.Compiled);

    private static readonly Regex TitleReminderTail = new(
        @"\s*提前\s*\d{1,3}\s*(?:分钟|分|小时|钟头)\s*$",
        RegexOptions.Compiled);

    public static IReadOnlyList<Draft> Extract(string? text, DateTimeOffset now, int defaultReminderMinutes)
    {
        var drafts = new List<Draft>();
        if (string.IsNullOrWhiteSpace(text)) return drafts;
        if (text.Length > 20_000) text = text[..20_000];

        // Pass 1: Extract explicit canonical markers (<!-- @日程 ... --> or @日程 ...).
        // If a note contains any canonical schedule markers, trust them exclusively so
        // prose dates in the rest of the note never create false-positive schedules.
        var hasCanonicalMarker = false;
        foreach (Match hm in HiddenCanonicalEvent.Matches(text))
        {
            hasCanonicalMarker = true;
            TryAddCanonicalMatch(hm, hm.Value, now, defaultReminderMinutes, drafts);
        }

        foreach (var raw in text.Split('\n'))
        {
            var cleaned = CleanLine(raw);
            if (cleaned.Length < 2 || cleaned.Length > 260) continue;
            var cm = CanonicalEvent.Match(cleaned);
            if (!cm.Success) continue;
            hasCanonicalMarker = true;
            TryAddCanonicalMatch(cm, cleaned, now, defaultReminderMinutes, drafts);
        }

        if (hasCanonicalMarker)
            return drafts.OrderBy(d => d.StartAt).Take(24).ToList();

        // Pass 2: Fallback heuristic extraction for hand-written notes without canonical markers.
        string? noteHeading = null;
        foreach (var raw in text.Split('\n'))
        {
            var trimmedRaw = raw.Trim();
            if (trimmedRaw.Length < 2) continue;

            // Skip Markdown headings (e.g. "# 第 15 周 · 12.14 – 12.20" or "### [课程] 考试安排")
            // unless they explicitly carry an @日程 directive; remember non-week headings as title context.
            if (trimmedRaw.StartsWith('#') && !trimmedRaw.Contains("@日程", StringComparison.OrdinalIgnoreCase))
            {
                var heading = CleanLine(trimmedRaw);
                if (!string.IsNullOrWhiteSpace(heading) && !WeekHeadingPattern.IsMatch(heading))
                    noteHeading ??= ExtractHeadingSubject(heading);
                continue;
            }

            // Skip quote metadata lines (e.g. "> 来源邮件：...") unless they carry @日程.
            if (trimmedRaw.StartsWith('>') && !trimmedRaw.Contains("@日程", StringComparison.OrdinalIgnoreCase))
                continue;

            var line = CleanLine(raw);
            if (line.Length < 2 || line.Length > 260) continue;

            // Support multiple semicolon-separated schedule clauses on one line
            // (e.g. "缓考申请截止:2027-01-09；补考申请截止:2027-02-14；补考:2027-02-17 至 02-21").
            var clauses = SplitClauses(line);
            int? lineYearHint = null;
            foreach (var clause in clauses)
            {
                if (!LooksTemporal(clause)) continue;

                var reminder = ParseReminderMinutes(clause, defaultReminderMinutes);
                var date = ParseDate(clause, now, lineYearHint, out var dateFound, out var explicitYear);
                if (explicitYear.HasValue) lineYearHint = explicitYear;
                var time = ParseTime(clause, out var periodHint);
                if (!dateFound && time is null) continue;

                var start = BuildStart(date, time, periodHint, now, dateFound);
                if (start is null) continue;
                if (start.Value < now.AddDays(-1)) continue;
                if (start.Value > now.AddYears(5)) continue;

                var title = CleanTitle(clause, noteHeading);
                if (title.Length > 100) title = title[..100].Trim();
                if (title.Length == 0) title = "日程";

                if (drafts.Any(d => d.StartAt == start.Value && d.Title == title)) continue;
                drafts.Add(new Draft(title, start.Value, reminder, time is not null));
            }
        }

        return drafts.OrderBy(d => d.StartAt).Take(24).ToList();
    }

    private static void TryAddCanonicalMatch(Match match, string sourceLine, DateTimeOffset now,
        int defaultReminderMinutes, List<Draft> drafts)
    {
        if (!int.TryParse(match.Groups["y"].Value, out var cy) ||
            !int.TryParse(match.Groups["m"].Value, out var cmo) ||
            !int.TryParse(match.Groups["d"].Value, out var cd))
            return;

        var canonicalDate = SafeDate(cy, cmo, cd);
        if (canonicalDate is null) return;

        var hasTime = false;
        var hour = 9;
        var minute = 0;
        if (match.Groups["hh"].Success &&
            int.TryParse(match.Groups["hh"].Value, out var ch) &&
            int.TryParse(match.Groups["mm"].Value, out var cmin) &&
            ch is >= 0 and <= 23 && cmin is >= 0 and <= 59)
        {
            hour = ch;
            minute = cmin;
            hasTime = true;
        }

        var canonicalLocal = new DateTime(canonicalDate.Value.Year, canonicalDate.Value.Month,
            canonicalDate.Value.Day, hour, minute, 0, DateTimeKind.Local);
        var canonicalStart = new DateTimeOffset(canonicalLocal);
        if (canonicalStart < now.AddDays(-1) || canonicalStart > now.AddYears(5)) return;

        var canonicalTitle = match.Groups["title"].Value.Trim();
        canonicalTitle = TitleReminderTail.Replace(canonicalTitle, string.Empty, 1).Trim();
        canonicalTitle = canonicalTitle.Trim(' ', '-', '*', '>', '#', '•', '·', '\t', ':', '：');
        if (canonicalTitle.Length == 0) canonicalTitle = "日程";
        if (canonicalTitle.Length > 100) canonicalTitle = canonicalTitle[..100].Trim();

        if (!drafts.Any(d => d.StartAt == canonicalStart && d.Title == canonicalTitle))
            drafts.Add(new Draft(canonicalTitle, canonicalStart,
                ParseReminderMinutes(sourceLine, defaultReminderMinutes), hasTime));
    }

    public static bool LooksTemporal(string text)
    {
        return RelativeDate.IsMatch(text) || Weekday.IsMatch(text) ||
               FullDate.IsMatch(text) || MonthDay.IsMatch(text) ||
               SlashDate.IsMatch(text) || HyphenMonthDay.IsMatch(text) ||
               ColonTime.IsMatch(text) || ChineseTime.IsMatch(text) || Period.IsMatch(text);
    }

    private static IReadOnlyList<string> SplitClauses(string line)
    {
        if (!line.Contains('；') && !line.Contains(';'))
            return new[] { line };

        var parts = line.Split(new[] { '；', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => p.Length >= 2)
            .ToList();

        // Only split if at least 2 clauses look temporal; otherwise keep the full line as context.
        return parts.Count(LooksTemporal) >= 2 ? parts : new[] { line };
    }

    private static string ExtractHeadingSubject(string heading)
    {
        var bracket = Regex.Match(heading, @"^\[([^\]]+)\]");
        if (bracket.Success) return $"[{bracket.Groups[1].Value.Trim()}]";
        return heading.Length > 20 ? heading[..20].Trim() : heading;
    }

    private static string CleanTitle(string line, string? noteHeading)
    {
        var title = DirectivePrefix.Replace(line, string.Empty, 1);
        title = TitleLeadDate.Replace(title, string.Empty, 1);
        title = TitleLeadWeekdayParen.Replace(title, string.Empty, 1);
        title = TitleLeadTime.Replace(title, string.Empty, 1);
        title = TitleReminderTail.Replace(title, string.Empty, 1);
        title = title.Trim(' ', '-', '*', '>', '#', '•', '·', '\t', ':', '：', '。');
        if (title.StartsWith("起", StringComparison.Ordinal) && title.Length > 2)
            title = title[1..].Trim();

        if (!string.IsNullOrWhiteSpace(noteHeading) &&
            GenericLabelTitle.IsMatch(title) &&
            !title.Contains(noteHeading, StringComparison.OrdinalIgnoreCase))
        {
            title = $"{noteHeading} {title}";
        }

        return string.IsNullOrWhiteSpace(title) ? "日程" : title;
    }

    private static string CleanLine(string raw)
    {
        var line = raw.Replace('：', ':').Replace('　', ' ').Trim();
        line = Regex.Replace(line, @"^\s*(?:[-*+]\s*)?(?:\[[ xX]\]\s*)?", string.Empty);
        line = Regex.Replace(line, @"^\s*#{1,6}\s*", string.Empty);
        line = MarkdownDecor.Replace(line, string.Empty);
        line = Regex.Replace(line, @"\s+", " ");
        return line;
    }

    private static DateTime? ParseDate(string line, DateTimeOffset now, int? yearHint, out bool found, out int? explicitYear)
    {
        found = false;
        explicitYear = null;
        var today = now.Date;

        var full = FullDate.Match(line);
        if (full.Success &&
            int.TryParse(full.Groups["y"].Value, out var y) &&
            int.TryParse(full.Groups["m"].Value, out var mo) &&
            int.TryParse(full.Groups["d"].Value, out var d))
        {
            found = true;
            explicitYear = y;
            return SafeDate(y, mo, d);
        }

        var md = MonthDay.Match(line);
        if (md.Success &&
            int.TryParse(md.Groups["m"].Value, out var mm) &&
            int.TryParse(md.Groups["d"].Value, out var dd))
        {
            found = true;
            var year = yearHint ?? today.Year;
            var date = SafeDate(year, mm, dd);
            if (!yearHint.HasValue && date is not null && date.Value < today.AddDays(-30))
                date = SafeDate(today.Year + 1, mm, dd);
            return date;
        }

        var slash = SlashDate.Match(line);
        if (slash.Success &&
            int.TryParse(slash.Groups["m"].Value, out var sm) &&
            int.TryParse(slash.Groups["d"].Value, out var sd) &&
            sm is >= 1 and <= 12 && sd is >= 1 and <= 31)
        {
            found = true;
            var year = yearHint ?? today.Year;
            var date = SafeDate(year, sm, sd);
            if (!yearHint.HasValue && date is not null && date.Value < today.AddDays(-30))
                date = SafeDate(today.Year + 1, sm, sd);
            return date;
        }

        var hyphen = HyphenMonthDay.Match(line);
        if (hyphen.Success &&
            int.TryParse(hyphen.Groups["m"].Value, out var hm) &&
            int.TryParse(hyphen.Groups["d"].Value, out var hd) &&
            hm is >= 1 and <= 12 && hd is >= 1 and <= 31)
        {
            found = true;
            var year = yearHint ?? today.Year;
            var date = SafeDate(year, hm, hd);
            if (!yearHint.HasValue && date is not null && date.Value < today.AddDays(-30))
                date = SafeDate(today.Year + 1, hm, hd);
            return date;
        }

        var relative = RelativeDate.Match(line);
        if (relative.Success)
        {
            found = true;
            return relative.Groups["rel"].Value switch
            {
                "今天" or "今晚" or "今早" => today,
                "明天" or "明晚" or "明早" => today.AddDays(1),
                "后天" => today.AddDays(2),
                "大后天" => today.AddDays(3),
                _ => today
            };
        }

        var weekday = Weekday.Match(line);
        if (weekday.Success)
        {
            found = true;
            var target = weekday.Groups["day"].Value switch
            {
                "一" => DayOfWeek.Monday,
                "二" => DayOfWeek.Tuesday,
                "三" => DayOfWeek.Wednesday,
                "四" => DayOfWeek.Thursday,
                "五" => DayOfWeek.Friday,
                "六" => DayOfWeek.Saturday,
                "日" or "天" => DayOfWeek.Sunday,
                _ => DayOfWeek.Monday
            };
            var current = today.DayOfWeek;
            var delta = ((int)target - (int)current + 7) % 7;
            var prefix = weekday.Groups["prefix"].Value;
            if (prefix == "下") delta += 7;
            else if (prefix == "下下") delta += 14;
            else if (prefix is not ("本" or "这") && delta == 0) delta = 7;
            return today.AddDays(delta);
        }

        return null;
    }

    private static (int Hour, int Minute)? ParseTime(string line, out string periodHint)
    {
        periodHint = string.Empty;
        var periodMatch = Period.Match(line);
        if (periodMatch.Success) periodHint = periodMatch.Groups["p"].Value;
        else if (line.Contains("下午", StringComparison.Ordinal)) periodHint = "下午";
        else if (line.Contains("晚上", StringComparison.Ordinal)) periodHint = "晚上";
        else if (line.Contains("上午", StringComparison.Ordinal)) periodHint = "上午";

        var colon = ColonTime.Match(line);
        if (colon.Success &&
            int.TryParse(colon.Groups["h"].Value, out var ch) &&
            int.TryParse(colon.Groups["m"].Value, out var cm) &&
            ch is >= 0 and <= 23 && cm is >= 0 and <= 59)
        {
            return (ch, cm);
        }

        var chinese = ChineseTime.Match(line);
        if (chinese.Success && int.TryParse(chinese.Groups["h"].Value, out var hh) && hh is >= 0 and <= 23)
        {
            var minute = chinese.Groups["half"].Value == "半"
                ? 30
                : int.TryParse(chinese.Groups["m"].Value, out var mm) && mm is >= 0 and <= 59 ? mm : 0;
            return (hh, minute);
        }

        return null;
    }

    private static DateTimeOffset? BuildStart(DateTime? date, (int Hour, int Minute)? time, string periodHint,
        DateTimeOffset now, bool dateFound)
    {
        var today = now.Date;
        var day = date ?? today;
        var hour = time?.Hour;
        var minute = time?.Minute ?? 0;

        if (hour is null)
        {
            if (!dateFound) return null;
            hour = periodHint switch
            {
                "明早" or "今早" or "早上" => 8,
                "上午" => 10,
                "中午" => 12,
                "下午" => 15,
                "傍晚" => 18,
                "晚上" or "今晚" or "明晚" or "夜里" or "夜间" => 20,
                "凌晨" => 6,
                _ => 9
            };
        }
        else
        {
            var h = hour.Value;
            if (periodHint is "下午" or "傍晚" or "晚上" or "夜里" or "夜间" or "今晚" or "明晚")
            {
                if (h < 12) h += 12;
            }
            else if (periodHint is "中午" && h is >= 1 and <= 10)
            {
                h += 12;
            }
            else if (periodHint is "凌晨" && h == 12)
            {
                h = 0;
            }
            hour = h;
        }

        if (hour is < 0 or > 23) return null;
        var local = new DateTime(day.Year, day.Month, day.Day, hour.Value, minute, 0, DateTimeKind.Local);
        if (!dateFound && local < now.LocalDateTime)
            local = local.AddDays(1);

        return new DateTimeOffset(local);
    }

    private static int ParseReminderMinutes(string line, int fallback)
    {
        var match = Reminder.Match(line);
        if (!match.Success || !int.TryParse(match.Groups["n"].Value, out var n)) return fallback;
        var minutes = match.Groups["unit"].Value is "小时" or "钟头" ? n * 60 : n;
        return Math.Clamp(minutes, 1, 120);
    }

    private static DateTime? SafeDate(int year, int month, int day)
    {
        if (year is < 1900 or > 2200 || month is < 1 or > 12 || day < 1) return null;
        if (day > DateTime.DaysInMonth(year, month)) return null;
        return new DateTime(year, month, day);
    }
}
