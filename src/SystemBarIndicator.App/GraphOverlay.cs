using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using SystemBarIndicator.Configuration;
using SystemBarIndicator.Models;
using SystemBarIndicator.Monitoring;
using SystemBarIndicator.Util;

namespace SystemBarIndicator
{
    /// <summary>
    /// The pop-up history: one card per resource (CPU, GPU, memory, disk, network), each with
    /// its chart, labelled scale, the window's statistics and — on the right — the processes
    /// using the most of it.
    /// <para>
    /// It used to be ten charts of one value each on a fixed 0–100 scale: taller than the
    /// screen, temperatures drawn as flat lines, and no numbers on the axes.
    /// </para>
    /// </summary>
    internal sealed class GraphOverlay : Form
    {
        // Sizes at 96 DPI and a font scale of 1; see UiScale.
        private const int BaseCardHeight = 108;
        private const int BaseOuterPadding = 8;
        private const int BaseGap = 6;
        private const int BaseInnerPadding = 10;
        private const int BaseSideWidth = 180;
        // The overlay takes its width from the bar, which can become very narrow when most
        // sections are turned off; the charts and the process column need room.
        private const int BaseMinWidth = 600;
        private const int ProcessRows = 3;

        // Series colours. Disk and network reuse the bar's own pairs.
        private static readonly Color CpuColor = Color.FromArgb(99, 179, 237);
        private static readonly Color CpuTempColor = Color.FromArgb(244, 143, 177);
        private static readonly Color GpuColor = Color.FromArgb(72, 187, 120);
        private static readonly Color GpuTempColor = Color.FromArgb(255, 167, 38);
        private static readonly Color VramTempColor = Color.FromArgb(255, 213, 79);
        private static readonly Color RamColor = Color.FromArgb(129, 140, 248);
        // Light blue rather than teal: it shares a chart with the green GPU load.
        private static readonly Color VramColor = Color.FromArgb(79, 195, 247);
        private static readonly Color DiskReadColor = ((SolidBrush)BarTheme.DiskRead).Color;
        private static readonly Color DiskWriteColor = ((SolidBrush)BarTheme.DiskWrite).Color;
        private static readonly Color NetDownColor = ((SolidBrush)BarTheme.NetDown).Color;
        private static readonly Color NetUpColor = ((SolidBrush)BarTheme.NetUp).Color;

        private readonly DataHistory _history;
        private readonly Func<SensorData> _getCurrentData;
        private readonly Func<ProcessTop?> _getProcesses;
        private readonly MainForm _parentForm;
        private readonly Card[] _cards;
        // Pens and brushes per colour, created on first use and released in OnFormClosed.
        private readonly Dictionary<Color, Ink> _inks = new();

        private BarTheme _theme;
        private AppSettings _settings;

        private enum Axis { Percent, Temperature, Up, Down }

        private enum Side { Cpu, Gpu, Memory, Io, Traffic }

        private sealed record Series(Color Color, Func<DataPoint, float> Value, Axis Axis, bool Fill = false, bool Dashed = false);

        /// <summary>A run of header text; a null colour draws it dim.</summary>
        private sealed record Piece(string Text, Color? Color);

        private sealed class Card
        {
            public required string Title;
            public required Func<bool> IsVisible;
            public required Func<List<Series>> Series;
            public required Func<SensorData, List<Piece>> Header;
            public required Func<List<DataPoint>, string?> Stats;
            public required Side Side;
            public required Color SideColor;
            /// <summary>Full scale of an Up/Down chart for a given peak, in the series' unit.</summary>
            public Func<float, float> MirrorCeiling = peak => ChartScale.NiceCeiling(peak, 1f);
            /// <summary>Axis label of an Up/Down chart's full scale.</summary>
            public Func<float, string> MirrorLabel = v => v.ToString("0", CultureInfo.InvariantCulture);
        }

        private sealed class Ink : IDisposable
        {
            public readonly Pen Line;
            public readonly Pen Dashed;
            public readonly SolidBrush Solid;
            public readonly SolidBrush Faint;

            public Ink(Color c)
            {
                Line = new Pen(c, 1.6f) { LineJoin = LineJoin.Round };
                Dashed = new Pen(c, 1.4f) { LineJoin = LineJoin.Round, DashPattern = new[] { 3f, 2f } };
                Solid = new SolidBrush(c);
                Faint = new SolidBrush(Color.FromArgb(150, c));
            }

