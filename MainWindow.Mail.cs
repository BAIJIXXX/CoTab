using System.Windows;
using System.Windows.Controls;
using CoTab.Helpers;
using CoTab.Models;
using CoTab.Services;

namespace CoTab;

public partial class MainWindow
{
    private bool _mailSyncRunning;
    private bool _mailPasswordDirty;
    private CancellationTokenSource? _mailSyncCts;

    private void StartMailSyncOnStartup()
    {
        if (_previewMode || !_state.Settings.MailAutoCheckEnabled) return;
        if (string.IsNullOrWhiteSpace(_state.Settings.MailAddress) ||
            string.IsNullOrWhiteSpace(_state.Settings.MailEncryptedPassword))
            return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(2200).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(async () =>
            {
                if (_closing) return;
                await RunMailSyncAsync(silentIfNoUpdates: true);
            });
        });
    }

    private void RefreshMailSettingsUi()
    {
        var s = _state.Settings;
        MailAutoCheckSwitch.IsChecked = s.MailAutoCheckEnabled;
        MailAddressBox.Text = s.MailAddress;
        MailImapHostBox.Text = string.IsNullOrWhiteSpace(s.MailImapHost) ? "imap.exmail.qq.com" : s.MailImapHost;
        MailImapPortBox.Text = (s.MailImapPort > 0 ? s.MailImapPort : 993).ToString();
        MailLookbackDaysBox.Text = Math.Clamp(s.MailLookbackDays, 1, 30).ToString();
        MailImportantKeywordsBox.Text = s.MailImportantKeywords;
        MailExcludeKeywordsBox.Text = s.MailExcludeKeywords;
        MailCustomRulesBox.Text = s.MailCustomRules;

        _mailPasswordDirty = false;
        MailPasswordBox.Password = FudanMailService.DecryptPassword(s.MailEncryptedPassword);
    }

    private void SaveMailSettingsFromUi()
    {
        if (_uiUpdating) return;
        var s = _state.Settings;
        s.MailAutoCheckEnabled = MailAutoCheckSwitch.IsChecked == true;
        s.MailAddress = MailAddressBox.Text.Trim();
        s.MailImapHost = string.IsNullOrWhiteSpace(MailImapHostBox.Text)
            ? "imap.exmail.qq.com"
            : MailImapHostBox.Text.Trim();
        if (int.TryParse(MailImapPortBox.Text.Trim(), out var port) && port is > 0 and <= 65535)
            s.MailImapPort = port;
        if (int.TryParse(MailLookbackDaysBox.Text.Trim(), out var days))
            s.MailLookbackDays = Math.Clamp(days, 1, 30);
        s.MailImportantKeywords = MailImportantKeywordsBox.Text.Trim();
        s.MailExcludeKeywords = MailExcludeKeywordsBox.Text.Trim();
        s.MailCustomRules = MailCustomRulesBox.Text.Trim();

        if (_mailPasswordDirty)
        {
            s.MailEncryptedPassword = FudanMailService.EncryptPassword(MailPasswordBox.Password);
            _mailPasswordDirty = false;
        }

        QueueSave();
    }

    private void MailSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_uiUpdating) return;
        SaveMailSettingsFromUi();
    }

    private void MailSetting_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_uiUpdating) return;
        SaveMailSettingsFromUi();
    }

    private void MailPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_uiUpdating) return;
        _mailPasswordDirty = true;
        SaveMailSettingsFromUi();
    }

    private async void MailTestButton_Click(object sender, RoutedEventArgs e)
    {
        SaveMailSettingsFromUi();
        MailTestButton.IsEnabled = false;
        MailSyncNowButton.IsEnabled = false;
        MailStatusText.Text = "正在连接复旦云邮箱...";

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var msg = await FudanMailService.TestConnectionAsync(_state.Settings, MailPasswordBox.Password, cts.Token);
            MailStatusText.Text = msg;
            ShowToast(msg);
        }
        catch (Exception ex)
        {
            StateStore.Log("复旦云邮箱测试连接失败: " + ex);
            MailStatusText.Text = "连接失败：" + ex.Message;
            ShowToast("邮箱连接失败");
        }
        finally
        {
            MailTestButton.IsEnabled = true;
            MailSyncNowButton.IsEnabled = true;
        }
    }

    private async void MailSyncNowButton_Click(object sender, RoutedEventArgs e)
    {
        SaveMailSettingsFromUi();
        await RunMailSyncAsync(silentIfNoUpdates: false);
    }

    private async Task RunMailSyncAsync(bool silentIfNoUpdates)
    {
        if (_mailSyncRunning) return;
        _mailSyncRunning = true;
        MailTestButton.IsEnabled = false;
        MailSyncNowButton.IsEnabled = false;
        if (!silentIfNoUpdates)
            MailStatusText.Text = "正在收取邮件并交给 AI 分析日程...";

        try
        {
            _mailSyncCts?.Cancel();
            _mailSyncCts?.Dispose();
            _mailSyncCts = new CancellationTokenSource(TimeSpan.FromSeconds(120));

            var plainPassword = MailPasswordBox.Password;
            var result = await Task.Run(
                () => FudanMailService.SyncRecentEmailsAsync(_state, plainPassword, _mailSyncCts.Token),
                _mailSyncCts.Token);

            var addedPending = ApplyMailSyncResult(result);
            var summary = addedPending > 0
                ? $"已检查 {result.CheckedCount} 封新邮件：发现 {addedPending} 条待确认日程，已发到助手对话框"
                : $"已检查 {result.CheckedCount} 封新邮件：暂无新的未过期日程";
            MailStatusText.Text = summary;
            if (!silentIfNoUpdates || addedPending > 0)
            {
                if (addedPending > 0 && !AiEnabled)
                {
                    ShowToast($"收到 {addedPending} 条新邮件日程待确认 · 点击打开助手", () =>
                    {
                        SetAiEnabled(true);
                        ShowAssistant(openSettings: false, activate: true);
                        _assistantWindow?.ShowChatTab();
                        _assistantWindow?.PresentPendingMailSchedules();
                    });
                }
                else
                {
                    ShowToast(summary);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (!silentIfNoUpdates) MailStatusText.Text = "邮件检查已取消或超时";
        }
        catch (Exception ex)
        {
            StateStore.Log("复旦云邮箱同步失败: " + ex);
            if (!silentIfNoUpdates)
            {
                MailStatusText.Text = "同步失败：" + ex.Message;
                ShowToast("邮箱同步失败");
            }
        }
        finally
        {
            _mailSyncRunning = false;
            MailTestButton.IsEnabled = true;
            MailSyncNowButton.IsEnabled = true;
        }
    }

    private int ApplyMailSyncResult(MailSyncResult result)
    {
        foreach (var id in result.NewlyProcessedIds)
        {
            if (!_state.ProcessedMailIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                _state.ProcessedMailIds.Add(id);
        }
        if (_state.ProcessedMailIds.Count > 500)
            _state.ProcessedMailIds = _state.ProcessedMailIds.Skip(_state.ProcessedMailIds.Count - 500).ToList();

        var now = DateTimeOffset.Now;
        _state.PendingMailSchedules.RemoveAll(p => !FudanMailService.IsUpcomingEvent(p.StartAt, p.HasTime, now));

        var addedPending = 0;
        foreach (var item in result.PendingSchedules)
        {
            if (!FudanMailService.IsUpcomingEvent(item.StartAt, item.HasTime, now)) continue;
            var dup = _state.PendingMailSchedules.Any(p =>
                string.Equals(p.MailKey, item.MailKey, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Title, item.Title, StringComparison.OrdinalIgnoreCase) &&
                p.StartAt == item.StartAt);
            if (dup) continue;

            _state.PendingMailSchedules.Add(item);
            addedPending++;
        }

        if (result.NewlyProcessedIds.Count > 0 || addedPending > 0)
            QueueSave();

        if (addedPending > 0 && AiEnabled)
        {
            ShowAssistant(openSettings: false, activate: false);
            _assistantWindow?.ShowChatTab();
            _assistantWindow?.PresentPendingMailSchedules();
        }

        return addedPending;
    }

    public void ConfirmMailSchedule(PendingMailSchedule item, bool addToNote)
    {
        _state.PendingMailSchedules.RemoveAll(p => string.Equals(p.Id, item.Id, StringComparison.OrdinalIgnoreCase));

        string noteId = $"mail:{item.MailKey}";
        string? boardId = null;

        if (addToNote)
        {
            StateStore.SyncSharedPrimaryBoard(_state);
            List<NoteModel> owner;
            SubBoardModel? targetBoard = null;
            if (IsMultiBoard)
            {
                targetBoard = _activeBoard
                    ?? (_state.Boards.Count > 0 ? _state.Boards[0] : null);
                if (targetBoard == null)
                {
                    targetBoard = new SubBoardModel
                    {
                        Title = "默认板块",
                        Color = ColorUtil.ToHex(DefaultBoardColor()),
                        Notes = _state.Notes
                    };
                    _state.Boards.Add(targetBoard);
                }
                owner = targetBoard.Notes;
                boardId = targetBoard.Id;
            }
            else
            {
                owner = _state.Notes;
                if (_state.Boards.Count > 0)
                    boardId = _state.Boards[0].Id;
            }

            var canvas = targetBoard == null || ReferenceEquals(targetBoard, _activeBoard) ? ActiveCanvas : null;
            var canvasWidth = canvas != null && canvas.ActualWidth > 0 ? canvas.ActualWidth : Math.Max(180, Width - 56);
            var canvasHeight = canvas != null && canvas.ActualHeight > 0 ? canvas.ActualHeight : Math.Max(140, Height - 120);
            var noteWidth = Math.Clamp(210, 140, Math.Max(140, canvasWidth - 8));
            var noteHeight = Math.Clamp(200, 110, Math.Max(110, canvasHeight - 8));

            var model = new NoteModel
            {
                Text = string.IsNullOrWhiteSpace(item.NoteMarkdown) ? item.Title : item.NoteMarkdown,
                FillColor = _state.Settings.NoteFillColor,
                FontColor = _state.Settings.NoteFontColor,
                Markdown = true,
                Width = noteWidth,
                Height = noteHeight,
                X = Math.Clamp((canvasWidth - noteWidth) / 2, 0, Math.Max(0, canvasWidth - noteWidth)),
                Y = Math.Clamp((canvasHeight - noteHeight) / 2, 0, Math.Max(0, canvasHeight - noteHeight))
            };
            owner.Add(model);
            noteId = model.Id;

            if (canvas != null && (!IsMultiBoard || ReferenceEquals(targetBoard, _activeBoard)))
            {
                var note = CreateNote(model);
                Canvas.SetLeft(note, model.X);
                Canvas.SetTop(note, model.Y);
                canvas.Children.Add(note);
                _notes.Add(note);
                AnimateNoteIn(note, 0);
            }
        }

        _state.ScheduleEvents.Add(new ScheduleEvent
        {
            NoteId = noteId,
            BoardId = boardId,
            Title = item.Title,
            StartAt = item.StartAt,
            HasTime = item.HasTime,
            ReminderMinutes = _state.Settings.AiReminderMinutes,
            Notified = false,
            Source = "mail"
        });

        if (IsMultiBoard && !IsBoardOpen) BuildBoardHome();
        UpdateBoardHeader();
        UpdateEmptyHint();
        QueueSave();
        _assistantWindow?.RefreshSchedule();
        ShowToast(addToNote ? $"已加入便签与日程：{item.Title}" : $"已加入日程：{item.Title}");
    }

    public void DismissMailSchedule(PendingMailSchedule item)
    {
        _state.PendingMailSchedules.RemoveAll(p => string.Equals(p.Id, item.Id, StringComparison.OrdinalIgnoreCase));
        QueueSave();
    }
}
