// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Models;

public sealed record GeneralAppTip(
    string Id,
    string TitleKey,
    string SummaryKey,
    string FaqAnchor);

public static class GeneralAppTips
{
    public static IReadOnlyList<GeneralAppTip> All { get; } = Array.AsReadOnly(new[]
    {
        new GeneralAppTip(
            "app_integrations",
            "General_Tip_AppIntegrations_Title",
            "General_Tip_AppIntegrations_Summary",
            "app-integrations-overview"),
        new GeneralAppTip(
            "app_native_voice_mode",
            "General_Tip_AppNativeVoiceMode_Title",
            "General_Tip_AppNativeVoiceMode_Summary",
            "app-native-voice-mode"),
        new GeneralAppTip(
            "custom_app_integration",
            "General_Tip_CustomAppIntegration_Title",
            "General_Tip_CustomAppIntegration_Summary",
            "custom-integrations"),
        new GeneralAppTip(
            "per_app_mapping",
            "General_Tip_PerAppMapping_Title",
            "General_Tip_PerAppMapping_Summary",
            "per-app-mapping"),
        new GeneralAppTip(
            "shortcut_wheel",
            "General_Tip_ShortcutWheel_Title",
            "General_Tip_ShortcutWheel_Summary",
            "shortcut-wheel"),
        new GeneralAppTip(
            "scroll_target",
            "General_Tip_ScrollTarget_Title",
            "General_Tip_ScrollTarget_Summary",
            "scroll-target"),
        new GeneralAppTip(
            "browser_presets",
            "General_Tip_BrowserPresets_Title",
            "General_Tip_BrowserPresets_Summary",
            "per-app-mapping"),
        new GeneralAppTip(
            "direct_passthrough",
            "General_Tip_DirectPassthrough_Title",
            "General_Tip_DirectPassthrough_Summary",
            "direct-passthrough"),
        new GeneralAppTip(
            "common_phrases",
            "General_Tip_CommonPhrases_Title",
            "General_Tip_CommonPhrases_Summary",
            "common-phrases"),
        new GeneralAppTip(
            "multi_gesture",
            "General_Tip_MultiGesture_Title",
            "General_Tip_MultiGesture_Summary",
            "button-mapping-actions"),
        new GeneralAppTip(
            "custom_shortcut_sequence",
            "General_Tip_CustomShortcutSequence_Title",
            "General_Tip_CustomShortcutSequence_Summary",
            "button-mapping-actions"),
        new GeneralAppTip(
            "hold_tap_translation",
            "General_Tip_HoldTapTranslation_Title",
            "General_Tip_HoldTapTranslation_Summary",
            "input-tool-hold-vs-tap"),
        new GeneralAppTip(
            "switch_wetype_doubao",
            "General_Tip_SwitchWetypeDoubao_Title",
            "General_Tip_SwitchWetypeDoubao_Summary",
            "temporary-voice-shortcut"),
        new GeneralAppTip(
            "chatterfly_multi_mode",
            "General_Tip_ChatterflyMultiMode_Title",
            "General_Tip_ChatterflyMultiMode_Summary",
            "chatterfly-multi-mode"),
        new GeneralAppTip(
            "run_as_admin",
            "General_Tip_RunAsAdmin_Title",
            "General_Tip_RunAsAdmin_Summary",
            "windows-admin"),
        new GeneralAppTip(
            "auto_mic_switching",
            "General_Tip_AutoMicSwitching_Title",
            "General_Tip_AutoMicSwitching_Summary",
            "windows-input-methods"),
        new GeneralAppTip(
            "vb_cable_audio_output",
            "General_Tip_VbCableAudioOutput_Title",
            "General_Tip_VbCableAudioOutput_Summary",
            "windows-vb-cable"),
        new GeneralAppTip(
            "url_scheme_actions",
            "General_Tip_UrlSchemeActions_Title",
            "General_Tip_UrlSchemeActions_Summary",
            "button-mapping-actions"),
        new GeneralAppTip(
            "other_voice_tools",
            "General_Tip_OtherVoiceTools_Title",
            "General_Tip_OtherVoiceTools_Summary",
            "windows-input-methods"),
        new GeneralAppTip(
            "detect_new_remote",
            "General_Tip_DetectNewRemote_Title",
            "General_Tip_DetectNewRemote_Summary",
            "supported-remotes"),
    });
}

public static class GeneralAppTipRotation
{
    public static int NormalizeIndex(int index, int count)
    {
        if (count <= 0) return 0;
        int mod = index % count;
        return mod < 0 ? mod + count : mod;
    }

    public static (int CurrentIndex, int NextIndexToStore) SelectForVisit(int storedNextIndex, int count)
    {
        if (count <= 0) return (0, 0);
        int current = NormalizeIndex(storedNextIndex, count);
        int next = NormalizeIndex(current + 1, count);
        return (current, next);
    }

    public static (int CurrentIndex, int NextIndexToStore) Step(int currentIndex, int delta, int count)
    {
        if (count <= 0) return (0, 0);
        int next = NormalizeIndex(currentIndex + delta, count);
        int nextToStore = NormalizeIndex(next + 1, count);
        return (next, nextToStore);
    }
}
