"""Generate ready-to-paste bilingual (EN / ZH-CN) Steam Workshop BBCode descriptions
for all 8 [CW 2.5] Call of Duty: Infinite Warfare packs.

Outputs to: D:\\Call_of_Duty_Tools\\exports_iw7\\workshop_covers\\descriptions\\*.bbcode.txt
"""
from __future__ import annotations

from pathlib import Path


OUT_DIR = Path(r"D:\Call_of_Duty_Tools\exports_iw7\workshop_covers\descriptions")

COMMON_FEATURES_EN = [
    "[b]Authentic IW7 Models & PBR Materials[/b] — Original Infinite Warfare viewmodels, worldmodels, and converted Source shaders.",
    "[b]Original Animations & Audio[/b] — Full tactical/empty reloads, draw/holster, ADS, firing, and foley soundscapes ported from IW7.",
    "[b]CW 2.5 Attachment System[/b] — Supports shared optics (Reflex, ELO, VMC, ACOG Digital, Thermal Hybrid, Phase Tracker), foregrips, and suppressors.",
    "[b]Signature IW7 Mechanics[/b] — Accurate energy/ballistic behavior, dual-mode weapon transforms, visible magazine bullets, physical tracers, and Akimbo support where applicable.",
    "[b]c_hands Compatible[/b] — Works with Garry's Mod player viewmodel hands.",
]

COMMON_FEATURES_ZH = [
    "[b]原版模型与材质[/b] — 完整移植自《使命召唤：无限战争》原版第一/第三人称模型与转换材质。",
    "[b]原版动画与音效[/b] — 完整保留战术/空仓换弹、切枪、机瞄、开火与机械动作音效。",
    "[b]CW 2.5 配件系统[/b] — 兼容共享瞄具（红点、ELO、VMC 变倍镜、ACOG 数字镜、热成像混合镜等）、前握把与消音器。",
    "[b]还原 IW7 特色机制[/b] — 实体/能量弹道区分、双形态切换、弹匣可视子弹、物理曳光弹及双持支持（视具体武器而定）。",
    "[b]支持 c_hands[/b] — 适配玩家自定义第一人称手臂模型。",
]

CREDITS_EN = [
    "[b]Infinity Ward / Activision[/b] — Original Call of Duty: Infinite Warfare models, textures, animations, and sounds.",
    "[b]Spy & CW 2.0 / CW 2.5 Contributors[/b] — Customizable Weaponry base framework.",
    "[b]Alchemy Stars[/b] — Porting, rigging, animation baking, Lua scripting, and CW 2.5 integration.",
]

CREDITS_ZH = [
    "[b]Infinity Ward / Activision[/b] — 《使命召唤：无限战争》原版模型、贴图、动画与音效资产。",
    "[b]Spy 及 CW 2.0 / CW 2.5 开发者[/b] — Customizable Weaponry 武器基类框架。",
    "[b]Alchemy Stars[/b] — 模型移植、骨骼绑定、动画烘焙、Lua 编写与 CW 2.5 适配。",
]


COMMON_TAGS = (
    "Call of Duty, COD, CoD, Infinite Warfare, IW, IW7, COD13, COD IW, Infinity Ward, "
    "CW 2.0, CW 2.5, CW2, CW2.5, Customizable Weaponry, SWEP, Weapon, Weapons, Gun, Guns, "
    "Weapon Pack, Sci-Fi, Futuristic, Tactical, Military, c_hands, "
    "使命召唤, 无限战争, 武器包, 枪械模组"
)


