using System.Diagnostics;
using Hotline.Core.Backends;
using Hotline.Core.Chat;
using Hotline.Core.Plugins;
using Hotline.Core.Diagnostics;
using Hotline.Core.Settings;
using Hotline.Core.State;
using Hotline.Core.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Hotline.App.Chat;

/// <summary>
/// Coordinates the chat panel: builds its parts (message box, attachments, transcript, notices, voice, recent chats),
/// routes chat events to them and runs the send flow. Each part does one job; this class only connects them.
/// All members run on the UI thread.
/// </summary>
internal sealed class ChatPresenter
{
    private readonly PopupWindow _popup;
    private readonly ChatController _chat;
    private readonly HotlineSettings _settings;
    private readonly SettingsStore _store;
    private readonly StateStore _state;
    private readonly FileLog _log;
    private readonly string _dataDirectory;
    private readonly PanelTheme _theme;
    private readonly NoticeArea _notices;
    private readonly UiTasks _tasks;
    private readonly AttachmentPanel _attachments;
    private readonly TranscriptView _transcript;
    private readonly Composer _composer;
    private readonly VoiceInput _voice;
    private readonly RecentChatsMenu _recent;
    private readonly SendRouter _router;
    private readonly MemoryStore _memory;
    private readonly PanelSelfTest _selfTest;
    private readonly FirstRunNote _firstRun;
    private readonly SupportNote _support;
    private readonly AnswerNotifier _notifier;
    private readonly ToolbarCustomActions _customButtons;
    private readonly ChatExporter _exporter;
    private readonly ContextMeterView _meter;
    private readonly UsageMeterView _usage;
    private readonly Dictionary<string, string> _answerBackends = [];
    private string? _chatTitle;
    private string? _lastLook;
    private readonly DraftPolicy _draft = new();
    private long _preparingFor; // the destination the running preparation is for
    private int _transcriptVersion;
    private Task _transcriptRestore = Task.CompletedTask;
    private const string EditTag = "edit-message";

    private sealed record StagedAction(string Command, IReadOnlyList<Attachment> Attachments, string? Tag = null);

    /// <summary>Raised when an answer starts or finishes streaming (the bottom-bar pickers lock meanwhile).</summary>
    public event Action<bool>? BusyChanged;
    public event Action? SettingsRequested;

    /// <summary>Retained for caller wiring; notes and saved panel spots now write state.json directly.</summary>
    public Action<Action<HotlineSettings>>? UpdateSettings { get; set; }

    /// <summary>hotline://grips: shows the Alt grips on the open panel until hidden again (tests, screenshots).</summary>
    internal void ShowGrips(bool show) => _grips.Force(show);
    private PanelGrips _grips = null!;
    public bool IsBusy { get; private set; }

    /// <summary>Recent conversations from the history (set by the app; null when history is off).</summary>
    public Func<int, IReadOnlyList<HistoryStore.Summary>>? RecentChats { get => _recent.Source; set => _recent.Source = value; }

    /// <summary>The saved chats (set by the app; null when history is off): pinning, searching their messages, exporting.</summary>
    public HistoryStore? History
    {
        set
        {
            _recent.SetPinned = value is null ? null : value.SetPinned;
            _recent.SearchText = value is null ? null : value.Search;
            _exporter.History = value;
        }
    }

    /// <summary>"Continue this chat in ▸" targets (set by App).</summary>
    internal ContinueIn? ContinueIn { get => _recent.ContinueIn; set => _recent.ContinueIn = value; }

