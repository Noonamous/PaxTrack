using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace PaxTrack;

/// <summary>
/// Prepares one 48 kHz stem offline. Tempo is source speed, not a duration multiplier.
/// Input storage is read-only. Every call returns a distinct buffer with no retained native state.
/// </summary>
public static partial class Stretch
{
    const int MaxFrames = Clock.Rate * 60 * 30;
    const string Dll = "PaxTrack.Stretch.dll";

    [LibraryImport(Dll, EntryPoint = "PaxTrackStretchV1")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static unsafe partial int Native(float* source, int frames, int channels, double tempo,
        int semitones, float* destination, int outputFrames, int* cancelled);

    public static Pcm Render(Pcm source, double tempo, int semitones, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Data is null || source.Channels is < 1 or > 2 || source.Data.Length % source.Channels != 0)
            throw new ArgumentException("Use a complete mono or stereo buffer.", nameof(source));
        if (source.Frames > MaxFrames)
            throw new ArgumentOutOfRangeException(nameof(source), "Use stems up to 30 minutes.");
        if (!double.IsFinite(tempo) || tempo is < .8 or > 1.2)
            throw new ArgumentOutOfRangeException(nameof(tempo), "Tempo must be between 80% and 120%.");
        if (semitones is < -5 or > 5)
            throw new ArgumentOutOfRangeException(nameof(semitones), "Pitch must be between −5 and +5 semitones.");
        ct.ThrowIfCancellationRequested();
        int frames = checked((int)Math.Round(source.Frames / tempo));
        var output = new float[checked(frames * source.Channels)];
        if (frames == 0) return new Pcm(output, source.Channels);
        if (tempo == 1 && semitones == 0)
        {
            for (int n = 0; n < source.Data.Length; ++n)
            {
                if ((n & 0xffff) == 0) ct.ThrowIfCancellationRequested();
                float sample = source.Data[n];
                if (!float.IsFinite(sample) || MathF.Abs(sample) > 16)
                    throw new InvalidDataException("The stem has invalid or excessively hot audio.");
                output[n] = sample;
            }
        }
        else
        {
            int status;
            try { status = Process(source, tempo, semitones, output, frames, ct); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                throw new InvalidOperationException("The pitch and tempo component is missing or incompatible. Extract the full Windows x64 package, or set tempo to 100% and pitch to zero.", ex);
            }
            switch (status)
            {
                case 0: break;
                case 1: throw new OperationCanceledException(ct);
                case 2: throw new InvalidOperationException("The pitch and tempo component rejected these settings.");
                case 3: throw new InvalidDataException("The stem has invalid or excessively hot audio.");
                case 4: throw new InvalidOperationException("Processing exceeded the audio headroom. Reduce the source level or try a smaller change.");
                case 5: throw new InsufficientMemoryException("There is not enough memory to process this stem.");
                default: throw new InvalidOperationException("Unable to prepare this stem. Try the original tempo and pitch.");
            }
        }
        ct.ThrowIfCancellationRequested();
        return new Pcm(output, source.Channels);
    }

    static unsafe int Process(Pcm source, double tempo, int semitones, float[] output, int outputFrames, CancellationToken ct)
    {
        // The unmanaged call is synchronous. Only the cancellation callback can write
        // this cell, and no pointer survives the fixed scope. No reverse P/Invoke.
        int[] signal = new int[1];
        using var registration = ct.UnsafeRegister(static state =>
            Interlocked.Exchange(ref ((int[])state!)[0], 1), signal);
        fixed (float* src = source.Data, dst = output)
        fixed (int* flag = signal)
            return Native(src, source.Frames, source.Channels, tempo, semitones, dst, outputFrames, flag);
    }
}