def build_weapon_pack_bbcode(
    pack_en: str,
    pack_zh: str,
    weapons_en: list[str],
    weapons_zh: list[str],
    tags: str,
    notes_en: list[str] | None = None,
    notes_zh: list[str] | None = None,
) -> str:
    lines: list[str] = []

    # --- ENGLISH SECTION ---
    lines += [
        f"[h1][CW 2.5] Call of Duty: Infinite Warfare — {pack_en}[/h1]",
        f"Brings the [b]{pack_en}[/b] from [i]Call of Duty: Infinite Warfare[/i] into Garry's Mod on the [b]CW 2.5[/b] weapon base, featuring original animations, sounds, attachments, and weapon mechanics.",
        "",
        "[h2]Requirements[/h2]",
        "[list]",
        "[*] [b]Customizable Weaponry 2.0 / 2.5 Base[/b] (Check Required Items on the right)",
        "[*] [b][CW 2.5] COD: Infinite Warfare — Shared Base & Attachments[/b] (Required for base runtime, optics, grips, and suppressors)",
        "[/list]",
        "",
        f"[h2]Included Weapons ({len(weapons_en)})[/h2]",
        "[list]",
        *[f"[*] {w}" for w in weapons_en],
        "[/list]",
        "",
        "[h2]Features[/h2]",
        "[list]",
        *[f"[*] {f}" for f in COMMON_FEATURES_EN],
        "[/list]",
    ]

    if notes_en:
        lines += [
            "",
            "[h2]Notes[/h2]",
            "[list]",
            *[f"[*] {n}" for n in notes_en],
            "[/list]",
        ]

    lines += [
        "",
        "[h2]Credits[/h2]",
        "[list]",
        *[f"[*] {c}" for c in CREDITS_EN],
        "[/list]",
        "",
        "[hr][/hr]",
        "",
        # --- CHINESE SECTION ---
        f"[h1][CW 2.5] 使命召唤：无限战争 — {pack_zh}[/h1]",
        f"将《使命召唤：无限战争》中的 [b]{pack_zh}[/b] 完整移植至 Garry's Mod [b]CW 2.5[/b] 武器基类，保留原版动画、音效、配件与专属机制。",
        "",
        "[h2]必需前置[/h2]",
        "[list]",
        "[*] [b]Customizable Weaponry 2.0 / 2.5 Base[/b]（请在右侧「所需物品」中订阅）",
        "[*] [b][CW 2.5] COD: Infinite Warfare — Shared Base[/b]（共享核心与配件包，必装）",
        "[/list]",
        "",
        f"[h2]包含武器（共 {len(weapons_zh)} 把）[/h2]",
        "[list]",
        *[f"[*] {w}" for w in weapons_zh],
        "[/list]",
        "",
        "[h2]主要特性[/h2]",
        "[list]",
        *[f"[*] {f}" for f in COMMON_FEATURES_ZH],
        "[/list]",
    ]

    if notes_zh:
        lines += [
            "",
            "[h2]使用说明[/h2]",
            "[list]",
            *[f"[*] {n}" for n in notes_zh],
            "[/list]",
        ]

    lines += [
        "",
        "[h2]致谢[/h2]",
        "[list]",
        *[f"[*] {c}" for c in CREDITS_ZH],
        "[/list]",
        "",
        "[b]Spawn Category / 生成分类：[/b] [code]CW 2.5 - Infinite Warfare[/code]",
        "",
        f"[spoiler]Tags: {COMMON_TAGS}, {tags}[/spoiler]",
    ]

    return "\n".join(lines).strip() + "\n"


