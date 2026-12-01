using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemBarIndicator.Monitoring
{
    /// <summary>
    /// One process as the OS reported it in one snapshot. <paramref name="CreateTime"/>
    /// together with <paramref name="Pid"/> identifies the process: process ids are reused.
    /// </summary>
    /// <param name="CpuTime">User plus kernel time so far, in 100-ns units.</param>
    /// <param name="PrivateBytes">Private working set (Task Manager's "Memory" column).</param>
    /// <param name="IoBytes">Bytes read plus written so far, through any kind of I/O.</param>
    public readonly record struct ProcessSample(
        int Pid, long CreateTime, string Name, long CpuTime, long PrivateBytes, long IoBytes);

    /// <summary>
    /// The processes sharing one name, added up: a browser runs as dozens of processes, and
    /// listing them one by one would fill the top with tabs.
    /// </summary>
    public sealed record ProcessUsage(string Name, int Count, float Value);

    /// <summary>The heaviest processes of one snapshot, per resource.</summary>
    public sealed class ProcessTop
    {
        /// <summary>Share of the whole machine's CPU, in percent.</summary>
        public IReadOnlyList<ProcessUsage> Cpu { get; init; } = Array.Empty<ProcessUsage>();

        /// <summary>Private working set, in bytes.</summary>
        public IReadOnlyList<ProcessUsage> Memory { get; init; } = Array.Empty<ProcessUsage>();

        /// <summary>Read plus write throughput, in bytes per second.</summary>
        public IReadOnlyList<ProcessUsage> Io { get; init; } = Array.Empty<ProcessUsage>();

        /// <summary>GPU load in percent; null where no per-process source exists.</summary>
        public IReadOnlyList<ProcessUsage>? Gpu { get; init; }

        /// <summary>
        /// False for the first snapshot after a reset: CPU and I/O are rates and need two
        /// snapshots, so only memory (and GPU) can be filled in.
        /// </summary>
        public bool HasRates { get; init; }
    }

    /// <summary>
    /// Turns successive process snapshots into the per-resource top lists: rates from the
    /// differences between two snapshots, grouped by name.
    /// </summary>
    public sealed class ProcessUsageTracker
    {
        private readonly Dictionary<(int Pid, long CreateTime), (long Cpu, long Io)> _previous = new();
        private TimeSpan? _previousTime;

        /// <summary>
        /// Takes a snapshot taken at <paramref name="now"/> (a monotonic timestamp) and returns
        /// the top <paramref name="count"/> process groups for each resource.
        /// <paramref name="gpuLoadByPid"/> is the GPU load per process id, or null when there
        /// is no per-process GPU source.
        /// </summary>
        public ProcessTop Update(IReadOnlyList<ProcessSample> samples, TimeSpan now, int processorCount,
            IReadOnlyDictionary<int, float>? gpuLoadByPid, int count = 3)
        {
            ArgumentNullException.ThrowIfNull(samples);
            if (processorCount < 1)
                throw new ArgumentOutOfRangeException(nameof(processorCount), processorCount, "At least one processor.");
            if (count < 1)
                throw new ArgumentOutOfRangeException(nameof(count), count, "At least one entry.");

            double seconds = _previousTime.HasValue ? (now - _previousTime.Value).TotalSeconds : 0;
            bool hasRates = seconds > 0;

            var cpu = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var memory = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var io = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            var members = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var nameByPid = new Dictionary<int, string>();
            var current = new Dictionary<(int, long), (long, long)>(samples.Count);

            foreach (var s in samples)
            {
                // Pid 0 is the idle process: its "CPU time" is the time nothing else ran.
                if (s.Pid == 0)
                    continue;

                string name = DisplayName(s.Name);
                var key = (s.Pid, s.CreateTime);
                current[key] = (s.CpuTime, s.IoBytes);
                nameByPid[s.Pid] = name;

                members[name] = members.GetValueOrDefault(name) + 1;
                memory[name] = memory.GetValueOrDefault(name) + s.PrivateBytes;

                // A process that started since the last snapshot has no baseline; it shows
                // up from the next one.
                if (hasRates && _previous.TryGetValue(key, out var before))
                {
                    long cpuDelta = Math.Max(0, s.CpuTime - before.Cpu);
                    long ioDelta = Math.Max(0, s.IoBytes - before.Io);
                    cpu[name] = cpu.GetValueOrDefault(name) +
                        (float)(cpuDelta / (seconds * 1e7 * processorCount) * 100.0);
                    io[name] = io.GetValueOrDefault(name) + (float)(ioDelta / seconds);
                }
            }

            _previous.Clear();
            foreach (var pair in current)
                _previous[pair.Key] = pair.Value;
            _previousTime = now;

            IReadOnlyList<ProcessUsage>? gpu = null;
            if (gpuLoadByPid != null)
            {
                var byName = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in gpuLoadByPid)
                {
                    // A process that has already exited cannot be named; it is left out.
                    if (nameByPid.TryGetValue(pair.Key, out string? name))
                        byName[name] = Math.Min(100f, byName.GetValueOrDefault(name) + pair.Value);
                }
                gpu = Top(byName, members, count);
            }

            return new ProcessTop
            {
                Cpu = Top(cpu, members, count, ceiling: 100f),
                Memory = Top(memory, members, count),
                Io = Top(io, members, count),
                Gpu = gpu,
                HasRates = hasRates,
            };
        }

        /// <summary>Forgets the previous snapshot, so the next one starts afresh.</summary>
        public void Reset()
        {
            _previous.Clear();
            _previousTime = null;
        }

        /// <summary>The image name without its ".exe", as Task Manager's details list shows it short.</summary>
        public static string DisplayName(string imageName)
        {
            if (string.IsNullOrEmpty(imageName))
                return "?";
            return imageName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && imageName.Length > 4
                ? imageName[..^4]
                : imageName;
        }

        private static IReadOnlyList<ProcessUsage> Top(Dictionary<string, float> values,
            Dictionary<string, int> members, int count, float ceiling = float.MaxValue) =>
            values
                .Where(p => p.Value > 0f)
                .OrderByDescending(p => p.Value)
                .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Take(count)
                .Select(p => new ProcessUsage(p.Key, Math.Max(1, members.GetValueOrDefault(p.Key)), Math.Min(ceiling, p.Value)))
                .ToArray();
    }
}
