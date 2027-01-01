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
    private const string ModSourceName = "Hj's Mod Source";
    private const string ColoredModSourceName = "<color=#71DFC0>" + ModSourceName + "</color>";
    private ConfigEntry<bool> _showQuestSources;
    private Func<string, string> _questSource;
    private Func<string, string> _barterSource;

    private void BindQuestSources()
    {
        var status = "Mod Source is not installed";
        if (IL2CPPChainloader.Instance.Plugins.TryGetValue(ModSourceId, out var mod) && mod.Instance != null)
        {
            status = "Unsupported Mod Source version";
            var assembly = mod.Instance.GetType().Assembly;
            _questSource = TryBindSourceLookup(assembly, "LookupQuest");
            _barterSource = TryBindSourceLookup(assembly, "LookupAssort");
        }

        var requirement = "Requires " + ModSourceName + ".";
        var available = _questSource != null || _barterSource != null;
        var description = available
            ? "Show the source mod on quest and barter rows when attribution is available. " + requirement
            : status + ". " + requirement;
        var label = new DisplayNameAttribute("Show mod sources (" + ColoredModSourceName + " support)");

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

    private Func<string, string> TryBindSourceLookup(Assembly assembly, string method)
    {
        try
        {
            return BindSourceLookup(assembly, method, error =>
                Log.LogWarning($"Mod Source {method} disabled for this session. {error.GetBaseException().Message}"));
        }
        catch (Exception error)
        {
            Log.LogWarning($"Could not bind Mod Source {method}. {error.GetBaseException().Message}");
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
