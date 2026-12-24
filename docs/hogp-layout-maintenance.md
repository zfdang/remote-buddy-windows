# HOGP 驱动布局表的维护与适配

`src/RemoteBuddy.Platform.Windows/Input/HidOverGattLayouts.cs` 内置 `microsoft.bluetooth.profiles.hidovergatt.dll`（x64）的  
`SHA-256 → (OnReportValueChanged RVA, this + AddressOffset, BuildVersion)` 映射。  
表内条目按 **Windows 构建分支 → patch 版本** 分组排列，每组注释标明分支对应的 Windows 版本、patch 数、  
RVA 集合与 MAC 偏移；有 Winbindex 记录的条目在行尾补充 Windows release 与 KB 线索。  
运行时仍展平为 `Dictionary<string, HidOverGattLayout>`，按 SHA-256 O(1) 精确查表，不依赖注释。  
WUDFHost 内的 Frida Gadget 在回调入口读取 `adapter + AddressOffset` 处的 6 字节蓝牙 MAC，  
与目标遥控器 MAC（正序/反序）比对后清零并上报原始 HID 报告。未命中布局时仅保留 `UMDF_COPY_IOCTL` 兜底。

新增 Windows 构建或收到 issue 报告的未知 DLL 时，按本文流程适配；**不要凭相邻版本猜测 RVA 或偏移**。

<https://winbindex.m417z.com/?file=microsoft.bluetooth.profiles.hidovergatt.dll>

## 1. 工具

`scripts/hogp_layout_tool.py`（Python 3.10+，仅标准库；`capstone` 可选，用于给出 MAC 偏移提示）：

```bash
# 查看本地 DLL 的哈希、PDB 符号 RVA、MAC 偏移提示，并与现有布局表比对
python3 scripts/hogp_layout_tool.py probe <dll-path> [--pdb <pdb-path>] [--json]

# 按 SHA-256 从 Winbindex 索引 + 微软符号服务器下载 DLL，校验哈希后自动 probe
python3 scripts/hogp_layout_tool.py fetch <sha256> [--dir <cache-dir>]

# 对比 Winbindex x64 全量索引与内置布局表，列出缺失条目（可按分支过滤）
python3 scripts/hogp_layout_tool.py sync [--branch 19041]

# 由 probe 的 JSON 生成可直接粘贴到 HidOverGattLayouts.cs 的条目
python3 scripts/hogp_layout_tool.py emit <probe.json> [<probe.json> ...]
```

`probe` 的实现原理：

1. 解析 PE CodeView（RSDS）得到 PDB 的 GUID、Age 与 PDB 文件名；
2. 从 `https://msdl.microsoft.com/download/symbols/<pdb>/<GUID><Age>/<pdb>` 下载微软公开 PDB；
3. 读取 MSF 7.0 的 DBI 符号记录流，定位 `S_PUB32` 中带  
   `OnReportValueChanged@HogpGattAdapter@` 的函数符号，以 `PE 节 VirtualAddress + 符号偏移` 得到精确 RVA；
4. 若安装了 `capstone`，反汇编函数入口 0x400 字节，追踪 `this`（rcx）寄存器并统计 `[this + disp]`，  
   给出 `8` / `24` 等候选偏移的访问次数作为证据。

第 3 步的 RVA 来自微软官方符号，属于解析结果而非推断；第 4 步的偏移提示**必须人工结合反汇编复核**。

## 2. 标准适配流程

1. **拿到真实 DLL 本体**：让用户拖入 `C:\Windows\System32\drivers\umdf\microsoft.bluetooth.profiles.hidovergatt.dll`（不含 `.mui`），  
   或从微软更新包中提取。记录 SHA-256 与文件版本。
2. **核对版本与哈希**：issue 中的 `File version` 与 `SHA-256` 可能不一致（如 #207 同时写了 `10.0.19041.1` 与  
   对应 `10.0.19041.3636` 的哈希）。**以 SHA-256 为准**，必要时让报告者在本机运行：  
   |  |  |  
   | --- | --- |  
   `Get-FileHash $p -Algorithm SHA256` 与 `(Get-Item $p).VersionInfo | Select FileVersion, ProductVersion`。
3. **解析**：运行 `probe`（或对 Winbindex 中可下载的条目运行 `fetch`）。
4. **确认 `AddressOffset`**：在 `OnReportValueChanged` 入口附近查看对 `this` 对象的访问，  
   6 字节 MAC 通常位于 `this + 0x18`（24）或 `this + 0x08`（8）。可用同分支已知布局与反汇编证据交叉验证。
5. **写入布局表**：按「分支 → patch 版本」插入到 `HidOverGattLayouts.cs` 对应分组内，  
   保持每组头的 patch 数 / RVA / MAC offset 摘要与行尾 release/KB 注释同步；再运行  
   `dotnet test` 确认布局表相关测试通过（尤其是 SHA-256 唯一性与已知布局解析测试）。
6. **提交并发布**：布局表更新需要随新版本发布后，用户侧才会生效；在 issue 中告知对应版本。

## 3. 已知陷阱

- **MSDL 符号服务器键冲突**：微软按 `PE timestamp + virtualSize` 索引 DLL，多个构建可能共用同一键。  
  例如 Winbindex 中 `10.0.19041.3570` 与 `10.0.19041.3636` 都指向 `F751510334000`，实测下载到的是  
  `aa5b49cc...`（`10.0.19041.4170`）。`fetch` 会强制校验 SHA-256 并拒绝不匹配的文件；  
  手工下载时也必须校验，否则会把错误 RVA/偏移写入布局表。
  反过来，撞库实际返回的 DLL 本身可能也是尚未收录的版本（例如 `5207616c...` 撞库返回 `3680e91f...` / `10.0.22621.1578`），
  校验其真实 SHA-256 后可直接 `probe` 并作为新布局收录。
- **Winbindex 不是全集**：布局表目前有 111 条，与 Winbindex x64 的 69 条重叠 37 条（另有较新的 26100/28000/29591 构建）。  
  Winbindex 中剩余 32 条有 29 条因 MSDL 键冲突无法从符号服务器直接拿到精确 DLL（包括 issue #207 的 `68347e2a...`），  
  只能由用户提供 DLL 本体或从 Microsoft Update Catalog 的 MSU/CAB 中提取；新增时以实际用户 issue 与可获取性确定优先级。
- **`.mui` 不是 DLL**：附件中只有语言资源文件（约 4KB）时无法分析，必须索取 DLL 本体。
- **无公开 PDB 的兜底**：若微软符号服务器上没有对应 PDB，需用 Ghidra/IDA 在  
  `HogpGattAdapter::OnReportValueChanged`（含 `IGattClientCharacteristic`、`IBuffer`、`DateTime` 参数的成员函数）  
  中定位函数入口，并沿入口对 `this` 的 6 字节 MAC 读取确定 `AddressOffset`；记录分析依据后手工加入布局表。
