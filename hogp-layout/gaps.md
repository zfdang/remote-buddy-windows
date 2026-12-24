# HOGP 布局缺口清单与后续扩展

本文记录 `HidOverGattLayouts.cs` 相对于 Winbindex x64 索引的已知缺口，以及后续收到新的
`microsoft.bluetooth.profiles.hidovergatt.dll` 时如何扩展布局表与 PA30 还原源池。

> 解析原理、MSDL 撞库与版本/哈希矛盾处理见 [maintenance.md](maintenance.md)。
> 布局表内 `? … INFERRED` 行是未验证的位置推断，**不得**直接当作运行时布局。

## 当前状态

- 布局表共 135 条；Winbindex x64 共 69 条，重叠 61 条，缺口 8 条。
- 其中 5 条在布局表对应分支位置留有 `? … INFERRED` 未验证候选。
- 本地真实 PE 源池不入库：按真实 SHA-256 保存所有可获取的完整 DLL（含 MSDL 撞库返回的其他版本）。

## 缺口分类

- **A**：已拿到真实 PE，卡在布局参数确认（MAC 偏移为 40 而非 8/24，或 PDB 404）。
- **B**：已有 PA30 差分块且 `TargetHash` 已知，但源池里找不到能产出该 MD5 的源。
- **C**：Win10 分支且仍有未尝试的 Catalog KB，可继续提取 PA30 并本地匹配。
- **D**：Win11 LCU CAB 不含 `hidovergatt` 条目，或为原版 RTM 基线，只能从原版镜像或用户机器获取。

## 缺口清单（按分支 → patch 顺序）

| 分类 | 分支 | 版本 | SHA-256 | MD5 | 大小 | KB 数 | 推断候选（未验证） |
| --- | --- | --- | --- | --- | ---: | ---: | --- |
| C | 15063 | 10.0.15063.2614 | `95f679f4439cbb5104f30b930994df630c38ac56942bcebecd298e66f67baf90` | `f7bb2164fef18b07bf35465db7ab5783` | 177152 | 3 | - |
| C | 16299 | 10.0.16299.248 | `0f19180e29c13789929d2a5728b6d98d01b45af5dd09e22c2e48dbbc0501d6d9` | `700da4e1f2bd99854f179c2390269eab` | 176128 | 1 | 0xF04C,24 (EDGE) |
| C | 19041 | 10.0.19041.3570 | `e74b913a4603d8a52ad5e0046839c7937cff2d75cb7c03f8c0c92bd6941f3d03` | `aac468629d103fdd8e77574e3cc86feb` | 194560 | 1 | 0xF1B8,24 (SAME) |
| D | 22000 | 10.0.22000.653 | `cf1a68e877f582b64fcd47a615e43450e79e962395c5b09c595de2f6efefeb4f` | `0be4b653063f2945266bf9cc6b517a5d` | 221184 | 35 | 0x135C4,24 (EDGE) |
| D | 22621 | 10.0.22621.5331 | `d0130d9960c52cdeb10379102a09d050fb926e676eec675972243ce2ccd622b6` | `53cb236b02a51253fb2d8fde5556ce48` | 237568 | 2 | 0x12FCC,24 (DIFF) |
| D | 22621 | 10.0.22621.5840 | `5207616c61e263c08cd0a3576c0c911a6605bb22beb6ac922f987aeb096b8596` | `cf842fbf2dffb50008899c3406f17388` | 212992 | 24 | 0x1312C,24 (DIFF) |
| A | no-version | (no version) | `e1a9914ca86c214326466a8c5e4634b0f0654d8b96b4aedca39ebeee1e10bb0a` | `-` | 249856 | 2 | - |
| D | no-version | (no version) | `e8e9af097de4f5665616aeda11d4a91e95836a6742da39a3d4bb6e94d1c811ed` | `ebe7b3da067e6f10e713dc60fc6ea76f` | 221184 | 1 | - |

## PA30 差分状态

