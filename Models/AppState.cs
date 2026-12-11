using System.Text.Json.Serialization;

namespace CoTab.Models;

public sealed class AppState
{
    public int Version { get; set; } = 2;
    public SettingsModel Settings { get; set; } = new();
    public List<NoteModel> Notes { get; set; } = new();
    public List<SubBoardModel> Boards { get; set; } = new();
    public List<ScheduleEvent> ScheduleEvents { get; set; } = new();
    public List<string> ProcessedMailIds { get; set; } = new();
    public List<PendingMailSchedule> PendingMailSchedules { get; set; } = new();
    public WindowModel Window { get; set; } = new();
}

public enum AppMode
{
    Minimal,
    MultiBoard
}

public enum CloseAction
{
    MinimizeToTray,
    Exit
}

/// <summary>
/// Optional look-and-feel shipped with the app. <see cref="Classic"/> keeps the
/// original paper-like panel; <see cref="ClosureTerminal"/> paints the panel as a
/// 卫戍协议 terminal and adds the matching collapsed-state desk pet.
/// </summary>
public enum AppTheme
{
    Classic,
    ClosureTerminal
}

public sealed class SettingsModel
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppMode Mode { get; set; } = AppMode.Minimal;

    public string PanelColor { get; set; } = "#FFFFFF";
    public double PanelOpacity { get; set; } = 0.82;
    public bool BoardRailVisible { get; set; } = true;

    public string SettingsColor { get; set; } = "#3B3C42";
    public string CloseColor { get; set; } = "#3B3C42";
    public string AddColor { get; set; } = "#3B3C42";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PanelBackgroundStyle BackgroundStyle { get; set; } = PanelBackgroundStyle.Blank;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CloseAction CloseAction { get; set; } = CloseAction.MinimizeToTray;

    public string? BackgroundImagePath { get; set; }
    public double BackgroundImageOpacity { get; set; } = 0.9;

    public bool AutoHide { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;

    public bool TrashEnabled { get; set; } = true;
    public bool ConfirmTrashDelete { get; set; } = true;
    public bool TrayHintShown { get; set; }

    public string NoteFillColor { get; set; } = "#FFF1B8";
    public string NoteFontColor { get; set; } = "#3D382B";

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AppTheme Theme { get; set; } = AppTheme.Classic;

    // Desk pet: replaces the collapsed "page edge" tab with the 可露希尔 spine animation.
    // Its position is independent from the panel, so it needs its own saved spot.
    public bool PetEnabled { get; set; }
    public bool PetMusicEnabled { get; set; }
    public bool PetHasPosition { get; set; }
    // Kept only so old state files can be recognized and reset once. New pet
    // positions are WPF DIPs, which survive per-monitor DPI changes.
    public bool PetPositionPixels { get; set; }
    public bool PetPositionWpf { get; set; }
    public double PetLeft { get; set; }
    public double PetTop { get; set; }

    // AI assistant. The window is optional and quiet unless the user asks it something.
    public bool AiEnabled { get; set; }
    public bool AiCollapsed { get; set; }
    public string AiAssistantName { get; set; } = "可露希尔";
    public string AiEndpoint { get; set; } = "https://api.openai.com/v1";
    public string AiApiKey { get; set; } = string.Empty;
    public string AiAccentColor { get; set; } = "#FFD66B";
    /// <summary>True when the user picked an assistant accent after the last theme switch.</summary>
    public bool AiAccentCustom { get; set; }
    public string AiScheduleSoonColor { get; set; } = "#B07A7A";
    public string AiScheduleWeekColor { get; set; } = "#C2A878";
    public string AiScheduleLaterColor { get; set; } = "#8C9E86";
    public string AiModel { get; set; } = "gpt-4o-mini";
    public string AiSystemPrompt { get; set; } = string.Empty;
    public bool AiAutoSchedule { get; set; } = true;
    public bool AiAutoSuggestions { get; set; } = true;
    public int AiReminderMinutes { get; set; } = 15;

    // Fudan cloud mailbox (m.fudan.edu.cn) auto-sync & AI schedule extraction.
    public bool MailAutoCheckEnabled { get; set; }
    public string MailAddress { get; set; } = string.Empty;
    public string MailEncryptedPassword { get; set; } = string.Empty;
    public string MailImapHost { get; set; } = "imap.exmail.qq.com";
    public int MailImapPort { get; set; } = 993;
    public bool MailUseSsl { get; set; } = true;
    public int MailLookbackDays { get; set; } = 7;
    public string MailImportantKeywords { get; set; } = "考试,期末,期中,报告,答辩,作业,提交,DDL,截止,研工备忘";
    public string MailExcludeKeywords { get; set; } = "退订,广告,推广,抽奖,验证码";
    public string MailCustomRules { get; set; } = string.Empty;
}

public sealed class ScheduleEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string NoteId { get; set; } = string.Empty;
    public string? BoardId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset StartAt { get; set; }
    public bool HasTime { get; set; } = true;
    public int ReminderMinutes { get; set; } = 15;
    public bool Notified { get; set; }
    public DateTimeOffset? SnoozeUntil { get; set; }
    public string Source { get; set; } = "note";
}

public sealed class PendingMailSchedule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string MailKey { get; set; } = string.Empty;
    public string MailSubject { get; set; } = string.Empty;
    public string MailFrom { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset StartAt { get; set; }
    public bool HasTime { get; set; } = true;
    public bool IsImportant { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string NoteMarkdown { get; set; } = string.Empty;
}

public enum PanelBackgroundStyle
{
    Blank,
    Dots,
    Cross,
    Image
}

public sealed class WindowModel
{
    public bool HasPosition { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; } = 400;
    public double Height { get; set; } = 600;
}

public sealed class SubBoardModel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "新板块";
    public string Color { get; set; } = "#E9E3D5";
    public List<NoteModel> Notes { get; set; } = new();
}

public sealed class NoteModel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 184;
    public double Height { get; set; } = 184;
    public string Text { get; set; } = string.Empty;
    public string FillColor { get; set; } = "#FFF1B8";
    public string FontColor { get; set; } = "#3D382B";
    public bool Markdown { get; set; } = true;
}
