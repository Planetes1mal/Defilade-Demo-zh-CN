extends RefCounted

static func eligible(clips: Array, expected: Dictionary) -> Dictionary:
	var counts := {}
	var accepted := {}
	var review := []
	for clip in clips:
		if clip is Dictionary:
			var name := str(clip.get("file", ""))
			counts[name] = int(counts.get(name, 0)) + 1
	for clip in clips:
		if not clip is Dictionary:
			continue
		var name := str(clip.get("file", ""))
		var words: Variant = clip.get("words")
		var parts := PackedStringArray()
		var valid := words is Array
		if valid:
			for word in words:
				if not word is Dictionary or not word.get("w") is String:
					valid = false
					break
				parts.append(word.w)
		var source := " ".join(parts)
		var reason := ""
		if counts.get(name, 0) != 1:
			reason = "字幕标识重复"
		elif not expected.has(name):
			reason = "新增旁白"
		elif not valid or source.sha256_text() != expected[name]:
			reason = "旁白原文或数据格式已改写"
		else:
			accepted[name] = true
		if reason != "":
			review.append({"file":name, "source":source, "reason":reason})
	if not review.is_empty():
		const REPORT := "user://defilade_demo_zh/tutorial-review.json"
		DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(REPORT.get_base_dir()))
		var out := FileAccess.open(REPORT, FileAccess.WRITE)
		if out != null:
			out.store_string(JSON.stringify(review, "\t"))
	return accepted
