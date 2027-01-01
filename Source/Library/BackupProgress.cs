using System;
using System.Diagnostics;
using System.Threading;

namespace PaxTrack;

/// <summary>WAV bytes copied in the current operation, before ZIP compression.</summary>
public readonly record struct BackupProgress(long Bytes, long TotalBytes, int Files, int TotalFiles);

internal sealed class BackupMeter
{
    readonly IProgress<BackupProgress>? progress;
    readonly CancellationToken cancellation;
    readonly long total;
    readonly int count;
    long bytes, last;
    int files;

    public BackupMeter(int count, long total, CancellationToken token, IProgress<BackupProgress>? progress)
    {
        this.total = total;
        this.count = count;
        this.progress = progress;
        cancellation = token;
        Report();
    }

    void Report()
    {
        last = Stopwatch.GetTimestamp();
        progress?.Report(new(bytes, total, files, count));
        cancellation.ThrowIfCancellationRequested();
    }

    public void Advance(int amount)
    {
        bool first = bytes == 0;
        bytes += amount;
        // Keep a large archive from queuing thousands of UI callbacks.
        if (first || Stopwatch.GetElapsedTime(last).TotalMilliseconds >= 125) Report();
    }

    public void FinishFile()
    {
        files++;
        if (files == count || Stopwatch.GetElapsedTime(last).TotalMilliseconds >= 125) Report();
        cancellation.ThrowIfCancellationRequested();
    }
}
