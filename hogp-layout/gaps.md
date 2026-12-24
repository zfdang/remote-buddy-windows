# HOGP 布局缺口清单与后续扩展

本文记录 `HidOverGattLayouts.cs` 相对于 Winbindex x64 索引的已知缺口，以及后续收到新的
`microsoft.bluetooth.profiles.hidovergatt.dll` 时如何扩展布局表与 PA30 还原源池。

> 解析原理、MSDL 撞库与版本/哈希矛盾处理见 [hogp-layout-maintenance.md](hogp-layout-maintenance.md)。
> 布局表内 `? … INFERRED` 行是未验证的位置推断，**不得**直接当作运行时布局。

## 当前状态

- 布局表共 117 条；Winbindex x64 共 69 条，重叠 43 条，缺口 26 条。
- 其中 20 条在布局表对应分支位置留有 `? … INFERRED` 未验证候选。
- 本地真实 PE 源池不入库：按真实 SHA-256 保存所有可获取的完整 DLL（含 MSDL 撞库返回的其他版本）。

## 缺口分类

- **A**：已拿到真实 PE，卡在布局参数确认（MAC 偏移为 40 而非 8/24，或 PDB 404）。
- **B**：已有 PA30 差分块且 `TargetHash` 已知，但源池里找不到能产出该 MD5 的源。
- **C**：Win10 分支且仍有未尝试的 Catalog KB，可继续提取 PA30 并本地匹配。
- **D**：Win11 LCU CAB 不含 `hidovergatt` 条目，或为原版 RTM 基线，只能从原版镜像或用户机器获取。

## 缺口清单（按分支 → patch 顺序）

