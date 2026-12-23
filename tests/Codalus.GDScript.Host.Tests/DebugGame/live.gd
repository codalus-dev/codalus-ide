extends Node2D
## The live tools' tests (M77b): a scene tree to read and change, and a word that Hot Reload changes.

var frames := 0

func word() -> String:
	return "before"

func _process(_delta: float) -> void:
	frames += 1
	if frames % 20 == 0:
		print("word: " + word())
