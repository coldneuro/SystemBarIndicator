using System;
using System.Collections.Generic;

namespace SystemBarIndicator.Alerts
{
    /// <summary>
    /// One metric as the monitor sees it on a tick. <paramref name="Value"/> is null when
    /// there is no reading this tick (a temperature sensor that dropped out): the state is
    /// then held rather than counted either way. A disabled input clears its state.
    /// </summary>
    public readonly record struct AlertInput(AlertMetric Metric, bool Enabled, float Threshold, float? Value);

    /// <summary>A metric that is in alert: its latest value and since when it has been high.</summary>
    public readonly record struct ActiveAlert(AlertMetric Metric, float Value, float Threshold, TimeSpan Since);

    /// <summary>What a tick decided.</summary>
    public sealed class AlertTick
    {
        public static readonly AlertTick None = new(Array.Empty<ActiveAlert>(), Array.Empty<ActiveAlert>(),
            Array.Empty<AlertMetric>(), chime: false, muted: false);

        public AlertTick(IReadOnlyList<ActiveAlert> active, IReadOnlyList<ActiveAlert> raised,
            IReadOnlyList<AlertMetric> cleared, bool chime, bool muted)
        {
            Active = active;
            Raised = raised;
            Cleared = cleared;
            Chime = chime;
            Muted = muted;
        }

        /// <summary>Every metric in alert after this tick, in <see cref="AlertMetrics.All"/> order.</summary>
        public IReadOnlyList<ActiveAlert> Active { get; }

        /// <summary>Metrics that went into alert on this tick.</summary>
        public IReadOnlyList<ActiveAlert> Raised { get; }

        /// <summary>Metrics that left the alert on this tick (fell below the release level or were turned off).</summary>
        public IReadOnlyList<AlertMetric> Cleared { get; }

        /// <summary>Whether the sound should play now. Never while muted.</summary>
        public bool Chime { get; }

        /// <summary>Whether alerts are muted: the state is still tracked, but nothing should draw attention.</summary>
        public bool Muted { get; }
    }

    /// <summary>
    /// Turns readings into alerts. A reading must stay at or above its threshold for the
    /// metric's hold time (<see cref="AlertMetrics.Hold"/>) before the alert is raised, so a
    /// spike does not sound; once raised, the alert lasts until the reading falls
    /// <see cref="Hysteresis"/> below the threshold, so a value wobbling on the line does not
    /// switch it on and off. The sound plays when an alert is raised and is repeated at most
    /// every <see cref="ChimeRepeat"/> while any alert lasts. Time is passed in (a monotonic
    /// clock in the app), which keeps the class deterministic under test.
    /// </summary>
    public sealed class AlertMonitor
    {
        /// <summary>How far below the threshold (°C or percentage points) a reading must fall to end an alert.</summary>
        public const float Hysteresis = 5f;

        /// <summary>While an alert lasts, the sound comes back this often.</summary>
        public static readonly TimeSpan ChimeRepeat = TimeSpan.FromMinutes(5);

        /// <summary>A second alert soon after the first does not sound again before this gap.</summary>
        public static readonly TimeSpan ChimeMinGap = TimeSpan.FromSeconds(30);

        private sealed class State
        {
            public TimeSpan? AboveSince;
            public bool Active;
            public float Value;
            public float Threshold;
        }

        private readonly Dictionary<AlertMetric, State> _states = new();
        private TimeSpan? _lastChime;
        private TimeSpan? _mutedUntil;

        /// <summary>Mutes the sound and the visual signal until <paramref name="until"/>.</summary>
        public void MuteUntil(TimeSpan until) => _mutedUntil = until;

        public void Unmute() => _mutedUntil = null;

        public bool IsMuted(TimeSpan now) => _mutedUntil is { } until && now < until;

        /// <summary>When the current mute ends, or null when not muted.</summary>
        public TimeSpan? MutedUntil(TimeSpan now) => IsMuted(now) ? _mutedUntil : null;

        /// <summary>Forgets every alert (alerts were turned off). The mute stays.</summary>
        public void Reset()
        {
            _states.Clear();
            _lastChime = null;
        }

        public AlertTick Update(IReadOnlyList<AlertInput> inputs, TimeSpan now)
        {
            ArgumentNullException.ThrowIfNull(inputs);

            var raised = new List<ActiveAlert>();
            var cleared = new List<AlertMetric>();
            var seen = new HashSet<AlertMetric>();

            foreach (var input in inputs)
            {
                seen.Add(input.Metric);
                if (!_states.TryGetValue(input.Metric, out var state))
                    _states[input.Metric] = state = new State();

                if (!input.Enabled)
                {
                    if (state.Active)
                        cleared.Add(input.Metric);
                    _states.Remove(input.Metric);
                    continue;
                }

                state.Threshold = input.Threshold;
                if (input.Value is not { } value || float.IsNaN(value))
                    continue; // no reading: hold whatever was there
                state.Value = value;

                if (state.Active)
                {
                    if (value < input.Threshold - Hysteresis)
                    {
                        state.Active = false;
                        state.AboveSince = null;
                        cleared.Add(input.Metric);
                    }
                    continue;
                }

                if (value < input.Threshold)
                {
                    state.AboveSince = null;
                    continue;
                }

                state.AboveSince ??= now;
                if (now - state.AboveSince.Value >= AlertMetrics.Hold(input.Metric))
                {
                    state.Active = true;
                    raised.Add(new ActiveAlert(input.Metric, value, input.Threshold, state.AboveSince.Value));
                }
            }

            // A metric that is no longer passed in at all is treated as turned off.
            foreach (var metric in new List<AlertMetric>(_states.Keys))
            {
                if (seen.Contains(metric))
                    continue;
                if (_states[metric].Active)
                    cleared.Add(metric);
                _states.Remove(metric);
            }

            var active = new List<ActiveAlert>();
            foreach (var metric in AlertMetrics.All)
            {
                if (_states.TryGetValue(metric, out var s) && s.Active && s.AboveSince is { } since)
                    active.Add(new ActiveAlert(metric, s.Value, s.Threshold, since));
            }

            bool muted = IsMuted(now);
            bool chime = false;
            if (!muted && active.Count > 0)
            {
                if (_lastChime is not { } last)
                    chime = true;
                else if (raised.Count > 0 && now - last >= ChimeMinGap)
                    chime = true;
                else if (now - last >= ChimeRepeat)
                    chime = true;
            }
            if (chime)
                _lastChime = now;

            return new AlertTick(active, raised, cleared, chime, muted);
        }
    }
}
