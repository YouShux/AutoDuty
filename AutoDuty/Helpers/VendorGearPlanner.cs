using System;
using System.Collections.Generic;
using ECommons.ExcelServices;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace AutoDuty.Helpers;

internal static class VendorGearPlanner
{
    internal readonly record struct EquippedSlotSnapshot(
        RaptureGearsetModule.GearsetItemIndex Slot,
        uint ItemId,
        uint ItemLevel,
        bool BlocksHead = false,
        bool BlocksBody = false,
        bool BlocksHands = false,
        bool BlocksLegs = false,
        bool BlocksFeet = false,
        bool BlocksOffHand = false,
        bool BlocksEars = false,
        bool BlocksNeck = false,
        bool BlocksWrists = false,
        bool BlocksRingRight = false,
        bool BlocksRingLeft = false);

    internal readonly record struct RankedGearSlot(
        RaptureGearsetModule.GearsetItemIndex Slot,
        uint CurrentItemId,
        uint CurrentItemLevel,
        int SlotOrder);

    internal readonly record struct VendorGearCandidate(
        RaptureGearsetModule.GearsetItemIndex TargetSlot,
        uint ItemId,
        string Name,
        uint ItemLevel,
        uint PriceGil,
        bool IsUnique,
        bool HasPrimaryStat,
        IReadOnlySet<uint> ValidGilVendorIds);

    internal readonly record struct OmniNpcShopStatusResult(bool Available, bool IsBusy, string? StatusKey);
    internal readonly record struct OmniNpcShopSource(uint VendorId, string? Name, string? ShopName, uint? GilCost, uint? TerritoryId);
    internal readonly record struct OmniNpcShopSourcesResult(bool Available, bool IsBuilding, List<OmniNpcShopSource> Sources);
    internal readonly record struct OmniOperationRequestResult(bool Available, bool Accepted, string? Error, string? OperationId);
    internal readonly record struct OmniOperationStateResult(bool Available, bool Found, string? Error, string? State, string? OperationError);

    internal static readonly RaptureGearsetModule.GearsetItemIndex[] CombatGearSlots =
    [
        RaptureGearsetModule.GearsetItemIndex.MainHand,
        RaptureGearsetModule.GearsetItemIndex.OffHand,
        RaptureGearsetModule.GearsetItemIndex.Head,
        RaptureGearsetModule.GearsetItemIndex.Body,
        RaptureGearsetModule.GearsetItemIndex.Hands,
        RaptureGearsetModule.GearsetItemIndex.Legs,
        RaptureGearsetModule.GearsetItemIndex.Feet,
        RaptureGearsetModule.GearsetItemIndex.Ears,
        RaptureGearsetModule.GearsetItemIndex.Neck,
        RaptureGearsetModule.GearsetItemIndex.Wrists,
        RaptureGearsetModule.GearsetItemIndex.RingRight,
        RaptureGearsetModule.GearsetItemIndex.RingLeft,
    ];

