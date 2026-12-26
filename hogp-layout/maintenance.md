# HOGP 驱动布局表的维护与适配

`src/RemoteBuddy.Platform.Windows/Input/HidOverGattLayouts.cs` 内置 `microsoft.bluetooth.profiles.hidovergatt.dll`（x64）的  
`SHA-256 → (OnReportValueChanged RVA, this + AddressOffset, BuildVersion)` 映射。  
表内条目按 **Windows release / 构建分支 → patch 版本** 分组排列，每组头注释标明对应的 Windows 版本、  
已验证 patch 数、RVA 变化链与 MAC 偏移变化链；组内 `◀ layout change` 标出 RVA 或偏移首次发生变化的 patch，  
有 Winbindex 记录的条目在行尾补充 Windows release 与 KB 线索。  
组内的 `? … INFERRED …` 行是给 Winbindex 中尚未解析版本的**位置推断候选**（按同分支前后已验证 patch 推测，  
标注 `SAME` / `DIFF` / `EDGE`），仅作阅读与排查参考，**不是运行时表项**：  
运行时仍展平为 `Dictionary<string, HidOverGattLayout>`，按真实 SHA-256 O(1) 精确查表，绝不按推断值匹配。  
WUDFHost 内的 Frida Gadget 在回调入口读取 `adapter + AddressOffset` 处的 6 字节蓝牙 MAC，  
与目标遥控器 MAC（正序/反序）比对后清零并上报原始 HID 报告。未命中布局时仅保留 `UMDF_COPY_IOCTL` 兜底。

新增 Windows 构建或收到 issue 报告的未知 DLL 时，按本文流程适配；**推断候选不能直接转为表项，必须拿到真实 DLL 并 probe 验证**。
当前 Winbindex 缺口清单、PA30 还原状态与后续扩展步骤见 [gaps.md](gaps.md)。

<https://winbindex.m417z.com/?file=microsoft.bluetooth.profiles.hidovergatt.dll>

## 1. 工具

`hogp-layout/hogp_layout_tool.py`（Python 3.10+，仅标准库；`capstone` 可选，用于给出 MAC 偏移提示）：

```bash
# 查看本地 DLL 的哈希、PDB 符号 RVA、MAC 偏移提示，并与现有布局表比对
python3 hogp-layout/hogp_layout_tool.py probe <dll-path> [--pdb <pdb-path>] [--json]

# 按 SHA-256 从 Winbindex 主 x64 → Insider 索引 + 微软符号服务器下载 DLL，校验哈希后自动 probe
python3 hogp-layout/hogp_layout_tool.py fetch <sha256> [--dir <cache-dir>] [--insider]

# 对比 Winbindex 索引与内置布局表，列出 x64 缺失条目（可按分支过滤；--insider 切到 Insider 数据集）
python3 hogp-layout/hogp_layout_tool.py sync [--branch 19041] [--insider]

# 由 probe 的 JSON 生成可直接粘贴到 HidOverGattLayouts.cs 的条目
python3 hogp-layout/hogp_layout_tool.py emit <probe.json> [<probe.json> ...]

# 批量下载 Winbindex 全部 x64 MSDL URL，保留撞库返回的真实 PE 以扩充源池
python3 hogp-layout/hogp_msdl_harvest.py [--cache <cache-dir>] [--insider]

# 用本地真实 PE 源池迭代匹配 PA30 差分块，按 TargetHash 校验并还原完整 DLL（Windows）
python3 hogp-layout/hogp_pa30_match.py <source-dir> <patch-dir> [<patch-dir> ...]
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
   对应 `10.0.19041.3636` 的哈希，现已按哈希确认并收录）。**以 SHA-256 为准**，必要时让报告者在本机运行  
   `Get-FileHash $p -Algorithm SHA256` 与 `(Get-Item $p).VersionInfo | Select FileVersion, ProductVersion`。
3. **解析**：运行 `probe`（或对 Winbindex 中可下载的条目运行 `fetch`）。
4. **确认 `AddressOffset`**：在 `OnReportValueChanged` 入口附近查看对 `this` 对象的访问，  
   6 字节 MAC 通常位于 `this + 0x18`（24）或 `this + 0x08`（8）。可用同分支已知布局与反汇编证据交叉验证。
5. **写入布局表**：按「release / 分支 → patch 版本」插入到 `HidOverGattLayouts.cs` 对应分组内，  
   若该 patch 的 `(RVA, MAC offset)` 与前一已验证 patch 不同，在行尾加 `◀ layout change`；  
   同时更新组头的已验证 patch 数、RVA 链与 MAC 偏移链，并移除该版本对应的 `? … INFERRED` 注释行；  
   再运行 `dotnet test` 确认布局表相关测试通过（尤其是 SHA-256 唯一性与已知布局解析测试）。
6. **提交并发布**：布局表更新需要随新版本发布后，用户侧才会生效；在 issue 中告知对应版本。

## 3. Winbindex Insider 数据集与候选下载链接

Winbindex 提供两套公开索引：主 x64 数据集（`https://winbindex.m417z.com/data/by_filename_compressed/microsoft.bluetooth.profiles.hidovergatt.dll.json.gz`，69 条）
与 Insider 数据集（188 条）。issue #224 的 `10.0.26100.8941`（`dc7d7ea4...`）只存在于 Insider 数据集。
`hogp_layout_tool.py` 已把这条路径规范化，直接按 SHA-256 一条命令完成「主数据集 → Insider 分片 → MSDL 候选 → SHA-256 校验 → PDB probe」：

