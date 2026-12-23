// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class DeviceDisclosureTests
{
    [Theory]
    [InlineData(AppLocalization.ChineseCode, "管理员", "保持普通用户模式")]
    [InlineData(AppLocalization.EnglishCode, "administrator", "standard user mode")]
    public void AdministratorNoticesDiscloseDriverHostAndAdminRequirement(string language, string requiredRole, string disallowedAdvice)
    {
        foreach (string key in new[] { "Env_Admin_Bullet_DriverHost", "General_Tip_RunAsAdmin_Summary" })
        {
            string notice = AppLocalization.GetTable(language)[key];
            Assert.Contains("Frida Gadget", notice);
            Assert.Contains("WUDFHost.exe", notice);
            Assert.Contains(requiredRole, notice, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(disallowedAdvice, notice, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(AppLocalization.ChineseCode, "标准输入")]
    [InlineData(AppLocalization.EnglishCode, "standard input")]
    public void DeviceSummaryDistinguishesDriverHostFromStandardInput(string language, string standard)
    {
        string previous = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(language);
            var device = new RemoteDevice { OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Decoded };
            device.OrdinaryButtonCaptureSources = OrdinaryButtonCaptureSource.WudfTap;
            Assert.Contains("WUDFHost.exe", device.OrdinaryButtonCaptureSummary);
            Assert.DoesNotContain(standard, device.OrdinaryButtonCaptureSummary);

            device.OrdinaryButtonCaptureSources |= OrdinaryButtonCaptureSource.Etw | OrdinaryButtonCaptureSource.Gatt;
            Assert.Contains("WUDFHost.exe", device.OrdinaryButtonCaptureSummary);
            Assert.DoesNotContain(standard, device.OrdinaryButtonCaptureSummary);
            Assert.Contains("ETW", device.OrdinaryButtonCaptureSummary);
            Assert.Contains("GATT", device.OrdinaryButtonCaptureSummary);

            device.OrdinaryButtonCaptureSources |= OrdinaryButtonCaptureSource.RawInput;
            Assert.Contains(standard, device.OrdinaryButtonCaptureSummary);
            Assert.Contains("WUDFHost.exe", device.OrdinaryButtonCaptureSummary);

            device.OrdinaryButtonCaptureSources = OrdinaryButtonCaptureSource.DirectHid;
            Assert.Contains(standard, device.OrdinaryButtonCaptureSummary);
            Assert.DoesNotContain("WUDFHost.exe", device.OrdinaryButtonCaptureSummary);
        }
        finally
        {
            AppLocalization.SetLanguage(previous);
        }
    }
}
