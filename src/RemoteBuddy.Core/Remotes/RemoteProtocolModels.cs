// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes;

public readonly record struct RemoteHidDecodeResult(
    bool Recognized,
    List<RemoteButton> Buttons,
    bool VoiceHoldPressed = false);
