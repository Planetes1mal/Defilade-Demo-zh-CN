"""根据已署名的社区译表和本地复核记录构建简中补丁。"""

import argparse
from collections import Counter, defaultdict
import hashlib
import json
from pathlib import Path
import re
import shutil
import sys
import tempfile
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED


ROOT = Path(__file__).resolve().parent
NATIVE = ROOT.parent
PROJECT = NATIVE.parent
TOOLS = PROJECT / "tools"
UPSTREAM = TOOLS / "defilade-localization"
SOURCE = UPSTREAM / "source-v0.2.4"
RELEASE = UPSTREAM / "Defilade_zh-win64-v0.2.4.zip"
EVIDENCE = PROJECT / "evidence" / "full-catalog"
VERSION = "0.2.2"
LANG = "zh_CN"
BASE = "defilade_zh/"
MESSAGES = BASE + "messages_zh_CN.json"
SCOPE = "tester-menu/main"
PINNED = {
    RELEASE: "fa882be973c3593ec1356e840005c588feae4525511872d40dea8c1083034e9e",
    SOURCE / "LICENSE": "bfc8d872b5c5d5abb5725b3920bfe870261a827915612dc0fa25ea11ac411bb0",
    SOURCE / "LICENSE-CC-BY-4.0.txt": "f57a9dcc1a28923513bbaef751d71f174b9afe9ab128fa73c6fc992877c56b19",
    SOURCE / "data/zh_CN.po": "5a21fae4cabbc145b3e2cd167e3691f51dd61a1fd89de6ebccfb9b76e838aa8e",
    SOURCE / "data/patterns.json": "bca4fbb6975709de6456e89cf058afd43e459b79a2073dc8680f5d437f2b680f",
    SOURCE / "data/sinks.json": "97bc6a2ed583d60a90e0c2f2374b4f4c71c3e2a10c4815d40f2cf4510ca066a2",
    SOURCE / "scripts/build.py": "39cbeed704ec717f5b3c16c1e0b54415ef32e20022480f3ffc77e1fb36932632",
    SOURCE / "scripts/patterns.py": "9f03c4e57679ca56c03d9c454f11a06251985ba19724f5fcda7b5af5166c2436",
    SOURCE / "scripts/verify.py": "48c0cda78e77e4a3ebbad0875fb79d7a3ed01d8e7d8a4e153d5b4dcd41a17242",
}
COMPONENT_FILES = (
    "VERSION", "bootstrap.gd", "translator.gd", "font_patch.gd", "credit.gd", "patcher.gd",
    "icudt_godot.dat", "fonts/NotoSansSC[wght].ttf", "licenses/OFL-NotoSansSC.txt", "licenses/ICU-LICENSE.txt",
)
CATALOG_INPUTS = ("patterns.json", "sinks.json")
PRINTF = re.compile(r"%%|%[-+0]*(?:\d+|\*)?(?:\.(?:\d+|\*))?[scdoxXfv]")
BRACE = re.compile(r"\{[a-zA-Z0-9_]+\}")
BBCODE = re.compile(r"\[/?[a-zA-Z_][a-zA-Z_0-9]*(?:=[^\]]*)?\]")
LAYOUT = re.compile(r"\r\n|[\r\n\t]|\\[nrt]")
SCRIPT_CONTEXT = re.compile(r"script:scripts/[A-Za-z0-9_./-]+\.gd\Z")


def digest(data):
    return hashlib.sha256(data).hexdigest()


