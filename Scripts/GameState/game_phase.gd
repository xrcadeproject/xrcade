class_name GamePhase
extends RefCounted
## GDScript names of the C# enum Xrcade.GameState.GamePhase, for example GamePhase.Playing.
## Keep both lists in step.

enum {
	NotRunning = 0,
	Starting = 1,
	Attract = 2,
	Menu = 3,
	SongSelect = 4,
	Playing = 5,
	Result = 6,
	Unknown = 7,
}