    internal static List<RankedGearSlot> RankUpgradeableSlots(IReadOnlyList<EquippedSlotSnapshot> equippedSlots)
    {
        HashSet<RaptureGearsetModule.GearsetItemIndex> blocked = [];
        foreach (EquippedSlotSnapshot slot in equippedSlots)
        {
            if (slot.ItemId == 0)
                continue;
            if (slot.BlocksOffHand) blocked.Add(RaptureGearsetModule.GearsetItemIndex.OffHand);
            if (slot.BlocksHead) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Head);
            if (slot.BlocksBody) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Body);
            if (slot.BlocksHands) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Hands);
            if (slot.BlocksLegs) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Legs);
            if (slot.BlocksFeet) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Feet);
            if (slot.BlocksEars) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Ears);
            if (slot.BlocksNeck) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Neck);
            if (slot.BlocksWrists) blocked.Add(RaptureGearsetModule.GearsetItemIndex.Wrists);
            if (slot.BlocksRingRight) blocked.Add(RaptureGearsetModule.GearsetItemIndex.RingRight);
            if (slot.BlocksRingLeft) blocked.Add(RaptureGearsetModule.GearsetItemIndex.RingLeft);
        }

        Dictionary<RaptureGearsetModule.GearsetItemIndex, EquippedSlotSnapshot> map = [];
        foreach (EquippedSlotSnapshot slot in equippedSlots)
            map[slot.Slot] = slot;

        List<RankedGearSlot> ranked = [];
        for (int i = 0; i < CombatGearSlots.Length; i++)
        {
            RaptureGearsetModule.GearsetItemIndex slotIndex = CombatGearSlots[i];
            if (blocked.Contains(slotIndex))
                continue;

            uint itemId = 0;
            uint itemLevel = 0;
            if (map.TryGetValue(slotIndex, out EquippedSlotSnapshot snap))
            {
                itemId = snap.ItemId;
                itemLevel = snap.ItemId != 0 ? snap.ItemLevel : 0;
            }

            ranked.Add(new RankedGearSlot(slotIndex, itemId, itemLevel, i));
        }

        ranked.Sort((a, b) =>
        {
            int cmp = a.CurrentItemLevel.CompareTo(b.CurrentItemLevel);
            return cmp != 0 ? cmp : a.SlotOrder.CompareTo(b.SlotOrder);
        });
        return ranked;
    }

    internal static uint GetPrimaryStatParamId(Job job) => job switch
    {
        Job.GLA or Job.MRD or Job.PLD or Job.WAR or Job.DRK or Job.GNB => 1u,
        Job.PGL or Job.LNC or Job.MNK or Job.DRG or Job.SAM or Job.RPR => 1u,
        Job.ARC or Job.BRD or Job.ROG or Job.NIN or Job.MCH or Job.DNC or Job.VPR => 2u,
        Job.THM or Job.BLM or Job.ACN or Job.SMN or Job.RDM or Job.BLU or Job.PCT => 4u,
        Job.CNJ or Job.WHM or Job.SCH or Job.AST or Job.SGE => 5u,
        _ => 0u
    };

    internal static bool IsDoHOrDoLStat(uint baseParamId) =>
        baseParamId is >= 10 and <= 11 or >= 70 and <= 73;

    internal static bool CanJobEquip(ClassJobCategory category, Job job) => job switch
    {
        Job.GLA => category.GLA,
        Job.PGL => category.PGL,
        Job.MRD => category.MRD,
        Job.LNC => category.LNC,
        Job.ARC => category.ARC,
        Job.CNJ => category.CNJ,
        Job.THM => category.THM,
        Job.PLD => category.PLD,
        Job.MNK => category.MNK,
        Job.WAR => category.WAR,
        Job.DRG => category.DRG,
        Job.BRD => category.BRD,
        Job.WHM => category.WHM,
        Job.BLM => category.BLM,
        Job.ACN => category.ACN,
        Job.SMN => category.SMN,
        Job.SCH => category.SCH,
        Job.ROG => category.ROG,
        Job.NIN => category.NIN,
        Job.MCH => category.MCH,
        Job.DRK => category.DRK,
        Job.AST => category.AST,
        Job.SAM => category.SAM,
        Job.RDM => category.RDM,
        Job.BLU => category.BLU,
        Job.GNB => category.GNB,
        Job.DNC => category.DNC,
        Job.RPR => category.RPR,
        Job.SGE => category.SGE,
        Job.VPR => category.VPR,
        Job.PCT => category.PCT,
        _ => false
    };

    internal static bool CanEquipInSlot(EquipSlotCategory esc, RaptureGearsetModule.GearsetItemIndex slot, bool requireTwoHandedMainHand) => slot switch
    {
        RaptureGearsetModule.GearsetItemIndex.MainHand => esc.MainHand > 0 && (!requireTwoHandedMainHand || esc.OffHand < 0),
        RaptureGearsetModule.GearsetItemIndex.OffHand => esc.OffHand > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Head => esc.Head > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Body => esc.Body > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Hands => esc.Gloves > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Legs => esc.Legs > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Feet => esc.Feet > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Ears => esc.Ears > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Neck => esc.Neck > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.Wrists => esc.Wrists > 0 && !HasNegativeSlotRestriction(esc),
        RaptureGearsetModule.GearsetItemIndex.RingRight or RaptureGearsetModule.GearsetItemIndex.RingLeft => (esc.FingerL > 0 || esc.FingerR > 0) && !HasNegativeSlotRestriction(esc),
        _ => false
    };

    private static bool HasNegativeSlotRestriction(EquipSlotCategory esc) =>
        esc.Head < 0 || esc.Body < 0 || esc.Gloves < 0 || esc.Legs < 0 || esc.Feet < 0 ||
        esc.Ears < 0 || esc.Neck < 0 || esc.Wrists < 0 || esc.FingerL < 0 || esc.FingerR < 0;

    internal static void SortCandidates(List<VendorGearCandidate> candidates)
    {
        candidates.Sort((a, b) =>
        {
            int cmp = b.HasPrimaryStat.CompareTo(a.HasPrimaryStat);
            if (cmp != 0) return cmp;
            cmp = b.ItemLevel.CompareTo(a.ItemLevel);
            if (cmp != 0) return cmp;
            cmp = a.PriceGil.CompareTo(b.PriceGil);
            return cmp != 0 ? cmp : a.ItemId.CompareTo(b.ItemId);
        });
    }

    internal static OmniOperationRequestResult ParseOperationRequest(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            return new OmniOperationRequestResult(
                obj.Value<bool?>("available") == true,
                obj.Value<bool?>("accepted") == true,
                obj.Value<string>("error"),
                obj.Value<string>("operationID"));
        }
        catch
        {
            return default;
        }
    }

    internal static OmniOperationStateResult ParseOperationStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            JObject? op = obj["operation"] as JObject;
            return new OmniOperationStateResult(
                obj.Value<bool?>("available") == true,
                obj.Value<bool?>("found") == true,
                obj.Value<string>("error"),
                op?.Value<string>("state"),
                op?.Value<string>("error"));
        }
        catch
        {
            return default;
        }
    }

    internal static OmniNpcShopStatusResult ParseNpcShopStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            bool available = ReadBool(obj, "available") == true && ReadBool(obj, "canExecute") != false;
            bool isBusy = ReadBool(obj, "busy") ?? ReadBool(obj, "isBusy") ?? false;
            string? statusKey = ReadString(obj, "statusKey");
            return new OmniNpcShopStatusResult(available, isBusy, statusKey);
        }
        catch
        {
            return default;
        }
    }

    internal static OmniNpcShopSourcesResult ParseNpcShopSources(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new OmniNpcShopSourcesResult(false, false, []);

        try
        {
            JObject obj = JObject.Parse(json);
            bool available = ReadBool(obj, "available") == true && ReadBool(obj, "canExecute") != false;
            string? state = ReadString(obj, "state");
            bool isBuilding = string.Equals(state, "Building", StringComparison.OrdinalIgnoreCase);
            JArray? sourcesArr = ReadArray(obj, "sources");
            List<OmniNpcShopSource> list = [];

            if (sourcesArr != null)
            {
                foreach (JToken token in sourcesArr)
                {
                    if (token is not JObject srcObj)
                        continue;

                    uint vendorId = ReadUInt(srcObj, "vendorID") ?? 0;
                    string? name = ReadString(srcObj, "name");
                    string? shopName = ReadString(srcObj, "shopName");
                    JArray? costsArr = ReadArray(srcObj, "costs") ?? ReadArray(srcObj, "costInfos");
                    JObject? locObj = ReadObject(srcObj, "location");

                    uint? gilCost = null;
                    if (costsArr != null)
                    {
                        foreach (JToken costToken in costsArr)
                        {
                            if (costToken is not JObject costObj)
                                continue;

                            uint itemId = ReadUInt(costObj, "itemID") ?? 0;
                            uint? qty = ReadUInt(costObj, "quantity") ?? ReadUInt(costObj, "cost");
                            if (itemId == 1 && qty is > 0)
                                gilCost = gilCost.HasValue ? Math.Min(gilCost.Value, qty.Value) : qty.Value;
                        }
                    }

                    uint? territoryId = locObj != null ? ReadUInt(locObj, "territoryID") : null;
                    list.Add(new OmniNpcShopSource(vendorId, name, shopName, gilCost, territoryId));
                }
            }

            return new OmniNpcShopSourcesResult(available, isBuilding, list);
        }
        catch
        {
            return new OmniNpcShopSourcesResult(false, false, []);
        }
    }

    internal static OmniNpcShopSource? SelectBestGilVendor(
        OmniNpcShopSourcesResult sources,
        IReadOnlySet<uint> validGilVendorIds,
        uint currentTerritoryId,
        uint currentGil,
        Func<uint, bool> isTerritoryAccessible,
        Func<uint, bool> isCityTerritory)
    {
        if (!sources.Available || sources.Sources.Count == 0)
            return null;

        OmniNpcShopSource? best = null;
        int bestPriority = int.MaxValue;
        foreach (OmniNpcShopSource source in sources.Sources)
        {
            if (source.VendorId == 0 || !validGilVendorIds.Contains(source.VendorId))
                continue;
            if (source.GilCost is not > 0 || source.GilCost.Value > currentGil)
                continue;
            if (source.TerritoryId is not > 0)
                continue;

            uint territoryId = source.TerritoryId.Value;
            if (!isTerritoryAccessible(territoryId))
                continue;

            int priority = territoryId == currentTerritoryId ? 0 : (isCityTerritory(territoryId) ? 1 : 2);
            if (!best.HasValue ||
                priority < bestPriority ||
                (priority == bestPriority && source.GilCost.Value < best.Value.GilCost!.Value) ||
                (priority == bestPriority && source.GilCost.Value == best.Value.GilCost!.Value && source.VendorId < best.Value.VendorId))
            {
                best = source;
                bestPriority = priority;
            }
        }

        return best;
    }

    private static bool? ReadBool(JObject obj, string name) =>
        obj.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out JToken? tok) && tok.Type == JTokenType.Boolean
            ? tok.Value<bool>()
            : null;

    private static uint? ReadUInt(JObject obj, string name)
    {
        if (obj.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out JToken? tok) && tok.Type == JTokenType.Integer)
        {
            long val = tok.Value<long>();
            return val is >= 0 and <= uint.MaxValue ? (uint)val : null;
        }
        return null;
    }

    private static string? ReadString(JObject obj, string name) =>
        obj.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out JToken? tok) && tok.Type == JTokenType.String
            ? tok.Value<string>()
            : null;

    private static JArray? ReadArray(JObject obj, string name) =>
        obj.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out JToken? tok) ? tok as JArray : null;

    private static JObject? ReadObject(JObject obj, string name) =>
        obj.TryGetValue(name, StringComparison.OrdinalIgnoreCase, out JToken? tok) ? tok as JObject : null;
}