            public void Dispose()
            {
                Line.Dispose();
                Dashed.Dispose();
                Solid.Dispose();
                Faint.Dispose();
            }
        }

        public GraphOverlay(DataHistory history, Func<SensorData> getCurrentData, Func<ProcessTop?> getProcesses,
            MainForm parentForm, BarTheme theme, AppSettings settings)
        {
            _history = history;
            _getCurrentData = getCurrentData;
            _getProcesses = getProcesses;
            _parentForm = parentForm;
            _theme = theme;
            _settings = settings;
            _cards = BuildCards();

            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.TopMost = true;
            this.BackColor = _theme.OverlayBackground;
            this.Opacity = OverlayOpacity(_settings);
            this.StartPosition = FormStartPosition.Manual;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);

            UpdateSize();

            // No timer of its own: the window follows the bar through the parent's
            // LocationChanged event, and the bar calls RefreshData with every new snapshot.
        }

        private Card[] BuildCards() => new[]
        {
            new Card
            {
                Title = "CPU",
                IsVisible = () => _settings.ShowCpu || CpuTempShown,
                Series = () => Collect(
                    (_settings.ShowCpu, new Series(CpuColor, p => p.CpuUsage, Axis.Percent, Fill: true)),
                    (CpuTempShown, new Series(CpuTempColor, p => p.CpuTemperature, Axis.Temperature, Dashed: true))),
                Header = d => Collect(
                    (_settings.ShowCpu, new Piece(Formatting.FormatPercent(d.CpuUsage), CpuColor)),
                    (CpuTempShown, new Piece(FormatTemp(d.CpuTemperature), CpuTempColor))),
                Stats = data => _settings.ShowCpu ? PercentStats(data, p => p.CpuUsage) : null,
                Side = Side.Cpu,
                SideColor = CpuColor,
            },
            new Card
            {
                Title = "GPU",
                // VRAM usage lives here rather than in the memory card: next to the VRAM
                // temperature, one "VRAM" label covers both readings.
                IsVisible = () => GpuLoadShown || GpuTempShown || VramUsageShown || VramTempShown,
                Series = () => Collect(
                    (GpuLoadShown, new Series(GpuColor, p => p.GpuUsage, Axis.Percent, Fill: true)),
                    (VramUsageShown, new Series(VramColor, p => p.GpuVramUsage, Axis.Percent)),
                    (GpuTempShown, new Series(GpuTempColor, p => p.GpuTemperature, Axis.Temperature, Dashed: true)),
                    (VramTempShown, new Series(VramTempColor, p => p.GpuVramTemperature, Axis.Temperature, Dashed: true))),
                Header = d => Collect(
                    (GpuLoadShown, new Piece(Formatting.FormatPercent(d.GpuUsage), GpuColor)),
                    (GpuTempShown, new Piece(FormatTemp(d.GpuTemperature), GpuTempColor)),
                    (VramUsageShown || VramTempShown, new Piece("VRAM", null)),
                    (VramUsageShown, new Piece(Formatting.FormatPercent(d.GpuVramUsage), VramColor)),
                    (VramTempShown, new Piece(FormatTemp(d.GpuVramTemperature), VramTempColor))),
                Stats = data => GpuLoadShown ? PercentStats(data, p => p.GpuUsage) : null,
                Side = Side.Gpu,
                SideColor = GpuColor,
            },
            new Card
            {
                Title = "Memory",
                IsVisible = () => _settings.ShowRam,
                Series = () => new List<Series> { new(RamColor, p => p.RamUsage, Axis.Percent, Fill: true) },
                Header = d => Collect(
                    (true, new Piece(Formatting.FormatPercent(d.RamUsage), RamColor)),
                    (d.RamTotal > 0,
                        new Piece($"{Formatting.FormatSize(d.RamUsed)} / {Formatting.FormatSize(d.RamTotal)}", null))),
                Stats = data => PercentStats(data, p => p.RamUsage),
                Side = Side.Memory,
                SideColor = RamColor,
            },
            new Card
            {
                Title = "Disk",
                IsVisible = () => _settings.ShowDisk && _parentForm.HasDiskSensor,
                Series = () => new List<Series>
                {
                    new(DiskReadColor, p => p.DiskRead, Axis.Up, Fill: true),
                    new(DiskWriteColor, p => p.DiskWrite, Axis.Down, Fill: true),
                },
                Header = d => new List<Piece>
                {
                    new("▼ " + FormatMBps(d.DiskRead), DiskReadColor),
                    new("▲ " + FormatMBps(d.DiskWrite), DiskWriteColor),
                },
                Stats = data => PeakStats(data, p => Math.Max(p.DiskRead, p.DiskWrite), FormatMBps),
                Side = Side.Io,
                SideColor = DiskReadColor,
                MirrorCeiling = mbps => ChartScale.NiceCeiling(mbps, 1f),
                MirrorLabel = mbps => AxisSpeed(mbps * 1024f),
            },
            new Card
            {
                Title = "Network",
                IsVisible = () => _settings.ShowNetwork,
                Series = () => new List<Series>
                {
                    new(NetDownColor, p => p.NetDown, Axis.Up, Fill: true),
                    new(NetUpColor, p => p.NetUp, Axis.Down, Fill: true),
                },
                Header = d => new List<Piece>
                {
                    new("▼ " + Formatting.FormatSpeed(d.NetDown), NetDownColor),
                    new("▲ " + Formatting.FormatSpeed(d.NetUp), NetUpColor),
                },
                Stats = data => PeakStats(data, p => Math.Max(p.NetDown, p.NetUp), Formatting.FormatSpeed),
                Side = Side.Traffic,
                SideColor = NetDownColor,
                MirrorCeiling = ChartScale.RateCeiling,
                MirrorLabel = AxisSpeed,
            },
        };

