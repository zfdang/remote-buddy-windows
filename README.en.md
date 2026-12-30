# Remote Buddy (Windows)

[简体中文](README.md) | **English**

Remote Buddy for Windows turns a Bluetooth TV remote into a system-wide voice-input and shortcut controller on Windows 10 and 11. Pick up the remote, speak, and release to send speech straight into WeType (WeChat Input), Doubao, Tencent Chatterfly, Typeless, Wispr Flow, Windows Voice Typing, or any custom hotkey-driven voice tool—while mapping ordinary remote buttons to custom shortcuts, media controls, URLs, applications, or common phrases.

[Website](https://remote.zfdang.com/index.en.html) · [Downloads](https://remote.zfdang.com/downloads/index.en.html#platform-windows) · [GitHub Releases](https://github.com/zfdang/remote-buddy-windows/releases/latest) · [Device Guide](https://remote.zfdang.com/device_en.html) · [Windows Guide (FAQ)](https://remote.zfdang.com/faq_en.html#windows-guide)

> 🍎 **Native macOS edition**: Looking for macOS? Visit the original **[remote-buddy (macOS)](https://github.com/zfdang/remote-buddy)** project (built in native Swift / AppKit with the `Remote Buddy Mic` CoreAudio driver). This repository is its **companion Windows 10/11 native port**, connecting directly over built-in PC Bluetooth without any extra USB receiver.

---

## Screenshots

> The screenshots below show the Light Mode layout with sample devices and a ready virtual microphone driver.

### General

<img src="docs/screenshots/readme-general.png" alt="Remote Buddy Windows General view" width="680">

---

### Devices

<img src="docs/screenshots/readme-devices.png" alt="Remote Buddy Windows Devices view" width="680">

---

### Integrations

<img src="docs/screenshots/readme-integrations.png" alt="Remote Buddy Windows Integrations view" width="680">

---

### Button Mapping

<img src="docs/screenshots/readme-mapping.png" alt="Remote Buddy Windows Button Mapping view" width="680">

---

## Key Features

- **No extra receiver, direct built-in Bluetooth**: Connects directly via native Windows 10/11 WinRT BLE GATT APIs to Xiaomi, Google Chromecast, and other compatible Bluetooth remotes—no 2.4 GHz dongle required.
- **Low-latency audio pipeline & syllable-loss protection**: Implements the full ATVV voice protocol state machine (including `AUDIO_SYNC` calibration and dynamic `SessionID` tracking) and a pure-C# in-memory 16 kHz / 16-bit mono IMA ADPCM decoder with WASAPI Pre-roll and Drain buffering so input tools don't clip the first or last syllables.
- **Built-in presets for major voice tools**: Supports WeType (WeChat Input Method), Doubao Input Method / Desktop App, Tencent Chatterfly, Typeless, Wispr Flow, Windows Voice Typing (`Win + H`), and custom global-shortcut voice tools. All voice tools use the USB/IP virtual keyboard for shortcuts.
- **Multi-remote concurrency & per-app button overrides**: Connect multiple remotes at the same time with per-device configurations (single click, double click, long press mapped to shortcuts, media keys, URLs, app launches, or text snippets; voice audio follows first-come occupancy). Each remote also supports foreground-app mapping overrides from installed desktop or Microsoft Store apps.
- **Light / Dark / System color modes**: Switch under **General → Appearance** and the UI updates immediately without restarting.
- **Bilingual UI (Simplified Chinese / English) with live switching**: Follows the Windows display language by default, or switch between **System Default**, **简体中文**, and **English** at any time on Step 1 of the Setup Wizard or under **General → Language** with instant updates across the interface.
- **Hardware details & live battery readout**: Displays Bluetooth address, VID / PID, HID version, hardware model, firmware/hardware revisions, audio format, and standard GATT battery level (returns to Not Read when disconnected).
- **Configurable action feedback HUD**: Disable all action toast notifications or hide only success notifications while still executing every action and recording diagnostics.
- **8-step Setup Wizard & driver helper**: Covers VB-CABLE readiness checks and guided installation, Bluetooth scanning/pairing, button testing, microphone level testing, voice tool setup, and live transcription verification.
- **Local core processing & privacy-first**: Voice decoding and button handling run locally with zero telemetry or analytics SDKs and never save audio recordings or transcript history (network requests are limited to optional HTTPS update checks and user-initiated VB-CABLE driver downloads; diagnostic logs stay local unless you explicitly copy and share them).

---

## Quick Start

1. **Download and extract everything**: Check **System type** in Settings → System → About. Choose `_x64.zip` for Windows 10/11 on x64 or `_arm64.zip` for Windows 11 on ARM. An emulated x64 installation stays on x64 during updates. Switch to ARM64 by downloading the native build manually. Download the matching ZIP from the [website downloads page](https://remote.zfdang.com/downloads/index.en.html#platform-windows) or [GitHub Releases](https://github.com/zfdang/remote-buddy-windows/releases/latest) (self-contained single-file portable build on .NET 10 LTS—no separate runtime install needed) and extract **all files** into a permanent folder (e.g., `D:\Tools\RemoteBuddy`). When launch-at-startup is enabled while running as Administrator, Remote Buddy registers a Windows Task Scheduler logon task so it starts elevated without UAC prompts; to prevent non-admin processes under the same account from replacing the executable, placing it in an administrator-controlled folder (such as `C:\Program Files\RemoteBuddy` copied with admin privileges) is recommended.
2. **Run Remote Buddy as Administrator**: Launch `RemoteBuddy.App.exe` as Administrator (Administrator mode is required for full functionality; normal operation cannot be guaranteed in standard user mode).
   > **About administrator privileges and button handling**
   >
   > Running as Administrator is required for Remote Buddy to operate in full:
   > - Remote Buddy automatically loads Frida Gadget into the Windows driver host process `WUDFHost.exe` to read remote button reports per device, **zeroes every report and forwards the raw bytes only to the app**, which owns all output (the hook never emits keys to Windows; physical PC keyboards are unaffected);
   > - Checks the USB/IP driver at startup, installs it if needed and connects the keyboard. Check its status or retry in Permissions & Drivers.
   > - Crosses Windows **UIPI** boundaries so shortcuts work reliably in elevated terminals or admin windows;
   > - Enables in-app VB-CABLE driver installation and Bluetooth adapter restarts during troubleshooting.
3. **Install VB-CABLE virtual microphone and reboot Windows**: On Step 2 of the Setup Wizard or under **Permissions & Drivers**, click **Install VB-CABLE** (downloads checksum-verified `VBCABLE_Driver_Pack46.zip` from the project mirror with VB-Audio fallback), choose `Install Driver` in the installer, and **restart your PC**.
   > If your PC speakers become silent after installing VB-CABLE, click the taskbar volume icon and switch the Windows default **playback output device** back from `CABLE Input` to your speakers or headphones.
4. **Pair in Windows and click Connect inside Remote Buddy**: Pair your remote in Windows Bluetooth Settings first (or scan in the wizard), then **click Connect on that device** in the wizard or on the **Devices** page to establish the ATVV voice service.
5. **Select microphone & verify transcription**: Try your voice tool's **Auto Detect** / automatic microphone option first, or manually pick `CABLE Output (VB-Audio Virtual Cable)`. Match the voice shortcut in both apps and dictate a test phrase in the verification step.

For troubleshooting (pairing issues, IME configuration, button capture details), see the **[Windows Installation & Usage Guide (FAQ)](https://remote.zfdang.com/faq_en.html#windows-guide)**.

---

## Supported Remotes & Windows Validation Scope

| Model | Ordinary Button Capture on Windows | Voice & Hardware Verification Status |
| :--- | :--- | :--- |
| **Google Chromecast Remote (G9N9N)** | `WUDFHost.exe` driver-host hook claims HOGP reports by MAC, zeroes them, and forwards raw bytes to the app for model-specific decoding | ATVV (Smart Toggle hands-free default, 5-minute auto-stop configurable from General). Verified on Windows 11 for voice and ordinary buttons |
| **Xiaomi Bluetooth Remote 2 Pro (`RC003`)** | `WUDFHost.exe` driver-host hook takes over D-pad, OK, Home, Back, Volume+/-, and voice F5 (without affecting physical PC keyboards) | ATVV (Hold-to-talk; firmware limits each session to ~60s). Verified on Windows 11 for voice and ordinary buttons |
| **G10S Pro BT (`G10_REMOTE`)** | Power is intercepted and defaults to Disabled (prevents accidental sleep; can be remapped to Sleep or other actions); OK tap sends Enter and hold sends `Ctrl+Enter`. Windows handles air-mouse input, with OK acting as a left click when the air mouse is on. | ATVV (Tap-to-toggle hands-free). Verified on Windows 11 for setup wizard and ordinary buttons |
| **Xiaomi Bluetooth Remote 2 (`RC001`)** | Shares the Xiaomi handler path; specific key reports pending independent validation | ATVV. Windows hardware acceptance pending |
| **Google TV Streamer Remote (`GY3LE`)** | Includes model detection and hook decoding paths; full coverage pending independent validation | ATVV compatible. Windows hardware acceptance pending |
| **T1 Air-Mouse & Keyboard Voice Remote (`T1-Remote`)** | Includes `T1RemoteProtocol` decoding and hook capture paths; air mouse stays OS-owned | ATVV (Tap-to-toggle hands-free). Windows hardware acceptance pending |

Multi-remote coexistence with Xiaomi `RC003`, Google `G9N9N`, and `G10S Pro BT` connected under the same WUDFHost has been verified on Windows 11: ordinary buttons follow each remote's independent mapping while the voice channel operates on a first-come occupancy rule. See [Windows Remote Input Implementation](docs/windows-remote-input.md) (Chinese) for detailed logs and troubleshooting order.

---

## Supported Input Methods & Voice Tools

> If your voice tool supports automatic microphone selection, try it first so your regular PC/headset microphone continues working with keyboard shortcuts. If remote audio isn't picked up in auto mode, manually choose **`CABLE Output (VB-Audio Virtual Cable)`**. Always run Remote Buddy as Administrator for full functionality, including button capture, elevated-window shortcuts, and the USB/IP virtual keyboard.

| Tool | Recommended Trigger & Default Shortcut | Integration Notes |
| :--- | :--- | :--- |
| **WeType (WeChat Input Method)** | Hold Shortcut · Default `Ctrl + F5` | Enable global voice shortcut and hold-to-talk in WeType's Voice Input settings |
| **Doubao Input Method / Desktop App** | Hold Shortcut · Default Right Alt (`RAlt`) | Set global voice trigger to Hold/Continuous mode in Doubao and match left/right modifier keys exactly (see [Doubao Hotkeys Guide](docs/doubao-voice-hotkeys.md), Chinese) |
| **Tencent Chatterfly** | Hold Shortcut · Default `Ctrl + Shift + V` | Enable global voice shortcuts in Chatterfly (`Settings → Voice Settings`) with matching hotkey (`LCtrl + LShift + V`). Chatterfly ignores `SendInput`; run Remote Buddy as Administrator for USB/IP virtual keyboard delivery |
| **Typeless** | Click Shortcut to Toggle · Preset `Ctrl + Alt + V` | Match Typeless's dictation shortcut to Remote Buddy |
| **Wispr Flow** | Hold Shortcut · Default `Ctrl + Win` | Configure shortcut and microphone in Flow (`Settings → General → Microphone`), then verify in the wizard |
| **Windows Voice Typing** | Click Shortcut to Toggle · `Win + H` | Built into Windows 10/11 (no third-party app required); set Windows default input device to `CABLE Output` when dictating with the remote |
| **Other Voice Tools** | Custom Shortcut | Works with any voice tool supporting global hotkeys—set trigger mode and shortcut, then verify transcription in the wizard |

Button mappings also support **per-application overrides**: choose an installed desktop or Microsoft Store app (or browse for an `.exe`) in the **App Scope** bar to assign app-specific single-click, double-click, and long-press actions while leaving other apps on Global mappings.

New G9N9N and GY3LE remotes get app profiles for detected Chrome and Edge installations. Up and Down scroll, Left and Right pass through arrow keys, and OK passes through Space. Tap YouTube or Netflix for the previous or next tab. Hold YouTube to refresh or Netflix to close the current tab. Select the browser in **Button Mapping** to edit or remove the profile. Existing remotes keep their mappings.

In **Integration**, save up to five wizard-verified voice integration modes. Use the pencil beside a mode or rename it on the final wizard screen. Clear the name to restore “Tool · Shortcut”. Mode shortcuts below the list show the scope, gesture and target for the selected remote. In **Button Mapping → Voice Control**, assign a button to cycle through modes or choose **Switch to a Specific Voice Mode**. Pick an existing mode under **Target mode** and click **Apply**. Removing a mode shifts later positions up. A missing position leaves the active mode unchanged. Changes requested during recording take effect when recording ends. The selection persists across launches.

**Direct Key Passthrough is limited to five buttons: `Up / Down / Left / Right / Ok`**, matching the macOS implementation. The hook always zeroes reports and never emits keys; for passthrough buttons the app sends `KeyDown`/`KeyUp` with repeat using a configurable virtual key code (Ok defaults to `Space`) and does not run a mapping. Other buttons cannot be set to passthrough, and there is no "Restore Passthrough" action; "Clear Action" applies only to Double Click / Long Press. The common-phrase panel can therefore use every button. See [Input & Hotkey Specification](docs/input-and-hotkeys.md) (Chinese) for details.

---

## Architecture & Tech Stack

```text
Ordinary buttons → `WUDFHost.exe` single Gadget hook (MAC-matched, always zeroed & forwarded)
                 → App decodes by model and routes by Bluetooth address
                 → Five passthrough buttons emit configured KeyDown/KeyUp; others run mappings (USB/IP preferred for shortcuts)
Voice button     → BLE GATT ATVV control notifications   → Voice session lock          → USB/IP virtual keyboard
Microphone audio → ATVV audio notifications              → Pure C# IMA ADPCM decoder   → WASAPI Render → VB-CABLE Virtual Mic → Input tool
```

| Layer | Implementation |
| :--- | :--- |
| **Runtime & Language** | **.NET 10 LTS** (C# 13) |
| **Desktop UI** | **WPF** + [WPF-UI](https://github.com/lepoco/wpfui), distributed as a self-contained single-file portable `.zip` |
| **Bluetooth** | Native Windows 10/11 WinRT BLE API (`Windows.Devices.Bluetooth`) |
| **Audio Decoding & Output** | Pure C# IMA ADPCM decoder (with `AUDIO_SYNC` alignment) + [NAudio](https://github.com/naudio/NAudio) WASAPI Render stream |
| **Virtual Microphone** | [VB-CABLE](https://vb-audio.com/Cable/) (WHQL-signed virtual audio cable; downloaded and checksum-verified on demand—not redistributed) |
| **Input Interception & Injection** | `WUDFHost.exe` + Frida Gadget single-Gadget multi-device MAC-matched tap (zeroes all target reports), `HIDMaestro` / `usbip-win2` USB/IP virtual keyboard for voice and mapped shortcuts, with Win32 `SendInput` fallback for supported non-voice actions |

---

## Documentation (`docs/`, Chinese)

- [Windows Remote Input Implementation](docs/windows-remote-input.md) · Hook report paths, model-specific decoding, and multi-remote concurrency rules
- [G9N9N Compatibility & Diagnostic Logs](docs/g9n9n-compatibility.md) · Report formats across hardware batches, historical captures, and current Hook log checks
- Both local runtime logs and **Copy Diagnostics** retain device/software versions, remote button/HID/ATT reports, shortcuts, stack traces, paths, and error context, while excluding audio waveforms, transcripts, typed text, and clipboard contents at collection time.
- [Windows BLE Input Layers](docs/windows-ble-input-layers.md) · Signal visibility across Bluetooth core, UMDF Hook, WinRT GATT, and Raw Input
- [Frida Gadget Driver-Host HID Interception Design](docs/frida-gadget-hid-tap-design.md) · Single-Gadget multi-device reuse, full-zeroing HOGP / `UMDF_COPY_IOCTL` policy, and passthrough semantics
- [Windows Native Keyboard Interception Options](docs/windows-keyboard-interception-options.md) · Evaluates user-mode hooks, kernel keyboard filter drivers (Interception / custom KMDF), and UMDF injection tradeoffs
- [Doubao Voice Hotkeys & USB/IP Virtual Keyboard](docs/doubao-voice-hotkeys.md) · Explains `LLKHF_INJECTED` filtering, USB/IP keyboard path, and acceptance checks
- [Virtual Audio & Driver Integration](docs/virtual-audio-and-driver.md) · Windows DSE constraints, VB-CABLE detection states, and WASAPI streaming design
- [Input Listening & Hotkey Injection Spec](docs/input-and-hotkeys.md) · Five-button passthrough, Pre-roll / Drain timing guarantees, and UIPI notes
- [Xiaomi RC003 Buttons & Windows Reports](docs/xiaomi-rc003-buttons.md) · Keyboard usages (including `0xF1`/`0x80`/`0x81`) and default mappings
- [G9N9N Buttons & Windows Reports](docs/g9n9n-buttons.md) · HID indices, Consumer Usages, Smart Toggle behavior, and default mappings
- [G10S Pro BT Buttons & Windows Reports](docs/g10s-pro-bt-buttons.md) · HID collections, Report 1/2/3 mappings, and full Hook interception
- [ATVV Protocol Reference](docs/device-protocols.md) · [Software Architecture](docs/architecture.md)

---

## Dependencies, References & Acknowledgements

### Dependencies & Runtime Components

| Component | Version | License | Role & Distribution |
| :--- | :--- | :--- | :--- |
| **[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)** | `8.4.0` | MIT | MVVM source generators and command infrastructure |
| **[WPF-UI](https://github.com/lepoco/wpfui)** | `4.0.3` | MIT | Fluent-styled WPF controls and theming |
| **[NAudio](https://github.com/naudio/NAudio)** (`NAudio.Wasapi` / `NAudio.Core`) | `22.0.0` / `2.2.1` | MIT | WASAPI virtual audio enumeration, auditing, and low-latency streaming |
| **[Frida Gadget](https://github.com/frida/frida/releases/tag/17.15.3)** | `17.15.3` | wxWindows Library Licence | Downloaded from the official release at build time and SHA-256 verified; shipped as `RemoteBuddyHidTap.dll` to hook HID reports inside `WUDFHost.exe` |
| **[HIDMaestro](https://github.com/hifihedgehog/HIDMaestro/releases/tag/v2.3.0)** | `2.3.0` | MIT | Automatically downloaded and SHA-256 verified at build time to expose a hardware-level USB/IP virtual keyboard |
| **[usbip-win2](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1)** | `0.9.8.1` | BSD-2-Clause | Microsoft-signed Windows USB/IP host controller driver paired with HIDMaestro |
| **[VB-CABLE Virtual Audio Device](https://vb-audio.com/Cable/)** | Pack 46 | Donationware (VB-Audio Software) | WHQL-certified virtual audio driver; **not bundled or redistributed** in this repo or release archives—installed separately by the user under VB-Audio's license |

Full third-party copyright notices, license texts, and source archive links are listed in **[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)**.

### References & Acknowledgements

This Windows port draws on lessons and designs from:

1. **[remote-buddy (macOS)](https://github.com/zfdang/remote-buddy)**: The original macOS project defining the ATVV state machine, anti-clipping audio buffering, guided onboarding, and product UI;
2. **[MoteDeck](https://github.com/HZDavy/MoteDeck)**: Inspired exploration of Windows Bluetooth remote system interaction and button remapping;
3. **[windows-remote-mic-app](https://github.com/BenjmSek/windows-remote-mic-app)**: Valuable reference for Windows BthPort ETW Event 402 capture, HID GATT analysis, and Doubao hotkey injection;
4. **[10RemoteHub](https://github.com/yizhixiaoheigou/10RemoteHub)**: Informed our comparison and trade-offs around zero-injection designs with privileged helper services over `127.0.0.1`, external Bluetooth dongle WinUSB access, and `WinUHid` / VB-CABLE installation handling on Windows.
5. **[RcHarness](https://github.com/tokenzz-vip/RcHarness)** provided design references for sharing button profiles across apps, combining actions, and showing shortcuts without taking keyboard focus.

---

## Building & Testing from Source

Development requires **Windows 10 / 11** and **.NET 10 SDK `10.0.404`** as pinned in `global.json` (building `RemoteBuddy.Platform.Windows` automatically downloads and SHA-256 verifies `HIDMaestro-v2.3.0.zip`):

```powershell
# Restore, build, and run all unit tests
dotnet test RemoteBuddy.sln -c Release

# Or use the helper scripts
.\scripts\build.ps1
.\scripts\test.ps1
```

Update checks use the official website manifest as the authoritative source, falling back to this repository's public GitHub Release only when the website manifest is unavailable. When the release provides a verifiable download URL, SHA-256, and ECDSA update signature, **Update Now** on the About page downloads from the official website mirror first and automatically falls back to the matching GitHub Release if the website download or verification fails; after verification it gracefully exits, replaces `RemoteBuddy.App.exe` and `RemoteBuddyHidTap.dll`, and relaunches with the original arguments. A directory requiring administrator write access triggers a single UAC prompt, while verification or replacement failures roll back to the previous files and offer manual download. Release workflows publish separate portable ZIPs for `win-x64` and `win-arm64` via `dotnet publish -c Release -r <rid> --self-contained true -p:PublishSingleFile=true` alongside a matching `_source.zip` (covering app source, HIDMaestro SDK, and `usbip-win2` driver submodules) and a manifest recording commit, source, and binary SHA-256 digests. After publication, the final step of the Windows release workflow dispatches `static.yml` (Deploy static content to Pages) in `zfdang/remote-buddy` via `workflow_dispatch` to mirror the latest Windows package and `windows-latest.json` to the official website. Maintainers must configure the `TOKEN_TO_CALL_REMOTE_BUDDY` Actions secret in this repository, scoped to `zfdang/remote-buddy` with Actions write permission; if unset the workflow warns and skips the website refresh, while a failed dispatch fails the job.

Release executables are not Authenticode-signed. To prevent tampering during in-app updates, the release workflow signs each release ZIP and its embedded `RemoteBuddy.App.exe` and `RemoteBuddyHidTap.dll` digests with an ECDSA P-256 key (`Remote_Buddy_Windows_<tag>_<arch>.sig.json`) and embeds the pinned public key at build time; in-app self-update enforces signature verification during both download and elevated replacement. Maintainers must configure the `WINDOWS_UPDATE_SIGNING_PRIVATE_KEY` secret and `WINDOWS_UPDATE_SIGNING_PUBLIC_KEY` variable in this repository (and the matching `WINDOWS_UPDATE_SIGNING_PUBLIC_KEY` variable in `zfdang/remote-buddy` for website mirroring).

---

When upgrading the .NET SDK, if the Windows Desktop runtime version changes, add the corresponding upstream WPF `THIRD-PARTY-NOTICES.TXT` under `licenses/dotnet-wpf/<runtime-version>/` and update `THIRD_PARTY_NOTICES.md`.

To lock future release tags and assets, maintainers can enable **Enable release immutability** in GitHub repository **Settings → General → Releases** ([GitHub documentation](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes)).

## License

Licensed under **[GPL-3.0-only](LICENSE)**.
