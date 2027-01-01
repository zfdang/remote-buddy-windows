// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.Core.Models;

public enum ShortcutDeliveryMode
{
    Standard = 0,
    UsbIpKeyboard = 1
}

public enum ButtonActionCategory
{
    DirectPassthrough = 0,
    BasicKeys = 1,
    SystemAndMedia = 2,
    Applications = 3,
    CommonPhrases = 4,
    Custom = 5,
    Voice = 6,
    Links = 7
}

public enum ButtonAction
{
    Disabled = 0,
    DirectPassthrough = 1,
    RepeatSingleClick = 2,

    // Basic keys
    ReturnKey = 10,
    ShiftReturn = 11,
    CommandReturn = 12,
    Escape = 13,
    Space = 14,
    Tab = 15,
    DeleteBackward = 16,
    DeleteLine = 17,
    Copy = 18,
    Paste = 19,
    Cut = 20,
    SelectAll = 21,
    Undo = 22,
    Redo = 23,
    Find = 24,
    Save = 25,
    Refresh = 26,
    CloseWindow = 27,
    QuitApp = 28,
    ArrowUp = 29,
    ArrowDown = 30,
    ArrowLeft = 31,
    ArrowRight = 32,
    ScrollUp = 33,
    ScrollDown = 34,
    MinimizeWindow = 35,
    PageUp = 36,
    PageDown = 37,
    ScrollUpAtPointer = 38,
    ScrollDownAtPointer = 39,

    // System & Media
    AppSwitcher = 50,
    TaskView = 51,
    ShowDesktop = 52,
    NotificationCenter = 53,
    SystemSearch = 54,
    DesktopLeft = 55,
    DesktopRight = 56,
    LockScreen = 57,
    Screenshot = 58,
    FocusInput = 59,
    ContextMenu = 60,
    // Legacy action retained for JSON deserialization; normalized to Disabled on load.
    ToggleVoice = 61,
    PlayPause = 62,
    PreviousTrack = 63,
    NextTrack = 64,
    VolumeUp = 65,
    VolumeDown = 66,
    VolumeMute = 67,
    SystemPower = 68,

    // Common phrases
    OpenCommonPhrases = 80,
    TextSnippet = 81,
    OpenShortcutWheel = 82,

    // Applications
    OpenRemoteBuddy = 100,
    OpenWeChat = 101,
    OpenWeCom = 102,
    OpenFeishu = 103,
    OpenDingTalk = 104,
    OpenSlack = 105,
    OpenChatGPT = 106,
    OpenClaude = 107,
    OpenDeepSeek = 108,
    OpenWorkBuddy = 109,
    OpenAntigravity = 110,
    OpenCursor = 111,
    OpenVSCode = 112,
    OpenWindowsTerminal = 113,
    OpenChrome = 114,
    OpenEdge = 115,
    OpenNeteaseMusic = 116,
    OpenSpotify = 117,
    OpenExplorer = 118,
    OpenCustomApplication = 119,

    // Custom
    CustomShortcut = 140,
    OpenUrl = 141,
    [JsonStringEnumMemberName("TemporaryVoiceShortcut")]
    CycleVoiceInputMode = 142,
    CustomShortcutSequence = 143,
    SelectVoiceMode = 144
}

public static class ShortcutSequenceDelayPolicy
{
    public const int DefaultDelayMs = 0;
    public const int MinimumDelayMs = 0;
    public const int MaximumDelayMs = 5_000;
    public static IReadOnlyList<int> PresetDelaysMs { get; } = Array.AsReadOnly(new[] { 0, 5, 20, 50, 100, 200, 500 });

    public static int Clamped(int? raw) =>
        raw.HasValue ? Math.Clamp(raw.Value, MinimumDelayMs, MaximumDelayMs) : DefaultDelayMs;

    public static int? StoredValue(int? raw, ButtonAction action)
    {
        if (action != ButtonAction.CustomShortcutSequence) return null;
        int value = Clamped(raw);
        return value > DefaultDelayMs ? value : null;
    }
}

public enum PresetApplication
{
    RemoteBuddy = 0,
    WeChat = 1,
    WeCom = 2,
    Feishu = 3,
    DingTalk = 4,
    Slack = 5,
    ChatGPT = 6,
    Claude = 7,
    DeepSeek = 8,
    WorkBuddy = 9,
    Antigravity = 10,
    Cursor = 11,
    VSCode = 12,
    WindowsTerminal = 13,
    Chrome = 14,
    Edge = 15,
    NeteaseMusic = 16,
    Spotify = 17,
    Explorer = 18
}