def json_bytes(value):
    return (json.dumps(value, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")


def load_maintenance(paths, read_json):
    rows = {}
    for path in paths or []:
        items = read_json(path.read_bytes())
        if not isinstance(items, list):
            raise ValueError(f"复核与新增记录必须是 JSON 数组。{path}")
        for index, item in enumerate(items, 1):
            if not isinstance(item, dict) or not isinstance(item.get("context"), str) or not isinstance(item.get("source"), str):
                raise ValueError(f"第 {index} 项缺少 context 或 source。{path}")
            key = item["context"], item["source"]
            previous = rows.get(key)
            if previous is not None and previous[0] != item:
                raise ValueError(f"{previous[1]} 与 {path} 的第 {index} 项同键异译：{key!r}。")
            rows[key] = item, path
    return [item for item, _ in rows.values()]


def replace_once(data, source, replacement):
    if data.count(source) != 1:
        raise ValueError(f"组件中应正好出现一次 {source!r}。")
    return data.replace(source, replacement, 1)


def format_signature(text):
    leading = text[:len(text) - len(text.lstrip())]
    trailing = text[len(text.rstrip()):]
    return leading, trailing, PRINTF.findall(text), sorted(BRACE.findall(text)), BBCODE.findall(text), LAYOUT.findall(text)


def apply_reviews(po, review, new_entry=None):
    originals = {(entry.msgctxt, entry.msgid): entry for entry in po if not entry.obsolete}
    rows = set()
    applied = []
    rejected = []
    for item in review:
        if (not isinstance(item, dict) or set(item) != {"context", "source", "target"} or
                not all(isinstance(value, str) and value.strip() for value in item.values())):
            raise ValueError("复核记录必须提供非空的 context、source、target 字符串。")
        key = item["context"], item["source"]
        if key[0] not in ("ui", "script") and not SCRIPT_CONTEXT.fullmatch(key[0]):
            raise ValueError(f"不支持的译文上下文 {key[0]!r}。")
        if key in rows:
            raise ValueError(f"复核记录重复 {key!r}。")
        rows.add(key)
        entry = originals.get(key)
        target = item["target"]
        if entry is None and new_entry is None:
            rejected.append({**item, "reason": "未匹配到同上下文的原文"})
        elif entry is not None and new_entry is not None:
            rejected.append({**item, "reason": "原文已存在，请登记为复核记录"})
        elif format_signature(key[1]) != format_signature(target):
            rejected.append({**item, "reason": "占位符、BBCode 或行尾格式不同"})
        else:
            if entry is None:
                entry = new_entry(msgctxt=key[0], msgid=key[1])
                if key[0].startswith("script:"):
                    entry.occurrences = [(key[0].removeprefix("script:"), "")]
                po.append(entry)
            entry.msgstr = target
            entry.flags = [flag for flag in entry.flags if flag != "fuzzy"]
            applied.append(item)
    return applied, rejected


def prune_ambiguous_aliases(po, messages, patterns, auto_patterns):
    aliases = defaultdict(list)
    explicit = set()
    for entry in po:
        if entry.obsolete or "fuzzy" in entry.flags or not entry.msgstr.strip():
            continue
        aliases[(entry.msgctxt, entry.msgid.upper())].append(entry)
        explicit.add((entry.msgctxt, entry.msgid))

    removed = []
    regexes = set()
    for (context, alias), entries in aliases.items():
        if len({entry.msgstr for entry in entries}) < 2 or (context, alias) in explicit:
            continue
        prefix = (
            context.removeprefix("script:").removesuffix(".gd") + ".gdc\x04" if context.startswith("script:")
            else "script\x04" if context == "script" else ""
        )
        if messages["ui"].pop(prefix + alias, None) is not None:
            removed.append({"context": context, "source": alias})
        for entry in entries:
            regexes.update(pattern.regex for pattern in auto_patterns([entry]) if not pattern.src)
    return removed, [pattern for pattern in patterns if pattern["regex"] not in regexes]


def prune_conflicting_patterns(po, patterns, auto_patterns):
    replacements = defaultdict(set)
    for entry in po:
        for pattern in auto_patterns([entry]):
            replacements[pattern.regex].add(pattern.replace)
    conflicts = sorted({pattern["regex"] for pattern in patterns if len(replacements[pattern["regex"]]) > 1})
    return conflicts, [pattern for pattern in patterns if pattern["regex"] not in conflicts]


def read_licenses():
    licenses = ROOT / "licenses"
    english = json.loads((licenses / "english-sha256.json").read_bytes())
    reference_sources = {
        "Apache-2.0": "开放原子开源基金会源译识，CC0。https://openatom.cn/law/translation/apache-2.0",
        "MPL-2.0": "开放原子开源基金会源译识，CC0。https://openatom.cn/law/translation/mpl-2.0",
        "CC-BY-4.0": "Creative Commons 正式简体中文法律文本。https://creativecommons.org/licenses/by/4.0/legalcode.zh-hans",
        "CC0-1.0": "Creative Commons 正式简体中文法律文本。https://creativecommons.org/publicdomain/zero/1.0/legalcode.zh-hans",
    }
    translations = json.loads((licenses / "own.json").read_bytes())
    for name in (*reference_sources, "FTL", "glslang"):
        translations[name] = (licenses / f"{name}.txt").read_text(encoding="utf-8").strip()
    if (len(english) != 20 or set(translations) != set(english) or
            any(not re.fullmatch(r"[0-9a-f]{64}", value) for value in english.values())):
        raise ValueError("中文许可证没有与实测英文清单逐项对应。")
    return {
        name: {
            "englishSha256": fingerprint,
            "translation": translations[name],
            "source": reference_sources.get(name, "补丁项目根据当前游戏中的英文原文提供的中文参考译文。"),
        }
        for name, fingerprint in english.items()
    }


def read_component():
    with ZipFile(RELEASE) as package:
        files = {"hid.dll": package.read("hid.dll")}
        files.update({BASE + name: package.read(BASE + name) for name in COMPONENT_FILES})
        messages = json.loads(package.read(MESSAGES))
        patterns = json.loads(package.read(BASE + "patterns_zh_CN.json"))
    return files, messages, patterns


def attach_radio(sinks):
    radio = json.loads((ROOT / "radio_sinks.json").read_bytes())
    if set(radio["file_calls"]) != set(radio["files"]) or set(radio["files"]) & set(sinks["file_calls"]):
        raise ValueError("电台自绘规则重复或没有对应文件。")
    sinks["file_calls"].update(radio["file_calls"])
    sinks["files"].extend(path for path in radio["files"] if path not in sinks["files"])


def attach_tutorial_guard(files, translated_clips):
    expected = json.loads((ROOT / "tutorial-expected.json").read_bytes())
    if (not isinstance(expected, dict) or set(expected) != set(translated_clips) or
            any(not isinstance(value, str) or not re.fullmatch(r"[0-9a-f]{64}", value) for value in expected.values())):
        raise ValueError("教程译文与已核实的英文字幕 SHA-256 不一一对应。")
    guard = (ROOT / "tutorial_guard.gd").read_bytes()
    files[BASE + "tutorial_guard.gd"] = guard
    patcher_path = BASE + "patcher.gd"
    patcher = files[patcher_path].replace(b"\r\n", b"\n")
    patcher = replace_once(
        patcher,
        b"static func _patch_tutorial_json(orig_text: String, clip_map: Dictionary) -> String:",
        b'const _TUTORIAL_GUARD := preload("tutorial_guard.gd")\n'
        b"const _TUTORIAL_EXPECTED := " + json_bytes(expected) +
        b"\nstatic func _patch_tutorial_json(orig_text: String, clip_map: Dictionary) -> String:",
    )
    files[patcher_path] = replace_once(
        patcher,
        b'\tvar changed := false\n\tfor clip in clips:\n'
        b'\t\tif not (clip is Dictionary):\n\t\t\tcontinue\n'
        b'\t\tvar fname := String(clip.get("file", ""))\n'
        b'\t\tif not clip_map.has(fname):',
        b'\tvar eligible := _TUTORIAL_GUARD.eligible(clips, _TUTORIAL_EXPECTED)\n'
        b'\tvar changed := false\n\tfor clip in clips:\n'
        b'\t\tif not (clip is Dictionary):\n\t\t\tcontinue\n'
        b'\t\tvar fname := String(clip.get("file", ""))\n'
        b'\t\tif not eligible.has(fname) or not clip_map.has(fname):',
    )


def attach_scope(files, messages, rules, token_pattern):
    from dataclasses import asdict

    messages["entries"] = []
    for rule in rules:
        if rule.context != SCOPE:
            raise ValueError(f"主菜单记录出现其他上下文 {rule.context!r}。")
        item = asdict(rule)
        if item["target"] is None:
            item["target"] = messages["ui"].get(item["source"])
        if item["target"] is not None and format_signature(item["source"]) != format_signature(item["target"]):
            raise ValueError(f"主菜单译文格式不同 {item['source']!r}。")
        messages["entries"].append(item)

    files[BASE + "bootstrap.gd"] = replace_once(
        files[BASE + "bootstrap.gd"], b'const _TRANSLATOR_SCRIPT := preload("translator.gd")',
        b'const _TRANSLATOR_SCRIPT := preload("menu_translation.gd")',
    )
    files[BASE + "translator.gd"] = replace_once(
        files[BASE + "translator.gd"].replace(b"\r\n", b"\n"),
        b'if FileAccess.file_exists(patterns_path):\n\t\tvar p_parsed: Variant = JSON.parse_string(FileAccess.get_file_as_string(patterns_path))',
        b'if parsed.has("patterns"):\n\t\tvar p_parsed: Variant = parsed.get("patterns")',
    )
    files[BASE + "menu_translation.gd"] = replace_once(
        (ROOT / "menu_translation.gd").read_bytes(), b"__FORMAT_PATTERN__", json.dumps(token_pattern).encode("ascii"),
    )
    files[BASE + "menu_scope.gd"] = replace_once(
        (NATIVE / "menu_scope.gd").read_bytes(), b'var domain: StringName = &""',
        b'var domain := StringName(DOMAIN_PREFIX + "untranslated")',
    )


def write_payload(output, files, tested_builds, version):
    manifest = {
        "schemaVersion": 1, "appId": 5592220, "version": version, "testedBuilds": sorted(set(tested_builds)),
        "files": [{"path": name, "sha256": digest(data)} for name, data in sorted(files.items())],
    }
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=output.parent, delete=False, suffix=".zip") as stream:
        staged = Path(stream.name)
    try:
        with ZipFile(staged, "w", compression=ZIP_DEFLATED) as payload:
            payload.writestr(ZipInfo("payload.json"), json_bytes(manifest), compress_type=ZIP_DEFLATED)
            for name, data in sorted(files.items()):
                payload.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)
        staged.replace(output)
    finally:
        staged.unlink(missing_ok=True)


