extends "res://scripts/base_enemy.gd"


func attack(target: Player) -> void:
	super.attack(target)
	Game.score += 1
