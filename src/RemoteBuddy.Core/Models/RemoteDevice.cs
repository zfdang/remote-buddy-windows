// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.Core.Models;

public enum RemoteModelType
{
    Unknown = 0,
    XiaomiRC001,
    XiaomiRC003,
    GoogleG9N9N = 4,
    GoogleGY3LE,
    GoogleZTKAIR57,
    T1Remote,
    G10SProBT,
    OnnVoiceRemote
}

public enum G9N9NVoiceButtonMode
{
    HoldToTalk = 0,
    SmartToggle = 1
}

public enum RemoteConnectionDisplayState
{
    Disconnected = 0,
    Connecting,
    Connected,
    Sleeping,
    WaitingForWake,
    ConnectionFailed
}

public enum OrdinaryButtonCaptureStatus
{
    Unverified,
    Decoded
}

[Flags]
public enum OrdinaryButtonCaptureSource
{
    None = 0,
    RawInput = 1,
    DirectHid = 2,
    Gatt = 8,
    WudfTap = 16
}

public sealed record ButtonChannelPreference(
    OrdinaryButtonCaptureSource Source, RemoteModelType Model, string? Firmware, ushort? ProductVersion);

/// <summary>
/// Tolerant JSON converter for <see cref="RemoteDevice.PreferredButtonChannels"/> that skips
/// entries referencing removed or unknown enum values (such as legacy capture sources)
/// instead of failing deserialization of the entire <see cref="AppConfig"/>.
/// </summary>
public sealed class TolerantButtonChannelPreferencesConverter
    : JsonConverter<ConcurrentDictionary<RemoteButton, ButtonChannelPreference>>
{
    private const int ValidCaptureSourceMask =
        (int)(OrdinaryButtonCaptureSource.RawInput |
              OrdinaryButtonCaptureSource.DirectHid |
              OrdinaryButtonCaptureSource.Gatt |
              OrdinaryButtonCaptureSource.WudfTap);

    public override ConcurrentDictionary<RemoteButton, ButtonChannelPreference> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        var result = new ConcurrentDictionary<RemoteButton, ButtonChannelPreference>();
        if (reader.TokenType == JsonTokenType.Null) return result;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return result;
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject) return result;
            if (reader.TokenType != JsonTokenType.PropertyName) continue;

            string? buttonName = reader.GetString();
            if (!reader.Read()) break;

            using var doc = JsonDocument.ParseValue(ref reader);
            if (string.IsNullOrWhiteSpace(buttonName) ||
                !Enum.TryParse<RemoteButton>(buttonName, ignoreCase: true, out var button) ||
                !Enum.IsDefined(button))
            {
                continue;
            }

            if (TryParsePreference(doc.RootElement, out var preference))
            {
                result[button] = preference;
            }
        }

        return result;
    }

    public override void Write(
        Utf8JsonWriter writer,
        ConcurrentDictionary<RemoteButton, ButtonChannelPreference> value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (button, preference) in value)
        {
            writer.WritePropertyName(button.ToString());
            JsonSerializer.Serialize(writer, preference, options);
        }
        writer.WriteEndObject();
    }

    private static bool TryParsePreference(JsonElement element, out ButtonChannelPreference preference)
    {
        preference = null!;
        if (element.ValueKind != JsonValueKind.Object) return false;

        if (!TryGetPropertyIgnoreCase(element, "Source", out var sourceElement) ||
            !TryParseCaptureSource(sourceElement, out var source))
        {
            return false;
        }

        if (!TryGetPropertyIgnoreCase(element, "Model", out var modelElement) ||
            !TryParseModelType(modelElement, out var model))
        {
            return false;
        }

        string? firmware = null;
        if (TryGetPropertyIgnoreCase(element, "Firmware", out var firmwareElement) &&
            firmwareElement.ValueKind == JsonValueKind.String)
        {
            firmware = firmwareElement.GetString();
        }

        ushort? productVersion = null;
        if (TryGetPropertyIgnoreCase(element, "ProductVersion", out var versionElement) &&
            versionElement.ValueKind == JsonValueKind.Number &&
            versionElement.TryGetUInt16(out ushort parsedVersion))
        {
            productVersion = parsedVersion;
        }

        preference = new ButtonChannelPreference(source, model, firmware, productVersion);
        return true;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static bool TryParseCaptureSource(JsonElement element, out OrdinaryButtonCaptureSource source)
    {
        source = OrdinaryButtonCaptureSource.None;
        if (element.ValueKind == JsonValueKind.String)
        {
            string? text = element.GetString();
            if (string.IsNullOrWhiteSpace(text) ||
                !Enum.TryParse<OrdinaryButtonCaptureSource>(text, ignoreCase: true, out var parsed))
            {
                return false;
            }

            if (((int)parsed & ~ValidCaptureSourceMask) != 0) return false;
            source = parsed;
            return true;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int raw))
        {
            if (raw < 0 || (raw & ~ValidCaptureSourceMask) != 0) return false;
            source = (OrdinaryButtonCaptureSource)raw;
            return true;
        }

        return false;
    }

    private static bool TryParseModelType(JsonElement element, out RemoteModelType model)
    {
        model = RemoteModelType.Unknown;
        if (element.ValueKind == JsonValueKind.String)
        {
            string? text = element.GetString();
            return !string.IsNullOrWhiteSpace(text) &&
                Enum.TryParse(text, ignoreCase: true, out model) &&
                Enum.IsDefined(model);
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int raw))
        {
            var candidate = (RemoteModelType)raw;
            if (!Enum.IsDefined(candidate)) return false;
            model = candidate;
            return true;
        }

        return false;
    }
}

