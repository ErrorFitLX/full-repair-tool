using System;
using System.Globalization;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPT.Common.Http;
using UnityEngine;

namespace FullRepairTool.Client;

[BepInPlugin("com.lsxj.fullrepairtool", "ErrorFitLX-FullRepairTool", "1.2.5")]
public sealed class Plugin : BaseUnityPlugin
{
    internal static BepInEx.Logging.ManualLogSource Log;
    private ConfigEntry<KeyboardShortcut> _hotkey;
    private ConfigEntry<bool> _playRepairSound;
    private ConfigEntry<bool> _showRepairNotification;
    private ConfigEntry<bool> _showRepairMark;
    private ConfigEntry<int> _costRatioPercent;
    private static Plugin _instance;

    private void Awake()
    {
        _instance = this;
        Log = Logger;
        _hotkey = Config.Bind(
            "Hotkeys",
            "FullRepair",
            new KeyboardShortcut(KeyCode.F8),
            "Full-repair the item currently selected in the inventory.");
        _playRepairSound = Config.Bind(
            "Feedback",
            "PlayRepairSound",
            true,
            "Play the game's own repair-complete sound after a successful repair.");
        _showRepairNotification = Config.Bind(
            "Feedback",
            "ShowRepairNotification",
            true,
            "Show a notification with the item name after a successful repair.");
        _showRepairMark = Config.Bind(
            "Feedback",
            "ShowRepairMark",
            true,
            "Draw a temporary mark on items repaired by F8 until the F9 reload refreshes their durability.");
        _costRatioPercent = Config.Bind(
            "Cost",
            "CostRatioPercent",
            100,
            new ConfigDescription(
                "Repair kit resource cost in percent of the repaired durability points (10 = 10%, 100 = 100%, 200 = 200%).",
                new AcceptableValueRange<int>(10, 200)));
        try
        {
            new Harmony("com.lsxj.fullrepairtool.client").PatchAll();
        }
        catch (Exception ex)
        {
            Logger.LogError($"Harmony patch failed: {ex}");
        }

        Logger.LogInfo("FullRepairTool.Client loaded (v1.2.5, F8 + sound + notification + repair mark + kit cost).");
    }

