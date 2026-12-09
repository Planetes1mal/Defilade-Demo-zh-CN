import argparse
from collections import Counter
from dataclasses import asdict, dataclass
import json
from pathlib import Path
import re
import sys


DEFAULT_CATALOG = Path(__file__).with_name("translations") / "zh-CN.json"
FORMAT_TOKEN = re.compile(
    r"%%|%(?:\d+\$)?[-+#0]*(?:\d+|\*)?(?:\.(?:\d+|\*))?[a-zA-Z]|%"
    r"|\{\{|\}\}|\{[^{}\r\n]*\}|[{}]|\$\d+"
    r"|\[/?[A-Za-z][A-Za-z0-9_]*(?:=[^\]\r\n]*)?\]|</?[A-Za-z][^>\r\n]*>"
    r"|\r\n|[\r\n\t]|\\[nrt]| {2,}"
)


@dataclass(frozen=True)
class Text:
    context: str
    source: str
    id: str | None

    @property
    def key(self) -> tuple[str, str]:
        return self.context, self.source

    @property
    def locator(self) -> tuple[str, str] | None:
        if self.id is not None:
            return self.context, self.id
        return None


@dataclass(frozen=True)
class Rule(Text):
    target: str | None


@dataclass(frozen=True)
class Decision(Text):
    target: str
    reason: str | None
    community_reason: str | None = None


@dataclass(frozen=True)
class Report:
    lang: str
    entries: tuple[Decision, ...]
    missing: tuple[Decision, ...]


def read_json(data: bytes) -> object:
    def unique_fields(pairs: list[tuple[str, object]]) -> dict[str, object]:
        fields = dict(pairs)
        if len(fields) != len(pairs):
            raise ValueError("JSON 对象内有重复字段。")
        return fields

    return json.loads(data, object_pairs_hook=unique_fields)


def read_text(raw: object, *, is_rule: bool) -> Text:
    allowed = {"context", "source", "id", "target"} if is_rule else {"context", "source", "id"}
    if not isinstance(raw, dict) or raw.keys() - allowed:
        raise ValueError("文本条目包含无效字段。")
    context, source, native_id = raw.get("context"), raw.get("source"), raw.get("id")
    if not isinstance(context, str) or not context.strip():
        raise ValueError("context 必须是非空字符串。")
    if not isinstance(source, str) or not source.strip():
        raise ValueError("source 必须是非空字符串。")
    if native_id is not None and (not isinstance(native_id, str) or not native_id.strip()):
        raise ValueError("id 必须是非空字符串或 null。")
    return Text(context, source, native_id)


def load_catalog(data: bytes) -> tuple[str, tuple[Rule, ...]]:
    raw = read_json(data)
    if not isinstance(raw, dict) or raw.keys() != {"lang", "entries"}:
        raise ValueError("译表必须包含 lang 和 entries。")
    lang = raw["lang"]
    if not isinstance(lang, str) or not lang.strip() or not isinstance(raw["entries"], list):
        raise ValueError("lang 必须是非空字符串，entries 必须是数组。")

    rules = []
    keys = set()
    locators = set()
    for raw_rule in raw["entries"]:
        item = read_text(raw_rule, is_rule=True)
        target = raw_rule.get("target")
        if "target" not in raw_rule or (target is not None and (not isinstance(target, str) or not target.strip())):
            raise ValueError("target 必须是非空字符串或 null。")
        if item.key in keys or item.locator in locators:
            raise ValueError(f"译表条目重复（{item.context}，{item.id or item.source}）。")
        keys.add(item.key)
        if item.locator is not None:
            locators.add(item.locator)
        rules.append(Rule(item.context, item.source, item.id, target))
    return lang, tuple(rules)


def load_observations(data: bytes) -> tuple[Text, ...]:
    rows = read_json(data)
    if not isinstance(rows, list):
        raise ValueError("观察清单必须是数组。")
    return tuple(read_text(row, is_rule=False) for row in rows)


def format_signature(text: str) -> tuple[str, str, list[str]]:
    leading = text[:len(text) - len(text.lstrip())]
    trailing = text[len(text.rstrip()):]
    return leading, trailing, FORMAT_TOKEN.findall(text)


def match_target(
    item: Text, by_text: dict[tuple[str, str], Rule], by_id: dict[tuple[str, str], Rule],
) -> tuple[str | None, str | None]:
    locator = item.locator
    rule_by_id = by_id.get(locator) if locator is not None else None
    if rule_by_id is not None and item.source != rule_by_id.source:
        return None, "source_changed"

    rule = by_text.get(item.key)
    if rule is None:
        return None, "new_source"
    if rule.id is not None and item.id != rule.id:
        return None, "id_missing" if item.id is None else "id_mismatch"
    if rule.target is None:
        return None, "untranslated"
    if format_signature(item.source) != format_signature(rule.target):
        return None, "format_mismatch"
    return rule.target, None


def compare(lang: str, rules: tuple[Rule, ...], observations: tuple[Text, ...]) -> Report:
    by_text = {rule.key: rule for rule in rules}
    by_id = {rule.locator: rule for rule in rules if rule.locator is not None}
    key_counts = Counter(item.key for item in observations)
    id_counts = Counter(item.locator for item in observations if item.locator is not None)
    contexts_by_source: dict[str, set[str]] = {}
    for item in (*rules, *observations):
        contexts_by_source.setdefault(item.source, set()).add(item.context)

    decisions = []
    for item in observations:
        if id_counts[item.locator] > 1:
            target, reason = None, "duplicate_id"
        elif key_counts[item.key] > 1:
            target, reason = None, "duplicate_observation"
        else:
            target, reason = match_target(item, by_text, by_id)
        community_reason = None
        if target is not None and len(contexts_by_source[item.source]) > 1:
            community_reason = "ambiguous_global_source"
        decisions.append(Decision(item.context, item.source, item.id, target or item.source, reason, community_reason))

    missing = tuple(
        Decision(rule.context, rule.source, rule.id, rule.source, "not_observed")
        for rule in rules if rule.key not in key_counts and rule.locator not in id_counts
    )
    return Report(lang, tuple(decisions), missing)


def community_data(report: Report, context: str) -> dict:
    return {
        "lang": report.lang,
        "ui": {
            item.source: item.target
            for item in report.entries
            if item.context == context and item.reason is None and item.community_reason is None
        },
        "sinks": {},
        "tutorial_clips": {},
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="根据观察清单核对 Defilade 的简体中文译表。")
    parser.add_argument("observations", help="观察清单的 JSON 路径。用 - 从标准输入读取。")
    parser.add_argument("--catalog", type=Path, default=DEFAULT_CATALOG, help="译表 JSON 路径。")
    parser.add_argument("--community-context", help="仅为指定上下文导出社区加载器的译表。")
    args = parser.parse_args()
    try:
        lang, rules = load_catalog(args.catalog.read_bytes())
        if args.community_context is not None and not any(rule.context == args.community_context for rule in rules):
            raise ValueError(f"译表中没有上下文 {args.community_context}。")
        data = sys.stdin.buffer.read() if args.observations == "-" else Path(args.observations).read_bytes()
        report = compare(lang, rules, load_observations(data))
    except (OSError, ValueError) as error:
        parser.error(str(error))

    output = asdict(report) if args.community_context is None else community_data(report, args.community_context)
    sys.stdout.buffer.write((json.dumps(output, ensure_ascii=False, indent=2) + "\n").encode("utf-8"))


if __name__ == "__main__":
    main()
