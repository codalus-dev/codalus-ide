extends Sprite2D
## The player: moves left and right with the input actions.

signal moved(position: Vector2)

@export var speed := 200.0

var _start := Vector2.ZERO


func _ready() -> void:
	_start = position # [player-ready]


func _process(delta: float) -> void:
	var direction := Input.get_axis("move_left", "move_right")
	if direction != 0.0:
		position.x += direction * speed * delta
		moved.emit(position)


func reset() -> void:
	position = _start
