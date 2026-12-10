from pathlib import Path

ROOT = Path(__file__).resolve().parent
BASE = "defilade_zh/"


def replace_once(source: bytes, pattern: bytes, replacement: bytes) -> bytes:
    if source.count(pattern) != 1:
        raise ValueError(f"Expected exactly one v0.2.4 typography anchor: {pattern!r}")
    return source.replace(pattern, replacement)


def apply(files: dict[str, bytes]) -> None:
    profile_path = BASE + "font_profile.gd"
    if profile_path in files:
        raise ValueError("Typography profile already present")
    files[profile_path] = (ROOT / "font_profile.gd").read_bytes()

    font_path = BASE + "font_patch.gd"
    font = files[font_path].replace(b"\r\n", b"\n")
    font = replace_once(
        font,
        b'const _MENU_STYLE := "res://scripts/ui/menu_style.gd"',
        b'const _TYPOGRAPHY := preload("font_profile.gd")\n'
        b'const _MENU_STYLE := "res://scripts/ui/menu_style.gd"',
    )
    font = replace_once(
        font,
        b"\tff.data = _match_line_height(data)\n",
        b"\tff.data = _match_line_height(data)\n\t_TYPOGRAPHY.configure(ff)\n",
    )
    font = replace_once(
        font,
        b"var w := 700 if latin_weight > 500 else 400",
        b"var w := _TYPOGRAPHY.weight(latin_weight)",
    )
    files[font_path] = replace_once(
        font,
        b"\t_noto = ff\n",
        b"\t_noto = ff\n"
        b'\tif lang == "zh_CN":\n'
        b"\t\tvar tree := Engine.get_main_loop() as SceneTree\n"
        b"\t\tif tree != null and not tree.node_added.is_connected(_TYPOGRAPHY.style_label):\n"
        b"\t\t\ttree.node_added.connect(_TYPOGRAPHY.style_label)\n",
    )

    patcher_path = BASE + "patcher.gd"
    patcher = files[patcher_path].replace(b"\r\n", b"\n")
    patcher = replace_once(
        patcher,
        b"const VARIANT_NIL := 0",
        b'const _TYPOGRAPHY := preload("font_profile.gd")\n\nconst VARIANT_NIL := 0',
    )
    patcher = replace_once(
        patcher,
        b"\tvar const_bytes := PackedByteArray()\n",
        b"\tvar const_bytes := PackedByteArray()\n\tvar typography_numbers: Dictionary = {}\n",
    )
    patcher = replace_once(
        patcher,
        b"static func parse_gdc(raw: PackedByteArray) -> Gdc:",
        b"static func parse_gdc(raw: PackedByteArray, read_typography: bool = false) -> Gdc:",
    )
    patcher = replace_once(
        patcher,
        b"\t\t\tpos += 8 if (flags & HEADER_FLAG_64) != 0 else 4\n",
        b"\t\t\tvar width := 8 if (flags & HEADER_FLAG_64) != 0 else 4\n"
        b"\t\t\tif read_typography and pos + width <= body.size():\n"
        b"\t\t\t\tg.typography_numbers[cidx] = bytes_to_var(body.slice(pos - 4, pos + width))\n"
        b"\t\t\tpos += width\n",
    )
    patcher = replace_once(
        patcher,
        b"\tvar g := parse_gdc(raw)\n\tif g == null:\n\t\treturn PackedByteArray()\n\tvar wrap_ok:",
        b'\tvar is_coach := ctx == "scripts/ui/coach.gdc"\n'
        b'\tvar is_guide := ctx == "scripts/ui/ui_guide.gdc"\n'
        b'\tvar is_card := ctx == "scripts/ui/console_look.gdc"\n'
        b'\tvar is_sidebar := ctx == "scripts/ui/rts_sidebar.gdc"\n'
        b"\tvar g := parse_gdc(raw, is_coach or is_guide or is_card or is_sidebar)\n"
        b"\tif g == null:\n\t\treturn PackedByteArray()\n"
        b"\tif is_sidebar:\n\t\treturn serialize_gdc(g) if _TYPOGRAPHY.adjust_card(raw, g, true) else PackedByteArray()\n"
        b"\tvar wrap_ok:",
    )
    files[patcher_path] = replace_once(
        patcher,
        b"\tvar changed := _redirect_wrap_splits(g, wrap_ok) if not wrap_ok.is_empty() else 0\n",
        b"\tvar changed := _redirect_wrap_splits(g, wrap_ok) if not wrap_ok.is_empty() else 0\n"
        b"\tif is_coach and _TYPOGRAPHY.adjust_coach(raw, g):\n\t\tchanged += 1\n"
        b"\telif is_guide and _TYPOGRAPHY.adjust_guide(raw, g):\n\t\tchanged += 1\n"
        b'\telif is_card:\n\t\tvar caption_hook := [["_foot_lines", "word", "#w"]]\n'
        b"\t\tif not find_hook_points(g, caption_hook).is_empty() and _TYPOGRAPHY.adjust_card(raw, g, false):\n"
        b"\t\t\thooks = hooks + caption_hook\n\t\t\tchanged += 1\n",
    )
