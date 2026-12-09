extends "translator.gd"

const MenuScope := preload("menu_scope.gd")
const LicensesScope := preload("licenses_scope.gd")
const MENU_FORMAT_PATTERN := __FORMAT_PATTERN__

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