微软累积更新里的 `microsoft.bluetooth.profiles.hidovergatt.dll` 多为 3–7 KB 的 `PA30` 差分块。
`DELTA_HEADER_INFO` 只记录目标大小与 `TargetHash`（目标 MD5），不含基线哈希；
实测 `msdelta.dll!ApplyDeltaB` 不要求精确基线，用同分支、尺寸接近的任意真实 DLL 作源，
只要输出 MD5 等于 `TargetHash`，即还原出微软官方目标 DLL 的精确字节。

已还原并验证入表 9 条：

| SHA-256 | 版本 | RVA / MAC 偏移 |
| --- | --- | --- |
| `19dc8cb52c2bdf577bfc9451719f7bfd267671dbf501a56ad58eb903f8426c20` | 10.0.19041.1 | `0xF1B8` / 24 |
| `68347e2a71a5204066be5dc2533de9b139c32265e5a8ad31323ef1388e754a83` | 10.0.19041.3636 (issue #207) | `0xF1B8` / 24 |
| `8d8f902eba79fca768442b562a43a986b5c5c2b7088f78e7a865e6525fb0f7f1` | 10.0.19041.4355 | `0xF1B8` / 24 |
| `2f8c0e79c97c3db304306413b638e1feb36463e1566b15728dc6aeded7d0e081` | 10.0.19041.5848 | `0xF378` / 24 |
| `82ce390cfa5b9f8cc8f37fd5d3bec8ab54f00952e1cc69235eb2a7eda341a67b` | 10.0.17763.1 | `0xCD80` / 24 |
| `89779c75ebd3941ef2989281a9f8c9b7b1a6a9d35115be26accb5ad025d1605d` | 10.0.17763.7309 | `0xCD40` / 24 |
| `b2a4ae4829ae36991ef334ded3c2fe0ee89f4185c2e625954a5bf652120f8451` | (no version) | `0xCD40` / 24 |
| `c2df20af84831d4a11ed2223bbd5a3b2f0b6dfa5ce2b8125a5c14d6abb182e61` | 10.0.18362.1 | `0xEBC4` / 24 |
| `74cec06c599ccea1d113efd8b29a9487f01099a7168de59f0a02a4bdeac2c5c4` | 10.0.18362.1316 | `0xEB64` / 24 |

仓库内 14 个 PA30 差分块（9 个唯一目标）现已全部还原；18362 分支由原版 ISO 提供基线后链式解开。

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
- Win11 的 LCU CAB 实测不含 `hidovergatt` 条目；Win10 的 CAB 通常给出 `PA30` 差分块。
- Microsoft Update Catalog 上较早的 KB 多已下架（返回 "We did not find any results"）。
- UUP 原版安装 ESD 中的该驱动停在分支 RTM 基线，不随 LCU 更新；但同清单的 `.psf` 带 LCU PA30 差分块，见下条。
- Archive.org 的 Win10 ISO 用 aria2c 8 线程实测 7.6–44 MiB/s，可用于获取 UUP 清单已失效的 RTM 基线（如 15063.0、18362.1）。
- 15063 分支已由原版 ISO + PDB 反汇编确认：MAC 所在对象位于 `this+0xC0`（15063.0/296）与 `this+0xC8`（15063.502），
  是单层偏移 192/200，与 16299.15 的 `this+0x18` 对应基本块逐指令一致，无需改动运行时 Hook。
- UUP 累积更新的 `.psf`（PSTREAM）含每个 LCU 的 `f\microsoft.bluetooth.profiles.hidovergatt.dll` PA30 差分块
  （1–20 KB，位于 manifest 的 `RAW` 段）；用 HTTP Range 仅取 2.5 MB 头解 manifest.cix.xml 再取差分块，
  例：`amd64_dual_hidbthle.inf_...\f\microsoft.bluetooth.profiles.hidovergatt.dll`；
  以同分支基线 `ApplyDeltaB` 并校验 `TargetHash` 即可精确还原 Win11 LCU DLL（9 条已验证入表）。
