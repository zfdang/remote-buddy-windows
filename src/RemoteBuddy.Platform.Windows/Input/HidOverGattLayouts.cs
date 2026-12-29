// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Resolved layout inside microsoft.bluetooth.profiles.hidovergatt.dll (x64 or ARM64).
/// </summary>
public readonly record struct HidOverGattLayout(
    uint OnReportValueChangedRva,
    int AddressOffset,
    string? BuildVersion = null);

/// <summary>
/// Built-in SHA-256 layout tables for microsoft.bluetooth.profiles.hidovergatt.dll (x64 and ARM64).
/// Deliberately avoids downloading or parsing PDB symbols at runtime.
/// </summary>
public static class HidOverGattLayouts
{
    public const ushort PeMachineX86 = 0x014C;
    public const ushort PeMachineX64 = 0x8664;
    public const ushort PeMachineArm64 = 0xAA64;

    public static string DefaultModulePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "System32", "drivers", "umdf", "microsoft.bluetooth.profiles.hidovergatt.dll");


    /// <summary>
    /// Grouped by Windows release / build branch, then sorted by patch version.
    /// Within a group, 'layout change' marks the first patch where RVA or MAC offset
    /// differs from the previous patch; '?' lines are unverified positional guesses
    /// for Winbindex versions not yet resolved, and are not part of the lookup table.
    /// Runtime lookup stays O(1) by exact SHA-256.
    /// </summary>
    private static readonly Dictionary<string, HidOverGattLayout> KnownX64Layouts =
        new(StringComparer.OrdinalIgnoreCase)
        {

            // ── Windows 10 1703 · 10.0.15063 ─────────────────────────────────────────────────────
            //     3 verified patches · RVA chain: 0x121D4 → 0x12340 → 0x1243C · MAC offset: 192 → 200
            ["5ec15392c44f0fe0c25f1e36913d0b5671cc8a11acc7e30cba54be43d9536f13"] = new(0x121D4, 192, "10.0.15063.0"), // 1703
            ["67ac3125ed992f0cea155c1eaa3c75f3bd377f4b338a2b86fe8c0223b59a20aa"] = new(0x12340, 192, "10.0.15063.296"), // ◀ layout change: RVA 0x121D4 → 0x12340; 1703 · KB4016871/KB4020102
            ["c0b66927de04017e2fac7397d44574fb225243031e7d9a4f8bd8f65ee892fb3e"] = new(0x1243C, 200, "10.0.15063.502"), // ◀ layout change: RVA 0x12340 → 0x1243C, MAC offset 192 → 200; 1703 · KB4032188/KB4034674
            //     ? 10.0.15063.2614 · 95f679f4439c… · INFERRED 0x1243C, 200 (EDGE between 15063.502..None) · unverified, not in lookup table · KB4599208/KB4601330

            // ── Windows 10 1709 · 10.0.16299 ─────────────────────────────────────────────────────
            //     3 verified patches · RVA chain: 0xF038 → 0xF04C · MAC offset: 24
            ["777855f4af15742eeb825b151ad87aaca57e3fdae80cfa6978dc76d1dd327137"] = new(0xF038, 24, "10.0.16299.15"), // 1709
            //     ? 10.0.16299.248 · 0f19180e29c1… · INFERRED 0xF038, 24 (DIFF between 16299.15..16299.251) · unverified, not in lookup table · KB4074588
            ["d484bf2d9e2860ac1056f3a47ee3d775c6620d5db30f306275f7e25085066dc1"] = new(0xF04C, 24, "10.0.16299.251"), // ◀ layout change: RVA 0xF038 → 0xF04C; 1709 · KB4088776/KB4089848
            ["48f16ce75fe0d57322ddef6b8f3c1ca89f15e65ca7ba60828e85bd4bdebe3665"] = new(0xF04C, 24, "10.0.16299.1004"), // 1709 · KB4487021/KB4489886

            // ── Windows 10 1803 · 10.0.17134 ─────────────────────────────────────────────────────
            //     2 verified patches · RVA chain: 0xC570 · MAC offset: 24
            ["f3e36e28b022bf3d71de60815aff0c64b5c61b81859013ec283b7dc0100c24a7"] = new(0xC570, 24, "10.0.17134.1"), // 1803
            ["b11116e93c05c0241b9f18f840b92233aec0c575762147f3d33c2543536d3ed6"] = new(0xC570, 24, "10.0.17134.1967"), // 1803 · KB4598245/KB4601354

            // ── Windows 10 1809 / LTSC 2019 · 10.0.17763 ─────────────────────────────────────────
            //     7 verified patches · RVA chain: 0xCD80 → 0xCD40 · MAC offset: 24
            ["82ce390cfa5b9f8cc8f37fd5d3bec8ab54f00952e1cc69235eb2a7eda341a67b"] = new(0xCD80, 24, "10.0.17763.1"), // 1809
            ["27e8443e8604a87f48301d1920b324876469e6263db01ae71d1d659d52d5a473"] = new(0xCD80, 24, "10.0.17763.194"),
            ["b94ed614f20490bc4d625722d4f7632fb2d173df356aeb411cb10299ceeebeda"] = new(0xCD40, 24, "10.0.17763.1007"), // ◀ layout change: RVA 0xCD80 → 0xCD40; 1809 · KB4532691/KB4534321
            ["dda878748055f423b5c76c7e370bffb20112893ccabd0f6fcdce4e075c35f2da"] = new(0xCD40, 24, "10.0.17763.1697"), // 1809 · KB4598230/KB4598296
            ["89779c75ebd3941ef2989281a9f8c9b7b1a6a9d35115be26accb5ad025d1605d"] = new(0xCD40, 24, "10.0.17763.7309"), // 1809 · KB5058392/KB5060531
            ["0202af88c2720a8cfcbb9cef27390bc83c2d8693910c41a3050c92eda9b0dd89"] = new(0xCD40, 24, "10.0.17763.7560"),
            ["04cefb29306c5ba9ce81f249b1cd520cecf3c56dd9efe586b8748cab69ac3fdb"] = new(0xCD40, 24, "10.0.17763.9119"),

            // ── Windows 10 1903 / 1909 · 10.0.18362 ──────────────────────────────────────────────
            //     3 verified patches · RVA chain: 0xEBC4 → 0xEB64 · MAC offset: 24
            ["c2df20af84831d4a11ed2223bbd5a3b2f0b6dfa5ce2b8125a5c14d6abb182e61"] = new(0xEBC4, 24, "10.0.18362.1"), // 1903
            ["26fb22876f5306ee96d0319671b6b55d722ac863bedb06a39ef5ab2dea39a698"] = new(0xEB64, 24, "10.0.18362.329"), // ◀ layout change: RVA 0xEBC4 → 0xEB64; 1903, 1909 · KB4512941/KB4515384
            ["74cec06c599ccea1d113efd8b29a9487f01099a7168de59f0a02a4bdeac2c5c4"] = new(0xEB64, 24, "10.0.18362.1316"), // 1909 · KB4598229/KB4598298

            // ── Windows 10 2004 / 20H2 / 21H1 / 21H2 / 22H2 · 10.0.19041 ─────────────────────────
            //     10 verified patches · RVA chain: 0xF1B8 → 0xF378 · MAC offset: 24
            ["19dc8cb52c2bdf577bfc9451719f7bfd267671dbf501a56ad58eb903f8426c20"] = new(0xF1B8, 24, "10.0.19041.1"), // 2004, 20H2
            ["bd21283baeaa3d01058bce30323b4f930bbd061b68366773a29376684b27e62b"] = new(0xF1B8, 24, "10.0.19041.746"), // 2004, 20H2, 21H1, 21H2, 22H2 · KB4598242/KB4598291
            ["440a7fec332fa1d4c03070e000c632d1b1a433b13d46434f95606ff8e548848b"] = new(0xF1B8, 24, "10.0.19041.1001"),
            ["e74b913a4603d8a52ad5e0046839c7937cff2d75cb7c03f8c0c92bd6941f3d03"] = new(0xF1B8, 24, "10.0.19041.3570"), // 21H2 · KB5031356
            ["68347e2a71a5204066be5dc2533de9b139c32265e5a8ad31323ef1388e754a83"] = new(0xF1B8, 24, "10.0.19041.3636"), // 21H2, 22H2 · KB5031445/KB5032189
            ["aa5b49cc5466384d15268fa41b078da0a8cf6aa916f8b3f235d5c8d67754cd4d"] = new(0xF1B8, 24, "10.0.19041.4170"),
            ["8d8f902eba79fca768442b562a43a986b5c5c2b7088f78e7a865e6525fb0f7f1"] = new(0xF1B8, 24, "10.0.19041.4355"), // 21H2, 22H2 · KB5036979/KB5037768
            ["38bc43fddd625df4a35c27d66a937188cd1b161cecf0bd17d30d8323f1feae76"] = new(0xF1B8, 24, "10.0.19041.5125"),
            ["2f8c0e79c97c3db304306413b638e1feb36463e1566b15728dc6aeded7d0e081"] = new(0xF378, 24, "10.0.19041.5848"), // ◀ layout change: RVA 0xF1B8 → 0xF378; 21H2, 22H2 · KB5058379/KB5058481
            ["c3ecffe0efcaf9b540d87d9e818c4742a79f6435fbb96ac2a6af937372bf7afe"] = new(0xF378, 24, "10.0.19041.7811"),

            // ── Windows 11 21H2 · 10.0.22000 ─────────────────────────────────────────────────────
            //     6 verified patches · RVA chain: 0x135C4 · MAC offset: 24
            ["7f8b32d7c9871957a6432f28cb7181c2cb72dbe84e49d7fb7966a340210fca3f"] = new(0x135C4, 24, "10.0.22000.1"), // 11-21H2
            ["e8e9af097de4f5665616aeda11d4a91e95836a6742da39a3d4bb6e94d1c811ed"] = new(0x135C4, 24, "10.0.22000.652"), // 11-21H2 · KB5012643
            ["cf1a68e877f582b64fcd47a615e43450e79e962395c5b09c595de2f6efefeb4f"] = new(0x135C4, 24, "10.0.22000.653"), // 11-21H2 · KB5013943/KB5014019
            ["c69e3628088f395d8395a51f470d126ca47e3cadcd182aa4d0a308ef967ddae9"] = new(0x135C4, 24, "10.0.22000.1696"),
            ["15b4e485a0bb9bf06e875e95178f14f8c4842b8a450f220a87b111a9cc144a1d"] = new(0x135C4, 24, "10.0.22000.2600"), // 11-21H2 · KB5032192/KB5033369
            ["c7ec5ce4cce5fc2c0e2154355a380091ad0b76ee4d40109ec92035e8df1aa04f"] = new(0x135C4, 24, "10.0.22000.2836"),

            // ── Windows 11 Insider (22H2 beta) · 10.0.22406 ──────────────────────────────────────
            //     1 verified patches · RVA chain: 0x135C4 · MAC offset: 24
            ["be831a14599c2584b4e2a7efb93ba089188f319b436dfd892f23857e65db44bd"] = new(0x135C4, 24, "10.0.22406.1000"),

            // ── Windows 11 22H2 / 23H2 · 10.0.22621 ──────────────────────────────────────────────
            //     24 verified patches · RVA chain: 0x12C48 → 0x12FCC → 0x12C48 → 0x1760C → 0x12FCC → 0x1312C → 0x12FCC · MAC offset: 24
            ["2e34a54990c8be86e7cb4f8b490ad63fb6ffbeb0df1f2d86337a6cc9591ebcef"] = new(0x12C48, 24, "10.0.22621.1"), // 11-22H2
            ["617b31d23907545226cbdee01f1bb733b7ce690188e75f23841cdf2930ad5ca3"] = new(0x12C48, 24, "10.0.22621.1078"),
            ["a9f89ded60aebb0432c95350703f3ee0488a83fa8a2bc82cd9b4f7ee4606c574"] = new(0x12FCC, 24, "10.0.22621.1409"), // ◀ layout change: RVA 0x12C48 → 0x12FCC
            ["3680e91f000c18dad12d83189b2e7d30033439595e35f0ff04b7ab69d293911f"] = new(0x12FCC, 24, "10.0.22621.1578"),
            ["8df2a48a4328e6766fa15eaaf0505eeaebc811b2363b3a2f7914b2543c6684eb"] = new(0x12C48, 24, "10.0.22621.1778"), // ◀ layout change: RVA 0x12FCC → 0x12C48; 11-22H2 · KB5026446/KB5027231
            ["c9db2a4e404bc7fc1a156a79b7b782853a6c83e86a2dfe766c8c785f94c930db"] = new(0x12C48, 24, "10.0.22621.1989"),
            ["d99ee0ae76e7fa3e0dbb308d16a14090ec57c1218edf15071c062244db737fea"] = new(0x12C48, 24, "10.0.22621.2070"), // 11-22H2, 11-23H2 · KB5028254/KB5029263
            ["cff0c7190575ab1cb76c4397d5370be01d066c38f8e7e67c032940620ecda0cb"] = new(0x12C48, 24, "10.0.22621.2280"),
            ["5b9d2af3b1c8170b46da67830a8cf012b9fac06f0c61b53b5d60f45c9215c39f"] = new(0x12C48, 24, "10.0.22621.2506"), // 11-22H2 · KB5031455/KB5032190
            ["7bed7dcd7dd825c49324e27abc63c940c34803a74bcc929fb8032b60e0dd535a"] = new(0x12C48, 24, "10.0.22621.3209"),
            ["a5bf7066d71ce8f67dce71b3da8512c6762f4d354f03e7c2629941aec8a70f93"] = new(0x12C48, 24, "10.0.22621.3527"), // 11-22H2 · KB5036980/KB5037771
            ["bcd139ff61e6b60f6cfdc36b19193432fc6d967b5420990a66e36f7c6a893bab"] = new(0x12C48, 24, "10.0.22621.3785"),
            ["e71397dbb63ce5151703636ca32a76273f3158262f33c61dc10137bac95d0b55"] = new(0x1760C, 24, "10.0.22621.3810"), // ◀ layout change: RVA 0x12C48 → 0x1760C; 11-22H2 · KB5039302/KB5040442
            ["ba507ef0822257a2e6de743b4cd158639eece92c1916c3d0a52a3261a3beb5be"] = new(0x1760C, 24, "10.0.22621.4034"),
            ["2a14fa94209f75892351e74215ff5f980b24c8c3a120af6b0a2f405564b2a88f"] = new(0x12FCC, 24, "10.0.22621.4391"), // ◀ layout change: RVA 0x1760C → 0x12FCC; 11-22H2 · KB5044380/KB5046633
            ["976bea87976e6c6bf7d560a7c6fa82740019f6cf11faa792967bdc2da9ae5d0b"] = new(0x12FCC, 24, "10.0.22621.4541"), // 11-22H2 · KB5046732/KB5048685
            ["d4466dd7d02a8c23d9498c51b9e119fa60be8ab9c0977659d29dd306ffdccf0a"] = new(0x12FCC, 24, "10.0.22621.4746"),
            ["b7fa66a37539fc2288b8084dabc2a378c25bf7c972f1ea928803a0ba45d22cdf"] = new(0x12FCC, 24, "10.0.22621.5305"),
            ["d0130d9960c52cdeb10379102a09d050fb926e676eec675972243ce2ccd622b6"] = new(0x1312C, 24, "10.0.22621.5331"), // ◀ layout change: RVA 0x12FCC → 0x1312C; 11-22H2 · KB5058405/KB5058502
            ["f1c9e7ccb5a6e0d0a6da23420d1e8e8560d68070cd897e68828d3f63ed3a6dd3"] = new(0x1312C, 24, "10.0.22621.5415"), // 11-22H2 · KB5060826/KB5060999
            ["75f52295a05414298e5523d194fcd77180aaca9a4c75a4a20c195846464f7ac3"] = new(0x1312C, 24, "10.0.22621.5541"),
            ["9c7e905adaf694859f68db33767ce33231d2e61f7edeb1b7e7a83982f36a7cb5"] = new(0x1312C, 24, "10.0.22621.5771"),
            ["5207616c61e263c08cd0a3576c0c911a6605bb22beb6ac922f987aeb096b8596"] = new(0x12FCC, 24, "10.0.22621.5840"), // ◀ layout change: RVA 0x1312C → 0x12FCC; 11-22H2, 11-23H2 · KB5064080/KB5065431
            ["7ceeac8d0a1fabfc92d7e5bb75896862faec6495c4371a95a390a8e1c209a3ef"] = new(0x12FCC, 24, "10.0.22621.7622"),

            // ── Windows 11 24H2 / 25H2 · 10.0.26100 ──────────────────────────────────────────────
            //     52 verified patches · RVA chain: 0x12458 → 0x1B138 → 0x1B848 → 0x1E28C → 0x1FA6C → 0x1F9EC → 0x1F97C → 0x18C5C → 0x1873C → 0x17D0C → 0x177FC → 0x178AC → 0x178EC → 0x1622C → 0x178EC → 0x1622C → 0x178EC → 0x1622C → 0x1580C → 0x157FC → 0x1890C → 0x157FC → 0x1964C → 0x18DAC → 0x18E7C → 0x1890C · MAC offset: 24 → 8 → 24 → 8 → 24 → 8
            ["427f9aba196120da2b4c793be9042128382e2203e105d07cd507f69458f0c87b"] = new(0x12458, 24, "10.0.26100.1"), // 11-24H2
            ["a7353a9040a718da4198387a5daaccfcdfeed595e907f3aac927e7039163e1e6"] = new(0x12458, 24, "10.0.26100.2"),
            ["e8ecfa225157d1835029950bde1eeca366a0dee84671b57997c7246d178cce98"] = new(0x12458, 24, "10.0.26100.1150"), // 11-24H2 · KB5040435/KB5040529
            ["20d0be76a07286bd2e910bfd0a0dad087454618af38d9b946d8611af187b4029"] = new(0x1B138, 24, "10.0.26100.3037"), // ◀ layout change: RVA 0x12458 → 0x1B138; 11-24H2 · KB5050094/KB5051987
            ["40efcf0aa89577cea6999b69b84830f080e029d4487ed1d6a383c2fb387017d7"] = new(0x1B848, 24, "10.0.26100.3323"), // ◀ layout change: RVA 0x1B138 → 0x1B848; 11-24H2 · KB5052093/KB5053598
            ["ea98f5babd0d8573e9e9750258dca1ec8b54dc94ff792e59189b3f2a751ac087"] = new(0x1E28C, 24, "10.0.26100.3624"), // ◀ layout change: RVA 0x1B848 → 0x1E28C; 11-24H2 · KB5053656/KB5055523
            ["0ec88c7bca32f59756bb9c423f2f6f54e5fbc8656728a90290a21eb63a953c77"] = new(0x1E28C, 24, "10.0.26100.4061"), // 11-24H2 · KB5058411/KB5061977
            ["6cdaf9e8bb90ddf30988736d9a150713d1d94062cce6fa60c19390e65c5b397b"] = new(0x1FA6C, 24, "10.0.26100.4202"), // ◀ layout change: RVA 0x1E28C → 0x1FA6C; 11-24H2 · KB5058499/KB5060842
            ["fdfbed129fd625c07b8bf42f7dfc54af1e5c30becf17806f18348971da56015f"] = new(0x1F9EC, 24, "10.0.26100.4484"), // ◀ layout change: RVA 0x1FA6C → 0x1F9EC; 11-24H2 · KB5060829/KB5062553
            ["743736b5abc5530210a4efb520731e74961cdffa5a3cf8d58585b29e9fbe509d"] = new(0x1F97C, 24, "10.0.26100.4768"), // ◀ layout change: RVA 0x1F9EC → 0x1F97C; 11-24H2 · KB5062660/KB5063878
            ["c208b31f1cad14d94d0dd29f6ed6199480a40fe44f2bc39b15ec64f1a769118b"] = new(0x18C5C, 24, "10.0.26100.5074"), // ◀ layout change: RVA 0x1F97C → 0x18C5C; 11-24H2, 11-25H2 · KB5064081/KB5065426
            ["4e5d969af6622c1f13d24a1ce5e3e020041027406562f5b5e4f0d38c3443a1f3"] = new(0x1873C, 24, "10.0.26100.6725"), // ◀ layout change: RVA 0x18C5C → 0x1873C; 11-24H2 · KB5065789/KB5066835
            ["4340c3e38e91a4c3fac1e43d0c77365be18ee67b306fe076ba93d69c7fb7d2e8"] = new(0x17D0C, 24, "10.0.26100.7019"), // ◀ layout change: RVA 0x1873C → 0x17D0C; 11-24H2 · KB5067036/KB5068861
            ["23ce3be4a7906cb7c806e11881b12a5abfd534dfb0dde554dd674e7aa4438dcf"] = new(0x177FC, 24, "10.0.26100.7309"), // ◀ layout change: RVA 0x17D0C → 0x177FC; 11-24H2 · KB5070311/KB5072033
            ["41d2998c7f38e104b0a469404cfb05ddbfe7c0a912b9020f446f005f3f4156d4"] = new(0x178AC, 24, "10.0.26100.8115"), // ◀ layout change: RVA 0x177FC → 0x178AC; 11-24H2 · KB5079391/KB5083769
            ["daefe991172faaade504db81796cc970c731b48cb34baa05886c9e0ef18f1d61"] = new(0x178EC, 24, "10.0.26100.8328"), // ◀ layout change: RVA 0x178AC → 0x178EC; 11-24H2 · KB5083631/KB5089549
            ["8dcc8f8365ddbb5d2ec711c2601968456ccfc7e71c49109098e6339e5bd0ab9d"] = new(0x178EC, 24, "10.0.26100.8474"),
            ["056bcdf18700deceba1f4f9fb9427fd7cb64fca9f49603f089e29e241e6684f8"] = new(0x1622C, 8, "10.0.26100.8491"), // ◀ layout change: RVA 0x178EC → 0x1622C, MAC offset 24 → 8
            ["ad74c175268e13c103bb4a6697dbce6a0d2bf3d2e42e861a1ab56cf90f61222b"] = new(0x178EC, 24, "10.0.26100.8493"), // ◀ layout change: RVA 0x1622C → 0x178EC, MAC offset 8 → 24
            ["f1e79360ed0f76adbd13d6f13e8c03a15a79fc1c5c93acf888f8183d199164ff"] = new(0x1622C, 8, "10.0.26100.8497"), // ◀ layout change: RVA 0x178EC → 0x1622C, MAC offset 24 → 8
            ["9709118ceec764e1b773aa3abbbd5c060d92a78b953374de2bb54de32cde3d38"] = new(0x178EC, 24, "10.0.26100.8521"), // ◀ layout change: RVA 0x1622C → 0x178EC, MAC offset 8 → 24; 11-24H2 · KB5089573/KB5094126
            ["f7fa7b8bd7d6185000fa080bf5381444a323eefd62176ce399b7b290ad22837d"] = new(0x1622C, 8, "10.0.26100.8544"), // ◀ layout change: RVA 0x178EC → 0x1622C, MAC offset 24 → 8
            ["f292381e02a6c8a7d4f62498b1dc7a806924dbc57783f739566f4cf8521c9eb2"] = new(0x1622C, 8, "10.0.26100.8553"),
            ["184ee7009b8546dca6db9e4ec1b73dc815dc3ba9036b45cd605a4d8c89ef9285"] = new(0x1580C, 8, "10.0.26100.8680"), // ◀ layout change: RVA 0x1622C → 0x1580C
            ["0556829a1a986f0eae303831b1418745631c537f899a820e0b9b4fc24eac9630"] = new(0x1580C, 8, "10.0.26100.8687"),
            ["bbac057106e21f5fbea4197dbf8ec5fb56b1cf315b5a8bf34dbf9b6851acea75"] = new(0x1580C, 8, "10.0.26100.8690"),
            ["198161e0a8c0364df24deb6d51c8f105e8234bc40c8acb76a92dbf464f02b55e"] = new(0x1580C, 8, "10.0.26100.8697"),
            ["e68d7f683648414cd3e4242817636d9789955a87e31c8223265461dd1e785b3e"] = new(0x1580C, 8, "10.0.26100.8764"),
            ["85f99b06b088256d2fb12e5b983dfded07382e7b7a4647bda454ce306b4d6795"] = new(0x1580C, 8, "10.0.26100.8772"),
            ["cca3419676008625b6d34591d1d7b355e6adf0291009466891609c7e21b59690"] = new(0x157FC, 8, "10.0.26100.8925"), // ◀ layout change: RVA 0x1580C → 0x157FC
            ["63f57bea9a45f71a0873d74a94acb58758efe43dea3f64403505d0ac20a8517d"] = new(0x157FC, 8, "10.0.26100.8935"),
            ["dc7d7ea4932b967f25d95d5761cf3b65a04bae07c06c1127f5da98c0a43c56ab"] = new(0x1890C, 8, "10.0.26100.8941"), // ◀ layout change: RVA 0x157FC → 0x1890C
            ["d628c3a9c6b34e51d79f91c204a787ad6a598f863bf24395e612fbfd3bbe0b87"] = new(0x157FC, 8, "10.0.26100.8972"), // ◀ layout change: RVA 0x1890C → 0x157FC; 11-24H2 · KB5101684/KB5121003
            ["1a3c0a4ed1d01735e2ef4897f82633d175d2f89864c72816c15c02d11ce79087"] = new(0x157FC, 8, "10.0.26100.9492"),
            ["d2987ac89fabc155b53a3bbc6a69f5c090a3b6d855761a441ee7423e807967ca"] = new(0x157FC, 8, "10.0.26100.9502"),
            ["752a7bef81b3dcbb0e80bf183ddbe8eeb9b31df6b86ddba3c3cd21c80ad994d4"] = new(0x157FC, 8, "10.0.26100.9539"),
            ["09648a6511eea778b3b72a149ddbc585422bed55ab35ac19769c6f065bbd61ad"] = new(0x157FC, 8, "10.0.26100.9549"), // 11-24H2 · KB5124010/KB5127648
            ["6e9e3e939fa31092b54538b10eef3314e06f3b036418ea876abba681ded0a725"] = new(0x1964C, 8, "10.0.26100.9568"), // ◀ layout change: RVA 0x157FC → 0x1964C
            ["9939b2ae9e6d51d6467c6a101bea2b1198012540a2292d9baf45c196ca73fbeb"] = new(0x1964C, 8, "10.0.26100.9577"),
            ["4acd0c10707972ef06dbd7b7b564d1662bac02a92b61257e4a9213f6e7d8a359"] = new(0x18DAC, 8, "10.0.26100.9587"), // ◀ layout change: RVA 0x1964C → 0x18DAC
            ["073f4d8f057fd9fa5c479a0e95a77d04035e07d732e8a1badec3d30048f58fae"] = new(0x18DAC, 8, "10.0.26100.9596"),
            ["ece5e843787c9e4cfcc4d8ccdb9f7333d2f6649bfd901d021b94814c8bc8c537"] = new(0x18DAC, 8, "10.0.26100.9739"),
            ["35532a64bcf8d8126ee5282c92ca4975ee5139ca6cb07535c10a20e3fa423b4a"] = new(0x18DAC, 8, "10.0.26100.9750"),
            ["a654b44ea6833e9f5a54958ff958fcafe3fa5f2a6b97ffc747d58172d3332cc4"] = new(0x18DAC, 8, "10.0.26100.9756"),
            ["433726b642915874d8adc288b006726d15ce484f04c2d3eed56632a83712757a"] = new(0x18DAC, 8, "10.0.26100.9767"),
            ["b9dc053c133e850fd0fbcfa85381c0240306fbe2d789c85f4e0a1d4c47345b78"] = new(0x18DAC, 8, "10.0.26100.9807"),
            ["63633289822aa0157adb32e0ec062bf0f3cb31db25bdfc92eb8e39cea0a5475a"] = new(0x18DAC, 8, "10.0.26100.9818"), // 11-24H2, 11-25H2 · KB5127936/KB5132057
            ["fa16ff94e752e791d289d0c1762b58f193777a9b7f591f4ae71dbc5887dc87c6"] = new(0x18DAC, 8, "10.0.26100.10021"),
            ["cde227db05eed810ec0ce99b71eb4accbbcf93395d03c143ae8b5bbb583917b7"] = new(0x18DAC, 8, "10.0.26100.10032"),
            ["d5f642217db4fbb060b3706c1bc26aa13ff61748e051801515219fa7c9ef16d2"] = new(0x18E7C, 8, "10.0.26100.10137"), // ◀ layout change: RVA 0x18DAC → 0x18E7C
            ["9712d33c8414f8d676c7af8509b4a674fbf1e56259f7469f210298cde16f528e"] = new(0x18E7C, 8, "10.0.26100.10147"),
            ["16eee11a6672f761c88e95cd1a0d4dc60b47b6eaa863a8bcd6307039327b13d7"] = new(0x1890C, 8, "10.0.26100.10280"), // ◀ layout change: RVA 0x18E7C → 0x1890C

            // ── Windows 11 26H1 · 10.0.28000 ─────────────────────────────────────────────────────
            //     32 verified patches · RVA chain: 0x18F74 → 0x186AC → 0x1819C → 0x1828C → 0x1826C → 0x1828C → 0x15FAC → 0x169EC → 0x15FAC → 0x15F9C → 0x156B4 → 0x15F9C → 0x156B4 → 0x18F64 → 0x18F74 → 0x18F64 → 0x18F74 → 0x19034 · MAC offset: 8 → 24 → 8
            ["404a1b1181c64c02b9b5ca69bbeb09a48d247378c5a249b6c72985273fca0f9e"] = new(0x18F74, 8, null), // 11-26H1 · KB5132265/KB5135564
            ["f1b6274eca6941a8fbc66b59734d0e3ed7a330907612785ba651d63b2356aa6d"] = new(0x186AC, 24, "10.0.28000.1"), // ◀ layout change: RVA 0x18F74 → 0x186AC, MAC offset 8 → 24
            ["69fd00fcdc7164ce3fed849978edf093eac4d88f27a6e53d536debed65aa7035"] = new(0x186AC, 24, "10.0.28000.4"),
            ["706da7971d192bc39f575f4a6e2123112d38c35df0541f3dcc52c7808699b0a2"] = new(0x1819C, 24, "10.0.28000.1516"), // ◀ layout change: RVA 0x186AC → 0x1819C; 11-26H1 · KB5077179/KB5077239
            ["e697c015864c87585265731c398d107d16e6a99a7d458cff80ef6c7041d29d69"] = new(0x1828C, 24, "10.0.28000.1873"), // ◀ layout change: RVA 0x1819C → 0x1828C
            ["e1a9914ca86c214326466a8c5e4634b0f0654d8b96b4aedca39ebeee1e10bb0a"] = new(0x1826C, 24, "10.0.28000.1896"), // ◀ layout change: RVA 0x1828C → 0x1826C; 11-26H1 · KB5083806/KB5089548
            ["cf80fe81f0bd89e8bdaed04d000339231461b7ca07fb80f62c4e9b8f3d113929"] = new(0x1828C, 24, "10.0.28000.2179"), // ◀ layout change: RVA 0x1826C → 0x1828C; 11-26H1 · KB5089570/KB5095051
            ["dbb06c96cfd73916672ca9ed11a1f4e63b62aa04c4938b61ce8066d69355ca1c"] = new(0x15FAC, 8, "10.0.28000.2298"), // ◀ layout change: RVA 0x1828C → 0x15FAC, MAC offset 24 → 8
            ["59d30fa244df9b34659a4466bca2a39b85cce0199cc2c7930b36dde8f1164e00"] = new(0x15FAC, 8, "10.0.28000.2302"),
            ["db56f5663a780aaa9ff2c19f7e17f0c6bfd585530d80179b384c107c32034840"] = new(0x169EC, 8, "10.0.28000.2307"), // ◀ layout change: RVA 0x15FAC → 0x169EC
            ["e680c946c4c607471ac0fa4abedb16c5221507468e85b15725f64227607401fc"] = new(0x169EC, 8, "10.0.28000.2315"),
            ["44f928ecc724ca4083160f02999116ed5dadd95ad62f622aade435f08d043216"] = new(0x15FAC, 8, "10.0.28000.2336"), // ◀ layout change: RVA 0x169EC → 0x15FAC; 11-26H1 · KB5095091/KB5101649
            ["b3800cab8466609a8340380a03d4f89d9e9d2ca1329d4a2982524be16875364f"] = new(0x15FAC, 8, "10.0.28000.2380"),
            ["70b6e770e383822f6ec9256b0bec046bd8017dca1877a6f40a8a8dfe13023a70"] = new(0x15FAC, 8, "10.0.28000.2387"),
            ["9eaeeb448c31c4e284c0909c8456a757305a55361369f1b4081a1f94e62e6d8f"] = new(0x15FAC, 8, "10.0.28000.2605"), // 11-26H1 · KB5101681/KB5121000
            ["fcac57ab72c460689deeb1541f2f81e83f09ee0875700437b4a5186554336412"] = new(0x15F9C, 8, "10.0.28000.2623"), // ◀ layout change: RVA 0x15FAC → 0x15F9C
            ["bd1009392f1f1f96935ebba471387262d559f3b5b1d95ead4d7e657f698dd3b4"] = new(0x156B4, 8, "10.0.28000.2630"), // ◀ layout change: RVA 0x15F9C → 0x156B4
            ["bc96f69b461f14ee7228e0b9b75c755da6247afa44adf076c8008781549c7f75"] = new(0x15F9C, 8, "10.0.28000.2804"), // ◀ layout change: RVA 0x156B4 → 0x15F9C; 11-26H1 · KB5120996/KB5124006
            ["b5f9b57a5ac83db9bb0bf444d43709f15a64fad762d39489628b53ddfc5cfd13"] = new(0x156B4, 8, "10.0.28000.3023"), // ◀ layout change: RVA 0x15F9C → 0x156B4
            ["c2a6c13b70fc789ae291b17eebaf1bfda398947403263bb3e36123d57792f663"] = new(0x156B4, 8, "10.0.28000.3032"),
            ["836a3ce00aab0814b559019a95ad7cdf3e51e8d450e8f57f3a1525124f764a65"] = new(0x156B4, 8, "10.0.28000.3172"),
            ["00a1ede5c29eb083321c763bb022ee0e005468b056ed1b28cc222530566429a1"] = new(0x156B4, 8, "10.0.28000.3181"),
            ["72ce679353267bdbde2bb8ee8c68fabecefd9843739267bf309e82b7cdc27d9a"] = new(0x18F64, 8, "10.0.28000.3262"), // ◀ layout change: RVA 0x156B4 → 0x18F64
            ["60fba714c161686d9049b4a1eb0a177ecfdfda37d807e412bf06cb54148dc76d"] = new(0x18F64, 8, "10.0.28000.3272"),
            ["cfcd870605ee924f0e897c86c148deb552ed659c371ee5cfdd583817c34cd0f9"] = new(0x18F74, 8, "10.0.28000.3292"), // ◀ layout change: RVA 0x18F64 → 0x18F74
            ["25114039c6557454b8983e4e967f7106048da5435c1dcffe5621edad3c67b4cc"] = new(0x18F74, 8, "10.0.28000.3302"),
            ["559c6a511c02392278535511ec8efa03aee0ff3404477ba232f6132f9f04b578"] = new(0x18F64, 8, "10.0.28000.3351"), // ◀ layout change: RVA 0x18F74 → 0x18F64
            ["63b1618589ecc11bf26b3445d6b6632d53c45f06cf8cc29ad78e5b8e48cd60bc"] = new(0x18F64, 8, "10.0.28000.3365"), // 11-26H1 · KB5127653/KB5132059
            ["74ba8266056d3f04c52185fbb71d27376873767b266d3c7b5de3efe06a14e54f"] = new(0x18F74, 8, "10.0.28000.3382"), // ◀ layout change: RVA 0x18F64 → 0x18F74
            ["b054e79e0ae2e678a49fac5153f6b4fca791b8ed957987cf5f0da76492e99dc2"] = new(0x18F74, 8, "10.0.28000.3393"),
            ["4f7b827fae15c9ea035b89ed39e4eba394c23ad78dafb0feec83f7c557654acf"] = new(0x19034, 8, "10.0.28000.3805"), // ◀ layout change: RVA 0x18F74 → 0x19034
            ["c7f095492ec19df5144eb465791c28ffabce996c183fe408c58195dcb23f9b1b"] = new(0x19034, 8, "10.0.28000.3816"),

            // ── Windows 11 Insider (Canary) · 10.0.29591+ ────────────────────────────────────────
            //     21 verified patches · RVA chain: 0x17134 → 0x15024 → 0x15174 → 0x15114 → 0x1B6A4 → 0x1B704 · MAC offset: 24 → 8
            ["bacfc3f2191db651227837bad23f82c154014ae08cf2e02cf098f22a52d94667"] = new(0x17134, 24, "10.0.29591.1000"),
            ["6c61c230adc1a8d8005e8ed789fbf05efdf6bf65d2d58e5423d8fe4634f8968e"] = new(0x17134, 24, "10.0.29595.1000"),
            ["79bbf5edce77da933fbc29cbff9a0fccbfc9ae5b988532e71969555e689b418c"] = new(0x17134, 24, "10.0.29599.1000"),
            ["c12aae6dedd729b6ffec416a323754b74425b2d73c3e6a6b30260569dab84dbb"] = new(0x17134, 24, "10.0.29610.1000"),
            ["192c791dd42668c204e23fd39aec91f9f4e51f3487e92b1c5e02bd66eb2921f4"] = new(0x17134, 24, "10.0.29613.1000"),
            ["d424771cb89988f572ab12216d049214409e6909627fc25118adacac18d7b862"] = new(0x17134, 24, "10.0.29617.1000"),
            ["aba38def989fbbb9d573a80cd3a7a830e8ba7a045ca54c3b5abb7144b8313346"] = new(0x15024, 8, "10.0.29634.1000"), // ◀ layout change: RVA 0x17134 → 0x15024, MAC offset 24 → 8
            ["ab1755fea28b943fcf07536d1c46c5a772cb491594a6b932d2fa5eee37f9be38"] = new(0x15024, 8, "10.0.29639.1000"),
            ["048999b1f8c308d9ac2a88ef7eb303fe1a3aaeb2bc9f6a71c85a6fd643a24fb3"] = new(0x15024, 8, "10.0.29648.1000"),
            ["ab0a2bc7fba68bfdff0ad212eea5d309a02bde0876d874e2d92cc8b62aa68de7"] = new(0x15174, 8, "10.0.29661.1000"), // ◀ layout change: RVA 0x15024 → 0x15174
            ["a0153d8830d77591e8d911e49146c45d0c8509a7c64f3314338560260fb0be68"] = new(0x15174, 8, "10.0.29667.1000"),
            ["9aa2c74f084c5d0a67bc79f68165c78d3704b80da69c6b2e50b11752a8379578"] = new(0x15174, 8, "10.0.29671.1000"),
            ["039511cc2282eb37c418fe62b4b9f78995e1b79bb02ed37675de3796b00c1173"] = new(0x15174, 8, "10.0.29680.1000"),
            ["bfae42127912aea7c5289cc9725e97a610484bad413480e52ca23add072f206e"] = new(0x15114, 8, "10.0.29683.1000"), // ◀ layout change: RVA 0x15174 → 0x15114
            ["c406061f416000b50de7afeb31d1be2bd74312e822ca530244abed61b39eb498"] = new(0x15114, 8, "10.0.29695.1001"),
            ["23403c69a2d1243f98f8599bbd50434dd6153c4d7e05e6a03d3a5eebf7e6c2f5"] = new(0x15114, 8, "10.0.29698.1000"),
            ["f46dffc77f31f267e8cfd9e73621fe4629c6be5115ab8385de23d60070bb448a"] = new(0x1B6A4, 8, "10.0.29704.1000"), // ◀ layout change: RVA 0x15114 → 0x1B6A4
            ["20005bd78047cabc95541f49d7a24bc24db8a357da9d4a14f863a007c57ed45f"] = new(0x1B704, 8, "10.0.29708.1003"), // ◀ layout change: RVA 0x1B6A4 → 0x1B704
            ["c5ccb01da61e80529c043a23e83534bd20f3a31dd461030f2e77a2549fba9e32"] = new(0x1B704, 8, "10.0.29712.1000"),
            ["4ab70625e5f26f8fb80b2deac74b9c291195bc139160e6b3eb39dafb4253178b"] = new(0x1B704, 8, "10.0.29716.1001"),
            ["89f6b875c48da55b108221875e478177a9908129f28474dc6a04c9b0e0d1a493"] = new(0x1B704, 8, "10.0.29728.1002"),

            // ── Unversioned / unknown build branch ───────────────────────────────────────────────
            //     4 verified patches · RVA chain: 0x157FC → 0x12FCC → 0xCD40 → 0x1580C · MAC offset: 8 → 24 → 8
            ["372c3628e3366c18152199eb8fb554d27bb4f02d1356b1f514f711328df4a8d6"] = new(0x157FC, 8, null), // 11-24H2 · KB5120998/KB5124008
            ["8a18571ddfa447bd590354ccdf7800b815a098806359ab195d395158f9d07cc5"] = new(0x12FCC, 24, null), // ◀ layout change: RVA 0x157FC → 0x12FCC, MAC offset 8 → 24; 11-22H2 · KB5050092/KB5051989
            ["b2a4ae4829ae36991ef334ded3c2fe0ee89f4185c2e625954a5bf652120f8451"] = new(0xCD40, 24, null), // ◀ layout change: RVA 0x12FCC → 0xCD40; 1809 · KB5063877/KB5065428
            ["de2b7ff2a61d50473cfe1e00ec012e99bda9361d563249ef93dce59f576e9936"] = new(0x1580C, 8, null), // ◀ layout change: RVA 0xCD40 → 0x1580C, MAC offset 24 → 8; 11-24H2 · KB5095093/KB5101650
        };

    /// <summary>
    /// Built-in SHA-256 layout table for ARM64 microsoft.bluetooth.profiles.hidovergatt.dll.
    /// </summary>
    private static readonly Dictionary<string, HidOverGattLayout> KnownArm64Layouts =
        new(StringComparer.OrdinalIgnoreCase)
        {
            // ── Windows 11 26H1 (ARM64) · 10.0.28000 ─────────────────────────────────────────────
            // Verified against official MSDL PDB (87EA221BCAC5778E6443E3723FFB630F1, Issue #257):
            //   OnReportValueChanged = 0x1A6D8, GetRemoteDeviceAddress = LDR X0, [X0, #8]
            ["204d6d0bccfd6cd21b46ed4830a062cf5305dee6607ce3ad461c8a04283160ca"] = new(0x1A6D8, 8, "10.0.28000.3614"),
        };

    private static readonly Dictionary<string, HidOverGattLayout> AllLayouts = BuildAllLayouts();

    private static Dictionary<string, HidOverGattLayout> BuildAllLayouts()
    {
        var combined = new Dictionary<string, HidOverGattLayout>(
            KnownX64Layouts.Count + KnownArm64Layouts.Count,
            StringComparer.OrdinalIgnoreCase);
        foreach (var entry in KnownX64Layouts)
            combined[entry.Key] = entry.Value;
        foreach (var entry in KnownArm64Layouts)
            combined[entry.Key] = entry.Value;
        return combined;
    }

    private static Dictionary<string, HidOverGattLayout> GetLayoutsFor(Architecture architecture) =>
        architecture == Architecture.Arm64 ? KnownArm64Layouts : KnownX64Layouts;

    public static int Count => AllLayouts.Count;

    public static IReadOnlyDictionary<string, HidOverGattLayout> All => AllLayouts;

    public static int GetCountFor(Architecture architecture) => GetLayoutsFor(architecture).Count;

    public static ushort ExpectedPeMachine(Architecture architecture) => architecture switch
    {
        Architecture.X64 => PeMachineX64,
        Architecture.Arm64 => PeMachineArm64,
        Architecture.X86 => PeMachineX86,
        _ => 0
    };

    public static string FormatPeMachine(ushort machine) => machine switch
    {
        PeMachineX64 => "x64",
        PeMachineArm64 => "arm64",
        PeMachineX86 => "x86",
        _ => $"0x{machine:X4}"
    };

    public static bool TryReadPeMachine(string modulePath, out ushort machine)
    {
        machine = 0;
        if (string.IsNullOrWhiteSpace(modulePath) || !File.Exists(modulePath))
            return false;

        try
        {
            using var stream = File.OpenRead(modulePath);
            if (stream.Length < 0x40)
                return false;

            Span<byte> dosHeader = stackalloc byte[0x40];
            if (stream.ReadAtLeast(dosHeader, dosHeader.Length, throwOnEndOfStream: false) < dosHeader.Length)
                return false;

            if (dosHeader[0] != 'M' || dosHeader[1] != 'Z')
                return false;

            int peOffset = BitConverter.ToInt32(dosHeader[0x3C..]);
            if (peOffset < 0x40 || peOffset > stream.Length - 6)
                return false;

            stream.Position = peOffset;
            Span<byte> peHeader = stackalloc byte[6];
            if (stream.ReadAtLeast(peHeader, peHeader.Length, throwOnEndOfStream: false) < peHeader.Length)
                return false;

            if (peHeader[0] != 'P' || peHeader[1] != 'E' || peHeader[2] != 0 || peHeader[3] != 0)
                return false;

            machine = BitConverter.ToUInt16(peHeader[4..]);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public static bool TryResolveBySha256(string? sha256Hex, out HidOverGattLayout layout)
    {
        if (string.IsNullOrWhiteSpace(sha256Hex))
        {
            layout = default;
            return false;
        }
        return AllLayouts.TryGetValue(sha256Hex.Trim(), out layout);
    }

    public static bool TryResolveBySha256(string? sha256Hex, Architecture architecture, out HidOverGattLayout layout)
    {
        if (string.IsNullOrWhiteSpace(sha256Hex))
        {
            layout = default;
            return false;
        }
        return GetLayoutsFor(architecture).TryGetValue(sha256Hex.Trim(), out layout);
    }

    private static readonly object FileCacheLock = new();
    private static string? _cachedModulePath;
    private static DateTime _cachedLastWriteUtc;
    private static long _cachedFileLength = -1;
    private static string _cachedSha256 = string.Empty;
    private static ushort _cachedPeMachine;

    public static bool TryResolveFromFile(string modulePath, out HidOverGattLayout layout, out string sha256Hex) =>
        TryResolveFromFile(modulePath, out layout, out sha256Hex, out _);

    public static bool TryResolveFromFile(
        string modulePath,
        out HidOverGattLayout layout,
        out string sha256Hex,
        out ushort peMachine)
    {
        layout = default;
        sha256Hex = string.Empty;
        peMachine = 0;
        if (string.IsNullOrWhiteSpace(modulePath) || !File.Exists(modulePath))
            return false;

        string fullPath = Path.GetFullPath(modulePath);
        var info = new FileInfo(fullPath);
        DateTime lastWriteUtc = info.LastWriteTimeUtc;
        long length = info.Length;

        bool cacheHit = false;
        lock (FileCacheLock)
        {
            if (string.Equals(_cachedModulePath, fullPath, StringComparison.OrdinalIgnoreCase) &&
                _cachedLastWriteUtc == lastWriteUtc &&
                _cachedFileLength == length &&
                !string.IsNullOrEmpty(_cachedSha256))
            {
                sha256Hex = _cachedSha256;
                peMachine = _cachedPeMachine;
                cacheHit = true;
            }
        }

        if (!cacheHit)
        {
            using var stream = File.OpenRead(fullPath);
            sha256Hex = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            TryReadPeMachine(fullPath, out peMachine);

            lock (FileCacheLock)
            {
                _cachedModulePath = fullPath;
                _cachedLastWriteUtc = lastWriteUtc;
                _cachedFileLength = length;
                _cachedSha256 = sha256Hex;
                _cachedPeMachine = peMachine;
            }
        }

        Architecture currentArch = RuntimeInformation.ProcessArchitecture;
        if (peMachine != 0 && peMachine != ExpectedPeMachine(currentArch))
            return false;

        return GetLayoutsFor(currentArch).TryGetValue(sha256Hex, out layout);
    }
}
