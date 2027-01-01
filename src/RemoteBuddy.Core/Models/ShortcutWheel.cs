// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Models;

/// <summary>
/// Per-model eight-slot shortcut wheel layout. Slots run clockwise from twelve o'clock;
/// default actions follow positions while user overrides follow physical keys.
/// </summary>
public static class ShortcutWheel
{
    private static readonly ButtonAction[] DefaultSlotActions =
    [
        ButtonAction.SystemSearch,
        ButtonAction.VolumeMute,
        ButtonAction.Paste,
        ButtonAction.PlayPause,
        ButtonAction.ShowDesktop,
        ButtonAction.Screenshot,
        ButtonAction.Copy,
        ButtonAction.TaskView
    ];

    private static readonly RemoteButton[] DefaultButtons =
    [
        RemoteButton.Up, RemoteButton.Mute, RemoteButton.Right, RemoteButton.Netflix,
        RemoteButton.Down, RemoteButton.YouTube, RemoteButton.Left, RemoteButton.Home
    ];

    private static readonly RemoteButton[] XiaomiButtons =
    [
        RemoteButton.Up, RemoteButton.VolumeUp, RemoteButton.Right, RemoteButton.VolumeDown,
        RemoteButton.Down, RemoteButton.Menu, RemoteButton.Left, RemoteButton.Home
    ];

    private static readonly RemoteButton[] G10SProButtons =
    [
        RemoteButton.Up, RemoteButton.VolumeUp, RemoteButton.Right, RemoteButton.VolumeDown,
        RemoteButton.Down, RemoteButton.PageDown, RemoteButton.Left, RemoteButton.PageUp
    ];

    private static readonly RemoteButton[] T1Buttons =
    [
        RemoteButton.Up, RemoteButton.Home, RemoteButton.Right, RemoteButton.Menu,
        RemoteButton.Down, RemoteButton.Power, RemoteButton.Left, RemoteButton.Mute
    ];

    public static IReadOnlyList<RemoteButton> Buttons(RemoteModelType model) => model switch
    {
        RemoteModelType.G10SProBT => G10SProButtons,
        RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 => XiaomiButtons,
        RemoteModelType.T1Remote => T1Buttons,
        _ => DefaultButtons
    };

    public static Dictionary<RemoteButton, ConfiguredButtonAction> Defaults(RemoteModelType model)
    {
        var buttons = Buttons(model);
        var result = new Dictionary<RemoteButton, ConfiguredButtonAction>(buttons.Count);
        for (int i = 0; i < buttons.Count && i < DefaultSlotActions.Length; i++)
        {
            result[buttons[i]] = new ConfiguredButtonAction { Action = DefaultSlotActions[i] };
        }
        return result;
    }

    public static bool Allows(ButtonAction action) =>
        Enum.IsDefined(action) && action is not (ButtonAction.ToggleVoice or ButtonAction.OpenShortcutWheel or
            ButtonAction.DirectPassthrough or ButtonAction.RepeatSingleClick);

    public static bool Allows(ConfiguredButtonAction? configured) =>
        configured == null || Allows(configured.Action);
}