```bash
python3 hogp-layout/hogp_layout_tool.py fetch <sha256>          # 自动回退 Insider
python3 hogp-layout/hogp_layout_tool.py sync --insider          # 列出 Insider x64 缺口
python3 hogp-layout/hogp_msdl_harvest.py --insider              # 批量抓取 Insider x64 源池
```

`--insider` 可强制只查 Insider 索引；无 `virtualSize` 的条目由 `msdl_candidate_urls` 按 `onMultiDownloadClick`
规则生成候选并由 `download_verified` 逐个校验 SHA-256。

Insider 数据集的 URL 规则（`winbindex.js` 的 `run` / `djb2Hash`）：

```text
https://m417z.com/winbindex-data-insider/by_filename_compressed/<XX>/<文件名>.json.gz
XX = (djb2Hash(文件名) & 0xFF) 的两位小写十六进制；djb2 初值 5381，逐字符 hash = hash * 33 + charCode
```

对本 DLL 算得 `XX = 0a`；该分片共 188 条（与主数据集重叠 19 条），其中 162 条带 `virtualSize`，
133 条不在当前布局表（111 条可直接下载），是后续扩充布局表的公开来源。

MSDL 下载链接由 `winbindex.js!makeSymbolServerUrl` 给出，与项目工具 `msdl_symbol_url` 一致：

```text
https://msdl.microsoft.com/download/symbols/<文件名>/<timestamp:08X><virtualSize:X>/<文件名>
```

`dc7d7ea4...` 在 Insider 索引中的 `fileInfo` 为 `size: 282624`、`timestamp: 1665767007`（`6349965F`）、
`virtualSize: 286720`（`0x46000`）、`lastSectionVirtualAddress: 282624`、`lastSectionPointerToRawData: 278528`，
且归属 `Windows 11 Insider Preview Feature Update (26320.10270)`（INF 版本 `10.0.26100.10270`）。
因此 **Winbindex Insider 页面本身就有精确 Download 按钮**，无需枚举：

```bash
curl -fL -o target.dll \
  "https://msdl.microsoft.com/download/symbols/microsoft.bluetooth.profiles.hidovergatt.dll/6349965F46000/microsoft.bluetooth.profiles.hidovergatt.dll"
python3 hogp-layout/hogp_layout_tool.py probe target.dll --json
```

实测下载 282624 B，SHA-256 与 #224 的 `dc7d7ea4932b967f25d95d5761cf3b65a04bae07c06c1127f5da98c0a43c56ab` 完全一致。
注意 `SizeOfImage` 取自 PE 可选头的 `virtualSize`，通常不等于文件 `size`；**禁止用文件 size 直接拼 URL**。

仅当索引条目缺少 `virtualSize` 但仍有 `size` + `lastSectionPointerToRawData` + `lastSectionVirtualAddress` 时，
Winbindex 前端才走 `onMultiDownloadClick` 生成「Several download link candidates」列表（源自 DeltaDownloader 算法）：

```text
sizeOfImage     = align_up(lastSectionVirtualAddress + (size - lastSectionPointerToRawData), 0x1000)
lowestSizeOfImage = lastSectionVirtualAddress + 0x1000
候选：sizeOfImage, sizeOfImage - 0x1000, ... , lowestSizeOfImage
```

逐个下载并**立即校验 SHA-256**，命中目标哈希才算闭环；不命中说明 MSDL 键碰撞，不能写入布局表。
若上述 section 字段也缺失，只能固定 `timestamp` 枚举合理的 `SizeOfImage` 区间（步进 `0x1000`）并用 SHA-256 过滤，
成本更高且仍可能彻底无解（见 [gaps.md](gaps.md) 中对剩余 2 条缺口的枚举实测）。

