// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes;

internal static class BrowserMappingDefaults
{
    public static List<ApplicationButtonProfile> Create(RemoteModelType model) =>
    [
        new()
        {
            Preset = PresetApplication.Chrome,
            ExecutablePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            Overrides = OverridesFor(model)
        },
        new()
        {
            Preset = PresetApplication.Edge,
            ExecutablePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            Overrides = OverridesFor(model)
        }
    ];

    private static ConfiguredButtonAction Shortcut(string keys) =>
        new() { Action = ButtonAction.CustomShortcut, Shortcut = keys };

    private static List<ButtonMapping> OverridesFor(RemoteModelType model)
    {
        // T1 shares its direction and OK reports with the rear keyboard.
        if (model == RemoteModelType.T1Remote)
            return [new() { Button = RemoteButton.Menu, DoubleClick = Shortcut("Ctrl+Shift+Tab"), LongPress = Shortcut("Ctrl+Tab") }];

        List<ButtonMapping> overrides =
        [
            new() { Button = RemoteButton.Up, SingleClick = new() { Action = ButtonAction.ScrollUp } },
            new() { Button = RemoteButton.Down, SingleClick = new() { Action = ButtonAction.ScrollDown } }
        ];
        bool hasMediaKeys = model is RemoteModelType.GoogleG9N9N or RemoteModelType.OnnVoiceRemote;
        if (hasMediaKeys)
            overrides.Add(new() { Button = RemoteButton.Ok, SingleClick = new() { Action = ButtonAction.DirectPassthrough } });
        foreach (var button in new[] { RemoteButton.Left, RemoteButton.Right })
            overrides.Add(new() { Button = button, SingleClick = new() { Action = ButtonAction.DirectPassthrough } });

        if (hasMediaKeys)
        {
            overrides.Add(new()
            {
                Button = RemoteButton.YouTube,
                SingleClick = Shortcut("Ctrl+Shift+Tab"),
                LongPress = new() { Action = ButtonAction.Refresh }
            });
            overrides.Add(new()
            {
                Button = RemoteButton.Netflix,
                SingleClick = Shortcut("Ctrl+Tab"),
                LongPress = new() { Action = ButtonAction.CloseWindow }
            });
        }
        if (model == RemoteModelType.OnnVoiceRemote)
            overrides.Add(new() { Button = RemoteButton.Bookmark, SingleClick = Shortcut("Ctrl+D") });
        if (model is RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003)
        {
            overrides.Add(new() { Button = RemoteButton.Menu, LongPress = Shortcut("Ctrl+Shift+Tab") });
            overrides.Add(new() { Button = RemoteButton.LiveTv, LongPress = Shortcut("Ctrl+Tab") });
        }
        return overrides;
    }
}
