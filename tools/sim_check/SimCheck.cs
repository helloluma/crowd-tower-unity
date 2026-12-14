// Runs the simulation (Assets/Scripts/Sim.cs) by itself, with no Unity and no drawing, for some simulated minutes, and fails if anybody
// walks through anybody, if a walker is held up for good, or if no one completes a lift trip. See run.sh.
using System;
using System.IO;
using System.Text.Json;

namespace UnityEngine { public static class Debug { public static void LogError(string s) { Console.WriteLine("ERROR " + s); Harness.errors++; } } }

public static class Harness
{
    public static int errors;

    public static int Main(string[] a)
    {
        int seed = a.Length > 2 ? int.Parse(a[2]) : Environment.TickCount;   // a run that fails prints its seed: give it back as the last argument to play it again
        var sim = new Sim(JsonSerializer.Deserialize<Layout>(File.ReadAllText(a[0]), new JsonSerializerOptions { IncludeFields = true }), seed);
        float minutes = a.Length > 1 ? float.Parse(a[1]) : 10, dt = 1 / 60f, longest = 0;
        var stall = new float[sim.n];
        int checks = 0, hits = 0, worst = 0;
        Console.WriteLine($"{sim.n} people, {sim.Touching()} touching at the start, seed {seed}");
        for (int frame = 1; frame <= minutes * 3600; frame++)
        {
            sim.Update(dt);
            // four times a second: is anyone within a forearm of anyone else
            if (frame % 15 == 0) { int t = sim.Touching(); checks++; if (t > 0) { hits++; worst = Math.Max(worst, t); } }
            double pace = 0; int walkers = 0, held = 0;
            for (int i = 0; i < sim.n; i++)
            {
                // walkers, and people on the legs to and from a lift; not those standing, dining, riding, or waiting their turn in a queue
                int st = sim.state[i];
                if (st == Sim.STANDING || st == Sim.RIDING || st == Sim.QUEUED || st == Sim.DINING) { stall[i] = 0; continue; }
                stall[i] = sim.pace[i] < 0.05f ? stall[i] + dt : 0;
                longest = Math.Max(longest, stall[i]);
                walkers++; pace += sim.pace[i] / sim.speed[i]; if (stall[i] > 5) held++;
            }
            if (frame % 3600 == 0) Console.WriteLine($"minute {frame / 3600,2}: walking at {pace / walkers:P0} of their own pace, {held} of {walkers} held up over 5 seconds, longest hold so far {longest:F0} s");
        }
        Console.WriteLine($"checked {checks} times: people touching in {hits} of them (most at once {worst}); {(sim.firstTrip ?? "no lift trip")}");
        bool ok = errors == 0 && hits == 0 && longest < 60 && sim.firstTrip != null;
        Console.WriteLine(ok ? "PASS" : "FAIL");
        return ok ? 0 : 1;
    }
}