        // Temperature and GPU series follow the bar's availability latches as well as the
        // settings, so a machine without the sensor gets no empty chart.
        private bool CpuTempShown => _settings.ShowCpuTemp && _parentForm.HasCpuTempSensor;
        private bool GpuLoadShown => _settings.ShowGpu && _parentForm.HasGpuSensor;
        private bool GpuTempShown => _settings.ShowGpuTemp && _parentForm.HasGpuTempSensor;
        private bool VramTempShown => _settings.ShowGpuVramTemp && _parentForm.HasGpuVramTempSensor;
        private bool VramUsageShown => _settings.ShowGpuVramUsage && _parentForm.HasGpuVramUsageSensor;

        private static List<T> Collect<T>(params (bool include, T item)[] items) =>
            items.Where(i => i.include).Select(i => i.item).ToList();

        /// <summary>
        /// A new snapshot has arrived: re-fit the window (a card appears once its sensor has
        /// reported) and repaint.
        /// </summary>
        public void RefreshData()
        {
            PositionAboveParent();
            this.Invalidate();
        }

        /// <summary>The overlay is slightly more solid than the bar, but tracks its opacity.</summary>
        private static double OverlayOpacity(AppSettings settings) =>
            Math.Min(1.0, settings.Opacity + 0.03);

        /// <summary>Picks up theme and settings changes without recreating the window.</summary>
        public void ApplyTheme(BarTheme theme, AppSettings settings)
        {
            _theme = theme;
            _settings = settings;
            this.BackColor = _theme.OverlayBackground;
            double opacity = OverlayOpacity(settings);
            if (this.Opacity != opacity)
                this.Opacity = opacity;
            PositionAboveParent();
            this.Invalidate();
        }

        /// <summary>
        /// Pixels per layout unit: the monitor's DPI (PerMonitorV2 — fonts in points already
        /// follow it) times the user's font scale, so the cards grow with their text.
        /// </summary>
        private float UiScale => this.DeviceDpi / 96f * (float)_settings.FontScale;

        private int Px(int baseSize) => (int)Math.Round(baseSize * UiScale);

        private void UpdateSize()
        {
            int visible = _cards.Count(c => c.IsVisible());
            int totalHeight = Px(BaseOuterPadding) * 2 + visible * Px(BaseCardHeight) + Math.Max(visible - 1, 0) * Px(BaseGap);
            // Capped by the screen: a large font scale could otherwise push the bottom cards
            // off it.
            int maxHeight = Screen.FromRectangle(_parentForm.Bounds).WorkingArea.Height;
            this.Size = new Size(Math.Max(_parentForm.Width, Px(BaseMinWidth)), Math.Min(totalHeight, maxHeight));
        }

