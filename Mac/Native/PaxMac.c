// The only code PaxTrack runs on CoreAudio's real-time thread, plus the few
// POSIX and Mach calls whose structures differ between Mac architectures.
//
// Rules for PaxOutput(): no allocation, lock, system call, logging or managed
// code. It copies from a single-producer single-consumer queue or writes zeros.
#include "PaxMac.h"
#include <stdatomic.h>
#include <stdlib.h>
#include <string.h>

struct PaxSink {
    float *frames;                 // capacity * channels samples
    uint32_t channels, capacity;
    _Atomic uint64_t written;      // producer
    _Atomic uint64_t read;         // consumer
    _Atomic uint64_t discard;      // producer: skip everything before this frame
    _Atomic uint64_t callbacks, underruns, overloads, consumed;
    _Atomic uint32_t flags;
    _Atomic uint32_t muted;
    _Atomic uint32_t inside;       // threads currently in a callback
};

static uint32_t least(uint64_t a, uint64_t b) { return (uint32_t)(a < b ? a : b); }

PAX_API int PaxAbi(void) { return PAX_ABI; }

PAX_API PaxSink *PaxSinkCreate(int channels, int capacity) {
    if (channels < 1 || channels > 32 || capacity < 1 || capacity > 192000 / 2) return NULL;
    PaxSink *s = calloc(1, sizeof *s);
    if (!s) return NULL;
    s->frames = calloc((size_t)channels * (size_t)capacity, sizeof(float));
    if (!s->frames) { free(s); return NULL; }
    s->channels = (uint32_t)channels;
    s->capacity = (uint32_t)capacity;
    atomic_store(&s->muted, 1);    // Silent until the owner says otherwise.
    return s;
}

// Call after the device has stopped and its callback and listeners are gone.
// Returns 0 without freeing if a callback is still inside. The caller then
// abandons the block: a small leak is safer than freeing memory in use.
PAX_API int PaxSinkDestroy(PaxSink *s) {
    if (!s) return 1;
    atomic_store(&s->muted, 1);
    if (atomic_load(&s->inside)) return 0;
    free(s->frames);
    free(s);
    return 1;
}

PAX_API void PaxSinkMute(PaxSink *s, int muted) { atomic_store(&s->muted, muted ? 1u : 0u); }

PAX_API void PaxSinkRead(PaxSink *s, PaxSinkState *out) {
    uint64_t read = atomic_load_explicit(&s->read, memory_order_acquire);
    uint64_t written = atomic_load_explicit(&s->written, memory_order_relaxed);
    out->queued = (uint32_t)(written - read);
    out->consumed = atomic_load(&s->consumed);
    out->callbacks = atomic_load(&s->callbacks);
    out->underruns = atomic_load(&s->underruns);
    out->overloads = atomic_load(&s->overloads);
    out->flags = atomic_load(&s->flags);
}

// Null source queues silence. Returns the number of frames accepted.
PAX_API int PaxSinkWrite(PaxSink *s, const float *source, int frames) {
    if (frames <= 0) return 0;
    uint64_t read = atomic_load_explicit(&s->read, memory_order_acquire);
    uint64_t written = atomic_load_explicit(&s->written, memory_order_relaxed);
    uint32_t count = least((uint64_t)frames, s->capacity - (written - read));
    uint32_t at = (uint32_t)(written % s->capacity), first = least(count, s->capacity - at);
    size_t lane = s->channels * sizeof(float);
    if (source) {
        memcpy(s->frames + (size_t)at * s->channels, source, first * lane);
        memcpy(s->frames, source + (size_t)first * s->channels, (count - first) * lane);
    } else {
        memset(s->frames + (size_t)at * s->channels, 0, first * lane);
        memset(s->frames, 0, (count - first) * lane);
    }
    atomic_store_explicit(&s->written, written + count, memory_order_release);
    return (int)count;
}

// Drop everything queued so far. The device thread acknowledges on its next
// cycle by moving `read`, so the producer never overwrites frames being copied.
PAX_API void PaxSinkDiscard(PaxSink *s) {
    atomic_store_explicit(&s->discard, atomic_load_explicit(&s->written, memory_order_relaxed), memory_order_release);
}

