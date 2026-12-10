extends RefCounted

const COACH_SHA256 := "77ec319a071e1e0e50de3e45a2e19085190dd2e5e2a100b2821723998594fe09"
const GUIDE_SHA256 := "60c2bf802dbbede0e0d019f58b3e6653ccb760baee5b8845e076b6e6ca241007"
const CARD_SHA256 := "57dd9fe3cc0f0cd72daad697211fb79c2c8e677d3d8ca879f0917644369f98ff"
const SIDEBAR_SHA256 := "b70970adef937d207cde6d9d5bad4a2656f789778dfedd7cd677271217b20031"
const TK_FUNC := 60
const TK_VAR := 70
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


static func style_label(node: Node) -> void:
	var label := node as Label
	if label == null:
		return
	var is_note := label.text.begins_with(GRAPHICS_NOTE)
	var px := label.get_theme_font_size("font_size")
	if not is_note and (px < 9 or px > 11):
		return
	var parent := label.get_parent()
	while parent != null:
		var script: Script = parent.get_script()
		if script != null and is_note and script.resource_path == "res://scripts/ui/tester_menu.gd":
			label.add_theme_color_override("font_color", Color("#c4cbd2"))
			label.add_theme_font_size_override("font_size", 14)
			return
		if script != null and script.resource_path in ["res://scripts/ui/tent_menu.gd", "res://scripts/ui/outpost_panel.gd"]:
			label.add_theme_font_size_override("font_size", px + 5)
			if px == 9:
				label.add_theme_color_override("font_color", Color("#c4cbd2"))
			return
		parent = parent.get_parent()


static func adjust_card(raw: PackedByteArray, script: Variant, sidebar: bool) -> bool:
	if not _same_script(raw, SIDEBAR_SHA256 if sidebar else CARD_SHA256):
		return false
	var ids: Dictionary = script.ids
	var tokens: PackedInt32Array = script.toks
	var method := "_draw_men" if sidebar else "draw_card"
	# Both functions measure the caption. The hover detail also reserves room above it.
	var sizes := {"px": {9: 14, 8: 12}, "lines": {10.0: 16.0}}
	if sidebar:
		sizes["foot_top"] = {17.0: 21.0, 10.0: 16.0}
		sizes["most"] = {8.0: 13.0}
		sizes["lines"] = {7: 11}
		sizes["h"] = {8.0: 13.0, 7: 11}
	var by_id := {}
	for name in sizes:
		if not ids.has(name):
			return false
		by_id[ids[name]] = sizes[name]
	var edits := []
	var in_method := false
	var replacements: Dictionary = {}
	for at in range(0, tokens.size() - 2, 2):
		var token := tokens[at]
		if _type(token) == TK_FUNC:
			if in_method:
				break
			in_method = _identifier(tokens[at + 2], ids, method)
		elif in_method and _type(token) == TK_VAR:
			replacements = by_id.get(tokens[at + 2] >> 8, {})
		elif in_method and _type(token) == TK_CONSTANT:
			var old: Variant = _number(token, script.typography_numbers)
			if replacements.has(old):
				edits.append([[at], replacements[old]])
	if edits.size() != (11 if sidebar else 4):
		return false
	if not sidebar:
		# The stock two-line caption tests for a space twice. Use the translated word's break opportunities.
		var breaks := []
		var in_wrap := false
		for at in range(0, tokens.size() - 2, 2):
			if _type(tokens[at]) == TK_FUNC:
				if in_wrap:
					break
				in_wrap = _identifier(tokens[at + 2], ids, "_foot_lines")
			elif in_wrap and _type(tokens[at]) == TK_CONSTANT and script.space_idxs.has(tokens[at] >> 8):
				breaks.append(at)
		if breaks.size() != 2:
			return false
		edits.append([breaks, "\u200b"])
	_replace_constants(script, tokens, edits)
	return true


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

	_replace_constants(script, tokens, [[head, 12], [body, 16], [leading, 21.0]])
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
	_replace_constants(script, tokens, edits)
	return true


static func _replace_constants(script: Variant, tokens: PackedInt32Array, edits: Array) -> void:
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