        public void PositionAboveParent()
        {
            UpdateSize();

            // The screen is chosen from the bar's actual position: on a monitor above or to
            // the left of the primary one coordinates are negative, so clamping at zero
            // would be wrong.
            var screen = Screen.FromRectangle(_parentForm.Bounds).WorkingArea;
            int gap = Px(BaseGap);

            int x = _parentForm.Left;
            if (x + this.Width > screen.Right) x = screen.Right - this.Width;
            if (x < screen.Left) x = screen.Left;

            int y;
            if (_parentForm.BarEdge == MainForm.TaskbarEdge.Top)
            {
                y = _parentForm.Bottom + gap;
                if (y + this.Height > screen.Bottom) y = screen.Bottom - this.Height;
            }
            else
            {
                y = _parentForm.Top - this.Height - gap;
                if (y < screen.Top) y = screen.Top;
            }

            var loc = new Point(x, y);
            if (this.Location != loc)
                this.Location = loc;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // One snapshot of everything per frame.
            var data = _history.GetPoints();
            var current = _getCurrentData();
            var processes = _getProcesses();

            int pad = Px(BaseOuterPadding);
            int y = pad;
            foreach (var card in _cards)
            {
                if (!card.IsVisible())
                    continue;
                var bounds = new RectangleF(pad, y, this.Width - pad * 2, Px(BaseCardHeight));
                DrawCard(g, card, bounds, data, current, processes);
                y += Px(BaseCardHeight) + Px(BaseGap);
            }
        }

        private void DrawCard(Graphics g, Card card, RectangleF r, List<DataPoint> data, SensorData current, ProcessTop? processes)
        {
            using (var path = RoundRect(r, 8 * UiScale))
                g.FillPath(_theme.CardBrush, path);

            float pad = BaseInnerPadding * UiScale;
            float sideWidth = BaseSideWidth * UiScale;
            float mainRight = r.Right - pad - sideWidth - pad;

            // --- Header: title, current values, and the window's statistics on the right.
            float headerHeight = _theme.ValueFont.GetHeight(g);
            float top = r.Top + 6 * UiScale;
            float x = r.Left + pad;
            x = DrawCentered(g, card.Title, _theme.TitleFont, _theme.TitleBrush, x, top, headerHeight) + 8 * UiScale;
            foreach (var piece in card.Header(current))
            {
                x = piece.Color is Color c
                    ? DrawCentered(g, piece.Text, _theme.ValueFont, InkFor(c).Solid, x, top, headerHeight)
                    : DrawCentered(g, piece.Text, _theme.SmallFont, _theme.Dim, x, top, headerHeight);
                x += 8 * UiScale;
            }

            string? stats = card.Stats(data);
            if (stats != null)
            {
                var size = g.MeasureString(stats, _theme.SmallFont);
                if (mainRight - size.Width > x)
                    DrawCentered(g, stats, _theme.SmallFont, _theme.Dim, mainRight - size.Width, top, headerHeight);
            }

            // --- Chart with its axis labels.
            var plot = new RectangleF(r.Left + pad, top + headerHeight + 8 * UiScale, 0, 0);
            plot.Height = r.Bottom - pad - plot.Top;
            DrawChart(g, card, data, plot, mainRight);

            // --- Side column: the heaviest processes, or the traffic of the window.
            DrawSide(g, card, new RectangleF(r.Right - pad - sideWidth, top, sideWidth, r.Bottom - pad - top),
                data, current, processes, headerHeight);
        }