public partial class RemoteDevice : ObservableObject
{
    public override string ToString() => DisplayName;

    [JsonConverter(typeof(TolerantButtonChannelPreferencesConverter))]
    public ConcurrentDictionary<RemoteButton, ButtonChannelPreference> PreferredButtonChannels { get; set; } = [];

    [ObservableProperty]
    private string _id = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedAddress))]
    private ulong _bluetoothAddress;

    [ObservableProperty]
    private Guid? _containerId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DefaultDisplayName))]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    [NotifyPropertyChangedFor(nameof(CardSubtitleToolTip))]
    [NotifyPropertyChangedFor(nameof(EditAliasAccessibilityName))]
    private string _name = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomName))]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    [NotifyPropertyChangedFor(nameof(CardSubtitleToolTip))]
    [NotifyPropertyChangedFor(nameof(EditAliasAccessibilityName))]
    private string _customName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModelDisplayName))]
    [NotifyPropertyChangedFor(nameof(DefaultDisplayName))]
    [NotifyPropertyChangedFor(nameof(DisplayName))]
    [NotifyPropertyChangedFor(nameof(CardSubtitle))]
    [NotifyPropertyChangedFor(nameof(CardSubtitleToolTip))]
    [NotifyPropertyChangedFor(nameof(EditAliasAccessibilityName))]
    private RemoteModelType _modelType = RemoteModelType.Unknown;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isConnected;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusText))]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusIcon))]
    [NotifyPropertyChangedFor(nameof(ConnectionBadgeTextColor))]
    [NotifyPropertyChangedFor(nameof(ConnectionBadgeBackground))]
    [NotifyPropertyChangedFor(nameof(ConnectionBadgeBorderColor))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionBackground))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionBorderColor))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionForeground))]
    [NotifyPropertyChangedFor(nameof(ConnectActionText))]
    [NotifyPropertyChangedFor(nameof(ShowConnectionFailedGuidance))]
    [NotifyPropertyChangedFor(nameof(ShowWaitingForWakeGuidance))]
    private RemoteConnectionDisplayState _connectionDisplayState;

    partial void OnIsConnectedChanged(bool value)
    {
        if (value)
        {
            ConnectionDisplayState = RemoteConnectionDisplayState.Connected;
        }
        else if (ConnectionDisplayState == RemoteConnectionDisplayState.Connected)
        {
            ConnectionDisplayState = RemoteConnectionDisplayState.Disconnected;
        }
    }

    [JsonIgnore]
    public string ConnectionStatusText => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.Connected => AppLocalization.Get("Common_Connected"),
        RemoteConnectionDisplayState.Connecting => AppLocalization.Get("Common_Connecting"),
        RemoteConnectionDisplayState.Sleeping => AppLocalization.Get("Common_Sleeping"),
        RemoteConnectionDisplayState.WaitingForWake => AppLocalization.Get("Common_WaitingForWake"),
        RemoteConnectionDisplayState.ConnectionFailed => AppLocalization.Get("Common_ConnectionFailed"),
        _ => AppLocalization.Get("Common_Disconnected")
    };

    [JsonIgnore]
    public string ConnectionStatusIcon => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.Connected => "✓",
        RemoteConnectionDisplayState.Connecting => "…",
        RemoteConnectionDisplayState.Sleeping or RemoteConnectionDisplayState.WaitingForWake => "☾",
        RemoteConnectionDisplayState.ConnectionFailed => "⚠",
        _ => "○"
    };

    [JsonIgnore]
    public string ConnectionBadgeTextColor => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.Connected => "#44FF88",
        RemoteConnectionDisplayState.Connecting => "#88CCFF",
        RemoteConnectionDisplayState.ConnectionFailed => "#FF6666",
        _ => "#AAB1BE"
    };

    [JsonIgnore]
    public string ConnectionBadgeBackground => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.Connected => "#1C3827",
        RemoteConnectionDisplayState.Connecting => "#1E2836",
        RemoteConnectionDisplayState.ConnectionFailed => "#3D1818",
        _ => "#25272B"
    };

    [JsonIgnore]
    public string ConnectionBadgeBorderColor => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.Connected => "#2D6A42",
        RemoteConnectionDisplayState.Connecting => "#385373",
        RemoteConnectionDisplayState.ConnectionFailed => "#8A2D2D",
        _ => "#3E4249"
    };

    [JsonIgnore]
    public string PrimaryActionBackground => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.ConnectionFailed => "#3D1818",
        RemoteConnectionDisplayState.Disconnected => "#1B3C5E",
        _ => "#333842"
    };

    [JsonIgnore]
    public string PrimaryActionBorderColor => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.ConnectionFailed => "#8A2D2D",
        RemoteConnectionDisplayState.Disconnected => "#2F5987",
        _ => "#4A5260"
    };

    [JsonIgnore]
    public string PrimaryActionForeground => ConnectionDisplayState switch
    {
        RemoteConnectionDisplayState.ConnectionFailed => "#FF6666",
        RemoteConnectionDisplayState.Disconnected => "#82C4FF",
        _ => "#FFFFFF"
    };

    [JsonIgnore]
    public string ConnectActionText => AppLocalization.Get(
        ShowConnectionFailedGuidance ? "Devices_Recovery_RetryBtn" : "Devices_Connect");

    [JsonIgnore]
    public bool ShowConnectionFailedGuidance => ConnectionDisplayState == RemoteConnectionDisplayState.ConnectionFailed;

    [JsonIgnore]
    public bool ShowWaitingForWakeGuidance => ConnectionDisplayState == RemoteConnectionDisplayState.WaitingForWake;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HasBatteryLevel))]
    private int _batteryLevel = -1;

    [JsonIgnore]
    public bool HasBatteryLevel => BatteryLevel >= 0;

    private static readonly RemoteDeviceInformation EmptyHardwareInformation = new(0);

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(DisplayHardwareInformation))]
    [NotifyPropertyChangedFor(nameof(SpecificationSummary))]
    private RemoteDeviceInformation? _hardwareInformation;

    [JsonIgnore]
    public RemoteDeviceInformation DisplayHardwareInformation => HardwareInformation ?? EmptyHardwareInformation;

    // Device list refreshes recreate the WPF controls. Keep disclosure state for
    // the lifetime of this device instance, without writing it to configuration.
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isCardExpanded = true;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _areSpecificationsExpanded;

    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isGuideExpanded;

    [JsonIgnore]
    public string SpecificationSummary
    {
        get
        {
            var info = DisplayHardwareInformation;
            static string Field(string key, string? value) =>
                $"{AppLocalization.Get(key)} {(string.IsNullOrWhiteSpace(value) ? "—" : value)}";
            return string.Join(" · ",
                Field("Devices_Details_Manufacturer", info.ManufacturerName),
                Field("Devices_Details_Model", info.ModelNumber),
                Field("Devices_Details_Firmware", info.FirmwareRevision),
                Field("Devices_Details_Hardware", info.HardwareRevision));
        }
    }

    public const float DefaultMicrophoneGain = 3.1622777f; // +10 dB (20 * log10(3.1622777) = 10.0 dB)

    [ObservableProperty]
    private float _gain = DefaultMicrophoneGain;

    [ObservableProperty]
    private G9N9NVoiceButtonMode _voiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HasHidInfo))]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private string? _hidDevicePath;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private ushort _hidUsagePage;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private ushort _hidUsage;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(HidSpecSummary))]
    private int _hidReportLength;

    private const string ReadyHidCaptureToken = "__READY__";
    private string? _hidCaptureStatusToken;

    [JsonIgnore]
    public string HidCaptureStatus
    {
        get => _hidCaptureStatusToken switch
        {
            null => AppLocalization.Get("Devices_HidStatus_Pending"),
            ReadyHidCaptureToken => AppLocalization.Get("Devices_HidStatus_Ready"),
            _ => _hidCaptureStatusToken
        };
        set
        {
            string? normalized = value;
            if (string.IsNullOrEmpty(normalized) ||
                string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.ChineseCode, "Devices_HidStatus_Pending"), StringComparison.Ordinal) ||
                string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.EnglishCode, "Devices_HidStatus_Pending"), StringComparison.Ordinal))
            {
                normalized = null;
            }
            else if (string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.ChineseCode, "Devices_HidStatus_Ready"), StringComparison.Ordinal) ||
                     string.Equals(normalized, AppLocalization.GetForLanguage(AppLocalization.EnglishCode, "Devices_HidStatus_Ready"), StringComparison.Ordinal))
            {
                normalized = ReadyHidCaptureToken;
            }

            if (!string.Equals(_hidCaptureStatusToken, normalized, StringComparison.Ordinal))
            {
                _hidCaptureStatusToken = normalized;
                OnPropertyChanged();
            }
        }
    }

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(OrdinaryButtonCaptureSummary))]
    private OrdinaryButtonCaptureStatus _ordinaryButtonCapture;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(OrdinaryButtonCaptureSummary))]
    private OrdinaryButtonCaptureSource _ordinaryButtonCaptureSources;

    [JsonIgnore]
    public string OrdinaryButtonCaptureSummary
    {
        get
        {
            bool gatt = OrdinaryButtonCaptureSources.HasFlag(OrdinaryButtonCaptureSource.Gatt);
            if (OrdinaryButtonCapture != OrdinaryButtonCaptureStatus.Decoded)
                return AppLocalization.Get(gatt ? "Device_Capture_GattOnly" : "Device_Capture_Unverified");

            bool standard = (OrdinaryButtonCaptureSources &
                (OrdinaryButtonCaptureSource.RawInput | OrdinaryButtonCaptureSource.DirectHid)) != 0;
            bool driverHost = OrdinaryButtonCaptureSources.HasFlag(OrdinaryButtonCaptureSource.WudfTap);
            if (standard || driverHost)
            {
                string source = AppLocalization.Get((standard, driverHost) switch
                {
                    (true, true) => "Device_Source_StandardAndDriverHost",
                    (false, true) => "Device_Source_DriverHost",
                    _ => "Device_Source_Standard"
                });
                return AppLocalization.Format(gatt ? "Device_Capture_HidWithGatt" : "Device_Capture_Hid", source);
            }
            if (gatt) return AppLocalization.Get("Device_Capture_GattOnly");
            return AppLocalization.Get("Device_Capture_Other");
        }
    }

    [JsonIgnore]
    public bool HasHidInfo => !string.IsNullOrEmpty(HidDevicePath);

    [JsonIgnore]
    public string HidSpecSummary => HidUsagePage != 0
        ? AppLocalization.Format("Device_HidSpec_Format", HidUsagePage, HidUsage, HidReportLength)
        : AppLocalization.Get("Device_HidSpec_Default");

    [JsonIgnore]
    public IRemoteDefinition Definition => RemoteCatalog.Get(ModelType);

    [JsonIgnore]
    public bool SupportsVoiceButtonMode => Definition.Capabilities.SupportsSmartToggleVoiceMode;

    [JsonIgnore]
    public string FixedVoiceTrigger => SupportsVoiceButtonMode ? string.Empty : AppLocalization.Get(ModelType switch
    {
        RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 => "Devices_VoiceMode_HoldToTalk",
        RemoteModelType.OnnVoiceRemote or RemoteModelType.G10SProBT or RemoteModelType.T1Remote => "Devices_VoiceToggle",
        RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE or RemoteModelType.GoogleZTKAIR57 => "Devices_VoiceUnknown",
        RemoteModelType.Unknown => "Devices_VoiceUnknown",
        _ => "Devices_VoiceUnknown"
    });

    [JsonIgnore]
    public bool HasDeviceIllustration => ModelType != RemoteModelType.Unknown && !string.IsNullOrWhiteSpace(IllustrationSource);

    [JsonIgnore]
    public bool HasUsageGuide => ModelType != RemoteModelType.Unknown && UsageGuideSteps.Count > 0;

    [JsonIgnore]
    public string GuideTopics => ModelType switch
    {
        RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 => AppLocalization.Get("Devices_Topics_Xiaomi"),
        RemoteModelType.GoogleGY3LE => AppLocalization.Get(IsSmartToggleMode ? "Devices_Topics_Streamer" : "Devices_Topics_StreamerHold"),
        RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleZTKAIR57 =>
            AppLocalization.Get(IsSmartToggleMode ? "Devices_Topics_Google" : "Devices_Topics_GoogleHold"),
        RemoteModelType.T1Remote => AppLocalization.Get("Devices_Topics_T1"),
        RemoteModelType.G10SProBT => AppLocalization.Get("Devices_Topics_G10S"),
        RemoteModelType.OnnVoiceRemote => AppLocalization.Get("Devices_Topics_Onn"),
        _ => string.Empty
    };

    [JsonIgnore]
    public string UsageGuideTitle => Definition.GetUsageGuide().Title;

    [JsonIgnore]
    public IReadOnlyList<string> UsageGuideSteps => Definition.GetUsageGuide(VoiceButtonMode).Steps;

    [JsonIgnore]
    public bool IsG9N9N => ModelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE or RemoteModelType.GoogleZTKAIR57;
    [JsonIgnore]
    public bool IsG9N9NLayout => ModelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleZTKAIR57;
    [JsonIgnore]
    public bool IsGY3LELayout => ModelType == RemoteModelType.GoogleGY3LE;
    [JsonIgnore]
    public bool IsT1 => ModelType == RemoteModelType.T1Remote;
    [JsonIgnore]
    public bool IsG10SProBT => ModelType == RemoteModelType.G10SProBT;
    [JsonIgnore]
    public bool IsOnn => ModelType == RemoteModelType.OnnVoiceRemote;
    [JsonIgnore]
    public bool IsXiaomi => !IsG9N9N && !IsT1 && !IsG10SProBT && !IsOnn;

    public bool MatchesPhysicalDevice(RemoteDevice? other)
    {
        if (other == null) return false;
        if (BluetoothAddress != 0 && other.BluetoothAddress != 0)
        {
            return BluetoothAddress == other.BluetoothAddress;
        }
        return !string.IsNullOrEmpty(Id) && string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase);
    }

    [JsonIgnore]
    public string FormattedAddress
    {
        get
        {
            if (BluetoothAddress == 0) return AppLocalization.Get("Device_Address_Unknown");
            byte[] bytes = BitConverter.GetBytes(BluetoothAddress);
            return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
        }
    }

    [JsonIgnore]
    public string ModelDisplayName => Definition.GetDisplayName();

    [JsonIgnore]
    public bool HasCustomName => RemoteDeviceNamePolicy.NormalizeAlias(CustomName) != null;

    [JsonIgnore]
    public string DefaultDisplayName => RemoteDeviceNamePolicy.ResolveDefaultDisplayName(Name, ModelDisplayName);

    [JsonIgnore]
    public string DisplayName => RemoteDeviceNamePolicy.PreferredDisplayName(CustomName, Name, ModelDisplayName);

    [JsonIgnore]
    public string CardSubtitle => HasCustomName ? DefaultDisplayName : ModelDisplayName;

    [JsonIgnore]
    public string CardSubtitleToolTip => HasCustomName && !string.Equals(DefaultDisplayName, ModelDisplayName, StringComparison.OrdinalIgnoreCase)
        ? $"{DefaultDisplayName} · {ModelDisplayName}"
        : CardSubtitle;

    [JsonIgnore]
    public string EditAliasAccessibilityName => AppLocalization.Format("RemoteAlias_EditForDevice", DisplayName);

    [JsonIgnore]
    public string IllustrationSource => Definition.IllustrationResourcePath;

    [JsonIgnore]
    public string VoiceModeHelp => VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle
        ? AppLocalization.Get("Device_VoiceHelp_SmartToggle")
        : AppLocalization.Get("Device_VoiceHelp_HoldToTalk");

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(HidCaptureStatus));
        OnPropertyChanged(nameof(OrdinaryButtonCaptureSummary));
        OnPropertyChanged(nameof(HidSpecSummary));
        OnPropertyChanged(nameof(FormattedAddress));
        OnPropertyChanged(nameof(ModelDisplayName));
        OnPropertyChanged(nameof(DefaultDisplayName));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(CardSubtitle));
        OnPropertyChanged(nameof(CardSubtitleToolTip));
        OnPropertyChanged(nameof(EditAliasAccessibilityName));
        OnPropertyChanged(nameof(GuideTopics));
        OnPropertyChanged(nameof(FixedVoiceTrigger));
        OnPropertyChanged(nameof(UsageGuideTitle));
        OnPropertyChanged(nameof(UsageGuideSteps));
        OnPropertyChanged(nameof(VoiceModeHelp));
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(ConnectionDisplayState));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectActionText));
        OnPropertyChanged(nameof(ShowConnectionFailedGuidance));
        OnPropertyChanged(nameof(ShowWaitingForWakeGuidance));
        OnPropertyChanged(nameof(BatteryLevel));
        OnPropertyChanged(nameof(HardwareInformation));
        OnPropertyChanged(nameof(DisplayHardwareInformation));
        OnPropertyChanged(nameof(SpecificationSummary));
    }

    [JsonIgnore]
    public bool IsSmartToggleMode
    {
        get => VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle;
        set
        {
            if (value && VoiceButtonMode != G9N9NVoiceButtonMode.SmartToggle)
            {
                VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsHoldToTalkMode));
            }
        }
    }

    [JsonIgnore]
    public bool IsHoldToTalkMode
    {
        get => VoiceButtonMode == G9N9NVoiceButtonMode.HoldToTalk;
        set
        {
            if (value && VoiceButtonMode != G9N9NVoiceButtonMode.HoldToTalk)
            {
                VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsSmartToggleMode));
            }
        }
    }

    partial void OnVoiceButtonModeChanged(G9N9NVoiceButtonMode value)
    {
        OnPropertyChanged(nameof(VoiceModeHelp));
        OnPropertyChanged(nameof(GuideTopics));
        OnPropertyChanged(nameof(UsageGuideSteps));
        OnPropertyChanged(nameof(IsSmartToggleMode));
        OnPropertyChanged(nameof(IsHoldToTalkMode));
    }

    partial void OnModelTypeChanged(RemoteModelType value)
    {
        OnPropertyChanged(nameof(Definition));
        OnPropertyChanged(nameof(SupportsVoiceButtonMode));
        OnPropertyChanged(nameof(GuideTopics));
        OnPropertyChanged(nameof(FixedVoiceTrigger));
        OnPropertyChanged(nameof(UsageGuideTitle));
        OnPropertyChanged(nameof(UsageGuideSteps));
        OnPropertyChanged(nameof(IsG9N9N));
        OnPropertyChanged(nameof(IsG9N9NLayout));
        OnPropertyChanged(nameof(IsGY3LELayout));
        OnPropertyChanged(nameof(IsT1));
        OnPropertyChanged(nameof(IsG10SProBT));
        OnPropertyChanged(nameof(IsOnn));
        OnPropertyChanged(nameof(IsXiaomi));
        OnPropertyChanged(nameof(IllustrationSource));
        OnPropertyChanged(nameof(HasDeviceIllustration));
        OnPropertyChanged(nameof(HasUsageGuide));
    }

    [ObservableProperty]
    private List<ButtonMapping> _mappings = CreateDefaultMappings(RemoteModelType.Unknown);

    public List<ApplicationButtonProfile> ApplicationButtonProfiles { get; set; } = [];

    public List<string> SeededDefaultApplicationProfiles { get; set; } = [];

    /// <summary>
    /// Per-remote shortcut wheel overrides keyed by <see cref="RemoteButton"/> name.
    /// Only entries that differ from <see cref="ShortcutWheel.Defaults"/> are stored.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, ConfiguredButtonAction>? WheelOverrides { get; set; }

    [JsonIgnore]
    public IReadOnlyDictionary<RemoteButton, ConfiguredButtonAction> WheelActions
    {
        get
        {
            var actions = ShortcutWheel.Defaults(ModelType);
            if (WheelOverrides is { Count: > 0 } overrides)
            {
                foreach (var button in actions.Keys.ToArray())
                {
                    if (overrides.TryGetValue(button.ToString(), out var value) &&
                        value != null && ShortcutWheel.Allows(value.Action))
                    {
                        actions[button] = value.Clone();
                    }
                }
            }
            return actions;
        }
    }

    public ConfiguredButtonAction GetWheelAction(RemoteButton button)
    {
        var defaults = ShortcutWheel.Defaults(ModelType);
        if (!defaults.TryGetValue(button, out var fallback))
            return ConfiguredButtonAction.Disabled;

        if (WheelOverrides is { Count: > 0 } overrides &&
            overrides.TryGetValue(button.ToString(), out var value) &&
            value != null && ShortcutWheel.Allows(value.Action))
        {
            return value.Clone();
        }
        return fallback.Clone();
    }

    public bool SetWheelAction(RemoteButton button, ConfiguredButtonAction value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var defaults = ShortcutWheel.Defaults(ModelType);
        if (!defaults.TryGetValue(button, out var defaultAction)) return false;
        if (!ShortcutWheel.Allows(value.Action)) return false;

        var normalized = value.Clone();
        normalized.Normalize();
        if (!ShortcutWheel.Allows(normalized.Action)) return false;

        var overrides = WheelOverrides != null
            ? new Dictionary<string, ConfiguredButtonAction>(WheelOverrides, StringComparer.Ordinal)
            : new Dictionary<string, ConfiguredButtonAction>(StringComparer.Ordinal);
        if (normalized.Equals(defaultAction))
            overrides.Remove(button.ToString());
        else
            overrides[button.ToString()] = normalized;

        WheelOverrides = overrides.Count == 0 ? null : overrides;
        return true;
    }

    public void NormalizeWheelOverrides()
    {
        if (WheelOverrides == null) return;
        if (WheelOverrides.Count == 0)
        {
            WheelOverrides = null;
            return;
        }

        var defaults = ShortcutWheel.Defaults(ModelType);
        var normalized = new Dictionary<string, ConfiguredButtonAction>(StringComparer.Ordinal);
        foreach (var button in defaults.Keys)
        {
            if (!WheelOverrides.TryGetValue(button.ToString(), out var value) ||
                value == null || !ShortcutWheel.Allows(value.Action)) continue;
            var copy = value.Clone();
            copy.Normalize();
            if (copy.Equals(defaults[button])) continue;
            normalized[button.ToString()] = copy;
        }
        WheelOverrides = normalized.Count == 0 ? null : normalized;
    }

    /// <summary>
    /// Seeds built-in per-application shortcuts once per device, skipping buttons
    /// the user has customized and never replacing an existing application profile.
    /// </summary>
    public bool SeedDefaultApplicationProfiles()
    {
        var defaults = RemoteCatalog.Get(ModelType).CreateDefaultApplicationProfiles();
        if (defaults.Count == 0) return false;

        SeededDefaultApplicationProfiles ??= [];
        ApplicationButtonProfiles ??= [];
        var factoryMappings = CreateDefaultMappings(ModelType);
        var customizedButtons = (Mappings ?? [])
            .Where(mapping =>
            {
                var factory = factoryMappings.FirstOrDefault(candidate => candidate.Button == mapping.Button);
                return factory == null ||
                    !mapping.GetConfiguredAction(ButtonTrigger.SingleClick)
                        .Equals(factory.GetConfiguredAction(ButtonTrigger.SingleClick)) ||
                    !mapping.GetConfiguredAction(ButtonTrigger.DoubleClick)
                        .Equals(factory.GetConfiguredAction(ButtonTrigger.DoubleClick)) ||
                    !mapping.GetConfiguredAction(ButtonTrigger.LongPress)
                        .Equals(factory.GetConfiguredAction(ButtonTrigger.LongPress));
            })
            .Select(mapping => mapping.Button)
            .ToHashSet();

        // Onn can spare OK for Space only while Mute still provides Return and Send.
        if (IsOnn && (customizedButtons.Contains(RemoteButton.Mute) ||
                      Mappings?.Any(mapping => mapping.Button == RemoteButton.Mute) != true))
            customizedButtons.Add(RemoteButton.Ok);

        bool changed = false;
        foreach (var defaultProfile in defaults)
        {
            string key = defaultProfile.Preset?.ToString() ?? defaultProfile.ExecutablePath;
            if (string.IsNullOrEmpty(key) ||
                SeededDefaultApplicationProfiles.Contains(key, StringComparer.OrdinalIgnoreCase))
                continue;

            SeededDefaultApplicationProfiles.Add(key);
            changed = true;

            bool alreadyConfigured = ApplicationButtonProfiles.Any(existing =>
                existing.Matches(defaultProfile.ExecutablePath, null) ||
                defaultProfile.Matches(existing.ExecutablePath, existing.PackageFamilyName) ||
                (defaultProfile.Preset != null && existing.Preset == defaultProfile.Preset));
            if (alreadyConfigured) continue;

            var seeded = defaultProfile.Clone();
            seeded.Overrides.RemoveAll(ov => customizedButtons.Contains(ov.Button));
            if (seeded.Overrides.Count > 0)
                ApplicationButtonProfiles.Add(seeded);
        }
        return changed;
    }

    public IReadOnlyList<VoiceModeShortcut> GetVoiceModeShortcuts()
    {
        var result = new List<VoiceModeShortcut>();
        AppendVoiceModeShortcuts(result, null);
        foreach (var profile in ApplicationButtonProfiles)
        {
            AppendVoiceModeShortcuts(result, profile);
        }
        return result;
    }

    private void AppendVoiceModeShortcuts(List<VoiceModeShortcut> result, ApplicationButtonProfile? profile)
    {
        ButtonTrigger[] triggers = [ButtonTrigger.SingleClick, ButtonTrigger.DoubleClick, ButtonTrigger.LongPress];
        var matches = new List<VoiceModeShortcut>();
        foreach (var placement in Definition.MappingCanvas.ButtonPlacements)
        {
            var button = placement.Button;
            var inherited = Mappings.FirstOrDefault(m => m.Button == button);
            if (inherited == null) continue;
            var mapping = profile?.Resolve(inherited) ?? inherited;
            foreach (var trigger in triggers)
            {
                if (trigger != ButtonTrigger.SingleClick && IsSingleClickOnlyButton(ModelType, button)) continue;
                // List inherited gestures only once, under Global Mapping.
                if (profile != null && !profile.OverridesTrigger(button, trigger)) continue;
                var action = mapping.GetEffectiveAction(trigger);
                if (action.Action is not (ButtonAction.CycleVoiceInputMode or ButtonAction.SelectVoiceMode)) continue;
                if (profile != null && action.Equals(inherited.GetConfiguredAction(trigger))) continue;
                matches.Add(new VoiceModeShortcut(profile, button, trigger, action.Action, action.VoiceModeIndex));
            }
        }
        result.AddRange(matches.OrderBy(item =>
            item.Action == ButtonAction.CycleVoiceInputMode ? -1 : item.VoiceModeIndex ?? int.MaxValue));
    }

    public ButtonMapping? ResolveButtonMapping(RemoteButton button, string? applicationPath) =>
        ResolveButtonMapping(button, applicationPath, null, out _);

    public ButtonMapping? ResolveButtonMapping(RemoteButton button, string? applicationPath, out bool usesApplicationOverride) =>
        ResolveButtonMapping(button, applicationPath, null, out usesApplicationOverride);

    public ButtonMapping? ResolveButtonMapping(RemoteButton button, string? applicationPath, string? packageFamilyName) =>
        ResolveButtonMapping(button, applicationPath, packageFamilyName, out _);

    public ButtonMapping? ResolveButtonMapping(
        RemoteButton button,
        string? applicationPath,
        string? packageFamilyName,
        out bool usesApplicationOverride)
    {
        var inherited = Mappings?.FirstOrDefault(mapping => mapping.Button == button);
        var profile = ApplicationButtonProfiles.FirstOrDefault(profile =>
            profile.Matches(applicationPath, packageFamilyName));
        usesApplicationOverride = false;
        if (profile == null) return inherited;

        var resolved = profile.Resolve(inherited ?? new ButtonMapping { Button = button }, out usesApplicationOverride);
        return usesApplicationOverride ? resolved : inherited;
    }

    public static RemoteModelType RefineModelTypeFromHardware(RemoteModelType current, RemoteDeviceInformation? info) =>
        RemoteCatalog.RefineModelTypeFromHardware(current, info) ?? current;

    public bool ApplyHardwareModelRefinement(RemoteDeviceInformation? info) =>
        ApplyModelTypeChange(RefineModelTypeFromHardware(ModelType, info));

    public bool ApplyModelTypeChange(RemoteModelType targetModel)
    {
        if (targetModel == RemoteModelType.Unknown || targetModel == ModelType) return false;

        var previousModel = ModelType;
        var targetDefinition = RemoteCatalog.Get(targetModel);
        if (targetDefinition.TryMigrateMappingsOnRefinement(previousModel, Mappings, out var replacementMappings) &&
            replacementMappings != null)
        {
            Mappings = replacementMappings;
        }
        targetDefinition.MigrateApplicationProfileOverridesOnRefinement(previousModel, ApplicationButtonProfiles);

        ModelType = targetModel;
        NormalizeWheelOverrides();
        return true;
    }

    // G10S Pro BT Back/Home share one physical key: short press emits Back,
    // ~3s long press emits Home in firmware. Menu long press toggles backlight in
    // hardware. None of these buttons can carry app-level DoubleClick/LongPress gestures.
    public static bool IsSingleClickOnlyButton(RemoteModelType type, RemoteButton button) =>
        type == RemoteModelType.G10SProBT && button is RemoteButton.Back or RemoteButton.Home or RemoteButton.Menu;

    public static ConfiguredButtonAction GetDefaultAction(
        RemoteModelType type,
        RemoteButton button,
        ButtonTrigger trigger)
    {
        var defaults = CreateDefaultMappings(type);
        var match = defaults.FirstOrDefault(m => m.Button == button);
        return match?.GetConfiguredAction(trigger).Clone() ?? ConfiguredButtonAction.Disabled;
    }

    public static List<ButtonMapping> CreateDefaultMappings(RemoteModelType type) =>
        RemoteCatalog.Get(type).CreateDefaultMappings();
}

