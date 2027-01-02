// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.Core.Models;

/// <summary>
/// Per-model nine-slot shortcut wheel layout (eight outer ring slots plus center OK).
/// Ring slots run clockwise from twelve o'clock; default actions follow positions while
/// user overrides follow physical keys.
/// </summary>
public static class ShortcutWheel
{
    public const string DefaultCenterUrl = "https://remote.zfdang.com";

    private static readonly ButtonAction[] DefaultSlotActions =
    [
        ButtonAction.VolumeUp,
        ButtonAction.AppSwitcher,
        ButtonAction.Paste,
        ButtonAction.QuitApp,
        ButtonAction.VolumeDown,
        ButtonAction.OpenCommonPhrases,
        ButtonAction.Copy,
        ButtonAction.OpenExplorer
    ];

    private static readonly RemoteButton[] DefaultRingButtons =
    [
        RemoteButton.Up, RemoteButton.Mute, RemoteButton.Right, RemoteButton.Netflix,
        RemoteButton.Down, RemoteButton.YouTube, RemoteButton.Left, RemoteButton.Home
    ];

    private static readonly RemoteButton[] XiaomiRingButtons =
    [
        RemoteButton.Up, RemoteButton.VolumeUp, RemoteButton.Right, RemoteButton.VolumeDown,
        RemoteButton.Down, RemoteButton.Menu, RemoteButton.Left, RemoteButton.Home
    ];

    private static readonly RemoteButton[] G10SProRingButtons =
    [
        RemoteButton.Up, RemoteButton.VolumeUp, RemoteButton.Right, RemoteButton.VolumeDown,
        RemoteButton.Down, RemoteButton.PageDown, RemoteButton.Left, RemoteButton.PageUp
    ];

    private static readonly RemoteButton[] T1RingButtons =
    [
        RemoteButton.Up, RemoteButton.Home, RemoteButton.Right, RemoteButton.Menu,
        RemoteButton.Down, RemoteButton.Power, RemoteButton.Left, RemoteButton.Mute
    ];

    private static readonly RemoteButton[] DefaultButtons = [.. DefaultRingButtons, RemoteButton.Ok];
    private static readonly RemoteButton[] XiaomiButtons = [.. XiaomiRingButtons, RemoteButton.Ok];
    private static readonly RemoteButton[] G10SProButtons = [.. G10SProRingButtons, RemoteButton.Ok];
    private static readonly RemoteButton[] T1Buttons = [.. T1RingButtons, RemoteButton.Ok];

    public static IReadOnlyList<RemoteButton> RingButtons(RemoteModelType model) => model switch
    {
        RemoteModelType.G10SProBT => G10SProRingButtons,
        RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 => XiaomiRingButtons,
        RemoteModelType.T1Remote => T1RingButtons,
        _ => DefaultRingButtons
    };

    public static IReadOnlyList<RemoteButton> Buttons(RemoteModelType model) => model switch
    {
        RemoteModelType.G10SProBT => G10SProButtons,
        RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 => XiaomiButtons,
        RemoteModelType.T1Remote => T1Buttons,
        _ => DefaultButtons
    };

    public static Dictionary<RemoteButton, ConfiguredButtonAction> Defaults(RemoteModelType model)
    {
        var ring = RingButtons(model);
        var result = new Dictionary<RemoteButton, ConfiguredButtonAction>(ring.Count + 1);
        for (int i = 0; i < ring.Count && i < DefaultSlotActions.Length; i++)
        {
            result[ring[i]] = new ConfiguredButtonAction { Action = DefaultSlotActions[i] };
        }
        result[RemoteButton.Ok] = new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenUrl,
            Url = DefaultCenterUrl
        };
        return result;
    }

    public static string FormatLabel(
        RemoteButton button,
        ConfiguredButtonAction action,
        Func<string?, string?>? resolveCustomAppName,
        RemoteModelType? modelType,
        VoiceInputModes? voiceModes) => action.Action switch
    {
        ButtonAction.OpenCommonPhrases => AppLocalization.Get("Mapping_EditPhrases"),
        ButtonAction.VolumeUp => AppLocalization.Get("Wheel_VolumeUp"),
        ButtonAction.VolumeDown => AppLocalization.Get("Wheel_VolumeDown"),
        _ => ButtonActionCatalog.FormatActionSummary(
            button,
            ButtonTrigger.SingleClick,
            action,
            action,
            resolveCustomAppName,
            detailed: false,
            modelType,
            voiceModes)
    };

    public static bool Allows(ButtonAction action) =>
        Enum.IsDefined(action) && action is not (ButtonAction.ToggleVoice or ButtonAction.OpenShortcutWheel or
            ButtonAction.DirectPassthrough or ButtonAction.RepeatSingleClick);

    public static bool Allows(ConfiguredButtonAction? configured) =>
        configured == null || Allows(configured.Action);
}