        private void DrawChart(Graphics g, Card card, List<DataPoint> data, RectangleF plot, float right)
        {
            var series = card.Series();
            bool hasPercent = series.Any(s => s.Axis == Axis.Percent);
            bool mirrored = series.Any(s => s.Axis is Axis.Up or Axis.Down);
            bool hasTemperature = series.Any(s => s.Axis == Axis.Temperature);

            var tempRange = hasTemperature
                ? ChartScale.TemperatureRange(series.Where(s => s.Axis == Axis.Temperature).SelectMany(s => data.Select(s.Value)))
                : ChartScale.DefaultTemperatureRange;
            float mirrorMax = mirrored
                ? card.MirrorCeiling(series.Where(s => s.Axis is Axis.Up or Axis.Down)
                    .SelectMany(s => data.Select(s.Value)).DefaultIfEmpty(0f).Max())
                : 1f;

            // Primary labels on the right; temperatures get the left side when they share the
            // chart with a load line, the right one when they are alone.
            string[] rightLabels;
            string[]? leftLabels = null;
            Color? leftColor = null;
            string[] tempLabels =
            {
                FormatTemp(tempRange.High), FormatTemp((tempRange.Low + tempRange.High) / 2f), FormatTemp(tempRange.Low),
            };
            if (hasPercent)
            {
                rightLabels = new[] { "100%", "50%", "0%" };
                if (hasTemperature)
                {
                    leftLabels = tempLabels;
                    leftColor = series.First(s => s.Axis == Axis.Temperature).Color;
                }
            }
            else if (mirrored)
            {
                string full = card.MirrorLabel(mirrorMax);
                rightLabels = new[] { full, "0", full };
            }
            else
            {
                rightLabels = tempLabels;
            }

            float labelGap = 4 * UiScale;
            float rightWidth = rightLabels.Max(l => g.MeasureString(l, _theme.SmallFont).Width);
            float leftWidth = leftLabels?.Max(l => g.MeasureString(l, _theme.SmallFont).Width) ?? 0f;
            plot.X += leftLabels != null ? leftWidth + labelGap : 0f;
            plot.Width = right - rightWidth - labelGap - plot.X;
            if (plot.Width < 10 || plot.Height < 10)
                return;

            for (int i = 0; i < 3; i++)
            {
                float gy = plot.Top + plot.Height * i / 2f;
                g.DrawLine(_theme.GridPen, plot.Left, gy, plot.Right, gy);
                DrawLabel(g, rightLabels[i], _theme.Dim, plot.Right + labelGap, gy, plot);
                if (leftLabels != null)
                    DrawLabel(g, leftLabels[i], InkFor(leftColor!.Value).Faint, plot.Left - labelGap - leftWidth, gy, plot);
            }

            if (data.Count < 2)
                return;

            // The history fills in from the right at a fixed step, so the time scale does not
            // stretch while the window is still filling up.
            float step = plot.Width / Math.Max(_history.Capacity - 1, 1);
            float startX = plot.Right - step * (data.Count - 1);
            float mid = plot.Top + plot.Height / 2f;

            // Fills first, lines on top of every fill.
            var paths = new List<(Series series, List<PointF> points)>();
            foreach (var s in series)
            {
                var points = new List<PointF>(data.Count);
                float last = 0f;
                for (int i = 0; i < data.Count; i++)
                {
                    float v = s.Value(data[i]);
                    if (s.Axis == Axis.Temperature)
                    {
                        // A tick without a reading keeps the line where it was rather than
                        // dropping it to the bottom of the chart.
                        if (v > 0f) last = v;
                        else v = last > 0f ? last : FirstPositive(data, s.Value);
                    }

                    float py = s.Axis switch
                    {
                        Axis.Percent => plot.Bottom - Fraction(v, 0f, 100f) * plot.Height,
                        Axis.Temperature => plot.Bottom - Fraction(v, tempRange.Low, tempRange.High) * plot.Height,
                        Axis.Up => mid - Fraction(v, 0f, mirrorMax) * plot.Height / 2f,
                        _ => mid + Fraction(v, 0f, mirrorMax) * plot.Height / 2f,
                    };
                    points.Add(new PointF(startX + i * step, py));
                }
                paths.Add((s, points));
            }

            foreach (var (s, points) in paths)
            {
                if (!s.Fill)
                    continue;
                float baseY = s.Axis is Axis.Up or Axis.Down ? mid : plot.Bottom;
                using var fill = SmoothPath(points, baseY);
                using var brush = new LinearGradientBrush(
                    new PointF(0, s.Axis == Axis.Down ? plot.Bottom : plot.Top),
                    new PointF(0, baseY + (s.Axis == Axis.Down ? -1 : 1)),
                    Color.FromArgb(60, s.Color), Color.FromArgb(6, s.Color));
                g.FillPath(brush, fill);
            }

            foreach (var (s, points) in paths)
            {
                var ink = InkFor(s.Color);
                using (var line = SmoothPath(points, null))
                    g.DrawPath(s.Dashed ? ink.Dashed : ink.Line, line);
                var end = points[^1];
                g.FillEllipse(ink.Solid, end.X - 2.5f * UiScale, end.Y - 2.5f * UiScale, 5 * UiScale, 5 * UiScale);
            }
        }