public enum ColorMode
{
    System,
    Light,
    Dark
}

public enum ActionFeedbackDisplayMode
{
    All,
    HideSuccess,
    Off
}

public static class ActionFeedbackDisplayModeHelper
{
    public static ActionFeedbackDisplayMode FromFlags(bool hideAll, bool hideSuccess) =>
        hideAll
            ? ActionFeedbackDisplayMode.Off
            : (hideSuccess ? ActionFeedbackDisplayMode.HideSuccess : ActionFeedbackDisplayMode.All);

    public static (bool HideAll, bool HideSuccess) ToFlags(ActionFeedbackDisplayMode mode, bool currentHideSuccess) =>
        mode switch
        {
            ActionFeedbackDisplayMode.All => (false, false),
            ActionFeedbackDisplayMode.HideSuccess => (false, true),
            ActionFeedbackDisplayMode.Off => (true, currentHideSuccess),
            _ => (false, currentHideSuccess)
        };
}

public class AppConfig
{
    public ColorMode ColorMode { get; set; } = ColorMode.System;
    public const int DefaultVoiceAutoStopMinutes = 5;
    public static IReadOnlyList<int> VoiceAutoStopOptions { get; } = Array.AsReadOnly(new[] { 3, 5, 10, 15, 30 });

    private int _voiceAutoStopMinutes = DefaultVoiceAutoStopMinutes;
    public int VoiceAutoStopMinutes
    {
        get => Volatile.Read(ref _voiceAutoStopMinutes);
        set => Volatile.Write(ref _voiceAutoStopMinutes,
            VoiceAutoStopOptions.Contains(value) ? value : DefaultVoiceAutoStopMinutes);
    }

