class_name Player
extends CharacterBody2D
## The player character.

## Emitted when the player has no health left.
signal died(reason: String)

const SPEED := 300.0

## How many hits the player takes.
@export var health: int = 3

enum State { IDLE, RUNNING }

var state: State = State.IDLE

@onready var sprite: Sprite2D = $Sprite2D


func _physics_process(delta: float) -> void:
	if Input.is_action_just_pressed("jump"):
		velocity.y = -SPEED * delta
	move_and_slide()


## Hurts the player by [param amount].
func take_damage(amount: int) -> void:
	health -= amount
	if health <= 0:
		died.emit("hurt")


class Inventory:
	var items: Array[String] = []

	func add(item: String) -> void:
		items.append(item)
