// SPDX-License-Identifier: GPL-3.0-only
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using CurveAlign.App.Presentation;
using CurveAlign.Calculation.Engine;

namespace CurveAlign.App.Views;

public partial class SweetSpotWindow : SmoothWindow
{
    private readonly AwaitSweetSpotDecision _decision;
    private readonly Localizer _l;
    private SweetSpotPreset _basis = SweetSpotPreset.Balanced;
    private static readonly Brush SelectionBrush = Brushes.MediumBlue;
    private static readonly Brush SaturationBrush = Brushes.MediumVioletRed;
    private readonly int _min;
    private readonly int _max;
    private static readonly Brush[] ColorsByCcd = [Brushes.RoyalBlue, Brushes.Teal];
    public int SelectedFmaxMhz { get; private set; }

    internal SweetSpotWindow(AwaitSweetSpotDecision decision, Localizer localizer)
    {
        _decision = decision;
        _l = localizer;
        var report = decision.Report;
        _min = report.CcdResults.Max(c => report.ActivePoints(c).First(p => !p.IsLimited).ActualFmaxMhz);
        _max = report.CcdResults.Min(c => report.ActivePoints(c).Last(p => !p.IsLimited).ActualFmaxMhz);
        InitializeComponent();
        WindowLayout.Fit(this, Width, Height, MinWidth, MinHeight);
        DataContext = _l;
        Title = _l["sweet_title"];
        DeltaTitle.Text = _l[report.UsesProbe ? "probe_delta" : "sweet_delta"];
        Standard.Text = _l.Format("sweet_standard", report.StandardFmaxMhz);
        if (report.ProbeOffset is int offset)
        {
            Standard.Text = _l.Format("probe_standard", report.StandardFmaxMhz, offset);
            PassLegend.Visibility = Visibility.Visible;
            PassLegendItem(_l["probe_baseline"], true);
            PassLegendItem(_l.Format("probe_curve", offset), false);
        }
        foreach (var ccd in report.CcdResults)
            LegendItem($"●  CCD {ccd.CcdId}", ColorsByCcd[ccd.CcdId]);
        LegendItem("○  " + _l["sweet_limited"], Brushes.Chocolate);
        if (report.CcdResults.Any(c => AllPoints(c).Any(p => p.IsSaturated)))
            LegendItem("◇  " + _l["sweet_saturated"], SaturationBrush);
        LegendItem("│ " + _l["sweet_selected"], SelectionBrush);
        LegendItem("┊ " + _l.Format("sweet_knee", decision.DefaultFmaxMhz), Brushes.SlateBlue);
        var notes = new List<string>();
        if (report.ProbeOffset.HasValue && !report.UsesProbe)
            notes.Add(_l["probe_fallback"]);
        if (report.NoDistinctKnee)
            notes.Add(_l["sweet_linear"]);
        else if (report.CcdResults.Any(c => c.NoDistinctKnee))
            notes.Add(_l["sweet_partial"]);
        if (report.StopReason is not null)
            notes.Add(_l["sweet_floor"]);
        if (report.CcdResults.Any(c => AllPoints(c).Any(p => p.EffectiveFrequencyMhz is null)))
            notes.Add(_l["sweet_missing"]);
        if (report.Recommendations.Any(r => r.VoltageReductionMv is null))
            notes.Add(_l["sweet_no_baseline"]);
        Note.Text = string.Join(" ", notes);
        Note.Visibility = notes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var preset in report.Recommendations)
            AddPreset(preset);
        SelectFrequency(decision.DefaultFmaxMhz, SweetSpotPreset.Balanced);
    }

    private static IEnumerable<SweetSpotPoint> AllPoints(CcdSweetSpotResult ccd) =>
        ccd.ProbePoints is null ? ccd.Points : ccd.Points.Concat(ccd.ProbePoints);

    private void PassLegendItem(string text, bool baseline)
    {
        var line = new Line { X2 = 32, Y1 = 6, Y2 = 6, Height = 12, VerticalAlignment = VerticalAlignment.Center,
            Stroke = baseline ? Brushes.LightSlateGray : Brushes.DarkSlateBlue, StrokeThickness = 2 };
        if (baseline)
            line.StrokeDashArray = new DoubleCollection { 4, 3 };
        PassLegend.Children.Add(line);
        PassLegend.Children.Add(new TextBlock { Text = text, Margin = new Thickness(6, 0, 22, 0) });
    }

    private void LegendItem(string text, Brush color) => Legend.Children.Add(
        new TextBlock { Text = text, Foreground = color, Margin = new Thickness(0, 0, 18, 0) });

    private void AddPreset(SweetSpotRecommendation preset)
    {
        string label = _l[preset.Preset switch
        {
            SweetSpotPreset.Quiet => "sweet_quiet",
            SweetSpotPreset.Performance => "sweet_performance",
            _ => "sweet_balanced"
        }];
        var body = new StackPanel();
        void Row(string key, string value)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var number = new TextBlock { Text = value, Margin = new Thickness(6, 0, 0, 0), FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(number, Dock.Right);
            row.Children.Add(number);
            row.Children.Add(new TextBlock { Text = _l[key], Foreground = Brushes.SlateGray, TextWrapping = TextWrapping.Wrap });
            if (key == "sweet_cost")
                row.ToolTip = _l["sweet_cost_hint"];
            body.Children.Add(row);
        }
        body.Children.Add(new TextBlock { Text = $"{label}   ·   CCD {preset.LimitingCcdId}", FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = $"{preset.FmaxMhz} MHz", FontSize = 20,
            FontWeight = FontWeights.Bold, Margin = new Thickness(0, 3, 0, 3) });
        var metrics = FormatMetrics(preset);
        Row("sweet_freq", metrics.Frequency);
        Row("sweet_voltage", metrics.Voltage);
        Row("sweet_power", metrics.Power);
        Row("sweet_cost", FormatCost(preset.MarginalPowerCost));
        var button = new Button
        {
            Content = body, Tag = preset, Height = double.NaN,
            Template = (ControlTemplate)FindResource("PresetTemplate"),
            Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(3, 0, 3, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{label} {preset.FmaxMhz} MHz");
        button.Click += (_, _) => SelectFrequency(preset.FmaxMhz, preset.Preset);
        Presets.Children.Add(button);
    }

    private static (string Frequency, string Voltage, string Power) FormatMetrics(SweetSpotRecommendation r) =>
        ($"{r.FrequencyReductionMhz} MHz · {r.FrequencyReductionPercent:F1}%",
            r.VoltageReductionMv is double mv ? $"{mv:F1} mV" : "—",
            r.DynamicPowerReductionPercent is double power ? $"{power:F1}%" : "—");

    private string FormatCost(double? cost, bool includeGrade = false)
    {
        if (cost is not double value)
            return "—";
        string number = $"{value:F1}×";
        if (!includeGrade)
            return number;
        string grade = value switch
        {
            <= SweetSpotPolicy.EfficientMarginalCost => "sweet_efficient",
            <= SweetSpotPolicy.HighMarginalCost => "sweet_cost_balanced",
            _ => "sweet_high_cost"
        };
        return _l.Format("sweet_cost_grade", number, _l[grade]);
    }

    private void SelectFrequency(int mhz, SweetSpotPreset? preset = null)
    {
        SelectedFmaxMhz = mhz;
        Current.Text = $"{mhz} MHz";
        Down.IsEnabled = mhz > _min;
        Up.IsEnabled = mhz < _max;
        _basis = preset ?? _basis;
        var preview = SweetSpotPolicy.Preview(_decision.Report, _basis, mhz);
        Accept.IsEnabled = preview is not null && mhz % 25 == 0;
        if (preview is null)
        {
            Metrics.Text = "—";
            Warning.Text = _l["sweet_invalid"];
        }
        else
        {
            var metrics = FormatMetrics(preview);
            Metrics.Text = _l.Format("sweet_preview", preview.LimitingCcdId,
                metrics.Frequency, metrics.Voltage, metrics.Power, FormatCost(preview.MarginalPowerCost, true));
            Warning.Text = _decision.Report.CcdResults.Any(c =>
                _decision.Report.ActivePoints(c).Any(p => p.ActualFmaxMhz == mhz && p.IsSaturated)) ? _l["sweet_plateau"] : "";
        }
        foreach (Button button in Presets.Children)
        {
            bool active = ((SweetSpotRecommendation)button.Tag).Preset == preset;
            button.Background = active ? Brushes.AliceBlue : Brushes.White;
            button.BorderBrush = active ? Brushes.RoyalBlue : Brushes.LightSteelBlue;
            button.Foreground = active ? Brushes.MediumBlue : (Brush)FindResource("TextBrush");
        }
        DrawPlot();
    }

    private void Lower(object sender, RoutedEventArgs e) => SelectFrequency(SelectedFmaxMhz - 25);
    private void Raise(object sender, RoutedEventArgs e) => SelectFrequency(SelectedFmaxMhz + 25);
    private void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Plot_SizeChanged(object sender, SizeChangedEventArgs e) => DrawPlot();

    private void DrawPlot()
    {
        if (Plot.ActualWidth < 150 || SelectedFmaxMhz == 0)
            return;
        Plot.Children.Clear();
        var curves = _decision.Report.CcdResults;
        var points = curves.SelectMany(AllPoints).ToArray();
        double left = 66, right = Plot.ActualWidth - 35, top = 14, bottom = Plot.ActualHeight - 30;
        int low = points.Min(p => p.ActualFmaxMhz), high = points.Max(p => p.ActualFmaxMhz);
        double minV = Math.Floor(points.Min(p => p.VoltageMicrovolts) / 50000) * 50000;
        double maxV = Math.Max(minV + 50000, Math.Ceiling(points.Max(p => p.VoltageMicrovolts) / 50000) * 50000);
        double X(double f) => left + (right - left) * (f - low) / (high - low);
        double Y(double v) => bottom - (bottom - top) * (v - minV) / (maxV - minV);
        void Put(UIElement item, double x, double y)
        {
            Canvas.SetLeft(item, x);
            Canvas.SetTop(item, y);
            Plot.Children.Add(item);
        }
        void Label(string value, double x, double y) => Put(new TextBlock
        {
            Text = value, FontSize = 11, Foreground = Brushes.SlateGray,
            Width = 68, TextAlignment = TextAlignment.Center
        }, x - 34, y);
        for (int i = 0; i <= 4; i++)
        {
            double v = minV + (maxV - minV) * i / 4;
            Plot.Children.Add(new Line { X1 = left, X2 = right, Y1 = Y(v), Y2 = Y(v), Stroke = Brushes.AliceBlue });
            Label($"{v / 1e6:F3} V", 30, Y(v) - 8);
            int f = i == 4 ? high : low + (int)Math.Round((high - low) * i / 100d) * 25;
            Label($"{f} MHz", X(f), bottom + 9);
        }
        if (SelectedFmaxMhz != _decision.DefaultFmaxMhz)
            Plot.Children.Add(new Line
            {
                X1 = X(_decision.DefaultFmaxMhz), X2 = X(_decision.DefaultFmaxMhz), Y1 = top, Y2 = bottom,
                Stroke = Brushes.SlateBlue, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 4, 3 }
            });
        Plot.Children.Add(new Line
        {
            X1 = X(SelectedFmaxMhz), X2 = X(SelectedFmaxMhz), Y1 = top, Y2 = bottom,
            Stroke = SelectionBrush, StrokeThickness = 2
        });
        foreach (var ccd in curves)
            DrawCurve(ccd, ccd.Points, 0, ccd.ProbePoints is not null);
        foreach (var ccd in curves)
            if (ccd.ProbePoints is { } probe && _decision.Report.ProbeOffset is int offset)
                DrawCurve(ccd, probe, offset, false);

        void DrawCurve(CcdSweetSpotResult ccd, IReadOnlyList<SweetSpotPoint> samples, int co, bool background)
        {
            var color = ColorsByCcd[ccd.CcdId];
            var line = new Polyline { Stroke = color, StrokeThickness = 2 };
            if (background)
            {
                line.Opacity = 0.42;
                line.StrokeDashArray = new DoubleCollection { 4, 3 };
            }
            Plot.Children.Add(line);
            foreach (var point in samples)
            {
                double x = X(point.ActualFmaxMhz), y = Y(point.VoltageMicrovolts);
                if (!point.IsLimited)
                    line.Points.Add(new Point(x, y));
                bool active = _decision.Report.UsesProbe == (co != 0);
                bool selected = active && point.ActualFmaxMhz == SelectedFmaxMhz;
                if (background && !point.IsLimited && !point.IsSaturated && !selected)
                    continue;
                double radius = point.IsLimited || selected ? 5 : 3;
                Shape dot = point.IsSaturated
                    ? new Rectangle { RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new RotateTransform(45) }
                    : new Ellipse();
                dot.Width = dot.Height = radius * 2;
                dot.StrokeThickness = 2;
                dot.Fill = point.IsLimited || point.IsSaturated || selected ? Brushes.White : color;
                dot.Stroke = point.IsLimited ? Brushes.DarkOrange : point.IsSaturated ? SaturationBrush : color;
                if (background && !selected)
                    dot.Opacity = 0.65;
                dot.ToolTip = $"CCD {ccd.CcdId} · CO {co} · {point.ActualFmaxMhz} MHz · {point.VoltageMicrovolts / 1000:F1} mV";
                Put(dot, x - radius, y - radius);
            }
        }
    }

    internal static SweetSpotWindow Example(Localizer l, bool linear)
    {
        var engine = new CalculationEngine();
        var step = engine.Start(new("preview", CalculationMode.Alignment,
            new("Ryzen 9 9950X3D", 2, 2, 2, [new(0, 0, [0], 1, true, false), new(1, 1, [1], 1, false, false)]),
            new(new Dictionary<int, int> { [0] = 0, [1] = 0 }, 5725),
            new(-40, 3000, 500, 100, 200, 3, 10000, false, true), EnableFmaxSweetSpotSweep: true,
            EnableSweetSpotUndervoltProbe: !linear));
        while (step.Decision is MeasureVoltageWindowDecision m)
        {
            int f = m.FmaxMhz!.Value, core = m.PhysicalCoreId;
            int uv = 920000 + 35000 * core + (linear ? 12 * (f - 4000) :
                100 * (f - 4000) + 180 * Math.Max(0, f - 4525) +
                140 * Math.Max(0, f - 5025 + 100 * core) + 190 * Math.Max(0, f - 5425));
            if (m.Progress.CurrentOffset < 0)
                uv = Math.Max(886000 + core * 35000, uv - 75000);
            step = engine.Advance(step.State, new VoltageWindowEvidence(m.Token, m.Offsets, f, core, core,
                Enumerable.Range(0, m.SampleCount).Select(i => new RawVoltageSample(
                    (m.Sequence * 10 + i) * 100_000_000L, uv)).ToArray(),
                !linear && core == 0 && f == 5625 ? 4900 : !linear && core == 1 ? Math.Min(f, 5525) : f));
        }
        var window = new SweetSpotWindow((AwaitSweetSpotDecision)step.Decision, l);
        if (!linear)
            window.SelectFrequency(window.SelectedFmaxMhz + 25);
        return window;
    }
}