| 分类 | 分支 | 版本 | SHA-256 | MD5 | 大小 | KB 数 | 推断候选（未验证） |
| --- | --- | --- | --- | --- | ---: | ---: | --- |
| D | 15063 | 10.0.15063.0 | `5ec15392c44f0fe0c25f1e36913d0b5671cc8a11acc7e30cba54be43d9536f13` | `50df4bbfa930829c37c026c17fb21ba9` | 164864 | 0 | - |
| A | 15063 | 10.0.15063.296 | `67ac3125ed992f0cea155c1eaa3c75f3bd377f4b338a2b86fe8c0223b59a20aa` | `fd2905117390b992553c49a12badbe5c` | 176640 | 5 | - |
| A | 15063 | 10.0.15063.502 | `c0b66927de04017e2fac7397d44574fb225243031e7d9a4f8bd8f65ee892fb3e` | `8b6d60b904084ccec3c2f44778b87295` | 177152 | 63 | - |
| C | 15063 | 10.0.15063.2614 | `95f679f4439cbb5104f30b930994df630c38ac56942bcebecd298e66f67baf90` | `f7bb2164fef18b07bf35465db7ab5783` | 177152 | 3 | - |
| D | 16299 | 10.0.16299.15 | `777855f4af15742eeb825b151ad87aaca57e3fdae80cfa6978dc76d1dd327137` | `18b302dd5b0bbdf80870760544ee0dea` | 176128 | 0 | 0xF04C,24 (EDGE) |
| C | 16299 | 10.0.16299.248 | `0f19180e29c13789929d2a5728b6d98d01b45af5dd09e22c2e48dbbc0501d6d9` | `700da4e1f2bd99854f179c2390269eab` | 176128 | 1 | 0xF04C,24 (EDGE) |
| B | 18362 | 10.0.18362.1 | `c2df20af84831d4a11ed2223bbd5a3b2f0b6dfa5ce2b8125a5c14d6abb182e61` | `e8575f65e0d8e5a2ec5485bce538f4c4` | 207360 | 0 | 0xEB64,24 (EDGE) |
| B | 18362 | 10.0.18362.1316 | `74cec06c599ccea1d113efd8b29a9487f01099a7168de59f0a02a4bdeac2c5c4` | `cc77f5c5780ae4eb3c8e80b30313cc9b` | 207360 | 31 | 0xEB64,24 (EDGE) |
| C | 19041 | 10.0.19041.3570 | `e74b913a4603d8a52ad5e0046839c7937cff2d75cb7c03f8c0c92bd6941f3d03` | `aac468629d103fdd8e77574e3cc86feb` | 194560 | 1 | 0xF1B8,24 (SAME) |
| C | 19041 | 10.0.19041.5848 | `2f8c0e79c97c3db304306413b638e1feb36463e1566b15728dc6aeded7d0e081` | `9c78bfa02f05f087d86fa0a71ebfe01d` | 219136 | 36 | 0xF1B8,24 (DIFF) |
| D | 22000 | 10.0.22000.1 | `7f8b32d7c9871957a6432f28cb7181c2cb72dbe84e49d7fb7966a340210fca3f` | `34e3581ace7786dd669b609798b81629` | 221184 | 0 | 0x135C4,24 (EDGE) |
| D | 22000 | 10.0.22000.653 | `cf1a68e877f582b64fcd47a615e43450e79e962395c5b09c595de2f6efefeb4f` | `0be4b653063f2945266bf9cc6b517a5d` | 221184 | 35 | 0x135C4,24 (EDGE) |
| D | 22000 | 10.0.22000.2600 | `15b4e485a0bb9bf06e875e95178f14f8c4842b8a450f220a87b111a9cc144a1d` | `be251d952a7eb9189f548d42a69d5b2b` | 221184 | 12 | 0x135C4,24 (SAME) |
| D | 22621 | 10.0.22621.1 | `2e34a54990c8be86e7cb4f8b490ad63fb6ffbeb0df1f2d86337a6cc9591ebcef` | `f213ea0903737639e9e57247fc8d8c79` | 212992 | 0 | 0x12C48,24 (EDGE) |
| D | 22621 | 10.0.22621.1778 | `8df2a48a4328e6766fa15eaaf0505eeaebc811b2363b3a2f7914b2543c6684eb` | `e50e416f26abeb92302b9ea487cfc381` | 212992 | 4 | 0x12FCC,24 (DIFF) |
| D | 22621 | 10.0.22621.2070 | `d99ee0ae76e7fa3e0dbb308d16a14090ec57c1218edf15071c062244db737fea` | `4208989e52357a9eed45084e8b784032` | 212992 | 6 | 0x12C48,24 (SAME) |
| D | 22621 | 10.0.22621.2506 | `5b9d2af3b1c8170b46da67830a8cf012b9fac06f0c61b53b5d60f45c9215c39f` | `8af667fc5208b5f7f09aa8ee58e1f9c1` | 212992 | 11 | 0x12C48,24 (SAME) |
| D | 22621 | 10.0.22621.3527 | `a5bf7066d71ce8f67dce71b3da8512c6762f4d354f03e7c2629941aec8a70f93` | `3acebdae69fdabb4679dbf3d9342825a` | 212992 | 4 | 0x12C48,24 (SAME) |
| D | 22621 | 10.0.22621.3810 | `e71397dbb63ce5151703636ca32a76273f3158262f33c61dc10137bac95d0b55` | `1b1acf06ca318af1e21d7045c9c0090c` | 237568 | 8 | 0x12C48,24 (DIFF) |
| D | 22621 | 10.0.22621.4391 | `2a14fa94209f75892351e74215ff5f980b24c8c3a120af6b0a2f405564b2a88f` | `6e5a219e51cf63cac0d70eec5a90d56e` | 212992 | 2 | 0x1760C,24 (DIFF) |
| D | 22621 | 10.0.22621.4541 | `976bea87976e6c6bf7d560a7c6fa82740019f6cf11faa792967bdc2da9ae5d0b` | `b4661e204a1509a861a51fb2d3d748cb` | 212992 | 3 | 0x1760C,24 (DIFF) |
| D | 22621 | 10.0.22621.5331 | `d0130d9960c52cdeb10379102a09d050fb926e676eec675972243ce2ccd622b6` | `53cb236b02a51253fb2d8fde5556ce48` | 237568 | 2 | 0x12FCC,24 (DIFF) |
| D | 22621 | 10.0.22621.5415 | `f1c9e7ccb5a6e0d0a6da23420d1e8e8560d68070cd897e68828d3f63ed3a6dd3` | `9b597983cbd3b49f2d5ca2206544d1f7` | 237568 | 7 | 0x12FCC,24 (DIFF) |
| D | 22621 | 10.0.22621.5840 | `5207616c61e263c08cd0a3576c0c911a6605bb22beb6ac922f987aeb096b8596` | `cf842fbf2dffb50008899c3406f17388` | 212992 | 24 | 0x1312C,24 (DIFF) |
| A | no-version | (no version) | `e1a9914ca86c214326466a8c5e4634b0f0654d8b96b4aedca39ebeee1e10bb0a` | `-` | 249856 | 2 | - |
| D | no-version | (no version) | `e8e9af097de4f5665616aeda11d4a91e95836a6742da39a3d4bb6e94d1c811ed` | `ebe7b3da067e6f10e713dc60fc6ea76f` | 221184 | 1 | - |

## PA30 差分状态

