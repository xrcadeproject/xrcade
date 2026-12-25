#include "game_sound.h"
#include "stream_receiver.h"
#include "stream_sender.h"
#include "video.h"

#include <godot_cpp/core/class_db.hpp>
#include <godot_cpp/godot.hpp>

using namespace godot;

static void initialize(ModuleInitializationLevel level) {
	if (level != MODULE_INITIALIZATION_LEVEL_SCENE)
		return;
	GDREGISTER_INTERNAL_CLASS(StreamTexture);
	GDREGISTER_CLASS(StreamSender);
	GDREGISTER_CLASS(StreamReceiver);
	GDREGISTER_CLASS(GameSound);
	GDREGISTER_CLASS(VideoSender);
	GDREGISTER_CLASS(VideoReceiver);
}

static void uninitialize(ModuleInitializationLevel) {}

extern "C" GDExtensionBool GDE_EXPORT xrcade_stream_init(GDExtensionInterfaceGetProcAddress get_proc_address,
		const GDExtensionClassLibraryPtr library, GDExtensionInitialization *initialization) {
	GDExtensionBinding::InitObject init(get_proc_address, library, initialization);
	init.register_initializer(initialize);
	init.register_terminator(uninitialize);
	init.set_minimum_library_initialization_level(MODULE_INITIALIZATION_LEVEL_SCENE);
	return init.init();
}
