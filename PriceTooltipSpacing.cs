using System;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private const string PriceModId = "com.dark.spt.showmethemoney";
    private bool _priceSpacingEnabled;
    private SimpleTooltip _priceSpacingTooltip;
    private string _priceSpacingText;

    private void BindPriceTooltipSpacing()
    {
        if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(PriceModId, out var plugin) || plugin.Instance == null)
        {
            return;
        }

        var show = AccessTools.Method(typeof(SimpleTooltip), nameof(SimpleTooltip.Show),
            new[] { typeof(string), typeof(Il2CppSystem.Nullable<Vector2>), typeof(float),
                typeof(Il2CppSystem.Nullable<float>), typeof(bool) });
        if (show == null)
        {
            return;
        }

        try
        {
            var prefix = new HarmonyMethod(typeof(Plugin), nameof(SpaceAppendedPrice))
            {
                priority = Priority.Last,
                after = new[] { PriceModId }
            };
            _harmony.Patch(show, prefix: prefix);
            _priceSpacingEnabled = true;
        }
        catch (Exception error)
        {
            Log.LogDebug($"Could not enable spacing for Show Me The Money. {error.GetBaseException().Message}");
        }
    }

    private void ShowCheckmarkTooltip(SimpleTooltip tooltip, string text, float? width)
    {
        if (!_priceSpacingEnabled)
        {
            tooltip.Show(text, null, 0f, width);
            return;
        }

        var previousTooltip = _priceSpacingTooltip;
        var previousText = _priceSpacingText;
        _priceSpacingTooltip = tooltip;
        _priceSpacingText = text;
        try
        {
            tooltip.Show(text, null, 0f, width);
        }
        finally
        {
            _priceSpacingTooltip = previousTooltip;
            _priceSpacingText = previousText;
        }
    }

    private static void SpaceAppendedPrice(SimpleTooltip __instance, ref string __0)
    {
        var plugin = _plugin;
        if (plugin?._priceSpacingText != null && ReferenceEquals(__instance, plugin._priceSpacingTooltip))
        {
            __0 = PriceTooltipSpacing.AddGap(plugin._priceSpacingText, __0);
        }
    }
}

internal static class PriceTooltipSpacing
{
    public static string AddGap(string questText, string text)
    {
        var boundary = questText.Length;
        if (text == null || text.Length <= boundary || !text.StartsWith(questText, StringComparison.Ordinal))
        {
            return text;
        }

        // The price block can open with styling tags before its line break.
        var lineBreak = boundary;
        var breakLength = GetBreakLength(text.AsSpan(lineBreak));
        while (breakLength == 0 && lineBreak < text.Length && text[lineBreak] == '<')
        {
            var end = text.IndexOf('>', lineBreak + 1);
            if (end < 0)
            {
                return text;
            }

            lineBreak = end + 1;
            breakLength = GetBreakLength(text.AsSpan(lineBreak));
        }

        if (breakLength == 0)
        {
            return text;
        }

        var rest = text.AsSpan(lineBreak + breakLength);
        if (rest.IsEmpty || GetBreakLength(rest) > 0)
        {
            return text;
        }

        // Preserve the appended suffix so the price mod can still replace it.
        var gap = text[lineBreak] == '<' ? "<br>" : "\n";
        return text.Insert(boundary, gap);
    }

    private static int GetBreakLength(ReadOnlySpan<char> text)
    {
        if (text.StartsWith("<br>".AsSpan(), StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }

        if (text.StartsWith("\r\n".AsSpan(), StringComparison.Ordinal))
        {
            return 2;
        }

        return !text.IsEmpty && text[0] is '\r' or '\n' ? 1 : 0;
    }
}