微软累积更新里的 `microsoft.bluetooth.profiles.hidovergatt.dll` 多为 3–7 KB 的 `PA30` 差分块。
`DELTA_HEADER_INFO` 只记录目标大小与 `TargetHash`（目标 MD5），不含基线哈希；
实测 `msdelta.dll!ApplyDeltaB` 不要求精确基线，用同分支、尺寸接近的任意真实 DLL 作源，
只要输出 MD5 等于 `TargetHash`，即还原出微软官方目标 DLL 的精确字节。

已还原并验证入表 6 条：

| SHA-256 | 版本 | RVA / MAC 偏移 |
| --- | --- | --- |
| `19dc8cb52c2bdf577bfc9451719f7bfd267671dbf501a56ad58eb903f8426c20` | 10.0.19041.1 | `0xF1B8` / 24 |
| `68347e2a71a5204066be5dc2533de9b139c32265e5a8ad31323ef1388e754a83` | 10.0.19041.3636 (issue #207) | `0xF1B8` / 24 |
| `8d8f902eba79fca768442b562a43a986b5c5c2b7088f78e7a865e6525fb0f7f1` | 10.0.19041.4355 | `0xF1B8` / 24 |
| `82ce390cfa5b9f8cc8f37fd5d3bec8ab54f00952e1cc69235eb2a7eda341a67b` | 10.0.17763.1 | `0xCD80` / 24 |
| `89779c75ebd3941ef2989281a9f8c9b7b1a6a9d35115be26accb5ad025d1605d` | 10.0.17763.7309 | `0xCD40` / 24 |
| `b2a4ae4829ae36991ef334ded3c2fe0ee89f4185c2e625954a5bf652120f8451` | (no version) | `0xCD40` / 24 |

尚未匹配到源的两个 PA30（目标 MD5 与上表缺口对应）：

| 版本 | 目标 MD5 | 目标大小 |
| --- | --- | ---: |
| 10.0.18362.1 | `e8575f65e0d8e5a2ec5485bce538f4c4` | 207360 |
| 10.0.18362.1316 | `cc77f5c5780ae4eb3c8e80b30313cc9b` | 207360 |

## 收到新 DLL 时的扩展步骤

1. **校验身份**：确认文件是完整 PE DLL（`MZ` + `PE\0\0`，Optional Header 的 `Characteristics` 含 `IMAGE_FILE_DLL = 0x2000`），
   计算真实 SHA-256；不要依赖文件名或 `File version`（issue #207 曾出现版本笔误）。
2. **解析布局**：`python3 hogp-layout/hogp_layout_tool.py probe <dll> --json`，从微软公开 PDB 解析精确 RVA，
   结合反汇编确认 MAC 偏移（8 或 24）。
3. **入表**：若 SHA-256 命中上表缺口，按「Windows release / 构建分支 → patch」插入 `HidOverGattLayouts.cs` 对应分组，
   移除对应 `? … INFERRED` 行，补充 `WudfHidTapTests.cs` 回归断言，编译并运行 `WudfHidTap` 测试。
4. **扩充源池并链式还原**：无论新 DLL 是否命中缺口，都按真实 SHA-256 保留到源池，
   运行 `python3 hogp-layout/hogp_pa30_match.py <源池目录> <PA30目录...>` 迭代匹配；
   新增的 18362 分支真实 DLL 可能直接解开上述两个未解 PA30。
5. **批量扩充源池**：需要重新扫描全量 Winbindex 时运行 `python3 hogp-layout/hogp_msdl_harvest.py`，
   它会下载全部 MSDL URL 并**保留撞库返回的真实 PE**（`hogp_layout_tool.py fetch` 默认会删除撞库文件）。
6. **无公开 PDB 的兜底**：按 [hogp-layout-maintenance.md](hogp-layout-maintenance.md) 的反汇编流程人工定位
   `HogpGattAdapter::OnReportValueChanged` 与 `this + AddressOffset` 的 6 字节 MAC 读取，记录依据后再入表。

## 已验证的获取边界

- Winbindex 69 条 MSDL URL：39 条精确命中、29 条键碰撞、1 条连接失败；碰撞返回的真实 PE 仍是有价值的还原源。
- Win11 的 LCU CAB 实测不含 `hidovergatt` 条目；Win10 的 CAB 通常给出 `PA30` 差分块。
- Microsoft Update Catalog 上较早的 KB 多已下架（返回 "We did not find any results"）。
- Archive.org 的 Win10 ISO 实测约 181 KB/s，不适合大镜像；Catalog 未提供可直接下载的完整 Windows 镜像包。
- A 类两条 15063 布局的 MAC 偏移主要为 40，与现行布局允许的 8/24 不同，未经验证前不修改运行时断言。
