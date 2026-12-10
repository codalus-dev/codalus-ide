class_name BaseEnemy
extends Node2D

var damage := 1


func attack(target: Player) -> void:
	target.take_damage(damage)
