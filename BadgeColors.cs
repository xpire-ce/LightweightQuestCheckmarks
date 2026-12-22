using BepInEx.Configuration;
using UnityEngine;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private (Color FoundInRaid, Color Ordinary) _activeBadgeColors;
    private (Color FoundInRaid, Color Ordinary) _futureBadgeColors;
    private (Color FoundInRaid, Color Ordinary) _hideoutBadgeColors;
    private (Color FoundInRaid, Color Ordinary) _mainBadgeColors;
    private (string Active, string Upcoming, string Main) _questHeadingColors;
    private Color? _nonQuestTint;

    private void BindBadgeColors()
    {
        var main = Config.Bind<Color>("Checkmark colors", "Main tasks", new Color32(93, 245, 132, 255),
            new ConfigDescription("Color for main task headings and checkmarks when shown separately.",
                tags: new object[] { new ConfigurationManagerAttributes { Order = 6 } }));

        var active = Config.Bind<Color>("Checkmark colors", "Active quests", new Color32(255, 184, 64, 255),
            new ConfigDescription("Color for active quests. Ordinary items use a darker, muted shade.",
                tags: new object[] { new ConfigurationManagerAttributes { Order = 5 } }));

        var future = Config.Bind<Color>("Checkmark colors", "Upcoming quests", new Color32(255, 43, 215, 255),
            new ConfigDescription("Color for upcoming quests. Ordinary items use a darker, muted shade.",
                tags: new object[] { new ConfigurationManagerAttributes { Order = 4 } }));

        var hideout = Config.Bind<Color>("Checkmark colors", "Hideout", new Color32(89, 223, 255, 255),
            new ConfigDescription("Color for hideout requirements. Ordinary items use a darker, muted shade.",
                tags: new object[] { new ConfigurationManagerAttributes { Order = 3 } }));

        var overrideNonQuest = Config.Bind("Checkmark colors", "Override non-quest tint", false,
            new ConfigDescription("Use the chosen tint for the Barter and Craft fallback badge.",
                tags: new object[] { new ConfigurationManagerAttributes { Order = 2 } }));

        var nonQuest = Config.Bind<Color>("Checkmark colors", "Non-quest tint", new Color32(197, 201, 205, 255),
            new ConfigDescription("Tint for the Barter and Craft fallback badge when the override is enabled.",
                tags: new object[] { new ConfigurationManagerAttributes { Order = 1 } }));

        void UpdateColors()
        {
            _mainBadgeColors = MakeBadgeColors(main.Value);
            _activeBadgeColors = MakeBadgeColors(active.Value);
            _futureBadgeColors = MakeBadgeColors(future.Value);
            _hideoutBadgeColors = MakeBadgeColors(hideout.Value);
            _nonQuestTint = overrideNonQuest.Value ? nonQuest.Value : null;
            _questHeadingColors = ("#" + ColorUtility.ToHtmlStringRGB(active.Value),
                "#" + ColorUtility.ToHtmlStringRGB(future.Value), "#" + ColorUtility.ToHtmlStringRGB(main.Value));

            foreach (var entry in _views)
            {
                var binding = entry.Value;
                if (!binding.Decorated || entry.Key == null || entry.Key._questIconImage == null)
                {
                    continue;
                }

                var priority = ResolveBadge(binding.Index, binding.Item, binding.Home);
                if (priority != ProfileIndex.BadgeCategory.None)
                {
                    entry.Key._questIconImage.color = BadgeColor(priority,
                        binding.Item.MarkedAsSpawnedInSession, binding.OriginalColor);
                }
            }
        }

        UpdateColors();
        main.SettingChanged += (_, _) => UpdateColors();
        active.SettingChanged += (_, _) => UpdateColors();
        future.SettingChanged += (_, _) => UpdateColors();
        hideout.SettingChanged += (_, _) => UpdateColors();
        overrideNonQuest.SettingChanged += (_, _) => UpdateColors();
        nonQuest.SettingChanged += (_, _) => UpdateColors();
    }

    private static (Color FoundInRaid, Color Ordinary) MakeBadgeColors(Color color)
    {
        var gray = color.grayscale;
        var muted = Color.Lerp(color, new Color(gray, gray, gray, color.a), 0.35f);
        var ordinary = new Color(muted.r * 0.55f, muted.g * 0.55f, muted.b * 0.55f, color.a);
        return (color, ordinary);
    }

    private Color BadgeColor(ProfileIndex.BadgeCategory priority, bool foundInRaid, Color originalColor)
    {
        var colors = priority switch
        {
            ProfileIndex.BadgeCategory.Uses => MakeBadgeColors(_nonQuestTint ?? originalColor),
            ProfileIndex.BadgeCategory.Main => _mainBadgeColors,
            ProfileIndex.BadgeCategory.Active => _activeBadgeColors,
            ProfileIndex.BadgeCategory.Hideout => _hideoutBadgeColors,
            _ => _futureBadgeColors
        };

        return foundInRaid ? colors.FoundInRaid : colors.Ordinary;
    }
}
