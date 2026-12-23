// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Builds the Frida Gadget configuration file and JavaScript hook script loaded inside WUDFHost.exe.
/// Supports both selective UMDF_COPY_IOCTL (0x80018483) interception/in-place suppression and
/// optional HogpGattAdapter::OnReportValueChanged observation using built-in DLL layouts (no PDB).
/// </summary>
public static class WudfGadgetScript
{
    public const int InterceptProtocolVersion = 1;
    public const uint UmdfCopyIoctl = 0x80018483;
    public const int MaxInterceptLeaseMs = 5000;
    public const string ScriptBuildId = "rb-wudf-tap-1";

    public static string BuildConfigJson(int port, string sessionToken)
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
                    token = sessionToken
                },
                on_change = "reload"
            },
            runtime = "qjs",
            teardown = "minimal"
        };

        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    public static string BuildScriptSource(int port = -1, string sessionToken = "") => ScriptTemplate
        .Replace("__INTERCEPT_PROTOCOL__", InterceptProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__SCRIPT_BUILD_ID__", ScriptBuildId)
        .Replace("__MAX_INTERCEPT_LEASE_MS__", MaxInterceptLeaseMs.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__UMDF_COPY_IOCTL__", $"0x{UmdfCopyIoctl:X8}")
        .Replace("__SCRIPT_PORT__", port.ToString(System.Globalization.CultureInfo.InvariantCulture))
        .Replace("__SCRIPT_TOKEN__", JsonSerializer.Serialize(sessionToken ?? string.Empty));

    private const string ScriptTemplate = """
        const UMDF_COPY_IOCTL = __UMDF_COPY_IOCTL__;
        const EXPECTED_KBD_LENGTH = 9;
        const EXPECTED_CONSUMER_LENGTH = 3;
        const INTERCEPT_PROTOCOL = __INTERCEPT_PROTOCOL__;
        const SCRIPT_BUILD_ID = "__SCRIPT_BUILD_ID__";
        const HEARTBEAT_INTERVAL_MS = 5000;
        const RECONNECT_DELAY_MS = 1000;
        const MAX_INTERCEPT_LEASE_MS = __MAX_INTERCEPT_LEASE_MS__;
        const SCRIPT_PORT = __SCRIPT_PORT__;
        const SCRIPT_TOKEN = __SCRIPT_TOKEN__;

        let host = "127.0.0.1";
        let port = 0;
        let authToken = "";
        let output = null;
        let input = null;
        let writeChain = Promise.resolve();
        let reconnectTimer = null;
        let socketConnection = null;
        let connecting = false;
        let disposed = false;
        let hookInstalled = false;
        let hogpHookState = "idle";
        let hogpInterceptor = null;
        let hogpTargetMac = null;
        let hogpAddressOffset = 0;
        let interceptLeaseDeadline = 0;
        let interceptionReady = false;
        let boundCopyHandle = null;
        let pendingCopyCandidate = null;
        let copyHandleEpoch = 0;
        let lastHookError = "";
        let selectedSourceKey = null;
        let exclusiveSourceVerified = false;
        let suppressedKeyboardUsages = new Set();
        let suppressedConsumerUsages = new Set();
        let hadSuppressedKeyboard = false;
        let hadSuppressedConsumer = false;
        let sourceApi = null;
        let sourceEntryInfo = {};
        let sourceEntryStatus = "not_checked";
        const sourceFrames = new Map();
        const sourceHandles = new Map();
        const sourceCallsites = new Map();
        const sourceVtables = new Map();
        let copyHealth = { ioctl_calls: 0, layout_matches: 0, intercepted_reports: 0, copy_failures: 0, last_ntstatus: 0 };

        function asciiBytes(text) {
          const result = [];
          for (let i = 0; i < text.length; i++) result.push(text.charCodeAt(i) & 0xff);
          return result;
        }

        function hex(pointer, length) {
          if (pointer.isNull() || length <= 0) return "";
          const bytes = new Uint8Array(pointer.readByteArray(length));
          let out = "";
          for (let i = 0; i < bytes.length; i++) out += bytes[i].toString(16).padStart(2, "0");
          return out;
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
            if (base.readU16() !== 0x5A4D) return null;
            const peOffset = base.add(0x3C).readU32();
            const nt = base.add(peOffset);
            if (nt.readU32() !== 0x00004550) return null;
            const importRva = nt.add(0x90).readU32();
            if (!importRva) return null;
            let desc = base.add(importRva);
            while (desc.add(16).readU32() !== 0) {
              const nameRva = desc.add(12).readU32();
              const dllName = base.add(nameRva).readCString().toLowerCase();
              if (dllName === "kernel32.dll" || dllName === "kernelbase.dll" || dllName.startsWith("api-ms-win-core-io-")) {
                let oft = desc.readU32() || desc.add(16).readU32();
                let ft = desc.add(16).readU32();
                let slot = 0;
                while (true) {
                  const orig = base.add(oft).add(slot * 8).readU64();
                  if (orig.equals(0)) break;
                  if (orig.and(uint64("0x8000000000000000")).equals(0)) {
                    const fnName = base.add(orig.and(0x7fffffff).toNumber() + 2).readCString();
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

        function interceptionActive() {
          if (output === null || interceptLeaseDeadline === 0) return false;
          if (Date.now() < interceptLeaseDeadline) return true;
          interceptLeaseDeadline = 0;
          interceptionReady = false;
          hadSuppressedKeyboard = false;
          hadSuppressedConsumer = false;
          emit({ kind: "intercept_expired", protocol: INTERCEPT_PROTOCOL });
          return false;
        }

        function resetCopyOwnership() {
          boundCopyHandle = null;
          pendingCopyCandidate = null;
          copyHandleEpoch++;
          interceptionReady = false;
          hadSuppressedKeyboard = false;
          hadSuppressedConsumer = false;
          sourceHandles.clear();
        }

        function copySource(args) {
          const frames = sourceFrames.get(Process.getCurrentThreadId());
          const frame = frames && frames[frames.length - 1];
          if (frame && frame.handle.equals(args[0]) && frame.metadata.equals(args[6]) &&
              frame.buffer.equals(args[8]) && frame.inputLength === args[7].toUInt32() &&
              frame.outputLength === args[9].toUInt32()) {
            if (frame.key !== null) {
              return frame.key === selectedSourceKey ? { kind: "device", key: frame.key } : null;
            }
          }
          if (exclusiveSourceVerified && selectedSourceKey !== null) {
            return { kind: "exclusive", key: selectedSourceKey };
          }
          return null;
        }

        function scheduleReconnect() {
          if (disposed || reconnectTimer !== null || !port) return;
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
          interceptLeaseDeadline = 0;
          resetCopyOwnership();
          if (conn !== null) conn.close().catch(() => {});
          scheduleReconnect();
        }

        function emit(payload) {
          const currentOutput = output;
          if (currentOutput === null) {
            scheduleReconnect();
            return;
          }
          const line = JSON.stringify(payload) + "\n";
          writeChain = writeChain
            .then(() => currentOutput.writeAll(asciiBytes(line)))
            .catch(() => markDisconnected(currentOutput));
        }

        function ack(action, accepted, state, detail) {
          emit({ kind: "control_ack", action, accepted, state, detail: detail || "", protocol: INTERCEPT_PROTOCOL });
        }

        function installHogpHook(layout) {
          if (hogpInterceptor !== null) {
            hogpInterceptor.detach();
            hogpInterceptor = null;
          }
          if (!layout || typeof layout !== "object") {
            hogpHookState = "disabled";
            return;
          }
          const rva = Number(layout.rva);
          const addrOffset = Number(layout.address_offset);
          const macBytes = layout.mac_bytes;
          if (!Number.isInteger(rva) || rva <= 0 || !Number.isInteger(addrOffset) || addrOffset < 0 ||
              !Array.isArray(macBytes) || macBytes.length !== 6) {
            hogpHookState = "invalid_layout";
            return;
          }
          const mod = Process.findModuleByName("microsoft.bluetooth.profiles.hidovergatt.dll");
          if (mod === null) {
            hogpHookState = "module_missing";
            return;
          }
          hogpTargetMac = macBytes.slice(0, 6);
          hogpAddressOffset = addrOffset;
          const callback = mod.base.add(rva);
          const iidBytes = new Uint8Array([0xef, 0x0f, 0x5a, 0x90, 0x53, 0xbc, 0xdf, 0x11, 0x8c, 0x49, 0x00, 0x1e, 0x4f, 0xc6, 0x86, 0xda]);
          const iid = Memory.alloc(16);
          iid.writeByteArray(iidBytes);

          function vmethod(obj, slot, ret, argTypes) {
            return new NativeFunction(obj.readPointer().add(slot * Process.pointerSize).readPointer(), ret, argTypes);
          }

          const HOGP_INDEXED_USAGES = [
            0x019E, 0x00CD, 0x0042, 0x0043, 0x0044, 0x0045, 0x0041, 0x00E2,
            0x0221, 0x0223, 0x0224, 0x00E9, 0x00EA, 0x0077, 0x0078, 0x0079, 0x0089
          ];

          function isHogpIndexSuppressed(idx) {
            if (idx < 1 || idx > HOGP_INDEXED_USAGES.length) return false;
            const usage = HOGP_INDEXED_USAGES[idx - 1];
            return suppressedConsumerUsages.has(usage) || (idx === 17 && suppressedConsumerUsages.has(0x0189));
          }

          function processHogpBuffer(buf) {
            let access = ptr(0);
            try {
              if (buf.isNull()) return null;
              const lenOut = Memory.alloc(4);
              if (vmethod(buf, 7, "int", ["pointer", "pointer"])(buf, lenOut) !== 0) return null;
              const len = lenOut.readU32();
              if (len === 0 || len > 64) return null;
              const accessOut = Memory.alloc(Process.pointerSize);
              if (vmethod(buf, 0, "int", ["pointer", "pointer", "pointer"])(buf, iid, accessOut) !== 0) return null;
              access = accessOut.readPointer();
              const dataOut = Memory.alloc(Process.pointerSize);
              if (vmethod(access, 3, "int", ["pointer", "pointer"])(access, dataOut) !== 0) return null;
              const dataPtr = dataOut.readPointer();
              const bytes = new Uint8Array(dataPtr.readByteArray(len));
              let intercepted = false;

              if (len === 8 && bytes[1] === 0 && bytes[2] === 0 && bytes[3] === 0 &&
                  bytes[4] === 0 && bytes[5] === 0 && bytes[6] === 0 && bytes[7] === 0) {
                if (isHogpIndexSuppressed(bytes[0])) {
                  dataPtr.writeU8(0);
                  intercepted = true;
                }
              } else if (len === 2) {
                const usage = bytes[0] | (bytes[1] << 8);
                if (bytes[1] === 0 && isHogpIndexSuppressed(bytes[0])) {
                  dataPtr.writeByteArray([0, 0]);
                  intercepted = true;
                } else if (usage !== 0 && suppressedConsumerUsages.has(usage)) {
                  dataPtr.writeByteArray([0, 0]);
                  intercepted = true;
                }
              } else if (len === 3) {
                if (bytes[0] === 0x01 && bytes[2] === 0 && isHogpIndexSuppressed(bytes[1])) {
                  dataPtr.add(1).writeByteArray([0, 0]);
                  intercepted = true;
                } else if (bytes[0] === 0x02) {
                  const usage = bytes[1] | (bytes[2] << 8);
                  if (usage !== 0 && suppressedConsumerUsages.has(usage)) {
                    dataPtr.add(1).writeByteArray([0, 0]);
                    intercepted = true;
                  }
                }
              }

              return { bytes, intercepted };
            } finally {
              if (!access.isNull()) vmethod(access, 2, "uint32", ["pointer"])(access);
            }
          }

          hogpInterceptor = Interceptor.attach(callback, {
            onEnter(args) {
              try {
                if (!interceptionActive()) return;
                const adapter = args[0];
                const addr = new Uint8Array(adapter.add(hogpAddressOffset).readByteArray(6));
                for (let i = 0; i < 6; i++) if (addr[i] !== hogpTargetMac[i]) return;
                const processed = processHogpBuffer(args[2]);
                if (processed === null) return;
                const { bytes, intercepted } = processed;
                let hexStr = "";
                for (let i = 0; i < bytes.length; i++) hexStr += bytes[i].toString(16).padStart(2, "0");
                emit({ kind: "hogp_report", raw: hexStr, len: bytes.length, intercepted, source_key: selectedSourceKey });
              } catch (_err) {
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
            interceptLeaseDeadline = 0;
            resetCopyOwnership();
            installHogpHook(null);
            ack(action, true, "disabled", "");
            return;
          }
          if (action === "update_usages") {
            suppressedKeyboardUsages = new Set(Array.isArray(message.keyboard_usages) ? message.keyboard_usages : []);
            suppressedConsumerUsages = new Set(Array.isArray(message.consumer_usages) ? message.consumer_usages : []);
            ack(action, true, interceptionActive() ? "enabled" : "disabled", "");
            return;
          }
          if (action === "bind_copy_handle" || action === "reject_copy_handle") {
            const candidate = pendingCopyCandidate;
            if (!interceptionActive() || candidate === null || message.handle !== candidate.handle || message.epoch !== candidate.epoch) {
              ack(action, false, "disabled", "stale_copy_candidate");
              return;
            }
            if (action === "reject_copy_handle") {
              resetCopyOwnership();
              exclusiveSourceVerified = false;
              ack(action, true, "unbound", "");
              return;
            }
            boundCopyHandle = candidate.handle;
            interceptionReady = candidate.prebound === true || candidate.neutral;
            pendingCopyCandidate = null;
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
            resetCopyOwnership();
            if (typeof message.selected_key !== "string" || !/^[a-f0-9]{64}$/.test(message.selected_key)) {
              interceptLeaseDeadline = 0;
              ack(action, false, "disabled", "invalid_source_selection");
              return;
            }
            selectedSourceKey = message.selected_key;
            exclusiveSourceVerified = message.exclusive_source_verified === true;
            suppressedKeyboardUsages = new Set(Array.isArray(message.keyboard_usages) ? message.keyboard_usages : []);
            suppressedConsumerUsages = new Set(Array.isArray(message.consumer_usages) ? message.consumer_usages : []);
            if (message.hogp_layout) {
              try { installHogpHook(message.hogp_layout); }
              catch (_err) { hogpHookState = "hook_exception"; }
            }
          }
          interceptLeaseDeadline = Date.now() + leaseMs;
          ack(action, true, "enabled", hogpHookState);
        }

        function processKeyboardCopy(ptrOut) {
          const original = new Uint8Array(ptrOut.readByteArray(EXPECTED_KBD_LENGTH));
          if (original[0] !== 0x01 || original[2] !== 0x00) return null;
          let rawHex = "";
          for (let i = 0; i < EXPECTED_KBD_LENGTH; i++) rawHex += original[i].toString(16).padStart(2, "0");
          const isNeutral = rawHex.slice(6) === "000000000000";
          if (!interceptionReady) {
            if (!isNeutral) return null;
            interceptionReady = true;
          }
          const kept = [];
          const suppressed = [];
          for (let i = 3; i < EXPECTED_KBD_LENGTH; i++) {
            const code = original[i];
            if (code === 0) continue;
            if (suppressedKeyboardUsages.has(code)) suppressed.push(code);
            else kept.push(code);
          }
          const shouldEmit = suppressed.length > 0 || hadSuppressedKeyboard;
          if (!shouldEmit) return null;
          if (suppressed.length > 0) {
            const patched = [0, 0, 0, 0, 0, 0];
            for (let i = 0; i < kept.length && i < 6; i++) patched[i] = kept[i];
            ptrOut.add(3).writeByteArray(patched);
          }
          hadSuppressedKeyboard = suppressed.length > 0;
          return { kind: "keyboard_report", raw: rawHex, original: Array.from(original), suppressed, kept };
        }

        function processConsumerCopy(ptrOut) {
          const original = new Uint8Array(ptrOut.readByteArray(EXPECTED_CONSUMER_LENGTH));
          if (original[0] !== 0x02) return null;
          const usage = original[1] | (original[2] << 8);
          const rawHex = Array.from(original).map(b => b.toString(16).padStart(2, "0")).join("");
          if (!interceptionReady) {
            if (usage !== 0) return null;
            interceptionReady = true;
          }
          const match = usage !== 0 && suppressedConsumerUsages.has(usage);
          const shouldEmit = match || hadSuppressedConsumer;
          if (!shouldEmit) return null;
          if (match) ptrOut.add(1).writeByteArray([0, 0]);
          hadSuppressedConsumer = match;
          return { kind: "consumer_report", raw: rawHex, original: Array.from(original), usage, intercepted: match };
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
                if (!interceptionActive() || selectedSourceKey === null) return;
                const inLen = args[3].toUInt32();
                const outLen = args[5].toUInt32();
                const frame = { handle: args[0], metadata: args[2], inputLength: inLen, buffer: args[4], outputLength: outLen, key: null };
                if (args[1].toUInt32() === UMDF_COPY_IOCTL && inLen === 8 && (outLen === EXPECTED_KBD_LENGTH || outLen === EXPECTED_CONSUMER_LENGTH)) {
                  frame.key = resolveCopyDevice(this.context, this.returnAddress, args[0]);
                }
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
              this.copyCandidate = null;
              this.captureEpoch = copyHandleEpoch;
              if (args[5].toUInt32() !== UMDF_COPY_IOCTL) return;
              copyHealth.ioctl_calls++;
              const inLen = args[7].toUInt32();
              const outLen = args[9].toUInt32();
              if (!interceptionActive() || inLen !== 8 || args[6].isNull() || args[8].isNull()) return;
              if (outLen !== EXPECTED_KBD_LENGTH && outLen !== EXPECTED_CONSUMER_LENGTH) return;
              if (args[6].add(4).readU8() !== 2 || args[6].add(5).readU8() !== 1) return;
              const source = copySource(args);
              if (source === null) return;
              copyHealth.layout_matches++;
              this.capture = true;
              this.output = args[8];
              this.outLen = outLen;
              const handleStr = args[0].toString();
              if (boundCopyHandle === null) {
                // Only prebind when the exact device-stack callsite proved ownership.
                // Exclusive-host fallback always waits for explicit bind_copy_handle.
                const prebound = selectedSourceKey !== null && source.kind === "device" && source.key === selectedSourceKey;
                pendingCopyCandidate = { handle: handleStr, epoch: ++copyHandleEpoch, neutral: false, announced: false, source_kind: source.kind, source_key: source.key, prebound };
                this.copyCandidate = pendingCopyCandidate;
                this.captureEpoch = copyHandleEpoch;
                if (prebound) {
                  boundCopyHandle = handleStr;
                  interceptionReady = true;
                } else {
                  return;
                }
              }
              if (handleStr !== boundCopyHandle) return;
              try {
                this.ownedEvent = outLen === EXPECTED_KBD_LENGTH ? processKeyboardCopy(args[8]) : processConsumerCopy(args[8]);
              } catch (_err) {
                lastHookError = "copy_entry_exception";
              }
            },
            onLeave(retval) {
              if (!this.capture || this.output.isNull()) return;
              const status = retval.toUInt32();
              if (this.captureEpoch === copyHandleEpoch && this.copyCandidate !== null && this.copyCandidate === pendingCopyCandidate && status === 0) {
                if (pendingCopyCandidate.prebound !== true && this.outLen === EXPECTED_KBD_LENGTH) {
                  const raw = hex(this.output, EXPECTED_KBD_LENGTH);
                  pendingCopyCandidate.neutral = raw.startsWith("010000") && raw.slice(6) === "000000000000";
                }
                if (!pendingCopyCandidate.announced) {
                  pendingCopyCandidate.announced = true;
                  emit({ kind: "copy_candidate", handle: pendingCopyCandidate.handle, epoch: pendingCopyCandidate.epoch, protocol: INTERCEPT_PROTOCOL, source_kind: pendingCopyCandidate.source_kind, source_key: pendingCopyCandidate.source_key });
                }
              }
              if (status !== 0) {
                copyHealth.copy_failures++;
                copyHealth.last_ntstatus = status;
                if (this.ownedEvent !== null) {
                  try { this.output.writeByteArray(this.ownedEvent.original); } catch (_err) {}
                }
                return;
              }
              if (this.captureEpoch !== copyHandleEpoch || !interceptionActive() || this.ownedEvent === null) return;
              copyHealth.intercepted_reports++;
              const payload = Object.assign({}, this.ownedEvent, { protocol: INTERCEPT_PROTOCOL, source_key: selectedSourceKey });
              delete payload.original;
              emit(payload);
            }
          });

          Interceptor.attach(closeTarget, {
            onEnter(args) {
              const handleStr = args[0].toString();
              sourceHandles.delete(handleStr);
              if (handleStr !== boundCopyHandle && (pendingCopyCandidate === null || handleStr !== pendingCopyCandidate.handle)) return;
              resetCopyOwnership();
              interceptLeaseDeadline = 0;
              emit({ kind: "error", code: "bound_copy_handle_closed" });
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
          try {
            const conn = await Socket.connect({ family: "ipv4", host, port });
            if (disposed) { await conn.close(); return; }
            socketConnection = conn;
            output = conn.output;
            input = conn.input;
            interceptLeaseDeadline = 0;
            interceptionReady = false;
            emit({
              kind: "ready",
              token: authToken,
              pid: Process.id,
              hook_installed: hookInstalled,
              hogp_hook_state: hogpHookState,
              protocol: INTERCEPT_PROTOCOL,
              script_build_id: SCRIPT_BUILD_ID,
              source_entry: sourceEntryInfo,
              source_entry_status: sourceEntryStatus,
              hook_error_code: lastHookError
            });
            readControls(conn);
          } catch (_err) {
            output = null;
            input = null;
            interceptLeaseDeadline = 0;
            interceptionReady = false;
            scheduleReconnect();
          } finally {
            connecting = false;
          }
        }

        const heartbeatTimer = setInterval(() => {
          if (output === null) {
            scheduleReconnect();
          } else {
            emit({
              kind: "heartbeat",
              pid: Process.id,
              protocol: INTERCEPT_PROTOCOL,
              intercept_enabled: interceptionActive(),
              intercept_ready: interceptionReady,
              hogp_hook_state: hogpHookState,
              copy_health: Object.assign({}, copyHealth, { source_bound: boundCopyHandle !== null })
            });
          }
        }, HEARTBEAT_INTERVAL_MS);

        rpc.exports = {
          async init(_stage, parameters) {
            if (parameters) {
              host = parameters.host || host;
              port = Number(parameters.port) || port;
              authToken = parameters.token || authToken;
            }
            if (SCRIPT_PORT >= 0) {
              port = SCRIPT_PORT;
              authToken = SCRIPT_TOKEN;
            }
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
            clearInterval(heartbeatTimer);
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
