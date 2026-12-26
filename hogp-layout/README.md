# HOGP 布局维护

本目录集中存放用于**生成和维护** `microsoft.bluetooth.profiles.hidovergatt.dll`（x64）布局表的
工具、文档与数据。运行时表 `HidOverGattLayouts.cs` 属于平台项目代码，保持在原位不动：

- 运行时布局表：[`src/RemoteBuddy.Platform.Windows/Input/HidOverGattLayouts.cs`](../src/RemoteBuddy.Platform.Windows/Input/HidOverGattLayouts.cs)
  `SHA-256 → (OnReportValueChanged RVA, this + AddressOffset, BuildVersion)`，
  按 Windows release / 构建分支 → patch 分组，运行时仍按 SHA-256 O(1) 精确查表。
- 回归测试：[`src/RemoteBuddy.Tests/WudfHidTapTests.cs`](../src/RemoteBuddy.Tests/WudfHidTapTests.cs)

## 文档

- [maintenance.md](maintenance.md)：维护流程、PDB 精确 RVA 解析、Winbindex Insider 数据集与 MSDL 候选链接、MSDL 撞库、PA30 还原、无 PDB 兜底。
- [gaps.md](gaps.md)：Winbindex 剩余缺口清单、PA30 状态、收到新 DLL 时的扩展步骤。

## 工具

```bash
# 查看 DLL 的哈希、PDB 符号 RVA、MAC 偏移提示，并与现有布局表比对
python3 hogp-layout/hogp_layout_tool.py probe <dll-path> [--pdb <pdb-path>] [--json]

# 按 SHA-256 从 Winbindex 主 x64 → Insider 索引 + 微软符号服务器下载 DLL，校验哈希后自动 probe
python3 hogp-layout/hogp_layout_tool.py fetch <sha256> [--dir <cache-dir>] [--insider]

# 列出 Winbindex x64 索引与内置布局表的差异（--insider 切到 Insider 数据集）
python3 hogp-layout/hogp_layout_tool.py sync [--branch 19041] [--insider]

# 由 probe 的 JSON 生成可直接粘贴到 HidOverGattLayouts.cs 的条目
python3 hogp-layout/hogp_layout_tool.py emit <probe.json> [<probe.json> ...]

# 批量拉取 Winbindex 全部 x64 MSDL URL，保留撞库返回的真实 PE 以扩充源池
python3 hogp-layout/hogp_msdl_harvest.py [--cache <cache-dir>] [--insider]

# 用本地真实 PE 源池迭代匹配 PA30 差分块，按 TargetHash 校验并还原完整 DLL（Windows）
python3 hogp-layout/hogp_pa30_match.py <source-dir> <patch-dir> [<patch-dir> ...]

# 按分支位置为 Winbindex 尚未解析的版本生成未验证推断候选 -> data/inferred.json
python3 hogp-layout/infer_gaps.py

# 重新生成 HidOverGattLayouts.cs 的分组注释（--check 只校验不写）
python3 hogp-layout/format_layout.py [--check]
```

## 数据（data/）

- `winbindex-hogp.json.gz`：Winbindex x64 索引快照（69 条 SHA-256、版本、MD5、MSDL 键、KB 列表）。
- `pa30/`：从 Microsoft Update Catalog 的 MSU/CAB 中提取的 PA30 差分块，按真实 SHA-256 命名。
- `pa30-index.json`：每个 PA30 的 SHA-256、大小、目标 MD5/大小、对应 Winbindex 版本与是否已入表。
- `kb-manifest.json`：已尝试的 KB 清单（按批次分组），便于后续跳过已下架条目。
- `inferred.json`：未验证的位置推断候选（2 条），仅用于生成注释与定位缺口。

> 布局表内的 `? … INFERRED` 行是未验证的位置推断，**不得**直接作为运行时表项；
> 必须拿到真实 DLL 并经 PDB 精确 RVA + 反汇编偏移确认后才能入表。
