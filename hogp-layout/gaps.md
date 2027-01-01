# HOGP 布局缺口清单与后续扩展

本文记录 `HidOverGattLayouts.cs` 相对于 Winbindex x64 索引的已知缺口，以及后续收到新的
`microsoft.bluetooth.profiles.hidovergatt.dll` 时如何扩展布局表与 PA30 还原源池。

> 解析原理、MSDL 撞库与版本/哈希矛盾处理见 [maintenance.md](maintenance.md)。
> 布局表内 `? … INFERRED` 行是未验证的位置推断，**不得**直接当作运行时布局。

## 当前状态

- 布局表共 142 条；Winbindex x64 共 69 条，重叠 67 条，缺口 2 条；另含 issue #224 的 `10.0.26100.8941`（Insider 26320.10270，MSDL 键 `6349965F46000`）。
- 2 条缺口均在布局表对应分支位置留有 `? … INFERRED` 未验证候选。
- 本地真实 PE 源池不入库：按真实 SHA-256 保存所有可获取的完整 DLL（含 MSDL 撞库返回的其他版本）。

## 缺口分类

- **A**：已拿到真实 PE，卡在布局参数确认（MAC 偏移为 40 而非 8/24，或 PDB 404）。
- **B**：已有 PA30 差分块且 `TargetHash` 已知，但源池里找不到能产出该 MD5 的源。
- **C**：Win10 分支且仍有未尝试的 Catalog KB，可继续提取 PA30 并本地匹配。
- **D**：Win11 LCU CAB 不含 `hidovergatt` 条目，或为原版 RTM 基线，只能从原版镜像或用户机器获取。

## 缺口清单（按分支 → patch 顺序）

| 分类 | 分支 | 版本 | SHA-256 | MD5 | 大小 | KB 数 | 推断候选（未验证） |
| --- | --- | --- | --- | --- | ---: | ---: | --- |
| C | 15063 | 10.0.15063.2614 | `95f679f4439cbb5104f30b930994df630c38ac56942bcebecd298e66f67baf90` | `f7bb2164fef18b07bf35465db7ab5783` | 177152 | 3 | 0x1243C,200 (EDGE) |
| C | 16299 | 10.0.16299.248 | `0f19180e29c13789929d2a5728b6d98d01b45af5dd09e22c2e48dbbc0501d6d9` | `700da4e1f2bd99854f179c2390269eab` | 176128 | 1 | 0xF038,24 (DIFF) |

## PA30 差分状态

微软累积更新里的 `microsoft.bluetooth.profiles.hidovergatt.dll` 多为 3–7 KB 的 `PA30` 差分块。
`DELTA_HEADER_INFO` 只记录目标大小与 `TargetHash`（目标 MD5），不含基线哈希；
实测 `msdelta.dll!ApplyDeltaB` 不要求精确基线，用同分支、尺寸接近的任意真实 DLL 作源，
只要输出 MD5 等于 `TargetHash`，即还原出微软官方目标 DLL 的精确字节。

已还原并验证入表 11 条：

