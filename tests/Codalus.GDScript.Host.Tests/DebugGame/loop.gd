extends Node
## Runs until the debugger ends it: Break All's test stops it in _process.

var frames := 0

func _process(_delta: float) -> void:
	frames += 1 # in-process
	if frames == 30:
		print("loop running")
