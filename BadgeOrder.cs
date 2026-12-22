using BepInEx.Configuration;
using UnityEngine;
using static LightweightQuestCheckmarks.ProfileIndex.BadgeCategory;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private readonly ProfileIndex.BadgeCategory[] _badgeByCategory = new ProfileIndex.BadgeCategory[16];
    private ConfigEntry<bool> _mergeMainTasks;
    private bool _refreshAllBadges;

    private void BindBadgeOrder()
    {
        _mergeMainTasks = Config.Bind("Checkmarks", "Merge main tasks with regular tasks", false,
            "Use the regular Active and Upcoming colors and lists for main tasks. Chapter names are always shown.");
        _mergeMainTasks.SettingChanged += (_, _) => _refreshAllBadges = true;

        var order = Config.Bind("Checkmarks", "Badge priority", BadgeOrder.Choices[0], new ConfigDescription(
            "Move categories up or down. The first matching category supplies the badge color.",
            new BadgeOrderValues(), tags: new object[]
            {
                new ConfigurationManagerAttributes { CustomDrawer = DrawBadgeOrder }
            }));

        var showFuture = _futureQuestLimit.Value > 0;
        BadgeOrder.Fill(_badgeByCategory, order.Value, showFuture, _showAvailableQuests.Value);

        order.SettingChanged += (_, _) =>
        {
            BadgeOrder.Fill(_badgeByCategory, order.Value, showFuture, _showAvailableQuests.Value);
            _refreshAllBadges = true;
        };

        _showAvailableQuests.SettingChanged += (_, _) =>
        {
            BadgeOrder.Fill(_badgeByCategory, order.Value, showFuture, _showAvailableQuests.Value);
            _refreshAllBadges = true;
        };

        _futureQuestLimit.SettingChanged += (_, _) =>
        {
            var enabled = _futureQuestLimit.Value > 0;
            if (showFuture != enabled)
            {
                showFuture = enabled;
                BadgeOrder.Fill(_badgeByCategory, order.Value, showFuture, _showAvailableQuests.Value);
                _refreshAllBadges = true;
            }
        };
    }

    private static void DrawBadgeOrder(ConfigEntryBase entry)
    {
        var order = (ConfigEntry<string>)entry;
        var rows = BadgeOrder.GetRows(order.Value);
        var from = -1;
        var to = -1;
        GUILayout.BeginVertical();
        for (var i = 0; i < rows.Length; i++)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{i + 1}. {rows[i]}");
            GUILayout.FlexibleSpace();
            if (DrawMoveButton("↑", "Move up", i > 0))
            {
                from = i;
                to = i - 1;
            }

            if (DrawMoveButton("↓", "Move down", i < rows.Length - 1))
            {
                from = i;
                to = i + 1;
            }

            GUILayout.EndHorizontal();
        }
        GUILayout.EndVertical();

        if (from >= 0)
        {
            order.Value = BadgeOrder.Move(rows, from, to);
        }
    }

    private static bool DrawMoveButton(string arrow, string hint, bool canMove)
    {
        if (!canMove)
        {
            GUILayout.Space(26);
            return false;
        }

        return GUILayout.Button(new GUIContent(arrow, hint), GUILayout.Width(26));
    }
}

internal sealed class BadgeOrderValues : AcceptableValueList<string>
{
    public BadgeOrderValues() : base(BadgeOrder.Choices)
    {
    }

    public override object Clamp(object value)
    {
        return base.Clamp(value is string order ? order.Replace("Future", "Upcoming") : value);
    }
}

internal static class BadgeOrder
{
    public static readonly string[] Choices =
    {
        "Active > Upcoming > Hideout",
        "Active > Hideout > Upcoming",
        "Upcoming > Active > Hideout",
        "Upcoming > Hideout > Active",
        "Hideout > Active > Upcoming",
        "Hideout > Upcoming > Active"
    };

    public static string[] GetRows(string order)
    {
        return order.Split(new[] { " > " }, System.StringSplitOptions.None);
    }

    public static string Move(string[] rows, int from, int to)
    {
        (rows[from], rows[to]) = (rows[to], rows[from]);
        return string.Join(" > ", rows);
    }

    public static void Fill(ProfileIndex.BadgeCategory[] badges, string order, bool showFuture, bool showAvailable)
    {
        var (first, second, third) = order switch
        {
            "Active > Hideout > Upcoming" => (Active, Hideout, Future),
            "Upcoming > Active > Hideout" => (Future, Active, Hideout),
            "Upcoming > Hideout > Active" => (Future, Hideout, Active),
            "Hideout > Active > Upcoming" => (Hideout, Active, Future),
            "Hideout > Upcoming > Active" => (Hideout, Future, Active),
            _ => (Active, Future, Hideout)
        };

        for (var i = 0; i < badges.Length; i++)
        {
            var eligible = (ProfileIndex.BadgeCategory)i;
            if (!showFuture)
            {
                eligible &= ~Future;
            }

            if (showAvailable && (eligible & Available) != 0)
            {
                eligible |= Future;
            }

            badges[i] = (eligible & first) != 0 ? first :
                (eligible & second) != 0 ? second :
                (eligible & third) != 0 ? third : None;
        }
    }
}