| SHA-256 | 版本 | RVA / MAC 偏移 |
| --- | --- | --- |
| `e74b913a4603d8a52ad5e0046839c7937cff2d75cb7c03f8c0c92bd6941f3d03` | 10.0.19041.3570 (KB5031356) | `0xF1B8` / 24 |
| `e8e9af097de4f5665616aeda11d4a91e95836a6742da39a3d4bb6e94d1c811ed` | 10.0.22000.652 (KB5012643) | `0x135C4` / 24 |
| `19dc8cb52c2bdf577bfc9451719f7bfd267671dbf501a56ad58eb903f8426c20` | 10.0.19041.1 | `0xF1B8` / 24 |
| `68347e2a71a5204066be5dc2533de9b139c32265e5a8ad31323ef1388e754a83` | 10.0.19041.3636 (issue #207) | `0xF1B8` / 24 |
| `8d8f902eba79fca768442b562a43a986b5c5c2b7088f78e7a865e6525fb0f7f1` | 10.0.19041.4355 | `0xF1B8` / 24 |
| `2f8c0e79c97c3db304306413b638e1feb36463e1566b15728dc6aeded7d0e081` | 10.0.19041.5848 | `0xF378` / 24 |
| `82ce390cfa5b9f8cc8f37fd5d3bec8ab54f00952e1cc69235eb2a7eda341a67b` | 10.0.17763.1 | `0xCD80` / 24 |
| `89779c75ebd3941ef2989281a9f8c9b7b1a6a9d35115be26accb5ad025d1605d` | 10.0.17763.7309 | `0xCD40` / 24 |
| `b2a4ae4829ae36991ef334ded3c2fe0ee89f4185c2e625954a5bf652120f8451` | (no version) | `0xCD40` / 24 |
| `c2df20af84831d4a11ed2223bbd5a3b2f0b6dfa5ce2b8125a5c14d6abb182e61` | 10.0.18362.1 | `0xEBC4` / 24 |
| `74cec06c599ccea1d113efd8b29a9487f01099a7168de59f0a02a4bdeac2c5c4` | 10.0.18362.1316 | `0xEB64` / 24 |

仓库内 19 个 PA30 差分块（14 个唯一目标）现已全部还原；18362 分支由原版 ISO 提供基线后链式解开。

## 收到新 DLL 时的扩展步骤

1. **校验身份**：确认文件是完整 PE DLL（`MZ` + `PE\0\0`，Optional Header 的 `Characteristics` 含 `IMAGE_FILE_DLL = 0x2000`），
   计算真实 SHA-256；不要依赖文件名或 `File version`（issue #207 曾出现版本笔误）。
2. **解析布局**：`python3 hogp-layout/hogp_layout_tool.py probe <dll> --json`，从微软公开 PDB 解析精确 RVA，
   结合反汇编确认 MAC 偏移（8 或 24）。
3. **入表**：若 SHA-256 命中上表缺口，按「Windows release / 构建分支 → patch」插入 `HidOverGattLayouts.cs` 对应分组，
   移除对应 `? … INFERRED` 行，补充 `WudfHidTapTests.cs` 回归断言，编译并运行 `WudfHidTap` 测试。
4. **扩充源池并链式还原**：无论新 DLL 是否命中缺口，都按真实 SHA-256 保留到源池，
   运行 `python3 hogp-layout/hogp_pa30_match.py <源池目录> <PA30目录...>` 迭代匹配；
   新增的 18362.1 基线正是这样解开 18362.1316 的。
5. **批量扩充源池**：需要重新扫描全量 Winbindex 时运行 `python3 hogp-layout/hogp_msdl_harvest.py`，
   它会下载全部 MSDL URL 并**保留撞库返回的真实 PE**（`hogp_layout_tool.py fetch` 默认会删除撞库文件）。
6. **无公开 PDB 的兜底**：按 [maintenance.md](maintenance.md) 的反汇编流程人工定位
   `HogpGattAdapter::OnReportValueChanged` 与 `this + AddressOffset` 的 6 字节 MAC 读取，记录依据后再入表。

## 已验证的获取边界

- Winbindex 69 条 MSDL URL：39 条精确命中、29 条键碰撞、1 条连接失败；碰撞返回的真实 PE 仍是有价值的还原源。
- **同版本号可能有多个二进制**：issue #293 用户报告（22H2 build 19045.4353）的 `74ec855cbe12ab…`
  File version 也是 `10.0.19041.1`，但 SHA-256 与基线 `19dc8cb5…` 不同——版本资源字符串不足以区分构建，
  入表必须以 SHA-256 为准。该 DLL 由公开 PDB（`Microsoft.Bluetooth.Profiles.HidOverGatt.pdb`，
  GUID `b4666658-9c25-51b1-bb8b-a61839684b29`）精确解析 RVA `0xF1B8`，反汇编 `mov rax, [r13+0x18]`
  两处确认 MAC 偏移 24，与基线布局一致。
- Win11 的 LCU CAB 实测不含 `hidovergatt` 条目；Win10 的 CAB 通常给出 `PA30` 差分块。
- Microsoft Update Catalog 上较早的 KB 多已下架（返回 "We did not find any results"）。
- UUP 原版安装 ESD 中的该驱动停在分支 RTM 基线，不随 LCU 更新；但同清单的 `.psf` 带 LCU PA30 差分块，见下条。
- Archive.org 的 Win10 ISO 用 aria2c 8 线程实测 7.6–44 MiB/s，可用于获取 UUP 清单已失效的 RTM 基线（如 15063.0、18362.1）。
- 15063 分支已由原版 ISO + PDB 反汇编确认：MAC 所在对象位于 `this+0xC0`（15063.0/296）与 `this+0xC8`（15063.502），
  是单层偏移 192/200，与 16299.15 的 `this+0x18` 对应基本块逐指令一致，无需改动运行时 Hook。
- UUP 累积更新的 `.psf`（PSTREAM）含每个 LCU 的 `f\microsoft.bluetooth.profiles.hidovergatt.dll` PA30 差分块
  （1–20 KB，位于 manifest 的 `RAW` 段）；用 HTTP Range 仅取 2.5 MB 头解 manifest.cix.xml 再取差分块，
  例：`amd64_dual_hidbthle.inf_...\f\microsoft.bluetooth.profiles.hidovergatt.dll`；
  以同分支基线 `ApplyDeltaB` 并校验 `TargetHash` 即可精确还原 Win11 LCU DLL（12 条已验证入表）。
- UUP 清单已下架的 build 仍可通过**邻近在线 build 的 `.psf`** 精确还原：LCU 具有累积性，
  目标是 `10.0.22000.653` / `22621.5331` / `22621.5840` 的 DLL 分别嵌在 UUP build
  `22000.675`（KB5013943）、`22621.5335`（KB5058405）、`22621.5909`（KB5065431）的 `.psf` 中，
  用 `DELTA_HEADER_INFO.TargetHash`（MD5）筛选 RAW 块后 `ApplyDeltaB` + SHA-256 双重校验，3/3 命中。
  注意此前的 `INFERRED` 猜测中 `22621.5331` 与 `22621.5840` 的 RVA 均猜反，实测分别为 `0x1312C` 与 `0x12FCC`。
- `10.0.28000.1896`（`e1a9914c…`）：MSDL 键 `B1EDDA4F3E000` 精确命中目标 SHA-256，但该 PDB 为 404；
  用同分支 PDB 已验证的 `28000.2179`（`cf80fe81…`，`0x1828C` / 24）在 `.text` 上滑动比对函数体字节，
  最佳位置 `0x1826C`（前 0x500 字节仅 39 处差异），`.pdata` 的 `RUNTIME_FUNCTION` 精确起于 `0x1826C`，
  反汇编 `[this + disp]` 统计给出 24；入口 RVA `0x1826C` 与 MAC 偏移 24 三重交叉确认后入表。
- `10.0.22000.652`（`e8e9af09…`）：UUP build `22000.652`（UUID `3882dff7-dd42-49c4-a51d-ce45db4dc37c`）
  的 `.psf`（`Windows10.0-KB5012643-x64.psf`）manifest 中 RAW PA30（262 B，`05194509…`）的
  `TargetHash` MD5 即 `ebe7b3da…`，`ApplyDeltaB` + SHA-256 双重校验还原，PDB 精确 RVA `0x135C4` / 24。
- Win10 UUP 的 `KB*.cab` 需要**递归解包**：顶层 CAB 内还有 `Cab_1_for_KB*_PSFX.cab` 等嵌套 CAB，
  真正的 `PA30` 差分块以哈希或 INF 节名存放在内层。`10.0.19041.3570`（`e74b913a…`，KB5031356）
  即从 UUP build `19045.3570` 的 `KB5031356` 内层 CAB `Cab_1_for_KB5031356_PSFX.cab` 中取 3273 B PA30
  （`4f2bb6bf…`，`TargetHash` MD5 `aac46862…`），`ApplyDeltaB` + SHA-256 双重校验还原，PDB 精确 RVA `0xF1B8` / 24。
- 剩余 2 条 Win10 缺口（`15063.2614` / `16299.248`）的 Catalog KB 已全部下架；
  Win10 的 UUP build 无 `.psf`，其 `Microsoft-Windows-Client-Desktop-Required-Package.ESD` 只含分支 RTM 基线
  （如 `19045.3570` ESD 解出 `19dc8cb5…` / `10.0.19041.1`）；MSDL 分别撞库返回
  `b602b39c…`（15063 同键真实 PE，PDB RVA `0x1243C`，函数体与 `15063.502` 仅 2 字节差异、`[this + disp]` 统计一致，
  版本未知故暂不入表）、`d484bf2d…`（`16299.251`）；`KB4074588` 外层 CAB 可见 `dual_hidbthle.inf_10.0.16299.248`
  manifest，但尚未定位到 `700da4e1…` 对应的 PA30 块。
  这 2 条仍需用户提供 DLL 本体或留存的 MSU 才能验证入表。
- **Winbindex Insider 数据集**（`https://m417z.com/winbindex-data-insider/by_filename_compressed/0a/microsoft.bluetooth.profiles.hidovergatt.dll.json.gz`，
  `0a` = `(djb2Hash(文件名) & 0xFF)`）2026-11 快照共 178 条，x64 90 条；与布局表重叠 76 条，14 条 x64 缺口中
  仅 `0acd5de16710…` 可按精确 MSDL 键（`B5C49B0548000`）下载并 PDB 解析：RVA `0x1B704`，反汇编 `mov rax, [r13+8]` ×3
  确认 MAC 偏移 8，布局与已收录的 `c5ccb01d…`（`10.0.29712.1000`）一致。该 DLL 无 PE 版本资源，
  运行时 `BuildVersion` 取 Winbindex 关联的 INF `assemblyIdentity` 版本 `10.0.29712.1013`（Insider build 29712.1013）。
  其余 13 条精确 MSDL 键均返回 404（撞库/Insider 文件已下架），需用户提供 DLL 本体才能入表。
  此前快照为 188 条（x64 95 条）；issue #224 的 `10.0.26100.8941`（`dc7d7ea4...` / `6349965F46000` / 26320.10270）亦来自该数据集。
  获取流程已规范化进 `hogp_layout_tool.py fetch`（自动回退 Insider）与 `sync --insider` / `hogp_msdl_harvest.py --insider`，
  详见 [maintenance.md](maintenance.md) 第 3 节。
- **剩余 2 条缺口的 Insider + MSDL 枚举实测（均无解）**：`95f679f4...`（15063.2614）与 `0f19180e...`（16299.248）
  在 Insider 分片中均无条目；主 x64 索引已给出精确 `virtualSize`（两者均 `0x2F000`），但精确 MSDL 键仅撞库返回
  `b602b39c...` 与 `d484bf2d...`。固定各自 timestamp 枚举 `SizeOfImage = 0x10000..0x7F000`（步进 `0x1000`，
  共 224 个 URL），仅命中上述 2 个撞库文件，无目标 SHA-256。在微软补传符号或用户提供 DLL/MSU 前，这 2 条无法通过公开 MSDL 获取。
