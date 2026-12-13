using BepInEx.Configuration;
using static LightweightQuestCheckmarks.ProfileIndex.BadgeCategory;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private readonly ProfileIndex.BadgeCategory[] _badgeByCategory = new ProfileIndex.BadgeCategory[16];
    private bool _refreshAllBadges;

    private void BindBadgeOrder()
    {
        var order = Config.Bind("Checkmarks", "Badge priority", BadgeOrder.Choices[0], new ConfigDescription(
            "Choose the badge color when an item has multiple uses. Upcoming covers available and locked quests.",
            new BadgeOrderValues()));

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
