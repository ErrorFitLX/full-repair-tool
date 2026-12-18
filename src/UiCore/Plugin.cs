using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using ChatShared;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using UnityEngine;

namespace FullRepairUiCore;

public static class FullRepairUiCore
{
    private static readonly Dictionary<string, Action<Item>> Refreshers = new();
    public static volatile bool PendingBadgeRefresh;

    public static void RegisterRefresher(string id, Action<Item> refresher)
    {
        if (!string.IsNullOrWhiteSpace(id) && refresher != null)
        {
            Refreshers[id] = refresher;
        }
    }

    public static void UnregisterRefresher(string id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            Refreshers.Remove(id);
        }
    }

    public static void RefreshItem(Item item)
    {
        if (item == null)
        {
            return;
        }

        foreach (var refresher in Refreshers.Values)
        {
            try
            {
                refresher(item);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"Refresher failed: {ex.Message}");
            }
        }

        WindowRefresher.Refresh(item);
    }

    public static void RefreshInventory()
    {
        try
        {
            ItemUiContext.Instance?.CloseAllWindows();
        }
        catch
        {
        }
    }

    /// <summary>
    /// Process-wide reload: the game's own "recreate current backend" flow
    /// (used when switching Regular/PvE session modes). It captures the current
    /// php session token, destroys the backend, recreates it with that token,
    /// re-fetches the profile from the server and rebuilds the menu / stash UI.
    /// No account/password prompt, no game restart.
    /// </summary>
    public static bool ReloadProfile()
    {
        if (InGameStatus.InRaid)
        {
            Plugin.Log?.LogWarning("ReloadProfile: refused while in raid.");
            return false;
        }

        if (!TarkovApplication.Exist(out var app))
        {
            Plugin.Log?.LogWarning("ReloadProfile: TarkovApplication not found.");
            return false;
        }

        if (app.Session == null)
        {
            Plugin.Log?.LogWarning("ReloadProfile: no active session (not logged in).");
            return false;
        }

        Plugin.Log?.LogInfo("ReloadProfile: recreating backend with cached token...");
        try
        {
            // Push any pending inventory operations (moved items etc.) to the server
            // before the session is destroyed, otherwise those changes are lost and
            // the game can throw "session is destroyed" when F9 follows F8 too fast.
            try
            {
                app.Session.FlushOperationQueue();
            }
            catch (Exception flushEx)
            {
                Plugin.Log?.LogWarning($"ReloadProfile: FlushOperationQueue failed: {flushEx.Message}");
            }

            var task = app.RecreateCurrentBackend();
            task.ContinueWith(t =>
            {
                if (t.IsFaulted)
                {
                    Plugin.Log?.LogError($"ReloadProfile: failed: {t.Exception}");
                }
                else
                {
                    Plugin.Log?.LogInfo("ReloadProfile: backend recreated, profile reloaded.");
                    PendingBadgeRefresh = true;
                    ClearMainModRepairMarks();
                }
            });
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogError($"ReloadProfile: exception: {ex}");
            return false;
        }
    }

    /// <summary>
    /// The "repaired, waiting for F9" dots live in the main client mod. Once the
    /// reload has rebuilt the UI they are no longer meaningful, so ask that mod
    /// to drop them (soft reflection; if it is not installed this is a no-op).
    /// </summary>
    private static void ClearMainModRepairMarks()
    {
        try
        {
            var type = Type.GetType("FullRepairTool.Client.RepairMark, FullRepairTool.Client");
            type?.GetMethod("ClearAll")?.Invoke(null, null);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"ClearMainModRepairMarks failed: {ex.Message}");
        }
    }
}

[BepInPlugin("com.lsxj.fullrepairtool.uicore", "ErrorFitLX-FullRepairUiCore", "1.2.5")]
public sealed class Plugin : BaseUnityPlugin
{
    internal static BepInEx.Logging.ManualLogSource Log;
    private ConfigEntry<KeyboardShortcut> _reloadHotkey;
    private ConfigEntry<KeyboardShortcut> _refreshHotkey;

    private void Awake()
    {
        Log = Logger;
        _reloadHotkey = Config.Bind("Hotkeys", "ReloadProfile", new KeyboardShortcut(KeyCode.F9),
            "Recreate the backend with the cached token and reload the profile in-process.");
        _refreshHotkey = Config.Bind("Hotkeys", "RefreshSelected", new KeyboardShortcut(KeyCode.F10),
            "Refresh the currently selected item's InfoWindow only (lightweight, partial).");
        Logger.LogInfo("FullRepairUiCore loaded (v1.2.5, F9=backend/profile reload, F10=item window refresh).");
        UIFixesCompat.Init();
    }

