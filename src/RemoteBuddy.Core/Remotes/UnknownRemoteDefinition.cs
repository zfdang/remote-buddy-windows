// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes.Xiaomi;

namespace RemoteBuddy.Core.Remotes;

public sealed class UnknownRemoteDefinition : XiaomiRemoteDefinitionBase
{
    private static readonly RemoteCapabilities SharedCapabilities = new(
        HasNativeKeyboardNavigation: true,
        DropsMultiKeyReleaseFrames: true);

    public override RemoteModelType ModelType => RemoteModelType.Unknown;
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_Unknown");
}
