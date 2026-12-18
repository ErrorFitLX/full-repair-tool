using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.HandBook;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Builds;
using EFT.UI.Ragfair;
using HarmonyLib;
using UnityEngine;

namespace FullRepairUiCore;

/// <summary>
/// Compatibility shim for Tyfon.UIFixes' "hide stock weapon presets" feature.
///
/// UIFixes patches BuildsCategoriesPanel.Show and, while filtering the handbook
/// node tree, does weaponBuildsStorage[id] for every build node. After our F9
/// in-process backend rebuild, old handbook nodes can still point at build ids
/// that are not in the new WeaponBuildsStorage; the lookup throws
/// KeyNotFoundException and the preset window stays blank / freezes.
///
/// We take over that one prefix (only when UIFixes is present) and do the same
/// kind of filtering defensively: missing ids are treated as stock entries and
/// simply hidden instead of throwing. We never modify UIFixes' files.
/// </summary>
internal static class UIFixesCompat
{
    private const string UIFixesAssemblyName = "Tyfon.UIFixes";
    private const string SettingsTypeName = "UIFixes.Settings";
    private const string PanelPatchTypeName = "UIFixes.FilterStockPresetsPatches+BuildsCategoriesPanelPatch";

    private static Harmony _harmony;
    private static MethodBase _showOriginal;
    private static MethodInfo _uifixPrefix;
    private static FieldInfo _uifixInPatch;
    private static Type _settingsType;
    private static PropertyInfo _showStockProperty;
    private static bool _initTried;
    private static bool _patched;
    private static bool _uifixPrefixRemoved;
    private static float _nextUnpatchCheck;
    private static bool _ourShowInProgress;
    private static bool _fallbackLogged;
    private static bool _unpatchErrorLogged;
    private static bool _refreshErrorLogged;
    private static bool? _lastHidesStock;
    private static readonly Dictionary<BuildsCategoriesPanel, ShowContext> _contexts = new();

    private sealed class ShowContext
    {
        public BuildsCategoriesPanel Panel;
        public RagFair Ragfair;
        public Handbook Handbook;
        public HandbookNodes Nodes;
        public HandbookNodes FilteredNodes;
        public SimpleContextMenu ContextMenu;
        public EViewListType ViewListType;
        public EWindowType WindowType;
        public string InitialNodeId;
        public Action<NodeBaseView, string> OnSelection;
        public Action<NodeBaseView, string> OnConfirmedSelection;
    }

    public static void Init()
    {
        if (_initTried)
        {
            return;
        }

        _initTried = true;
        try
        {
            var show = AccessTools.DeclaredMethod(typeof(BuildsCategoriesPanel), "Show", new[]
            {
                typeof(RagFair),
                typeof(Handbook),
                typeof(HandbookNodes),
                typeof(HandbookNodes),
                typeof(SimpleContextMenu),
                typeof(EViewListType),
                typeof(EWindowType),
                typeof(string),
                typeof(Action<NodeBaseView, string>),
                typeof(Action<NodeBaseView, string>)
            });

            if (show == null)
            {
                Plugin.Log?.LogWarning("UIFixesCompat: BuildsCategoriesPanel.Show not found; compatibility patch not installed.");
                return;
            }

            _showOriginal = show;
            _harmony = new Harmony("ErrorFitLX.FullRepairUiCore.UIFixesCompat");
            var prefix = typeof(UIFixesCompat).GetMethod(nameof(ShowPrefix), BindingFlags.Static | BindingFlags.NonPublic);
            _harmony.Patch(show, prefix: new HarmonyMethod(prefix) { priority = 800 });
            _patched = true;
            Plugin.Log?.LogInfo("UIFixesCompat: installed defensive Show prefix (priority 800).");
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning("UIFixesCompat.Init failed: " + ex);
        }
    }