    private void Update()
    {
        UIFixesCompat.Tick();

        if (_reloadHotkey != null && _reloadHotkey.Value.IsDown())
        {
            StartCoroutine(ReloadRoutine());
        }

        if (_refreshHotkey != null && _refreshHotkey.Value.IsDown())
        {
            var item = CurrentItem.Get();
            Logger.LogInfo(item == null ? "F10: no selected item." : $"F10 refresh: {item.Id}");
            FullRepairUiCore.RefreshItem(item);
        }

        if (FullRepairUiCore.PendingBadgeRefresh)
        {
            FullRepairUiCore.PendingBadgeRefresh = false;
            if (!_badgeWatcherStarted)
            {
                _badgeWatcherStarted = true;
                StartCoroutine(BadgeRefreshRoutine());
            }
        }
    }

    private bool _badgeWatcherStarted;

    private IEnumerator BadgeRefreshRoutine()
    {
        // F9 recreates the backend/UI, but the task bar's unread counters are not
        // recomputed (the "Messages" badge stays empty although the messages are
        // still unread). Wait for the menu to settle, then recalc the counters.
        yield return new WaitForSecondsRealtime(4f);
        RefreshTaskBarBadges();

        // After the reload the per-dialogue unread counters keep changing but the
        // task bar no longer picks them up (its old SocialNetwork subscription is
        // gone). Keep the task bar counters in sync with the dialogue counters.
        while (true)
        {
            yield return new WaitForSecondsRealtime(1f);
            RefreshTaskBarBadges();
        }
    }

    private void RefreshTaskBarBadges()
    {
        try
        {
            var preloader = MonoBehaviourSingleton<PreloaderUI>.Instance;
            var bar = preloader != null ? preloader.MenuTaskBar : null;
            if (bar == null)
            {
                return;
            }

            var social = typeof(MenuTaskBar).GetField("_social", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(bar) as SocialNetwork;
            if (social != null)
            {
                var sumNew = 0;
                var sumAtt = 0;
                foreach (var dialogue in social.Dialogues)
                {
                    sumNew += dialogue.New;
                    sumAtt += dialogue.AttachmentsNew;
                }

                if (bar.NewMessagesCount != sumNew || bar.NewAttachmentsMessagesCount != sumAtt)
                {
                    bar.SetNewMessagesCount();
                }
            }

            var handbook = typeof(MenuTaskBar).GetField("_handbook", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(bar);
            if (handbook != null)
            {
                var refreshHandbook = typeof(MenuTaskBar).GetMethod("method_16", BindingFlags.Instance | BindingFlags.NonPublic);
                refreshHandbook?.Invoke(bar, null);
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning($"Task bar badge refresh failed: {ex.Message}");
        }
    }

    private IEnumerator ReloadRoutine()
    {
        // Give queued inventory operations (item moves) a moment to reach the server
        // before the backend is recreated; otherwise the client can lose the latest
        // stash layout or report "session is destroyed" when F9 is pressed right
        // after F8.
        yield return new WaitForSeconds(0.75f);
        FullRepairUiCore.ReloadProfile();
    }
}

internal static class CurrentItem
{
    public static Item Get()
    {
        var ui = ItemUiContext.Instance;
        if (ui == null)
        {
            return null;
        }

        var field = typeof(ItemUiContext).GetField("_currentItemContext",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var context = field?.GetValue(ui);
        if (context == null)
        {
            return null;
        }

        var itemField = context.GetType().GetField("Item",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return itemField?.GetValue(context) as Item;
    }
}

internal static class WindowRefresher
{
    public static void Refresh(Item item)
    {
        var ui = ItemUiContext.Instance;
        if (ui == null || item == null)
        {
            return;
        }

        var context = typeof(ItemUiContext)
            .GetField("_currentItemContext", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(ui);
        var interactions = typeof(ItemUiContext)
            .GetField("_currentContextInteractions", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(ui);

        var windowsField = typeof(ItemUiContext)
            .GetField("_windows", BindingFlags.Instance | BindingFlags.NonPublic);
        var windows = windowsField?.GetValue(ui) as IEnumerable;
        if (windows == null)
        {
            return;
        }

        foreach (var windowData in windows)
        {
            if (windowData == null)
            {
                continue;
            }

            var dataType = windowData.GetType();
            var dataItem = dataType.GetField("Item",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(windowData) as Item;
            if (!ReferenceEquals(dataItem, item))
            {
                continue;
            }

            var window = dataType.GetField("Window",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(windowData) as InfoWindow;
            if (window == null)
            {
                continue;
            }

            try
            {
                window.Close();
                var show = typeof(InfoWindow)
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "Show" && m.GetParameters().Length == 5);
                show?.Invoke(window, new[] { context, item.Owner, null, ui, interactions });
                Plugin.Log?.LogInfo("InfoWindow refreshed.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"InfoWindow refresh failed: {ex}");
            }
        }
    }
}
