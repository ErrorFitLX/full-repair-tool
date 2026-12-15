using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace FullRepairTool;

public sealed class FullRepairRequest : IRequestData
{
    public string itemId { get; set; }
    public double? ratio { get; set; }
}

[Injectable]
public sealed class FullRepairRouter : StaticRouter
{
    private const string WeaponKitTemplate = "5910968f86f77425cf569c32";
    private const string ArmorKitTemplate = "591094e086f7747caa7bb2ef";

    public FullRepairRouter(
        JsonUtil jsonUtil,
        ProfileHelper profileHelper,
        SaveServer saveServer,
        TemplateTable templateTable)
        : base(jsonUtil, new RouteAction<FullRepairRequest>[]
        {
            new("/fullrepair", (_, request, sessionId, _, token) =>
                Handle(profileHelper, saveServer, templateTable, request, sessionId, token))
        })
    {
    }

    private static async ValueTask<string> Handle(
        ProfileHelper profileHelper,
        SaveServer saveServer,
        TemplateTable templateTable,
        FullRepairRequest request,
        MongoId sessionId,
        CancellationToken token)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.itemId))
        {
            return Error("missing item id");
        }

        var savedProfile = saveServer.GetProfile(sessionId);
        if (savedProfile?.InraidData != null && !string.IsNullOrEmpty(savedProfile.InraidData.Location))
        {
            return Error("in_raid");
        }

        var pmc = profileHelper.GetPmcProfile(sessionId);
        if (pmc?.Inventory?.Items == null)
        {
            return Error("profile not found");
        }

        var target = pmc.Inventory.Items.FirstOrDefault(x => x.Id.ToString() == request.itemId);
        if (target == null)
        {
            return Error("item not found");
        }

        var ratio = RepairRestorer.NormalizeRatio(request.ratio);
        var template = RepairRestorer.GetTemplate(templateTable, target.Template);
        if (template == null)
        {
            return Error("template not found");
        }

        var root = RepairRestorer.IsArmor(template)
            ? RepairRestorer.FindArmorRoot(target, pmc.Inventory.Items, templateTable)
            : target;

        if (!RepairRestorer.HasDurability(root, pmc.Inventory.Items, templateTable))
        {
            return Error("nothing_to_repair");
        }

        var kitTemplate = RepairRestorer.GetKitTemplate(templateTable, root);
        var points = RepairRestorer.CalculateRepairPoints(root, pmc.Inventory.Items, templateTable);
        var cost = Math.Round(points * ratio, 2);

        if (kitTemplate != null)
        {
            var available = RepairRestorer.GetKitResource(pmc, kitTemplate);
            var isWeaponKit = kitTemplate == WeaponKitTemplate;
            if (available <= 0.001)
            {
                return Error(isWeaponKit ? "no_weapon_kit" : "no_armor_kit");
            }

            if (available + 0.001 < cost)
            {
                return Error(isWeaponKit ? "weapon_kit_empty" : "armor_kit_empty");
            }
        }

        RepairRestorer.Restore(pmc, target, templateTable);

        if (kitTemplate != null && cost > 0)
        {
            RepairRestorer.ConsumeKit(pmc, kitTemplate, cost);
        }

        await saveServer.SaveProfileAsync(sessionId, token);

        return "{\"success\":true,\"cost\":" +
               cost.ToString(System.Globalization.CultureInfo.InvariantCulture) +
               ",\"points\":" +
               points.ToString(System.Globalization.CultureInfo.InvariantCulture) +
               "}";
    }

    private static string Error(string message)
    {
        return "{\"success\":false,\"error\":\"" + message + "\"}";
    }
}

internal static class RepairRestorer
{
    private const string WeaponKitTemplate = "5910968f86f77425cf569c32";
    private const string ArmorKitTemplate = "591094e086f7747caa7bb2ef";
    private const string ModBaseClass = "5448fe124bdc2da5018b4567";

    public static double NormalizeRatio(double? ratio)
    {
        if (ratio == null || double.IsNaN(ratio.Value) || double.IsInfinity(ratio.Value))
        {
            return 1.0;
        }

        return Math.Clamp(ratio.Value, 0.1, 2.0);
    }