    private void Update()
    {
        if (_hotkey == null || !_hotkey.Value.IsDown())
        {
            return;
        }

        if (InGameStatus.InRaid)
        {
            Logger.LogWarning("F8 refused: not available in raid (stash only).");
            ShowErrorNotification(IsChinese() ? "战局中无法使用" : "not available in raid");
            return;
        }

        var item = GetCurrentItem();
        if (item == null)
        {
            Logger.LogWarning("No selected inventory item.");
            return;
        }

        try
        {
            var ratioPercent = Math.Clamp(_costRatioPercent?.Value ?? 100, 10, 200);
            var ratio = ratioPercent / 100.0;
            var body = "{\"itemId\":\"" + item.Id + "\",\"ratio\":" +
                       ratio.ToString(CultureInfo.InvariantCulture) + "}";
            var result = RequestHandler.PostJson("/fullrepair", body);
            Logger.LogInfo($"Full repair response: {result}");

            if (!string.IsNullOrEmpty(result)
                && result.IndexOf("\"success\":false", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var errorCode = ExtractError(result);
                var error = LocalizeError(errorCode);
                Logger.LogWarning($"Full repair failed: {errorCode}");
                ShowErrorNotification(error);
                return;
            }

            if (!string.IsNullOrEmpty(result)
                && result.IndexOf("\"success\":true", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                if (_playRepairSound == null || _playRepairSound.Value)
                {
                    PlayRepairSound();
                }

                if (_showRepairNotification != null && _showRepairNotification.Value)
                {
                    ShowRepairNotification(item);
                }

                if (_showRepairMark == null || _showRepairMark.Value)
                {
                    RepairMark.Mark(item.Id);
                    RepairMark.RefreshViews(item.Id);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogError($"Full repair request failed: {ex}");
        }
    }

    private static void PlayRepairSound()
    {
        try
        {
            var sounds = Singleton<GUISounds>.Instance;
            if (sounds != null)
            {
                sounds.PlayUISound(EUISoundType.RepairComplete);
            }
        }
        catch (Exception ex)
        {
            _instance?.Logger.LogWarning($"Repair sound failed: {ex.Message}");
        }
    }

    private static void ShowRepairNotification(Item item)
    {
        try
        {
            var preloader = MonoBehaviourSingleton<PreloaderUI>.Instance;
            if (preloader == null || preloader.NotifierView == null)
            {
                return;
            }

            var name = item.LocalizedName();
            if (string.IsNullOrEmpty(name))
            {
                name = item.TemplateId;
            }

            var prefix = IsChinese() ? "已修复：" : "Repaired: ";
            var notification = new CustomNotification(
                prefix + name,
                ENotificationDurationType.Default,
                ENotificationIconType.Default);
            preloader.NotifierView.ShowNotification(notification);
        }
        catch (Exception ex)
        {
            _instance?.Logger.LogWarning($"Repair notification failed: {ex.Message}");
        }
    }

    private static string ExtractError(string result)
    {
        const string marker = "\"error\":\"";
        var index = result.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            return "未知错误";
        }

        var start = index + marker.Length;
        var end = result.IndexOf('"', start);
        return end > start ? result.Substring(start, end - start) : "未知错误";
    }

    private static string LocalizeError(string code)
    {
        var zh = IsChinese();
        switch (code)
        {
            case "no_weapon_kit":
                return zh ? "找不到武器维修套件" : "weapon repair kit not found";
            case "no_armor_kit":
                return zh ? "找不到防弹衣维修套件" : "armor repair kit not found";
            case "weapon_kit_empty":
                return zh ? "武器维修套件额度不足" : "weapon repair kit is out of resource";
            case "armor_kit_empty":
                return zh ? "防弹衣维修套件额度不足" : "armor repair kit is out of resource";
            case "missing item id":
                return zh ? "没有选中物品" : "no item selected";
            case "item not found":
                return zh ? "物品不存在" : "item not found";
            case "profile not found":
                return zh ? "档案未加载" : "profile not loaded";
            case "nothing_to_repair":
                return zh ? "该物品没有可修复的耐久" : "this item has no repairable durability";
            case "in_raid":
                return zh ? "战局中无法使用" : "not available in raid";
            default:
                return code;
        }
    }

    private static bool IsChinese()
    {
        try
        {
            var culture = LocalizationManager.Instance?.Culture;
            return !string.IsNullOrEmpty(culture)
                   && (culture.StartsWith("ch", StringComparison.OrdinalIgnoreCase)
                       || culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static void ShowErrorNotification(string message)
    {
        try
        {
            var preloader = MonoBehaviourSingleton<PreloaderUI>.Instance;
            if (preloader == null || preloader.NotifierView == null)
            {
                return;
            }

            var prefix = IsChinese() ? "修复失败：" : "Repair failed: ";
            var notification = new CustomNotification(
                prefix + message,
                ENotificationDurationType.Default,
                ENotificationIconType.Default,
                Color.red);
            preloader.NotifierView.ShowNotification(notification);
        }
        catch (Exception ex)
        {
            _instance?.Logger.LogWarning($"Repair error notification failed: {ex.Message}");
        }
    }

    private static Item GetCurrentItem()
    {
        var ui = ItemUiContext.Instance;
        if (ui == null)
        {
            return null;
        }

        var contextField = typeof(ItemUiContext).GetField(
            "_currentItemContext",
            BindingFlags.Instance | BindingFlags.NonPublic);
        var context = contextField?.GetValue(ui);
        if (context == null)
        {
            return null;
        }

        var itemField = context.GetType().GetField(
            "Item",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return itemField?.GetValue(context) as Item;
    }
}