public sealed class ConfiguredButtonAction : IEquatable<ConfiguredButtonAction>
{
    public ButtonAction Action { get; set; } = ButtonAction.Disabled;
    public string? Shortcut { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SecondaryShortcut { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SecondaryShortcutDelayMs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? VoiceModeIndex { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ShortcutDeliveryMode DeliveryMode { get; set; } = ShortcutDeliveryMode.Standard;
    public string? Text { get; set; }
    public string? Url { get; set; }
    public string? ApplicationProfileId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; set; }
    /// <summary>
    /// Optional HID Keyboard usage (Usage Page 0x07) emitted to Windows when this button is
    /// configured as DirectPassthrough. 0 uses <see cref="ButtonActionCatalog.GetDirectPassthroughKeyUsage"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public byte PassthroughUsage { get; set; }

    [JsonIgnore]
    public int EffectiveSecondaryShortcutDelayMs =>
        ShortcutSequenceDelayPolicy.Clamped(
            Action == ButtonAction.CustomShortcutSequence ? SecondaryShortcutDelayMs : null);

    public static ConfiguredButtonAction Disabled => new() { Action = ButtonAction.Disabled };
    public static ConfiguredButtonAction DirectPassthrough => new() { Action = ButtonAction.DirectPassthrough };

    public void Normalize()
    {
        if (Action == ButtonAction.ToggleVoice || !Enum.IsDefined(Action))
        {
            Action = ButtonAction.Disabled;
        }

        // DeliveryMode is retained only for backward-compatible JSON deserialization;
        // all keyboard shortcuts now use the unified USB/IP virtual keyboard backend.
        DeliveryMode = ShortcutDeliveryMode.Standard;

        if (!ButtonActionCatalog.UsesShortcut(Action))
        {
            Shortcut = null;
        }

        if (Action != ButtonAction.SelectVoiceMode)
        {
            VoiceModeIndex = null;
        }

        if (Action != ButtonAction.CustomShortcutSequence)
        {
            SecondaryShortcut = null;
            SecondaryShortcutDelayMs = null;
        }
        else
        {
            Shortcut = string.IsNullOrWhiteSpace(Shortcut) ? null : Shortcut.Trim();
            SecondaryShortcut = string.IsNullOrWhiteSpace(SecondaryShortcut) ? null : SecondaryShortcut.Trim();
            SecondaryShortcutDelayMs = ShortcutSequenceDelayPolicy.StoredValue(SecondaryShortcutDelayMs, Action);
        }

        if (Action != ButtonAction.OpenCustomApplication || string.IsNullOrWhiteSpace(Arguments))
        {
            Arguments = null;
        }
        else
        {
            Arguments = Arguments.Trim();
        }

        if (Action != ButtonAction.DirectPassthrough)
        {
            PassthroughUsage = 0;
        }
    }

    public ConfiguredButtonAction Clone() => new()
    {
        Action = Action,
        VoiceModeIndex = Action == ButtonAction.SelectVoiceMode ? VoiceModeIndex : null,
        Shortcut = Action == ButtonAction.CustomShortcutSequence
            ? (string.IsNullOrWhiteSpace(Shortcut) ? null : Shortcut.Trim())
            : ButtonActionCatalog.UsesShortcut(Action) ? Shortcut : null,
        SecondaryShortcut = Action == ButtonAction.CustomShortcutSequence && !string.IsNullOrWhiteSpace(SecondaryShortcut)
            ? SecondaryShortcut.Trim()
            : null,
        SecondaryShortcutDelayMs = ShortcutSequenceDelayPolicy.StoredValue(SecondaryShortcutDelayMs, Action),
        DeliveryMode = ShortcutDeliveryMode.Standard,
        Text = Text,
        Url = Url,
        ApplicationProfileId = ApplicationProfileId,
        Arguments = Action == ButtonAction.OpenCustomApplication && !string.IsNullOrWhiteSpace(Arguments)
            ? Arguments.Trim()
            : null,
        PassthroughUsage = Action == ButtonAction.DirectPassthrough ? PassthroughUsage : (byte)0
    };

    public bool Equals(ConfiguredButtonAction? other) =>
        other is not null &&
        Action == other.Action &&
        VoiceModeIndex == other.VoiceModeIndex &&
        Shortcut == other.Shortcut &&
        SecondaryShortcut == other.SecondaryShortcut &&
        SecondaryShortcutDelayMs == other.SecondaryShortcutDelayMs &&
        DeliveryMode == other.DeliveryMode &&
        Text == other.Text &&
        Url == other.Url &&
        ApplicationProfileId == other.ApplicationProfileId &&
        Arguments == other.Arguments &&
        PassthroughUsage == other.PassthroughUsage;

    public override bool Equals(object? obj) => Equals(obj as ConfiguredButtonAction);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Action);
        hash.Add(VoiceModeIndex);
        hash.Add(Shortcut);
        hash.Add(SecondaryShortcut);
        hash.Add(SecondaryShortcutDelayMs);
        hash.Add(DeliveryMode);
        hash.Add(Text);
        hash.Add(Url);
        hash.Add(ApplicationProfileId);
        hash.Add(Arguments);
        hash.Add(PassthroughUsage);
        return hash.ToHashCode();
    }
}

