extends RefCounted

const COACH_SHA256 := "77ec319a071e1e0e50de3e45a2e19085190dd2e5e2a100b2821723998594fe09"
const GUIDE_SHA256 := "60c2bf802dbbede0e0d019f58b3e6653ccb760baee5b8845e076b6e6ca241007"
const TK_IDENTIFIER := 2
const TK_CONSTANT := 3
const TK_EQUAL := 28
const TK_PAREN_OPEN := 77
const TK_PAREN_CLOSE := 78
const TK_COMMA := 79
const TK_PERIOD := 81
const TK_COLON := 84
const GRAPHICS_NOTE := "the men think, see and shoot the same at every preset. Renderer: "


static func configure(font: FontFile) -> void:
	font.antialiasing = TextServer.FONT_ANTIALIASING_GRAY
	font.hinting = TextServer.HINTING_LIGHT
	font.force_autohinter = true
	font.subpixel_positioning = TextServer.SUBPIXEL_POSITIONING_ONE_HALF


static func weight(latin_weight: int) -> int:
	return 650 if latin_weight > 500 else 450


static func style_settings_note(node: Node) -> void:
	var label := node as Label
	if label == null or not label.text.begins_with(GRAPHICS_NOTE):
		return
	var parent := label.get_parent()
	while parent != null:
		var script: Script = parent.get_script()
		if script != null and script.resource_path == "res://scripts/ui/tester_menu.gd":
			label.add_theme_color_override("font_color", Color("#c4cbd2"))
			label.add_theme_font_size_override("font_size", 14)
			return
		parent = parent.get_parent()


static func adjust_coach(raw: PackedByteArray, script: Variant) -> bool:
	if not _same_script(raw, COACH_SHA256):
		return false

	var tokens: PackedInt32Array = script.toks
	var ids: Dictionary = script.ids
	var numbers: Dictionary = script.typography_numbers
	var head: Array[int] = []
	var body: Array[int] = []
	var leading: Array[int] = []
	for at in range(0, tokens.size() - 8, 2):
		if _type(tokens[at]) != TK_IDENTIFIER:
			continue
		var id := tokens[at] >> 8
		if id == ids.get("_card_head", -1):
			if _type(tokens[at + 2]) == TK_PAREN_OPEN and _type(tokens[at + 4]) == TK_PAREN_CLOSE and \
				_type(tokens[at + 6]) == TK_COMMA and _number(tokens[at + 8], numbers) == 9:
				head.append(at + 8)
		elif _type(tokens[at + 2]) == TK_COLON and _type(tokens[at + 4]) == TK_EQUAL:
			var old: Variant = _number(tokens[at + 6], numbers)
			if id == ids.get("CARD_PX", -1) and old == 14:
				body.append(at + 6)
			elif id == ids.get("CARD_LINE", -1) and old == 18.0:
				leading.append(at + 6)
	if head.size() != 2 or body.size() != 1 or leading.size() != 1:
		return false

	_write_sizes(script, tokens, [[head, 12], [body, 16], [leading, 21.0]])
	return true


static func adjust_guide(raw: PackedByteArray, script: Variant) -> bool:
	if not _same_script(raw, GUIDE_SHA256):
		return false
	var tokens: PackedInt32Array = script.toks
	var ids: Dictionary = script.ids
	var numbers: Dictionary = script.typography_numbers
	var sizes := {"CARD_W": [292.0, 316.0], "TITLE_PX": [12, 16], "SAY_PX": [12, 13], "ROW_PX": [12, 13],
		"VERB_PX": [9, 10], "NOTE_PX": [11, 12], "SAY_H": [17.0, 19.0], "ROW_H": [17.0, 19.0],
		"NOTE_H": [15.0, 17.0], "COL_W": [318.0, 350.0]}
	var size_ids := {}
	for name in sizes:
		if not ids.has(name):
			return false
		size_ids[ids[name]] = sizes[name]
	var edits := []
	var note_colour: Array[int] = []
	for at in range(0, tokens.size() - 8, 2):
		if _type(tokens[at]) != TK_IDENTIFIER:
			continue
		var id := tokens[at] >> 8
		if id == ids.get("NOTE_PX", -1) and _type(tokens[at + 2]) == TK_COMMA and \
			_identifier(tokens[at + 4], ids, "Dossier") and _type(tokens[at + 6]) == TK_PERIOD and \
			_identifier(tokens[at + 8], ids, "MUTE"):
			note_colour.append(at + 8)
		if size_ids.has(id) and _type(tokens[at + 2]) == TK_COLON and _type(tokens[at + 4]) == TK_EQUAL:
			var spec: Array = size_ids[id]
			if _number(tokens[at + 6], numbers) == spec[0]:
				edits.append([[at + 6], spec[1]])
				size_ids.erase(id)
	if not size_ids.is_empty() or note_colour.size() != 1 or not ids.has("DIM"):
		return false

	tokens[note_colour[0]] = TK_IDENTIFIER | 0x80 | (int(ids["DIM"]) << 8)
	_write_sizes(script, tokens, edits)
	return true


static func _write_sizes(script: Variant, tokens: PackedInt32Array, edits: Array) -> void:
	var constants: PackedByteArray = script.const_bytes
	var next: int = script.const_cnt
	for spec in edits:
		constants.append_array(var_to_bytes(spec[1]))
		for at: int in spec[0]:
			tokens[at] = TK_CONSTANT | 0x80 | (next << 8)
		next += 1
	script.toks = tokens
	script.const_bytes = constants
	script.const_cnt = next


static func _same_script(raw: PackedByteArray, expected: String) -> bool:
	var hash := HashingContext.new()
	if hash.start(HashingContext.HASH_SHA256) != OK or hash.update(raw) != OK:
		return false
	return hash.finish().hex_encode() == expected


static func _identifier(token: int, ids: Dictionary, name: String) -> bool:
	return _type(token) == TK_IDENTIFIER and (token >> 8) == int(ids.get(name, -1))


static func _type(token: int) -> int:
	return token & 0x7f


static func _number(token: int, numbers: Dictionary) -> Variant:
	return numbers.get(token >> 8) if _type(token) == TK_CONSTANT else null
