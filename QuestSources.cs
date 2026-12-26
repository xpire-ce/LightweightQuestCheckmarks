using System;
using System.ComponentModel;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace LightweightQuestCheckmarks;

public sealed partial class Plugin
{
    private const string ModSourceId = "com.hj.modsource";
    private const string ConfigurationManagerId = "com.bepis.bepinex.configurationmanager";
    private const string ModSourceName = "Hj's Mod Source";
    private const string ColoredModSourceName = "<color=#71DFC0>" + ModSourceName + "</color>";
    private ConfigEntry<bool> _showQuestSources;
    private Func<string, string> _questSource;
    private Func<string, string> _barterSource;

    private void BindQuestSources()
    {
        var status = "Mod Source is not installed";
        if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(ModSourceId, out var mod) && mod.Instance != null)
        {
            status = "Unsupported Mod Source version";
            var assembly = mod.Instance.GetType().Assembly;
            _questSource = TryBindSourceLookup(assembly, "LookupQuest");
            _barterSource = TryBindSourceLookup(assembly, "LookupAssort");
        }

        var requirement = "Requires " + (TryColorQuestSourceHelp() ? ColoredModSourceName : ModSourceName) + ".";
        var available = _questSource != null || _barterSource != null;
        var description = available
            ? "Show the source mod on quest and barter rows when attribution is available. " + requirement
            : status + ". " + requirement;
        var label = new DisplayNameAttribute("Show mod sources (" + ModSourceName + " support)");

        var drawer = new ConfigurationManagerAttributes();
        if (!available)
        {
            drawer.CustomDrawer = _ =>
            {
                var enabled = GUI.enabled;
                GUI.enabled = false;
                try
                {
                    GUILayout.Toggle(false, status);
                }
                finally
                {
                    GUI.enabled = enabled;
                }
            };
        }

        _showQuestSources = Config.Bind("Tooltip", "Show quest sources", false,
            new ConfigDescription(description, tags: new object[] { label, drawer }));
    }

    private bool TryColorQuestSourceHelp()
    {
        if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(ConfigurationManagerId, out var manager) || manager.Instance == null)
        {
            return false;
        }

        var draw = AccessTools.Method(manager.Instance.GetType(), "DrawTooltip", new[] { typeof(Rect) });
        if (draw == null)
        {
            return false;
        }

        try
        {
            _harmony.Patch(draw,
                prefix: new HarmonyMethod(typeof(QuestSourceHelp), nameof(QuestSourceHelp.Prefix)),
                finalizer: new HarmonyMethod(typeof(QuestSourceHelp), nameof(QuestSourceHelp.Finalizer)));
            return true;
        }
        catch (Exception error)
        {
            Logger.LogDebug($"Using plain text for Mod Source help. {error.GetBaseException().Message}");
            return false;
        }
    }

    private static class QuestSourceHelp
    {
        internal static void Prefix(out GUIStyle __state)
        {
            __state = null;
            var help = GUI.tooltip;
            if (string.IsNullOrEmpty(help) || !help.EndsWith(ColoredModSourceName + ".", StringComparison.Ordinal))
            {
                return;
            }

            var style = GUI.skin.box;
            if (!style.richText)
            {
                style.richText = true;
                __state = style;
            }
        }

        internal static void Finalizer(GUIStyle __state)
        {
            if (__state != null)
            {
                __state.richText = false;
            }
        }
    }

    private Func<string, string> TryBindSourceLookup(Assembly assembly, string method)
    {
        try
        {
            return BindSourceLookup(assembly, method, error =>
                Logger.LogWarning($"Mod Source {method} disabled for this session. {error.GetBaseException().Message}"));
        }
        catch (Exception error)
        {
            Logger.LogWarning($"Could not bind Mod Source {method}. {error.GetBaseException().Message}");
            return null;
        }
    }

    private static Func<string, string> BindSourceLookup(Assembly assembly, string method, Action<Exception> onFailure)
    {
        var database = assembly.GetType("ModSource.ModSourceClientDatabase");
        var lookup = database?.GetMethod(method, BindingFlags.Public | BindingFlags.Static,
            null, new[] { typeof(string) }, null);
        if (lookup == null || !lookup.ReturnType.IsClass)
        {
            return null;
        }

        var entry = lookup.ReturnType;
        var name = entry.GetProperty("ModName")?.GetGetMethod();
        var confidence = entry.GetProperty("Confidence")?.GetGetMethod();
        if (name?.ReturnType != typeof(string) || confidence?.ReturnType != typeof(string))
        {
            return null;
        }

        var factory = typeof(Plugin).GetMethod(nameof(CreateSourceLookup), BindingFlags.NonPublic | BindingFlags.Static);
        return (Func<string, string>)factory.MakeGenericMethod(entry)
            .Invoke(null, new object[] { lookup, name, confidence, onFailure });
    }

    private static Func<string, string> CreateSourceLookup<T>(MethodInfo lookup, MethodInfo name,
        MethodInfo confidence, Action<Exception> onFailure)
        where T : class
    {
        var find = (Func<string, T>)lookup.CreateDelegate(typeof(Func<string, T>));
        var getName = (Func<T, string>)name.CreateDelegate(typeof(Func<T, string>));
        var getConfidence = (Func<T, string>)confidence.CreateDelegate(typeof(Func<T, string>));
        var failed = false;
        return id =>
        {
            if (failed)
            {
                return null;
            }

            try
            {
                var entry = find(id);
                return entry != null && (getConfidence(entry) is "High" or "Medium") ? getName(entry) : null;
            }
            catch (Exception error)
            {
                failed = true;
                onFailure(error);
                return null;
            }
        };
    }
}
