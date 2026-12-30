#ifndef XRCADE_ROOM_SOUND_H
#define XRCADE_ROOM_SOUND_H

#include <stdint.h>

#if defined(_WIN32)
#if defined(XRCADE_ROOM_SOUND_BUILD)
#define RS_API __declspec(dllexport)
#else
#define RS_API __declspec(dllimport)
#endif
#else
#define RS_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define RS_MAX_GAMES 4u
#define RS_MAX_STREAMS 4u
#define RS_RING_FRAMES 32768u
#define RS_SHARED_MAGIC 0x444E5358u
#define RS_SHARED_VERSION 1u
#define RS_SHARED_HEADER_SIZE 24u
#define RS_SHARED_STREAM_HEADER_SIZE 40u
#define RS_SHARED_STREAM_SIZE (RS_SHARED_STREAM_HEADER_SIZE + RS_RING_FRAMES * 2u * 4u)
#define RS_SHARED_SIZE (RS_SHARED_HEADER_SIZE + RS_MAX_STREAMS * RS_SHARED_STREAM_SIZE)

#define RS_RATE_MIN 8000u
#define RS_RATE_MAX 384000u
#define RS_REACH_MIN 1.5f
#define RS_REACH_MAX 20.0f
#define RS_DELAY_MAX_MS 150.0f

typedef struct rs_handle rs_handle;

typedef enum rs_result {
	RS_OK = 0,
	RS_ERR_ARGUMENT = -1,
	RS_ERR_STATE = -2,
	RS_ERR_DEVICE = -3,
	RS_ERR_NOT_FOUND = -4,
	RS_ERR_FORMAT = -5,
	RS_ERR_MEMORY = -6,
	RS_ERR_IO = -7,
} rs_result;

typedef enum rs_preset {
	RS_PRESET_OFF = 0,
	RS_PRESET_SMALL_ROOM = 1,
	RS_PRESET_ARCADE = 2,
	RS_PRESET_LARGE_HALL = 3,
} rs_preset;

typedef struct rs_vec3 {
	float x;
	float y;
	float z;
} rs_vec3;

typedef struct rs_speaker {
	rs_vec3 position;
	rs_vec3 direction;
} rs_speaker;

typedef struct rs_room {
	float size_x;
	float size_y;
	float size_z;
	float wall_damping_x;
	float wall_damping_y;
	float wall_damping_z;
	float reverb_bass_seconds;
	float reverb_treble_seconds;
	float early_gain;
	float late_gain;
	float wet_gain;
	float bass_shelf_gain;
	float bass_shelf_hz;
	float predelay_ms;
} rs_room;

typedef struct rs_status {
	double wait_ms;
	double target_wait_ms;
	double output_period_ms;
	uint64_t gaps;
	uint64_t frames_rendered;
	float peak;
	uint32_t sample_rate;
	uint32_t channels;
	uint32_t period_frames;
	uint32_t active_streams;
	uint32_t running;
	uint32_t offline;
	uint32_t reopens;
	uint32_t using_client3;
	uint32_t playing_games;
} rs_status;

typedef struct rs_device_info {
	uint32_t default_device;
	uint32_t sample_rate;
	uint32_t channels;
	uint32_t period_frames;
	char id[256];
	char name[256];
} rs_device_info;

RS_API const char *rs_version(void);
RS_API const char *rs_result_text(int result);

RS_API rs_handle *rs_create(void);
RS_API void rs_destroy(rs_handle *handle);

RS_API int rs_start(rs_handle *handle, const char *device_utf8);
RS_API int rs_start_offline(rs_handle *handle, uint32_t sample_rate, uint32_t channels,
		uint32_t period_frames);
RS_API int rs_render_offline(rs_handle *handle, float *interleaved_out, uint32_t frames);
RS_API int rs_stop(rs_handle *handle);
RS_API int rs_list_devices(rs_device_info *devices, uint32_t capacity);

RS_API int rs_set_preset(rs_handle *handle, rs_preset preset);
RS_API int rs_set_room(rs_handle *handle, const rs_room *room);
RS_API int rs_set_listener(rs_handle *handle, rs_vec3 position, rs_vec3 forward, rs_vec3 up);
RS_API int rs_set_speakers(rs_handle *handle, uint32_t game, const rs_speaker *left,
		const rs_speaker *right);
RS_API int rs_set_cabinet(rs_handle *handle, uint32_t game, rs_vec3 left_position,
		rs_vec3 right_position, rs_vec3 direction);
RS_API int rs_set_game_volume(rs_handle *handle, uint32_t game, float volume);
RS_API int rs_set_master_volume(rs_handle *handle, float volume);
RS_API int rs_set_reach(rs_handle *handle, uint32_t game, float reach);
RS_API int rs_set_distance_delay(rs_handle *handle, uint32_t enabled);
RS_API int rs_set_delay(rs_handle *handle, uint32_t game, float delay_ms);
RS_API int rs_set_shared_memory(rs_handle *handle, uint32_t game, uint32_t pid);
RS_API int rs_push_stereo(rs_handle *handle, uint32_t game, const float *interleaved,
		uint32_t frames, uint32_t rate);

RS_API int rs_get_status(rs_handle *handle, rs_status *status);
RS_API int rs_copy_device_name(rs_handle *handle, char *buffer, uint32_t bytes);
RS_API int rs_copy_problem(rs_handle *handle, char *buffer, uint32_t bytes);

#ifdef __cplusplus
}
#endif

#endif
