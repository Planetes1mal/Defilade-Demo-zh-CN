extends Node

const CONTEXT := "tester-menu/main"
const MENU_SCRIPT := "res://scripts/ui/tester_menu.gd"
const DOMAIN_PREFIX := "defilade_demo_zh.menu."
const REPORT := "user://defilade_demo_zh/menu-review.json"

var catalog_path: String
var token_pattern: String
var entries: Array = []
var menu: Node
var domains: Dictionary = {}
var previous_report := ""
var seen_rows: Dictionary = {}
var until_refresh := 0.0
var format_token := RegEx.new()

func _ready() -> void:
	name = "DefiladeMenuLocalization"
	if token_pattern.is_empty() or format_token.compile(token_pattern) != OK:
		push_warning("[Defilade Menu] Missing or invalid format-token definition")
		set_process(false)
		return
	var catalog: Variant = JSON.parse_string(FileAccess.get_file_as_string(catalog_path))
	if not catalog is Dictionary or catalog.get("lang") != "zh_CN" or not catalog.get("entries") is Array:
		push_warning("[Defilade Menu] Invalid Simplified Chinese catalog")
		set_process(false)
		return
	for entry: Variant in catalog.entries:
		if entry is Dictionary and entry.get("context") == CONTEXT and entry.get("source") is String:
			entries.append(entry)
	if FileAccess.file_exists(REPORT):
		var prior: Variant = JSON.parse_string(FileAccess.get_file_as_string(REPORT))
		if prior is Array:
			for row: Variant in prior:
				if row is Dictionary:
					seen_rows[JSON.stringify(row)] = row
	get_tree().node_added.connect(_observe)
	for layer in get_tree().root.find_children("*", "CanvasLayer", true, false):
		_observe(layer)

func _observe(node: Node) -> void:
	if node is CanvasLayer and node.get_script() != null and node.get_script().resource_path == MENU_SCRIPT:
		menu = node
		until_refresh = 0.0

func _process(delta: float) -> void:
	if not is_instance_valid(menu):
		return
	until_refresh -= delta
	if until_refresh > 0:
		return
	until_refresh = 0.25
	var page: Variant = menu.get("_main_page")
	if not page is VBoxContainer:
		_write_report([{"context": CONTEXT, "reason": "当前构建的主菜单结构与已验证版本不符"}])
		return
	refresh(page)

func _actions(button: Button) -> Array[String]:
	var ids: Array[String] = []
	for connection: Dictionary in button.pressed.get_connections():
		var callback: Callable = connection.callable
		if callback.get_object() == menu:
			ids.append(str(callback.get_method()))
	return ids

func _tokens(value: String) -> Array[String]:
	var tokens: Array[String] = []
	tokens.append(value.left(value.length() - value.strip_edges(true, false).length()))
	tokens.append(value.substr(value.strip_edges(false, true).length()))
	for match_result in format_token.search_all(value):
		tokens.append(match_result.get_string())
	return tokens

func refresh(page: VBoxContainer) -> void:
	var buttons: Array[Button] = []
	var ids: Dictionary = {}
	var texts: Dictionary = {}
	var actions: Dictionary = {}
	for child in page.get_children():
		if child is Button:
			buttons.append(child)
			var action := _actions(child)
			actions[child] = action
			for id in action:
				ids[id] = int(ids.get(id, 0)) + 1
			texts[child.text] = int(texts.get(child.text, 0)) + 1
	var review := []
	for button in buttons:
		var source := button.text
		var callbacks: Array = actions[button]
		var id: String = callbacks[0] if callbacks.size() == 1 else ""
		var by_text := entries.filter(func(e): return e.source == source)
		var candidates := entries.filter(func(e): return e.get("id") == id) if id != "" else []
		if candidates.is_empty():
			candidates = by_text.filter(func(e): return e.get("id") == null)
		var reason := ""
		var target := ""
		if callbacks.size() > 1 or (id != "" and ids[id] != 1) or texts[source] != 1 or candidates.size() > 1 or by_text.size() > 1:
			reason = "标识或原文有歧义"
		elif candidates.is_empty():
			reason = "新增或尚未登记"
		elif candidates[0].source != source:
			reason = "原文已改写"
		elif not candidates[0].get("target") is String or str(candidates[0].target).is_empty():
			reason = "待翻译"
		elif _tokens(source) != _tokens(candidates[0].target):
			reason = "占位符或格式标记不一致"
		else:
			target = candidates[0].target
		var current := button.get_translation_domain()
		var domain: StringName = &""
		if not target.is_empty() and (current == &"" or str(current).begins_with(DOMAIN_PREFIX)):
			domain = StringName(DOMAIN_PREFIX + (id if candidates[0].get("id") != null else source.sha256_text()))
			if not domains.has(domain):
				var translation := Translation.new()
				translation.locale = "zh_CN"
				translation.add_message(source, target)
				TranslationServer.get_or_add_domain(domain).add_translation(translation)
				domains[domain] = translation
		elif not target.is_empty():
			reason = "按钮已使用其他翻译域"
		if current != domain and (current == &"" or str(current).begins_with(DOMAIN_PREFIX)):
			button.set_translation_domain(domain)
			button.notification(NOTIFICATION_TRANSLATION_CHANGED)
		if not reason.is_empty():
			review.append({"context": CONTEXT, "id": id, "source": source, "reason": reason})
	_write_report(review)

func _write_report(rows: Array) -> void:
	for row in rows:
		seen_rows[JSON.stringify(row)] = row
	var report := JSON.stringify(seen_rows.values(), "\t")
	if report == previous_report:
		return
	var error := DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(REPORT.get_base_dir()))
	if error == OK:
		var file := FileAccess.open(REPORT, FileAccess.WRITE)
		if file != null:
			file.store_string(report)
			previous_report = report
			return
	push_warning("[Defilade Menu] Could not write " + REPORT)

func _exit_tree() -> void:
	for domain in domains:
		TranslationServer.get_or_add_domain(domain).remove_translation(domains[domain])
