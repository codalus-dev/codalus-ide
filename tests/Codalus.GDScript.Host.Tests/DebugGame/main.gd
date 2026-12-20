extends Node2D
## The GDScript debugger's test game: values of each kind, a call to step into, then it quits.

@export var speed := 200.0
var score := 3
var items := [1, "two", Vector2(3, 4)]
var table := {"a": 1}


func _ready() -> void:
	var count := 5
	var label := "hello"
	add(count) # bp-ready
	print("debug game: score ", score, " ", label)
	get_tree().quit()


func add(amount: int) -> void:
	score += amount # in-add
