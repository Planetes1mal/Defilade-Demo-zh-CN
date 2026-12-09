extends Node

const CREDITS_SCRIPT := "res://scripts/ui/credits_page.gd"
const ENGINE_NOTICE := "Godot Engine (engine notice)"
const REPORT := "user://defilade_demo_zh/licenses-review.json"

var entries: Dictionary

func _ready() -> void:
	get_tree().node_added.connect(_observe)

func _observe(node: Node) -> void:
	if node is VBoxContainer and node.get_script() != null and node.get_script().resource_path == CREDITS_SCRIPT:
		_watch.call_deferred(node)

func _watch(page: VBoxContainer) -> void:
	if not is_instance_valid(page):
		return
	var button := page.get("_swap_btn") as Button
	if button != null:
		button.pressed.connect(_render.bind(page), CONNECT_DEFERRED)
	_render(page)

func _render(page: VBoxContainer) -> void:
	if not is_instance_valid(page) or not page.get("on_licences"):
		return
	var body := page.get("_licences") as VBoxContainer
	if body == null or body.has_meta(&"defilade_bilingual_licenses"):
		return
	body.set_meta(&"defilade_bilingual_licenses", true)
	var originals := Engine.get_license_info()
	originals[ENGINE_NOTICE] = Engine.get_license_text()
	var labels: Array[Label] = []
	for child in body.get_children():
		if child is MarginContainer and child.get_child_count() == 1 and child.get_child(0) is Label:
			labels.append(child.get_child(0))
	var results: Dictionary = {}
	for key in entries:
		var row: Dictionary = entries[key]
		var english := String(originals.get(key, ""))
		var actual_hash := english.sha256_text()
		var result := {"actualSha256": actual_hash, "translated": false}
		results[key] = result
		if english.is_empty() or actual_hash != row.get("englishSha256"):
			result["reason"] = "原版许可证全文已变化"
			continue
		var expected := _paragraphs(english)
		var first := _find_original(labels, expected)
		if first < 0:
			result["reason"] = "无法唯一定位原版段落"
			continue
		for i in range(first, first + expected.size()):
			labels[i].auto_translate_mode = Node.AUTO_TRANSLATE_MODE_DISABLED
		var target := "中文参考译文\n\n" + String(row["translation"]) + "\n\n来源：" + String(row["source"]) + "\n\n英文原文"
		var insert_at := labels[first].get_parent().get_index()
		var existing := body.get_child_count()
		page.call("_text", body, target, labels[first].get_theme_color("font_color"))
		var additions := body.get_children().slice(existing)
		for child in additions:
			body.move_child(child, insert_at)
			insert_at += 1
		result["translated"] = true
		result["originalParagraphs"] = expected.size()
		result["newControls"] = additions.size()
	DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(REPORT.get_base_dir()))
	var file := FileAccess.open(REPORT, FileAccess.WRITE)
	if file != null:
		file.store_string(JSON.stringify(results, "\t"))

func _paragraphs(text: String) -> Array[String]:
	var result: Array[String] = []
	for chunk in text.strip_edges().split("\n\n", false):
		var paragraph := chunk.strip_edges(false, true)
		if not paragraph.strip_edges().is_empty():
			result.append(paragraph)
	return result

func _find_original(labels: Array[Label], expected: Array[String]) -> int:
	var found := -1
	if expected.is_empty():
		return found
	for start in range(labels.size() - expected.size() + 1):
		var equal := true
		for offset in expected.size():
			if labels[start + offset].text != expected[offset]:
				equal = false
				break
		if equal:
			if found >= 0:
				return -1
			found = start
	return found