PAX_API int PaxSinkDiscarded(PaxSink *s) {
    return atomic_load_explicit(&s->read, memory_order_acquire) >= atomic_load_explicit(&s->discard, memory_order_relaxed);
}

static void silence(PaxBufferList *list) {
    for (uint32_t b = 0; b < list->count; b++)
        if (list->buffers[b].data) memset(list->buffers[b].data, 0, list->buffers[b].bytes);
}

// AudioDeviceIOProc. Channel n of the queue is channel n of the device, counted
// across all of its output streams. There is no matrix, gain or conversion.
static int32_t PaxOutput(uint32_t device, const void *now, const void *input, const void *inputTime,
                         void *output, const void *outputTime, void *context) {
    (void)device; (void)now; (void)input; (void)inputTime; (void)outputTime;
    PaxSink *s = context;
    PaxBufferList *list = output;
    if (!s || !list) return 0;
    atomic_fetch_add(&s->inside, 1);
    atomic_fetch_add_explicit(&s->callbacks, 1, memory_order_relaxed);
    silence(list);

    uint32_t channels = 0, frames = UINT32_MAX;
    for (uint32_t b = 0; b < list->count; b++) {
        PaxBuffer *part = &list->buffers[b];
        if (!part->channels) continue;
        channels += part->channels;
        uint32_t n = part->bytes / (uint32_t)(part->channels * sizeof(float));
        if (n < frames) frames = n;
    }
    if (channels != s->channels || frames == UINT32_MAX) {
        // The stream no longer matches the reviewed patch. Stay silent and report.
        atomic_fetch_or(&s->flags, PAX_LAYOUT);
        atomic_fetch_sub(&s->inside, 1);
        return 0;
    }

    uint64_t written = atomic_load_explicit(&s->written, memory_order_acquire);
    uint64_t read = atomic_load_explicit(&s->read, memory_order_relaxed);
    uint64_t discard = atomic_load_explicit(&s->discard, memory_order_acquire);
    // A discard published after `written` was loaded can be ahead of it.
    if (discard > written) written = discard;
    if (read < discard) read = discard;
    uint32_t count = least(written - read, frames);
    if (count < frames) atomic_fetch_add_explicit(&s->underruns, 1, memory_order_relaxed);
    if (!atomic_load(&s->muted)) {
        uint32_t base = 0;
        for (uint32_t b = 0; b < list->count; b++) {
            PaxBuffer *part = &list->buffers[b];
            float *to = part->data;
            uint32_t width = part->channels;
            uint32_t at = (uint32_t)(read % s->capacity);
            if (to && width == s->channels) {
                uint32_t first = least(count, s->capacity - at);
                memcpy(to, s->frames + (size_t)at * width, (size_t)first * width * sizeof(float));
                memcpy(to + (size_t)first * width, s->frames, (size_t)(count - first) * width * sizeof(float));
            } else if (to) {
                for (uint32_t f = 0; f < count; f++) {
                    const float *from = s->frames + (size_t)at * s->channels + base;
                    for (uint32_t c = 0; c < width; c++) *to++ = from[c];
                    if (++at == s->capacity) at = 0;
                }
            }
            base += width;
        }
    }
    atomic_store_explicit(&s->read, read + count, memory_order_release);
    atomic_fetch_add_explicit(&s->consumed, count, memory_order_relaxed);
    atomic_fetch_sub(&s->inside, 1);
    return 0;
}

#define CODE(a, b, c, d) ((uint32_t)(a) << 24 | (uint32_t)(b) << 16 | (uint32_t)(c) << 8 | (uint32_t)(d))

// AudioObjectPropertyListenerProc. May run on any CoreAudio thread, so it only
// records what happened. The render worker decides what to do about it.
static int32_t PaxNotice(uint32_t object, uint32_t count, const void *list, void *context) {
    (void)object;
    PaxSink *s = context;
    const PaxAddress *address = list;
    if (!s || !address) return 0;
    atomic_fetch_add(&s->inside, 1);
    for (uint32_t n = 0; n < count; n++) switch (address[n].selector) {
        case CODE('l','i','v','n'): atomic_fetch_or(&s->flags, PAX_GONE); break;        // DeviceIsAlive
        case CODE('n','s','r','t'):                                                    // NominalSampleRate
        case CODE('s','l','a','y'): atomic_fetch_or(&s->flags, PAX_CHANGED); break;     // StreamConfiguration
        case CODE('o','v','e','r'): atomic_fetch_add(&s->overloads, 1); break;          // ProcessorOverload
    }
    atomic_fetch_sub(&s->inside, 1);
    return 0;
}