    public static void Restore(PmcData pmc, Item target, TemplateTable templates)
    {
        var template = GetTemplate(templates, target.Template);
        if (template == null)
        {
            return;
        }

        var root = IsArmor(template) ? FindArmorRoot(target, pmc.Inventory.Items, templates) : target;
        var rootTemplate = GetTemplate(templates, root.Template);
        if (rootTemplate == null)
        {
            return;
        }

        if (IsArmor(rootTemplate))
        {
            RestoreTree(root, pmc.Inventory.Items, templates);
        }
        else
        {
            RestoreOne(root, templates);
        }
    }

    public static Item FindArmorRoot(Item item, List<Item> allItems, TemplateTable templates)
    {
        var current = item;
        while (true)
        {
            var parent = allItems.FirstOrDefault(x => x.Id.ToString() == current.ParentId);
            if (parent == null)
            {
                break;
            }

            var parentTemplate = GetTemplate(templates, parent.Template);
            if (parentTemplate == null || !IsArmor(parentTemplate))
            {
                break;
            }

            current = parent;
        }

        return current;
    }

    /// <summary>
    /// Picks the repair kit template required for the given item tree root:
    /// weapons (guns, melee, flare/illumination launchers) use the weapon kit,
    /// body armor / vests / helmets / plates / face covers use the armor kit.
    /// Returns null for items that need no kit (no durability).
    /// </summary>
    public static string GetKitTemplate(TemplateTable templates, Item root)
    {
        var template = GetTemplate(templates, root.Template);
        if (template == null)
        {
            return null;
        }

        if (IsOfBaseclass(templates, root.Template, "5422acb9af1c889c16000029")
            || IsOfBaseclass(templates, root.Template, "5447e1d04bdc2dff2f8b4567"))
        {
            return WeaponKitTemplate;
        }

        // Any protective gear (vests, rigs, helmets, plates, face covers, helmet
        // appliques/attachments...) carries armor properties; use that as a
        // catch-all so unlisted armor-like items still consume the armor kit.
        if (IsArmor(template)
            || IsOfBaseclass(templates, root.Template, "5448e54d4bdc2dcc718b4568")
            || IsOfBaseclass(templates, root.Template, "5448e5284bdc2dcb718b4567")
            || IsOfBaseclass(templates, root.Template, "5a341c4086f77401f2541505")
            || IsOfBaseclass(templates, root.Template, "644120aa86ffbe10ee032b6f")
            || IsOfBaseclass(templates, root.Template, "5a341c4686f77469e155819e"))
        {
            return ArmorKitTemplate;
        }

        return null;
    }

    /// <summary>
    /// Total durability points that Restore would add across the tree. Must use
    /// the same template max that RestoreOne applies (not the item's current
    /// MaxDurability, which can be lower after previous wear/repairs), otherwise
    /// the kit cost is lower than the actual repair amount.
    /// </summary>
    public static double CalculateRepairPoints(Item root, List<Item> allItems, TemplateTable templates)
    {
        double total = 0;
        foreach (var item in WalkTree(root, allItems))
        {
            var rep = item.Upd?.Repairable;
            if (rep?.Durability == null)
            {
                continue;
            }

            var template = GetTemplate(templates, item.Template);
            var max = template?.Properties?.MaxDurability
                      ?? template?.Properties?.Durability;
            if (max == null || max <= 0)
            {
                continue;
            }

            total += Math.Max(0, max.Value - rep.Durability.Value);
        }

        return total;
    }