**架构守卫**：Insider 数据集按 SHA-256 索引，混杂 `machineType = 34404`（AMD64，95 条）、
`43620`（ARM64，88 条）与 `332`（i386，5 条）；本项目的布局表只覆盖 x64。
`fetch` / `sync` / `probe` / `hogp_msdl_harvest.py` 均强制过滤或拒绝非 `0x8664` 条目，
避免把 ARM64 的 PDB RVA 与反汇编偏移误当作 x64 布局（ARM64 字节用 x64 模式反汇编会得到乱码）。
实测 Insider 的 95 条 x64 中 55 条已在布局表，剩余 40 条缺口有 26 条可通过精确 MSDL 键获取并 probe，
其余为撞库或下载失败；这 26 条的 MAC 偏移仍需逐条反汇编确认后方可入表。

## 4. 已知陷阱

- **MSDL 符号服务器键冲突**：微软按 `PE timestamp + virtualSize` 索引 DLL，多个构建可能共用同一键。  
  例如 Winbindex 中 `10.0.19041.3570` 与 `10.0.19041.3636` 都指向 `F751510334000`，实测下载到的是  
  `aa5b49cc...`（`10.0.19041.4170`）。`fetch` 会强制校验 SHA-256 并拒绝不匹配的文件；  
  手工下载时也必须校验，否则会把错误 RVA/偏移写入布局表。
  反过来，撞库实际返回的 DLL 本身可能也是尚未收录的版本（例如 `5207616c...` 撞库返回 `3680e91f...` / `10.0.22621.1578`），
  校验其真实 SHA-256 后可直接 `probe` 并作为新布局收录。
- **Winbindex 不是全集**：布局表目前有 142 条，与 Winbindex x64 的 69 条重叠 67 条（另有较新的 26100/28000/29591 构建及 issue #224 的 26100.8941 Insider 构建）。  
  Winbindex 中剩余 2 条均因 MSDL 键冲突或 KB 下架无法直接拿到精确 DLL；2 条已在布局表对应分支位置留下  
  `? … INFERRED` 候选注释，方便定位缺口，但**未经真实 DLL 验证前不可作为运行时布局**。
- **`.mui` 不是 DLL**：附件中只有语言资源文件（约 4KB）时无法分析，必须索取 DLL 本体。
- **累积更新 MSU/CAB 里多为 PA30 增量，但可用同分支真实 DLL 还原**：对 Win10 19041/18362/17763 等多个 KB 的 MSU  
  逐层解包后，命中的 `microsoft.bluetooth.profiles.hidovergatt.dll` 基本都是 3–7 KB 的 `PA30` 差分块；  
  `DELTA_HEADER_INFO` 只记录目标大小/时间/MD5，不含基线哈希，传空源必然失败。   
  但实测 `msdelta.dll!ApplyDeltaB` **不要求精确基线**：拿同分支、尺寸接近的任意真实 DLL 作源，只要输出 MD5 与头中  
  `TargetHash` 一致，即还原出完整 PE（如 `19dc8cb5…` / 19041.1 与 `68347e2a…` / 19041.3636 就是这样还原的）。  
  还原后必须校验 SHA-256 与 `probe` 解析 PDB，才能写入布局表；不要直接用未校验的输出。  
  实操顺序：先把 Winbindex 全部 MSDL URL 下载一遍，**不论是否撞库都按真实 SHA-256 保留所有真实 PE**（`fetch` 默认会删除撞库文件，批量场景需另行保留），  
  用扩充后的源池迭代匹配从 Catalog MSU 解出的 PA30；Win11 的 LCU CAB 通常不含 `hidovergatt` 条目，优先处理 Win10 分支的 KB。
- **无公开 PDB 的兜底**：若微软符号服务器上没有对应 PDB，需定位 `HogpGattAdapter::OnReportValueChanged` 入口并沿入口对 `this` 的 6 字节 MAC 读取确定 `AddressOffset`。  
  实测高效做法（`10.0.28000.1896`）：取同分支能被 PDB 精确解析的最近版本（`28000.2179`），以其函数起始字节在目标 `.text` 上做滑动差异比对，  
  再用 `.pdata` 的 `RUNTIME_FUNCTION.BeginAddress` 校验函数入口，最后用反汇编 `[this + disp]` 统计交叉验证 MAC 偏移；三重一致后记录依据再入表。
