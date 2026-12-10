extends "translator.gd"

const MenuScope := preload("menu_scope.gd")
const LicensesScope := preload("licenses_scope.gd")
const MENU_FORMAT_PATTERN := __FORMAT_PATTERN__
const CARD_WRAP := "scripts/ui/console_look.gdc#w"

func _resolve(src: String, ctx: String) -> StringName:
	var wrapped := super._resolve(src, ctx)
	if ctx != CARD_WRAP or not _cjk_rx.search(String(wrapped)):
		return wrapped
	var atoms := String(wrapped).split("\u200b")
	var plain := "".join(atoms)
	var words := TextServerManager.get_primary_interface().string_get_word_breaks(plain, "zh")
	var joined := ""
	var at := 0
	var boundaries := 0
	for atom in atoms:
		if at > 0 and words.has(at):
			joined += "\u200b"
			boundaries += 1
		joined += atom
		at += atom.length()
	return StringName(joined) if boundaries > 0 else wrapped

func load_bundle(messages_path: String, patterns_path: String) -> bool:
	if not super.load_bundle(messages_path, patterns_path):
		return false
	if locale == "zh_CN":
		var watcher := MenuScope.new()
		watcher.catalog_path = messages_path
		watcher.token_pattern = MENU_FORMAT_PATTERN
		var tree := Engine.get_main_loop() as SceneTree
		tree.root.add_child.call_deferred(watcher)
		var metadata: Variant = JSON.parse_string(FileAccess.get_file_as_string(messages_path))
		if metadata is Dictionary and metadata.get("licenses") is Dictionary:
			var licenses := LicensesScope.new()
			licenses.entries = metadata.licenses
			tree.root.add_child.call_deferred(licenses)
	return true
