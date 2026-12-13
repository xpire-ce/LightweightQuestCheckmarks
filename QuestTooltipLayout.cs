using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using TMPro;

namespace LightweightQuestCheckmarks;

internal sealed class QuestTooltipLayout
{
    private const float WidthCap = 420f;
    private const float HorizontalPadding = 24f;

    private readonly TMP_Text _label;
    private readonly float _defaultWidth;
    private readonly float _widthCap;
    private float _titleWidth;
    private List<(int Start, int End, string Name)> _sources;

    public QuestTooltipLayout(TMP_Text label, float defaultWidth, float screenWidth)
    {
        _label = label;
        _defaultWidth = defaultWidth;
        _widthCap = Math.Min(WidthCap, screenWidth);
    }

    public float? Width
    {
        get
        {
            if (_titleWidth == 0)
            {
                return null;
            }

            var width = Math.Min(_widthCap, Math.Max(_defaultWidth, _titleWidth));
            return width != _defaultWidth ? width : null;
        }
    }

    public void AppendTitle(StringBuilder text, string title, string prestige)
    {
        title = (title ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        var inlinePrestige = prestige.StartsWith("\n", StringComparison.Ordinal) ? "" : prestige;
        var available = _widthCap - HorizontalPadding;
        var width = Measure(title, inlinePrestige);
        if (width > available)
        {
            var prefixEnd = title.StartsWith("[", StringComparison.Ordinal) ? title.IndexOf(']') : -1;
            if (prefixEnd > 1 && prefixEnd < title.Length - 1 &&
                !string.IsNullOrWhiteSpace(title.Substring(prefixEnd + 1)))
            {
                var mainTitle = title.Substring(prefixEnd + 1).TrimStart();
                title = "[…] " + mainTitle;
                width = Measure(title, inlinePrestige);
                if (width > available)
                {
                    title = mainTitle;
                    width = Measure(title, inlinePrestige);
                }
            }

            if (width > available)
            {
                title = Shorten(title, inlinePrestige, available);
                width = Measure(title, inlinePrestige);
            }
        }

        _titleWidth = Math.Max(_titleWidth, width + HorizontalPadding);
        text.Append("<nobr><color=#FFFFFF><b>").Append(title).Append("</b></color>")
            .Append(inlinePrestige).Append("</nobr>");

        if (inlinePrestige.Length == 0)
        {
            text.Append(prestige);
        }
    }

    public void QueueSource(int start, int end, string source)
    {
        (_sources ??= new()).Add((start, end, source));
    }

    public void InsertSources(StringBuilder text, (string Start, string End) detail)
    {
        if (_sources == null)
        {
            return;
        }

        var width = (Width ?? _defaultWidth) - HorizontalPadding;
        var separateLine = detail.Start.StartsWith("\n", StringComparison.Ordinal);
        Func<string, float> measure = Measure;
        for (var i = _sources.Count - 1; i >= 0; i--)
        {
            var source = _sources[i];
            var row = separateLine ? "  " : text.ToString(source.Start, source.End - source.Start) + detail.Start;
            var available = width - Measure(row + detail.End);
            var name = FitSource(source.Name, available, measure);
            if (name.Length > 0)
            {
                text.Insert(source.End, detail.Start + "<nobr><color=#71DFC0>" + name +
                    "</color>" + detail.End + "</nobr>");
            }
        }
    }

    private static string FitSource(string name, float available, Func<string, float> measure)
    {
        if (available <= 0)
        {
            return string.Empty;
        }

        if (measure(name) <= available)
        {
            return name;
        }

        var shortened = Shorten(name, available, measure);
        if (shortened == "…")
        {
            return string.Empty;
        }

        var end = shortened.Length - 1;
        if (!char.IsWhiteSpace(name[end]))
        {
            var wordBoundary = shortened.LastIndexOf(' ');
            if (wordBoundary > 0)
            {
                shortened = shortened.Substring(0, wordBoundary).TrimEnd() + "…";
            }
        }

        var prefix = shortened.Substring(0, shortened.Length - 1).TrimEnd(' ', '-', '–', '—', ':');
        return prefix.Length > 0 ? prefix + "…" : string.Empty;
    }

    private float Measure(string title, string prestige)
    {
        return Measure("<b>" + title + "</b>" + prestige);
    }

    private string Shorten(string title, string prestige, float available)
    {
        return Shorten(title, available, candidate => Measure(candidate, prestige));
    }

    private float Measure(string text)
    {
        return _label.GetPreferredValues(text, float.PositiveInfinity, float.PositiveInfinity).x;
    }

    private static string Shorten(string title, float available, Func<string, float> measure)
    {
        var breaks = StringInfo.ParseCombiningCharacters(title);
        var first = 0;
        var last = breaks.Length - 1;
        var best = "…";
        while (first <= last)
        {
            var middle = first + (last - first) / 2;
            var candidate = title.Substring(0, breaks[middle]).TrimEnd() + "…";
            if (measure(candidate) <= available)
            {
                best = candidate;
                first = middle + 1;
            }
            else
            {
                last = middle - 1;
            }
        }

        return best;
    }
}
