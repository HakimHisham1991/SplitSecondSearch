using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SplitSecondSearch;

public sealed class HighlightText : TextBlock
{
    public static readonly DependencyProperty SourceTextProperty = DependencyProperty.Register(
        nameof(SourceText), typeof(string), typeof(HighlightText),
        new PropertyMetadata("", (d, _) => ((HighlightText)d).Rebuild()));

    public static readonly DependencyProperty StartProperty = DependencyProperty.Register(
        nameof(Start), typeof(int), typeof(HighlightText),
        new PropertyMetadata(-1, (d, _) => ((HighlightText)d).Rebuild()));

    public static readonly DependencyProperty LengthProperty = DependencyProperty.Register(
        nameof(Length), typeof(int), typeof(HighlightText),
        new PropertyMetadata(0, (d, _) => ((HighlightText)d).Rebuild()));

    static readonly Brush Mark = Freeze(Color.FromRgb(255, 236, 153));

    public string SourceText
    {
        get => (string)GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    public int Start
    {
        get => (int)GetValue(StartProperty);
        set => SetValue(StartProperty, value);
    }

    public int Length
    {
        get => (int)GetValue(LengthProperty);
        set => SetValue(LengthProperty, value);
    }

    static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    void Rebuild()
    {
        Inlines.Clear();
        var text = SourceText ?? "";
        var start = Start;
        var length = Length;
        if (start < 0 || length <= 0 || start >= text.Length)
        {
            Inlines.Add(new Run(text));
            return;
        }

        var end = Math.Min(text.Length, start + length);
        if (start > 0)
            Inlines.Add(new Run(text[..start]));
        Inlines.Add(new Run(text[start..end]) { FontWeight = FontWeights.Bold, Background = Mark });
        if (end < text.Length)
            Inlines.Add(new Run(text[end..]));
    }
}