def build_payload(output, review_paths, additions_paths, tested_builds, version, report_path):
    for path, expected in PINNED.items():
        if digest(path.read_bytes()) != expected:
            raise ValueError(f"上游基线的 SHA-256 不符。{path}")
    sys.path[:0] = [str(ROOT), str(NATIVE), str(SOURCE / "scripts"), str(TOOLS / "polib-1.2.0-py2.py3-none-any.whl")]
    import polib
    from build import compile_lang_bundle
    from catalog import FORMAT_TOKEN, load_catalog, read_json
    from combinations import extend_messages
    from patterns import auto_patterns
    from typography.build import apply as apply_typography

    files, published_messages, published_patterns = read_component()
    if compile_lang_bundle(SOURCE, LANG) != (published_messages, published_patterns):
        raise ValueError("上游源码无法生成固定发行版的译表和样板。")

    active_po = polib.pofile(str(SOURCE / "data" / f"{LANG}.po"))
    review = load_maintenance(review_paths, read_json)
    additions = load_maintenance(additions_paths, read_json)

    EVIDENCE.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=EVIDENCE) as staged:
        stage = Path(staged)
        (stage / "data").mkdir()
        for name in CATALOG_INPUTS:
            shutil.copyfile(SOURCE / "data" / name, stage / "data" / name)
        applied, rejected = apply_reviews(active_po, review)
        added, rejected_additions = apply_reviews(active_po, additions, polib.POEntry)
        active_po.save(stage / "data" / f"{LANG}.po")
        messages, patterns = compile_lang_bundle(stage, LANG)

    conflicting_patterns, patterns = prune_conflicting_patterns(active_po, patterns, auto_patterns)
    aliases, messages["patterns"] = prune_ambiguous_aliases(active_po, messages, patterns, auto_patterns)
    lang, rules = load_catalog((NATIVE / "translations" / "zh-CN.json").read_bytes())
    if messages["lang"] != lang or messages["sinks"] != published_messages["sinks"]:
        raise ValueError("译表语言或上游资源定位数据发生变化。")
    attach_scope(files, messages, rules, FORMAT_TOKEN.pattern)
    attach_radio(messages["sinks"])
    messages["sinks"]["files"].append("scripts/ui/rts_sidebar.gdc")
    combined = extend_messages(messages["ui"])
    messages["licenses"] = read_licenses()
    files[BASE + "licenses_scope.gd"] = (ROOT / "licenses_scope.gd").read_bytes()
    apply_typography(files)
    attach_tutorial_guard(files, messages["tutorial_clips"])

    files[MESSAGES] = json_bytes(messages)
    files[BASE + "NOTICE.txt"] = (ROOT / "NOTICE.txt").read_bytes()
    files[BASE + "licenses/COMPONENT-MIT.txt"] = (SOURCE / "LICENSE").read_bytes() + b"\n" + (PROJECT / "LICENSE").read_bytes()
    files[BASE + "licenses/TRANSLATIONS-CC-BY-4.0.txt"] = (SOURCE / "LICENSE-CC-BY-4.0.txt").read_bytes()
    files[BASE + "config.cfg"] = b'[defilade_zh]\nlang="zh_CN"\ncheck_update=false\nlog_missing=true\ndisable_sentry=true\n'
    write_payload(output, files, tested_builds, version)

    live_rows = [entry for entry in active_po if not entry.obsolete]
    evidence = {
        "version": version,
        "payloadSha256": digest(output.read_bytes()),
        "upstreamVersion": "v0.2.4",
        "upstreamBuild": "27136715",
        "sameVersionGameTestedBuilds": sorted(set(tested_builds)),
        "activeSourceEntries": len(live_rows),
        "pendingWithoutTranslation": sum(not row.msgstr.strip() for row in live_rows),
        "verbatimSourceEntries": sum(row.msgstr == row.msgid for row in live_rows),
        "runtimeKeysByContext": dict(Counter(key.rpartition("\x04")[0] or "ui" for key in messages["ui"])),
        "tutorialClips": len(messages.get("tutorial_clips", {})),
        "dynamicPatterns": len(messages["patterns"]),
        "combinedLabels": combined,
        "appliedReviews": applied,
        "rejectedReviews": rejected,
        "appliedAdditions": added,
        "rejectedAdditions": rejected_additions,
        "ambiguousUppercaseAliases": aliases,
        "conflictingPatterns": conflicting_patterns,
        "mainMenu": messages["entries"],
        "licenses": {
            name: {
                "englishSha256": info["englishSha256"],
                "translationSha256": digest(info["translation"].encode("utf-8")),
                "translationCharacters": len(info["translation"]),
                "source": info["source"],
            }
            for name, info in messages["licenses"].items()
        },
    }
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_bytes(json_bytes(evidence))
    print(f"{output}：{len(files)} 个文件，{len(messages['ui'])} 个查表键，{evidence['dynamicPatterns']} 个动态样板。")
    print(f"复核记录应用 {len(applied)} 项，退回 {len(rejected)} 项。SHA-256 {evidence['payloadSha256']}")
    print(f"新增原文应用 {len(added)} 项，退回 {len(rejected_additions)} 项。")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path, help="候选 payload.zip 路径。")
    review_group = parser.add_mutually_exclusive_group(required=True)
    review_group.add_argument("--review", type=Path, action="append", help="复核并通过的改译记录，可指定多次。")
    review_group.add_argument("--baseline-only", action="store_true", help="只构建上游译表和自有主菜单用词。")
    parser.add_argument("--additions", type=Path, action="append", help="本构建已确认且上游尚未登记的英文原文，可指定多次。")
    parser.add_argument("--tested-build", action="append", default=[], help="已经完成游戏内实测的 Steam 构建 ID。")
    parser.add_argument("--version", default=VERSION, help="包版本号，更新纯译文时可指定新版本。")
    parser.add_argument("--report", type=Path, default=EVIDENCE / "build.json", help="构建核对记录的路径。")
    args = parser.parse_args()
    if any(not re.fullmatch(r"[0-9]{1,20}", build) for build in args.tested_build):
        parser.error("Steam 构建 ID 必须是 1 到 20 位的数字。")
    if not re.fullmatch(r"(0|[1-9][0-9]{0,9})\.(0|[1-9][0-9]{0,9})\.(0|[1-9][0-9]{0,9})", args.version) or any(
        int(part) > 2147483647 for part in args.version.split(".")
    ):
        parser.error("包版本号必须使用 1.2.3 格式。")
    build_payload(args.output, args.review, args.additions, args.tested_build, args.version, args.report)