PAX_API void *PaxOutputAddress(void) { return (void *)PaxOutput; }
PAX_API void *PaxNoticeAddress(void) { return (void *)PaxNotice; }

#if defined(__APPLE__)
#include <errno.h>
#include <mach/mach.h>
#include <mach/mach_time.h>
#include <mach/thread_policy.h>
#include <pthread.h>
#include <sys/acl.h>
#include <sys/mount.h>
#include <sys/param.h>
#include <sys/stat.h>
#include <unistd.h>

#ifndef SF_DATALESS
#define SF_DATALESS 0x40000000
#endif

// Ask for real-time scheduling on the calling thread only.
// 2 = time constraint, 1 = user-interactive QoS, 0 = unchanged.
PAX_API int PaxThreadEnter(double periodMs, double workMs, double limitMs) {
    mach_timebase_info_data_t base;
    if (mach_timebase_info(&base) == KERN_SUCCESS && base.numer) {
        double ticks = 1e6 * base.denom / base.numer;
        thread_time_constraint_policy_data_t policy = {
            .period = (uint32_t)(periodMs * ticks), .computation = (uint32_t)(workMs * ticks),
            .constraint = (uint32_t)(limitMs * ticks), .preemptible = 1 };
        if (thread_policy_set(pthread_mach_thread_np(pthread_self()), THREAD_TIME_CONSTRAINT_POLICY,
                (thread_policy_t)&policy, THREAD_TIME_CONSTRAINT_POLICY_COUNT) == KERN_SUCCESS) return 2;
    }
    return pthread_set_qos_class_self_np(QOS_CLASS_USER_INTERACTIVE, 0) == 0 ? 1 : 0;
}

PAX_API int PaxThreadLeave(void) {
    thread_standard_policy_data_t policy = {0};
    return thread_policy_set(pthread_mach_thread_np(pthread_self()), THREAD_STANDARD_POLICY,
        (thread_policy_t)&policy, THREAD_STANDARD_POLICY_COUNT) == KERN_SUCCESS;
}

// lstat: the final link is reported, never followed. Returns 0 or errno.
// kind: 1 file, 2 folder, 3 link, 4 anything else.
PAX_API int PaxNode(const char *path, int *kind, int *offline, int *mode, unsigned *owner, int *links) {
    struct stat s;
    if (lstat(path, &s) != 0) return errno;
    *kind = S_ISREG(s.st_mode) ? 1 : S_ISDIR(s.st_mode) ? 2 : S_ISLNK(s.st_mode) ? 3 : 4;
    *offline = (s.st_flags & SF_DATALESS) != 0;
    *mode = s.st_mode & 07777;
    *owner = s.st_uid;
    *links = (int)s.st_nlink;
    return 0;
}

// traits: 1 = on this computer, 2 = the volume ignores file ownership.
PAX_API int PaxVolume(const char *path, int *traits, char *format, int size) {
    struct statfs s;
    if (statfs(path, &s) != 0) return errno;
    *traits = ((s.f_flags & MNT_LOCAL) ? 1 : 0) | ((s.f_flags & MNT_IGNORE_OWNERSHIP) ? 2 : 0);
    strlcpy(format, s.f_fstypename, (size_t)size);
    return 0;
}

// 1 when the item carries an extended access list, which can widen its mode bits.
PAX_API int PaxAccessList(const char *path) {
    acl_t acl = acl_get_link_np(path, ACL_TYPE_EXTENDED);
    if (!acl) return errno == ENOENT || errno == EOPNOTSUPP ? 0 : -1;
    acl_entry_t entry;
    int any = acl_get_entry(acl, ACL_FIRST_ENTRY, &entry) == 0;
    acl_free(acl);
    return any;
}

PAX_API unsigned PaxUser(void) { return geteuid(); }
PAX_API int PaxPrivateFolder(const char *path) { return mkdir(path, 0700) == 0 ? 0 : errno; }
#endif