public static class CustomActionUrlPolicy
{
    private static readonly HashSet<string> BlockedSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "file", "javascript", "data", "vbscript"
    };

    public static string? NormalizedInput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Trim();
    }

    public static bool TryValidateUrl(string? raw, out Uri? uri)
    {
        uri = null;
        string? trimmed = NormalizedInput(raw);
        if (trimmed == null) return false;

        int colonIdx = trimmed.IndexOf(':');
        if (colonIdx <= 0) return false;

        string scheme = trimmed[..colonIdx];
        if (!IsValidScheme(scheme) || BlockedSchemes.Contains(scheme))
        {
            return false;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed) ||
            string.IsNullOrWhiteSpace(parsed.Scheme) ||
            !IsValidScheme(parsed.Scheme) ||
            BlockedSchemes.Contains(parsed.Scheme))
        {
            return false;
        }

        if (parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
            parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(parsed.Host)) return false;
        }

        uri = parsed;
        return true;
    }

    public static string? SummaryLabel(string? raw)
    {
        if (!TryValidateUrl(raw, out var uri) || uri == null)
        {
            return NormalizedInput(raw);
        }

        if ((uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }

        return uri.OriginalString;
    }

    private static bool IsValidScheme(string scheme)
    {
        if (string.IsNullOrEmpty(scheme) || !char.IsAsciiLetter(scheme[0])) return false;
        for (int i = 1; i < scheme.Length; i++)
        {
            char c = scheme[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
            {
                return false;
            }
        }
        return true;
    }
}

public static class ButtonActionCatalog
{
    public static bool UsesShortcut(ButtonAction action) =>
        action is ButtonAction.CustomShortcut or ButtonAction.CustomShortcutSequence;

    public static bool CanRepeatOnHold(ButtonAction action) =>
        action is not (ButtonAction.SelectVoiceMode or ButtonAction.Disabled or ButtonAction.OpenUrl or ButtonAction.DirectPassthrough or
            ButtonAction.SystemPower or ButtonAction.ToggleVoice or ButtonAction.CycleVoiceInputMode or
            ButtonAction.CustomShortcutSequence or ButtonAction.OpenShortcutWheel);

    public static bool CanRepeatOnHold(ConfiguredButtonAction configured) =>
        configured is not null &&
        CanRepeatOnHold(configured.Action) &&
        !(configured.Action == ButtonAction.OpenCustomApplication &&
          !string.IsNullOrWhiteSpace(configured.Arguments));

    public static bool ShowsSuccessFeedback(ButtonAction action) => action is not (
        ButtonAction.SelectVoiceMode or
        ButtonAction.Disabled or
        ButtonAction.DirectPassthrough or
        ButtonAction.RepeatSingleClick or
        ButtonAction.AppSwitcher or
        ButtonAction.OpenCommonPhrases or
        ButtonAction.OpenShortcutWheel or
        ButtonAction.ToggleVoice or
        ButtonAction.CycleVoiceInputMode or
        ButtonAction.ArrowUp or
        ButtonAction.ArrowDown or
        ButtonAction.ArrowLeft or
        ButtonAction.ArrowRight or
        ButtonAction.PageUp or
        ButtonAction.PageDown or
        ButtonAction.ScrollUp or
        ButtonAction.ScrollDown or
        ButtonAction.ScrollUpAtPointer or ButtonAction.ScrollDownAtPointer or
        ButtonAction.VolumeUp or
        ButtonAction.VolumeDown or
        ButtonAction.DeleteBackward);

    public static string? FormatShortcutSequenceDisplay(ConfiguredButtonAction configured, bool includeDelay)
    {
        if (configured.Action != ButtonAction.CustomShortcutSequence) return null;
        string? first = string.IsNullOrWhiteSpace(configured.Shortcut) ? null : configured.Shortcut.Trim();
        string? second = string.IsNullOrWhiteSpace(configured.SecondaryShortcut) ? null : configured.SecondaryShortcut.Trim();
        if (first == null || second == null) return null;
        int delayMs = configured.EffectiveSecondaryShortcutDelayMs;
        return includeDelay && delayMs > 0
            ? $"{first} → {delayMs}ms → {second}"
            : $"{first} → {second}";
    }

    public static string FormatFeedbackActionName(
        ConfiguredButtonAction configured,
        Func<string?, string?>? resolveCustomAppName = null)
    {
        ArgumentNullException.ThrowIfNull(configured);
        return configured.Action switch
        {
            ButtonAction.CustomShortcutSequence =>
                FormatShortcutSequenceDisplay(configured, includeDelay: true) ?? GetDisplayName(configured.Action),
            ButtonAction.CustomShortcut when !string.IsNullOrWhiteSpace(configured.Shortcut) =>
                configured.Shortcut.Trim(),
            ButtonAction.OpenCustomApplication =>
                resolveCustomAppName?.Invoke(configured.ApplicationProfileId) is { } customName &&
                !string.IsNullOrWhiteSpace(customName)
                    ? customName.Trim()
                    : GetDisplayName(configured.Action),
            ButtonAction.OpenUrl =>
                CustomActionUrlPolicy.SummaryLabel(configured.Url) is { } urlLabel &&
                !string.IsNullOrWhiteSpace(urlLabel)
                    ? urlLabel
                    : GetDisplayName(configured.Action),
            _ => GetDisplayName(configured.Action)
        };
    }

    public static bool IsDirectional(RemoteButton button) =>
        button is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right;

    public static bool SupportsDirectPassthrough(RemoteButton button, RemoteModelType? modelType = null) =>
        button is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right or RemoteButton.Ok;

    /// <summary>
    /// Default HID Keyboard usage (Usage Page 0x07) emitted to Windows for a direct-passthrough button.
    /// Mirrors the macOS implementation: direction keys keep their native arrow usage, while OK emits Space.
    /// </summary>
    public static byte GetDirectPassthroughKeyUsage(RemoteButton button) => button switch
    {
        RemoteButton.Up => 0x52,
        RemoteButton.Down => 0x51,
        RemoteButton.Left => 0x50,
        RemoteButton.Right => 0x4F,
        RemoteButton.Ok => 0x2C,
        _ => 0
    };

    public static byte ResolveDirectPassthroughKeyUsage(RemoteButton button, ConfiguredButtonAction? action) =>
        action is { PassthroughUsage: not 0 } && SupportsDirectPassthrough(button)
            ? action.PassthroughUsage
            : GetDirectPassthroughKeyUsage(button);

    public static string? GetDirectPassthroughBadgeLabel(
        RemoteButton button, RemoteModelType? modelType = null, ConfiguredButtonAction? configured = null)
    {
        if (!SupportsDirectPassthrough(button, modelType)) return null;
        byte usage = ResolveDirectPassthroughKeyUsage(button, configured);
        return $"{PassthroughKeyLabel(usage)} · HID 0x{usage:X2}";
    }

    public static string GetDirectPassthroughHelpText(
        RemoteButton? button, RemoteModelType? modelType = null, ConfiguredButtonAction? configured = null) =>
        FormatPassthroughText("Passthrough_Help", button, modelType, configured);

    public static string GetDirectPassthroughActiveNote(
        RemoteButton? button, RemoteModelType? modelType = null, ConfiguredButtonAction? configured = null) =>
        FormatPassthroughText("Passthrough_Note", button, modelType, configured);

    private static string FormatPassthroughText(
        string prefix, RemoteButton? button, RemoteModelType? modelType, ConfiguredButtonAction? configured)
    {
        if (button is not { } btn || !SupportsDirectPassthrough(btn, modelType))
            return AppLocalization.Get(prefix + "_Generic");

        byte usage = ResolveDirectPassthroughKeyUsage(btn, configured);
        return AppLocalization.Format(prefix + "_Key", PassthroughKeyLabel(usage), $"0x{usage:X2}");
    }

    public static string PassthroughKeyLabel(byte usage) => usage switch
    {
        0x52 => "↑",
        0x51 => "↓",
        0x50 => "←",
        0x4F => "→",
        0x2C => AppLocalization.Get("Action_Space"),
        0x28 => "Enter",
        0x29 => "Esc",
        0x2A => "Backspace",
        0x2B => "Tab",
        0x4B => "PageUp",
        0x4E => "PageDown",
        _ => "HID"
    };

    public static PresetApplication? GetPresetApplication(ButtonAction action) => action switch
    {
        ButtonAction.OpenRemoteBuddy => PresetApplication.RemoteBuddy,
        ButtonAction.OpenWeChat => PresetApplication.WeChat,
        ButtonAction.OpenWeCom => PresetApplication.WeCom,
        ButtonAction.OpenFeishu => PresetApplication.Feishu,
        ButtonAction.OpenDingTalk => PresetApplication.DingTalk,
        ButtonAction.OpenSlack => PresetApplication.Slack,
        ButtonAction.OpenChatGPT => PresetApplication.ChatGPT,
        ButtonAction.OpenClaude => PresetApplication.Claude,
        ButtonAction.OpenDeepSeek => PresetApplication.DeepSeek,
        ButtonAction.OpenWorkBuddy => PresetApplication.WorkBuddy,
        ButtonAction.OpenAntigravity => PresetApplication.Antigravity,
        ButtonAction.OpenCursor => PresetApplication.Cursor,
        ButtonAction.OpenVSCode => PresetApplication.VSCode,
        ButtonAction.OpenWindowsTerminal => PresetApplication.WindowsTerminal,
        ButtonAction.OpenChrome => PresetApplication.Chrome,
        ButtonAction.OpenEdge => PresetApplication.Edge,
        ButtonAction.OpenNeteaseMusic => PresetApplication.NeteaseMusic,
        ButtonAction.OpenSpotify => PresetApplication.Spotify,
        ButtonAction.OpenExplorer => PresetApplication.Explorer,
        _ => null
    };

    public static ButtonActionCategory GetCategory(ButtonAction action)
    {
        if (GetPresetApplication(action) != null || action == ButtonAction.OpenCustomApplication)
        {
            return ButtonActionCategory.Applications;
        }

        return action switch
        {
            ButtonAction.DirectPassthrough => ButtonActionCategory.DirectPassthrough,
            ButtonAction.Disabled or ButtonAction.ReturnKey or ButtonAction.ShiftReturn or ButtonAction.CommandReturn or
                ButtonAction.Escape or ButtonAction.Space or ButtonAction.Tab or ButtonAction.DeleteBackward or
                ButtonAction.DeleteLine or ButtonAction.Copy or ButtonAction.Paste or ButtonAction.Cut or
                ButtonAction.SelectAll or ButtonAction.Undo or ButtonAction.Redo or ButtonAction.Find or
                ButtonAction.Save or ButtonAction.Refresh or ButtonAction.CloseWindow or ButtonAction.QuitApp or
                ButtonAction.ArrowUp or ButtonAction.ArrowDown or ButtonAction.ArrowLeft or ButtonAction.ArrowRight or
                ButtonAction.PageUp or ButtonAction.PageDown or
                ButtonAction.ScrollUp or ButtonAction.ScrollDown or ButtonAction.ScrollUpAtPointer or
                ButtonAction.ScrollDownAtPointer or ButtonAction.MinimizeWindow => ButtonActionCategory.BasicKeys,
            ButtonAction.AppSwitcher or ButtonAction.TaskView or ButtonAction.ShowDesktop or
                ButtonAction.NotificationCenter or ButtonAction.SystemSearch or ButtonAction.DesktopLeft or
                ButtonAction.DesktopRight or ButtonAction.LockScreen or ButtonAction.Screenshot or
                ButtonAction.FocusInput or ButtonAction.ContextMenu or
                ButtonAction.PlayPause or ButtonAction.PreviousTrack or ButtonAction.NextTrack or
                ButtonAction.VolumeUp or ButtonAction.VolumeDown or ButtonAction.VolumeMute or
                ButtonAction.SystemPower => ButtonActionCategory.SystemAndMedia,
            ButtonAction.OpenCommonPhrases or ButtonAction.OpenShortcutWheel or ButtonAction.TextSnippet => ButtonActionCategory.CommonPhrases,
            ButtonAction.CycleVoiceInputMode or ButtonAction.SelectVoiceMode => ButtonActionCategory.Voice,
            ButtonAction.OpenUrl => ButtonActionCategory.Links,
            ButtonAction.CustomShortcut or ButtonAction.CustomShortcutSequence or ButtonAction.RepeatSingleClick => ButtonActionCategory.Custom,
            _ => ButtonActionCategory.BasicKeys
        };
    }

    public static string GetCategoryDisplayName(ButtonActionCategory category) => category switch
    {
        ButtonActionCategory.DirectPassthrough => AppLocalization.Get("Category_DirectPassthrough"),
        ButtonActionCategory.BasicKeys => AppLocalization.Get("Category_BasicKeys"),
        ButtonActionCategory.SystemAndMedia => AppLocalization.Get("Category_SystemAndMedia"),
        ButtonActionCategory.Applications => AppLocalization.Get("Category_Applications"),
        ButtonActionCategory.CommonPhrases => AppLocalization.Get("Category_CommonPhrases"),
        ButtonActionCategory.Custom => AppLocalization.Get("Category_Custom"),
        ButtonActionCategory.Voice => AppLocalization.Get("Category_Voice"),
        ButtonActionCategory.Links => AppLocalization.Get("Category_Links"),
        _ => category.ToString()
    };

    public static string VoiceModeSummary(int? position, VoiceInputModes modes)
    {
        if (position is not int index || index < 0 || index >= VoiceInputModes.Limit)
            return GetDisplayName(ButtonAction.SelectVoiceMode);
        string name = index < modes.Entries.Count
            ? modes.Entries[index].DisplayName
            : AppLocalization.Get("VoiceMode_Unavailable");
        return AppLocalization.Format("VoiceMode_TargetSummary", index + 1, name);
    }

    public static string GetDisplayName(ButtonAction action) => action switch
    {
        ButtonAction.Disabled => AppLocalization.Get("Action_Disabled"),
        ButtonAction.DirectPassthrough => AppLocalization.Get("Action_DirectPassthrough"),
        ButtonAction.RepeatSingleClick => AppLocalization.Get("Action_RepeatSingleClick"),
        ButtonAction.ReturnKey => AppLocalization.Get("Action_ReturnKey"),
        ButtonAction.ShiftReturn => AppLocalization.Get("Action_ShiftReturn"),
        ButtonAction.CommandReturn => AppLocalization.Get("Action_CommandReturn"),
        ButtonAction.Escape => AppLocalization.Get("Action_Escape"),
        ButtonAction.Space => AppLocalization.Get("Action_Space"),
        ButtonAction.Tab => AppLocalization.Get("Action_Tab"),
        ButtonAction.DeleteBackward => AppLocalization.Get("Action_DeleteBackward"),
        ButtonAction.DeleteLine => AppLocalization.Get("Action_DeleteLine"),
        ButtonAction.Copy => AppLocalization.Get("Action_Copy"),
        ButtonAction.Paste => AppLocalization.Get("Action_Paste"),
        ButtonAction.Cut => AppLocalization.Get("Action_Cut"),
        ButtonAction.SelectAll => AppLocalization.Get("Action_SelectAll"),
        ButtonAction.Undo => AppLocalization.Get("Action_Undo"),
        ButtonAction.Redo => AppLocalization.Get("Action_Redo"),
        ButtonAction.Find => AppLocalization.Get("Action_Find"),
        ButtonAction.Save => AppLocalization.Get("Action_Save"),
        ButtonAction.Refresh => AppLocalization.Get("Action_Refresh"),
        ButtonAction.CloseWindow => AppLocalization.Get("Action_CloseWindow"),
        ButtonAction.MinimizeWindow => AppLocalization.Get("Action_MinimizeWindow"),
        ButtonAction.QuitApp => AppLocalization.Get("Action_QuitApp"),
        ButtonAction.ArrowUp => AppLocalization.Get("Action_ArrowUp"),
        ButtonAction.ArrowDown => AppLocalization.Get("Action_ArrowDown"),
        ButtonAction.ArrowLeft => AppLocalization.Get("Action_ArrowLeft"),
        ButtonAction.ArrowRight => AppLocalization.Get("Action_ArrowRight"),
        ButtonAction.PageUp => AppLocalization.Get("Action_PageUp"),
        ButtonAction.PageDown => AppLocalization.Get("Action_PageDown"),
        ButtonAction.ScrollUp => AppLocalization.Get("Action_ScrollUp"),
        ButtonAction.ScrollUpAtPointer => AppLocalization.Get("Action_ScrollUpAtPointer"),
        ButtonAction.ScrollDown => AppLocalization.Get("Action_ScrollDown"),
        ButtonAction.ScrollDownAtPointer => AppLocalization.Get("Action_ScrollDownAtPointer"),
        ButtonAction.AppSwitcher => AppLocalization.Get("Action_AppSwitcher"),
        ButtonAction.TaskView => AppLocalization.Get("Action_TaskView"),
        ButtonAction.ShowDesktop => AppLocalization.Get("Action_ShowDesktop"),
        ButtonAction.NotificationCenter => AppLocalization.Get("Action_NotificationCenter"),
        ButtonAction.SystemSearch => AppLocalization.Get("Action_SystemSearch"),
        ButtonAction.DesktopLeft => AppLocalization.Get("Action_DesktopLeft"),
        ButtonAction.DesktopRight => AppLocalization.Get("Action_DesktopRight"),
        ButtonAction.LockScreen => AppLocalization.Get("Action_LockScreen"),
        ButtonAction.Screenshot => AppLocalization.Get("Action_Screenshot"),
        ButtonAction.FocusInput => AppLocalization.Get("Action_FocusInput"),
        ButtonAction.ContextMenu => AppLocalization.Get("Action_ContextMenu"),
        ButtonAction.ToggleVoice => AppLocalization.Get("Action_Disabled"),
        ButtonAction.PlayPause => AppLocalization.Get("Action_PlayPause"),
        ButtonAction.PreviousTrack => AppLocalization.Get("Action_PreviousTrack"),
        ButtonAction.NextTrack => AppLocalization.Get("Action_NextTrack"),
        ButtonAction.VolumeUp => AppLocalization.Get("Action_VolumeUp"),
        ButtonAction.VolumeDown => AppLocalization.Get("Action_VolumeDown"),
        ButtonAction.VolumeMute => AppLocalization.Get("Action_VolumeMute"),
        ButtonAction.SystemPower => AppLocalization.Get("Action_SystemPower"),
        ButtonAction.OpenCommonPhrases => AppLocalization.Get("Action_OpenCommonPhrases"),
        ButtonAction.TextSnippet => AppLocalization.Get("Action_TextSnippet"),
        ButtonAction.OpenShortcutWheel => AppLocalization.Get("Wheel_Title"),
        ButtonAction.OpenRemoteBuddy => AppLocalization.Get("Action_OpenRemoteBuddy"),
        ButtonAction.OpenWeChat => AppLocalization.Get("Action_OpenWeChat"),
        ButtonAction.OpenWeCom => AppLocalization.Get("Action_OpenWeCom"),
        ButtonAction.OpenFeishu => AppLocalization.Get("Action_OpenFeishu"),
        ButtonAction.OpenDingTalk => AppLocalization.Get("Action_OpenDingTalk"),
        ButtonAction.OpenSlack => "Slack",
        ButtonAction.OpenChatGPT => "ChatGPT",
        ButtonAction.OpenClaude => "Claude",
        ButtonAction.OpenDeepSeek => "DeepSeek",
        ButtonAction.OpenWorkBuddy => "WorkBuddy",
        ButtonAction.OpenAntigravity => "Antigravity",
        ButtonAction.OpenCursor => "Cursor",
        ButtonAction.OpenVSCode => "VS Code",
        ButtonAction.OpenWindowsTerminal => AppLocalization.Get("Action_OpenWindowsTerminal"),
        ButtonAction.OpenChrome => "Chrome",
        ButtonAction.OpenEdge => "Microsoft Edge",
        ButtonAction.OpenNeteaseMusic => AppLocalization.Get("Action_OpenNeteaseMusic"),
        ButtonAction.OpenSpotify => "Spotify",
        ButtonAction.OpenExplorer => AppLocalization.Get("Action_OpenExplorer"),
        ButtonAction.OpenCustomApplication => AppLocalization.Get("Action_OpenCustomApplication"),
        ButtonAction.CustomShortcut => AppLocalization.Get("Action_CustomShortcut"),
        ButtonAction.CustomShortcutSequence => AppLocalization.Get("Action_CustomShortcutSequence"),
        ButtonAction.CycleVoiceInputMode => AppLocalization.Get("Action_CycleVoiceInputMode"),
        ButtonAction.SelectVoiceMode => AppLocalization.Get("Action_SelectVoiceMode"),
        ButtonAction.OpenUrl => AppLocalization.Get("Action_OpenUrl"),
        _ => action.ToString()
    };

    public static string? GetShortcutBadge(ButtonAction action) => action switch
    {
        ButtonAction.ReturnKey => "Enter",
        ButtonAction.ShiftReturn => "Shift+Enter",
        ButtonAction.CommandReturn => "Ctrl+Enter",
        ButtonAction.Escape => "Esc",
        ButtonAction.Space => "Space",
        ButtonAction.Tab => "Tab",
        ButtonAction.DeleteBackward => "Backspace",
        ButtonAction.Copy => "Ctrl+C",
        ButtonAction.Paste => "Ctrl+V",
        ButtonAction.Cut => "Ctrl+X",
        ButtonAction.SelectAll => "Ctrl+A",
        ButtonAction.Undo => "Ctrl+Z",
        ButtonAction.Redo => "Ctrl+Y",
        ButtonAction.Find => "Ctrl+F",
        ButtonAction.Save => "Ctrl+S",
        ButtonAction.Refresh => "Ctrl+R",
        ButtonAction.CloseWindow => "Ctrl+W",
        ButtonAction.QuitApp => "Alt+F4",
        ButtonAction.ArrowUp => "↑",
        ButtonAction.ArrowDown => "↓",
        ButtonAction.ArrowLeft => "←",
        ButtonAction.ArrowRight => "→",
        ButtonAction.PageUp => "PgUp",
        ButtonAction.PageDown => "PgDn",
        ButtonAction.AppSwitcher => "Alt+Tab",
        ButtonAction.TaskView => "Win+Tab",
        ButtonAction.ShowDesktop => "Win+D",
        ButtonAction.NotificationCenter => "Win+N",
        ButtonAction.SystemSearch => "Win+S",
        ButtonAction.DesktopLeft => "Ctrl+Win+←",
        ButtonAction.DesktopRight => "Ctrl+Win+→",
        ButtonAction.Screenshot => "Win+Shift+S",
        ButtonAction.ContextMenu => "Apps",
        ButtonAction.CustomShortcutSequence => "1 → 2",
        _ => null
    };

    public static string? GetExecutionShortcut(ButtonAction action) => action switch
    {
        ButtonAction.ReturnKey => "Enter",
        ButtonAction.ShiftReturn => "Shift+Enter",
        ButtonAction.CommandReturn => "Ctrl+Enter",
        ButtonAction.Escape => "Escape",
        ButtonAction.Space => "Space",
        ButtonAction.Tab => "Tab",
        ButtonAction.DeleteBackward => "Backspace",
        ButtonAction.Copy => "Ctrl+C",
        ButtonAction.Paste => "Ctrl+V",
        ButtonAction.Cut => "Ctrl+X",
        ButtonAction.SelectAll => "Ctrl+A",
        ButtonAction.Undo => "Ctrl+Z",
        ButtonAction.Redo => "Ctrl+Y",
        ButtonAction.Find => "Ctrl+F",
        ButtonAction.Save => "Ctrl+S",
        ButtonAction.Refresh => "Ctrl+R",
        ButtonAction.CloseWindow => "Ctrl+W",
        ButtonAction.QuitApp => "Alt+F4",
        ButtonAction.ArrowUp => "Up",
        ButtonAction.ArrowDown => "Down",
        ButtonAction.ArrowLeft => "Left",
        ButtonAction.ArrowRight => "Right",
        ButtonAction.PageUp => "PageUp",
        ButtonAction.PageDown => "PageDown",
        ButtonAction.AppSwitcher => "Alt+Tab",
        ButtonAction.TaskView => "Win+Tab",
        ButtonAction.ShowDesktop => "Win+D",
        ButtonAction.NotificationCenter => "Win+N",
        ButtonAction.SystemSearch => "Win+S",
        ButtonAction.DesktopLeft => "Ctrl+Win+Left",
        ButtonAction.DesktopRight => "Ctrl+Win+Right",
        ButtonAction.Screenshot => "Win+Shift+S",
        ButtonAction.ContextMenu => "Apps",
        _ => null
    };

    public static MediaCommand GetMediaCommand(ButtonAction action) => action switch
    {
        ButtonAction.PlayPause => MediaCommand.PlayPause,
        ButtonAction.PreviousTrack => MediaCommand.PreviousTrack,
        ButtonAction.NextTrack => MediaCommand.NextTrack,
        ButtonAction.VolumeUp => MediaCommand.VolumeUp,
        ButtonAction.VolumeDown => MediaCommand.VolumeDown,
        ButtonAction.VolumeMute => MediaCommand.Mute,
        _ => MediaCommand.None
    };

    public static IReadOnlyList<ButtonActionCategory> GetVisibleCategories(
        RemoteButton? button = null,
        ButtonTrigger? trigger = null,
        RemoteModelType? modelType = null)
    {
        ButtonActionCategory[] categories =
        [
            ButtonActionCategory.BasicKeys, ButtonActionCategory.Custom, ButtonActionCategory.Voice,
            ButtonActionCategory.CommonPhrases, ButtonActionCategory.Applications, ButtonActionCategory.Links,
            ButtonActionCategory.SystemAndMedia
        ];
        return button is { } btn && SupportsDirectPassthrough(btn, modelType) &&
               (trigger == null || trigger == ButtonTrigger.SingleClick)
            ? [ButtonActionCategory.DirectPassthrough, .. categories] : categories;
    }

    public static IReadOnlyList<ButtonAction> GetPickerActions(
        IReadOnlySet<PresetApplication> installedApplications,
        ButtonAction currentAction,
        RemoteButton? button = null,
        ButtonTrigger? trigger = null,
        RemoteModelType? modelType = null,
        int voiceModeCount = 0)
    {
        var result = new List<ButtonAction>();
        bool allowPassthrough = button is { } btn &&
            SupportsDirectPassthrough(btn, modelType) &&
            (trigger == null || trigger == ButtonTrigger.SingleClick);

        foreach (var action in Enum.GetValues<ButtonAction>())
        {
            if (action == ButtonAction.SelectVoiceMode && voiceModeCount == 0 && currentAction != action) continue;
            if (action is ButtonAction.Disabled or ButtonAction.RepeatSingleClick or ButtonAction.OpenCustomApplication or
                ButtonAction.CustomShortcutSequence or ButtonAction.ToggleVoice or
                ButtonAction.ScrollUpAtPointer or ButtonAction.ScrollDownAtPointer)
            {
                continue;
            }

            if (action == ButtonAction.DirectPassthrough)
            {
                if (allowPassthrough || action == currentAction)
                {
                    result.Add(action);
                }
                continue;
            }

            if (GetPresetApplication(action) is { } preset)
            {
                if (installedApplications.Contains(preset) || action == currentAction)
                {
                    result.Add(action);
                }
                continue;
            }

            result.Add(action);
            if (action == ButtonAction.ScrollUp) result.Add(ButtonAction.ScrollUpAtPointer);
            if (action == ButtonAction.ScrollDown) result.Add(ButtonAction.ScrollDownAtPointer);
            if (action == ButtonAction.CustomShortcut)
            {
                result.Add(ButtonAction.CustomShortcutSequence);
            }
        }

        result.Add(ButtonAction.OpenCustomApplication);
        return result;
    }

    public static string FormatActionSummary(
        RemoteButton button,
        ButtonTrigger trigger,
        ConfiguredButtonAction configured,
        ConfiguredButtonAction singleClick,
        Func<string?, string?>? resolveCustomAppName = null,
        bool detailed = false,
        RemoteModelType? modelType = null,
        VoiceInputModes? voiceModes = null)
    {
        if (modelType is { } singleOnlyModel && trigger != ButtonTrigger.SingleClick &&
            RemoteDevice.IsSingleClickOnlyButton(singleOnlyModel, button))
        {
            return AppLocalization.Get("Action_Unsupported");
        }

        if (trigger != ButtonTrigger.SingleClick && singleClick.Action == ButtonAction.DirectPassthrough)
        {
            return detailed ? AppLocalization.Get("Passthrough_LockedDetailed") : "—";
        }

        if (voiceModes != null && configured.Action == ButtonAction.SelectVoiceMode)
        {
            return VoiceModeSummary(configured.VoiceModeIndex, voiceModes);
        }

        if (configured.Action == ButtonAction.Disabled)
        {
            return AppLocalization.Get("Action_NotSet");
        }

        if (configured.Action == ButtonAction.DirectPassthrough)
        {
            if (trigger != ButtonTrigger.SingleClick)
            {
                return AppLocalization.Get("Action_NotSet");
            }
            return AppLocalization.Get("Action_DirectPassthrough");
        }

        if (configured.Action == ButtonAction.CustomShortcutSequence)
        {
            if (FormatShortcutSequenceDisplay(configured, includeDelay: detailed) is { } formatted)
                return formatted;
            if (!string.IsNullOrWhiteSpace(configured.Shortcut))
                return $"{configured.Shortcut.Trim()} → ?";
            if (!string.IsNullOrWhiteSpace(configured.SecondaryShortcut))
                return $"? → {configured.SecondaryShortcut.Trim()}";
            return AppLocalization.Get("Action_ShortcutSequence_Unset");
        }

        if (configured.Action == ButtonAction.CustomShortcut)
        {
            if (string.IsNullOrWhiteSpace(configured.Shortcut))
                return AppLocalization.Get("Action_Shortcut_Unset");
            return configured.Shortcut.Trim();
        }

        if (configured.Action == ButtonAction.OpenCustomApplication)
        {
            string? resolved = resolveCustomAppName?.Invoke(configured.ApplicationProfileId);
            return string.IsNullOrWhiteSpace(resolved) ? AppLocalization.Get("Action_CustomApp_Unset") : resolved;
        }

        if (configured.Action == ButtonAction.OpenUrl)
        {
            return CustomActionUrlPolicy.SummaryLabel(configured.Url) ?? AppLocalization.Get("Action_Url_Unset");
        }

        if (configured.Action == ButtonAction.TextSnippet)
        {
            if (string.IsNullOrWhiteSpace(configured.Text)) return AppLocalization.Get("Action_Snippet_Unset");
            string trimmed = configured.Text.Trim();
            return trimmed.Length > 8 ? $"\"{trimmed[..8]}…\"" : $"\"{trimmed}\"";
        }

        if (detailed)
        {
            string name = GetDisplayName(configured.Action);
            string? badge = GetShortcutBadge(configured.Action);
            return badge == null ? name : $"{name} ({badge})";
        }

        return configured.Action switch
        {
            ButtonAction.ScrollUp => AppLocalization.Get("Action_ScrollUp_Short"),
            ButtonAction.ScrollUpAtPointer => AppLocalization.Get("Action_ScrollUpAtPointer_Short"),
            ButtonAction.ScrollDown => AppLocalization.Get("Action_ScrollDown_Short"),
            ButtonAction.ScrollDownAtPointer => AppLocalization.Get("Action_ScrollDownAtPointer_Short"),
            ButtonAction.ArrowUp => "↑",
            ButtonAction.ArrowDown => "↓",
            ButtonAction.ArrowLeft => "←",
            ButtonAction.ArrowRight => "→",
            ButtonAction.PageUp => "PgUp",
            ButtonAction.PageDown => "PgDn",
            ButtonAction.DeleteBackward => AppLocalization.Get("Action_DeleteBackward"),
            ButtonAction.VolumeUp => "Vol+",
            ButtonAction.VolumeDown => "Vol-",
            ButtonAction.VolumeMute => AppLocalization.Get("Action_VolumeMute_Short"),
            ButtonAction.CycleVoiceInputMode => AppLocalization.Get("Action_CycleVoiceInputMode_Short"),
            _ => GetDisplayName(configured.Action)
        };
    }

    public static ButtonAction? TryMatchPresetFromLegacyShortcut(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut)) return null;
        return shortcut.Trim().ToUpperInvariant() switch
        {
            "ENTER" or "RETURN" => ButtonAction.ReturnKey,
            "SHIFT+ENTER" or "SHIFT+RETURN" => ButtonAction.ShiftReturn,
            "CTRL+ENTER" or "CTRL+RETURN" => ButtonAction.CommandReturn,
            "ESC" or "ESCAPE" => ButtonAction.Escape,
            "SPACE" => ButtonAction.Space,
            "TAB" => ButtonAction.Tab,
            "BACK" or "BACKSPACE" => ButtonAction.DeleteBackward,
            "CTRL+C" => ButtonAction.Copy,
            "CTRL+V" => ButtonAction.Paste,
            "CTRL+X" => ButtonAction.Cut,
            "CTRL+A" => ButtonAction.SelectAll,
            "CTRL+Z" => ButtonAction.Undo,
            "CTRL+Y" => ButtonAction.Redo,
            "CTRL+F" => ButtonAction.Find,
            "CTRL+S" => ButtonAction.Save,
            "CTRL+R" => ButtonAction.Refresh,
            "CTRL+W" => ButtonAction.CloseWindow,
            "ALT+F4" => ButtonAction.QuitApp,
            "UP" => ButtonAction.ArrowUp,
            "DOWN" => ButtonAction.ArrowDown,
            "LEFT" => ButtonAction.ArrowLeft,
            "RIGHT" => ButtonAction.ArrowRight,
            "PAGEUP" or "PGUP" => ButtonAction.PageUp,
            "PAGEDOWN" or "PGDN" => ButtonAction.PageDown,
            "ALT+TAB" => ButtonAction.AppSwitcher,
            "WIN+TAB" => ButtonAction.TaskView,
            "WIN+D" => ButtonAction.ShowDesktop,
            "WIN+N" => ButtonAction.NotificationCenter,
            "WIN+S" => ButtonAction.SystemSearch,
            "CTRL+WIN+LEFT" => ButtonAction.DesktopLeft,
            "CTRL+WIN+RIGHT" => ButtonAction.DesktopRight,
            "WIN+SHIFT+S" => ButtonAction.Screenshot,
            "APPS" => ButtonAction.ContextMenu,
            _ => null
        };
    }

    public static ButtonAction FromLegacyMedia(MediaCommand media) => media switch
    {
        MediaCommand.PlayPause => ButtonAction.PlayPause,
        MediaCommand.VolumeUp => ButtonAction.VolumeUp,
        MediaCommand.VolumeDown => ButtonAction.VolumeDown,
        MediaCommand.Mute => ButtonAction.VolumeMute,
        MediaCommand.NextTrack => ButtonAction.NextTrack,
        MediaCommand.PreviousTrack => ButtonAction.PreviousTrack,
        _ => ButtonAction.Disabled
    };
}
