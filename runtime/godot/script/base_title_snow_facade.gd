# SOURCE ONLY: exact snow-track compatibility interface, no particle emitter.
extends Node2D
signal emission_changed(value: bool)
signal restart_requested

@export var emitting: bool = false:
    set(value):
        if emitting == value:
            return
        emitting = value
        emission_changed.emit(value)

func restart() -> void:
    restart_requested.emit()