def build_shared_pack_bbcode() -> str:
    lines = [
        "[h1][CW 2.5] Call of Duty: Infinite Warfare — Shared Base & Attachments[/h1]",
        "Core dependency pack required by all [b][CW 2.5] COD: Infinite Warfare[/b] weapon packs. Provides the shared CoD weapon base, runtime utilities, reticles, and 27 shared IW7 attachments.",
        "",
        "[b]Note:[/b] This pack contains [b]no standalone weapons[/b] by itself — subscribe to any of the IW7 weapon category packs (Assault Rifles, SMGs, Shotguns, LMGs, Sniper Rifles, Pistols, Launchers) to use them in-game.",
        "",
        "[h2]Requirements[/h2]",
        "[list]",
        "[*] [b]Customizable Weaponry 2.0 / 2.5 Base[/b] (Check Required Items on the right)",
        "[/list]",
        "",
        "[h2]What's Included[/h2]",
        "[list]",
        "[*] [b]Shared Weapon Base & Runtime[/b] — Unified CoD CW 2.5 SWEP base ([code]weapon_cw_cod_base[/code]), reticle scaling, physical bullet tracers, and dual-mode / Akimbo / charge mechanics.",
        "[*] [b]Optics & Scopes[/b] — Reflex, ELO Sight, VMC (Variable Zoom Hybrid), ACOG Digital, Thermal Hybrid, Phase Tracker, plus dedicated sniper & weapon-specific scopes.",
        "[*] [b]Muzzles & Suppressors[/b] — Ballistic & Energy Suppressors (multiple variants).",
        "[*] [b]Underbarrel & Grips[/b] — Shared tactical foregrips and weapon-specific foregrips.",
        "[/list]",
        "",
        "[h2]Credits[/h2]",
        "[list]",
        *[f"[*] {c}" for c in CREDITS_EN],
        "[/list]",
        "",
        "[hr][/hr]",
        "",
        "[h1][CW 2.5] 使命召唤：无限战争 — 共享核心与配件包[/h1]",
        "所有 [b][CW 2.5] COD: Infinite Warfare[/b] 武器分包的[b]必装前置依赖[/b]，包含通用 CoD 武器基类、运行时组件、准星缩放与 27 个共享原版配件。",
        "",
        "[b]注意：[/b] 本包本身[b]不包含可独立生成的武器[/b]，请搭配任意 IW7 武器分包（突击步枪 / 冲锋枪 / 霰弹枪 / 轻机枪 / 狙击步枪 / 手枪 / 发射器）一起订阅使用。",
        "",
        "[h2]必需前置[/h2]",
        "[list]",
        "[*] [b]Customizable Weaponry 2.0 / 2.5 Base[/b]（请在右侧「所需物品」中订阅）",
        "[/list]",
        "",
        "[h2]包含内容[/h2]",
        "[list]",
        "[*] [b]共享武器基类与运行时[/b] — 统一 CoD CW 2.5 基类（[code]weapon_cw_cod_base[/code]）、准星比例适配、物理曳光弹、双形态 / 双持 / 蓄力等核心逻辑。",
        "[*] [b]共享瞄具与狙击镜[/b] — Reflex 红点、ELO、VMC 变倍混合镜、ACOG 数字镜、热成像混合镜、Phase Tracker 及多款专属狙击镜。",
        "[*] [b]枪口与消音器[/b] — 多款实弹与能量武器专用消音器。",
        "[*] [b]下挂与握把[/b] — 多款通用及专属战术前握把。",
        "[/list]",
        "",
        "[h2]致谢[/h2]",
        "[list]",
        *[f"[*] {c}" for c in CREDITS_ZH],
        "[/list]",
        "",
        (
            f"[spoiler]Tags: {COMMON_TAGS}, Shared, Base, Dependency, Required, Attachments, Optics, "
            "Scopes, Sight, Reflex, ELO, VMC, ACOG, Thermal, Hybrid, Suppressor, Silencer, Foregrip, "
            "Reticle, 共享包, 前置, 配件包, 瞄具, 消音器[/spoiler]"
        ),
    ]
    return "\n".join(lines).strip() + "\n"