    public ChatPresenter(PopupWindow popup, ChatController chat, AttachmentTray tray, HotlineSettings settings, SettingsStore store, FileLog log,
        string dataDirectory, StateStore state, PluginSession plugins, LocalServers localServers)
    {
        (_popup, _chat, _settings, _store, _log, _dataDirectory, _state) = (popup, chat, settings, store, log, dataDirectory, state);
        _theme = new PanelTheme(settings, OpenLink);
        _notices = new NoticeArea(popup, log);
        _tasks = new UiTasks(log, _notices);
        var visuals = new AttachmentVisuals(_theme, _notices, log);
        _attachments = new AttachmentPanel(popup, tray, settings, _notices, visuals, _theme, _tasks, log, plugins, () => chat.DestinationVersion);
        _transcript = new TranscriptView(popup, _theme, visuals, _notices, id => _tasks.Run("retry", () => RetryAsync(id)),
            () => (_settings.Chat.ThinkingIndicator, _settings.Chat.ThinkingDelayMs));
        var actions = new QuickActions(Path.Combine(dataDirectory, "actions"));
        try { actions.EnsureDefaults(); } // first run writes the defaults
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log.Error("quick actions setup failed", ex); }
        _router = new SendRouter(actions);
        _memory = new MemoryStore(Path.Combine(dataDirectory, "memory.md"));
        _composer = new Composer(popup, _theme, actions, _tasks, () => settings.Chat.ResumeWhileTyping);
        _voice = new VoiceInput(popup, _composer, _notices, settings, _tasks, log);
        popup.KeepOnKeyPress = () => _voice.Active || settings.Activation.Tap != Hotline.Core.Activation.KeyAction.TogglePopup;
        _recent = new RecentChatsMenu(popup, chat, _notices, dataDirectory, log, () => settings.Chat.HistoryListSize);
        _firstRun = new FirstRunNote(popup, _notices, state);
        _support = new SupportNote(popup, _notices, settings, state);
        _notifier = new AnswerNotifier(popup, settings, log);
        _exporter = new ChatExporter(popup, chat, settings, _notices, log, CurrentChatTitle);
        _meter = new ContextMeterView(popup, chat, settings, _notices, localServers, _tasks);
        _usage = new UsageMeterView(popup, chat, _notices, plugins, () => _settings.Chat.UsageRing, () => _settings.Chat.UsageMeter, _tasks);
        _recent.ExportRequested = id => _tasks.Run("export a chat", () => _exporter.ExportAsync(id));
        _customButtons = new ToolbarCustomActions(_composer, actions, () => _attachments.Items.Count > 0, _notices,
            () => _tasks.Run("send", () => SendAsync(plain: true)), _attachments.RequestPluginText, log);
        _selfTest = new PanelSelfTest(popup, _transcript, _composer, settings, log, OnChatEvent, () => { _lastLook = null; ApplyAppearance(); }, NewChat,
            (text, app) => _attachments.AttachSelection(text, app), () => _attachments.TakeAll())
        {
            SnapshotDirectory = Path.Combine(dataDirectory, "logs"),
        };
    }

    public void Initialize()
    {
        ApplyAppearance();
        _transcript.Initialize();
        _transcript.EditRequested = BeginEdit;
        _transcript.RegenerateRequested = Regenerate;
        _composer.Initialize();
        _attachments.Initialize();
        _voice.Initialize();
        _recent.Initialize();
        _firstRun.Initialize();
        _support.Initialize();
        _notifier.Initialize();
        _meter.Initialize();
        _usage.Initialize();

        _chat.Event += e => _tasks.Guard("chat event", () => OnChatEvent(e));
        _chat.Event += e => { if (e is not (AssistantDelta or AssistantStatus or AssistantStarted)) _tasks.Guard("context meter", _meter.Refresh); };
        _chat.Event += e => { if (e is AssistantCompleted or AssistantFailed) _tasks.Guard("usage meter", _usage.Refresh); };
        _composer.SendRequested += OnEnter;
        _composer.SendButtonClicked += () => { if (_chat.IsBusy) _chat.Cancel(); else _tasks.Run("send", SendAsync); }; // Stop while answering
        _popup.Root.PreviewKeyDown += OnPanelKey;
        _composer.PreviousChatRequested += () => _recent.Show(""); // the history list, on the last chat
        _composer.ResumeTyped += query => { _composer.Text = ""; _recent.Show(query, fromTyping: true); }; // "/resume ": search in the list
        _voice.SendRequested += () => _tasks.Run("send", SendAsync);
        _popup.NewChatRequested += NewChat;
        _popup.PinButton.Checked += (_, _) => { _popup.Pinned = true; _popup.PinButton.Content = Glyphs.Pinned; };
        _popup.PinButton.Unchecked += (_, _) => { _popup.Pinned = false; _popup.PinButton.Content = Glyphs.Pin; _popup.ForgetSessionSpot(); };
        _popup.DirectionChanged += up => PanelLayout.Apply(_popup, up);
        _grips = new PanelGrips(_popup, _log)
        {
            SaveAsDefault = () =>
            {
                var spot = _popup.CurrentSpot();
                if (_state.SavePanelSpot(spot))
                {
                    _popup.RefreshSavedSpot();
                    _log.Info($"saved as default to state.json: {spot.Anchor?.Value.Monitor} {spot.Anchor?.Value.X:0.###},{spot.Anchor?.Value.Y:0.###} width {spot.Width?.Value} chat {spot.ChatHeight?.Value.ToString() ?? "auto"}");
                    Notice(Strings.Grip_Saved, InfoBarSeverity.Success);
                }
                else
                {
                    _log.Error("saving default panel spot to state.json failed");
                }
            },
        };
        _grips.Initialize();
        _selfTest.ShowGrips = _grips.SetVisible;
        _popup.NewChatButton.Click += (_, _) => NewChat();
        _popup.CopyLastAnswerButton.Click += (_, _) => _transcript.CopyLastAnswer();
        _popup.ReadAnswerButton.Click += (_, _) =>
        {
            var text = Hotline.Core.Text.NotificationText.Spoken(_transcript.LastAnswerText() ?? "", 2000, Strings.Narrator_More);
            Announce(text.Length > 0 ? text : Strings.Narrator_NothingToRead, urgent: false); // nothing speakable (a picture only) reads as none
        };
        _popup.CustomButtonClicked += _customButtons.Run;
        _popup.SettingsButton.Click += (_, _) => { if (SettingsRequested is null) OpenSettingsFolder(); else SettingsRequested(); };
        _popup.MessagesPanel.SizeChanged += (_, _) => ReportHeight();
        _popup.NoticesPanel.SizeChanged += (_, _) => ReportHeight();
        // The whole bar (top row + message box) and the bottom row: toolbar.json can move buttons between the rows.
        _popup.BarStack.SizeChanged += (_, _) => ReportHeight();
        _popup.Toolbar.SizeChanged += (_, _) => ReportHeight();
        _log.Info("chat view ready");
    }

    /// <summary>Recomputes the look from the live settings and re-renders what's shown when it changed.</summary>
    public void ApplyAppearance()
    {
        // Settings changed, also when another connection is picked: a send prepared for the old one is stopped.
        if (_draft.Preparing && _preparingFor != _chat.DestinationVersion) _draft.CancelPreparation();
        _popup.SetToolbarShortcuts(_settings.Chat);
        _theme.Update();
        if (_theme.Backdrop == BackdropKind.Solid)
            _popup.Root.Background = PanelTheme.Brush(_theme.Tokens.SolidBackground); // follows the chosen theme, not the OS theme
        _popup.SetToolbarAccent(_theme.Tokens.Accent);
        _composer.ApplyAppearance();
        if (_lastLook is not null && _theme.Look != _lastLook) _transcript.Rebuild();
        _lastLook = _theme.Look;
        _meter?.Refresh(); // a connection's contextWindow may have changed
        _usage?.Refresh(); // or its type
    }

    public void RefreshPlugins() => _usage.RefreshPlugins();

    public void NewChat()
    {
        if (_chat.IsRewinding) { Refuse(Strings.Recent_Busy); return; }
        _draft.CancelPreparation(); // PDF pages or OCR for the old chat stop; a send right after isn't swallowed
        _chat.NewChat();
        _attachments.TakeAll();
    }

    // ---- what the rest of the app calls ---------------------------------------------------------

    internal void Notice(string message, InfoBarSeverity severity) => _notices.Show(message, severity);

    internal NoticeArea Notices => _notices;

    /// <summary>A send with no connection chosen yet (first run): App shows the connection chooser.</summary>
    public Action? ConnectionMissing { get; set; }

    internal Task<ToolDecision> AskToolApprovalAsync(ToolCallRequest request, CancellationToken ct) => _notices.AskToolApprovalAsync(request, ct);

    public void AttachSelection(string text, string? app) => _attachments.AttachSelection(text, app);

    public void Voice(VoiceCommand command) => _voice.Handle(command);

    public Task<string> VoiceSelfTestAsync() => WindowsSpeech.CheckAsync();

    /// <summary>
    /// Stages an App Action on its own when a Windows quick action arrives during a draft.
    /// With an empty draft, an eligible Windows quick action can send at once.
    /// </summary>
    public void RunAppAction(Hotline.Core.Activation.AppActionRequest action) => _tasks.Run("run the action", async () =>
    {
        var destination = _chat.DestinationVersion;
        var hadDraft = HasDraft;
        var wasEditing = _draft.IsEditing;
        Attachment? image = null;
        if (action.ImagePath is { } path && new FileInfo(path).Length <= Hotline.App.ActivationRouter.MaxActionImageBytes)
        {
            var bytes = await File.ReadAllBytesAsync(path);
            image = await _attachments.CreateFromBytesAsync($"image-{DateTime.Now:HHmmss}{Path.GetExtension(path)}", null, bytes);
            if (Hotline.App.ActivationRouter.IsOwnActionImage(path))
                try { File.Delete(path); } catch (IOException) { } // our copy; the original stays where it was
        }
        if (destination != _chat.DestinationVersion) { ShowDestinationChanged(); return; }
        var delivery = AppActionRouting.Route(action, hadDraft || HasDraft, wasEditing || _draft.IsEditing);
        if (delivery != AppActionDelivery.Compose)
        {
            var inputs = new List<Attachment>(2);
            if (action.TextAttachment() is { } selection) inputs.Add(selection);
            if (image is not null) inputs.Add(image);
            var command = action.DraftAfter("");
            // Always a staged notice: a send that goes through removes it, and one that is refused (no connection, OCR
            // unavailable, the chat changed) leaves it with its Send button instead of losing the action.
            var tag = "app-action-" + Ids.New();
            var staged = new StagedAction(command, inputs, tag);
            var label = command.Length > 0 ? command : inputs.FirstOrDefault()?.Name ?? Strings.Attach_Selection;
            _notices.ShowTagged(tag, null, label, InfoBarSeverity.Informational, closable: true,
                action: (Strings.Bar_CustomSend, () => _tasks.Run("send the action", () => SendAsync(plain: false, staged: staged))));
            if (delivery == AppActionDelivery.Send && !_chat.IsBusy) await SendAsync(plain: false, staged: staged);
            return;
        }

        _attachments.AttachActionText(action);
        if (image is not null) _attachments.Add(image);
        var draft = action.DraftAfter(_composer.Text);
        if (draft != _composer.Text) _composer.Text = draft;
    });

    private bool HasDraft => _draft.HasDraft(_composer.Text, _attachments.Items.Count > 0, _voice.Active);

    private void ShowDestinationChanged() =>
        _notices.Show(Strings.Chat_SendDestinationChanged, InfoBarSeverity.Warning);

    public void Demo(string? scene) => _ = _selfTest.DemoAsync(scene);

    /// <param name="allowed">The link's options that may run (SelfTestOptions.Resolve: gated ones need the marker file).</param>
    public void SelfTest(IReadOnlyList<string> allowed) =>
        _ = _selfTest.RunAsync(allowed.Contains("memory"), allowed.Contains("memorykinds"));

    // ---- sending ----------------------------------------------------------------------------------

    /// <summary>Enter sends, but never stops an answer (that's the stop shortcut or the Stop button).</summary>
    private void OnEnter()
    {
        if (_chat.IsRewinding) { Refuse(Strings.Recent_Busy); return; }
        if (_chat.IsBusy)
        {
            var shortcut = _popup.ToolbarShortcuts.GetValueOrDefault("stop", "");
            _notices.ShowTagged("stop-hint", null, shortcut.Length > 0 ? L.F(Strings.Chat_StillAnswering, shortcut) : Strings.Bar_StillAnsweringNoShortcut,
                InfoBarSeverity.Informational, closable: true);
            return;
        }
        _tasks.Run("send", SendAsync);
    }

    /// <summary>Panel shortcuts run before text editing; Stop has priority while an answer is being written.</summary>
    private void OnPanelKey(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        var held = HeldModifiers();
        var rightAlt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.RightMenu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (Hotline.Core.Activation.PanelKeyRouter.Route((uint)e.Key, (uint)e.OriginalKey, held, e.KeyStatus.WasKeyDown, rightAlt,
            _popup.IsComposing, _chat.IsBusy || _draft.Preparing, _popup.ToolbarShortcuts))
        {
            case Hotline.Core.Activation.PanelKeyAction.Stop:
                _chat.Cancel();
                _draft.CancelPreparation(); // also stops preparing PDF pages and OCR
                _notices.Remove("stop-hint");
                e.Handled = true; // e.g. Esc stops instead of hiding the panel
                break;
            case Hotline.Core.Activation.PanelKeyAction.Invoke invoke:
                e.Handled = true;
                _tasks.Guard("toolbar shortcut " + invoke.Id, () => _popup.InvokeToolbarShortcut(invoke.Id));
                break;
        }
    }

    private static Hotline.Core.Activation.HotkeyModifiers HeldModifiers()
    {
        static bool Down(VirtualKey k) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(k).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var held = Hotline.Core.Activation.HotkeyModifiers.None;
        if (Down(VirtualKey.Control)) held |= Hotline.Core.Activation.HotkeyModifiers.Control;
        if (Down(VirtualKey.Shift)) held |= Hotline.Core.Activation.HotkeyModifiers.Shift;
        if (Down(VirtualKey.Menu)) held |= Hotline.Core.Activation.HotkeyModifiers.Alt;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) held |= Hotline.Core.Activation.HotkeyModifiers.Win;
        return held;
    }

    private Task SendAsync() => SendAsync(plain: false);

    /// <param name="plain">Send the box as text, never as a command (a custom button's text from toolbar.json).</param>
    /// <param name="staged">A Windows quick action with its own draft and attachments.</param>
    private async Task SendAsync(bool plain, StagedAction? staged = null)
    {
        if (_chat.IsBusy) return; // stopping is the Stop button's or the stop shortcut's job, never a send's
        if (_draft.Preparing) return; // a second Enter/click while OCR or PDF pages run
        if (_voice.Active)
        {
            if (staged is null) await _voice.FinishAndSendAsync(); // it sends once the dictation is final
            return;
        }
        if (string.IsNullOrEmpty(_chat.BackendId)) { ConnectionMissing?.Invoke(); return; } // the text stays in the box
        var typed = staged?.Command ?? _composer.Text;
        var snapshot = staged?.Attachments ?? _attachments.Items.ToArray();
        var hasAttachments = snapshot.Count > 0;
        var fromBox = staged is null;
        void ClearDraft()
        {
            if (staged?.Tag is { } tag) _notices.Remove(tag);
            else if (DraftPolicy.ShouldClearText(fromBox, typed, _composer.Text)) _composer.Text = "";
        }
        switch (plain ? SendRouter.Plain(typed, hasAttachments) : _router.Route(typed, hasAttachments))
        {
            case SendRoute.Nothing:
                return;
            case SendRoute.Remember { Fact: "" }:
                _notices.Show(Strings.Chat_RememberWhat, InfoBarSeverity.Warning);
                return;
            case SendRoute.Remember r:
                if (_memory.Append(r.Fact))
                {
                    ClearDraft();
                    _notices.Show(Strings.Chat_Remembered, InfoBarSeverity.Success);
                }
                else _notices.Show(L.F(Strings.Chat_NotRemembered, MemoryStore.MaxFactChars), InfoBarSeverity.Warning);
                return;
            case SendRoute.Resume r:
                ClearDraft();
                _recent.Show(r.Query); // the history list, filtered by the words
                return;
            case SendRoute.NeedsText n:
                _notices.Show(L.F(Strings.Chat_ActionNeedsText, n.Action), InfoBarSeverity.Warning);
                return;
            case SendRoute.Message m:
                await SendMessageAsync(m, snapshot, () =>
                {
                    if (fromBox) _attachments.Consume(snapshot);
                    ClearDraft();
                }, fromBox);
                return;
        }
    }

    /// <param name="fromBox">Whether the message came from the composer and can replace its edit target.</param>
    private async Task SendMessageAsync(SendRoute.Message message, IReadOnlyList<Attachment> snapshot, Action commitDraft, bool fromBox)
    {
        var editing = _draft.EditTargetForSend(fromBox);
        var attachments = await PrepareAttachmentsAsync(snapshot);
        if (attachments is null || !_draft.HasSameEditTarget(fromBox, editing)) return;
        _log.Info($"chat send via {_chat.BackendId}: {message.Text.Length} chars, {attachments.Count} attachment(s)");
        if (editing is not null)
        {
            if (!_chat.CanRewind(editing, out var reason)) { Refuse(reason); return; }
            _log.Info("chat edit and resend");
            SetBusy(true); // the bar is locked while the history is rewritten: the turn goes to the connection shown now
            var rewound = await _chat.RewindAndSendAsync(editing, message.Text, attachments, () =>
            {
                commitDraft();
                _draft.EditTarget = null;
                _notices.Remove(EditTag);
            });
            SetBusy(_chat.IsBusy); // the turn has ended (or never began): the bar follows the controller
            if (!rewound) ShowRewindFailure();
            return;
        }
        commitDraft();
        await _chat.SendAsync(message.Text, attachments);
    }

    private async Task<IReadOnlyList<Attachment>?> PrepareAttachmentsAsync(IReadOnlyList<Attachment> snapshot)
    {
        var destination = _chat.DestinationVersion;
        var transcriptRestore = _transcriptRestore;
        var conversation = _chat.ConversationId;
        var preparation = _draft.BeginPreparation();
        _preparingFor = destination;
        try
        {
            var prepared = await _attachments.PrepareForSendAsync(snapshot, _chat.CurrentCapabilities, preparation.Token);
            if (prepared.Attachments is not null) await transcriptRestore; // show restored messages before appending the new turn
            if (preparation.Token.IsCancellationRequested) return Stopped(); // a new chat, another connection or Stop: the draft stays
            switch (DraftPolicy.CheckPreparation(destination, _chat.DestinationVersion, prepared.Attachments is not null, _chat.IsBusy))
            {
                case DraftPolicy.PreparationResult.DestinationChanged: ShowDestinationChanged(); return null;
                case DraftPolicy.PreparationResult.Busy: Refuse(Strings.Recent_Busy); return null;
            }
            if (prepared.Attachments is null) return null;
            if (!_chat.CanAccept(prepared.Attachments, out var reason))
            {
                _notices.Show(reason!, InfoBarSeverity.Warning); // draft stays in the box
                return null;
            }
            _attachments.ShowPreparedNotes(prepared);
            return prepared.Attachments;
        }
        catch (OperationCanceledException) when (preparation.Token.IsCancellationRequested)
        {
            return Stopped();
        }
        finally { _draft.EndPreparation(preparation); }

        IReadOnlyList<Attachment>? Stopped()
        {
            _log.Info("attachment preparation stopped");
            // Another connection in the same chat: say why nothing was sent (a new chat starts clean instead).
            if (destination != _chat.DestinationVersion && conversation == _chat.ConversationId) ShowDestinationChanged();
            return null;
        }
    }

    private async Task RetryAsync(string questionId)
    {
        if (_chat.FailedQuestion is not { } question || question.Id != questionId || !CanChangeTurns()) return;
        var prepared = await PrepareAttachmentsAsync(question.Attachments);
        if (prepared is null || _chat.FailedQuestion?.Id != questionId) return;
        _transcript.ReplaceFailedAnswer(questionId);
        await _chat.RetryAsync(questionId, prepared);
    }

    /// <summary>An answer as a screen reader hears it: plain text, cut after about 2,000 characters.</summary>
    private static string Spoken(string markdown)
    {
        var text = Hotline.Core.Text.NotificationText.Spoken(markdown, 2000, Strings.Narrator_More);
        return text.Length > 0 ? text : Strings.Notify_AnswerReady;
    }

    /// <summary>
    /// Tells a screen reader that an answer finished or failed, only while the panel is in front (behind another app, the
    /// notifyWhenDone toast says it instead; off screen, a self-test is running).
    /// </summary>
    private void Announce(string text, bool urgent)
    {
        if (!_popup.IsInFront) return;
        try
        {
            var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(_popup.Input)
                ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(_popup.Input);
            peer?.RaiseNotificationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
                urgent ? Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent
                    : Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.MostRecent, text, "hotline-answer");
        }
        catch (Exception ex) { _log.Error("announcing an answer failed", ex); }
    }

    // ---- edit and resend, regenerate --------------------------------------------------------------

    /// <summary>✎ on a message: its text and files go back in the box; sending replaces it and everything after it.</summary>
    private void BeginEdit(ChatMessage message)
    {
        if (!CanChangeTurns() || !_chat.CanRewind(message.Id, out var reason) && Refuse(reason)) return;
        if (!_draft.IsEditing && HasDraft)
        {
            _notices.Show(Strings.Chat_EditDraftFirst, InfoBarSeverity.Informational); // never throw away what's being written
            return;
        }
        if (EditHasUnsentChanges()) return; // another ✎ must not replace an edit that was changed
        _attachments.TakeAll();
        foreach (var a in OcrPlan.AttachmentsForEdit(message.Attachments)) _attachments.Add(a);
        _composer.Text = message.Typed ?? message.Text;
        _draft.BeginEdit(message.Id, _composer.Text, _attachments.Items.Select(a => a.Id));
        var note = message.MissingAttachments.Count == 0 ? Strings.Chat_Editing
            : Strings.Chat_Editing + " " + L.F(Strings.Chat_EditingMissingFiles, string.Join(", ", message.MissingAttachments));
        _notices.ShowTagged(EditTag, null, note, InfoBarSeverity.Informational, closable: false, action: (Strings.Common_Cancel, CancelEdit));
        _popup.Input.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// Not while an answer streams, a message is being prepared for sending, or a reopened chat's messages are still being
    /// shown (a rewind would race them).
    /// </summary>
    private bool CanChangeTurns()
    {
        if (_draft.CanChangeTurns(_chat.IsBusy, _transcriptRestore.IsCompleted)) return true;
        _notices.Show(Strings.Recent_Busy, InfoBarSeverity.Informational);
        return false;
    }

    /// <summary>Says why a message can't be changed; true (refused) always.</summary>
    private bool Refuse(string? reason)
    {
        _notices.Show(reason ?? Strings.Chat_EditGone, InfoBarSeverity.Informational); // no reason: not in the chat (a failed turn)
        return true;
    }

    /// <summary>An edit in progress was changed: replacing it (another edit, a regenerate) would lose that work.</summary>
    private bool EditHasUnsentChanges()
    {
        if (!_draft.IsEditDirty(_composer.Text, _attachments.Items.Select(a => a.Id))) return false;
        _notices.Show(Strings.Chat_EditUnsent, InfoBarSeverity.Informational);
        return true;
    }

    private void CancelEdit()
    {
        if (!_chat.IsRewinding) ClearEdit();
    }

    private void ClearEdit()
    {
        if (!_draft.IsEditing) return;
        _draft.EditTarget = null;
        _notices.Remove(EditTag);
        _composer.Text = "";
        _attachments.TakeAll();
    }

    private void Regenerate(string answerId)
    {
        if (!CanChangeTurns() || !_chat.CanRegenerate(answerId, out var reason) && Refuse(reason)) return;
        if (EditHasUnsentChanges()) return; // regenerating drops the edit
        _log.Info("chat regenerate");
        _tasks.Run("regenerate", async () =>
        {
            SetBusy(true);
            var rewound = await _chat.RegenerateAsync(answerId, ClearEdit);
            SetBusy(_chat.IsBusy);
            if (!rewound) ShowRewindFailure();
        });
    }

    private void ShowRewindFailure() => _notices.Show(Strings.Chat_EditFailed, InfoBarSeverity.Warning);

    // ---- chat events ------------------------------------------------------------------------------

    private ReportTarget? ReportFor(string? backendId) =>
        _settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, backendId, StringComparison.OrdinalIgnoreCase)) is { } profile ? ReportLinks.For(profile.Type) : null;

    /// <summary>Not the self-test or demo (see <see cref="AnswerRules.IsReal"/>).</summary>
    private static bool IsRealAnswer(string id) => AnswerRules.IsReal(id);

    private string BackendOf(string answerId) => _answerBackends.Remove(answerId, out var name) ? name : "";

    private string CurrentChatTitle() =>
        _chatTitle ?? HistoryStore.TitleOf(_chat.Messages.FirstOrDefault(m => m.Role == ChatRole.User && !string.IsNullOrWhiteSpace(m.Text))?.Text ?? "");

    private void OnChatEvent(ChatEvent e)
    {
        switch (e)
        {
            case UserMessageAdded u:
                if (_chatTitle is null && !string.IsNullOrWhiteSpace(u.Message.Text))
                    _chatTitle = HistoryStore.TitleOf(u.Message.Text);
                _transcript.AddUser(u.Message);
                break;
            case AssistantStarted s:
                _transcript.StartAnswer(s.Id, s.BackendName, ReportFor(s.BackendId));
                _answerBackends[s.Id] = s.BackendName;
                SetBusy(true);
                break;
            case AssistantDelta d:
                _transcript.AppendToAnswer(d.Id, d.Text, d.Replace);
                break;
            case AssistantStatus s:
                _log.Info($"chat status: {s.Message}");
                _notices.Show(s.Message, InfoBarSeverity.Informational);
                break;
            case AssistantCompleted c:
                _transcript.FinishAnswer(c.Id, completed: true);
                SetBusy(false);
                _log.Info("chat answer completed");
                var answeredBy = BackendOf(c.Id);
                if (IsRealAnswer(c.Id))
                {
                    // The finished answer (or only that it is ready); the streaming text itself is never read out piece by piece.
                    Announce(_settings.Chat.ReadAnswers ? Spoken(_chat.Messages.LastOrDefault(m => m.Id == c.Id)?.Text ?? "") : Strings.Notify_AnswerReady, urgent: false);
                    _support.AnswerCompleted();
                    _notifier.Finished(answeredBy, CurrentChatTitle(), _chat.Messages.LastOrDefault(m => m.Id == c.Id)?.Text ?? "", failed: false);
                }
                break;
            case AssistantCancelled c:
                _transcript.FinishAnswer(c.Id);
                _answerBackends.Remove(c.Id);
                SetBusy(false);
                break;
            case AssistantFailed f:
                _log.Error($"chat answer failed: {f.Kind}");
                if (!_transcript.HasAnswer(f.Id)) _transcript.StartAnswer(f.Id, "");
                _transcript.FinishAnswer(f.Id);
                _transcript.ShowError(f.Id, f.Message, _chat.FailedQuestion?.Id);
                SetBusy(false);
                var failedOn = BackendOf(f.Id);
                if (IsRealAnswer(f.Id))
                {
                    Announce(f.Message, urgent: true);
                    _notifier.Finished(failedOn, CurrentChatTitle(), f.Message, failed: true);
                }
                break;
            case ConversationRewound r:
                _transcript.RemoveFrom(r.FromMessageId);
                if (_chat.Messages.Count == 0) _chatTitle = null; // the first message changes: so does the title
                break;
            case ConversationReset:
                _draft.CancelPreparation(); // also when another chat is reopened
                _attachments.CancelPendingFiles();
                _attachments.EndPluginRequests();
                _usage.Close();
                _draft.EditTarget = null;
                _notices.Remove(EditTag);
                _transcriptVersion++;
                _transcriptRestore = Task.CompletedTask;
                _chatTitle = null;
                _transcript.Clear();
                _notices.Clear();
                SetBusy(false);
                break;
            case ConversationResumed resumed:
                _chatTitle = string.IsNullOrWhiteSpace(resumed.Title) ? null : resumed.Title;
                if (resumed.HasTranscript)
                    _transcriptRestore = _tasks.RunAsync("restoring transcript", () => RestoreTranscriptAsync(resumed.Messages));
                else
                {
                    // Only the record was kept: the earlier messages are in the CLI's own history.
                    var holder = _settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, resumed.BackendId, StringComparison.OrdinalIgnoreCase))?.Name ?? resumed.BackendId ?? "";
                    _notices.Show(L.F(Strings.Chat_ContinuingCli, resumed.Title, holder), InfoBarSeverity.Informational);
                }
                break;
        }
    }

    private async Task RestoreTranscriptAsync(IReadOnlyList<ChatMessage> messages)
    {
        const int batchSize = 16;
        var version = _transcriptVersion;
        for (var start = 0; start < messages.Count; start += batchSize)
        {
            // Let input and layout run between batches. A reset invalidates queued work for the old chat.
            var turn = new TaskCompletionSource();
            if (!_popup.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => turn.SetResult())) return;
            await turn.Task;
            if (version != _transcriptVersion) return;
            for (var i = start; i < Math.Min(start + batchSize, messages.Count); i++)
            {
                var message = messages[i];
                _tasks.Guard("restoring a message", () => RestoreMessage(message));
            }
            _transcript.ScrollToEnd(force: start == 0);
        }
    }

    private void RestoreMessage(ChatMessage message)
    {
        if (message.Role == ChatRole.User)
            _transcript.AddUser(message, scroll: false);
        else
        {
            var name = _settings.Chat.Connections.FirstOrDefault(b => string.Equals(b.Id, message.BackendId, StringComparison.OrdinalIgnoreCase))?.Name ?? message.BackendId ?? "";
            _transcript.RestoreAnswer(message, name, ReportFor(message.BackendId));
        }
    }

    private void SetBusy(bool busy)
    {
        _composer.SetBusy(busy);
        if (!busy) _notices.Remove("stop-hint");
        if (IsBusy == busy) return;
        IsBusy = busy;
        BusyChanged?.Invoke(busy);
    }

    /// <summary>The panel's natural height: messages + notices + message box + toolbar + spacing (3×8) + the panel's top and bottom padding.</summary>
    private void ReportHeight()
    {
        var messages = _transcript.IsEmpty ? 0 : _popup.MessagesPanel.ActualHeight;
        var (noticesGap, chatGap) = PanelLayout.Gaps(_popup, !_transcript.IsEmpty);
        // The gaps follow what's shown; set after this size event (never inside it), only when they change.
        if (_popup.NoticesPanel.Margin.Top + _popup.NoticesPanel.Margin.Bottom != noticesGap
            || _popup.MessagesScroll.Margin.Top + _popup.MessagesScroll.Margin.Bottom != chatGap)
            _popup.DispatcherQueue.TryEnqueue(() => PanelLayout.UpdateSpacing(_popup, _popup.GrowsUp, !_transcript.IsEmpty));
        // The panel's own top and bottom padding (read from the layout, never a copy of it); the bottom button row's gap is its own margin
        // (none when that row is empty and collapsed).
        var padding = _popup.Root.Padding.Top + _popup.Root.Padding.Bottom;
        var toolbarGap = _popup.Toolbar.Visibility == Microsoft.UI.Xaml.Visibility.Visible ? _popup.Toolbar.Margin.Top : 0;
        var bar = _popup.BarStack.ActualHeight + _popup.Toolbar.ActualHeight + toolbarGap + padding; // BarStack: the top row (if any) and the message box
        _popup.SetContentHeight(messages + chatGap + _popup.NoticesPanel.ActualHeight + noticesGap + _popup.BarStack.ActualHeight
            + _popup.Toolbar.ActualHeight + toolbarGap + padding, conversation: !_transcript.IsEmpty, barDip: bar);
    }

    /// <summary>Without a settings window (tests): open ~/.hotline so settings.json is one click away.</summary>
    private void OpenSettingsFolder()
    {
        try
        {
            Directory.CreateDirectory(_dataDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_store.FilePath}\"") { UseShellExecute = true });
            _popup.HidePopup();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _notices.Show(L.F(Strings.Chat_FolderFailed, _dataDirectory, ex.Message), InfoBarSeverity.Error);
        }
    }

    private static void OpenLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme is "https" or "http" or "mailto"))
            _ = Launcher.LaunchUriAsync(uri);
    }
}