        private void DrawSide(Graphics g, Card card, RectangleF r, List<DataPoint> data, SensorData current,
            ProcessTop? processes, float headerHeight)
        {
            string caption = card.Side switch
            {
                Side.Cpu => "Top CPU",
                Side.Gpu => "Top GPU",
                Side.Memory => "Top memory",
                Side.Io => "Top I/O",
                _ => "Last " + WindowSpan(data),
            };
            DrawCentered(g, caption, _theme.SmallFont, _theme.Dim, r.Left, r.Top, headerHeight);

            float rowsTop = r.Top + headerHeight + 8 * UiScale;
            float rowHeight = (r.Bottom - rowsTop) / ProcessRows;

            List<(string name, string value, float fraction)> rows;
            string? placeholder = null;

            if (card.Side == Side.Traffic)
            {
                var (down, up) = Transferred(data);
                float max = Math.Max(Math.Max(down, up), 1f);
                rows = new()
                {
                    ("▼ Received", Formatting.FormatSize(down), down / max),
                    ("▲ Sent", Formatting.FormatSize(up), up / max),
                };
            }
            else
            {
                IReadOnlyList<ProcessUsage>? list = card.Side switch
                {
                    Side.Cpu => processes is { HasRates: true } ? processes.Cpu : null,
                    Side.Io => processes is { HasRates: true } ? processes.Io : null,
                    Side.Memory => processes?.Memory,
                    _ => processes?.Gpu,
                };

                if (processes == null || (list == null && card.Side != Side.Gpu))
                    placeholder = "Collecting...";
                else if (list == null)
                    placeholder = "Not reported by this GPU";
                else if (list.Count == 0)
                    placeholder = "Idle";

                float ioMax = list is { Count: > 0 } ? list[0].Value : 1f;
                rows = (list ?? Array.Empty<ProcessUsage>()).Select(u => (
                    u.Count > 1 ? $"{u.Name} ×{u.Count}" : u.Name,
                    FormatProcessValue(card.Side, u.Value),
                    card.Side switch
                    {
                        Side.Memory => current.RamTotal > 0 ? u.Value / current.RamTotal : 0f,
                        Side.Io => u.Value / Math.Max(ioMax, 1f),
                        _ => u.Value / 100f,
                    })).ToList();
            }

            if (placeholder != null)
            {
                g.DrawString(placeholder, _theme.MainFont, _theme.Dim, new RectangleF(r.Left, rowsTop, r.Width, rowHeight * 2));
                return;
            }

            var ink = InkFor(card.SideColor);
            using var ellipsis = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
            float textHeight = _theme.MainFont.GetHeight(g);
            float barHeight = Math.Max(2f, 2 * UiScale);
            for (int i = 0; i < rows.Count && i < ProcessRows; i++)
            {
                var (name, value, fraction) = rows[i];
                float ry = rowsTop + i * rowHeight;
                float valueWidth = g.MeasureString(value, _theme.MainFont).Width;

                g.DrawString(value, _theme.MainFont, ink.Solid, r.Right - valueWidth, ry);
                g.DrawString(name, _theme.MainFont, _theme.TextBrush,
                    new RectangleF(r.Left, ry, r.Width - valueWidth - 6 * UiScale, textHeight), ellipsis);

                float barY = ry + textHeight + 1 * UiScale;
                g.FillRectangle(_theme.Track, r.Left, barY, r.Width, barHeight);
                g.FillRectangle(ink.Faint, r.Left, barY, r.Width * Math.Clamp(fraction, 0f, 1f), barHeight);
            }
        }

        // --- Values and labels ---

        private string? PercentStats(List<DataPoint> data, Func<DataPoint, float> value)
        {
            var stats = SeriesStats.Of(data.Select(value).ToList());
            return stats is { } s
                ? string.Format(CultureInfo.InvariantCulture, "min {0:F0} · avg {1:F0} · max {2:F0}", s.Min, s.Average, s.Max)
                : null;
        }

        private static string? PeakStats(List<DataPoint> data, Func<DataPoint, float> value, Func<float, string> format) =>
            data.Count == 0 ? null : "peak " + format(data.Max(value));

        private static string FormatProcessValue(Side side, float value) => side switch
        {
            Side.Memory => Formatting.FormatSize(value),
            Side.Io => Formatting.FormatSpeed(value / 1024f),
            _ => value < 10f
                ? string.Format(CultureInfo.InvariantCulture, "{0:F1}%", value)
                : string.Format(CultureInfo.InvariantCulture, "{0:F0}%", Math.Min(value, 100f)),
        };

