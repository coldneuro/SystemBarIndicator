using System;
using System.Collections.Generic;
using System.Linq;
using SystemBarIndicator.Monitoring;
using Xunit;

namespace SystemBarIndicator.Tests
{
    public class ProcessUsageTrackerTests
    {
        private const long Second = 10_000_000; // CPU time is in 100-ns units
        private const long MB = 1024 * 1024;

        private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

        private static ProcessSample P(int pid, string name, long cpu = 0, long memory = 0, long io = 0, long created = 1) =>
            new(pid, created, name, cpu, memory, io);

        [Fact]
        public void TheFirstSnapshot_HasMemoryButNoRates()
        {
            var top = new ProcessUsageTracker().Update(new[] { P(10, "a.exe", cpu: Second, memory: 100 * MB, io: 5000) },
                S(0), processorCount: 4, gpuLoadByPid: null);

            Assert.False(top.HasRates);
            Assert.Empty(top.Cpu);
            Assert.Empty(top.Io);
            Assert.Equal(new ProcessUsage("a", 1, 100 * MB), Assert.Single(top.Memory));
        }

        [Fact]
        public void Cpu_IsTheShareOfTheWholeMachine()
        {
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(10, "a.exe", cpu: 0) }, S(0), 4, null);

            // One full core for 2 s on a 4-processor machine = 25 %.
            var top = tracker.Update(new[] { P(10, "a.exe", cpu: 2 * Second) }, S(2), 4, null);

            Assert.True(top.HasRates);
            var a = Assert.Single(top.Cpu);
            Assert.Equal(25f, a.Value, 3);
        }

        [Fact]
        public void Io_IsBytesPerSecond()
        {
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(10, "a.exe", io: 1000) }, S(0), 1, null);
            var top = tracker.Update(new[] { P(10, "a.exe", io: 5000) }, S(2), 1, null);

            Assert.Equal(2000f, Assert.Single(top.Io).Value, 3);
        }

        [Fact]
        public void ProcessesSharingANameAreAddedUp_AndCounted()
        {
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(1, "chrome.exe"), P(2, "chrome.exe"), P(3, "Code.exe") }, S(0), 1, null);
            var top = tracker.Update(new[]
            {
                P(1, "chrome.exe", cpu: Second / 10, memory: 300 * MB),
                P(2, "CHROME.EXE", cpu: Second / 10, memory: 200 * MB),
                P(3, "Code.exe", cpu: Second / 20, memory: 400 * MB),
            }, S(1), 1, null);

            Assert.Equal("chrome", top.Cpu[0].Name);
            Assert.Equal(2, top.Cpu[0].Count);
            Assert.Equal(20f, top.Cpu[0].Value, 3);
            Assert.Equal(new ProcessUsage("chrome", 2, 500 * MB), top.Memory[0]);
            Assert.Equal(new ProcessUsage("Code", 1, 400 * MB), top.Memory[1]);
        }

        [Fact]
        public void OnlyTheRequestedNumberOfEntries_HeaviestFirst()
        {
            var samples = Enumerable.Range(1, 6).Select(i => P(i, $"p{i}.exe", memory: i * MB)).ToArray();
            var top = new ProcessUsageTracker().Update(samples, S(0), 1, null, count: 3);

            Assert.Equal(new[] { "p6", "p5", "p4" }, top.Memory.Select(u => u.Name));
        }

        [Fact]
        public void IdleProcessesAreLeftOut()
        {
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(1, "busy.exe"), P(2, "idle.exe") }, S(0), 1, null);
            var top = tracker.Update(new[] { P(1, "busy.exe", cpu: Second / 2), P(2, "idle.exe") }, S(1), 1, null);

            Assert.Equal("busy", Assert.Single(top.Cpu).Name);
        }

        [Fact]
        public void TheIdleProcess_IsNeverListed()
        {
            // Pid 0's "CPU time" is the time nothing else ran.
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(0, ""), P(4, "System") }, S(0), 1, null);
            var top = tracker.Update(new[] { P(0, "", cpu: Second, memory: MB), P(4, "System", memory: MB) }, S(1), 1, null);

            Assert.Empty(top.Cpu);
            Assert.Equal("System", Assert.Single(top.Memory).Name);
        }

        [Fact]
        public void AReusedProcessId_IsNotMistakenForTheOldProcess()
        {
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(10, "old.exe", cpu: 50 * Second, created: 1) }, S(0), 1, null);
            // Same pid, new process with little CPU time so far: no baseline, no rate.
            var top = tracker.Update(new[] { P(10, "new.exe", cpu: Second / 10, created: 2) }, S(1), 1, null);

            Assert.Empty(top.Cpu);
        }

        [Fact]
        public void ACounterGoingBackwards_ReadsAsZero()
        {
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(10, "a.exe", cpu: 5 * Second, io: 9000) }, S(0), 1, null);
            var top = tracker.Update(new[] { P(10, "a.exe", cpu: 4 * Second, io: 1000) }, S(1), 1, null);

            Assert.Empty(top.Cpu);
            Assert.Empty(top.Io);
        }

        [Fact]
        public void Cpu_IsCappedAtOneHundredPercent()
        {
            // Rounding between the clock and the CPU counters can overshoot slightly.
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(10, "a.exe") }, S(0), 1, null);
            var top = tracker.Update(new[] { P(10, "a.exe", cpu: 2 * Second) }, S(1), 1, null);

            Assert.Equal(100f, Assert.Single(top.Cpu).Value);
        }

        [Fact]
        public void Gpu_IsGroupedByName_AndOmittedForUnknownProcesses()
        {
            var gpu = new Dictionary<int, float> { [1] = 30f, [2] = 20f, [3] = 15f, [999] = 50f };
            var top = new ProcessUsageTracker().Update(
                new[] { P(1, "game.exe"), P(2, "game.exe"), P(3, "dwm.exe") }, S(0), 1, gpu);

            Assert.NotNull(top.Gpu);
            Assert.Equal(new[] { new ProcessUsage("game", 2, 50f), new ProcessUsage("dwm", 1, 15f) }, top.Gpu);
        }

        [Fact]
        public void Gpu_IsNull_WithoutAPerProcessSource()
        {
            Assert.Null(new ProcessUsageTracker().Update(new[] { P(1, "a.exe") }, S(0), 1, null).Gpu);
        }

        [Fact]
        public void Reset_StartsAfresh()
        {
            var tracker = new ProcessUsageTracker();
            tracker.Update(new[] { P(10, "a.exe") }, S(0), 1, null);
            tracker.Reset();
            var top = tracker.Update(new[] { P(10, "a.exe", cpu: Second) }, S(1), 1, null);

            Assert.False(top.HasRates);
            Assert.Empty(top.Cpu);
        }

        [Theory]
        [InlineData("chrome.exe", "chrome")]
        [InlineData("Code.EXE", "Code")]
        [InlineData("System", "System")]
        [InlineData("Memory Compression", "Memory Compression")]
        [InlineData(".exe", ".exe")]
        [InlineData("", "?")]
        public void DisplayName_DropsTheExeExtension(string image, string expected)
        {
            Assert.Equal(expected, ProcessUsageTracker.DisplayName(image));
        }

        [Fact]
        public void RejectsInvalidArguments()
        {
            var tracker = new ProcessUsageTracker();
            Assert.Throws<ArgumentOutOfRangeException>(() => tracker.Update(Array.Empty<ProcessSample>(), S(0), 0, null));
            Assert.Throws<ArgumentOutOfRangeException>(() => tracker.Update(Array.Empty<ProcessSample>(), S(0), 1, null, count: 0));
        }
    }
}
