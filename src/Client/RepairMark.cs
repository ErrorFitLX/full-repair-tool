using System;
using System.Collections.Generic;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace FullRepairTool.Client;

[HarmonyPatch(typeof(ItemView), nameof(ItemView.Init))]
public static class ItemViewInitPatch
{
    [HarmonyPostfix]
    public static void Postfix(ItemView __instance)
    {
        try
        {
            RepairMark.Update(__instance);
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"RepairMark update failed: {ex.Message}");
        }
    }
}

/// <summary>
/// Temporary "F8 pressed, waiting for F9 reload" mark.
///
/// Every successful F8 adds the item id to an in-memory set and draws a small
/// green dot in the top-right corner of that item's view, so the player knows
/// the item was already handled in this session and does not need another F8.
/// FullRepairUiCore clears the set once the in-process profile reload (F9)
/// finishes, so the marks disappear together with the stale UI.
/// </summary>
public static class RepairMark
{
    private static readonly HashSet<string> PendingRefresh = new HashSet<string>(StringComparer.Ordinal);
    private static Sprite _sprite;

    public static void Mark(string itemId)
    {
        if (!string.IsNullOrEmpty(itemId))
        {
            PendingRefresh.Add(itemId);
        }
    }

    public static bool IsPending(string itemId)
    {
        return !string.IsNullOrEmpty(itemId) && PendingRefresh.Contains(itemId);
    }

    public static void ClearAll()
    {
        PendingRefresh.Clear();
    }

    public static void Update(ItemView view)
    {
        if (view == null)
        {
            return;
        }

        var mark = GetOrCreate(view);
        if (mark == null)
        {
            return;
        }

        var item = view.Item;
        var show = item != null && PendingRefresh.Contains(item.Id);
        if (mark.activeSelf != show)
        {
            mark.SetActive(show);
        }
    }

    public static void RefreshViews(string itemId)
    {
        if (string.IsNullOrEmpty(itemId))
        {
            return;
        }

        try
        {
            foreach (var view in UnityEngine.Object.FindObjectsOfType<ItemView>())
            {
                if (view != null && view.Item != null && view.Item.Id == itemId)
                {
                    Update(view);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.Log?.LogWarning($"RepairMark refresh failed: {ex.Message}");
        }
    }

    private static Sprite GetSprite()
    {
        if (_sprite != null)
        {
            return _sprite;
        }

        var tex = new Texture2D(16, 16, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
        };
        var center = new Vector2(7.5f, 7.5f);
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var d = Vector2.Distance(new Vector2(x, y), center);
                var alpha = d <= 6.5f ? 0.95f : 0f;
                tex.SetPixel(x, y, new Color(0.15f, 1f, 0.25f, alpha));
            }
        }

        tex.Apply();
        _sprite = Sprite.Create(tex, new Rect(0f, 0f, 16f, 16f), new Vector2(0.5f, 0.5f));
        return _sprite;
    }

    private static GameObject GetOrCreate(ItemView view)
    {
        var existing = view.transform.Find("FullRepairMark");
        if (existing != null)
        {
            return existing.gameObject;
        }

        var go = new GameObject("FullRepairMark", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(view.transform, false);
        var image = go.GetComponent<Image>();
        image.sprite = GetSprite();
        image.raycastTarget = false;
        var rt = go.GetComponent<RectTransform>();
        rt.anchorMin = new Vector2(1f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(1f, 1f);
        rt.sizeDelta = new Vector2(11f, 11f);
        rt.anchoredPosition = new Vector2(-1.5f, -1.5f);
        return go;
    }
}
