// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes.GoogleG9N9N;
using RemoteBuddy.Core.Remotes.GoogleGY3LE;
using RemoteBuddy.Core.Remotes.T1Remote;
using RemoteBuddy.Core.Remotes.Xiaomi;

namespace RemoteBuddy.Core.Remotes;

/// <summary>
/// Central registry of all supported remote control definitions.
/// </summary>
public static class RemoteCatalog
{
    private static readonly UnknownRemoteDefinition UnknownDefinition = new();

    public static IReadOnlyList<IRemoteDefinition> All { get; } =
    [
        new T1RemoteDefinition(),
        new XiaomiARN9Remote(),
        new XiaomiRC003Remote(),
        new XiaomiRC001Remote(),
        new GoogleGY3LERemote(),
        new GoogleG9N9NRemote()
    ];

    private static readonly IReadOnlyDictionary<RemoteModelType, IRemoteDefinition> ByModel =
        All.ToDictionary(definition => definition.ModelType);

    public static IRemoteDefinition Get(RemoteModelType modelType) =>
        ByModel.TryGetValue(modelType, out var definition) ? definition : UnknownDefinition;

    public static IRemoteDefinition GetOrDefault(RemoteModelType? modelType) =>
        Get(modelType ?? RemoteModelType.Unknown);
}
