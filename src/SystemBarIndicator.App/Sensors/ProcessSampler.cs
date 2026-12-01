using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SystemBarIndicator.Monitoring;

namespace SystemBarIndicator.Sensors
{
    /// <summary>
    /// Reads every process's CPU time, private working set and I/O counters in one kernel
    /// call (<c>NtQuerySystemInformation(SystemProcessInformation)</c>, what Task Manager and
    /// Process Explorer use), instead of opening each process through
    /// <see cref="Process"/>, which costs a handle and several calls per process.
    /// <para>
    /// The call still walks every process and thread on the machine (~9 ms with ~650
    /// processes), so it only runs while the graph overlay is open, and at most every
    /// couple of seconds — see <see cref="SensorPoller"/>.
    /// </para>
    /// </summary>
    internal sealed class ProcessSampler : IDisposable
    {
        private const int SystemProcessInformation = 5;
        private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
        private const int MaxAttempts = 4;
        private const int Slack = 64 * 1024; // processes start between the size query and the read

        // SYSTEM_PROCESS_INFORMATION on x64 (winternl.h / the documented NT layout).
        private const int NextEntryOffset = 0;
        private const int WorkingSetPrivateSize = 8;
        private const int CreateTime = 32;
        private const int UserTime = 40;
        private const int KernelTime = 48;
        private const int ImageNameLength = 56;   // UNICODE_STRING.Length, in bytes
        private const int ImageNameBuffer = 64;   // UNICODE_STRING.Buffer
        private const int UniqueProcessId = 80;
        private const int ReadTransferCount = 232;
        private const int WriteTransferCount = 240;

        [DllImport("ntdll.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

        private readonly ProcessUsageTracker _tracker = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<ProcessSample> _samples = new(1024);
        // Image names keyed by (pid, create time): the same few hundred strings would
        // otherwise be allocated again on every sample.
        private Dictionary<(int, long), string> _names = new();
        private Dictionary<(int, long), string> _namesNext = new();
        private IntPtr _buffer;
        private int _bufferSize = 1 << 20;
        private bool _disposed;

        public ProcessSampler()
        {
            // The offsets above are those of the 64-bit structure; the release is win-x64.
            if (IntPtr.Size != 8)
                throw new PlatformNotSupportedException("The process list is read on 64-bit Windows only.");
            _buffer = Marshal.AllocHGlobal(_bufferSize);
        }

        /// <summary>Forgets the previous snapshot: the next sample is a new baseline.</summary>
        public void Reset() => _tracker.Reset();

        /// <summary>
        /// Takes a snapshot and returns the heaviest processes. <paramref name="gpuLoadByPid"/>
        /// is the per-process GPU load, or null where there is no source for it.
        /// </summary>
        public ProcessTop Sample(IReadOnlyDictionary<int, float>? gpuLoadByPid)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            Query();
            Parse();
            return _tracker.Update(_samples, _clock.Elapsed, Environment.ProcessorCount, gpuLoadByPid);
        }

        private void Query()
        {
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                int status = NtQuerySystemInformation(SystemProcessInformation, _buffer, _bufferSize, out int needed);
                if (status == 0)
                    return;
                if (status != StatusInfoLengthMismatch)
                    throw new InvalidOperationException($"NtQuerySystemInformation failed (status 0x{status:X8})");

                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _bufferSize = Math.Max(needed, _bufferSize) + Slack;
                _buffer = Marshal.AllocHGlobal(_bufferSize);
            }
            throw new InvalidOperationException("the process list kept growing faster than the buffer");
        }

        private void Parse()
        {
            _samples.Clear();
            _namesNext.Clear();

            int offset = 0;
            while (true)
            {
                IntPtr entry = _buffer + offset;
                int pid = (int)Marshal.ReadIntPtr(entry, UniqueProcessId);
                long created = Marshal.ReadInt64(entry, CreateTime);
                var key = (pid, created);

                if (!_names.TryGetValue(key, out string? name))
                {
                    int length = Marshal.ReadInt16(entry, ImageNameLength) & 0xFFFF;
                    IntPtr text = Marshal.ReadIntPtr(entry, ImageNameBuffer);
                    // Pid 0 (the idle process) has no image name.
                    name = length > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, length / 2) : "";
                }
                _namesNext[key] = name;

                _samples.Add(new ProcessSample(
                    pid,
                    created,
                    name,
                    Marshal.ReadInt64(entry, UserTime) + Marshal.ReadInt64(entry, KernelTime),
                    Marshal.ReadInt64(entry, WorkingSetPrivateSize),
                    Marshal.ReadInt64(entry, ReadTransferCount) + Marshal.ReadInt64(entry, WriteTransferCount)));

                int next = Marshal.ReadInt32(entry, NextEntryOffset);
                if (next <= 0)
                    break;
                offset += next;
                if (offset >= _bufferSize)
                    throw new InvalidOperationException("the process list ran past its buffer");
            }

            (_names, _namesNext) = (_namesNext, _names);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
            }
        }
    }
}
