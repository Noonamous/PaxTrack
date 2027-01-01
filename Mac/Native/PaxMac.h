// Private ABI between PaxTrack.Core (C#) and its native macOS helper.
// Original declarations. No Apple SDK header is included or distributed.
#pragma once
#include <stdint.h>

#if defined(_WIN32)
#define PAX_API __declspec(dllexport)
#else
#define PAX_API __attribute__((visibility("default")))
#endif

#define PAX_ABI 1

typedef struct PaxSink PaxSink;

// Everything the render worker may learn from the real-time side in one read.
typedef struct {
    uint64_t consumed;    // Frames taken from the queue by the device.
    uint64_t callbacks;   // Device cycles seen, including silent ones.
    uint64_t underruns;   // Cycles that needed more frames than were queued.
    uint64_t overloads;   // kAudioDeviceProcessorOverload notices.
    uint32_t queued;      // Frames still waiting.
    uint32_t flags;       // PAX_GONE | PAX_CHANGED | PAX_LAYOUT
} PaxSinkState;

enum { PAX_GONE = 1, PAX_CHANGED = 2, PAX_LAYOUT = 4 };

// CoreAudio ABI, restated. Matches AudioBuffer, AudioBufferList and
// AudioObjectPropertyAddress on both 64-bit Mac architectures.
typedef struct { uint32_t channels, bytes; void *data; } PaxBuffer;
typedef struct { uint32_t count; PaxBuffer buffers[1]; } PaxBufferList;
typedef struct { uint32_t selector, scope, element; } PaxAddress;