    /// <summary>
    /// True when the tree actually contains something a repair can restore:
    /// - weapons (guns, melee, flare/illumination launchers) always have durability;
    /// - protective gear counts only when it has a real protection level
    ///   (ArmorClass > 0); balaclavas, caps, respirators and other cosmetic
    ///   head/face items carry a dummy Durability field but ArmorClass 0 and
    ///   cannot be repaired;
    /// - weapon mods (barrels, stocks, magazines, mounts, optics...) are never
    ///   independently repairable - only the weapon root is.
    /// </summary>
    public static bool HasDurability(Item root, List<Item> allItems, TemplateTable templates)
    {
        foreach (var item in WalkTree(root, allItems))
        {
            var template = GetTemplate(templates, item.Template);
            if (template == null)
            {
                continue;
            }

            // Anything with a real protection level is armor and repairable,
            // including armor attachments mounted on a helmet/rig (neck guards,
            // helmet appliques, ballistic masks...) that inherit the Mod base
            // class but carry their own ArmorClass and durability.
            var armorClass = template.Properties?.ArmorClass;
            if (armorClass != null && armorClass > 0)
            {
                return true;
            }

            if (IsOfBaseclass(templates, item.Template, ModBaseClass))
            {
                continue;
            }

            if (IsOfBaseclass(templates, item.Template, "5422acb9af1c889c16000029")
                || IsOfBaseclass(templates, item.Template, "5447e1d04bdc2dff2f8b4567"))
            {
                return true;
            }

            if (IsOfBaseclass(templates, item.Template, "5448e54d4bdc2dcc718b4568")
                || IsOfBaseclass(templates, item.Template, "5448e5284bdc2dcb718b4567")
                || IsOfBaseclass(templates, item.Template, "5a341c4086f77401f2541505")
                || IsOfBaseclass(templates, item.Template, "644120aa86ffbe10ee032b6f")
                || IsOfBaseclass(templates, item.Template, "5a341c4686f77469e155819e"))
            {
                continue;
            }
        }

        return false;
    }

    public static double GetKitResource(PmcData pmc, string kitTemplate)    {
        double sum = 0;
        foreach (var item in pmc.Inventory.Items)
        {
            if (!string.Equals(item.Template.ToString(), kitTemplate, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            sum += item.Upd?.RepairKit?.Resource ?? 0;
        }

        return sum;
    }

    public static void ConsumeKit(PmcData pmc, string kitTemplate, double cost)
    {
        var remaining = cost;
        foreach (var item in pmc.Inventory.Items)
        {
            if (remaining <= 0)
            {
                break;
            }

            if (!string.Equals(item.Template.ToString(), kitTemplate, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var repairKit = item.Upd?.RepairKit;
            if (repairKit?.Resource == null)
            {
                continue;
            }

            var take = Math.Min(repairKit.Resource.Value, remaining);
            repairKit.Resource -= take;
            remaining -= take;
        }
    }

    private static IEnumerable<Item> WalkTree(Item root, List<Item> allItems)
    {
        var stack = new Stack<Item>();
        var visited = new HashSet<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            var currentId = current.Id.ToString();
            if (!visited.Add(currentId))
            {
                continue;
            }

            yield return current;

            foreach (var child in allItems)
            {
                if (child.ParentId == currentId)
                {
                    stack.Push(child);
                }
            }
        }
    }

    private static void RestoreTree(Item root, List<Item> allItems, TemplateTable templates)
    {
        foreach (var item in WalkTree(root, allItems))
        {
            RestoreOne(item, templates);
        }
    }

    private static void RestoreOne(Item item, TemplateTable templates)
    {
        var rep = item?.Upd?.Repairable;
        if (rep == null)
        {
            return;
        }

        var template = GetTemplate(templates, item.Template);
        var max = template?.Properties?.MaxDurability
                  ?? template?.Properties?.Durability;

        if (max == null || max <= 0)
        {
            return;
        }

        rep.MaxDurability = max;
        rep.Durability = max;
    }

    public static TemplateItem GetTemplate(TemplateTable templates, MongoId id)
    {
        return templates?.Items != null && templates.Items.TryGetValue(id, out var t) ? t : null;
    }

    public static bool IsArmor(TemplateItem template)
    {
        var props = template?.Properties;
        return props != null &&
               (props.ArmorClass != null ||
                props.ArmorZone != null ||
                props.ArmorMaterial != null ||
                props.ArmorType != null);
    }

    private static bool IsOfBaseclass(TemplateTable templates, MongoId templateId, string baseClassId, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var template = GetTemplate(templates, templateId);
        if (template == null)
        {
            return false;
        }

        if (string.Equals(template.Id.ToString(), baseClassId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var parent = template.Parent;
        if (parent == default)
        {
            return false;
        }

        return IsOfBaseclass(templates, parent, baseClassId, depth + 1);
    }
}