    /// <summary>
    /// Called once per frame from Plugin.Update. Removes UIFixes' own prefix on
    /// BuildsCategoriesPanel.Show once its patches have been applied (UIFixes may
    /// load before or after us, so we retry until it is visible).
    /// </summary>
    public static void Tick()
    {
        TryRemoveUIFixesPrefix();
        RefreshOpenPanelsIfSettingChanged();
    }

    private static void TryRemoveUIFixesPrefix()
    {
        if (!_patched || _uifixPrefixRemoved || _showOriginal == null)
        {
            return;
        }

        var now = Time.realtimeSinceStartup;
        if (now < _nextUnpatchCheck)
        {
            return;
        }
        _nextUnpatchCheck = now + 1f;

        try
        {
            if (_uifixPrefix == null)
            {
                var patchType = FindType(PanelPatchTypeName);
                if (patchType == null)
                {
                    // UIFixes is not installed (or not loaded yet). Nothing to do.
                    return;
                }

                _uifixPrefix = patchType.GetMethod("Prefix", BindingFlags.Public | BindingFlags.Static);
                _uifixInPatch = patchType.GetField("InPatch", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                if (_uifixPrefix == null)
                {
                    _uifixPrefixRemoved = true;
                    Plugin.Log?.LogWarning("UIFixesCompat: UIFixes filter prefix method not found; leaving it untouched.");
                    return;
                }
            }

            var info = Harmony.GetPatchInfo(_showOriginal);
            var installed = info != null && info.Prefixes != null && info.Prefixes.Any(p => p.PatchMethod == _uifixPrefix);
            if (!installed)
            {
                return;
            }

            _harmony.Unpatch(_showOriginal, _uifixPrefix);
            _uifixPrefixRemoved = true;
            Plugin.Log?.LogInfo("UIFixesCompat: removed UIFixes' BuildsCategoriesPanel.Show prefix; our defensive filter now handles stock-preset hiding.");
        }
        catch (Exception ex)
        {
            if (!_unpatchErrorLogged)
            {
                _unpatchErrorLogged = true;
                Plugin.Log?.LogWarning("UIFixesCompat.Tick failed: " + ex.Message);
            }
        }
    }

    /// <summary>
    /// UIFixes refreshed the open preset panel when its "Show Stock Weapon
    /// Presets" config entry changed. Its prefix (which had that subscription)
    /// is removed by us, so recreating the list is our job now.
    /// </summary>
    private static void RefreshOpenPanelsIfSettingChanged()
    {
        if (!IsUIFixesPresent())
        {
            return;
        }

        var hides = UIFixesHidesStockPresets();
        if (!_lastHidesStock.HasValue)
        {
            _lastHidesStock = hides;
            return;
        }

        if (_lastHidesStock.Value == hides)
        {
            return;
        }

        _lastHidesStock = hides;
        if (_contexts.Count == 0)
        {
            return;
        }

        foreach (var context in _contexts.Values.ToList())
        {
            var panel = context.Panel;
            if (panel == null)
            {
                continue;
            }

            try
            {
                ((UIElement)panel).Close();
                // BrowseCategoriesPanel.Close() clears the HandbookNodes that was assigned to
                // FilteredNodes last time. Hand Show a fresh full copy every time (just like
                // OpenBuildWindow does on a normal open); otherwise "show stock presets" after
                // a couple of toggles receives an empty filteredNodes list and the page is blank.
                var freshFilteredNodes = context.Nodes != null
                    ? new HandbookNodes(context.Nodes)
                    : new HandbookNodes(new Dictionary<string, HandbookNode>());
                panel.Show(context.Ragfair, context.Handbook, context.Nodes, freshFilteredNodes,
                    context.ContextMenu, context.ViewListType, context.WindowType, context.InitialNodeId,
                    context.OnSelection, context.OnConfirmedSelection);
                Plugin.Log?.LogInfo($"UIFixesCompat: stock-preset setting changed to hideStock={hides}; refreshed open preset panel with a fresh node copy.");
            }
            catch (Exception ex)
            {
                if (!_refreshErrorLogged)
                {
                    _refreshErrorLogged = true;
                    Plugin.Log?.LogWarning("UIFixesCompat: refresh after stock-preset setting change failed: " + ex.Message);
                }
            }
        }
    }

    private static void RememberContext(
        BuildsCategoriesPanel panel,
        RagFair ragfair,
        Handbook handbook,
        HandbookNodes nodes,
        HandbookNodes filteredNodes,
        SimpleContextMenu contextMenu,
        EViewListType viewListType,
        EWindowType windowType,
        string initialNodeId,
        Action<NodeBaseView, string> onSelection,
        Action<NodeBaseView, string> onConfirmedSelection)
    {
        if (!IsUIFixesPresent())
        {
            return;
        }

        _contexts[panel] = new ShowContext
        {
            Panel = panel,
            Ragfair = ragfair,
            Handbook = handbook,
            // Snapshot the nodes collections: Close() clears the live FilteredNodes object
            // that the game holds, so keeping the same reference would make it run dry.
            Nodes = nodes == null ? null : new HandbookNodes(nodes),
            FilteredNodes = filteredNodes == null ? null : new HandbookNodes(filteredNodes),
            ContextMenu = contextMenu,
            ViewListType = viewListType,
            WindowType = windowType,
            InitialNodeId = initialNodeId,
            OnSelection = onSelection,
            OnConfirmedSelection = onConfirmedSelection
        };

        if (!_lastHidesStock.HasValue)
        {
            _lastHidesStock = UIFixesHidesStockPresets();
        }
    }

    private static bool ShowPrefix(
        BuildsCategoriesPanel __instance,
        RagFair ragfair,
        Handbook handbook,
        HandbookNodes nodes,
        HandbookNodes filteredNodes,
        SimpleContextMenu contextMenu,
        EViewListType viewListType,
        EWindowType windowType,
        string initialNodeId,
        Action<NodeBaseView, string> onSelection,
        Action<NodeBaseView, string> onConfirmedSelection,
        ref Task __result)
    {
        if (_ourShowInProgress)
        {
            return true;
        }

        RememberContext(__instance, ragfair, handbook, nodes, filteredNodes, contextMenu, viewListType,
            windowType, initialNodeId, onSelection, onConfirmedSelection);

        if (!IsUIFixesPresent() || !UIFixesHidesStockPresets())
        {
            // No UIFixes, or its own prefix is not going to run (stock presets shown).
            return true;
        }

        try
        {
            var storage = GetWeaponBuildsStorage();
            if (storage == null)
            {
                return true;
            }

            var filtered = BuildFilteredNodes(nodes, storage, out var removed);
            if (filtered == null)
            {
                return true;
            }

            var previousInPatch = SetUIFixesInPatch(true);
            _ourShowInProgress = true;
            try
            {
                __result = __instance.Show(ragfair, handbook, filtered, new HandbookNodes(filtered), contextMenu,
                    viewListType, windowType, initialNodeId, onSelection, onConfirmedSelection);
            }
            finally
            {
                _ourShowInProgress = false;
                SetUIFixesInPatch(previousInPatch);
            }

            Plugin.Log?.LogInfo($"UIFixesCompat: stock-preset filter applied defensively (hidden/stale nodes: {removed}).");
            return false;
        }
        catch (Exception ex)
        {
            if (!_fallbackLogged)
            {
                _fallbackLogged = true;
                Plugin.Log?.LogWarning("UIFixesCompat: defensive filter failed, falling back to normal Show: " + ex);
            }
            return true;
        }
    }

    private static HandbookNodes BuildFilteredNodes(HandbookNodes source, WeaponBuildsStorage storage, out int removed)
    {
        removed = 0;
        if (source == null || storage == null || storage.WeaponBuilds == null)
        {
            return null;
        }

        var root = new Dictionary<string, HandbookNode>();
        foreach (var originalRoot in source.Values)
        {
            if (originalRoot == null || originalRoot.Data == null)
            {
                continue;
            }

            var clone = originalRoot.CreateDummy(false);
            clone.SetChildrenCount(0);
            CloneAndFilterChildren(clone, storage, ref removed);
            root[clone.Data.Id] = clone;
        }

        return new HandbookNodes(root);
    }

    /// <summary>
    /// Copy the children we want to keep into the dummy node. Missing build ids
    /// are stale handbook entries (usually stock presets from before the reload)
    /// and are hidden instead of throwing.
    /// </summary>
    private static void CloneAndFilterChildren(HandbookNode parent, WeaponBuildsStorage storage, ref int removed)
    {
        foreach (var originalChild in parent.OriginalChildren)
        {
            if (originalChild == null || originalChild.Data == null)
            {
                continue;
            }

            if (IsStockPreset(originalChild, storage))
            {
                removed++;
                continue;
            }

            var clone = originalChild.CreateDummy(false);
            clone.Parent = parent;
            clone.SetChildrenCount(0);
            clone.Depth = clone.OriginalDepth;

            if (originalChild.Data.FromBuild)
            {
                clone.SetChildrenCount(1);
                parent.InsertChildren(clone);
            }
            else
            {
                parent.AddNodeInitial(clone);
            }

            if (originalChild.Children.Count > 0)
            {
                CloneAndFilterChildren(clone, storage, ref removed);
            }
        }
    }

    private static bool IsStockPreset(HandbookNode node, WeaponBuildsStorage storage)
    {
        if (!node.Data.FromBuild)
        {
            return false;
        }

        try
        {
            var id = new MongoID(node.Data.Id);
            if (storage.WeaponBuilds.TryGetValue(id, out var build) && build != null)
            {
                return build.FromPreset;
            }
        }
        catch
        {
            // fall through: treat malformed / missing ids as stale stock entries
        }

        // The node points at a build the current storage no longer has. After a
        // reload these are old stock presets (their ids are regenerated per
        // session), so hide them rather than crash the whole preset window.
        return true;
    }

    private static WeaponBuildsStorage GetWeaponBuildsStorage()
    {
        try
        {
            var factory = Singleton<ItemFactory>.Instance;
            return factory?._weaponBuildsStorage;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsUIFixesPresent()
    {
        if (_settingsType != null)
        {
            return true;
        }

        _settingsType = FindType(SettingsTypeName);
        return _settingsType != null;
    }

    private static bool UIFixesHidesStockPresets()
    {
        try
        {
            if (_settingsType == null)
            {
                _settingsType = FindType(SettingsTypeName);
            }

            if (_settingsType == null)
            {
                return false;
            }

            if (_showStockProperty == null)
            {
                _showStockProperty = _settingsType.GetProperty("ShowStockPresets", BindingFlags.Public | BindingFlags.Static);
            }

            var entry = _showStockProperty?.GetValue(null);
            var valueProperty = entry?.GetType().GetProperty("Value");
            var value = valueProperty?.GetValue(entry);
            if (value is bool showStock)
            {
                return !showStock;
            }
        }
        catch
        {
            // ignore and use the user's preferred default (hide stock presets)
        }

        return true;
    }

    private static bool SetUIFixesInPatch(bool value)
    {
        try
        {
            if (_uifixInPatch == null)
            {
                var patchType = FindType(PanelPatchTypeName);
                _uifixInPatch = patchType?.GetField("InPatch", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            }

            if (_uifixInPatch == null)
            {
                return false;
            }

            var previous = (bool)_uifixInPatch.GetValue(null);
            _uifixInPatch.SetValue(null, value);
            return previous;
        }
        catch
        {
            return false;
        }
    }

    private static Type FindType(string fullName)
    {
        try
        {
            var direct = Type.GetType(fullName + ", " + UIFixesAssemblyName, false);
            if (direct != null)
            {
                return direct;
            }

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType(fullName, false);
                if (type != null)
                {
                    return type;
                }
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }
}