PACKS = {
    "cw25_iw7_assault_rifles": dict(
        pack_en="Assault Rifles",
        pack_zh="突击步枪分包",
        weapons_en=[
            "[b]NV4[/b] — Full-auto ballistic assault rifle",
            "[b]R3K[/b] — 3-round burst energy assault rifle",
            "[b]KBAR-32[/b] — High fire-rate bullpup ballistic rifle",
            "[b]Type-2[/b] — Energy rifle with [b]Dual Akimbo SMG[/b] transform mode",
            "[b]Volk[/b] — Heavy-hitting energy assault rifle",
            "[b]OSA[/b] — Classic ballistic rifle with integrated [b]underbarrel grenade launcher[/b]",
            "[b]R-VN[/b] — 2-round burst energy rifle with [b]melee shock-taser[/b] transform mode",
            "[b]X-Eon[/b] — Suppressed energy assault rifle",
            "[b]G-Rail[/b] — Charge-capable railgun assault rifle",
        ],
        weapons_zh=[
            "[b]NV4[/b] — 全自动实弹突击步枪",
            "[b]R3K[/b] — 三连发能量突击步枪",
            "[b]KBAR-32[/b] — 高射速无托实弹突击步枪",
            "[b]Type-2[/b] — 能量步枪，支持拆分为[b]双持全自动冲锋手枪[/b]形态",
            "[b]Volk[/b] — 高伤害能量突击步枪",
            "[b]OSA[/b] — 经典实弹突击步枪，自带[b]下挂榴弹发射器[/b]",
            "[b]R-VN[/b] — 两连发能量步枪，支持切换[b]近战电击双刃[/b]形态",
            "[b]X-Eon[/b] — 集成消音能量突击步枪",
            "[b]G-Rail[/b] — 支持蓄力射击的磁轨突击步枪",
        ],
        notes_en=["Use your CW 2.5 firemode / alt-mode key to switch transforms (Type-2, R-VN) or underbarrel launcher (OSA)."],
        notes_zh=["使用 CW 2.5 切换模式键即可切换双形态（Type-2、R-VN）或下挂榴弹（OSA）。"],
        tags=(
            "Assault Rifle, Assault Rifles, AR, Rifle, NV4, M4, M4A1, R3K, KBAR-32, KBAR, Type-2, Type 2, "
            "Akimbo, Dual Wield, Volk, AK, AK47, AK-47, OSA, ARX-160, Grenade Launcher, R-VN, RVN, "
            "X-Eon, Xeon, G-Rail, Railgun, Energy Rifle, 突击步枪, 步枪"
        ),
    ),
    "cw25_iw7_smgs": dict(
        pack_en="SMGs",
        pack_zh="冲锋枪分包",
        weapons_en=[
            "[b]Erad[/b] — Full-auto energy submachine gun",
            "[b]FHR-40[/b] — Ultra-high fire-rate magnetic-feed SMG",
            "[b]Karma-45[/b] — Dual-magazine ballistic SMG",
            "[b]RPR Evo[/b] — Hybrid SMG with [b]Assault Rifle[/b] transform mode",
            "[b]VPR[/b] — Twin-barrel, dual-magazine ballistic SMG",
            "[b]Trencher[/b] — Classic-styled SMG with integrated [b]grenade launcher[/b]",
            "[b]Raijin-EMX[/b] — 4-round burst energy SMG with integrated [b]EMP launcher[/b]",
            "[b]MacTav-45[/b] — Classic UMP-style heavy ballistic SMG",
        ],
        weapons_zh=[
            "[b]Erad[/b] — 全自动能量冲锋枪",
            "[b]FHR-40[/b] — 超高射速实弹冲锋枪",
            "[b]Karma-45[/b] — 双弹匣设计实弹冲锋枪",
            "[b]RPR Evo[/b] — 变形冲锋枪，支持切换为[b]突击步枪[/b]形态",
            "[b]VPR[/b] — 双枪管双弹匣高速冲锋枪",
            "[b]Trencher[/b] — 复古造型冲锋枪，自带[b]下挂榴弹[/b]",
            "[b]Raijin-EMX[/b] — 四连发能量冲锋枪，自带 [b]EMP 发射器[/b]",
            "[b]MacTav-45[/b] — 经典大口径实弹冲锋枪",
        ],
        notes_en=["Use your CW 2.5 firemode / alt-mode key to toggle RPR Evo's AR mode or integrated launchers (Trencher, Raijin-EMX)."],
        notes_zh=["使用 CW 2.5 切换模式键即可切换 RPR Evo 的步枪形态，或启用 Trencher / Raijin-EMX 的集成发射器。"],
        tags=(
            "SMG, SMGs, Submachine Gun, PDW, Erad, FHR-40, FHR40, P90, Karma-45, Karma 45, Vector, Kriss Vector, "
            "RPR Evo, Ripper, VPR, Trencher, MP28, Raijin-EMX, Raijin, MacTav-45, MacTav, UMP, UMP45, UMP-45, "
            "冲锋枪"
        ),
    ),
    "cw25_iw7_shotguns": dict(
        pack_en="Shotguns",
        pack_zh="霰弹枪分包",
        weapons_en=[
            "[b]Reaver[/b] — Semi-auto rotary-magazine ballistic shotgun",
            "[b]Banshee[/b] — Pump-action sonic energy shotgun",
            "[b]DCM-8[/b] — Full-auto rapid-fire energy shotgun",
            "[b]S-Ravage[/b] — Classic pump-action ballistic shotgun",
            "[b]M.2187[/b] — Lever-action shotgun with [b]Akimbo[/b] support",
        ],
        weapons_zh=[
            "[b]Reaver[/b] — 半自动滚筒供弹实弹霰弹枪",
            "[b]Banshee[/b] — 泵动式声波能量霰弹枪",
            "[b]DCM-8[/b] — 全自动高射速能量霰弹枪",
            "[b]S-Ravage[/b] — 经典泵动式实弹霰弹枪",
            "[b]M.2187[/b] — 杠杆式霰弹枪，支持[b]双持[/b]",
        ],
        tags=(
            "Shotgun, Shotguns, Pump Action, Lever Action, Reaver, Banshee, Sonic, DCM-8, DCM8, "
            "S-Ravage, SPAS-12, SPAS 12, M.2187, M2187, Model 1887, 1887, Akimbo, Dual Wield, "
            "霰弹枪, 喷子"
        ),
    ),
    "cw25_iw7_lmgs": dict(
        pack_en="LMGs",
        pack_zh="轻机枪分包",
        weapons_en=[
            "[b]R.A.W.[/b] — Heavy-hitting full-auto energy LMG",
            "[b]Mauler[/b] — High-capacity ballistic LMG",
            "[b]Titan[/b] — High fire-rate energy LMG",
            "[b]Auger[/b] — Rotary-barrel ramp-up minigun LMG",
            "[b]Atlas[/b] — Heavy ballistic LMG with integrated [b]smoke launcher[/b]",
        ],
        weapons_zh=[
            "[b]R.A.W.[/b] — 高威力全自动能量轻机枪",
            "[b]Mauler[/b] — 大弹容实弹轻机枪",
            "[b]Titan[/b] — 高射速能量轻机枪",
            "[b]Auger[/b] — 旋转多管递增射速加特林轻机枪",
            "[b]Atlas[/b] — 重型实弹轻机枪，自带[b]烟雾弹发射器[/b]",
        ],
        tags=(
            "LMG, LMGs, Light Machine Gun, Machine Gun, Heavy, Minigun, R.A.W., RAW, Mauler, "
            "Titan, Auger, Rotary, Atlas, SAW, 轻机枪, 机枪, 加特林"
        ),
    ),
    "cw25_iw7_sniper_rifles": dict(
        pack_en="Sniper Rifles",
        pack_zh="狙击步枪分包",
        weapons_en=[
            "[b]KBS Longbow[/b] — Heavy bolt-action ballistic sniper rifle",
            "[b]EBR-800[/b] — Energy sniper rifle with [b]Full-Auto AR[/b] transform mode",
            "[b]DMR-1[/b] — Semi-auto ballistic marksman rifle",
            "[b]TF-141[/b] — Classic Intervention-style bolt-action sniper rifle",
            "[b]Trek-50[/b] — Single-shot .50 cal anti-materiel ballistic sniper",
            "[b]Proteus[/b] — Hybrid bolt-action sniper with [b]Shotgun[/b] transform mode",
            "[b]M1[/b] — Classic semi-auto battle / marksman rifle",
        ],
        weapons_zh=[
            "[b]KBS Longbow[/b] — 重型栓动实弹狙击步枪",
            "[b]EBR-800[/b] — 能量狙击步枪，支持切换为[b]全自动突击步枪[/b]形态",
            "[b]DMR-1[/b] — 半自动精确射手步枪",
            "[b]TF-141[/b] — 经典干预式栓动狙击步枪",
            "[b]Trek-50[/b] — 单发 .50 口径重型反器材狙击枪",
            "[b]Proteus[/b] — 混合型栓动狙击枪，支持切换为[b]霰弹枪[/b]形态",
            "[b]M1[/b] — 经典半自动战斗 / 射手步枪",
        ],
        notes_en=["Use your CW 2.5 firemode / alt-mode key to switch EBR-800 (AR mode) and Proteus (Shotgun mode)."],
        notes_zh=["使用 CW 2.5 切换模式键即可切换 EBR-800（步枪形态）与 Proteus（霰弹形态）。"],
        tags=(
            "Sniper, Snipers, Sniper Rifle, Marksman, DMR, Bolt Action, Anti-Materiel, "
            "KBS Longbow, Longbow, EBR-800, EBR800, M14, DMR-1, DMR1, TF-141, TF141, Intervention, CheyTac, M200, "
            "Trek-50, Trek 50, .50 Cal, 50 Cal, Proteus, M1, M1 Garand, Garand, 狙击枪, 狙击步枪, 射手步枪"
        ),
    ),
    "cw25_iw7_pistols": dict(
        pack_en="Pistols",
        pack_zh="手枪分包",
        weapons_en=[
            "[b]EMC[/b] — Semi-auto energy pistol",
            "[b]Oni[/b] — Full-auto ramp-up energy machine pistol",
            "[b]Hailstorm[/b] — 3-round burst ballistic revolver",
            "[b]UDM[/b] — Full-auto heavy ballistic pistol",
            "[b]Stallion .44[/b] — Classic high-power .44 revolver",
            "[b]Hornet[/b] — High fire-rate full-auto machine pistol",
        ],
        weapons_zh=[
            "[b]EMC[/b] — 半自动能量手枪",
            "[b]Oni[/b] — 递增射速全自动能量冲锋手枪",
            "[b]Hailstorm[/b] — 三连发实弹左轮手枪",
            "[b]UDM[/b] — 全自动重型实弹手枪",
            "[b]Stallion .44[/b] — 经典大威力 .44 左轮手枪",
            "[b]Hornet[/b] — 超高射速全自动冲锋手枪",
        ],
        notes_en=["Supports Akimbo / dual-wield attachments in the CW 2.5 customization menu."],
        notes_zh=["支持在 CW 2.5 改装菜单中装配双持配件。"],
        tags=(
            "Pistol, Pistols, Handgun, Sidearm, Revolver, Machine Pistol, Akimbo, Dual Wield, "
            "EMC, Oni, Hailstorm, UDM, Stallion .44, Stallion 44, Magnum, .44, Hornet, G18, G18C, Glock, "
            "手枪, 左轮, 双持"
        ),
    ),
    "cw25_iw7_launchers": dict(
        pack_en="Launchers",
        pack_zh="发射器分包",
        weapons_en=[
            "[b]Spartan SA3[/b] — Lock-on & free-fire heavy rocket launcher",
            "[b]P-LAW[/b] — Charge-fire plasma energy launcher",
            "[b]Venom-X[/b] — Bio-chemical explosive grenade launcher",
        ],
        weapons_zh=[
            "[b]Spartan SA3[/b] — 支持锁定与直瞄的重型火箭发射器",
            "[b]P-LAW[/b] — 蓄力式等离子能量发射器",
            "[b]Venom-X[/b] — 生化爆破榴弹发射器",
        ],
        tags=(
            "Launcher, Launchers, Rocket Launcher, RPG, Grenade Launcher, Explosive, Anti-Air, Lock-On, "
            "Spartan SA3, Spartan, SA3, P-LAW, PLAW, Plasma, Venom-X, Venom X, Extinction, "
            "发射器, 火箭筒, 榴弹发射器"
        ),
    ),
}


def main() -> None:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    shared_text = build_shared_pack_bbcode()
    (OUT_DIR / "cw25_iw7_shared.bbcode.txt").write_text(shared_text, encoding="utf-8")
    print(f"cw25_iw7_shared.bbcode.txt ({len(shared_text)} chars)")

    for pack_id, kwargs in PACKS.items():
        text = build_weapon_pack_bbcode(**kwargs)
        out_path = OUT_DIR / f"{pack_id}.bbcode.txt"
        out_path.write_text(text, encoding="utf-8")
        print(f"{out_path.name} ({len(text)} chars)")


if __name__ == "__main__":
    main()
