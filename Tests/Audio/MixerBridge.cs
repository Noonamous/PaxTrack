using System.Diagnostics;
using System.Runtime.InteropServices;
using PaxTrack;

internal static partial class Program
{
    private static void MixerBridge()
    {
        foreach (int rate in new[] { 44100, 96000 })
        {
            const int length = 24_000;
            var song = new Song { Frames = length, MasterDb = 0 };
            var sources = new List<Pcm>();
            foreach (int output in new[] { 1, 2, 4 })
            {
                bool guide = output == 4;
                var data = new float[length];
                int offset = guide ? 320 : 240;
                data[offset] = data[4800 + offset] = output == 2 ? -0.25f : 0.25f;
                sources.Add(new Pcm(data, 1));
                song.Stems.Add(new Stem
                {
                    Db = 0, Output = output, Stereo = false, Channels = 1,
                    Frames = length, Role = guide ? "Guide" : "Music"
                });
            }
            var mix = new Mixer();
            mix.Load(song, sources);
            using var bus = new MemoryClient(4, rate, 0x33);
            using var host = Virtual(bus, mix.Render);
            host.Arm(bus.Device);
            uint packet = (uint)(rate / 100);
            Assert(bus.Pull(packet).All(x => x == 0) && !mix.Playing, "arming began playback");
            mix.Play();

            void Inspect(bool guide)
            {
                var data = MemoryMarshal.Cast<byte, float>(bus.Pull(packet)).ToArray();
                int peak = -1;
                float max = 0, guideMax = 0;
                for (int i = 0; i < data.Length; i += 4)
                {
                    Assert(data[i] == -data[i + 1], "opposite pulses lost inter-stem sync");
                    Assert(data[i + 2] == 0, "signal on unused channel");
                    if (Math.Abs(data[i]) > max)
                    {
                        max = Math.Abs(data[i]);
                        peak = i / 4;
                    }
                    guideMax = Math.Max(guideMax, Math.Abs(data[i + 3]));
                }
                Assert(guide ? guideMax > 0.1f : guideMax == 0, "guide mute or routing");
                Assert(Math.Abs(peak - (240 + 48.5) * rate / 48000d) <= 0.501, "device-rate seek changed pulse location");
            }

            Inspect(true);
            Assert(mix.Position == 480, "first block transport position");
            mix.Pause();
            song.Stems[2].Mute = true;
            mix.Update(song);
            mix.Seek(4800);
            host.Flush();
            mix.Play();
            Inspect(false);
            Assert(mix.Position == 5280, "seek did not land on the requested source frame");
            mix.Pause();
            mix.SetRange(4800, 5377);
            mix.Seek(4800);
            host.Flush();
            mix.Play();
            for (int i = 0; i < 100; i++)
            {
                var samples = MemoryMarshal.Cast<byte, float>(bus.Pull(packet));
                for (int n = 0; n < samples.Length; n += 4)
                    Assert(samples[n] == -samples[n + 1] && samples[n + 2] == 0 && samples[n + 3] == 0,
                           "channel alignment or isolation across loop");
            }
            Assert(mix.LoopCount == 48000 / 577 && mix.Position == 4800 + 48000 % 577, "loop drift");
            mix.Pause();
            host.Flush();
            Assert(bus.Pull(packet).All(x => x == 0), "sound after pause plus flush");
            host.Panic();
            Assert(host.Fault == null && mix.ConcurrentCallbacks == 0, "concurrent host callback");
            Console.WriteLine($"      {rate} Hz virtual endpoint, {mix.LoopCount} wraps of 577 frames," +
                              $" source frame {mix.Position}, silent unused and muted lanes");
        }
    }

    private static void LoadedDiscard()
    {
        const int length = 96_000;
        var sources = new List<Pcm>();
        var song = new Song { Frames = length, MasterDb = -6 };
        for (int stem = 0; stem < 24; stem++)
        {
            var data = new float[length * 2];
            for (int i = stem; i < length; i += 1200)
                data[i * 2] = data[i * 2 + 1] = 0.0625f;
            sources.Add(new Pcm(data, 2));
            song.Stems.Add(new Stem
            {
                Db = -6, Output = 1 + (stem % 4) * 2, Stereo = true,
                Frames = length, Channels = 2
            });
        }

        var mixer = new Mixer();
        mixer.Load(song, sources);
        mixer.Loop = true;
        using var host = new AudioHost(mixer.Render, (_, _) =>
            throw new InvalidOperationException("The discard check cannot open a Windows device."));
        mixer.Play();
        var wall = Stopwatch.StartNew();
        host.StartDiscard(8);
        Eventually(() => host.OutputFrames >= 30L * Clock.Rate || host.Fault != null, "loaded discard timed out", 36000);
        host.Panic();
        wall.Stop();
        Assert(host.Fault == null && !host.Armed && !host.Running, "discard load failure");
        long consumed = mixer.RenderedFrames;
        Assert(consumed >= host.OutputFrames && consumed <= host.OutputFrames + 1440, "unexplained frame loss");
        Assert(mixer.Position == consumed % length && mixer.LoopCount == consumed / length, "loaded clock drift");
        Assert(mixer.ConcurrentCallbacks == 0 && mixer.Clipped == 0 && mixer.InvalidBuffers == 0, "invalid mix");
        Console.WriteLine($"      24 synthetic stereo stems / 8 outputs, {consumed} frames in {wall.Elapsed.TotalSeconds:F3} s," +
                          $" {mixer.LoopCount} loops, peak {host.PeakRenderMs:F3} ms, {host.Dropouts} pressure events," +
                          $" {mixer.Overruns} mixer overruns");
    }
}
