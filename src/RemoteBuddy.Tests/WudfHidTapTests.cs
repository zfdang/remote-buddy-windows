// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Core.Remotes.G10SProBT;
using RemoteBuddy.Core.Remotes.GoogleG9N9N;
using RemoteBuddy.Core.Remotes.T1Remote;
using RemoteBuddy.Core.Remotes.Xiaomi;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class WudfHidTapTests
{
    [Theory]
    [InlineData(0, WudfInjectResultKind.Skipped, "target_arch_mismatch")]
    [InlineData(5, WudfInjectResultKind.Failed, "target_arch_check_failed")]
    [InlineData(87, WudfInjectResultKind.Failed, "target_arch_check_failed")]
    public void ArchitectureCheckFailure_OnlyMismatchSuggestsNativeBuild(
        int error, WudfInjectResultKind expectedKind, string expectedReason)
    {
        var result = WudfInjectResult.ArchitectureCheckFailure(error);
        Assert.Equal(expectedKind, result.Kind);
        Assert.Equal(expectedReason, result.Reason);
        Assert.Equal(error, result.Win32Error);
        string hint = EnvironmentViewModel.ResolveWudfReasonGuidance(result.Reason);
        string mismatchHint = AppLocalization.Get("Env_Wudf_Hint_ArchMismatch");
        if (error == 0)
            Assert.Equal(mismatchHint, hint);
        else
            Assert.NotEqual(mismatchHint, hint);
    }

    [Fact]
    public void HidOverGattLayouts_ContainsAllVerifiedEntriesWithoutPdbFallback()
    {
        Assert.True(HidOverGattLayouts.GetCountFor(System.Runtime.InteropServices.Architecture.X64) >= 168, "Built-in x64 layout table must not lose verified entries.");
        Assert.True(HidOverGattLayouts.GetCountFor(System.Runtime.InteropServices.Architecture.Arm64) >= 100, "Built-in ARM64 layout table must not lose verified entries.");
        Assert.True(HidOverGattLayouts.Count >= 268, "Combined built-in layout table must not lose verified entries.");
        foreach (var (sha, layout) in HidOverGattLayouts.All)
        {
            Assert.Equal(64, sha.Length);
            Assert.Matches("^[0-9a-f]{64}$", sha);
            Assert.True(layout.OnReportValueChangedRva > 0);
            // 1703 (10.0.15063) stores the MAC-bearing object at this+0xC0 / this+0xC8;
            // all later branches use 8 or 24.
            Assert.Contains(layout.AddressOffset, new[] { 8, 24, 192, 200 });
        }

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "8A18571DDFA447BD590354CCDF7800B815A098806359AB195D395158F9D07CC5",
            out var matched));
        Assert.Equal(0x12FCCu, matched.OnReportValueChangedRva);
        Assert.Equal(24, matched.AddressOffset);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "f46dffc77f31f267e8cfd9e73621fe4629c6be5115ab8385de23d60070bb448a",
            out var latest));
        Assert.Equal(0x1B6A4u, latest.OnReportValueChangedRva);
        Assert.Equal(8, latest.AddressOffset);
        Assert.Equal("10.0.29704.1000", latest.BuildVersion);

        // Winbindex Insider build 29712.1013: no PE version resource; BuildVersion uses INF assemblyIdentity version
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "0acd5de167107c03fbf269bc250bcbe72af0dae653d36aa4c9fefef6dd62e81a",
            out var insider29712));
        Assert.Equal(0x1B704u, insider29712.OnReportValueChangedRva);
        Assert.Equal(8, insider29712.AddressOffset);
        Assert.Equal("10.0.29712.1013", insider29712.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "3680e91f000c18dad12d83189b2e7d30033439595e35f0ff04b7ab69d293911f",
            out var hogp22621));
        Assert.Equal(0x12FCCu, hogp22621.OnReportValueChangedRva);
        Assert.Equal(24, hogp22621.AddressOffset);
        Assert.Equal("10.0.22621.1578", hogp22621.BuildVersion);

        // issue #207: SHA-256 68347e2a... is 10.0.19041.3636 (not 10.0.19041.1)
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "68347e2a71a5204066be5dc2533de9b139c32265e5a8ad31323ef1388e754a83",
            out var hogp19041));
        Assert.Equal(0xF1B8u, hogp19041.OnReportValueChangedRva);
        Assert.Equal(24, hogp19041.AddressOffset);
        Assert.Equal("10.0.19041.3636", hogp19041.BuildVersion);

        // issue #293: second 10.0.19041.1 binary (SHA differs from 19dc8cb5...), reported on 22H2 19045.4353
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "74ec855cbe12ab938f5ae6546ef08c2bc88c0c00b12bc375eca420ef7c273946",
            out var hogp19041Alt));
        Assert.Equal(0xF1B8u, hogp19041Alt.OnReportValueChangedRva);
        Assert.Equal(24, hogp19041Alt.AddressOffset);
        Assert.Equal("10.0.19041.1", hogp19041Alt.BuildVersion);

        // Reconstructed from PA30 deltas with TargetHash verification + PDB RVA
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "8d8f902eba79fca768442b562a43a986b5c5c2b7088f78e7a865e6525fb0f7f1",
            out var hogp19041Later));
        Assert.Equal(0xF1B8u, hogp19041Later.OnReportValueChangedRva);
        Assert.Equal(24, hogp19041Later.AddressOffset);
        Assert.Equal("10.0.19041.4355", hogp19041Later.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "2f8c0e79c97c3db304306413b638e1feb36463e1566b15728dc6aeded7d0e081",
            out var hogp19041Latest));
        Assert.Equal(0xF378u, hogp19041Latest.OnReportValueChangedRva);
        Assert.Equal(24, hogp19041Latest.AddressOffset);
        Assert.Equal("10.0.19041.5848", hogp19041Latest.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "b2a4ae4829ae36991ef334ded3c2fe0ee89f4185c2e625954a5bf652120f8451",
            out var hogpUnversioned));
        Assert.Equal(0xCD40u, hogpUnversioned.OnReportValueChangedRva);
        Assert.Equal(24, hogpUnversioned.AddressOffset);

        // Verified from official UUP / original ISO media (SHA-256 + PDB RVA + disassembly)
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "777855f4af15742eeb825b151ad87aaca57e3fdae80cfa6978dc76d1dd327137",
            out var hogp16299));
        Assert.Equal(0xF038u, hogp16299.OnReportValueChangedRva);
        Assert.Equal(24, hogp16299.AddressOffset);
        Assert.Equal("10.0.16299.15", hogp16299.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "c2df20af84831d4a11ed2223bbd5a3b2f0b6dfa5ce2b8125a5c14d6abb182e61",
            out var hogp18362));
        Assert.Equal(0xEBC4u, hogp18362.OnReportValueChangedRva);
        Assert.Equal(24, hogp18362.AddressOffset);
        Assert.Equal("10.0.18362.1", hogp18362.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "74cec06c599ccea1d113efd8b29a9487f01099a7168de59f0a02a4bdeac2c5c4",
            out var hogp18362Later));
        Assert.Equal(0xEB64u, hogp18362Later.OnReportValueChangedRva);
        Assert.Equal(24, hogp18362Later.AddressOffset);
        Assert.Equal("10.0.18362.1316", hogp18362Later.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "7f8b32d7c9871957a6432f28cb7181c2cb72dbe84e49d7fb7966a340210fca3f",
            out var hogp22000));
        Assert.Equal(0x135C4u, hogp22000.OnReportValueChangedRva);
        Assert.Equal(24, hogp22000.AddressOffset);
        Assert.Equal("10.0.22000.1", hogp22000.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "2e34a54990c8be86e7cb4f8b490ad63fb6ffbeb0df1f2d86337a6cc9591ebcef",
            out var hogp22621Rtm));
        Assert.Equal(0x12C48u, hogp22621Rtm.OnReportValueChangedRva);
        Assert.Equal(24, hogp22621Rtm.AddressOffset);
        Assert.Equal("10.0.22621.1", hogp22621Rtm.BuildVersion);

        // 1703 RTM original ISO (this+0xC0 / this+0xC8 verified against 16299.15 basic block)
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "5ec15392c44f0fe0c25f1e36913d0b5671cc8a11acc7e30cba54be43d9536f13",
            out var hogp15063));
        Assert.Equal(0x121D4u, hogp15063.OnReportValueChangedRva);
        Assert.Equal(192, hogp15063.AddressOffset);
        Assert.Equal("10.0.15063.0", hogp15063.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "67ac3125ed992f0cea155c1eaa3c75f3bd377f4b338a2b86fe8c0223b59a20aa",
            out var hogp15063Later));
        Assert.Equal(0x12340u, hogp15063Later.OnReportValueChangedRva);
        Assert.Equal(192, hogp15063Later.AddressOffset);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "c0b66927de04017e2fac7397d44574fb225243031e7d9a4f8bd8f65ee892fb3e",
            out var hogp15063Latest));
        Assert.Equal(0x1243Cu, hogp15063Latest.OnReportValueChangedRva);
        Assert.Equal(200, hogp15063Latest.AddressOffset);

        // Win11 LCU PA30 reconstructed from UUP PSTREAM (TargetHash MD5 + PDB RVA + this+0x18)
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "5b9d2af3b1c8170b46da67830a8cf012b9fac06f0c61b53b5d60f45c9215c39f",
            out var hogp22621Lcu));
        Assert.Equal(0x12C48u, hogp22621Lcu.OnReportValueChangedRva);
        Assert.Equal(24, hogp22621Lcu.AddressOffset);
        Assert.Equal("10.0.22621.2506", hogp22621Lcu.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "f1c9e7ccb5a6e0d0a6da23420d1e8e8560d68070cd897e68828d3f63ed3a6dd3",
            out var hogp22621LcuLatest));
        Assert.Equal(0x1312Cu, hogp22621LcuLatest.OnReportValueChangedRva);
        Assert.Equal(24, hogp22621LcuLatest.AddressOffset);
        Assert.Equal("10.0.22621.5415", hogp22621LcuLatest.BuildVersion);

        // Delisted UUP builds reconstructed via nearby online builds' PSTREAM (.psf) PA30 deltas
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "cf1a68e877f582b64fcd47a615e43450e79e962395c5b09c595de2f6efefeb4f",
            out var hogp22000Lcu));
        Assert.Equal(0x135C4u, hogp22000Lcu.OnReportValueChangedRva);
        Assert.Equal(24, hogp22000Lcu.AddressOffset);
        Assert.Equal("10.0.22000.653", hogp22000Lcu.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "d0130d9960c52cdeb10379102a09d050fb926e676eec675972243ce2ccd622b6",
            out var hogp22621Lcu5331));
        Assert.Equal(0x1312Cu, hogp22621Lcu5331.OnReportValueChangedRva);
        Assert.Equal(24, hogp22621Lcu5331.AddressOffset);
        Assert.Equal("10.0.22621.5331", hogp22621Lcu5331.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "5207616c61e263c08cd0a3576c0c911a6605bb22beb6ac922f987aeb096b8596",
            out var hogp22621Lcu5840));
        Assert.Equal(0x12FCCu, hogp22621Lcu5840.OnReportValueChangedRva);
        Assert.Equal(24, hogp22621Lcu5840.AddressOffset);
        Assert.Equal("10.0.22621.5840", hogp22621Lcu5840.BuildVersion);

        // 19041.3570 (KB5031356) reconstructed from nested KB CAB PA30 (TargetHash MD5 + PDB RVA);
        // 22000.652 (KB5012643) reconstructed from its own UUP PSTREAM PA30 (TargetHash MD5);
        // 28000.1896 (KB5083806/KB5089548) resolved from exact MSDL match and .pdata/byte
        // comparison with PDB-verified 28000.2179 (PDB 404 for 28000.1896).
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "e74b913a4603d8a52ad5e0046839c7937cff2d75cb7c03f8c0c92bd6941f3d03",
            out var hogp19041Lcu));
        Assert.Equal(0xF1B8u, hogp19041Lcu.OnReportValueChangedRva);
        Assert.Equal(24, hogp19041Lcu.AddressOffset);
        Assert.Equal("10.0.19041.3570", hogp19041Lcu.BuildVersion);
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "e8e9af097de4f5665616aeda11d4a91e95836a6742da39a3d4bb6e94d1c811ed",
            out var hogp22000Preview));
        Assert.Equal(0x135C4u, hogp22000Preview.OnReportValueChangedRva);
        Assert.Equal(24, hogp22000Preview.AddressOffset);
        Assert.Equal("10.0.22000.652", hogp22000Preview.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "e1a9914ca86c214326466a8c5e4634b0f0654d8b96b4aedca39ebeee1e10bb0a",
            out var hogp28000Preview));
        Assert.Equal(0x1826Cu, hogp28000Preview.OnReportValueChangedRva);
        Assert.Equal(24, hogp28000Preview.AddressOffset);
        Assert.Equal("10.0.28000.1896", hogp28000Preview.BuildVersion);

        // 26100.8941 (Insider 26320.10270, issue #224): exact MSDL DLL + PDB RVA, .pdata entry, and [this+8] MAC reads.
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "dc7d7ea4932b967f25d95d5761cf3b65a04bae07c06c1127f5da98c0a43c56ab",
            out var hogp26100Insider));
        Assert.Equal(0x1890Cu, hogp26100Insider.OnReportValueChangedRva);
        Assert.Equal(8, hogp26100Insider.AddressOffset);
        Assert.Equal("10.0.26100.8941", hogp26100Insider.BuildVersion);

        // Winbindex Insider x64 batch: exact-MSDL DLL + PDB RVA + [this+8] MAC reads.
        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "16eee11a6672f761c88e95cd1a0d4dc60b47b6eaa863a8bcd6307039327b13d7",
            out var hogp26100Insider2));
        Assert.Equal(0x1890Cu, hogp26100Insider2.OnReportValueChangedRva);
        Assert.Equal(8, hogp26100Insider2.AddressOffset);
        Assert.Equal("10.0.26100.10280", hogp26100Insider2.BuildVersion);

        Assert.True(HidOverGattLayouts.TryResolveBySha256(
            "039511cc2282eb37c418fe62b4b9f78995e1b79bb02ed37675de3796b00c1173",
            out var hogpCanaryInsider));
        Assert.Equal(0x15174u, hogpCanaryInsider.OnReportValueChangedRva);
        Assert.Equal(8, hogpCanaryInsider.AddressOffset);
        Assert.Equal("10.0.29680.1000", hogpCanaryInsider.BuildVersion);

        Assert.False(HidOverGattLayouts.TryResolveBySha256(new string('0', 64), out _));
        Assert.False(HidOverGattLayouts.TryResolveBySha256("", out _));
    }

    [Fact]
    public void HidOverGattLayouts_ResolveFromFile_ComputesExactSha256()
    {
        string temp = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temp, "not-a-known-dll"u8.ToArray());
            bool found = HidOverGattLayouts.TryResolveFromFile(temp, out _, out string sha);
            Assert.False(found);
            Assert.Equal(64, sha.Length);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void HidKeyboardUsageMap_MapsNavigationAndDirectSuppressKeys()
    {
        Assert.True(HidKeyboardUsageMap.TryGetKeyboardUsage(RemoteButton.Up, out byte up));
        Assert.Equal(0x52, up);
        Assert.Equal(RemoteButton.Up, HidKeyboardUsageMap.MapKeyboardUsage(up));

        Assert.True(HidKeyboardUsageMap.TryGetKeyboardUsage(RemoteButton.Menu, out byte menu));
        Assert.Equal(0x65, menu);
        Assert.Equal(RemoteButton.Menu, HidKeyboardUsageMap.MapKeyboardUsage(menu));

        Assert.True(HidKeyboardUsageMap.TryGetKeyboardUsageForVirtualKey(0x5D, out byte apps));
        Assert.Equal(0x65, apps);

        byte[] report = [0x01, 0x00, 0x00, 0x52, 0x28, 0x00, 0x00, 0x00, 0x00];
        Assert.True(HidKeyboardUsageMap.TryReadKeyboardUsages(report, out var usages));
        Assert.Equal([0x28, 0x52], usages.OrderBy(x => x).ToArray());

        byte[] consumer = [0x02, 0xE9, 0x00];
        Assert.True(HidKeyboardUsageMap.TryReadConsumerUsage(consumer, out ushort cUsage));
        Assert.Equal(0x00E9, cUsage);
        Assert.Equal(RemoteButton.VolumeUp, HidKeyboardUsageMap.MapConsumerUsage(cUsage));
        Assert.Equal(RemoteButton.Voice, HidKeyboardUsageMap.MapKeyboardUsage(HidKeyboardUsageMap.UsageF5));
        Assert.Equal(RemoteButton.Voice, HidKeyboardUsageMap.MapConsumerUsage(HidKeyboardUsageMap.ConsumerAcSearch));
    }

    [Fact]
    public void DirectPassthrough_OnlyFiveButtonsSupported()
    {
        foreach (var button in new[] { RemoteButton.Up, RemoteButton.Down, RemoteButton.Left, RemoteButton.Right, RemoteButton.Ok })
        {
            Assert.True(ButtonActionCatalog.SupportsDirectPassthrough(button, RemoteModelType.XiaomiRC003));
        }

        Assert.False(ButtonActionCatalog.SupportsDirectPassthrough(RemoteButton.Back, RemoteModelType.XiaomiRC003));
        Assert.DoesNotContain(ButtonAction.DirectPassthrough, ButtonActionCatalog.GetPickerActions(
            new HashSet<PresetApplication>(), ButtonAction.Disabled, RemoteButton.Back, ButtonTrigger.SingleClick, RemoteModelType.XiaomiRC003));
    }

    [Fact]
    public void WudfHostLocator_MatchesByContainerAndMac_AndChecksExclusivity()
    {
        Guid targetCid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Guid otherCid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        ulong targetMac = 0x112233AABBCC;
        var nodes = new WudfRegistryHidNode[]
        {
            new("{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&012717_pid&32b8_112233aabbcc", "inst1", targetCid, 4200),
            new("{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&0118d1_pid&9450_deadbeef0001", "inst2", otherCid, 4200),
        };

        Assert.True(WudfHostLocator.TryFindHost(nodes, targetMac, targetCid, out var target, out string reason));
        Assert.Equal(4200, target.HostPid);
        Assert.Equal(targetMac, target.BluetoothAddress);
        Assert.Equal(WudfHostLocator.ComputeSourceKey(targetCid), target.SourceKey);
        Assert.Equal("matched_unique", reason);

        // Shared host with two distinct ContainerIDs (including non-HID UMDF drivers) must NOT be marked exclusive.
        Assert.False(WudfHostLocator.IsHostExclusiveForDevice(nodes, 4200, targetCid));
        Assert.True(WudfHostLocator.IsHostExclusiveForDevice(nodes[..1], 4200, targetCid));
        var mixedBusNodes = new WudfRegistryHidNode[]
        {
            nodes[0],
            new("USB\\VID_04F2&PID_B604", "inst_cam", otherCid, 4200)
        };
        Assert.False(WudfHostLocator.IsHostExclusiveForDevice(mixedBusNodes, 4200, targetCid));
        var missingCidNodes = new WudfRegistryHidNode[]
        {
            nodes[0],
            new("USB\\VID_04F2&PID_B604", "inst_unknown", null, 4200)
        };
        Assert.False(WudfHostLocator.IsHostExclusiveForDevice(missingCidNodes, 4200, targetCid));

        byte[] macBytes = WudfHostLocator.ToReversedMacBytes(targetMac);
        Assert.Equal([0xCC, 0xBB, 0xAA, 0x33, 0x22, 0x11], macBytes);
    }

    [Fact]
    public void WudfHostLocator_ReadsHostPidAsDwordOrQword()
    {
        if (!OperatingSystem.IsWindows()) return;

        string keyPath = $@"Software\RemoteBuddy.Tests\WudfHostPid-{Guid.NewGuid():N}";
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        Assert.NotNull(key);
        try
        {
            key.SetValue("HostPid", 3804L, RegistryValueKind.QWord);
            Assert.True(WudfHostLocator.TryReadHostPid(key, out int qwordPid));
            Assert.Equal(3804, qwordPid);

            key.SetValue("HostPid", 4200, RegistryValueKind.DWord);
            Assert.True(WudfHostLocator.TryReadHostPid(key, out int dwordPid));
            Assert.Equal(4200, dwordPid);

            key.SetValue("HostPid", 0L, RegistryValueKind.QWord);
            Assert.False(WudfHostLocator.TryReadHostPid(key, out _));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void WudfHostLocator_RejectsAmbiguousHosts()
    {
        ulong mac = 0x112233445566;
        Guid cidA = Guid.Parse("10000000-0000-0000-0000-000000000001");
        Guid cidB = Guid.Parse("10000000-0000-0000-0000-000000000002");
        var nodes = new WudfRegistryHidNode[]
        {
            new("{00001812-0000-1000-8000-00805f9b34fb}_112233445566", "a", cidA, 1000),
            new("{00001812-0000-1000-8000-00805f9b34fb}_112233445566", "b", cidB, 2000),
        };

        Assert.False(WudfHostLocator.TryFindHost(nodes, mac, null, out _, out string reason));
        Assert.Equal("ambiguous_host", reason);

        Assert.True(WudfHostLocator.TryFindHost(nodes, mac, cidB, out var exact, out string exactReason));
        Assert.Equal(2000, exact.HostPid);
        // Conflicting ContainerID nodes are filtered out before matching, leaving one candidate.
        Assert.Equal("matched_unique", exactReason);
    }

    [Fact]
    public void WudfHostLocator_RejectsConflictingContainerId()
    {
        ulong mac = 0x112233445566;
        Guid cidA = Guid.Parse("10000000-0000-0000-0000-000000000001");
        Guid cidB = Guid.Parse("10000000-0000-0000-0000-000000000002");
        var nodes = new WudfRegistryHidNode[]
        {
            new("{00001812-0000-1000-8000-00805f9b34fb}_112233445566", "a", cidA, 1000),
        };

        Assert.False(WudfHostLocator.TryFindHost(nodes, mac, cidB, out _, out string reason));
        Assert.Equal("no_matching_host", reason);
    }

    [Fact]
    public void WudfGadgetScript_GeneratesValidConfigAndResolvedTemplate()
    {
        string configJson = WudfGadgetScript.BuildConfigJson(45678, "abc123");
        using var doc = JsonDocument.Parse(configJson);
        var interaction = doc.RootElement.GetProperty("interaction");
        Assert.Equal("script", interaction.GetProperty("type").GetString());
        Assert.Equal("reload", interaction.GetProperty("on_change").GetString());
        Assert.Equal(45678, interaction.GetProperty("parameters").GetProperty("port").GetInt32());
        Assert.Equal("abc123", interaction.GetProperty("parameters").GetProperty("token").GetString());
        Assert.Equal("qjs", doc.RootElement.GetProperty("runtime").GetString());

        string script = WudfGadgetScript.BuildScriptSource(45678, "abc123");
        Assert.DoesNotContain("__INTERCEPT_PROTOCOL__", script);
        Assert.DoesNotContain("__SCRIPT_BUILD_ID__", script);
        Assert.DoesNotContain("__MAX_INTERCEPT_LEASE_MS__", script);
        Assert.DoesNotContain("__UMDF_COPY_IOCTL__", script);
        Assert.DoesNotContain("__SCRIPT_PORT__", script);
        Assert.DoesNotContain("__SCRIPT_TOKEN__", script);
        Assert.DoesNotContain("__CONFIG_POLL_INTERVAL_MS__", script);
        Assert.DoesNotContain("__GADGET_DLL_NAME__", script);
        Assert.DoesNotContain("__GADGET_CONFIG_NAME__", script);
        Assert.Contains("const SCRIPT_PORT = 45678;", script);
        Assert.Contains("const SCRIPT_TOKEN = \"abc123\";", script);
        Assert.Equal(1000, WudfGadgetScript.ConfigPollIntervalMs);
        Assert.Contains($"const CONFIG_POLL_INTERVAL_MS = {WudfGadgetScript.ConfigPollIntervalMs};", script);
        Assert.Contains("function readRuntimeConfig()", script);
        Assert.Contains("function pollRuntimeConfig()", script);
        Assert.Contains("const diskConfig = readRuntimeConfig();", script);
        Assert.Contains("const attemptHost = host;", script);
        Assert.Contains("const attemptPort = port;", script);
        Assert.Contains("const attemptToken = authToken;", script);
        Assert.Contains("activeConfigSignature !== attemptSig", script);
        Assert.DoesNotContain("__SCRIPT_CONFIG_PATH__", script);
        Assert.Contains("const SCRIPT_CONFIG_PATH = \"\";", script);
        Assert.Contains("connect_source: attemptSource", script);
        Assert.Contains("config_poll_error: lastConfigPollError", script);
        Assert.Contains("disabledSignature", script);
        Assert.Contains("clearInterval(configPollTimer);", script);

        string scriptWithPath = WudfGadgetScript.BuildScriptSource(45678, "abc123", 0, @"C:\RB\RemoteBuddyHidTap.config");
        Assert.Contains("const SCRIPT_CONFIG_PATH = \"C:\\\\RB\\\\RemoteBuddyHidTap.config\";", scriptWithPath);
        Assert.Contains("0x80018483", script);
        Assert.Contains("const INTERCEPT_PROTOCOL = 2;", script);
        Assert.DoesNotContain("HOGP_INDEXED_USAGES", script);
        Assert.Contains("const intercepted = !observeOnly;", script);
        Assert.Contains("dataPtr.writeByteArray(zeroed);", script);
        Assert.Contains("let disabledByHost = false;", script);
        Assert.Contains("key: candidate.source_key,", script);
        Assert.Contains("lastTargetCopyMs", script);
        Assert.Contains("processKeyboardCopy", script);
        Assert.Contains("processConsumerCopy", script);
        Assert.Contains("ptrOut.add(1).writeByteArray(new Uint8Array(EXPECTED_KBD_LENGTH - 1));", script);
        Assert.Contains("ptrOut.add(1).writeByteArray([0, 0]);", script);
        Assert.DoesNotContain("keyboardUsages.has", script);
        Assert.DoesNotContain("consumerUsages.has", script);
        Assert.DoesNotContain("candidate.neutral", script);
        Assert.Contains("processHogpBuffer", script);
        Assert.Contains("hogpTargetMacs", script);
        Assert.Contains("macHex.match(/../g).reverse().join", script);
        Assert.Contains("hogp_diag", script);
        Assert.Contains("boundCopyHandles", script);
        Assert.Contains("RemoteBuddy physical remote v1", script);
        Assert.Contains("orig.and(uint64(\"0x8000000000000000\"))", script);
        Assert.DoesNotContain("orig.and(ptr(", script);
        Assert.DoesNotContain("orig.toUInt32()", script);

        string disarmedScript = WudfGadgetScript.BuildScriptSource(0, string.Empty);
        Assert.Contains("const SCRIPT_PORT = 0;", disarmedScript);
        Assert.Contains("const SCRIPT_TOKEN = \"\";", disarmedScript);

        // Runtime directories stay inside the app directory and remain isolated per host PID
        // so multiple WUDFHost processes never collide.
        string dirA = WudfHostInjector.GetRuntimeDirectory(1001);
        string dirB = WudfHostInjector.GetRuntimeDirectory(2002);
        Assert.NotEqual(dirA, dirB);
        Assert.StartsWith(AppContext.BaseDirectory, dirA, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(AppContext.BaseDirectory, dirB, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("pid-1001", dirA, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("pid-2002", dirB, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WudfHidTapReceiver_AuthenticatesDispatchesAndReleasesOnDisconnect()
    {
        ulong mac = 0x112233AABBCC;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        var layout = new HidOverGattLayout(0x12FCC, 24, "10.0.22621.1409");
        var target = new WudfTapTargetConfig(mac, sourceKey, true, layout,
            NonManaged: new HidHookNonManagedSpec([4], [5], [2]));

        using var receiver = new WudfHidTapReceiver();
        var kbdEvents = new List<(ulong Addr, RemoteButton Btn, bool Down, bool Intercepted)>();
        var consumerEvents = new List<(ulong Addr, RemoteButton Btn, bool Down, bool Intercepted)>();
        var forcedReleases = new List<(ulong Addr, RemoteButton Btn, bool IsKeyboard, string Reason)>();
        var hogpReports = new List<(ulong Addr, byte[] Data)>();
        var rawEvents = new List<WudfTapRawEvent>();
        var readyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hogpTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hogpReleaseTcs = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);

        receiver.KeyboardButtonEvent += (a, b, d, i) =>
        {
            lock (kbdEvents) kbdEvents.Add((a, b, d, i));
            if (d) readyTcs.TrySetResult();
        };
        receiver.ConsumerButtonEvent += (a, b, d, i) => consumerEvents.Add((a, b, d, i));
        receiver.ForcedButtonReleaseRequested += (a, b, isKbd, reason) =>
        {
            lock (forcedReleases) forcedReleases.Add((a, b, isKbd, reason));
            if (isKbd && b == RemoteButton.Menu) releaseTcs.TrySetResult();
        };
        receiver.RawEventReceived += raw => { lock (rawEvents) rawEvents.Add(raw); };
        receiver.HogpReportReceived += (a, data) =>
        {
            hogpReports.Add((a, data));
            hogpTcs.TrySetResult();
        };
        receiver.HogpReleaseAllRequested += a => hogpReleaseTcs.TrySetResult(a);

        Assert.True(receiver.StartServer(target));
        Assert.True(receiver.ListenPort > 0);

        // Bad token must be rejected.
        using (var badClient = new TcpClient())
        {
            await badClient.ConnectAsync("127.0.0.1", receiver.ListenPort);
            using var bw = new StreamWriter(badClient.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            await bw.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "ready",
                token = "wrong-token",
                pid = 999,
                hook_installed = true,
                protocol = WudfGadgetScript.InterceptProtocolVersion
            }));
            await bw.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "keyboard_report",
                raw = "010000650000000000"
            }));
            await Task.Delay(100);
            Assert.False(receiver.IsActive);
            Assert.Empty(kbdEvents);
        }

        // Valid token authenticates and receives enable payload with built-in layout.
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "ready",
                token = receiver.SessionTokenForTest,
                pid = 4200,
                hook_installed = true,
                hogp_hook_state = "ready",
                source_entry_status = "hooked",
                protocol = WudfGadgetScript.InterceptProtocolVersion
            }));

            string? enableLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(enableLine);
            using (var enableDoc = JsonDocument.Parse(enableLine!))
            {
                var root = enableDoc.RootElement;
                Assert.Equal("enable", root.GetProperty("action").GetString());
                var enabledTarget = Assert.Single(root.GetProperty("targets").EnumerateArray());
                Assert.Equal(sourceKey, enabledTarget.GetProperty("selected_key").GetString());
                Assert.Equal("ccbbaa332211", enabledTarget.GetProperty("mac_hex").GetString());
                Assert.False(enabledTarget.GetProperty("observe_only").GetBoolean());
                Assert.Equal([4], enabledTarget.GetProperty("non_managed_report_ids").EnumerateArray().Select(v => v.GetInt32()).ToArray());
                Assert.Equal([5], enabledTarget.GetProperty("non_managed_hogp_lengths").EnumerateArray().Select(v => v.GetInt32()).ToArray());
                Assert.Equal([2], enabledTarget.GetProperty("non_managed_hogp_excluded_first_bytes").EnumerateArray().Select(v => v.GetInt32()).ToArray());
                Assert.Equal(0x12FCC, root.GetProperty("hogp_layout").GetProperty("rva").GetInt32());
                Assert.Equal(24, root.GetProperty("hogp_layout").GetProperty("address_offset").GetInt32());
            }

            Assert.True(receiver.IsActive);
            Assert.Equal("hooked", receiver.SourceEntryStatus);

            // Copy candidate matches selected source -> bind_copy_handle.
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "copy_candidate",
                handle = "0x1234",
                epoch = 1,
                source_key = sourceKey
            }));
            string? bindLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(bindLine);
            Assert.Contains("bind_copy_handle", bindLine);

            // Keyboard Menu press (0x65) and release.
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "keyboard_report",
                raw = "010000650000000000",
                intercepted = true,
                source_key = sourceKey
            }));
            await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Consumer VolumeUp press (0x00E9).
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "consumer_report",
                raw = "02e900",
                intercepted = true,
                source_key = sourceKey
            }));

            // Malformed JSON and wrong field types must be logged and ignored without killing the loop.
            await writer.WriteLineAsync("{not-json");
            await writer.WriteLineAsync("{\"kind\":123}");
            await writer.WriteLineAsync("{\"kind\":\"copy_candidate\",\"handle\":\"0x1234\",\"epoch\":\"bad\"}");

            // HOGP 8-byte indexed report still succeeds after malformed lines and preserves intercepted flag.
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "hogp_report",
                raw = "0300000000000000",
                len = 8,
                intercepted = true,
                source_key = sourceKey
            }));
            await hogpTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Single(hogpReports);
            Assert.Equal(8, hogpReports[0].Data.Length);
            lock (rawEvents)
            {
                Assert.Contains(rawEvents, e => e.Kind == "hogp_report" && e.Intercepted && e.ByteCount == 8);
            }
        }

        // Disconnecting while Menu/VolumeUp are held must emit forced release cancellations (not normal key-ups).
        await releaseTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(mac, await hogpReleaseTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        lock (kbdEvents)
        {
            Assert.Contains(kbdEvents, e => e.Btn == RemoteButton.Menu && e.Down && e.Intercepted);
            Assert.DoesNotContain(kbdEvents, e => e.Btn == RemoteButton.Menu && !e.Down);
        }
        Assert.Contains(consumerEvents, e => e.Btn == RemoteButton.VolumeUp && e.Down && e.Intercepted);
        Assert.DoesNotContain(consumerEvents, e => e.Btn == RemoteButton.VolumeUp && !e.Down);
        lock (forcedReleases)
        {
            Assert.Contains(forcedReleases, e => e.Addr == mac && e.Btn == RemoteButton.Menu && e.IsKeyboard && e.Reason == "client_disconnected");
            Assert.Contains(forcedReleases, e => e.Addr == mac && e.Btn == RemoteButton.VolumeUp && !e.IsKeyboard && e.Reason == "client_disconnected");
        }
    }

    [Fact]
    public async Task WudfHidTapReceiver_DispatchesAllTargetKeyboardUsagesRegardlessOfSuppressionSet()
    {
        ulong mac = 0x961B5CF862EB;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        // Suppression set intentionally omits arrow/return usages: the Hook zeroes all reports and
        // the receiver must still dispatch them so the app can apply default mappings or passthrough.
        var target = new WudfTapTargetConfig(mac, sourceKey, true);

        using var receiver = new WudfHidTapReceiver();
        var downTcs = new TaskCompletionSource<RemoteButton>(TaskCreationOptions.RunContinuationsAsynchronously);
        var upTcs = new TaskCompletionSource<RemoteButton>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.KeyboardButtonEvent += (_, btn, isDown, _) =>
        {
            if (isDown) downTcs.TrySetResult(btn);
            else upTcs.TrySetResult(btn);
        };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 4200,
            hook_installed = true,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(receiver.IsActive);

        // G10S Left arrow (0x50) in a 9-byte UMDF_COPY_IOCTL keyboard report.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "010000500000000000",
            intercepted = true,
            source_key = sourceKey
        }));
        Assert.Equal(RemoteButton.Left, await downTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "010000000000000000",
            intercepted = true,
            source_key = sourceKey
        }));
        Assert.Equal(RemoteButton.Left, await upTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void FridaGadgetAssets_UsesPinnedHashesAndRejectsTampering()
    {
        Assert.Equal("17.32.3", FridaGadgetAssets.Version);
        Assert.Equal("79cef9a3e446b234caa88a2a5b65464e1ee8f3ee9e4540be09a210212d2f2fe9", FridaGadgetAssets.X64ArchiveSha256);
        Assert.Equal("ee48ff97e478a08eda8805fe702b721a40eb245fbc279aa881693b389c125390", FridaGadgetAssets.X64DllSha256);
        Assert.Equal("245031fc16b9ea2f20daf5f10cb8628c8b4647831a082245f507d5ff75085072", FridaGadgetAssets.Arm64ArchiveSha256);
        Assert.Equal("ebf16c91b07d8d5457fa28b86e00cd16480ca884ecca73491184bc1d9e21c02e", FridaGadgetAssets.Arm64DllSha256);
        Assert.Equal(FridaGadgetAssets.GetArchiveSha256(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture), FridaGadgetAssets.ArchiveSha256);
        Assert.Equal(FridaGadgetAssets.GetDllSha256(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture), FridaGadgetAssets.DllSha256);
        Assert.True(FridaGadgetAssets.IsSupportedArchitecture(System.Runtime.InteropServices.Architecture.X64));
        Assert.True(FridaGadgetAssets.IsSupportedArchitecture(System.Runtime.InteropServices.Architecture.Arm64));
        Assert.False(FridaGadgetAssets.IsSupportedArchitecture(System.Runtime.InteropServices.Architecture.X86));

        string temp = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temp, [1, 2, 3, 4]);
            Assert.False(FridaGadgetAssets.VerifyDllHash(temp, out string actual));
            Assert.Equal(64, actual.Length);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void HidOverGattLayouts_SeparatesX64AndArm64TablesAndReadsPeMachine()
    {
        // Representative PDB-verified ARM64 layouts across all 5 branches (incl. Issue #257).
        var arm64Samples = new (string Sha, uint Rva, int Offset, string Version)[]
        {
            ("3245dca69585cea421fc14e821982105de7245abe14a7880167bedb786456759", 0x100F8u, 24, "10.0.19041.7850"),
            ("fff3275522ccc93606b737e7d4cccc71a608351794395e76771e78890dd0f78f", 0x14028u, 24, "10.0.22621.1"),
            ("0396df917e0a75775b8fd48cc766fe68fadd6008a23473102fd31ba5669d158b", 0x19028u, 24, "10.0.22621.3810"),
            ("499429181db38df1818acba35184154fb2d5b9bb72075f4376e95ff5bbc88625", 0x14368u, 24, "10.0.22621.5840"),
            ("7f5472af6c1f7b35c43a8a4554744905297098cd277eb7fab4e6d27eec030207", 0x14368u, 24, "10.0.22621.7640"),
            ("d97a48b7dbe62475a6e8e06f94885dd8489ba0ebd69940b9c480fa503b01b772", 0x13968u, 24, "10.0.26100.1"),
            ("b58c082d165224605ca4b0a07e2ec81e87d374b38b147ae62a9c4825ed23a951", 0x1A358u, 24, "10.0.26100.5074"),
            ("6effac31febb413050ffbaa90a8966c9c9e2bd1a9e99d08cf6d79f2388b40589", 0x1A668u, 8, "10.0.26100.9818"),
            ("9c700a3f5b9df52e04230b01aae1a172e362fb4a13af018b16472c395ad2811c", 0x18F18u, 24, "10.0.28000.1896"),
            ("204d6d0bccfd6cd21b46ed4830a062cf5305dee6607ce3ad461c8a04283160ca", 0x1A6D8u, 8, "10.0.28000.3614"),
            ("bfaf1a14aaf8bd2ecd95f27f3e0e8b096edef981b589d7c19d9f15ecad9ed08a", 0x1DA78u, 8, "10.0.29728.1002"),
        };
        foreach (var sample in arm64Samples)
        {
            Assert.True(HidOverGattLayouts.TryResolveBySha256(sample.Sha, out var combined));
            Assert.Equal(sample.Rva, combined.OnReportValueChangedRva);
            Assert.Equal(sample.Offset, combined.AddressOffset);
            Assert.Equal(sample.Version, combined.BuildVersion);

            Assert.True(HidOverGattLayouts.TryResolveBySha256(sample.Sha, System.Runtime.InteropServices.Architecture.Arm64, out var arm64Layout));
            Assert.Equal(sample.Rva, arm64Layout.OnReportValueChangedRva);
            Assert.Equal(sample.Offset, arm64Layout.AddressOffset);
            Assert.False(HidOverGattLayouts.TryResolveBySha256(sample.Sha, System.Runtime.InteropServices.Architecture.X64, out _));
        }

        // Synthetic PE header checks for x64 and ARM64 + non-PE fallback.
        string x64File = CreateSyntheticPeFile(HidOverGattLayouts.PeMachineX64);
        string arm64File = CreateSyntheticPeFile(HidOverGattLayouts.PeMachineArm64);
        string nonPeFile = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(nonPeFile, "not-a-pe"u8.ToArray());

            Assert.True(HidOverGattLayouts.TryReadPeMachine(x64File, out ushort x64Mach));
            Assert.Equal(HidOverGattLayouts.PeMachineX64, x64Mach);
            Assert.Equal("x64", HidOverGattLayouts.FormatPeMachine(x64Mach));

            Assert.True(HidOverGattLayouts.TryReadPeMachine(arm64File, out ushort arm64Mach));
            Assert.Equal(HidOverGattLayouts.PeMachineArm64, arm64Mach);
            Assert.Equal("arm64", HidOverGattLayouts.FormatPeMachine(arm64Mach));

            Assert.False(HidOverGattLayouts.TryReadPeMachine(nonPeFile, out ushort unknownMach));
            Assert.Equal(0, unknownMach);

            // Cross-arch DLL must never trigger UnknownHogpDllReporter.
            string wrongArchFile = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64
                ? x64File
                : arm64File;
            Assert.Null(UnknownHogpDllReporter.Inspect(wrongArchFile));
        }
        finally
        {
            File.Delete(x64File);
            File.Delete(arm64File);
            File.Delete(nonPeFile);
        }
    }

    [Theory]
    [InlineData(System.Runtime.InteropServices.Architecture.X64, 0, HidOverGattLayouts.PeMachineX64, true)]
    [InlineData(System.Runtime.InteropServices.Architecture.X64, 0, HidOverGattLayouts.PeMachineArm64, false)]
    [InlineData(System.Runtime.InteropServices.Architecture.X64, HidOverGattLayouts.PeMachineX64, HidOverGattLayouts.PeMachineArm64, true)]
    [InlineData(System.Runtime.InteropServices.Architecture.Arm64, 0, HidOverGattLayouts.PeMachineArm64, true)]
    [InlineData(System.Runtime.InteropServices.Architecture.Arm64, 0, HidOverGattLayouts.PeMachineX64, false)]
    [InlineData(System.Runtime.InteropServices.Architecture.X86, 0, HidOverGattLayouts.PeMachineX64, false)]
    public void WudfHostInjector_VerifiesTargetHostArchitectureCompatibility(
        System.Runtime.InteropServices.Architecture currentArch,
        ushort targetProcessMachine,
        ushort targetNativeMachine,
        bool expected)
    {
        Assert.Equal(expected, WudfHostInjector.IsTargetHostArchitectureCompatible(currentArch, targetProcessMachine, targetNativeMachine));
    }

    private static string CreateSyntheticPeFile(ushort machine)
    {
        string path = Path.GetTempFileName();
        byte[] bytes = new byte[0x80];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.TryWriteBytes(bytes.AsSpan(0x3C), 0x40);
        bytes[0x40] = (byte)'P';
        bytes[0x41] = (byte)'E';
        BitConverter.TryWriteBytes(bytes.AsSpan(0x44), machine);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task WudfHidTapReceiver_InterceptExpired_ReleasesHeldKeysAndDeactivates()
    {
        ulong mac = 0x112233AABBCC;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        var target = new WudfTapTargetConfig(mac, sourceKey, true);

        using var receiver = new WudfHidTapReceiver();
        var downTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var forcedUpTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var normalUpFired = false;
        var hogpReleaseTcs = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var expiredStatusTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        receiver.KeyboardButtonEvent += (_, btn, isDown, _) =>
        {
            if (btn == RemoteButton.Menu && isDown) downTcs.TrySetResult();
            if (btn == RemoteButton.Menu && !isDown) normalUpFired = true;
        };
        receiver.ForcedButtonReleaseRequested += (_, btn, isKeyboard, reason) =>
        {
            if (btn == RemoteButton.Menu && isKeyboard) forcedUpTcs.TrySetResult(reason);
        };
        receiver.HogpReleaseAllRequested += a => hogpReleaseTcs.TrySetResult(a);
        receiver.StatusChanged += (status, reason) =>
        {
            if (status == WudfTapStatus.Disconnected && reason.StartsWith("intercept_expired:", StringComparison.Ordinal))
                expiredStatusTcs.TrySetResult(reason);
        };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 4200,
            hook_installed = true,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        _ = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(receiver.IsActive);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new { kind = "keyboard_report", raw = "010000650000000000", source_key = sourceKey }));
        await downTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await writer.WriteLineAsync(JsonSerializer.Serialize(new { kind = "intercept_expired", reason = "lease_timeout" }));
        Assert.Equal("intercept_expired:lease_timeout", await forcedUpTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(normalUpFired);
        Assert.Equal(mac, await hogpReleaseTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        string expiredReason = await expiredStatusTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("intercept_expired:lease_timeout", expiredReason);
        Assert.False(receiver.IsActive);
        Assert.Equal(WudfTapStatus.Disconnected, receiver.Status);

        // Receiver must immediately re-send enable to self-heal the live Gadget session.
        string? reEnableLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(reEnableLine);
        using (var reEnableDoc = JsonDocument.Parse(reEnableLine!))
        {
            Assert.Equal("enable", reEnableDoc.RootElement.GetProperty("action").GetString());
            Assert.Equal(sourceKey, Assert.Single(reEnableDoc.RootElement.GetProperty("targets").EnumerateArray()).GetProperty("selected_key").GetString());
        }

        // Gadget acknowledges re-enable -> receiver restores active state and lease renewal.
        var reEnabledTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.StatusChanged += (status, reason) =>
        {
            if (status == WudfTapStatus.Connected && reason == "re_enabled")
                reEnabledTcs.TrySetResult(reason);
        };
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "control_ack",
            action = "enable",
            accepted = true,
            detail = "ready"
        }));
        Assert.Equal("re_enabled", await reEnabledTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(receiver.IsActive);
        Assert.True(receiver.IsHogpHookReady);
        Assert.Equal(WudfTapStatus.Connected, receiver.Status);
    }

    [Fact]
    public void WudfHidTapReceiver_StartAndInject_DisarmsSpecificHostPidOnTimeout()
    {
        ulong mac = 0x112233AABBCC;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        var target = new WudfTapTargetConfig(mac, sourceKey, true);

        int disarmedPid = 0;
        using var receiver = new WudfHidTapReceiver();
        var result = receiver.StartAndInject(
            hostPid: 7788,
            target: target,
            injector: (_, _, _) => new WudfInjectResult(WudfInjectResultKind.Failed, "remote_load_timeout"),
            disarmConfig: pid => disarmedPid = pid);

        Assert.False(result.Succeeded);
        Assert.Equal(7788, disarmedPid);
        Assert.Equal(WudfTapStatus.Failed, receiver.Status);
    }

    [Fact]
    public async Task WudfHidTapReceiver_SharedHost_MultipleTargetsRouteBySourceKey()
    {
        ulong addrA = 0xC05D39C2CC72;
        ulong addrB = 0x4754514CA28D;
        string keyA = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        string keyB = WudfHostLocator.ComputeSourceKey(Guid.Parse("22222222-3333-4444-5555-666666666666"));
        var layout = new HidOverGattLayout(0x18DAC, 8, "10.0.26100.9818");
        var targetA = new WudfTapTargetConfig(addrA, keyA, false, layout);
        var targetB = new WudfTapTargetConfig(addrB, keyB, false, layout);

        using var receiver = new WudfHidTapReceiver();
        var kbdEvents = new List<(ulong Addr, RemoteButton Btn, bool Down)>();
        var consumerEvents = new List<(ulong Addr, RemoteButton Btn, bool Down)>();
        var hogpEvents = new List<ulong>();
        var rawEvents = new List<WudfTapRawEvent>();
        var releasedAddresses = new List<ulong>();
        var forcedReleases = new List<(ulong Addr, RemoteButton Btn, bool IsKeyboard, string Reason)>();
        var kbdATcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consBTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hogpBTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var kbdBTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        receiver.KeyboardButtonEvent += (a, b, d, _) =>
        {
            lock (kbdEvents) kbdEvents.Add((a, b, d));
            if (a == addrA && d) kbdATcs.TrySetResult();
            if (a == addrB && d) kbdBTcs.TrySetResult();
        };
        receiver.ConsumerButtonEvent += (a, b, d, _) =>
        {
            lock (consumerEvents) consumerEvents.Add((a, b, d));
            if (a == addrB && d) consBTcs.TrySetResult();
        };
        receiver.ForcedButtonReleaseRequested += (a, b, isKbd, reason) =>
        {
            lock (forcedReleases) forcedReleases.Add((a, b, isKbd, reason));
        };
        receiver.HogpReportReceived += (a, _) => { hogpEvents.Add(a); if (a == addrB) hogpBTcs.TrySetResult(); };
        receiver.RawEventReceived += raw => { lock (rawEvents) rawEvents.Add(raw); };
        receiver.HogpReleaseAllRequested += a =>
        {
            releasedAddresses.Add(a);
            if (a == addrB) releaseTcs.TrySetResult();
        };

        Assert.True(receiver.StartServer([targetA, targetB], "fixed-test-token"));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

        static async Task<JsonElement> ReadActionAsync(StreamReader reader, string action)
        {
            for (int i = 0; i < 16; i++)
            {
                string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.NotNull(line);
                using var doc = JsonDocument.Parse(line!);
                if (doc.RootElement.GetProperty("action").GetString() == action)
                    return doc.RootElement.Clone();
            }
            throw new Xunit.Sdk.XunitException($"did not receive action={action}");
        }

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 3804,
            hook_installed = true,
            hogp_hook_state = "ready",
            source_entry_status = "verified",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        var enableDoc = await ReadActionAsync(reader, "enable");
        {
            Assert.Equal(0x18DAC, enableDoc.GetProperty("hogp_layout").GetProperty("rva").GetInt32());
            var targets = enableDoc.GetProperty("targets").EnumerateArray().ToArray();
            Assert.Equal(2, targets.Length);
            Assert.Equal(keyA, targets[0].GetProperty("selected_key").GetString());
            Assert.Equal("72ccc2395dc0", targets[0].GetProperty("mac_hex").GetString());
            Assert.Equal(keyB, targets[1].GetProperty("selected_key").GetString());
            Assert.Equal("8da24c515447", targets[1].GetProperty("mac_hex").GetString());
        }

        // UMDF copy handle belonging to the second device must be bound by its source key.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "copy_candidate",
            handle = "0xBEEF",
            epoch = 7,
            source_key = keyB
        }));
        var bindDoc = await ReadActionAsync(reader, "bind_copy_handle");
        Assert.Equal("0xBEEF", bindDoc.GetProperty("handle").GetString());

        // First device keyboard voice key.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "0100003e0000000000",
            intercepted = true,
            source_key = keyA
        }));
        await kbdATcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(kbdEvents, e => e.Addr == addrA && e.Btn == RemoteButton.Voice && e.Down);

        // Second device consumer and HOGP reports.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "consumer_report",
            raw = "02e900",
            intercepted = true,
            source_key = keyB
        }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "hogp_report",
            raw = "0300000000000000",
            intercepted = true,
            source_key = keyB
        }));
        await consBTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await hogpBTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(consumerEvents, e => e.Addr == addrB && e.Btn == RemoteButton.VolumeUp && e.Down);
        Assert.Equal([addrB], hogpEvents);
        Assert.Contains(rawEvents, e => e.BluetoothAddress == addrA && e.Kind == "keyboard_report");
        Assert.Contains(rawEvents, e => e.BluetoothAddress == addrB && e.Kind == "hogp_report");

        // Unknown source key must not be routed to either device.
        // A subsequent control line acts as an ordering barrier on the same TCP stream.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "010000650000000000",
            source_key = new string('0', 64)
        }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "copy_candidate",
            handle = "0xDEAD",
            epoch = 8,
            source_key = new string('0', 64)
        }));
        var rejectDoc = await ReadActionAsync(reader, "reject_copy_handle");
        Assert.Equal("0xDEAD", rejectDoc.GetProperty("handle").GetString());
        Assert.DoesNotContain(kbdEvents, e => e.Addr == addrB && e.Btn == RemoteButton.Menu);

        // Removing one target re-enables the Gadget with the remaining target only.
        receiver.RemoveTarget(addrA);
        var reEnableDoc = await ReadActionAsync(reader, "enable");
        {
            var remaining = Assert.Single(reEnableDoc.GetProperty("targets").EnumerateArray());
            Assert.Equal(keyB, remaining.GetProperty("selected_key").GetString());
        }
        Assert.False(receiver.HasTarget(addrA));
        Assert.True(receiver.HasTarget(addrB));

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "010000650000000000",
            intercepted = true,
            source_key = keyB
        }));
        await kbdBTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(kbdEvents, e => e.Addr == addrB && e.Btn == RemoteButton.Menu && e.Down);

        // Disconnect emits forced release cancellation and HOGP release for the remaining device only.
        client.Close();
        await releaseTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lock (kbdEvents)
        {
            Assert.DoesNotContain(kbdEvents, e => e.Addr == addrB && e.Btn == RemoteButton.Menu && !e.Down);
        }
        lock (forcedReleases)
        {
            Assert.Contains(forcedReleases, e => e.Addr == addrB && e.Btn == RemoteButton.Menu && e.IsKeyboard && e.Reason == "client_disconnected");
        }
        Assert.Equal([addrA, addrB], releasedAddresses);
    }

    [Fact]
    public void EnvironmentViewModel_WudfDiagnostics_PreservesRawMetadataAndActionableHints()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage("zh-CN");
            var vm = new EnvironmentViewModel(() => true);

            Assert.Equal("17.32.3", vm.WudfGadgetVersion);
            Assert.Equal(FridaGadgetAssets.DllSha256[..12], vm.WudfGadgetExpectedSha256Prefix);

            // Matched hidovergatt.dll layout preserves raw SHA-256, build, and RVA.
            string knownSha = "f46dffc77f31f267e8cfd9e73621fe4629c6be5115ab8385de23d60070bb448a";
            vm.UpdateWudfHidOverGattInfo(true, knownSha, new HidOverGattLayout(0x1B6A4, 8, "10.0.29704.1000"));
            Assert.Contains(knownSha, vm.WudfHidOverGattSummaryText);
            Assert.Contains("10.0.29704.1000", vm.WudfHidOverGattSummaryText);
            Assert.Contains("0x1B6A4", vm.WudfHidOverGattSummaryText);

            // Unmatched hidovergatt.dll preserves raw SHA-256 and notes fallback.
            string unknownSha = new string('a', 64);
            vm.UpdateWudfHidOverGattInfo(false, unknownSha, null);
            Assert.Contains(unknownSha, vm.WudfHidOverGattSummaryText);
            Assert.Contains("UMDF_COPY_IOCTL", vm.WudfHidOverGattSummaryText);

            // Connected device exposes PID, status, reason, source_entry_status, and timestamp.
            var ts = new DateTimeOffset(2026, 12, 23, 10, 15, 30, TimeSpan.Zero);
            vm.ReportWudfTapDeviceState(0x112233AABBCC, "G9N9N", 4200, WudfTapStatus.Connected, "ready", sourceEntryStatus: "hooked", timestamp: ts);
            Assert.True(vm.HasWudfDevices);
            var item = Assert.Single(vm.WudfDevices);
            Assert.Contains("PID=4200", item.DiagnosticLine);
            Assert.Contains("status=Connected", item.DiagnosticLine);
            Assert.Contains("reason=ready", item.DiagnosticLine);
            Assert.Contains("source_entry_status=hooked", item.DiagnosticLine);
            Assert.DoesNotContain("<omitted>", item.DiagnosticLine);
            Assert.False(item.HasGuidance);

            // Injection failure preserves raw reason, win32Error, PID, and shows security software hint.
            vm.ReportWudfTapDeviceState(0x112233AABBCC, "G9N9N", 4200, WudfTapStatus.Failed, "create_remote_thread_failed", win32Error: 5, timestamp: ts);
            Assert.Contains("reason=create_remote_thread_failed", item.DiagnosticLine);
            Assert.Contains("win32Error=5", item.DiagnosticLine);
            Assert.DoesNotContain("<omitted>", item.DiagnosticLine);
            Assert.True(item.HasGuidance);
            Assert.Contains("安全软件", item.GuidanceText);

            // Hash mismatch preserves raw actual hash and advises re-extracting the release archive.
            string tamperedHash = new string('b', 64);
            vm.ReportWudfTapDeviceState(0x112233AABBCC, "G9N9N", 4200, WudfTapStatus.Failed, "staged_hash_mismatch", actualHash: tamperedHash, timestamp: ts);
            Assert.Contains($"actual_sha256={tamperedHash}", item.DiagnosticLine);
            Assert.Contains(tamperedHash, vm.WudfGadgetSummaryText);
            Assert.Contains("重新完整解压发布包", item.GuidanceText);
            Assert.True(vm.HasWudfAssetGuidance);
            Assert.Contains("重新完整解压发布包", vm.WudfAssetGuidanceText);

            // Elevation and debug privilege failures surface dedicated actionable guidance.
            Assert.Contains("管理员", EnvironmentViewModel.ResolveWudfReasonGuidance("elevation_required"));
            Assert.Contains("管理员", EnvironmentViewModel.ResolveWudfReasonGuidance("not_administrator"));
            Assert.Contains("SeDebugPrivilege", EnvironmentViewModel.ResolveWudfReasonGuidance("debug_privilege_failed"));

            // English localization switches guidance and badges cleanly.
            AppLocalization.SetLanguage("en-US");
            vm.RefreshLocalization();
            Assert.Contains("Re-extract the complete release archive", item.GuidanceText);
            Assert.Contains("Re-extract the complete release archive", vm.WudfAssetGuidanceText);
            Assert.Contains("administrator", EnvironmentViewModel.ResolveWudfReasonGuidance("elevation_required"), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("administrator", EnvironmentViewModel.ResolveWudfReasonGuidance("not_administrator"), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("SeDebugPrivilege", EnvironmentViewModel.ResolveWudfReasonGuidance("debug_privilege_failed"));

            vm.ReportWudfTapDeviceState(0x112233AABBCC, "G9N9N", 4200, WudfTapStatus.Failed, "remote_load_timeout", timestamp: ts);
            Assert.Contains("security software", item.GuidanceText, StringComparison.OrdinalIgnoreCase);

            vm.RemoveWudfTapDeviceState(0x112233AABBCC);
            Assert.False(vm.HasWudfDevices);
            Assert.True(vm.ShowWudfNoDevicesHint);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Theory]
    [InlineData(0xF1, RemoteButton.Back)]
    [InlineData(0x4A, RemoteButton.Home)]
    [InlineData(0x80, RemoteButton.VolumeUp)]
    [InlineData(0x81, RemoteButton.VolumeDown)]
    [InlineData(0x35, RemoteButton.LiveTv)]
    [InlineData(0x66, RemoteButton.Power)]
    [InlineData(0x52, RemoteButton.Up)]
    public async Task WudfHidTapReceiver_DispatchesXiaomiVendorKeyboardUsages(byte usage, RemoteButton button)
    {
        ulong mac = 0xC05D39C2CC72;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("abc08819-8161-53bd-9f78-4bd79cfb5009"));
        var target = new WudfTapTargetConfig(mac, sourceKey, false);
        using var receiver = new WudfHidTapReceiver
        {
            DefinitionResolver = _ => RemoteCatalog.Get(RemoteModelType.XiaomiRC003)
        };
        var events = new List<(RemoteButton Button, bool IsDown)>();
        var downTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var upTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.KeyboardButtonEvent += (_, btn, isDown, _) =>
        {
            lock (events) events.Add((btn, isDown));
            if (isDown) downTcs.TrySetResult();
            else upTcs.TrySetResult();
        };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 4200,
            hook_installed = true,
            hogp_hook_state = "ready",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = $"010000{usage:x2}0000000000",
            intercepted = true,
            source_key = sourceKey
        }));
        await downTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "010000000000000000",
            intercepted = true,
            source_key = sourceKey
        }));
        await upTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([(button, true), (button, false)], events);
    }

    [Fact]
    public void HidKeyboardUsageMap_MapsVendorPrivateUsagesOnlyForXiaomiDefinitions()
    {
        var xiaomi = RemoteCatalog.Get(RemoteModelType.XiaomiRC003);
        var g10s = RemoteCatalog.Get(RemoteModelType.G10SProBT);
        Assert.Equal(RemoteButton.Back, HidKeyboardUsageMap.MapKeyboardUsage(xiaomi, 0xF1));
        Assert.Equal(RemoteButton.VolumeUp, HidKeyboardUsageMap.MapKeyboardUsage(xiaomi, 0x80));
        Assert.Equal(RemoteButton.VolumeDown, HidKeyboardUsageMap.MapKeyboardUsage(xiaomi, 0x81));
        Assert.Equal(RemoteButton.None, HidKeyboardUsageMap.MapKeyboardUsage(g10s, 0xF1));
        Assert.Equal(RemoteButton.Back, HidKeyboardUsageMap.MapKeyboardUsageWithVendorFallback(0xF1));
        Assert.Equal(RemoteButton.VolumeUp, HidKeyboardUsageMap.MapKeyboardUsageWithVendorFallback(0x80));
    }

    [Fact]
    public void WudfGadgetScript_KeepsHogpHookAttachedAcrossEnablesAndRequestsReloadOnStall()
    {
        string script = WudfGadgetScript.BuildScriptSource(45678, "abc123", 7);
        Assert.Contains("const RELOAD_NONCE = 7;", script);
        Assert.Contains("const HOGP_STALL_DETECT_MS = 45000;", script);
        Assert.Contains("let hogpInstallKey = \"\";", script);
        Assert.Contains("function refreshHogpTargetMacs(macMap)", script);
        Assert.Contains("function installHogpHook(layout, macMap) {", script);
        Assert.Contains("if (hogpInterceptor !== null && hogpInstallKey === key)", script);
        Assert.Contains("if (adapter.isNull()) return;", script);
        Assert.DoesNotContain("installHogpHook(null)", script);
        Assert.Contains("lastTargetHogpMatchMs = Date.now();", script);
        Assert.Contains("lastTargetCopyMs = Date.now();", script);
        Assert.Contains("lastTargetCopyMs > lastTargetHogpMatchMs + 2000 && nowMs - lastTargetHogpMatchMs > HOGP_STALL_DETECT_MS", script);
        Assert.Contains("hogpDiag.calls === 0 && lastTargetCopyMs > lastHogpEnableMs + 2000", script);
        Assert.Contains("let lastHogpStallReportMs = 0;", script);
        Assert.Contains("t.hogpActive = false;", script);
        Assert.DoesNotContain("hogpStallReported", script);
        Assert.DoesNotContain("copyHealth.layout_matches + copyHealth.ioctl_calls", script);
        Assert.DoesNotContain("lastTargetCopyActivity", script);
        Assert.Contains("kind: \"hogp_hook_stalled\"", script);
        Assert.Contains("target_copy_matches: copyHealth.layout_matches", script);
        Assert.DoesNotContain("force = false", script);
        Assert.DoesNotContain("hogpSavedLayout", script);
        Assert.Contains("\"reload_nonce\": 7", WudfGadgetScript.BuildConfigJson(45678, "abc123", 7));
    }

    [Fact]
    public async Task WudfHidTapReceiver_RequestsScriptReloadOnHogpStallWithoutDeactivating()
    {
        ulong mac = 0x4754514CA28D;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("214c9c6c-f98c-589b-8b1d-586954933a37"));
        var layout = new HidOverGattLayout(0x18DAC, 8, "10.0.26100.9818");
        var target = new WudfTapTargetConfig(mac, sourceKey, false, layout);
        using var receiver = new WudfHidTapReceiver();
        var reports = new List<byte[]>();
        var reportTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reloadTcs = new TaskCompletionSource<(int Pid, int Port, string Token, long Nonce)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reloadCalls = 0;
        receiver.ScriptReloadHandler = (pid, port, token, nonce) =>
        {
            Interlocked.Increment(ref reloadCalls);
            reloadTcs.TrySetResult((pid, port, token, nonce));
            return new WudfInjectResult(WudfInjectResultKind.AlreadyLoaded, "already_loaded");
        };
        receiver.HogpReportReceived += (_, data) => { lock (reports) reports.Add(data); reportTcs.TrySetResult(); };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 3804,
            hook_installed = true,
            hogp_hook_state = "ready",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "hogp_hook_stalled",
            reason = "stalled_after_enable"
        }));
        var reload = await reloadTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3804, reload.Pid);
        Assert.Equal(receiver.ListenPort, reload.Port);
        Assert.Equal(receiver.SessionTokenForTest, reload.Token);
        Assert.Equal(1, reload.Nonce);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "hogp_hook_stalled",
            reason = "stalled_after_enable"
        }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "hogp_report",
            raw = "0002000000000000",
            intercepted = true,
            source_key = sourceKey
        }));
        await reportTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(receiver.IsActive);
        Assert.Equal(1, Volatile.Read(ref reloadCalls));
        Assert.Equal(new byte[] { 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, Assert.Single(reports));
    }

    [Fact]
    public void WudfGadgetScript_ForwardsZeroedRawCopyReportsForProtocolDecoding()
    {
        string script = WudfGadgetScript.BuildScriptSource(45678, "abc123");
        Assert.Contains("const MAX_COPY_REPORT_LENGTH = 64;", script);
        Assert.Contains("const MAX_PENDING_WRITES = 256;", script);
        Assert.Contains("function bytesToHex(bytes)", script);
        Assert.Contains("function shouldPreserveReportId(bytes, len)", script);
        Assert.Contains("function classifyKeyboardNonManaged(bytes, len, target)", script);
        Assert.Contains("managed_keyboard_usages", script);
        Assert.Contains("hogpScratch", script);
        Assert.Contains("vmethodCache", script);
        Assert.Contains("function processRawCopy(ptrOut, len, target)", script);
        Assert.Contains("kind: \"raw_copy_report\"", script);
        Assert.Contains("original: Array.from(original)", script);
        Assert.Contains("if (shouldPreserveReportId(original, len)) zeroed[0] = original[0];", script);
        Assert.Contains("ptrOut.writeByteArray(zeroed);", script);
        Assert.Contains("processRawCopy(args[8], outLen, target)", script);
        Assert.Contains("const nonManaged = !target.observeOnly && (", script);
        Assert.Contains("target.nonManagedHogpLengths.includes(len) &&", script);
        Assert.Contains("!target.nonManagedHogpExcludedFirstBytes.includes(bytes[0]))", script);
        Assert.Contains("non_managed: nonManaged", script);
        Assert.Contains("hogpDiag.non_managed_reports++;", script);
        Assert.Contains("copyHealth.non_managed_reports++;", script);
        Assert.Contains("this.suppressRawCopyEmit = this.ownedEvent !== null &&", script);
        Assert.Contains("if (this.suppressRawCopyEmit) return;", script);
    }

    [Fact]
    public async Task WudfHidTapReceiver_RawCopyReport_ReachesG9N9NProtocolDecoder()
    {
        ulong mac = 0x4754514CA28D;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("214c9c6c-f98c-589b-8b1d-586954933a37"));
        var target = new WudfTapTargetConfig(mac, sourceKey, false);
        using var receiver = new WudfHidTapReceiver();
        var reports = new List<byte[]>();
        var reportTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int keyboardEvents = 0;
        int consumerEvents = 0;
        receiver.HogpReportReceived += (_, data) => { lock (reports) reports.Add(data); reportTcs.TrySetResult(); };
        receiver.KeyboardButtonEvent += (_, _, _, _) => keyboardEvents++;
        receiver.ConsumerButtonEvent += (_, _, _, _) => consumerEvents++;

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 3804,
            hook_installed = true,
            hogp_hook_state = "ready",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        // G9N9N 8-byte indexed Consumer report: index 3 -> Up (0x0042).
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "raw_copy_report",
            raw = "0300000000000000",
            len = 8,
            intercepted = true,
            source_key = sourceKey
        }));
        await reportTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var report = Assert.Single(reports);
        var decoded = new GoogleG9N9NRemote().DecodeHidReport(report);
        Assert.True(decoded.Recognized);
        Assert.Contains(RemoteButton.Up, decoded.Buttons);
        Assert.Equal(0, keyboardEvents);
        Assert.Equal(0, consumerEvents);
    }

    [Fact]
    public async Task WudfHidTapReceiver_UpdateTargetsEmpty_SendsDisableAndReleasesVendorPrivateKeys()
    {
        ulong mac = 0xC05D39C2CC72;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("abc08819-8161-53bd-9f78-4bd79cfb5009"));
        var target = new WudfTapTargetConfig(mac, sourceKey, false, ObserveOnly: true);
        using var receiver = new WudfHidTapReceiver
        {
            DefinitionResolver = _ => RemoteCatalog.Get(RemoteModelType.XiaomiRC003)
        };
        var downTcs = new TaskCompletionSource<(RemoteButton Button, bool Intercepted)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var forcedUpTcs = new TaskCompletionSource<(RemoteButton Button, string Reason)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var normalUpFired = false;
        var hogpReleaseTcs = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.KeyboardButtonEvent += (_, btn, isDown, intercepted) =>
        {
            if (isDown) downTcs.TrySetResult((btn, intercepted));
            else normalUpFired = true;
        };
        receiver.ForcedButtonReleaseRequested += (_, btn, _, reason) => forcedUpTcs.TrySetResult((btn, reason));
        receiver.HogpReleaseAllRequested += a => hogpReleaseTcs.TrySetResult(a);

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 4200,
            hook_installed = true,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));

        string? enableLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(enableLine);
        using (var enableDoc = JsonDocument.Parse(enableLine!))
        {
            var enabledTarget = Assert.Single(enableDoc.RootElement.GetProperty("targets").EnumerateArray());
            Assert.True(enabledTarget.GetProperty("observe_only").GetBoolean());
        }

        // Hold Xiaomi vendor-private Back usage (0xF1).
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "010000f10000000000",
            intercepted = false,
            source_key = sourceKey
        }));
        var downEvent = await downTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((RemoteButton.Back, false), downEvent);

        // Clearing targets must emit a forced release cancellation for 0xF1 (Back), release HOGP state, and send disable.
        receiver.UpdateTargets([]);
        var forcedUp = await forcedUpTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((RemoteButton.Back, "targets_updated"), forcedUp);
        Assert.False(normalUpFired);
        Assert.Equal(mac, await hogpReleaseTcs.Task.WaitAsync(TimeSpan.FromSeconds(5)));

        string? disableLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(disableLine);
        using var disableDoc = JsonDocument.Parse(disableLine!);
        Assert.Equal("disable", disableDoc.RootElement.GetProperty("action").GetString());
    }

    [Fact]
    public void G10SProBTAndT1Remote_BuiltInNonManagedAirMouse_IsNotIntercepted()
    {
        var g10sSpec = new G10SProBTDefinition().HookNonManaged;
        Assert.Equal([4], g10sSpec.CopyReportIds);
        Assert.Equal([5], g10sSpec.HogpReportLengths);
        // 5-byte Consumer Control reports must stay managed (voice search etc.).
        Assert.Equal([2], g10sSpec.HogpExcludedFirstBytes);
        Assert.Null(g10sSpec.ManagedKeyboardUsages);
        Assert.False(g10sSpec.IsEmpty);
        Assert.Equal("4|5|2", g10sSpec.Signature);

        // T1 keeps air mouse (Report 4 / HOGP 5B + Vendor 0x5A) and rear QWERTY/OK/arrows non-managed,
        // intercepting only its front managed keyboard usages (Menu 0x65 and VoiceHold 0xAA).
        var t1Spec = new T1RemoteDefinition().HookNonManaged;
        Assert.Equal([4, T1RemoteProtocol.VendorReportId], t1Spec.CopyReportIds);
        Assert.Equal([5], t1Spec.HogpReportLengths);
        Assert.Equal([2], t1Spec.HogpExcludedFirstBytes);
        Assert.Equal([(byte)0x65, (byte)T1RemoteProtocol.VoiceHoldUsage], t1Spec.ManagedKeyboardUsages);
        Assert.False(t1Spec.IsEmpty);
        Assert.Equal("4,90|5|2|101,170", t1Spec.Signature);

        // Both protocols ignore their non-managed air-mouse reports.
        Assert.False(G10SProBTProtocol.TryParseReport([0x04, 0x00, 0x00, 0x00, 0x00, 0x00], out _, out _));
        Assert.False(G10SProBTProtocol.TryParseReport([0x00, 0x00, 0xFE, 0x00, 0x00], out _, out _));
        Assert.Equal(T1RemoteProtocol.DecodeStatus.Ignore,
            T1RemoteProtocol.DecodeReport([0x04, 0x01, 0x00, 0x00, 0x00]).Status);
        Assert.False(T1RemoteProtocol.TryParseReport([0x00, 0x00, 0xFE, 0x00, 0x00], out _, out _));
        // 5-byte Consumer Control remains a managed report with a mapped button.
        Assert.True(T1RemoteProtocol.TryParseReport([0x02, 0xE9, 0x00, 0x00, 0x00], out var consumerButtons, out _));
        Assert.Contains(RemoteButton.VolumeUp, consumerButtons);

        // Built-in managed buttons cannot be switched to non-managed in the mapping picker.
        Assert.DoesNotContain(ButtonAction.Disabled,
            ButtonActionCatalog.GetPickerActions(new HashSet<PresetApplication>(), ButtonAction.ReturnKey, RemoteButton.Ok,
                ButtonTrigger.SingleClick, RemoteModelType.G10SProBT));
        Assert.DoesNotContain(ButtonAction.Disabled,
            ButtonActionCatalog.GetPickerActions(new HashSet<PresetApplication>(), ButtonAction.ReturnKey, RemoteButton.Ok,
                ButtonTrigger.SingleClick, RemoteModelType.T1Remote));
    }

    [Fact]
    public async Task WudfHidTapReceiver_NonManagedReports_AreLoggedButNotDecoded()
    {
        ulong mac = 0x961B5CF862EB;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("d8b5e6f2-2cf6-4f92-b1ab-2e2f0b8b8b3c"));
        var target = new WudfTapTargetConfig(mac, sourceKey, true,
            NonManaged: new HidHookNonManagedSpec([G10SProBTProtocol.MouseReportId], [5], [G10SProBTProtocol.ConsumerReportId]));
        using var receiver = new WudfHidTapReceiver();
        var rawEvents = new List<WudfTapRawEvent>();
        var hogpReports = new List<byte[]>();
        var rawTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.RawEventReceived += raw => { lock (rawEvents) rawEvents.Add(raw); rawTcs.TrySetResult(); };
        receiver.HogpReportReceived += (_, data) => { lock (hogpReports) hogpReports.Add(data); };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 3804,
            hook_installed = true,
            hogp_hook_state = "ready",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        // G10S air mouse: HOGP 5B movement stream and copy Report 4, both non-managed (untouched).
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "hogp_report",
            raw = "0000fe0000",
            len = 5,
            intercepted = false,
            non_managed = true,
            source_key = sourceKey
        }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "raw_copy_report",
            raw = "040000000000",
            len = 6,
            intercepted = false,
            non_managed = true,
            source_key = sourceKey
        }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "heartbeat",
            pid = 3804,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        await rawTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        lock (rawEvents)
        {
            Assert.Contains(rawEvents, e => e.Kind == "hogp_report" && !e.Intercepted && e.ByteCount == 5);
            Assert.Contains(rawEvents, e => e.Kind == "raw_copy_report" && !e.Intercepted && e.ByteCount == 6);
        }
        Assert.Empty(hogpReports);
    }

    [Fact]
    public async Task WudfHidTapReceiver_SerializesManagedKeyboardUsages_AndDropsOversizedHogp()
    {
        ulong mac = 0x112233445566;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("d8b5e6f2-2cf6-4f92-b1ab-2e2f0b8b8b3c"));
        var t1Spec = new T1RemoteDefinition().HookNonManaged;
        var target = new WudfTapTargetConfig(mac, sourceKey, true, NonManaged: t1Spec);
        using var receiver = new WudfHidTapReceiver();
        var hogpReports = new List<byte[]>();
        var validHogpTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.HogpReportReceived += (_, data) => { lock (hogpReports) hogpReports.Add(data); validHogpTcs.TrySetResult(); };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 3804,
            hook_installed = true,
            hogp_hook_state = "ready",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));

        string? enableLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(enableLine);
        using (var doc = JsonDocument.Parse(enableLine!))
        {
            var t = Assert.Single(doc.RootElement.GetProperty("targets").EnumerateArray());
            Assert.Equal([0x65, 0xAA], t.GetProperty("managed_keyboard_usages").EnumerateArray().Select(v => v.GetInt32()).ToArray());
        }

        // Oversized (>64B) HOGP report must be silently dropped, while a normal report after it still arrives.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "hogp_report",
            raw = new string('a', 130),
            len = 65,
            intercepted = true,
            source_key = sourceKey
        }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "hogp_report",
            raw = "02e900",
            len = 3,
            intercepted = true,
            source_key = sourceKey
        }));
        await validHogpTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var only = Assert.Single(hogpReports);
        Assert.Equal([0x02, 0xE9, 0x00], only);
    }

    [Fact]
    public async Task WudfHidTapReceiver_NonManagedKeyboardReport_IsLoggedButNotDecoded()
    {
        ulong mac = 0x112233445566;
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("f1e2d3c4-b5a6-4789-8012-3456789abcde"));
        var target = new WudfTapTargetConfig(mac, sourceKey, true, NonManaged: new T1RemoteDefinition().HookNonManaged);
        using var receiver = new WudfHidTapReceiver();
        var rawEvents = new List<WudfTapRawEvent>();
        var keyboardEvents = new List<(RemoteButton Button, bool IsDown, bool Intercepted)>();
        var rawTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.RawEventReceived += raw => { lock (rawEvents) rawEvents.Add(raw); rawTcs.TrySetResult(); };
        receiver.KeyboardButtonEvent += (_, btn, isDown, intercepted) =>
        {
            lock (keyboardEvents) keyboardEvents.Add((btn, isDown, intercepted));
        };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 3804,
            hook_installed = true,
            hogp_hook_state = "ready",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

        // T1 OK (0x28) is non-managed in the keyboard allowlist: Windows handles it natively.
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "keyboard_report",
            raw = "010000280000000000",
            intercepted = false,
            non_managed = true,
            source_key = sourceKey
        }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "heartbeat",
            pid = 3804,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        await rawTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        Assert.Contains(rawEvents, e => e.Kind == "keyboard_report" && !e.Intercepted && e.ByteCount == 9);
        Assert.Empty(keyboardEvents);
    }

    [Fact]
    public void WudfHidTapReceiver_StartServer_PreservesTargetsAddedWhileInjectionPending()
    {
        ulong addrA = 0x112233445566;
        ulong addrB = 0xAABBCCDDEEFF;
        string keyA = WudfHostLocator.ComputeSourceKey(Guid.Parse("d8b5e6f2-2cf6-4f92-b1ab-2e2f0b8b8b3c"));
        string keyB = WudfHostLocator.ComputeSourceKey(Guid.Parse("a1b2c3d4-e5f6-4789-9012-3456789abcde"));
        var targetA = new WudfTapTargetConfig(addrA, keyA, false);
        var targetB = new WudfTapTargetConfig(addrB, keyB, true);

        using var receiver = new WudfHidTapReceiver();
        Assert.Equal(WudfTapStatus.Idle, receiver.Status);
        receiver.MarkStartPending();
        Assert.Equal(WudfTapStatus.Starting, receiver.Status);

        // A second remote sync adds target B while target A's StartAndInject is still queued.
        receiver.UpdateTargets([targetA, targetB]);
        Assert.True(receiver.StartServer([targetA]));

        Assert.Equal(WudfTapStatus.Starting, receiver.Status);
        Assert.Contains(addrA, receiver.ActiveAddresses);
        Assert.Contains(addrB, receiver.ActiveAddresses);
        Assert.Equal(targetB, receiver.GetTarget(addrB));
        Assert.True(receiver.HasTarget(addrA));
    }

    [Theory]
    [InlineData("keyboard", "expire")]
    [InlineData("keyboard", "disconnect")]
    [InlineData("consumer", "expire")]
    [InlineData("consumer", "disconnect")]
    public async Task WudfHidTapReceiver_ForcedReleaseCancelsHeldGestureWithoutCommittingClick(string channel, string trigger)
    {
        const string sourceKey = "11111111222233334444555555555555";
        var target = new WudfTapTargetConfig(1, sourceKey, true);
        using var receiver = new WudfHidTapReceiver();
        var down = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int actions = 0;
        var button = channel == "keyboard" ? RemoteButton.Up : RemoteButton.VolumeUp;
        var gestures = new RemoteButtonGestures((_, _) => () => { }, _ => actions++);
        var mapping = new ButtonMapping
        {
            Button = button,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowUp },
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.CommandReturn }
        };

        receiver.KeyboardButtonEvent += (_, btn, isDown, intercepted) =>
        {
            if (!intercepted || btn != mapping.Button) return;
            if (isDown) { gestures.HandleDown(mapping); down.TrySetResult(); }
            else gestures.HandleUp(btn);
        };
        receiver.ConsumerButtonEvent += (_, btn, isDown, intercepted) =>
        {
            if (!intercepted || btn != mapping.Button) return;
            if (isDown) { gestures.HandleDown(mapping); down.TrySetResult(); }
            else gestures.HandleUp(btn);
        };
        receiver.ForcedButtonReleaseRequested += (_, btn, _, _) =>
        {
            if (btn == mapping.Button) { gestures.CancelButton(btn); done.TrySetResult(); }
        };

        Assert.True(receiver.StartServer(target));
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 4200,
            hook_installed = true,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        _ = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(receiver.IsActive);

        string reportPayload = channel == "keyboard"
            ? JsonSerializer.Serialize(new { kind = "keyboard_report", raw = "010000520000000000", intercepted = true, source_key = sourceKey })
            : JsonSerializer.Serialize(new { kind = "consumer_report", raw = "02e900", intercepted = true, source_key = sourceKey });
        await writer.WriteLineAsync(reportPayload);
        await down.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, actions);

        if (trigger == "expire")
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { kind = "intercept_expired", reason = "lease_timeout" }));
        else
            client.Close();

        await done.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, actions);

        // A real release after a fresh press still commits a single click.
        gestures.HandleDown(mapping);
        gestures.HandleUp(mapping.Button);
        Assert.Equal(1, actions);
    }

    [Fact]
    public void WudfHidTapReceiver_PendingStart_RespectsLatestTargetSetOnAddRemoveEmptyAndUpdate()
    {
        ulong addrA = 0x112233445566;
        ulong addrB = 0xAABBCCDDEEFF;
        var aOld = new WudfTapTargetConfig(addrA, "remote-A-old", false);
        var aNew = new WudfTapTargetConfig(addrA, "remote-A-new", true);
        var b = new WudfTapTargetConfig(addrB, "remote-B", false);

        // Removing A while [A, B] start is pending must not re-add A.
        using (var receiver = new WudfHidTapReceiver())
        {
            receiver.MarkStartPending([aOld, b]);
            receiver.UpdateTargets([b]);
            Assert.True(receiver.StartServer([aOld, b]));
            Assert.False(receiver.HasTarget(addrA));
            Assert.True(receiver.HasTarget(addrB));
        }

        // RemoveTarget(A) before StartServer([A, B]) must not re-add A.
        using (var receiver = new WudfHidTapReceiver())
        {
            receiver.MarkStartPending([aOld, b]);
            receiver.RemoveTarget(addrA);
            Assert.True(receiver.StartServer([aOld, b]));
            Assert.False(receiver.HasTarget(addrA));
            Assert.True(receiver.HasTarget(addrB));
        }

        // Updating to empty target set before StartServer([A]) must stay empty.
        using (var receiver = new WudfHidTapReceiver())
        {
            receiver.MarkStartPending([aOld]);
            receiver.UpdateTargets([]);
            Assert.True(receiver.StartServer([aOld]));
            Assert.Empty(receiver.ActiveTargets);
            Assert.False(receiver.HasTarget(addrA));
        }

        // Updating config for same address keeps latest SourceKey and flags.
        using (var receiver = new WudfHidTapReceiver())
        {
            receiver.MarkStartPending([aOld]);
            receiver.UpdateTargets([aNew]);
            Assert.True(receiver.StartServer([aOld]));
            var active = Assert.Single(receiver.ActiveTargets);
            Assert.Equal("remote-A-new", active.SourceKey);
            Assert.True(active.ExclusiveSourceVerified);
        }

        // Explicit Stop() clears authoritative targets so a fresh StartServer uses caller targets.
        using (var receiver = new WudfHidTapReceiver())
        {
            receiver.MarkStartPending([aOld]);
            receiver.UpdateTargets([]);
            receiver.Stop();
            Assert.True(receiver.StartServer([b]));
            Assert.True(receiver.HasTarget(addrB));
            Assert.False(receiver.HasTarget(addrA));
        }
    }

    [Fact]
    public void WudfGadgetScript_TracksManagedUsagesPerKey_AndSuppressesNonManagedCopyReports()
    {
        Assert.Equal("rb-wudf-tap-10", WudfGadgetScript.ScriptBuildId);
        string script = WudfGadgetScript.BuildScriptSource(45678, "abc123");
        Assert.Contains("managedKbdHeldUsages: new Set()", script);
        Assert.Contains("const currentManaged = new Set();", script);
        Assert.Contains("target.managedKbdHeldUsages = currentManaged;", script);
        Assert.Contains("if (target.managedKbdHeldUsages.size > 0)", script);
        Assert.Contains("targets.forEach(t => { t.managedKbdHeldUsages = new Set(); });", script);
        Assert.DoesNotContain("managedKbdHeld = ", script);
        Assert.Matches(@"if \(this\.ownedEvent\.non_managed\) \{\s+copyHealth\.non_managed_reports\+\+;\s+return;\s+\}", script);
        Assert.Contains("copy_health: Object.assign({}, copyHealth", script);
    }

    [Fact]
    public void WudfHidTapReceiver_HeartbeatSummary_IncludesCopyNonManagedCount()
    {
        using var doc = JsonDocument.Parse("""
            {
              "hogp_hook_state": "ready",
              "target_count": 1,
              "hogp_diag": { "calls": 10, "non_managed_reports": 3 },
              "copy_health": { "non_managed_reports": 42 }
            }
            """);
        string summary = WudfHidTapReceiver.FormatHogpHeartbeat(doc.RootElement);
        Assert.Contains("nonManaged=3", summary);
        Assert.Contains("copyNonManaged=42", summary);
    }

    [Fact]
    public void EnvironmentViewModel_IncompleteInstallSection_OnlyShowsWhenDllUnavailable()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage("zh-CN");
            var vm = new EnvironmentViewModel(() => true);
            Assert.False(vm.ShowIncompleteInstallSection);

            vm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Verified, FridaGadgetAssets.DllSha256);
            Assert.False(vm.ShowIncompleteInstallSection);

            vm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.UnsupportedArch, null);
            Assert.False(vm.ShowIncompleteInstallSection);

            vm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Missing, null);
            Assert.True(vm.ShowIncompleteInstallSection);
            Assert.Contains("RemoteBuddyHidTap.dll", vm.IncompleteInstallMessage);
            Assert.Contains("请从官网下载完整发布包", vm.IncompleteInstallMessage);

            vm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.HashMismatch, new string('b', 64));
            Assert.True(vm.ShowIncompleteInstallSection);

            var opened = new List<string>();
            vm.OpenUrlAction = url => opened.Add(url);
            vm.DownloadFullPackageCommand.Execute(null);
            Assert.Equal([AppLinks.WebsiteUrl], opened);

            AppLocalization.SetLanguage("en-US");
            vm.RefreshLocalization();
            Assert.Contains("RemoteBuddyHidTap.dll", vm.IncompleteInstallMessage);
            Assert.Contains("Download the complete release package", vm.IncompleteInstallMessage);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void FridaGadgetAssets_ResolvesDllBesideExecutable()
    {
        Assert.Equal("RemoteBuddyHidTap.dll", FridaGadgetAssets.RelativeDllPath);
        string root = Path.Combine(Path.GetTempPath(), $"rb-gadget-root-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Assert.Null(FridaGadgetAssets.FindBundledDllPath(root));
            File.WriteAllText(Path.Combine(root, FridaGadgetAssets.DllFileName), "placeholder");
            Assert.Equal(Path.Combine(root, FridaGadgetAssets.DllFileName), FridaGadgetAssets.FindBundledDllPath(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void WudfHostRecovery_ValidatesInstanceIdAndAutoRecoveryCooldown()
    {
        const string safeId = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&01620a_PID&0407_REV&0000_961b5cf862eb\9&1fc1aee&0&0023";
        Assert.True(WudfHostRecovery.IsSafeInstanceId(safeId));
        Assert.False(WudfHostRecovery.IsSafeInstanceId(@"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_x & calc"));
        Assert.False(WudfHostRecovery.IsSafeInstanceId(@"USB\VID_1234&PID_5678\1"));

        WudfHostRecovery.ClearAutoRecoveryHistoryForTest();
        try
        {
            var now = DateTimeOffset.UtcNow;
            Assert.True(WudfHostRecovery.CanAttemptAutoRecovery(0x961B5CF862EB, now));
            WudfHostRecovery.RecordAutoRecoveryAttempt(0x961B5CF862EB, now);
            Assert.False(WudfHostRecovery.CanAttemptAutoRecovery(0x961B5CF862EB, now.AddSeconds(30)));
            Assert.True(WudfHostRecovery.CanAttemptAutoRecovery(0x961B5CF862EB, now.AddSeconds(91)));
            Assert.True(WudfHostRecovery.CanAttemptAutoRecovery(0x4754514CA28D, now));

            // Second attempt hits MaxAutoRecoveryAttempts cap until explicitly reset.
            WudfHostRecovery.RecordAutoRecoveryAttempt(0x961B5CF862EB, now.AddSeconds(91));
            Assert.False(WudfHostRecovery.CanAttemptAutoRecovery(0x961B5CF862EB, now.AddHours(1)));

            WudfHostRecovery.ResetAutoRecoveryState(0x961B5CF862EB);
            Assert.True(WudfHostRecovery.CanAttemptAutoRecovery(0x961B5CF862EB, now.AddHours(1)));
        }
        finally
        {
            WudfHostRecovery.ClearAutoRecoveryHistoryForTest();
        }
    }

    [Fact]
    public void WudfHostRecovery_TryFindHidInstanceId_IncludesBusPrefix()
    {
        const string serviceKey = @"{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&01620a_PID&0407_REV&0000_961b5cf862eb";
        const string expected = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&01620a_PID&0407_REV&0000_961b5cf862eb\9&1fc1aee&0&0023";
        var nodes = new[]
        {
            new WudfRegistryHidNode(serviceKey, "9&1fc1aee&0&0023", Guid.Parse("202617d8-f1e5-57e8-bae2-5ae8bd66ec0e"), null)
        };

        Assert.True(WudfHostRecovery.TryFindHidInstanceId(nodes, 0x961B5CF862EB, out string instanceId));
        Assert.Equal(expected, instanceId);
        Assert.True(WudfHostRecovery.IsSafeInstanceId(instanceId));
        Assert.False(WudfHostRecovery.TryFindHidInstanceId(nodes, 0x4754514CA28D, out _));
    }

    [Fact]
    public void WudfHostRecovery_RestartHidDevice_RequiresElevationAndValidatesCommand()
    {
        const string safeId = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&01620a_PID&0407_REV&0000_961b5cf862eb\9&1fc1aee&0&0023";
        var commands = new List<string>();
        var previousRunner = WudfHostRecovery.PnputilRunnerOverride;
        var previousAdmin = WudfHostRecovery.IsAdministratorOverride;
        try
        {
            WudfHostRecovery.IsAdministratorOverride = () => false;
            WudfHostRecovery.PnputilRunnerOverride = args => { commands.Add(args); return (0, ""); };
            var denied = WudfHostRecovery.RestartHidDevice(safeId);
            Assert.False(denied.Success);
            Assert.Equal("elevation_required", denied.Error);
            Assert.Empty(commands);

            WudfHostRecovery.IsAdministratorOverride = () => true;
            var ok = WudfHostRecovery.RestartHidDevice(safeId);
            Assert.True(ok.Success);
            Assert.Equal([safeId], ok.RestartedInstanceIds);
            Assert.Equal([$"/restart-device \"{safeId}\""], commands);

            var rejected = WudfHostRecovery.RestartHidDevice("BTHLEDevice\\bad & calc");
            Assert.False(rejected.Success);
            Assert.Equal("invalid_instance_id", rejected.Error);
            Assert.Single(commands);

            WudfHostRecovery.PnputilRunnerOverride = args => { commands.Add(args); return (1, "access denied"); };
            var failed = WudfHostRecovery.RestartHidDevice(safeId);
            Assert.False(failed.Success);
            Assert.Equal("pnputil_exit_1", failed.Error);
        }
        finally
        {
            WudfHostRecovery.PnputilRunnerOverride = previousRunner;
            WudfHostRecovery.IsAdministratorOverride = previousAdmin;
        }
    }

    [Fact]
    public void UnknownHogpDllReporter_PreparesVerifiedCopyAndIssue()
    {
        string root = Path.Combine(Path.GetTempPath(), "rb-unknown-hogp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string dll = Path.Combine(root, UnknownHogpDllReporter.DllFileName);
            File.WriteAllText(dll, "fake-hidovergatt-binary-for-offset-analysis");
            Assert.True(UnknownHogpDllReporter.TryComputeSha256(dll, out string sha));
            var info = new UnknownHogpDllInfo(
                @"C:\Windows\System32\drivers\umdf\microsoft.bluetooth.profiles.hidovergatt.dll",
                sha, "10.0.99999.1000", "10.0.99999.1000", "99999.1000", "26-12-24.1");

            Assert.Null(UnknownHogpDllReporter.PrepareUploadCopy(dll, "0" + sha[1..], Path.Combine(root, "uploads")));
            string? copy = UnknownHogpDllReporter.PrepareUploadCopy(dll, sha, Path.Combine(root, "uploads"));
            Assert.NotNull(copy);
            Assert.Equal(File.ReadAllBytes(dll), File.ReadAllBytes(copy));

            string url = UnknownHogpDllReporter.BuildIssueUrl(info);
            string decoded = Uri.UnescapeDataString(url);
            Assert.StartsWith("https://github.com/zfdang/remote-buddy-windows/issues/new?", url);
            Assert.Contains(sha, decoded);
            Assert.Contains("10.0.99999.1000", decoded);
            Assert.Contains("HogpGattAdapter::OnReportValueChanged", decoded);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EnvironmentViewModel_ReportUnknownHogpDllCommand_PreparesAttachmentAndOpensIssue()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        string root = Path.Combine(Path.GetTempPath(), "rb-unknown-hogp-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            AppLocalization.SetLanguage("zh-CN");
            string dll = Path.Combine(root, UnknownHogpDllReporter.DllFileName);
            File.WriteAllText(dll, "fake-hidovergatt-binary");
            Assert.True(UnknownHogpDllReporter.TryComputeSha256(dll, out string sha));
            var info = new UnknownHogpDllInfo(
                HidOverGattLayouts.DefaultModulePath, sha, "10.0.99999.1000", "10.0.99999.1000", "99999.1000", "26-12-24.1");

            var vm = new EnvironmentViewModel(() => true);
            vm.UpdateUnknownHogpDllInfo(info);
            Assert.True(vm.ShowUnknownHogpDllSection);
            Assert.True(vm.CanReportUnknownHogpDll);
            Assert.Contains(sha[..12], vm.UnknownHogpDllSummaryText);

            string? openedUrl = null;
            var revealedFiles = new List<string>();
            vm.OpenUrlAction = url => openedUrl = url;
            vm.UnknownDllUploadRootOverride = Path.Combine(root, "uploads");
            vm.UnknownDllPickerOverride = () => dll;
            vm.RevealDllFileActionOverride = path => revealedFiles.Add(path);
            await vm.ReportUnknownHogpDllCommand.ExecuteAsync(null);

            Assert.NotNull(openedUrl);
            Assert.Contains(sha, Uri.UnescapeDataString(openedUrl));
            Assert.Equal(
                Path.Combine(root, "uploads", sha[..12], UnknownHogpDllReporter.DllFileName),
                Assert.Single(revealedFiles));
            Assert.Contains(revealedFiles[0], vm.UnknownHogpDllUploadStatusText);
            Assert.Contains("拖入", vm.UnknownHogpDllUploadStatusText);
            Assert.True(vm.CanReportUnknownHogpDll);

            // Switching UI language must refresh upload status text dynamically.
            AppLocalization.SetLanguage("en-US");
            vm.RefreshLocalization();
            Assert.Contains("drag", vm.UnknownHogpDllUploadStatusText, StringComparison.OrdinalIgnoreCase);

            AppLocalization.SetLanguage("zh-CN");
            vm.RefreshLocalization();
            vm.UnknownDllPickerOverride = () => null;
            await vm.ReportUnknownHogpDllCommand.ExecuteAsync(null);
            Assert.False(vm.HasUnknownHogpDllUploadStatus);
            Assert.Single(revealedFiles);

            string wrong = Path.Combine(root, "wrong.dll");
            File.WriteAllText(wrong, "different binary");
            vm.UnknownDllPickerOverride = () => wrong;
            await vm.ReportUnknownHogpDllCommand.ExecuteAsync(null);
            Assert.Contains("SHA-256", vm.UnknownHogpDllUploadStatusText);
            Assert.Single(revealedFiles);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task WudfHidTapReceiver_StartingTimeout_FailsInsteadOfHanging()
    {
        using var receiver = new WudfHidTapReceiver();
        receiver.StartingTimeout = TimeSpan.FromMilliseconds(120);
        var observed = new TaskCompletionSource<(WudfTapStatus, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.StatusChanged += (status, reason) =>
        {
            if (status is WudfTapStatus.Failed or WudfTapStatus.Connected)
                observed.TrySetResult((status, reason));
        };

        Assert.True(receiver.StartServer(new WudfTapTargetConfig(0x961B5CF862EB, @"BTHLEDevice\test", true)));

        var completed = await Task.WhenAny(observed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(observed.Task, completed);
        Assert.Equal((WudfTapStatus.Failed, "gadget_connect_timeout"), await observed.Task);
    }

    [Fact]
    public void EnvironmentViewModel_InjectFailureGuidance_RecommendsMachineRestart()
    {
        string[] bluetoothRecoverableReasons =
        [
            "stale_gadget_loaded",
            "gadget_connect_timeout",
            "loaded_gadget_config_write_failed",
            "module_enumeration_failed"
        ];
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage("zh-CN");
            Assert.Contains("重新启动计算机", EnvironmentViewModel.ResolveWudfReasonGuidance("no_matching_host"));
            foreach (string reason in bluetoothRecoverableReasons)
            {
                string guidance = EnvironmentViewModel.ResolveWudfReasonGuidance(reason);
                Assert.False(string.IsNullOrWhiteSpace(guidance));
                Assert.DoesNotContain("重新启动", guidance);
                Assert.DoesNotContain("Windows 设置", guidance);
            }
            string zhRestartDesc = AppLocalization.Get("Env_Wudf_RestartBt_Desc");
            Assert.Contains("重启蓝牙", zhRestartDesc);
            Assert.Contains("重新启动", zhRestartDesc);

            AppLocalization.SetLanguage("en-US");
            Assert.Contains("Restart your computer", EnvironmentViewModel.ResolveWudfReasonGuidance("no_matching_host"));
            foreach (string reason in bluetoothRecoverableReasons)
            {
                string guidance = EnvironmentViewModel.ResolveWudfReasonGuidance(reason);
                Assert.False(string.IsNullOrWhiteSpace(guidance));
                Assert.DoesNotContain("Restart your computer", guidance, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Windows Settings", guidance, StringComparison.OrdinalIgnoreCase);
            }
            string enRestartDesc = AppLocalization.Get("Env_Wudf_RestartBt_Desc");
            Assert.Contains("Bluetooth", enRestartDesc);
            Assert.Contains("restart your computer", enRestartDesc, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void EnvironmentViewModel_StaleGadgetLoaded_ShowsNormalizedPathAndUpgradeGuidance()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            var vm = new EnvironmentViewModel(() => true);
            const string rawLoadedPath = @"\\?\D:\Software\Remote-Buddy\HidRuntime\17.15.3-x64-6fca4007b228\pid-3496\RemoteBuddyHidTap.dll";
            const string expectedNormalizedPath = @"D:\Software\Remote-Buddy\HidRuntime\17.15.3-x64-6fca4007b228\pid-3496\RemoteBuddyHidTap.dll";

            vm.ReportWudfTapDeviceState(
                0x4754514CA28D,
                "Chromecast Remote",
                3496,
                WudfTapStatus.Failed,
                "stale_gadget_loaded",
                loadedModulePath: rawLoadedPath);

            var item = Assert.Single(vm.WudfDevices);
            Assert.Contains($"loaded_dll={expectedNormalizedPath}", item.DiagnosticLine);
            Assert.DoesNotContain(@"\\?\", item.DiagnosticLine);

            AppLocalization.SetLanguage("zh-CN");
            Assert.Contains("旧版本", item.GuidanceText);
            Assert.DoesNotContain("Windows 设置", item.GuidanceText);
            Assert.DoesNotContain("重新启动计算机", item.GuidanceText);
            Assert.True(vm.ShowWudfBluetoothRestartSection);
            string zhRestartDesc = AppLocalization.Get("Env_Wudf_RestartBt_Desc");
            Assert.Contains("蓝牙", zhRestartDesc);
            Assert.Contains("重新启动", zhRestartDesc);

            AppLocalization.SetLanguage("en-US");
            Assert.Contains("older (pre-update)", item.GuidanceText);
            Assert.DoesNotContain("Windows Settings", item.GuidanceText);
            Assert.DoesNotContain("Restart your computer", item.GuidanceText);
            string enRestartDesc = AppLocalization.Get("Env_Wudf_RestartBt_Desc");
            Assert.Contains("Bluetooth", enRestartDesc);
            Assert.Contains("restart your computer", enRestartDesc, StringComparison.OrdinalIgnoreCase);

            vm.ReportWudfTapDeviceState(
                0x4754514CA28D,
                "Chromecast Remote",
                3672,
                WudfTapStatus.Connected,
                "ready",
                sourceEntryStatus: "verified");

            Assert.DoesNotContain("loaded_dll=", item.DiagnosticLine);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void EnvironmentViewModel_OpenFridaInternalsCommand_OpensProjectDoc()
    {
        var vm = new EnvironmentViewModel(() => true);
        string? openedUrl = null;
        vm.OpenUrlAction = url => openedUrl = url;

        vm.OpenFridaInternalsCommand.Execute(null);

        Assert.NotNull(openedUrl);
        Assert.Equal(vm.FridaInternalsDocUrl, openedUrl);
        Assert.EndsWith("/blob/main/docs/frida-internals.md", openedUrl);
    }

    [Fact]
    public void WudfHostInjector_IsMatchingLoadedGadgetPath_NormalizesPrefixAndRejectsStaleDirectory()
    {
        string expected = Path.Combine(WudfHostInjector.GetRuntimeDirectory(4200), FridaGadgetAssets.DllFileName);
        Assert.True(WudfHostInjector.IsMatchingLoadedGadgetPath(expected, expected));
        Assert.True(WudfHostInjector.IsMatchingLoadedGadgetPath(@"\\?\" + expected, expected));
        Assert.False(WudfHostInjector.IsMatchingLoadedGadgetPath(
            Path.Combine(WudfHostInjector.GetRuntimeDirectory(9999), FridaGadgetAssets.DllFileName),
            expected));
        Assert.False(WudfHostInjector.IsMatchingLoadedGadgetPath("", expected));
    }

    [Fact]
    public void WudfHostInjector_StageRuntime_WritesDllConfigAndScriptInIsolatedHostDir()
    {
        int testPid = 900_000 + Random.Shared.Next(1000, 9999);
        string tempDll = Path.Combine(Path.GetTempPath(), $"rb-stage-src-{Guid.NewGuid():N}.dll");
        string runtimeDir = WudfHostInjector.GetRuntimeDirectory(testPid);
        try
        {
            File.WriteAllText(tempDll, "staged-dll-payload");
            string stagedDir = WudfHostInjector.StageRuntime(tempDll, testPid, 54321, "tok123", 3);
            Assert.Equal(Path.GetFullPath(runtimeDir), stagedDir);
            Assert.True(File.Exists(Path.Combine(stagedDir, FridaGadgetAssets.DllFileName)));
            Assert.Contains("54321", File.ReadAllText(Path.Combine(stagedDir, FridaGadgetAssets.ConfigFileName)));
            string stagedScript = File.ReadAllText(Path.Combine(stagedDir, FridaGadgetAssets.ScriptFileName));
            Assert.Contains("const RELOAD_NONCE = 3;", stagedScript);
            Assert.Contains(JsonSerializer.Serialize(Path.Combine(stagedDir, FridaGadgetAssets.ConfigFileName)), stagedScript);

            if (OperatingSystem.IsWindows())
            {
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new DirectoryInfo(stagedDir).GetAccessControl(AccessControlSections.Access),
                    requireInheritance: true));
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new FileInfo(Path.Combine(stagedDir, FridaGadgetAssets.DllFileName)).GetAccessControl(AccessControlSections.Access)));
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new FileInfo(Path.Combine(stagedDir, FridaGadgetAssets.ConfigFileName)).GetAccessControl(AccessControlSections.Access)));
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new FileInfo(Path.Combine(stagedDir, FridaGadgetAssets.ScriptFileName)).GetAccessControl(AccessControlSections.Access)));
            }
        }
        finally
        {
            if (File.Exists(tempDll)) File.Delete(tempDll);
            if (Directory.Exists(runtimeDir)) Directory.Delete(runtimeDir, recursive: true);
        }
    }

    [Fact]
    public void WudfHostInjector_StageRuntime_GrantsLocalServiceReadExecuteInRestrictedUserDirectory()
    {
        if (!OperatingSystem.IsWindows())
            return;

        int testPid = 900_000 + Random.Shared.Next(1000, 9999);
        string restrictedAppDir = Path.Combine(Path.GetTempPath(), $"rb-restricted-app-{Guid.NewGuid():N}");
        string tempDll = Path.Combine(Path.GetTempPath(), $"rb-stage-src-{Guid.NewGuid():N}.dll");
        try
        {
            Directory.CreateDirectory(restrictedAppDir);
            using var identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            var restrictedSecurity = new DirectorySecurity();
            restrictedSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            restrictedSecurity.AddAccessRule(new FileSystemAccessRule(
                identity.User!,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            new DirectoryInfo(restrictedAppDir).SetAccessControl(restrictedSecurity);

            Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                new DirectoryInfo(restrictedAppDir).GetAccessControl(AccessControlSections.Access)));

            File.WriteAllText(tempDll, "staged-dll-payload");
            string stagedDir = WudfHostInjector.StageRuntime(tempDll, testPid, 54321, "tok123", 3, baseDirectory: restrictedAppDir);

            string runtimeRoot = Path.GetFullPath(WudfHostInjector.GetRuntimeRootDirectory(restrictedAppDir));
            string versionDir = Path.GetFullPath(WudfHostInjector.GetRuntimeDirectory(restrictedAppDir));
            Assert.Equal(Path.GetFullPath(WudfHostInjector.GetRuntimeDirectory(testPid, restrictedAppDir)), stagedDir);

            DirectorySecurity rootAcl = new DirectoryInfo(runtimeRoot).GetAccessControl(AccessControlSections.Access);
            Assert.False(rootAcl.AreAccessRulesProtected);
            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(rootAcl, requireInheritance: true));
            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                new DirectoryInfo(versionDir).GetAccessControl(AccessControlSections.Access),
                requireInheritance: true));
            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                new DirectoryInfo(stagedDir).GetAccessControl(AccessControlSections.Access),
                requireInheritance: true));

            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                new FileInfo(Path.Combine(stagedDir, FridaGadgetAssets.DllFileName)).GetAccessControl(AccessControlSections.Access)));
            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                new FileInfo(Path.Combine(stagedDir, FridaGadgetAssets.ConfigFileName)).GetAccessControl(AccessControlSections.Access)));
            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                new FileInfo(Path.Combine(stagedDir, FridaGadgetAssets.ScriptFileName)).GetAccessControl(AccessControlSections.Access)));
        }
        finally
        {
            if (File.Exists(tempDll)) File.Delete(tempDll);
            if (Directory.Exists(restrictedAppDir)) Directory.Delete(restrictedAppDir, recursive: true);
        }
    }

    [Fact]
    public void WudfHostInjector_StageRuntime_RepairsPreExistingProtectedRuntimeFiles()
    {
        if (!OperatingSystem.IsWindows())
            return;

        int testPid = 900_000 + Random.Shared.Next(1000, 9999);
        string restrictedAppDir = Path.Combine(Path.GetTempPath(), $"rb-upgrade-app-{Guid.NewGuid():N}");
        string tempDll = Path.Combine(Path.GetTempPath(), $"rb-stage-src-{Guid.NewGuid():N}.dll");
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            string runtimeRoot = Path.GetFullPath(WudfHostInjector.GetRuntimeRootDirectory(restrictedAppDir));
            string versionDir = Path.GetFullPath(WudfHostInjector.GetRuntimeDirectory(restrictedAppDir));
            string runtimeDir = Path.GetFullPath(WudfHostInjector.GetRuntimeDirectory(testPid, restrictedAppDir));
            Directory.CreateDirectory(runtimeDir);

            string dllPath = Path.Combine(runtimeDir, FridaGadgetAssets.DllFileName);
            string configPath = Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName);
            string scriptPath = Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName);

            string? bundledDll = FridaGadgetAssets.FindBundledDllPath();
            string sourceDll;
            if (bundledDll != null)
            {
                sourceDll = bundledDll;
            }
            else
            {
                File.WriteAllText(tempDll, "staged-dll-payload");
                sourceDll = tempDll;
            }
            File.Copy(sourceDll, dllPath, overwrite: true);
            File.WriteAllText(configPath, WudfGadgetScript.BuildConfigJson(54321, "tok123", 3), new UTF8Encoding(false));
            File.WriteAllText(scriptPath, WudfGadgetScript.BuildScriptSource(54321, "tok123", 3), new UTF8Encoding(false));

            static DirectorySecurity BuildUserOnlyDirSecurity(SecurityIdentifier userSid)
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    userSid,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                return security;
            }

            static FileSecurity BuildUserOnlyFileSecurity(SecurityIdentifier userSid)
            {
                var security = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    userSid,
                    FileSystemRights.FullControl,
                    AccessControlType.Allow));
                return security;
            }

            foreach (string dir in new[] { runtimeRoot, versionDir, runtimeDir })
            {
                new DirectoryInfo(dir).SetAccessControl(BuildUserOnlyDirSecurity(identity.User!));
                Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                    new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access),
                    requireInheritance: true));
            }

            foreach (string file in new[] { dllPath, configPath, scriptPath })
            {
                new FileInfo(file).SetAccessControl(BuildUserOnlyFileSecurity(identity.User!));
                Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                    new FileInfo(file).GetAccessControl(AccessControlSections.Access)));
            }

            string stagedDir = WudfHostInjector.StageRuntime(sourceDll, testPid, 54321, "tok123", 3, baseDirectory: restrictedAppDir);
            Assert.Equal(runtimeDir, stagedDir);

            foreach (string dir in new[] { runtimeRoot, versionDir, runtimeDir })
            {
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access),
                    requireInheritance: true));
            }

            foreach (string file in new[] { dllPath, configPath, scriptPath })
            {
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new FileInfo(file).GetAccessControl(AccessControlSections.Access)));
            }

            // Directly verify EnsureLocalServiceFileReadExecute repairs a protected file without rewriting it.
            string standaloneFile = Path.Combine(restrictedAppDir, "untouched.js");
            File.WriteAllText(standaloneFile, "keep");
            new FileInfo(standaloneFile).SetAccessControl(BuildUserOnlyFileSecurity(identity.User!));
            Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                new FileInfo(standaloneFile).GetAccessControl(AccessControlSections.Access)));
            WudfHostInjector.EnsureLocalServiceFileReadExecute(standaloneFile);
            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                new FileInfo(standaloneFile).GetAccessControl(AccessControlSections.Access)));
        }
        finally
        {
            if (File.Exists(tempDll)) File.Delete(tempDll);
            if (Directory.Exists(restrictedAppDir)) Directory.Delete(restrictedAppDir, recursive: true);
        }
    }

    [Fact]
    public void WudfHostInjector_TryDisarmRuntimeConfig_RepairsParentDirectoriesAndFiles()
    {
        if (!OperatingSystem.IsWindows())
            return;

        int testPid = 900_000 + Random.Shared.Next(1000, 9999);
        string restrictedAppDir = Path.Combine(Path.GetTempPath(), $"rb-disarm-app-{Guid.NewGuid():N}");
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);

            string runtimeRoot = Path.GetFullPath(WudfHostInjector.GetRuntimeRootDirectory(restrictedAppDir));
            string versionDir = Path.GetFullPath(WudfHostInjector.GetRuntimeDirectory(restrictedAppDir));
            string runtimeDir = Path.GetFullPath(WudfHostInjector.GetRuntimeDirectory(testPid, restrictedAppDir));
            Directory.CreateDirectory(runtimeDir);

            string configPath = Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName);
            string scriptPath = Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName);
            File.WriteAllText(configPath, WudfGadgetScript.BuildConfigJson(54321, "tok123", 3), new UTF8Encoding(false));
            File.WriteAllText(scriptPath, WudfGadgetScript.BuildScriptSource(54321, "tok123", 3), new UTF8Encoding(false));

            foreach (string dir in new[] { runtimeRoot, versionDir, runtimeDir })
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    identity.User!,
                    FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None,
                    AccessControlType.Allow));
                new DirectoryInfo(dir).SetAccessControl(security);
                Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                    new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access),
                    requireInheritance: true));
            }

            foreach (string file in new[] { configPath, scriptPath })
            {
                var security = new FileSecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    identity.User!,
                    FileSystemRights.FullControl,
                    AccessControlType.Allow));
                new FileInfo(file).SetAccessControl(security);
                Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                    new FileInfo(file).GetAccessControl(AccessControlSections.Access)));
            }

            WudfHostInjector.TryDisarmRuntimeConfig(testPid, restrictedAppDir);

            foreach (string dir in new[] { runtimeRoot, versionDir, runtimeDir })
            {
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access),
                    requireInheritance: true));
            }

            foreach (string file in new[] { configPath, scriptPath })
            {
                Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                    new FileInfo(file).GetAccessControl(AccessControlSections.Access)));
            }

            Assert.Contains("\"port\": 0", File.ReadAllText(configPath));
            Assert.Contains("const SCRIPT_PORT = -1;", File.ReadAllText(scriptPath));
        }
        finally
        {
            if (Directory.Exists(restrictedAppDir)) Directory.Delete(restrictedAppDir, recursive: true);
        }
    }

    [Fact]
    public void WudfHostInjector_AclHelpers_DetectExplicitDenyAndNoPropagateInherit()
    {
        if (!OperatingSystem.IsWindows())
            return;

        string rootDir = Path.Combine(Path.GetTempPath(), $"rb-acl-edge-{Guid.NewGuid():N}");
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            Assert.NotNull(identity.User);
            var localServiceSid = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);

            string denyDir = Path.Combine(rootDir, "deny-dir");
            string denyFile = Path.Combine(rootDir, "deny-file.js");
            string noPropDir = Path.Combine(rootDir, "no-prop-dir");
            Directory.CreateDirectory(denyDir);
            Directory.CreateDirectory(noPropDir);
            File.WriteAllText(denyFile, "blocked");

            static int CountLocalServiceAllowRules(FileSystemSecurity security)
            {
                var ls = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
                int count = 0;
                foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
                {
                    if (rule.IdentityReference is SecurityIdentifier sid && sid == ls && rule.AccessControlType == AccessControlType.Allow)
                        count++;
                }
                return count;
            }

            // Explicit Deny on directory (never touches current user)
            var denyDirSec = new DirectorySecurity();
            denyDirSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            denyDirSec.AddAccessRule(new FileSystemAccessRule(
                identity.User!,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            denyDirSec.AddAccessRule(new FileSystemAccessRule(
                localServiceSid,
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Deny));
            new DirectoryInfo(denyDir).SetAccessControl(denyDirSec);

            Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                new DirectoryInfo(denyDir).GetAccessControl(AccessControlSections.Access),
                requireInheritance: true,
                out bool dirHasDeny));
            Assert.True(dirHasDeny);
            WudfHostInjector.EnsureLocalServiceDirectoryReadExecute(denyDir);
            Assert.Equal(0, CountLocalServiceAllowRules(new DirectoryInfo(denyDir).GetAccessControl(AccessControlSections.Access)));

            // Explicit Deny on file (never touches current user)
            var denyFileSec = new FileSecurity();
            denyFileSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            denyFileSec.AddAccessRule(new FileSystemAccessRule(
                identity.User!,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            denyFileSec.AddAccessRule(new FileSystemAccessRule(
                localServiceSid,
                FileSystemRights.ReadAndExecute,
                AccessControlType.Deny));
            new FileInfo(denyFile).SetAccessControl(denyFileSec);

            Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                new FileInfo(denyFile).GetAccessControl(AccessControlSections.Access),
                out bool fileHasDeny));
            Assert.True(fileHasDeny);
            WudfHostInjector.EnsureLocalServiceFileReadExecute(denyFile);
            Assert.Equal(0, CountLocalServiceAllowRules(new FileInfo(denyFile).GetAccessControl(AccessControlSections.Access)));

            // Allow with NoPropagateInherit must be treated as insufficient when requireInheritance is true and repaired.
            var noPropSec = new DirectorySecurity();
            noPropSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            noPropSec.AddAccessRule(new FileSystemAccessRule(
                identity.User!,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            noPropSec.AddAccessRule(new FileSystemAccessRule(
                localServiceSid,
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.NoPropagateInherit,
                AccessControlType.Allow));
            new DirectoryInfo(noPropDir).SetAccessControl(noPropSec);

            Assert.False(WudfHostInjector.HasLocalServiceReadExecute(
                new DirectoryInfo(noPropDir).GetAccessControl(AccessControlSections.Access),
                requireInheritance: true,
                out bool noPropHasDeny));
            Assert.False(noPropHasDeny);
            WudfHostInjector.EnsureLocalServiceDirectoryReadExecute(noPropDir);
            Assert.True(WudfHostInjector.HasLocalServiceReadExecute(
                new DirectoryInfo(noPropDir).GetAccessControl(AccessControlSections.Access),
                requireInheritance: true));
        }
        finally
        {
            if (Directory.Exists(rootDir)) Directory.Delete(rootDir, recursive: true);
        }
    }

    [Fact]
    public async Task WudfHidTapReceiver_StartingTimeout_DisarmsPendingHostAndCancelsWhenConnected()
    {
        // Case 1: StartAndInject succeeds but Gadget never connects -> timeout disarms host PID and resets listener.
        int disarmedPid = 0;
        using (var receiver = new WudfHidTapReceiver { StartingTimeout = TimeSpan.FromMilliseconds(120) })
        {
            var failedTcs = new TaskCompletionSource<(WudfTapStatus, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            receiver.StatusChanged += (status, reason) =>
            {
                if (status == WudfTapStatus.Failed) failedTcs.TrySetResult((status, reason));
            };
            var result = receiver.StartAndInject(
                hostPid: 5511,
                target: new WudfTapTargetConfig(0x961B5CF862EB, @"BTHLEDevice\test", true),
                injector: (_, _, _) => new WudfInjectResult(WudfInjectResultKind.Injected, "injected"),
                disarmConfig: pid => disarmedPid = pid);
            Assert.True(result.Succeeded);
            var (status, reason) = await failedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(WudfTapStatus.Failed, status);
            Assert.Equal("gadget_connect_timeout", reason);
            Assert.Equal(0, receiver.ListenPort);
            // Wait briefly for the post-lock disarm callback.
            for (int i = 0; i < 20 && disarmedPid == 0; i++) await Task.Delay(25);
            Assert.Equal(5511, disarmedPid);
        }

        // Case 2: Gadget connects before timeout -> timer is disarmed and receiver stays Connected.
        using (var receiver = new WudfHidTapReceiver { StartingTimeout = TimeSpan.FromMilliseconds(250) })
        {
            string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
            var target = new WudfTapTargetConfig(0x961B5CF862EB, sourceKey, true);
            Assert.True(receiver.StartServer(target));
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);
            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "ready",
                token = receiver.SessionTokenForTest,
                pid = 5512,
                hook_installed = true,
                protocol = WudfGadgetScript.InterceptProtocolVersion
            }));
            Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            await Task.Delay(350);
            Assert.Equal(WudfTapStatus.Connected, receiver.Status);
            Assert.True(receiver.IsActive);
        }
    }

    [Fact]
    public void EnvironmentViewModel_WudfInjectionNeedsAttention_FlagsMixedConnectedAndFailedDevices()
    {
        var vm = new EnvironmentViewModel(() => true);
        vm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Verified, FridaGadgetAssets.DllSha256);
        vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 4200, WudfTapStatus.Connected, "ready");
        Assert.False(vm.WudfInjectionNeedsAttention);

        vm.ReportWudfTapDeviceState(0x222222222222, "G10_REMOTE", null, WudfTapStatus.Unavailable, "no_matching_host");
        Assert.True(vm.WudfInjectionNeedsAttention);

        vm.ReportWudfTapDeviceState(0x222222222222, "G10_REMOTE", 4200, WudfTapStatus.Connected, "ready");
        Assert.False(vm.WudfInjectionNeedsAttention);

        vm.ReportWudfTapDeviceState(0x222222222222, "G10_REMOTE", 4200, WudfTapStatus.Failed, "stale_gadget_loaded");
        Assert.True(vm.WudfInjectionNeedsAttention);
    }

    [Fact]
    public void WudfHostRecovery_TryFindHidInstanceId_PrefersMatchingContainerId()
    {
        const string serviceKey = @"{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&01620a_PID&0407_REV&0000_961b5cf862eb";
        Guid cidA = Guid.Parse("10000000-0000-0000-0000-000000000001");
        Guid cidB = Guid.Parse("20000000-0000-0000-0000-000000000002");
        var nodes = new[]
        {
            new WudfRegistryHidNode(serviceKey, "inst_a", cidA, null),
            new WudfRegistryHidNode(serviceKey, "inst_b", cidB, null)
        };

        Assert.True(WudfHostRecovery.TryFindHidInstanceId(nodes, 0x961B5CF862EB, out string matchedB, cidB));
        Assert.EndsWith("\\inst_b", matchedB);
    }

    [Fact]
    public void UnknownHogpDllReporter_RejectsShortHashAndMissingFile()
    {
        Assert.Null(UnknownHogpDllReporter.Inspect(Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".dll")));
        Assert.Null(UnknownHogpDllReporter.PrepareUploadCopy("missing.dll", "short"));
    }

    [Fact]
    public void UnknownHogpDllReporter_TryRevealFile_RejectsMissingPath()
    {
        Assert.False(UnknownHogpDllReporter.TryRevealFile(string.Empty));
        Assert.False(UnknownHogpDllReporter.TryRevealFile(
            Path.Combine(Path.GetTempPath(), "does-not-exist-" + Guid.NewGuid().ToString("N") + ".dll")));
    }

    [Fact]
    public async Task WudfHidTapReceiver_UnauthenticatedStalledClient_TimesOutAndAllowsRealGadget()
    {
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        var target = new WudfTapTargetConfig(0x112233AABBCC, sourceKey, true);

        using var receiver = new WudfHidTapReceiver
        {
            AuthHandshakeTimeout = TimeSpan.FromMilliseconds(150),
            StartingTimeout = TimeSpan.FromSeconds(5)
        };
        var statuses = new List<(WudfTapStatus Status, string Reason)>();
        receiver.StatusChanged += (status, reason) =>
        {
            lock (statuses) statuses.Add((status, reason));
        };

        Assert.True(receiver.StartServer(target));
        Assert.Equal(WudfTapStatus.Starting, receiver.Status);

        // Stalled unauthenticated client must be closed after AuthHandshakeTimeout without
        // knocking the receiver out of Starting into Disconnected.
        using (var stalled = new TcpClient())
        {
            await stalled.ConnectAsync("127.0.0.1", receiver.ListenPort);
            byte[] buf = new byte[16];
            int bytesRead = -1;
            try
            {
                bytesRead = await stalled.GetStream().ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (IOException)
            {
                bytesRead = 0;
            }
            Assert.Equal(0, bytesRead);
        }

        await Task.Delay(50);
        Assert.Equal(WudfTapStatus.Starting, receiver.Status);
        lock (statuses)
        {
            Assert.DoesNotContain(statuses, s => s.Status == WudfTapStatus.Disconnected);
        }

        // Legitimate Gadget can still connect and authenticate afterward.
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

        await writer.WriteLineAsync(JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 4200,
            hook_installed = true,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        string? enableLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(enableLine);
        Assert.True(receiver.IsActive);
        Assert.Equal(WudfTapStatus.Connected, receiver.Status);
    }

    [Fact]
    public void WudfGadgetScript_ClosesBCryptAlgorithmAndChecksHogpBounds()
    {
        string script = WudfGadgetScript.BuildScriptSource(45678, "abc123");
        Assert.Contains("BCryptCloseAlgorithmProvider", script);
        Assert.Contains("sourceApi.closeAlgorithm(sourceApi.algorithm, 0)", script);
        Assert.Contains("if (!insideModule(mod, callback))", script);
        Assert.Contains("hogpHookState = \"rva_out_of_bounds\";", script);
        Assert.DoesNotContain("processKeyboardCopy(args[8], target) || processRawCopy", script);
        Assert.DoesNotContain("processConsumerCopy(args[8], bound.key, target.observeOnly) || processRawCopy", script);
    }

    [Fact]
    public void HidOverGattLayouts_ResolveFromFile_CachesByMetadataAndRefreshesOnChange()
    {
        string temp = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(temp, "first-payload"u8.ToArray());
            Assert.False(HidOverGattLayouts.TryResolveFromFile(temp, out _, out string sha1));
            Assert.Equal(64, sha1.Length);

            Assert.False(HidOverGattLayouts.TryResolveFromFile(temp, out _, out string sha2));
            Assert.Equal(sha1, sha2);

            File.WriteAllBytes(temp, "second-payload-with-different-length"u8.ToArray());
            Assert.False(HidOverGattLayouts.TryResolveFromFile(temp, out _, out string sha3));
            Assert.Equal(64, sha3.Length);
            Assert.NotEqual(sha1, sha3);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Fact]
    public void EnvironmentViewModel_TechnicalDetailsDefaultCollapsedWhenHealthyAndAutoExpandOnAttention()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var vm = new EnvironmentViewModel(() => true);
            var changedProperties = new List<string?>();
            vm.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);

            vm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Verified, FridaGadgetAssets.DllSha256);
            // Normalize away host hidovergatt.dll state so the transition test is deterministic across machines.
            vm.UpdateWudfHidOverGattInfo(matched: false, dllSha256: null, layout: null);
            vm.IsWudfTechnicalDetailsExpanded = false;
            Assert.False(vm.IsWudfTechnicalDetailsExpanded);
            Assert.Equal(
                AppLocalization.Format("Env_Wudf_Summary_NeedsAttention", FridaGadgetAssets.Version),
                vm.WudfFriendlySummaryText);

            changedProperties.Clear();
            vm.UpdateWudfHidOverGattInfo(
                matched: true,
                dllSha256: "63633289822aa0157adb32e0ec062bf0f3cb31db25bdfc92eb8e39cea0a5475a",
                layout: new HidOverGattLayout(0x18DAC, 8, "10.0.26100.9818"));
            Assert.Contains(nameof(EnvironmentViewModel.WudfFriendlySummaryText), changedProperties);
            Assert.Equal(
                AppLocalization.Format("Env_Wudf_Summary_Ready", FridaGadgetAssets.Version),
                vm.WudfFriendlySummaryText);

            vm.ReportWudfTapDeviceState(0x111111111111, "G10_REMOTE", 3636, WudfTapStatus.Connected, "ready", sourceEntryStatus: "verified");

            Assert.False(vm.WudfInjectionNeedsAttention);
            Assert.False(vm.IsWudfTechnicalDetailsExpanded);
            Assert.Contains(FridaGadgetAssets.Version, vm.WudfFriendlySummaryText);
            Assert.Contains("PID=3636", vm.WudfDevices[0].DiagnosticLine);
            Assert.Contains("驱动宿主已验证", vm.WudfDevices[0].FriendlySummaryLine);

            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            vm.WudfDevices[0].RefreshLocalization();
            Assert.Contains("Driver host verified", vm.WudfDevices[0].FriendlySummaryLine);
            Assert.Equal(
                AppLocalization.Format("Env_Wudf_Summary_Ready", FridaGadgetAssets.Version),
                vm.WudfFriendlySummaryText);

            vm.ReportWudfTapDeviceState(0x111111111111, "G10_REMOTE", 3636, WudfTapStatus.Failed, "connect_timeout");
            Assert.True(vm.WudfInjectionNeedsAttention);
            Assert.True(vm.IsWudfTechnicalDetailsExpanded);
            Assert.Contains("connect_timeout", vm.WudfDevices[0].DiagnosticLine);

            // Manual collapse while the failure persists must not be overridden on repeated updates.
            vm.IsWudfTechnicalDetailsExpanded = false;
            vm.ReportWudfTapDeviceState(0x111111111111, "G10_REMOTE", 3636, WudfTapStatus.Failed, "connect_timeout");
            Assert.False(vm.IsWudfTechnicalDetailsExpanded);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void EnvironmentViewModel_TechnicalDetailsAutoExpandsOnUnmatchedHogpDll()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            var vm = new EnvironmentViewModel(() => true);
            vm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Verified, FridaGadgetAssets.DllSha256);
            // Start from a known matched baseline regardless of the host machine's system32 hidovergatt.dll.
            vm.UpdateWudfHidOverGattInfo(
                matched: true,
                dllSha256: "63633289822aa0157adb32e0ec062bf0f3cb31db25bdfc92eb8e39cea0a5475a",
                layout: new HidOverGattLayout(0x18DAC, 8, "10.0.26100.9818"));
            vm.IsWudfTechnicalDetailsExpanded = false;
            Assert.False(vm.IsWudfTechnicalDetailsExpanded);

            vm.UpdateWudfHidOverGattInfo(
                matched: false,
                dllSha256: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                layout: null);

            Assert.Equal(
                AppLocalization.Format("Env_Wudf_Summary_NeedsAttention", FridaGadgetAssets.Version),
                vm.WudfFriendlySummaryText);
            Assert.True(vm.IsWudfTechnicalDetailsExpanded);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public async Task WudfHidTapReceiver_RecordsLastConnectSourceFromReady()
    {
        string sourceKey = WudfHostLocator.ComputeSourceKey(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        var target = new WudfTapTargetConfig(0x112233AABBCC, sourceKey, true);

        using (var receiver = new WudfHidTapReceiver())
        {
            Assert.Equal("unknown", receiver.LastConnectSource);
            Assert.True(receiver.StartServer(target));
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "ready",
                token = receiver.SessionTokenForTest,
                pid = 4201,
                hook_installed = true,
                protocol = WudfGadgetScript.InterceptProtocolVersion,
                connect_source = "config_poll"
            }));
            Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("config_poll", receiver.LastConnectSource);
        }

        using (var receiver = new WudfHidTapReceiver())
        {
            Assert.True(receiver.StartServer(target));
            using var client = new TcpClient();
            await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
            using var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true };
            using var reader = new StreamReader(client.GetStream(), Encoding.UTF8);

            await writer.WriteLineAsync(JsonSerializer.Serialize(new
            {
                kind = "ready",
                token = receiver.SessionTokenForTest,
                pid = 4202,
                hook_installed = true,
                protocol = WudfGadgetScript.InterceptProtocolVersion
            }));
            Assert.NotNull(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("unknown", receiver.LastConnectSource);
        }
    }

    [Fact]
    public void WudfHostRecovery_ExclusiveHostRecovery_RejectsSamePidAndRespectsCooldown()
    {
        WudfHostRecovery.ClearAutoRecoveryHistoryForTest();
        try
        {
            ulong addr = 0x961B5CF862EB;
            var now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

            Assert.False(WudfHostRecovery.CanAttemptExclusiveHostRecovery(0, 1001, now));
            Assert.False(WudfHostRecovery.CanAttemptExclusiveHostRecovery(addr, 0, now));

            Assert.True(WudfHostRecovery.CanAttemptExclusiveHostRecovery(addr, 1001, now));
            WudfHostRecovery.RecordExclusiveHostRecoveryAttempt(addr, 1001, now);

            // Missing-host reset must not clear the exclusive-host guard.
            WudfHostRecovery.ResetAutoRecoveryState(addr);
            Assert.False(WudfHostRecovery.CanAttemptExclusiveHostRecovery(addr, 1001, now.AddHours(1)));

            // Different PID must still wait for cooldown.
            Assert.False(WudfHostRecovery.CanAttemptExclusiveHostRecovery(addr, 2002, now.AddSeconds(30)));
            Assert.True(WudfHostRecovery.CanAttemptExclusiveHostRecovery(addr, 2002, now.AddSeconds(91)));
            WudfHostRecovery.RecordExclusiveHostRecoveryAttempt(addr, 2002, now.AddSeconds(91));

            // Max attempts reached.
            Assert.False(WudfHostRecovery.CanAttemptExclusiveHostRecovery(addr, 3003, now.AddHours(1)));

            // Reset after successful connection clears history.
            WudfHostRecovery.ResetExclusiveHostRecoveryState(addr);
            Assert.True(WudfHostRecovery.CanAttemptExclusiveHostRecovery(addr, 1001, now.AddHours(1)));
        }
        finally
        {
            WudfHostRecovery.ClearAutoRecoveryHistoryForTest();
        }
    }

    [Fact]
    public async Task EnvironmentViewModel_WudfBluetoothRestart_VisibilityCommandAndRecoveryClear()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.EnglishCode);

            // Non-admin must never see or execute Bluetooth restart recovery.
            var nonAdminVm = new EnvironmentViewModel(() => false);
            nonAdminVm.ReportWudfTapDeviceState(0x111111111111, "RC003", 4244, WudfTapStatus.Failed, "stale_gadget_loaded");
            Assert.False(nonAdminVm.ShowWudfBluetoothRestartSection);
            Assert.False(nonAdminVm.CanRestartWudfBluetooth);

            int retryCalls = 0;
            int restartCalls = 0;
            var vm = new EnvironmentViewModel(() => true)
            {
                RetryFailedButtonCapture = () => retryCalls++,
                RestartBluetoothAdapterOverride = () =>
                {
                    restartCalls++;
                    return Task.FromResult((true, "Restarted OK"));
                }
            };

            Assert.False(vm.ShowWudfBluetoothRestartSection);
            vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 4244, WudfTapStatus.Failed, "remote_load_returned_null");
            Assert.False(vm.ShowWudfBluetoothRestartSection);

            vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 4244, WudfTapStatus.Failed, "stale_gadget_loaded");
            Assert.True(vm.ShowWudfBluetoothRestartSection);
            Assert.True(vm.CanRestartWudfBluetooth);

            await vm.RestartWudfBluetoothCommand.ExecuteAsync(null);
            Assert.Equal(1, restartCalls);
            Assert.Equal(1, retryCalls);
            Assert.Equal("Restarted OK", vm.WudfBluetoothRestartStatusText);
            Assert.True(vm.HasWudfBluetoothRestartStatus);
            Assert.False(vm.IsRestartingWudfBluetooth);

            // Recovering to Connected clears status and hides the recovery box.
            vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 5500, WudfTapStatus.Connected, "ready");
            Assert.Equal(string.Empty, vm.WudfBluetoothRestartStatusText);
            Assert.False(vm.HasWudfBluetoothRestartStatus);
            Assert.False(vm.ShowWudfBluetoothRestartSection);

            // All reasons that surface Env_Wudf_Hint_ConnectTimeout must also expose the Bluetooth restart section.
            vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 5500, WudfTapStatus.Failed, "loaded_gadget_config_write_failed");
            Assert.True(vm.ShowWudfBluetoothRestartSection);
            vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 5500, WudfTapStatus.Failed, "module_enumeration_failed");
            Assert.True(vm.ShowWudfBluetoothRestartSection);

            // Exception path surfaces localized error message and does not trigger retry.
            vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 5500, WudfTapStatus.Failed, "gadget_connect_timeout");
            Assert.True(vm.ShowWudfBluetoothRestartSection);
            vm.RestartBluetoothAdapterOverride = () => throw new InvalidOperationException("boom");
            await vm.RestartWudfBluetoothCommand.ExecuteAsync(null);
            Assert.Contains("boom", vm.WudfBluetoothRestartStatusText);
            Assert.Equal(1, retryCalls);
            Assert.False(vm.IsRestartingWudfBluetooth);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public async Task EnvironmentViewModel_WudfBluetoothRestart_AwaitsAsyncRecoveryAndClearsBannerOnConnected()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.EnglishCode);

            int retryCalls = 0;
            int recoverCalls = 0;
            var recoveryGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EnvironmentViewModel? vm = null;
            vm = new EnvironmentViewModel(() => true)
            {
                RetryFailedButtonCapture = () => retryCalls++,
                RecoverAfterBluetoothRestartAsync = async () =>
                {
                    recoverCalls++;
                    await recoveryGate.Task;
                    vm!.ReportWudfTapDeviceState(0x111111111111, "RC003", 5500, WudfTapStatus.Connected, "ready");
                },
                RestartBluetoothAdapterOverride = () => Task.FromResult((true, "Restarted OK"))
            };

            vm.ReportWudfTapDeviceState(0x111111111111, "RC003", 4244, WudfTapStatus.Failed, "stale_gadget_loaded");
            Assert.True(vm.ShowWudfBluetoothRestartSection);

            Task restartTask = vm.RestartWudfBluetoothCommand.ExecuteAsync(null);
            Assert.True(vm.IsRestartingWudfBluetooth);
            Assert.Equal(1, recoverCalls);
            Assert.Equal(0, retryCalls);

            recoveryGate.SetResult();
            await restartTask;

            Assert.Equal(0, retryCalls);
            Assert.False(vm.IsRestartingWudfBluetooth);
            Assert.Equal(string.Empty, vm.WudfBluetoothRestartStatusText);
            Assert.False(vm.HasWudfBluetoothRestartStatus);
            Assert.False(vm.ShowWudfBluetoothRestartSection);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public async Task EnvironmentViewModel_WudfBluetoothRestart_FailureOrExceptionPreservesStatusWhenOtherDeviceConnected()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.EnglishCode);

            int retryCalls = 0;
            var vm = new EnvironmentViewModel(() => true)
            {
                RetryFailedButtonCapture = () => retryCalls++,
                RestartBluetoothAdapterOverride = () => Task.FromResult((false, "Adapter restart failed"))
            };

            vm.ReportWudfTapDeviceState(0x111111111111, "Remote A", 4244, WudfTapStatus.Connected, "ready");
            vm.ReportWudfTapDeviceState(0x222222222222, "Remote B", 4244, WudfTapStatus.Failed, "no_matching_host");

            await vm.RestartWudfBluetoothCommand.ExecuteAsync(null);
            Assert.Equal("Adapter restart failed", vm.WudfBluetoothRestartStatusText);
            Assert.True(vm.HasWudfBluetoothRestartStatus);
            Assert.True(vm.ShowWudfBluetoothRestartSection);
            Assert.Equal(0, retryCalls);

            vm.RestartBluetoothAdapterOverride = () => throw new InvalidOperationException("boom");
            await vm.RestartWudfBluetoothCommand.ExecuteAsync(null);
            Assert.Contains("boom", vm.WudfBluetoothRestartStatusText);
            Assert.True(vm.HasWudfBluetoothRestartStatus);
            Assert.True(vm.ShowWudfBluetoothRestartSection);
            Assert.Equal(0, retryCalls);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void WudfHostInjector_StageAndDisarm_SkipScriptRewriteWhenCurrentConfigDrivenScriptExists()
    {
        int testPid = 910_000 + Random.Shared.Next(1000, 9999);
        string appDir = Path.Combine(Path.GetTempPath(), $"rb-config-only-{Guid.NewGuid():N}");
        string sourceDll = Path.Combine(Path.GetTempPath(), $"rb-src-dll-{Guid.NewGuid():N}.dll");
        try
        {
            Directory.CreateDirectory(appDir);
            File.WriteAllText(sourceDll, "dummy-gadget-dll");

            string runtimeDir = WudfHostInjector.StageRuntime(sourceDll, testPid, 50001, "tokA", 0, baseDirectory: appDir);
            string configPath = Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName);
            string scriptPath = Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName);

            string stagedScript = File.ReadAllText(scriptPath);
            Assert.Contains($"const SCRIPT_BUILD_ID = \"{WudfGadgetScript.ScriptBuildId}\";", stagedScript);
            Assert.Contains("const SCRIPT_PORT = -1;", stagedScript);
            Assert.Contains($"const SCRIPT_CONFIG_PATH = {JsonSerializer.Serialize(configPath)};", stagedScript);
            Assert.True(WudfHostInjector.IsConfigDrivenCurrentScript(scriptPath, configPath));

            DateTime sentinel = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(scriptPath, sentinel);

            // Routine port/token change must update .config only and leave .js untouched.
            WudfHostInjector.StageRuntime(sourceDll, testPid, 50002, "tokB", 0, baseDirectory: appDir);
            string config2 = File.ReadAllText(configPath);
            Assert.Contains("\"port\": 50002", config2);
            Assert.Contains("\"token\": \"tokB\"", config2);
            Assert.Equal(sentinel, File.GetLastWriteTimeUtc(scriptPath));

            // Disarm on Windows must also leave the current config-driven .js untouched.
            if (OperatingSystem.IsWindows())
            {
                WudfHostInjector.TryDisarmRuntimeConfig(testPid, appDir);
                Assert.Contains("\"port\": 0", File.ReadAllText(configPath));
                Assert.Equal(sentinel, File.GetLastWriteTimeUtc(scriptPath));
            }

            // Explicit reloadNonce > 0 must rewrite .js to trigger on_change=reload.
            WudfHostInjector.StageRuntime(sourceDll, testPid, 50003, "tokC", 1, baseDirectory: appDir);
            Assert.Contains("const RELOAD_NONCE = 1;", File.ReadAllText(scriptPath));
            Assert.NotEqual(sentinel, File.GetLastWriteTimeUtc(scriptPath));

            // Legacy script embedding a session port must be upgraded to config-driven script even when reloadNonce == 0.
            File.WriteAllText(scriptPath, WudfGadgetScript.BuildScriptSource(50001, "tokA", 0), new UTF8Encoding(false));
            Assert.False(WudfHostInjector.IsConfigDrivenCurrentScript(scriptPath, configPath));
            WudfHostInjector.StageRuntime(sourceDll, testPid, 50004, "tokD", 0, baseDirectory: appDir);
            string upgradedScript = File.ReadAllText(scriptPath);
            Assert.Contains("const SCRIPT_PORT = -1;", upgradedScript);
            Assert.Contains($"const SCRIPT_CONFIG_PATH = {JsonSerializer.Serialize(configPath)};", upgradedScript);
            Assert.Contains("\"port\": 50004", File.ReadAllText(configPath));
        }
        finally
        {
            if (File.Exists(sourceDll)) File.Delete(sourceDll);
            if (Directory.Exists(appDir)) Directory.Delete(appDir, recursive: true);
        }
    }

    [Fact]
    public void WudfHostInjector_StageRuntime_BumpsReloadNonceAcrossSessionRestart()
    {
        int testPid = 910_000 + Random.Shared.Next(1000, 9999);
        string appDir = Path.Combine(Path.GetTempPath(), $"rb-reload-nonce-{Guid.NewGuid():N}");
        string sourceDll = Path.Combine(Path.GetTempPath(), $"rb-src-dll-{Guid.NewGuid():N}.dll");
        try
        {
            Directory.CreateDirectory(appDir);
            File.WriteAllText(sourceDll, "dummy-gadget-dll");

            // Session 1: initial stage, then HOGP stall recovery writes RELOAD_NONCE = 1.
            string runtimeDir = WudfHostInjector.StageRuntime(sourceDll, testPid, 51001, "tok1", 0, baseDirectory: appDir);
            string configPath = Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName);
            string scriptPath = Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName);

            WudfHostInjector.StageRuntime(sourceDll, testPid, 51001, "tok1", 1, baseDirectory: appDir);
            Assert.Contains("const RELOAD_NONCE = 1;", File.ReadAllText(scriptPath));
            Assert.Contains("\"reload_nonce\": 1", File.ReadAllText(configPath));

            // Session 2: fresh receiver starts with reloadNonce = 0, leaving script at RELOAD_NONCE = 1.
            DateTime sentinel = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(scriptPath, sentinel);
            WudfHostInjector.StageRuntime(sourceDll, testPid, 51002, "tok2", 0, baseDirectory: appDir);
            Assert.Equal(sentinel, File.GetLastWriteTimeUtc(scriptPath));
            Assert.True(WudfHostInjector.TryReadScriptReloadNonce(scriptPath, out long persistedNonce));
            Assert.Equal(1, persistedNonce);

            // Session 2 hits a HOGP stall and requests reloadNonce = 1: must bump to 2 so .js changes on disk.
            WudfHostInjector.StageRuntime(sourceDll, testPid, 51002, "tok2", 1, baseDirectory: appDir);
            Assert.Contains("const RELOAD_NONCE = 2;", File.ReadAllText(scriptPath));
            Assert.Contains("\"reload_nonce\": 2", File.ReadAllText(configPath));
            Assert.NotEqual(sentinel, File.GetLastWriteTimeUtc(scriptPath));
            Assert.True(WudfHostInjector.TryReadScriptReloadNonce(scriptPath, out long bumpedNonce));
            Assert.Equal(2, bumpedNonce);
        }
        finally
        {
            if (File.Exists(sourceDll)) File.Delete(sourceDll);
            if (Directory.Exists(appDir)) Directory.Delete(appDir, recursive: true);
        }
    }
}
