@tool
extends EditorPlugin
## Project > Tools: "New XRCade cabinet or room..." and "Export XRCade package...".

const NEW_ITEM := "New XRCade cabinet or room..."
const EXPORT_ITEM := "Export XRCade package..."
const Kit := preload("res://addons/xrcade_kit/kit.gd")


func _enter_tree() -> void:
	add_tool_menu_item(NEW_ITEM, _show_new)
	add_tool_menu_item(EXPORT_ITEM, _show_export)


func _exit_tree() -> void:
	remove_tool_menu_item(NEW_ITEM)
	remove_tool_menu_item(EXPORT_ITEM)


# Made when needed, because the C# part exists only after a build.
func _kit() -> Kit:
	var kit := Kit.new()
	if kit.problem() == "":
		return kit
	_tell("XRCade kit", kit.problem())
	return null


func _show_new() -> void:
	var kit := _kit()
	if kit == null:
		return
	var dialog := ConfirmationDialog.new()
	dialog.title = "New XRCade cabinet or room"
	dialog.ok_button_text = "Create"
	dialog.dialog_hide_on_ok = false
	var grid := GridContainer.new()
	grid.columns = 2
	dialog.add_child(grid)
	var type := OptionButton.new()
	type.add_item("Cabinet")
	type.add_item("Room")
	_row(grid, "Type", type)
	var title := LineEdit.new()
	title.max_length = 40
	_row(grid, "Name", title)
	var id := LineEdit.new()
	id.max_length = 40
	_row(grid, "Id", id)
	var author := LineEdit.new()
	author.max_length = 40
	_row(grid, "Author", author)
	var problem := Label.new()
	problem.custom_minimum_size = Vector2(320, 0)
	_row(grid, "", problem)
	title.text_changed.connect(func(text: String) -> void:
		id.text = _id_from(text)
		problem.text = "")
	dialog.confirmed.connect(func() -> void:
		var error := kit.create(Kit.TYPES[type.selected], id.text, title.text, author.text)
		problem.text = error
		if error != "":
			return
		dialog.hide()
		dialog.queue_free()
		var scene := "res://mods/%s/%s.tscn" % [id.text, Kit.TYPES[type.selected]]
		EditorInterface.get_resource_filesystem().scan()
		await EditorInterface.get_resource_filesystem().filesystem_changed
		EditorInterface.open_scene_from_path(scene))
	dialog.canceled.connect(dialog.queue_free)
	EditorInterface.popup_dialog_centered(dialog)
	title.grab_focus()


func _id_from(text: String) -> String:
	var id := ""
	for letter in text.to_lower():
		if letter >= "a" and letter <= "z" or letter >= "0" and letter <= "9":
			id += letter
		elif id != "" and not id.ends_with("_"):
			id += "_"
	return id.trim_suffix("_")


func _show_export() -> void:
	var kit := _kit()
	if kit == null:
		return
	var ids := kit.ids()
	if ids.is_empty():
		_tell("Export XRCade package", "There is no cabinet or room in mods/ yet.")
		return
	var dialog := ConfirmationDialog.new()
	dialog.title = "Export XRCade package"
	dialog.ok_button_text = "Export..."
	var choice := OptionButton.new()
	for id in ids:
		choice.add_item(id)
	dialog.add_child(choice)
	dialog.confirmed.connect(func() -> void:
		var id := ids[choice.selected]
		dialog.hide()
		dialog.queue_free()
		_choose_file(kit, id))
	dialog.canceled.connect(dialog.queue_free)
	EditorInterface.popup_dialog_centered(dialog, Vector2i(320, 0))


func _choose_file(kit: Kit, id: String) -> void:
	var dialog := EditorFileDialog.new()
	dialog.file_mode = EditorFileDialog.FILE_MODE_SAVE_FILE
	dialog.access = EditorFileDialog.ACCESS_FILESYSTEM
	dialog.add_filter("*.xrcade", "XRCade package")
	dialog.current_dir = OS.get_system_dir(OS.SYSTEM_DIR_DOWNLOADS)
	dialog.current_file = id + ".xrcade"
	dialog.file_selected.connect(func(file: String) -> void:
		dialog.hide()
		dialog.queue_free()
		EditorInterface.save_all_scenes()
		var errors := kit.export_package(id, file)
		for note in kit.notes():
			print("XRCade package: ", note)
		if errors.is_empty():
			print("XRCade package written: ", file)
			_tell("Package exported", file)
		else:
			_tell("%s cannot be exported" % id, "\n".join(errors)))
	dialog.canceled.connect(dialog.queue_free)
	EditorInterface.popup_dialog_centered_ratio(dialog, 0.6)


func _row(grid: GridContainer, text: String, control: Control) -> void:
	var label := Label.new()
	label.text = text
	grid.add_child(label)
	control.size_flags_horizontal = Control.SIZE_EXPAND_FILL
	grid.add_child(control)


func _tell(title: String, text: String) -> void:
	var dialog := AcceptDialog.new()
	dialog.title = title
	dialog.dialog_text = text
	dialog.confirmed.connect(dialog.queue_free)
	dialog.canceled.connect(dialog.queue_free)
	EditorInterface.popup_dialog_centered(dialog)