    public const int CurrentVersion = 2;
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "system"; // "system", "zh-CN", "en-US"
    public bool LaunchAtStartup { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ReceiveUpdateNotifications { get; set; } = true;
    public bool DiagnosticLoggingEnabled { get; set; } = true;
    public bool HideAllActionFeedback { get; set; } = false;
    public bool HideSuccessActionFeedback { get; set; } = true;
    public bool HasCompletedOnboarding { get; set; } = false;
    public bool HasSkippedOnboarding { get; set; }
    public int NextGeneralTipIndex { get; set; } = 0;
    [JsonIgnore]
    public bool NeedsInitialOnboarding => !HasCompletedOnboarding && !HasSkippedOnboarding;

    public InputToolConfig InputTool { get; set; } = new();
    public VoiceInputModes VoiceInputModes { get; set; } = new();
    public List<RemoteDevice> Devices { get; set; } = new();
    public string? SelectedDeviceId { get; set; }
    public Dictionary<string, CatalogApplicationIntegrationConfig> CatalogAppIntegrations { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<CustomApplicationIntegration> CustomAppIntegrations { get; set; } = new();
    public List<CustomApplicationProfile> CustomApplications { get; set; } = new();

    public void SyncInputToolFromActiveVoiceMode()
    {
        if (VoiceInputModes?.Active is not { } active) return;
        InputTool ??= new();
        InputTool.Tool = active.Tool;
        InputTool.TriggerMode = active.TriggerMode;
        InputTool.Shortcut = active.Shortcut;
    }

    public RemoteDevice? ResolveSelectedDevice()
    {
        if (Devices == null || Devices.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(SelectedDeviceId))
        {
            var match = Devices.FirstOrDefault(d =>
                string.Equals(d.Id, SelectedDeviceId, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }
        return Devices[0];
    }

    /// <summary>
    /// Counts active button mappings referencing <paramref name="profileId"/> across all remotes,
    /// triggers, and per-application overrides. Only triggers whose action is
    /// <see cref="ButtonAction.OpenCustomApplication"/> are counted.
    /// </summary>
    public int CountCustomApplicationReferences(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return 0;

        int count = 0;
        foreach (var device in Devices ?? [])
        {
            foreach (var mapping in device.Mappings ?? [])
            {
                count += CountMatchingActions(mapping, profileId);
            }

            foreach (var appProfile in device.ApplicationButtonProfiles ?? [])
            {
                foreach (var ov in appProfile.Overrides ?? [])
                {
                    count += CountMatchingActions(ov, profileId);
                }
            }

            foreach (var wheelAction in (device.WheelOverrides ?? []).Values)
            {
                if (IsActiveCustomAppReference(wheelAction, profileId)) count++;
            }
        }
        return count;
    }

    /// <summary>
    /// Removes <paramref name="profileId"/> from <see cref="CustomApplications"/> and clears any
    /// matching references (including stale IDs and launch arguments) across all remotes, triggers,
    /// and per-application overrides, pruning overrides that become identical to their inherited defaults.
    /// </summary>
    public bool RemoveCustomApplicationProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return false;

        int removedProfiles = CustomApplications?.RemoveAll(a => string.Equals(a.Id, profileId, StringComparison.Ordinal)) ?? 0;
        bool cleanedAny = false;

        foreach (var device in Devices ?? [])
        {
            foreach (var mapping in device.Mappings ?? [])
            {
                if (ClearProfileReferences(mapping, profileId))
                {
                    cleanedAny = true;
                }
            }

            foreach (var appProfile in device.ApplicationButtonProfiles ?? [])
            {
                if (appProfile.Overrides == null || appProfile.Overrides.Count == 0) continue;

                var remaining = new List<ButtonMapping>(appProfile.Overrides.Count);
                foreach (var ov in appProfile.Overrides)
                {
                    if (ClearProfileReferences(ov, profileId))
                    {
                        cleanedAny = true;
                    }

                    var inherited = device.Mappings?.FirstOrDefault(m => m.Button == ov.Button)
                        ?? new ButtonMapping { Button = ov.Button };
                    if (ov.SingleClick != null && ov.SingleClick.Equals(inherited.GetConfiguredAction(ButtonTrigger.SingleClick)))
                        ov.SingleClick = null;
                    if (ov.DoubleClick != null && ov.DoubleClick.Equals(inherited.GetConfiguredAction(ButtonTrigger.DoubleClick)))
                        ov.DoubleClick = null;
                    if (ov.LongPress != null && ov.LongPress.Equals(inherited.GetConfiguredAction(ButtonTrigger.LongPress)))
                        ov.LongPress = null;

                    if (ov.SingleClick != null || ov.DoubleClick != null || ov.LongPress != null)
                    {
                        remaining.Add(ov);
                    }
                }
                appProfile.Overrides = remaining;
            }

            if (device.WheelOverrides is { Count: > 0 } wheelOverrides)
            {
                var defaults = ShortcutWheel.Defaults(device.ModelType);
                foreach (var button in wheelOverrides.Keys.ToArray())
                {
                    var action = wheelOverrides[button];
                    if (action == null) continue;
                    if (ClearActionReference(action, profileId))
                    {
                        cleanedAny = true;
                    }
                    if (Enum.TryParse<RemoteButton>(button, out var parsedButton) &&
                        defaults.TryGetValue(parsedButton, out var defaultAction) &&
                        action.Equals(defaultAction))
                    {
                        wheelOverrides.Remove(button);
                    }
                }
                if (wheelOverrides.Count == 0)
                {
                    device.WheelOverrides = null;
                }
            }
        }

        return removedProfiles > 0 || cleanedAny;
    }

    private static int CountMatchingActions(ButtonMapping mapping, string profileId)
    {
        int count = 0;
        if (IsActiveCustomAppReference(mapping.SingleClick, profileId)) count++;
        if (IsActiveCustomAppReference(mapping.DoubleClick, profileId)) count++;
        if (IsActiveCustomAppReference(mapping.LongPress, profileId)) count++;
        return count;
    }

    private static bool IsActiveCustomAppReference(ConfiguredButtonAction? action, string profileId) =>
        action is { Action: ButtonAction.OpenCustomApplication } &&
        string.Equals(action.ApplicationProfileId, profileId, StringComparison.Ordinal);

    private static bool ClearProfileReferences(ButtonMapping mapping, string profileId)
    {
        bool cleared = false;
        if (ClearActionReference(mapping.SingleClick, profileId)) cleared = true;
        if (ClearActionReference(mapping.DoubleClick, profileId)) cleared = true;
        if (ClearActionReference(mapping.LongPress, profileId)) cleared = true;
        return cleared;
    }

    private static bool ClearActionReference(ConfiguredButtonAction? action, string profileId)
    {
        if (action == null || !string.Equals(action.ApplicationProfileId, profileId, StringComparison.Ordinal))
            return false;

        action.ApplicationProfileId = null;
        action.Arguments = null;
        return true;
    }
}
