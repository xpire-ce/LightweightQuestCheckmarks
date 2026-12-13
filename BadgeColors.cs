using BepInEx.Configuration;
using UnityEngine;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private (Color FoundInRaid, Color Ordinary) _activeBadgeColors;
    private (Color FoundInRaid, Color Ordinary) _futureBadgeColors;
    private (Color FoundInRaid, Color Ordinary) _hideoutBadgeColors;

    private void BindBadgeColors()
    {
        var active = Config.Bind<Color>("Checkmark colors", "Active quests", new Color32(255, 184, 64, 255),
            "Color for active quests. Ordinary items use a darker, muted shade.");

        var future = Config.Bind<Color>("Checkmark colors", "Upcoming quests", new Color32(255, 43, 215, 255),
            "Color for upcoming quests. Ordinary items use a darker, muted shade.");

        var hideout = Config.Bind<Color>("Checkmark colors", "Hideout", new Color32(89, 223, 255, 255),
            "Color for hideout requirements. Ordinary items use a darker, muted shade.");

        void UpdateColors()
        {
            _activeBadgeColors = MakeBadgeColors(active.Value);
            _futureBadgeColors = MakeBadgeColors(future.Value);
            _hideoutBadgeColors = MakeBadgeColors(hideout.Value);

            foreach (var entry in _views)
            {
                var binding = entry.Value;
                if (!binding.Decorated || entry.Key == null || Icon(entry.Key) == null)
                {
                    continue;
                }

                var priority = _badgeByCategory[(int)binding.Index.GetBadgeCategories(binding.Item, binding.Home)];
                if (priority != ProfileIndex.BadgeCategory.None)
                {
                    Icon(entry.Key).color = BadgeColor(priority, binding.Item.MarkedAsSpawnedInSession);
                }
            }
        }

        UpdateColors();
        active.SettingChanged += (_, _) => UpdateColors();
        future.SettingChanged += (_, _) => UpdateColors();
        hideout.SettingChanged += (_, _) => UpdateColors();
    }

    private static (Color FoundInRaid, Color Ordinary) MakeBadgeColors(Color color)
    {
        var gray = color.grayscale;
        var muted = Color.Lerp(color, new Color(gray, gray, gray, color.a), 0.35f);
        var ordinary = new Color(muted.r * 0.55f, muted.g * 0.55f, muted.b * 0.55f, color.a);
        return (color, ordinary);
    }

    private Color BadgeColor(ProfileIndex.BadgeCategory priority, bool foundInRaid)
    {
        var colors = priority switch
        {
            ProfileIndex.BadgeCategory.Active => _activeBadgeColors,
            ProfileIndex.BadgeCategory.Hideout => _hideoutBadgeColors,
            _ => _futureBadgeColors
        };

        return foundInRaid ? colors.FoundInRaid : colors.Ordinary;
    }
}
