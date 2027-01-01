// PaxTrack offline 48 kHz adapter. All storage belongs to a single call.
// Only caller-owned input/output pointers and the cancellation cell cross the ABI.
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <intrin.h>
#include <memory>
#include <new>
#include <vector>
#include <signalsmith-stretch.h>

namespace {
constexpr int maxInputFrames = 48'000 * 60 * 30;
constexpr int maxOutputFrames = maxInputFrames * 5 / 4;
constexpr int windowFrames = 4096;
constexpr int hopFrames = 512;
constexpr int chunkFrames = hopFrames;

enum Status : int { Success, Cancelled, BadArguments, InvalidInput, InvalidOutput, NoMemory, Failed };
using Planar = std::array<std::vector<float>, 2>;
using Processor = signalsmith::stretch::SignalsmithStretch<float>;

bool good(float sample) noexcept {
    return std::isfinite(sample) && std::abs(sample) <= 16.f;
}

bool stopping(volatile long *cancelled) noexcept {
    return _InterlockedCompareExchange(cancelled, 0, 0) != 0;
}

// Transposition uses a fixed-ratio, linear-phase, band-limited read cursor.
// The following time processor restores the intended duration. Keeping the
// frequency ratio independent of FFT bins avoids low-register pitch bias.
struct Reader {
    static constexpr int width=128;
    static constexpr int phases=1024;
    static constexpr double pi=3.14159265358979323846;
    const float *input;
    int frames;
    int channels;
    double pitch;
    int cursor = 0;
    Planar split;
    std::vector<float> table;

    Reader(const float *src, int count, int lanes, double frequencyRatio)
            : input(src), frames(count), channels(lanes), pitch(frequencyRatio) {
        if (pitch == 1) return;
        const double cutoff=.925 / std::max(1., pitch);
        table.resize((phases+1)*width);
        for (int p=0; p<=phases; ++p) {
            double sum=0;
            auto *row=table.data()+p*width;
            for (int k=0; k<width; ++k) {
                double d=k-(width/2-1)-static_cast<double>(p)/phases;
                double r=pi*d/(width/2);
                // Four-term Blackman-Harris window, centred on the fractional sample.
                double window=.35875+.48829*std::cos(r)+.14128*std::cos(2*r)+.01168*std::cos(3*r);
                double h=window*(d==0 ? cutoff : std::sin(pi*d*cutoff)/(pi*d));
                row[k]=static_cast<float>(h);
                sum+=h;
            }
            for (int k=0; k<width; ++k) row[k]=static_cast<float>(row[k]/sum);
        }
    }

    void fill(int count) {
        for (int c=0; c<channels; ++c) split[c].resize(count);
        if (pitch == 1) {
            int valid=std::clamp(frames-cursor,0,count);
            for (int c=0; c<channels; ++c) {
                auto &channel=split[c];
                for (int n=0; n<valid; ++n) channel[n]=input[(cursor+n)*channels+c];
                std::fill(channel.begin()+valid, channel.end(), 0.f);
            }
        } else {
            for (int n=0; n<count; ++n) {
                double position=(cursor+n)*pitch;
                int center=static_cast<int>(position);
                int first=center-(width/2-1);
                double phase=(position-center)*phases;
                int row=static_cast<int>(phase);
                float blend=static_cast<float>(phase-row);
                const auto *weights=table.data()+row*width;
                int begin=std::max(0,-first), end=std::min(width, frames-first);
                float left=0, right=0;
                for (int k=begin; k<end; ++k) {
                    float h=weights[k]+blend*(weights[k+width]-weights[k]);
                    int frame=(first+k)*channels;
                    left+=h*input[frame];
                    if (channels==2) right+=h*input[frame+1];
                }
                split[0][n]=left;
                if (channels==2) split[1][n]=right;
            }
        }
        cursor+=count;
    }
};
} // namespace

