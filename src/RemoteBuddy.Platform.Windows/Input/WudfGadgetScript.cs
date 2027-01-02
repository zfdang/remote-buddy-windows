// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Builds the Frida Gadget configuration file and JavaScript hook script loaded inside WUDFHost.exe.
/// Managed HID reports from configured target remotes are zeroed in place and forwarded to the app,
/// while built-in non-managed report classes stay untouched for native Windows handling.
/// Paths: UMDF_COPY_IOCTL (0x80018483) and/or HogpGattAdapter::OnReportValueChanged (built-in DLL layouts).
/// </summary>
public static class WudfGadgetScript
{
    public const int InterceptProtocolVersion = 2;
    public const uint UmdfCopyIoctl = 0x80018483;
    public const int MaxInterceptLeaseMs = 5000;
    public const int ConfigPollIntervalMs = 1000;
    public const string ScriptBuildId = "rb-wudf-tap-10";

    public static string BuildConfigJson(int port, string sessionToken, long reloadNonce = 0)
    {
        var config = new
        {
            interaction = new
            {
                type = "script",
                path = FridaGadgetAssets.ScriptFileName,
                parameters = new
                {
                    host = "127.0.0.1",
                    port,
                    token = sessionToken,
                    reload_nonce = reloadNonce
                },
                on_change = "reload"
            },
            runtime = "qjs",
            teardown = "minimal"
        };

        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    public static string BuildScriptSource(int port = -1, string sessionToken = "", long reloadNonce = 0, string configPath = "") => ScriptTemplate
        .Replace("__INTERCEPT_PROTOCOL__", InterceptProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__SCRIPT_BUILD_ID__", ScriptBuildId)
        .Replace("__MAX_INTERCEPT_LEASE_MS__", MaxInterceptLeaseMs.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__UMDF_COPY_IOCTL__", $"0x{UmdfCopyIoctl:X8}")
        .Replace("__SCRIPT_PORT__", port.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__SCRIPT_TOKEN__", JsonSerializer.Serialize(sessionToken ?? string.Empty))
        .Replace("__RELOAD_NONCE__", reloadNonce.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__CONFIG_POLL_INTERVAL_MS__", ConfigPollIntervalMs.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__GADGET_DLL_NAME__", JsonSerializer.Serialize(FridaGadgetAssets.DllFileName))
        .Replace("__GADGET_CONFIG_NAME__", JsonSerializer.Serialize(FridaGadgetAssets.ConfigFileName))
        .Replace("__SCRIPT_CONFIG_PATH__", JsonSerializer.Serialize(configPath ?? string.Empty));

    private const string ScriptTemplate = """
        // Unique per staged script so Gadget on_change=reload sees a fresh file on recovery.
        const RELOAD_NONCE = __RELOAD_NONCE__;
        const UMDF_COPY_IOCTL = __UMDF_COPY_IOCTL__;
        const EXPECTED_KBD_LENGTH = 9;
        const EXPECTED_CONSUMER_LENGTH = 3;
        const MAX_COPY_REPORT_LENGTH = 64;
        const INTERCEPT_PROTOCOL = __INTERCEPT_PROTOCOL__;
        const SCRIPT_BUILD_ID = "__SCRIPT_BUILD_ID__";
        const HEARTBEAT_INTERVAL_MS = 5000;
        const HOGP_STALL_DETECT_MS = 45000;
        const RECONNECT_DELAY_MS = 1000;
        const MAX_INTERCEPT_LEASE_MS = __MAX_INTERCEPT_LEASE_MS__;
        const SCRIPT_PORT = __SCRIPT_PORT__;
        const SCRIPT_TOKEN = __SCRIPT_TOKEN__;
        const CONFIG_POLL_INTERVAL_MS = __CONFIG_POLL_INTERVAL_MS__;
        const GADGET_DLL_NAME = __GADGET_DLL_NAME__;
        const GADGET_CONFIG_NAME = __GADGET_CONFIG_NAME__;
        const SCRIPT_CONFIG_PATH = __SCRIPT_CONFIG_PATH__;

        let host = "127.0.0.1";
        let port = 0;
        let authToken = "";
        let activeReloadNonce = RELOAD_NONCE;
        let activeConfigSignature = "";
        let disabledSignature = "";
        let pendingConnectSource = "init";
        let cachedConfigPath = null;
        let lastConfigPollError = "";
        const MAX_PENDING_WRITES = 256;
        let output = null;
        let input = null;
        let writeChain = Promise.resolve();
        let pendingWrites = 0;
        let reconnectTimer = null;
        let socketConnection = null;
        let connecting = false;
        let disposed = false;
        let disabledByHost = false;
        let hookInstalled = false;
        let hogpHookState = "idle";
        let hogpInterceptor = null;
        let hogpTargetMacs = new Map();
        let hogpAddressOffset = 0;
        let interceptLeaseDeadline = 0;
        let interceptionReady = false;
        let boundCopyHandles = new Map();
        let pendingCopyCandidates = new Map();
        let copyHandleEpoch = 0;
        let lastHookError = "";
        let targets = new Map();
        let exclusiveFallbackKey = null;
        let sourceApi = null;
        let sourceEntryInfo = {};
        let sourceEntryStatus = "not_checked";
        const sourceFrames = new Map();
        const sourceHandles = new Map();
        const sourceCallsites = new Map();
        const sourceVtables = new Map();
        let copyHealth = { ioctl_calls: 0, layout_matches: 0, intercepted_reports: 0, non_managed_reports: 0, copy_failures: 0, last_ntstatus: 0 };
        let hogpDiag = { calls: 0, mac_matches: 0, mac_mismatches: 0, buffer_failures: 0, reports_emitted: 0, non_managed_reports: 0, first_mac: "", first_raw: "", first_error: "" };
        let hogpInstallKey = "";
        let lastHogpEnableMs = 0;
        let lastTargetHogpMatchMs = 0;
        let lastHogpStallReportMs = 0;
        let lastTargetCopyMs = 0;

        function asciiBytes(text) {
          const result = [];
          for (let i = 0; i < text.length; i++) result.push(text.charCodeAt(i) & 0xff);
          return result;
        }

        function bytesToHex(bytes) {
          let out = "";
          for (let i = 0; i < bytes.length; i++) out += bytes[i].toString(16).padStart(2, "0");
          return out;
        }

        function hex(pointer, length) {
          if (pointer.isNull() || length <= 0) return "";
          return bytesToHex(new Uint8Array(pointer.readByteArray(length)));
        }

        function shouldPreserveReportId(bytes, len) {
          return (len === EXPECTED_KBD_LENGTH && bytes[0] === 0x01) ||
            ((len === EXPECTED_CONSUMER_LENGTH || len === 5) && bytes[0] === 0x02) ||
            (len === 2 && bytes[0] === 0x03);
        }

        function classifyKeyboardNonManaged(bytes, len, target) {
          if (target.observeOnly || target.managedKeyboardUsages.length === 0) return false;
          let keysOffset = -1;
          if (len === EXPECTED_KBD_LENGTH && bytes[0] === 0x01) {
            keysOffset = 3;
          } else if (len === 8) {
            keysOffset = 2;
          } else {
            return false;
          }
          // Track managed usages individually: a release frame can still carry non-managed
          // keys (e.g. OK held while Menu is released). That frame must stay managed so the
          // app sees the release instead of leaking it to Windows.
          const currentManaged = new Set();
          for (let i = keysOffset; i < keysOffset + 6; i++) {
            const u = bytes[i];
            if (u !== 0 && target.managedKeyboardUsages.includes(u)) currentManaged.add(u);
          }
          if (currentManaged.size > 0) {
            target.managedKbdHeldUsages = currentManaged;
            return false;
          }
          if (target.managedKbdHeldUsages.size > 0) {
            target.managedKbdHeldUsages = new Set();
            return false;
          }
          return true;
        }

        function textFromBytes(data) {
          const bytes = new Uint8Array(data);
          let out = "";
          for (let i = 0; i < bytes.length; i++) out += String.fromCharCode(bytes[i]);
          return out;
        }

        function insideModule(module, address, size = 1) {
          return address.compare(module.base) >= 0 && address.add(size).compare(module.base.add(module.size)) <= 0;
        }

        function initializeSourceApi() {
          if (Process.arch !== "x64") return;
          try {
            const kernel = Process.getModuleByName("kernel32.dll");
            const getSystemDirectory = new NativeFunction(kernel.getExportByName("GetSystemDirectoryW"), "uint", ["pointer", "uint"]);
            const directory = Memory.alloc(65536);
            const count = getSystemDirectory(directory, 32768);
            if (!count || count >= 32768) return;
            const prefix = directory.readUtf16String(count) + "\\";
            const registry = Module.load(prefix + "advapi32.dll");
            const crypto = Module.load(prefix + "bcrypt.dll");
            const api = {
              query: new NativeFunction(registry.getExportByName("RegQueryValueExW"), "long", ["pointer", "pointer", "pointer", "pointer", "pointer", "pointer"]),
              lookup: new NativeFunction(Process.getModuleByName("ntdll.dll").getExportByName("RtlLookupFunctionEntry"), "pointer", ["pointer", "pointer", "pointer"]),
              hash: new NativeFunction(crypto.getExportByName("BCryptHash"), "int", ["pointer", "pointer", "uint", "pointer", "uint", "pointer", "uint"]),
              closeAlgorithm: new NativeFunction(crypto.getExportByName("BCryptCloseAlgorithmProvider"), "int", ["pointer", "uint"]),
              containerName: Memory.allocUtf16String("ContainerID"),
              algorithm: ptr(0)
            };
            const openAlg = new NativeFunction(crypto.getExportByName("BCryptOpenAlgorithmProvider"), "int", ["pointer", "pointer", "pointer", "uint"]);
            const algOut = Memory.alloc(Process.pointerSize);
            if (openAlg(algOut, Memory.allocUtf16String("SHA256"), ptr(0), 0) !== 0) return;
            api.algorithm = algOut.readPointer();
            sourceApi = api;
          } catch (_err) {
            sourceApi = null;
          }
        }

        function containerSourceKey(keyHandle) {
          if (sourceApi === null || keyHandle.isNull()) return null;
          const type = Memory.alloc(4);
          const size = Memory.alloc(4);
          const value = Memory.alloc(256);
          size.writeU32(256);
          const status = sourceApi.query(keyHandle, sourceApi.containerName, ptr(0), type, value, size);
          if (status !== 0 || type.readU32() !== 1) return null;
          const byteLen = size.readU32();
          if (byteLen !== 74 && byteLen !== 78) return null;
          const charCount = byteLen / 2;
          if (value.add((charCount - 1) * 2).readU16() !== 0) return null;
          const text = value.readUtf16String(charCount - 1);
          if (!/^(?:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|\{[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\})$/i.test(text)) return null;
          const canonical = text.replace(/[{}-]/g, "");
          if (/^0{31}[01]$/.test(canonical)) return null;
          const bytes = asciiBytes("RemoteBuddy physical remote v1\0").concat(canonical.match(/../g).map(x => parseInt(x, 16)));
          const data = Memory.alloc(bytes.length);
          const digest = Memory.alloc(32);
          data.writeByteArray(bytes);
          return sourceApi.hash(sourceApi.algorithm, ptr(0), 0, data, bytes.length, digest, 32) === 0 ? hex(digest, 32) : null;
        }

        function instanceSourceKey(keyHandle) {
          if (sourceApi === null || keyHandle.isNull()) return null;
          try {
            const query = new NativeFunction(Process.getModuleByName("ntdll.dll").getExportByName("NtQueryKey"),
              "int", ["pointer", "int", "pointer", "uint", "pointer"]);
            const buffer = Memory.alloc(8192);
            const needed = Memory.alloc(4);
            if (query(keyHandle, 3, buffer, 8192, needed) !== 0) return null;
            const length = buffer.readU32();
            if (length === 0 || length > 8188 || length % 2 !== 0) return null;
            const name = buffer.add(4).readUtf16String(length / 2);
            if (name.length * 2 !== length) return null;
            const parts = name.split("\\");
            const lower = parts.map(v => v.toLowerCase());
            const idx = 5;
            if (lower.slice(0, 4).join("\\") !== "\\registry\\machine\\system" ||
                !/^(currentcontrolset|controlset[0-9]{3})$/.test(lower[4]) || lower[idx] !== "enum" ||
                parts.length < idx + 4) return null;
            const tail = lower.slice(idx + 4);
            if (tail.length > 1 || (tail.length === 1 && tail[0] !== "device parameters")) return null;
            if (tail.length === 0) return containerSourceKey(keyHandle);
            const registry = Process.getModuleByName("advapi32.dll");
            const open = new NativeFunction(registry.getExportByName("RegOpenKeyExW"), "long",
              ["pointer", "pointer", "uint", "uint", "pointer"]);
            const close = new NativeFunction(registry.getExportByName("RegCloseKey"), "long", ["pointer"]);
            const root = Memory.alloc(Process.pointerSize);
            if (open(ptr("0xffffffff80000002"), Memory.allocUtf16String(parts.slice(3, idx + 4).join("\\")), 0, 1, root) !== 0) return null;
            try { return containerSourceKey(root.readPointer()); }
            finally { close(root.readPointer()); }
          } catch (_err) {
            return null;
          }
        }

        function pointerLoad(instruction, register) {
          const ops = instruction.operands;
          if (instruction.mnemonic !== "mov" || ops.length !== 2 || ops[0].type !== "reg" ||
              ops[0].value !== register || ops[1].type !== "mem" || ops[1].size !== 8) return null;
          const mem = ops[1].value;
          if (mem.index || mem.segment || !Number.isInteger(mem.disp) || mem.disp <= 0 || mem.disp > 4096) return null;
          return mem;
        }

        function deviceStackLoad(module, returnAddress) {
          if (sourceApi === null || !insideModule(module, returnAddress)) return null;
          const cacheKey = returnAddress.toString();
          if (sourceCallsites.has(cacheKey)) return sourceCallsites.get(cacheKey);
          let result = null;
          try {
            const imageBase = Memory.alloc(8);
            const entry = sourceApi.lookup(returnAddress.sub(1), imageBase, ptr(0));
            if (entry.isNull() || !imageBase.readPointer().equals(module.base)) return null;
            let cursor = module.base.add(entry.readU32());
            const end = module.base.add(entry.add(4).readU32());
            if (!insideModule(module, cursor) || returnAddress.compare(end) > 0 || returnAddress.sub(cursor).toUInt32() > 8192) return null;
            let candidate = null;
            while (cursor.compare(returnAddress) < 0) {
              const instruction = Instruction.parse(cursor);
              const next = instruction.next;
              if (next.compare(returnAddress) > 0) break;
              const load = pointerLoad(instruction, "rcx");
              if (load && /^(rbx|rbp|rsi|rdi|r12|r13|r14|r15)$/.test(load.base)) {
                candidate = { base: load.base, disp: load.disp };
              } else if (instruction.mnemonic === "call" && next.equals(returnAddress)) {
                result = candidate;
              } else if (!/^(mov|lea|nop)$/.test(instruction.mnemonic) ||
                         (instruction.operands[0] && instruction.operands[0].type === "reg" &&
                          !/^(rax|eax|r8|r8d|r9|r9d|rdx|edx)$/.test(instruction.operands[0].value))) {
                candidate = null;
              }
              cursor = next;
            }
          } catch (_err) {
            result = null;
          }
          if (sourceCallsites.size < 64) sourceCallsites.set(cacheKey, result);
          return result;
        }

        function deviceStackInterface(module, queryInterface) {
          if (!insideModule(module, queryInterface) || sourceApi === null) return false;
          const imageBase = Memory.alloc(8);
          const entry = sourceApi.lookup(queryInterface, imageBase, ptr(0));
          if (entry.isNull() || !imageBase.readPointer().equals(module.base) ||
              !module.base.add(entry.readU32()).equals(queryInterface)) return false;
          const end = module.base.add(entry.add(4).readU32());
          if (!insideModule(module, end.sub(1)) || end.sub(queryInterface).toUInt32() > 512) return false;
          const iid = "7a2dfa5b66f7d34a959ed8fe0f0e83e1";
          let cursor = queryInterface, previous = null, low = false, high = false;
          while (cursor.compare(end) < 0) {
            const instruction = Instruction.parse(cursor), ops = instruction.operands;
            if (instruction.next.compare(end) > 0) return false;
            if (previous && /^(sub|cmp)$/.test(instruction.mnemonic) && ops.length === 2 &&
                ops[0].type === "reg" && ops[0].value === "rax" && ops[1].type === "mem" &&
                ops[1].size === 8 && ops[1].value.base === "rip") {
              const before = previous.operands;
              if (previous.mnemonic === "mov" && before.length === 2 && before[0].type === "reg" &&
                  before[0].value === "rax" && before[1].type === "mem" && before[1].size === 8 &&
                  before[1].value.base === "rdx" && !before[1].value.index) {
                const half = before[1].value.disp;
                const addr = instruction.next.add(ops[1].value.disp).sub(half);
                if ((half === 0 || half === 8) && insideModule(module, addr, 16) && hex(addr, 16) === iid) {
                  if (half === 0) low = true; else high = true;
                }
              }
            }
            previous = instruction;
            cursor = instruction.next;
          }
          return low && high;
        }

        function deviceRegistryKey(module, object) {
          const vtable = object.readPointer();
          if (!insideModule(module, vtable, 32 * 8)) return null;
          const cached = sourceVtables.get(vtable.toString());
          if (cached !== undefined) return object.add(cached).readPointer();
          if (!deviceStackInterface(module, vtable.readPointer())) return null;
          const getter = vtable.add(31 * 8).readPointer();
          if (!insideModule(module, getter, 16)) return null;
          const instruction = Instruction.parse(getter);
          const field = pointerLoad(instruction, "rax");
          if (field === null || field.base !== "rcx" || Instruction.parse(instruction.next).mnemonic !== "ret") return null;
          if (sourceVtables.size < 64) sourceVtables.set(vtable.toString(), field.disp);
          return object.add(field.disp).readPointer();
        }

        function resolveCopyDevice(context, returnAddress, handle) {
          try {
            const module = Process.findModuleByAddress(returnAddress);
            if (module === null || module.name.toLowerCase() !== "wudfhost.exe") return null;
            const load = deviceStackLoad(module, returnAddress);
            if (load === null) return null;
            const object = context[load.base];
            if (!object || object.isNull() || !object.add(load.disp).readPointer().equals(handle)) return null;
            const registryKey = deviceRegistryKey(module, object);
            if (registryKey === null || registryKey.isNull()) return null;
            const cached = sourceHandles.get(handle.toString());
            if (cached && cached.object.equals(object) && cached.registryKey.equals(registryKey)) return cached.key;
            const key = instanceSourceKey(registryKey);
            if (key !== null && sourceHandles.size < 64) sourceHandles.set(handle.toString(), { object, registryKey, key });
            return key;
          } catch (_err) {
            return null;
          }
        }

        function deviceIoControlEntry(module) {
          try {
            const base = module.base;
            if (!insideModule(module, base, 0x40) || base.readU16() !== 0x5A4D) return null;
            const peOffset = base.add(0x3C).readU32();
            if (peOffset < 0x40 || peOffset > module.size - 0x98) return null;
            const nt = base.add(peOffset);
            if (!insideModule(module, nt, 0x98) || nt.readU32() !== 0x00004550) return null;
            if (nt.add(0x18).readU16() !== 0x20B || nt.add(0x84).readU32() <= 1) return null;
            const importRva = nt.add(0x90).readU32();
            if (!importRva || !insideModule(module, base.add(importRva), 20)) return null;
            let desc = base.add(importRva);
            while (insideModule(module, desc, 20) && desc.add(16).readU32() !== 0) {
              const nameRva = desc.add(12).readU32();
              if (!nameRva || !insideModule(module, base.add(nameRva), 1)) break;
              const dllName = base.add(nameRva).readCString().toLowerCase();
              if (dllName === "kernel32.dll" || dllName === "kernelbase.dll" || dllName.startsWith("api-ms-win-core-io-")) {
                let oft = desc.readU32() || desc.add(16).readU32();
                let ft = desc.add(16).readU32();
                let slot = 0;
                while (insideModule(module, base.add(oft).add(slot * 8), 8) && insideModule(module, base.add(ft).add(slot * 8), 8)) {
                  const orig = base.add(oft).add(slot * 8).readU64();
                  if (orig.equals(0)) break;
                  if (orig.and(uint64("0x8000000000000000")).equals(0)) {
                    const nameAddr = base.add(orig.and(0x7fffffff).toNumber() + 2);
                    if (!insideModule(module, nameAddr, 1)) break;
                    const fnName = nameAddr.readCString();
                    if (fnName === "DeviceIoControl") {
                      const target = base.add(ft).add(slot * 8).readPointer();
                      for (const ownerName of ["kernel32.dll", "kernelbase.dll"]) {
                        const owner = Process.findModuleByName(ownerName);
                        if (!owner) continue;
                        const resolved = owner.findExportByName("DeviceIoControl");
                        if (resolved && target.equals(resolved)) { sourceEntryStatus = "verified"; return target; }
                        const exported = owner.enumerateExports().find(e => e.name === "DeviceIoControl" && e.type === "function");
                        if (exported && target.equals(exported.address)) { sourceEntryStatus = "verified"; return target; }
                      }
                      sourceEntryStatus = "export_mismatch";
                      return null;
                    }
                  }
                  slot++;
                }
              }
              desc = desc.add(20);
            }
            sourceEntryStatus = "import_not_found";
          } catch (_err) {
            sourceEntryStatus = "pe_parse_error";
          }
          return null;
        }

        function syncInterceptionReady() {
          let ready = false;
          boundCopyHandles.forEach(state => { if (state.interceptionReady) ready = true; });
          interceptionReady = ready;
        }

        function interceptionActive() {
          if (output === null || interceptLeaseDeadline === 0) return false;
          if (Date.now() < interceptLeaseDeadline) return true;
          interceptLeaseDeadline = 0;
          resetCopyOwnership();
          emit({ kind: "intercept_expired", protocol: INTERCEPT_PROTOCOL });
          return false;
        }

        function resetCopyOwnership() {
          boundCopyHandles.clear();
          pendingCopyCandidates.clear();
          copyHandleEpoch++;
          interceptionReady = false;
          sourceHandles.clear();
          targets.forEach(t => { t.managedKbdHeldUsages = new Set(); });
        }

        function copySource(args) {
          const frames = sourceFrames.get(Process.getCurrentThreadId());
          const frame = frames && frames[frames.length - 1];
          if (frame && frame.handle.equals(args[0]) && frame.metadata.equals(args[6]) &&
              frame.buffer.equals(args[8]) && frame.inputLength === args[7].toUInt32() &&
              frame.outputLength === args[9].toUInt32()) {
            if (frame.key !== null) {
              return targets.has(frame.key) ? { kind: "device", key: frame.key } : null;
            }
          }
          // Exclusive fallback is only safe when this single target owns the whole WUDFHost.
          if (exclusiveFallbackKey !== null && targets.has(exclusiveFallbackKey)) {
            return { kind: "exclusive", key: exclusiveFallbackKey };
          }
          return null;
        }

        function buildConfigSignature(targetHost, targetPort, targetToken, targetNonce) {
          if (!targetPort || targetPort <= 0) return "";
          return `${targetHost}:${targetPort}:${targetToken}:${targetNonce}`;
        }

        function resolveConfigPath() {
          if (cachedConfigPath !== null) return cachedConfigPath;
          if (typeof SCRIPT_CONFIG_PATH === "string" && SCRIPT_CONFIG_PATH.length > 0) {
            cachedConfigPath = SCRIPT_CONFIG_PATH;
            return cachedConfigPath;
          }
          try {
            const mod = Process.findModuleByName(GADGET_DLL_NAME);
            if (!mod || !mod.path) return null;
            const sep = Math.max(mod.path.lastIndexOf("\\"), mod.path.lastIndexOf("/"));
            if (sep < 0) return null;
            cachedConfigPath = mod.path.slice(0, sep + 1) + GADGET_CONFIG_NAME;
            return cachedConfigPath;
          } catch (err) {
            lastConfigPollError = "resolve_path:" + String(err && err.message || err);
            return null;
          }
        }

        function readRuntimeConfig() {
          if (typeof File === "undefined" || typeof File.readAllText !== "function") {
            lastConfigPollError = "file_api_unavailable";
            return null;
          }
          const configPath = resolveConfigPath();
          if (configPath === null) {
            if (!lastConfigPollError) lastConfigPollError = "config_path_unresolved";
            return null;
          }
          try {
            const parsed = JSON.parse(File.readAllText(configPath));
            lastConfigPollError = "";
            const params = parsed && parsed.interaction && parsed.interaction.parameters;
            if (!params || typeof params !== "object") return null;
            const nextHost = typeof params.host === "string" && params.host.length > 0 ? params.host : "127.0.0.1";
            if (nextHost !== "127.0.0.1") return null;
            const nextPort = Number(params.port);
            if (!Number.isInteger(nextPort) || nextPort < 0 || nextPort > 65535) return null;
            const nextToken = typeof params.token === "string" ? params.token : "";
            const rawNonce = params.reload_nonce === undefined ? 0 : Number(params.reload_nonce);
            const nextNonce = Number.isInteger(rawNonce) ? rawNonce : 0;
            return { host: nextHost, port: nextPort, token: nextToken, reloadNonce: nextNonce };
          } catch (err) {
            lastConfigPollError = String(err && err.message || err);
            return null;
          }
        }

        function pollRuntimeConfig() {
          if (disposed || output !== null) return;
          const next = readRuntimeConfig();
          if (next === null) return;
          const { host: nextHost, port: nextPort, token: nextToken, reloadNonce: nextNonce } = next;
          if (nextPort === 0) {
            port = 0;
            authToken = "";
            activeReloadNonce = nextNonce;
            activeConfigSignature = "";
            if (reconnectTimer !== null) {
              clearTimeout(reconnectTimer);
              reconnectTimer = null;
            }
            return;
          }
          const nextSig = buildConfigSignature(nextHost, nextPort, nextToken, nextNonce);
          if (nextSig === activeConfigSignature || nextSig === disabledSignature) return;
          host = nextHost;
          port = nextPort;
          authToken = nextToken;
          activeReloadNonce = nextNonce;
          activeConfigSignature = nextSig;
          disabledSignature = "";
          disabledByHost = false;
          pendingConnectSource = "config_poll";
          if (reconnectTimer !== null) {
            clearTimeout(reconnectTimer);
            reconnectTimer = null;
          }
          if (!connecting) {
            connectToHub();
          }
        }

        function scheduleReconnect() {
          if (disposed || disabledByHost || reconnectTimer !== null || !port) return;
          reconnectTimer = setTimeout(() => {
            reconnectTimer = null;
            connectToHub();
          }, RECONNECT_DELAY_MS);
        }

        function markDisconnected(currentOutput) {
          if (output !== currentOutput) return;
          const conn = socketConnection;
          socketConnection = null;
          output = null;
          input = null;
          writeChain = Promise.resolve();
          pendingWrites = 0;
          interceptLeaseDeadline = 0;
          resetCopyOwnership();
          if (conn !== null) conn.close().catch(() => {});
          pendingConnectSource = "reconnect";
          scheduleReconnect();
        }

        function emit(payload) {
          const currentOutput = output;
          if (currentOutput === null) {
            scheduleReconnect();
            return;
          }
          if (pendingWrites >= MAX_PENDING_WRITES) {
            markDisconnected(currentOutput);
            return;
          }
          const line = JSON.stringify(payload) + "\n";
          pendingWrites++;
          writeChain = writeChain
            .then(() => {
              if (output !== currentOutput) return;
              return currentOutput.writeAll(asciiBytes(line));
            })
            .catch(() => markDisconnected(currentOutput))
            .finally(() => {
              if (output === currentOutput && pendingWrites > 0) pendingWrites--;
            });
        }

        function ack(action, accepted, state, detail) {
          emit({ kind: "control_ack", action, accepted, state, detail: detail || "", protocol: INTERCEPT_PROTOCOL });
        }

        function refreshHogpTargetMacs(macMap) {
          hogpTargetMacs = new Map();
          if (macMap instanceof Map) {
            macMap.forEach((key, macHex) => {
              if (typeof macHex !== "string" || !/^[a-f0-9]{12}$/.test(macHex)) return;
              hogpTargetMacs.set(macHex, key);
              const reversed = macHex.match(/../g).reverse().join("");
              hogpTargetMacs.set(reversed, key);
            });
          }
        }

        function installHogpHook(layout, macMap) {
          const key = layout && typeof layout === "object"
            ? `${Number(layout.rva)}:${Number(layout.address_offset)}`
            : "disabled";
          if (hogpInterceptor !== null && hogpInstallKey === key) {
            // Never detach/reattach an active HOGP Interceptor in-place. Both repeated enable()
            // and stall-driven rebuilds were observed to permanently stop OnReportValueChanged
            // callbacks; recovery requires a full Gadget script reload from the app side.
            refreshHogpTargetMacs(macMap);
            hogpHookState = "ready";
            return;
          }
          if (hogpInterceptor !== null) {
            hogpInterceptor.detach();
            hogpInterceptor = null;
          }
          hogpInstallKey = key;
          if (!layout || typeof layout !== "object") {
            hogpHookState = "disabled";
            hogpTargetMacs.clear();
            return;
          }
          const rva = Number(layout.rva);
          const addrOffset = Number(layout.address_offset);
          if (!Number.isInteger(rva) || rva <= 0 || !Number.isInteger(addrOffset) || addrOffset < 0) {
            hogpHookState = "invalid_layout";
            hogpTargetMacs.clear();
            return;
          }
          const mod = Process.findModuleByName("microsoft.bluetooth.profiles.hidovergatt.dll");
          if (mod === null) {
            hogpHookState = "module_missing";
            hogpTargetMacs.clear();
            return;
          }
          refreshHogpTargetMacs(macMap);
          hogpAddressOffset = addrOffset;
          hogpDiag = { calls: 0, mac_matches: 0, mac_mismatches: 0, buffer_failures: 0, reports_emitted: 0, non_managed_reports: 0, first_mac: "", first_raw: "", first_error: "" };
          const callback = mod.base.add(rva);
          if (!insideModule(mod, callback)) {
            hogpHookState = "rva_out_of_bounds";
            hogpTargetMacs.clear();
            return;
          }
          const iidBytes = new Uint8Array([0xef, 0x0f, 0x5a, 0x90, 0x53, 0xbc, 0xdf, 0x11, 0x8c, 0x49, 0x00, 0x1e, 0x4f, 0xc6, 0x86, 0xda]);
          const iid = Memory.alloc(16);
          iid.writeByteArray(iidBytes);
          const hogpScratchByThread = new Map();
          const vmethodCache = new Map();

          function getHogpScratch() {
            const tid = Process.getCurrentThreadId();
            let scratch = hogpScratchByThread.get(tid);
            if (scratch === undefined) {
              if (hogpScratchByThread.size >= 64) {
                const oldestTid = hogpScratchByThread.keys().next().value;
                hogpScratchByThread.delete(oldestTid);
              }
              scratch = Memory.alloc(32);
              hogpScratchByThread.set(tid, scratch);
            }
            return scratch;
          }

          function vmethod(obj, slot, ret, argTypes) {
            const vtable = obj.readPointer();
            const cacheKey = `${vtable}:${slot}`;
            let fn = vmethodCache.get(cacheKey);
            if (fn === undefined) {
              fn = new NativeFunction(vtable.add(slot * Process.pointerSize).readPointer(), ret, argTypes);
              if (vmethodCache.size < 64) vmethodCache.set(cacheKey, fn);
            }
            return fn;
          }

          function processHogpBuffer(buf, target) {
            let access = ptr(0);
            try {
              if (buf.isNull()) {
                if (hogpDiag.first_error === "") hogpDiag.first_error = "null_buffer";
                return null;
              }
              const hogpScratch = getHogpScratch();
              const lenOut = hogpScratch;
              const lenHr = vmethod(buf, 7, "int", ["pointer", "pointer"])(buf, lenOut);
              if (lenHr !== 0) {
                if (hogpDiag.first_error === "") hogpDiag.first_error = "get_length_hr=0x" + (lenHr >>> 0).toString(16);
                return null;
              }
              const len = lenOut.readU32();
              if (len === 0 || len > 64) {
                if (hogpDiag.first_error === "") hogpDiag.first_error = "invalid_len=" + len;
                return null;
              }
              const accessOut = hogpScratch.add(8);
              const qiHr = vmethod(buf, 0, "int", ["pointer", "pointer", "pointer"])(buf, iid, accessOut);
              if (qiHr !== 0) {
                if (hogpDiag.first_error === "") hogpDiag.first_error = "qi_byte_access_hr=0x" + (qiHr >>> 0).toString(16);
                return null;
              }
              access = accessOut.readPointer();
              if (access.isNull()) {
                if (hogpDiag.first_error === "") hogpDiag.first_error = "null_byte_access";
                return null;
              }
              const dataOut = hogpScratch.add(16);
              const byteHr = vmethod(access, 3, "int", ["pointer", "pointer"])(access, dataOut);
              if (byteHr !== 0) {
                if (hogpDiag.first_error === "") hogpDiag.first_error = "get_buffer_hr=0x" + (byteHr >>> 0).toString(16);
                return null;
              }
              const dataPtr = dataOut.readPointer();
              if (dataPtr.isNull()) {
                if (hogpDiag.first_error === "") hogpDiag.first_error = "null_buffer_data";
                return null;
              }
              const bytes = new Uint8Array(dataPtr.readByteArray(len));
              // Managed HID input from a configured target remote is zeroed in WUDFHost and
              // replayed by the app through its default/configured mappings. Report classes
              // declared as non-managed by the device definition pass through untouched.
              // Probe capture uses observeOnly=true to inspect reports without swallowing input.
              const nonManaged = !target.observeOnly && (
                (target.nonManagedHogpLengths.includes(len) &&
                  !target.nonManagedHogpExcludedFirstBytes.includes(bytes[0])) ||
                classifyKeyboardNonManaged(bytes, len, target)
              );
              const intercepted = !target.observeOnly && !nonManaged;
              if (intercepted) {
                const zeroed = new Uint8Array(len);
                if (shouldPreserveReportId(bytes, len)) zeroed[0] = bytes[0];
                dataPtr.writeByteArray(zeroed);
              }

              return { bytes, intercepted, non_managed: nonManaged };
            } finally {
              if (!access.isNull()) vmethod(access, 2, "uint32", ["pointer"])(access);
            }
          }

          hogpInterceptor = Interceptor.attach(callback, {
            onEnter(args) {
              try {
                hogpDiag.calls++;
                if (!interceptionActive()) return;
                const adapter = args[0];
                if (adapter.isNull()) return;
                const mac = hex(adapter.add(hogpAddressOffset), 6);
                if (hogpDiag.first_mac === "") hogpDiag.first_mac = mac;
                const sourceKey = hogpTargetMacs.get(mac);
                const target = sourceKey ? targets.get(sourceKey) : null;
                if (!target) {
                  hogpDiag.mac_mismatches++;
                  return;
                }
                hogpDiag.mac_matches++;
                if (!target.observeOnly) target.hogpActive = true;
                lastTargetHogpMatchMs = Date.now();
                lastHogpStallReportMs = 0;
                const processed = processHogpBuffer(args[2], target);
                if (processed === null) {
                  hogpDiag.buffer_failures++;
                  return;
                }
                const { bytes, intercepted, non_managed: nonManaged } = processed;
                if (nonManaged) {
                  hogpDiag.non_managed_reports++;
                  return;
                }
                const hexStr = bytesToHex(bytes);
                hogpDiag.reports_emitted++;
                if (hogpDiag.first_raw === "") hogpDiag.first_raw = hexStr;
                emit({ kind: "hogp_report", raw: hexStr, len: bytes.length, intercepted, non_managed: nonManaged, source_key: sourceKey, mac });
              } catch (err) {
                hogpDiag.buffer_failures++;
                if (hogpDiag.first_error === "") hogpDiag.first_error = String(err);
                emit({ kind: "error", code: "hogp_callback_exception" });
              }
            }
          });
          hogpHookState = "ready";
        }

        function handleControl(message) {
          if (message === null || typeof message !== "object") return;
          if (message.kind !== "intercept_control") return;
          const action = message.action;
          if (message.protocol !== INTERCEPT_PROTOCOL) {
            interceptLeaseDeadline = 0;
            resetCopyOwnership();
            ack(action, false, "disabled", "protocol_mismatch");
            return;
          }
          if (action === "disable") {
            disabledByHost = true;
            disabledSignature = activeConfigSignature;
            if (reconnectTimer !== null) {
              clearTimeout(reconnectTimer);
              reconnectTimer = null;
            }
            interceptLeaseDeadline = 0;
            resetCopyOwnership();
            // Keep hogpInterceptor attached: in-place detach/reattach permanently stops
            // OnReportValueChanged callbacks; clearing targets makes onEnter a no-op.
            targets.clear();
            hogpTargetMacs.clear();
            exclusiveFallbackKey = null;
            lastHogpEnableMs = 0;
            lastTargetHogpMatchMs = 0;
            lastTargetCopyMs = 0;
            lastHogpStallReportMs = 0;
            ack(action, true, "disabled", "");
            return;
          }
          if (action === "bind_copy_handle" || action === "reject_copy_handle") {
            const candidate = pendingCopyCandidates.get(message.handle);
            if (!interceptionActive() || !candidate || message.epoch !== candidate.epoch) {
              ack(action, false, "disabled", "stale_copy_candidate");
              return;
            }
            if (action === "reject_copy_handle") {
              pendingCopyCandidates.delete(candidate.handle);
              ack(action, true, "unbound", "");
              return;
            }
            let bound = boundCopyHandles.get(candidate.handle);
            if (bound === undefined) {
              bound = {
                key: candidate.source_key,
                interceptionReady: true
              };
              boundCopyHandles.set(candidate.handle, bound);
            } else {
              bound.key = candidate.source_key;
              bound.interceptionReady = true;
            }
            pendingCopyCandidates.delete(candidate.handle);
            syncInterceptionReady();
            ack(action, true, "bound", "");
            return;
          }
          const leaseMs = Number(message.lease_ms);
          if ((action !== "enable" && action !== "renew") ||
              !Number.isInteger(leaseMs) || leaseMs <= 0 || leaseMs > MAX_INTERCEPT_LEASE_MS) {
            interceptLeaseDeadline = 0;
            resetCopyOwnership();
            ack(action, false, "disabled", "invalid_control");
            return;
          }
          if (action === "enable") {
            disabledByHost = false;
            resetCopyOwnership();
            const items = Array.isArray(message.targets) ? message.targets : [];
            if (items.length === 0) {
              interceptLeaseDeadline = 0;
              ack(action, false, "disabled", "invalid_source_selection");
              return;
            }
            const nextTargets = new Map();
            const macMap = new Map();
            for (const item of items) {
              if (!item || typeof item.selected_key !== "string" || !/^[a-f0-9]{64}$/.test(item.selected_key) ||
                  typeof item.mac_hex !== "string" || !/^[a-f0-9]{12}$/.test(item.mac_hex)) {
                interceptLeaseDeadline = 0;
                resetCopyOwnership();
                ack(action, false, "disabled", "invalid_source_selection");
                return;
              }
              if (nextTargets.has(item.selected_key)) continue;
              const nonManagedReportIds = Array.isArray(item.non_managed_report_ids)
                ? item.non_managed_report_ids.filter(v => Number.isInteger(v) && v >= 0 && v <= 255)
                : [];
              const nonManagedHogpLengths = Array.isArray(item.non_managed_hogp_lengths)
                ? item.non_managed_hogp_lengths.filter(v => Number.isInteger(v) && v >= 1 && v <= 64)
                : [];
              const nonManagedHogpExcludedFirstBytes = Array.isArray(item.non_managed_hogp_excluded_first_bytes)
                ? item.non_managed_hogp_excluded_first_bytes.filter(v => Number.isInteger(v) && v >= 0 && v <= 255)
                : [];
              const managedKeyboardUsages = Array.isArray(item.managed_keyboard_usages)
                ? item.managed_keyboard_usages.filter(v => Number.isInteger(v) && v >= 1 && v <= 255)
                : [];
              nextTargets.set(item.selected_key, {
                key: item.selected_key,
                macHex: item.mac_hex,
                observeOnly: item.observe_only === true,
                hogpActive: false,
                managedKbdHeldUsages: new Set(),
                nonManagedReportIds,
                nonManagedHogpLengths,
                nonManagedHogpExcludedFirstBytes,
                managedKeyboardUsages
              });
              macMap.set(item.mac_hex, item.selected_key);
            }
            targets = nextTargets;
            exclusiveFallbackKey = targets.size === 1 && items[0].exclusive_source_verified === true
              ? items[0].selected_key : null;
            if (message.hogp_layout) {
              try { installHogpHook(message.hogp_layout, macMap); }
              catch (_err) { hogpHookState = "hook_exception"; }
            } else {
              hogpTargetMacs.clear();
              hogpHookState = "disabled";
            }
            lastHogpEnableMs = Date.now();
            lastTargetHogpMatchMs = Date.now();
            lastTargetCopyMs = 0;
            lastHogpStallReportMs = 0;
          }
          interceptLeaseDeadline = Date.now() + leaseMs;
          ack(action, true, "enabled", hogpHookState);
        }

        // Unified with processHogpBuffer: managed HID reports from a bound target are zeroed in
        // place and emitted to the app; non-managed report classes pass through untouched.
        function processKeyboardCopy(ptrOut, target) {
          const original = new Uint8Array(ptrOut.readByteArray(EXPECTED_KBD_LENGTH));
          if (original[0] !== 0x01) return null;
          const nonManaged = classifyKeyboardNonManaged(original, EXPECTED_KBD_LENGTH, target);
          const intercepted = !target.observeOnly && !nonManaged;
          if (intercepted) {
            ptrOut.add(1).writeByteArray(new Uint8Array(EXPECTED_KBD_LENGTH - 1));
          }
          const rawHex = bytesToHex(original);
          return { kind: "keyboard_report", raw: rawHex, original: Array.from(original), intercepted, non_managed: nonManaged, source_key: target.key };
        }

        function processConsumerCopy(ptrOut, sourceKey, observeOnly) {
          const original = new Uint8Array(ptrOut.readByteArray(EXPECTED_CONSUMER_LENGTH));
          if (original[0] !== 0x02) return null;
          const usage = original[1] | (original[2] << 8);
          const rawHex = bytesToHex(original);
          const intercepted = !observeOnly;
          if (intercepted) {
            ptrOut.add(1).writeByteArray([0, 0]);
          }
          return { kind: "consumer_report", raw: rawHex, original: Array.from(original), usage, intercepted, source_key: sourceKey };
        }

        // Indexed Consumer/HOGP payloads (e.g. G9N9N/GY3LE/ZTKA-IR57) are forwarded verbatim
        // after zeroing so the app can decode them with definition.DecodeHidReport. Report IDs
        // declared as non-managed (e.g. G10S Report 4 air mouse) are left untouched.
        function processRawCopy(ptrOut, len, target) {
          const original = new Uint8Array(ptrOut.readByteArray(len));
          const nonManaged = !target.observeOnly && (
            target.nonManagedReportIds.includes(original[0]) ||
            classifyKeyboardNonManaged(original, len, target)
          );
          const intercepted = !target.observeOnly && !nonManaged;
          if (intercepted) {
            const zeroed = new Uint8Array(len);
            if (shouldPreserveReportId(original, len)) zeroed[0] = original[0];
            ptrOut.writeByteArray(zeroed);
          }
          const rawHex = bytesToHex(original);
          return { kind: "raw_copy_report", raw: rawHex, original: Array.from(original), len, intercepted, non_managed: nonManaged, source_key: target.key };
        }

        function installHook() {
          if (hookInstalled) return;
          initializeSourceApi();
          const ntdll = Process.findModuleByName("ntdll.dll");
          const sourceHost = Process.findModuleByName("WUDFHost.exe");
          if (sourceHost === null) sourceEntryStatus = "source_host_missing";
          const deviceTarget = sourceHost ? deviceIoControlEntry(sourceHost) : null;
          if (deviceTarget !== null) {
            const owner = Process.findModuleByAddress(deviceTarget);
            if (owner) sourceEntryInfo = { module: owner.name.toLowerCase(), rva: deviceTarget.sub(owner.base).toUInt32() };
          }
          const ioctlTarget = ntdll ? ntdll.findExportByName("NtDeviceIoControlFile") : null;
          const closeTarget = ntdll ? ntdll.findExportByName("NtClose") : null;
          if (ioctlTarget === null || closeTarget === null) {
            lastHookError = "ntdll_export_missing";
            return;
          }

          if (deviceTarget !== null) {
            Interceptor.attach(deviceTarget, {
              onEnter(args) {
                this.sourceFrame = null;
                if (!interceptionActive() || targets.size === 0) return;
                if (args[1].toUInt32() !== UMDF_COPY_IOCTL) return;
                const inLen = args[3].toUInt32();
                const outLen = args[5].toUInt32();
                if (inLen !== 8 || outLen < 1 || outLen > MAX_COPY_REPORT_LENGTH) return;
                const frame = {
                  handle: args[0],
                  metadata: args[2],
                  inputLength: inLen,
                  buffer: args[4],
                  outputLength: outLen,
                  key: resolveCopyDevice(this.context, this.returnAddress, args[0])
                };
                const tid = Process.getCurrentThreadId();
                const stack = sourceFrames.get(tid) || [];
                stack.push(frame);
                sourceFrames.set(tid, stack);
                this.sourceFrame = frame;
                this.sourceThread = tid;
              },
              onLeave(_retval) {
                if (this.sourceFrame === null) return;
                const stack = sourceFrames.get(this.sourceThread);
                if (!stack) return;
                if (stack.pop() !== this.sourceFrame || stack.length === 0) sourceFrames.delete(this.sourceThread);
              }
            });
          }

          Interceptor.attach(ioctlTarget, {
            onEnter(args) {
              this.capture = false;
              this.ownedEvent = null;
              this.targetRef = null;
              this.prevManagedKbdHeldUsages = null;
              this.suppressRawCopyEmit = false;
              this.copyCandidate = null;
              this.boundKey = null;
              this.captureEpoch = copyHandleEpoch;
              if (args[5].toUInt32() !== UMDF_COPY_IOCTL) return;
              copyHealth.ioctl_calls++;
              const inLen = args[7].toUInt32();
              const outLen = args[9].toUInt32();
              if (!interceptionActive() || inLen !== 8 || args[6].isNull() || args[8].isNull()) return;
              if (outLen < 1 || outLen > MAX_COPY_REPORT_LENGTH) return;
              if (args[6].add(4).readU8() !== 2 || args[6].add(5).readU8() !== 1) return;
              const source = copySource(args);
              if (source === null) return;
              copyHealth.layout_matches++;
              this.capture = true;
              this.output = args[8];
              this.outLen = outLen;
              const handleStr = args[0].toString();
              let bound = boundCopyHandles.get(handleStr);
              if (bound === undefined) {
                // Only prebind when the exact device-stack callsite proved ownership.
                // Exclusive-host fallback always waits for explicit bind_copy_handle.
                const prebound = source.kind === "device" && targets.has(source.key);
                const candidate = { handle: handleStr, epoch: ++copyHandleEpoch, announced: false, source_kind: source.kind, source_key: source.key, prebound };
                pendingCopyCandidates.set(handleStr, candidate);
                this.copyCandidate = candidate;
                this.captureEpoch = copyHandleEpoch;
                if (prebound) {
                  bound = { key: source.key, interceptionReady: true };
                  boundCopyHandles.set(handleStr, bound);
                  syncInterceptionReady();
                } else {
                  return;
                }
              } else if (bound.key !== source.key) {
                // The handle changed device ownership; fail closed for this handle.
                boundCopyHandles.delete(handleStr);
                syncInterceptionReady();
                const candidate = { handle: handleStr, epoch: ++copyHandleEpoch, announced: false, source_kind: source.kind, source_key: source.key, prebound: false };
                pendingCopyCandidates.set(handleStr, candidate);
                this.copyCandidate = candidate;
                this.captureEpoch = copyHandleEpoch;
                return;
              }
              const target = targets.get(bound.key);
              if (!target) return;
              this.boundKey = bound.key;
              this.targetRef = target;
              this.prevManagedKbdHeldUsages = new Set(target.managedKbdHeldUsages);
              try {
                this.ownedEvent = outLen === EXPECTED_KBD_LENGTH
                  ? processKeyboardCopy(args[8], target)
                  : outLen === EXPECTED_CONSUMER_LENGTH
                    ? processConsumerCopy(args[8], bound.key, target.observeOnly)
                    : processRawCopy(args[8], outLen, target);
                // When HOGP is actively intercepting this target, UMDF_COPY_IOCTL reads the
                // post-zeroed buffer moments later; emitting raw_copy_report would feed a
                // zeroed frame into HogpReportReceived and cause a 1ms phantom key release.
                this.suppressRawCopyEmit = this.ownedEvent !== null &&
                  this.ownedEvent.kind === "raw_copy_report" &&
                  target.hogpActive &&
                  !target.observeOnly;
              } catch (_err) {
                lastHookError = "copy_entry_exception";
              }
            },
            onLeave(retval) {
              if (!this.capture || this.output.isNull()) return;
              const status = retval.toUInt32();
              const candidate = this.copyCandidate;
              if (this.captureEpoch === copyHandleEpoch && candidate !== null && candidate === pendingCopyCandidates.get(candidate.handle) && status === 0 && !candidate.announced) {
                candidate.announced = true;
                emit({ kind: "copy_candidate", handle: candidate.handle, epoch: candidate.epoch, protocol: INTERCEPT_PROTOCOL, source_kind: candidate.source_kind, source_key: candidate.source_key });
              }
              if (status !== 0) {
                copyHealth.copy_failures++;
                copyHealth.last_ntstatus = status;
                if (this.targetRef !== null && this.prevManagedKbdHeldUsages !== null) {
                  this.targetRef.managedKbdHeldUsages = this.prevManagedKbdHeldUsages;
                }
                if (this.ownedEvent !== null && this.ownedEvent.intercepted && this.ownedEvent.original) {
                  try { this.output.writeByteArray(this.ownedEvent.original); } catch (_err) {}
                }
                return;
              }
              if (this.captureEpoch !== copyHandleEpoch || !interceptionActive() || this.ownedEvent === null || this.boundKey === null) return;
              if (this.ownedEvent.non_managed) {
                copyHealth.non_managed_reports++;
                return;
              }
              copyHealth.intercepted_reports++;
              lastTargetCopyMs = Date.now();
              if (this.suppressRawCopyEmit) return;
              const payload = Object.assign({}, this.ownedEvent, { protocol: INTERCEPT_PROTOCOL, source_key: this.boundKey });
              delete payload.original;
              emit(payload);
            }
          });

          Interceptor.attach(closeTarget, {
            onEnter(args) {
              const handleStr = args[0].toString();
              sourceHandles.delete(handleStr);
              const bound = boundCopyHandles.get(handleStr);
              const candidate = pendingCopyCandidates.get(handleStr);
              if (!bound && !candidate) return;
              boundCopyHandles.delete(handleStr);
              pendingCopyCandidates.delete(handleStr);
              syncInterceptionReady();
              emit({ kind: "error", code: "bound_copy_handle_closed", handle: handleStr, source_key: bound ? bound.key : candidate.source_key });
            }
          });

          hookInstalled = true;
        }

        async function readControls(conn) {
          const currentOutput = conn.output;
          const currentInput = conn.input;
          let buffer = "";
          try {
            while (output === currentOutput && input === currentInput) {
              const chunk = await currentInput.read(4096);
              if (disposed || output !== currentOutput || input !== currentInput) return;
              if (chunk === null || chunk.byteLength === 0) break;
              buffer += textFromBytes(chunk);
              if (buffer.length > 65536) break;
              let nl = buffer.indexOf("\n");
              while (nl !== -1) {
                const line = buffer.slice(0, nl);
                buffer = buffer.slice(nl + 1);
                let parsed;
                try {
                  parsed = JSON.parse(line);
                } catch (parseErr) {
                  interceptLeaseDeadline = 0;
                  interceptionReady = false;
                  emit({ kind: "error", code: "control_parse_error", detail: String(parseErr && parseErr.message || parseErr) });
                  nl = buffer.indexOf("\n");
                  continue;
                }
                try {
                  handleControl(parsed);
                } catch (ctrlErr) {
                  interceptLeaseDeadline = 0;
                  interceptionReady = false;
                  emit({ kind: "error", code: "control_exception", detail: String(ctrlErr && ctrlErr.message || ctrlErr) });
                }
                nl = buffer.indexOf("\n");
              }
            }
          } catch (_err) {}
          markDisconnected(currentOutput);
        }

        async function connectToHub() {
          if (disposed || connecting || output !== null || !port) return;
          connecting = true;
          const attemptHost = host;
          const attemptPort = port;
          const attemptToken = authToken;
          const attemptSig = activeConfigSignature;
          const attemptSource = pendingConnectSource;
          let shouldImmediateRetry = false;
          try {
            const conn = await Socket.connect({ family: "ipv4", host: attemptHost, port: attemptPort });
            if (disposed || disabledByHost || port === 0 || activeConfigSignature !== attemptSig) {
              await conn.close().catch(() => {});
              shouldImmediateRetry = !disposed && !disabledByHost && port > 0 && activeConfigSignature !== attemptSig;
              return;
            }
            socketConnection = conn;
            output = conn.output;
            input = conn.input;
            interceptLeaseDeadline = 0;
            interceptionReady = false;
            emit({
              kind: "ready",
              token: attemptToken,
              pid: Process.id,
              hook_installed: hookInstalled,
              hogp_hook_state: hogpHookState,
              protocol: INTERCEPT_PROTOCOL,
              script_build_id: SCRIPT_BUILD_ID,
              connect_source: attemptSource,
              config_poll_error: lastConfigPollError,
              source_entry: sourceEntryInfo,
              source_entry_status: sourceEntryStatus,
              hook_error_code: lastHookError
            });
            pendingConnectSource = "reconnect";
            readControls(conn);
          } catch (_err) {
            output = null;
            input = null;
            interceptLeaseDeadline = 0;
            interceptionReady = false;
            shouldImmediateRetry = !disposed && !disabledByHost && port > 0 && activeConfigSignature !== attemptSig;
            if (!shouldImmediateRetry) {
              pendingConnectSource = "reconnect";
              scheduleReconnect();
            }
          } finally {
            connecting = false;
            if (shouldImmediateRetry && output === null && !disposed && !disabledByHost && port > 0) {
              if (reconnectTimer !== null) {
                clearTimeout(reconnectTimer);
                reconnectTimer = null;
              }
              setTimeout(() => connectToHub(), 0);
            }
          }
        }

        const heartbeatTimer = setInterval(() => {
          if (output === null) {
            scheduleReconnect();
          } else {
            // Only target-bound managed copy activity arriving well after the last HOGP match
            // counts as stall evidence: UMDF_COPY_IOCTL normally fires milliseconds after
            // OnReportValueChanged for the same frame, so comparing timestamps avoids idle
            // false positives while also catching a hook that never fired after enable.
            const nowMs = Date.now();
            const managedCopyAfterHogp = hogpDiag.mac_matches > 0
              ? (lastTargetCopyMs > lastTargetHogpMatchMs + 2000 && nowMs - lastTargetHogpMatchMs > HOGP_STALL_DETECT_MS)
              : (hogpDiag.calls === 0 && lastTargetCopyMs > lastHogpEnableMs + 2000);
            if (hogpHookState === "ready" && targets.size > 0 &&
                (lastHogpStallReportMs === 0 || nowMs - lastHogpStallReportMs >= HOGP_STALL_DETECT_MS) &&
                lastHogpEnableMs > 0 && nowMs - lastHogpEnableMs > HOGP_STALL_DETECT_MS &&
                managedCopyAfterHogp) {
              lastHogpStallReportMs = nowMs;
              // Re-enable raw_copy_report emission while waiting for script reload so input
              // degrades cleanly to UMDF_COPY_IOCTL instead of dropping silently.
              targets.forEach(t => { t.hogpActive = false; });
              // Ask the app to stage a fresh script so Gadget reloads and reattaches cleanly.
              // In-place detach/reattach permanently kills HOGP callbacks on this host.
              emit({
                kind: "hogp_hook_stalled",
                reason: hogpDiag.mac_matches > 0 ? "stalled_after_enable" : "no_hogp_callbacks_after_enable",
                reload_nonce: RELOAD_NONCE,
                calls: hogpDiag.calls,
                mac_matches: hogpDiag.mac_matches,
                mac_mismatches: hogpDiag.mac_mismatches,
                target_copy_matches: copyHealth.layout_matches,
                last_target_copy_ms: lastTargetCopyMs,
                ioctl_calls: copyHealth.ioctl_calls,
                ms_since_target_match: nowMs - lastTargetHogpMatchMs,
                ms_since_enable: nowMs - lastHogpEnableMs
              });
            }
            emit({
              kind: "heartbeat",
              pid: Process.id,
              protocol: INTERCEPT_PROTOCOL,
              intercept_enabled: interceptionActive(),
              intercept_ready: interceptionReady,
              hogp_hook_state: hogpHookState,
              target_count: targets.size,
              hogp_diag: Object.assign({}, hogpDiag),
              copy_health: Object.assign({}, copyHealth, { source_bound: boundCopyHandles.size })
            });
          }
        }, HEARTBEAT_INTERVAL_MS);

        const configPollTimer = setInterval(pollRuntimeConfig, CONFIG_POLL_INTERVAL_MS);

        rpc.exports = {
          async init(_stage, parameters) {
            disabledByHost = false;
            disabledSignature = "";
            if (parameters) {
              host = parameters.host || host;
              port = Number(parameters.port) || port;
              authToken = parameters.token || authToken;
              if (parameters.reload_nonce !== undefined) {
                const parsedNonce = Number(parameters.reload_nonce);
                if (Number.isInteger(parsedNonce)) activeReloadNonce = parsedNonce;
              }
            }
            if (SCRIPT_PORT >= 0) {
              port = SCRIPT_PORT;
              authToken = SCRIPT_TOKEN;
              activeReloadNonce = RELOAD_NONCE;
            } else {
              // Config-driven script: prefer live .config on reload so stale Gadget parameters
              // from initial load never override the current listener port/token.
              const diskConfig = readRuntimeConfig();
              if (diskConfig !== null) {
                host = diskConfig.host;
                port = diskConfig.port;
                authToken = diskConfig.token;
                activeReloadNonce = diskConfig.reloadNonce;
              }
            }
            activeConfigSignature = buildConfigSignature(host, port, authToken, activeReloadNonce);
            pendingConnectSource = "init";
            try { installHook(); }
            catch (_err) { lastHookError = "hook_install_exception"; }
            await connectToHub();
          },
          async dispose() {
            disposed = true;
            interceptLeaseDeadline = 0;
            resetCopyOwnership();
            if (hogpInterceptor !== null) {
              try { hogpInterceptor.detach(); } catch (_err) {}
              hogpInterceptor = null;
            }
            if (sourceApi !== null && sourceApi.algorithm && !sourceApi.algorithm.isNull()) {
              try { sourceApi.closeAlgorithm(sourceApi.algorithm, 0); } catch (_err) {}
              sourceApi.algorithm = ptr(0);
            }
            clearInterval(heartbeatTimer);
            clearInterval(configPollTimer);
            if (reconnectTimer !== null) clearTimeout(reconnectTimer);
            const conn = socketConnection;
            socketConnection = null;
            output = null;
            input = null;
            if (conn !== null) {
              try { await conn.close(); } catch (_err) {}
            }
          }
        };
        """;
}