        private static string FormatMBps(float mbps) => Formatting.FormatSpeed(mbps * 1024f);

        /// <summary>An axis label for a rate in KB/s: "500KB/s", "2MB/s", "0.5MB/s" — no space, like the values.</summary>
        private static string AxisSpeed(float kbps) => kbps >= 512f
            ? (kbps / 1024f).ToString("0.#", CultureInfo.InvariantCulture) + "MB/s"
            : kbps.ToString("0", CultureInfo.InvariantCulture) + "KB/s";

        private string FormatTemp(float celsius) => Formatting.FormatTemperature(celsius, _settings.UseFahrenheit);

        /// <summary>Bytes received and sent over the window, from the per-tick rates.</summary>
        private static (float down, float up) Transferred(List<DataPoint> data)
        {
            double down = 0, up = 0;
            for (int i = 1; i < data.Count; i++)
            {
                // A pause (sleep, a stalled tick) is not counted as traffic at the last rate.
                double seconds = Math.Clamp((data[i].Timestamp - data[i - 1].Timestamp).TotalSeconds, 0, 10);
                down += data[i].NetDown * 1024.0 * seconds;
                up += data[i].NetUp * 1024.0 * seconds;
            }
            return ((float)down, (float)up);
        }

        private static string WindowSpan(List<DataPoint> data)
        {
            double seconds = data.Count < 2 ? 0 : (data[^1].Timestamp - data[0].Timestamp).TotalSeconds;
            return seconds >= 90
                ? string.Format(CultureInfo.InvariantCulture, "{0:F0} min", seconds / 60)
                : string.Format(CultureInfo.InvariantCulture, "{0:F0} s", seconds);
        }

        private static float FirstPositive(List<DataPoint> data, Func<DataPoint, float> value)
        {
            foreach (var p in data)
            {
                float v = value(p);
                if (v > 0f)
                    return v;
            }
            return 0f;
        }

        private static float Fraction(float value, float low, float high) =>
            float.IsNaN(value) || high <= low ? 0f : Math.Clamp((value - low) / (high - low), 0f, 1f);

        // --- Drawing helpers ---

        /// <summary>Draws text vertically centred in a line of the given height; returns its right edge.</summary>
        private static float DrawCentered(Graphics g, string text, Font font, Brush brush, float x, float top, float lineHeight)
        {
            var size = g.MeasureString(text, font);
            g.DrawString(text, font, brush, x, top + (lineHeight - size.Height) / 2f);
            return x + size.Width;
        }

        /// <summary>An axis label centred on its grid line, but kept inside the chart's height.</summary>
        private void DrawLabel(Graphics g, string text, Brush brush, float x, float lineY, RectangleF plot)
        {
            float h = _theme.SmallFont.GetHeight(g);
            float y = Math.Clamp(lineY - h / 2f, plot.Top - h / 2f, plot.Bottom - h / 2f);
            g.DrawString(text, _theme.SmallFont, brush, x, y);
        }

        private Ink InkFor(Color color)
        {
            if (!_inks.TryGetValue(color, out var ink))
                _inks[color] = ink = new Ink(color);
            return ink;
        }

        /// <summary>
        /// A smooth curve through the points (horizontal tangents at every point, so it never
        /// overshoots a value), closed down to <paramref name="baseY"/> when one is given.
        /// </summary>
        private static GraphicsPath SmoothPath(List<PointF> points, float? baseY)
        {
            var path = new GraphicsPath();
            if (points.Count < 2)
                return path;

            if (baseY.HasValue)
                path.AddLine(points[0].X, baseY.Value, points[0].X, points[0].Y);
            for (int i = 0; i < points.Count - 1; i++)
            {
                var p1 = points[i];
                var p2 = points[i + 1];
                float cx = (p1.X + p2.X) / 2;
                path.AddBezier(p1.X, p1.Y, cx, p1.Y, cx, p2.Y, p2.X, p2.Y);
            }
            if (baseY.HasValue)
            {
                path.AddLine(points[^1].X, points[^1].Y, points[^1].X, baseY.Value);
                path.CloseFigure();
            }
            return path;
        }

        private static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            float d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            // Drawing resources are released only after the window is destroyed: a WM_PAINT
            // can still arrive between FormClosing and FormClosed.
            foreach (var ink in _inks.Values)
                ink.Dispose();
            _inks.Clear();

            base.OnFormClosed(e);
        }
    }
}
