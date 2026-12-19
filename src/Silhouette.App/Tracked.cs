using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Silhouette.App;

// small caps headers with wide letter spacing. wpf doesnt do that either, so its a char at
// a time like pigpen
public sealed class Tracked : FrameworkElement
{
    const FrameworkPropertyMetadataOptions Both = FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(Tracked), new FrameworkPropertyMetadata("", Both));
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double), typeof(Tracked), new FrameworkPropertyMetadata(1.8, Both));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double Gap { get => (double)GetValue(GapProperty); set => SetValue(GapProperty, value); }

    List<FormattedText> Letters()
    {
        var face = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, TextElement.GetFontWeight(this), FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return (Text ?? "").Select(c => new FormattedText(c.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face,
            TextElement.GetFontSize(this), TextElement.GetForeground(this), dpi)).ToList();
    }

    protected override Size MeasureOverride(Size room)
    {
        var letters = Letters();
        if (letters.Count == 0) return new Size(0, 0);
        return new Size(letters.Sum(l => l.WidthIncludingTrailingWhitespace) + Gap * (letters.Count - 1), letters.Max(l => l.Height));
    }

    protected override void OnRender(DrawingContext dc)
    {
        double x = 0;
        foreach (var l in Letters())
        {
            dc.DrawText(l, new Point(x, 0));
            x += l.WidthIncludingTrailingWhitespace + Gap;
        }
    }

    // the colour and font come from the parent
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == TextElement.ForegroundProperty) InvalidateVisual();
        else if (e.Property == TextElement.FontSizeProperty || e.Property == TextElement.FontWeightProperty) InvalidateMeasure();
    }
}