extern "C" __declspec(dllexport) int __cdecl PaxTrackStretchV1(
        const float *source, int frames, int channels, double tempo, int semitones,
        float *destination, int outputFrames, volatile long *cancelled) noexcept {
    static_assert(sizeof(long) == 4, "The cancellation cell has a 32-bit ABI");
    if (!source || !destination || !cancelled || source == destination ||
            frames <= 0 || frames > maxInputFrames || channels < 1 || channels > 2 ||
            !std::isfinite(tempo) || tempo < .8 || tempo > 1.2 ||
            semitones < -5 || semitones > 5 || outputFrames <= 0 ||
            outputFrames > maxOutputFrames || std::abs(frames / tempo - outputFrames) > .500001)
        return BadArguments;
    if (stopping(cancelled)) return Cancelled;
    try {
        // The same seed and clock positions on each call make repeated prepares deterministic.
        // Keep silence and any exactly proportional stereo pair invariant,
        // including inverse polarity. Test the cross-products in double so a
        // real stereo difference is never discarded by an epsilon threshold.
        bool proportional=true;
        double refLeft=0, refRight=0;
        for (int n=0; n<frames; ++n) {
            if ((n & 32767)==0 && stopping(cancelled)) return Cancelled;
            float l=source[n*channels], r=channels==2 ? source[n*channels+1] : 0.f;
            if (!good(l) || !good(r)) return InvalidInput;
            if (proportional) {
                if (refLeft==0 && refRight==0) {
                    refLeft=l;
                    refRight=r;
                } else if (l*refRight!=r*refLeft) proportional=false;
            }
        }
        if (refLeft==0 && refRight==0) {
            std::fill_n(destination, outputFrames*channels, 0.f);
            return Success;
        }
        int processChannels=proportional ? 1 : channels;
        bool rightPrimary=proportional && std::abs(refRight)>std::abs(refLeft);
        double scale=rightPrimary ? refRight : refLeft;
        float lGain=proportional ? static_cast<float>(refLeft/scale) : 1.f;
        float rGain=proportional ? static_cast<float>(refRight/scale) : 1.f;
        Processor stretch(27017);
        stretch.configure(processChannels, windowFrames, hopFrames, false);
        double pitch=std::exp2(semitones/12.0);
        double analysisSpeed=tempo/pitch;
        Reader reader(source, frames, channels, pitch);
        Planar rendered;
        for (int c = 0; c < channels; ++c) rendered[c].resize(chunkFrames);

        // Prime the analysis window and compensate the synthesis lookahead. A
        // short source still has enough pre-roll because fill() zero extends it.
        int ahead = stretch.outputSeekLength(static_cast<float>(analysisSpeed));
        reader.fill(ahead);
        if (rightPrimary) reader.split[0].swap(reader.split[1]);
        stretch.outputSeek(reader.split, ahead);
        int inputBoundary = 0;
        for (int p = 0; p < outputFrames; p += chunkFrames) {
            if (stopping(cancelled)) return Cancelled;
            // Round absolute boundaries, never a per-call duration. Accumulated
            // ratio error would otherwise desynchronise independent stems.
            // Even boundaries avoid the library treating one-sample input hop changes as native speed.
            int nextBoundary = 2 * static_cast<int>(std::llround((p + chunkFrames) * analysisSpeed / 2));
            int count = nextBoundary - inputBoundary;
            reader.fill(count);
            if (rightPrimary) reader.split[0].swap(reader.split[1]);
            stretch.process(reader.split, count, rendered, chunkFrames);
            int keep = std::min(chunkFrames, outputFrames - p);
            for (int n = 0; n < keep; ++n) {
                float l=rendered[0][n]*lGain;
                float r=rendered[processChannels-1][n]*rGain;
                if (!good(l) || !good(r)) return InvalidOutput;
                destination[(p+n)*channels]=l;
                if (channels==2) destination[(p+n)*channels+1]=r;
            }
            inputBoundary = nextBoundary;
        }
        return stopping(cancelled) ? Cancelled : Success;
    } catch (const std::bad_alloc &) {
        return NoMemory;
    } catch (...) {
        return Failed;
    }
}
