using System;
using System.Collections.Generic;
using AutoDuty.Configurations;
using AutoDuty.IPC;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace AutoDuty.Helpers;

public unsafe class AutoEquipHelper : ActiveHelperBase<AutoEquipHelper, AutoEquipLoopActionConfig>
{
    private enum PendingMoveKind
    {
        None,
        Equip,
        Unequip,
        FreeArmorySlot
    }

    [Flags]
    private enum AutoEquipState
    {
        None = 0,
        Setting_Up = 1 << 0,
        Equipping = 1 << 1,
        Updating_Gearset = 1 << 2,
        Getting_Recommended_Gear = 1 << 3,
        Recommended_Gear_Need_Second_Pass = 1 << 4,
        Updating_Gearset_Second_Pass = 1 << 5,
        Getting_Recommended_Gear_Second_Pass = 1 << 6,
    }

    private const int MAX_RETRIES = 3;
    private const int RETRY_DELAY_MS = 1000;

    private GearsetUpdateSource source;
    private bool useOmniRecommendedGear;
    private OmniOperationRunner? omniRunner;
    private int operationTimeout;
    private long startedAt;
    private int gearsetIndex;
    private uint classJobId;
    private bool completed;
    private bool stopping;
    private int retryCount;
    private long retryAt;

    private readonly uint[] expectedItems = new uint[14];
    private RaptureGearsetModule.GearsetItem[]? stylistTargets;

    private long pendingSince;
    private PendingMoveKind pendingKind;
    private InventoryType pendingSourceInventory;
    private ushort pendingSourceSlot;
    private InventoryType pendingInventory;
    private ushort pendingSlot;
    private RaptureGearsetModule.GearsetItemIndex pendingEquipSlot;
    private uint pendingItemId;

    private AutoEquipState statesExecuted = AutoEquipState.None;
    private List<(uint ItemId, InventoryType? SourceInventory, byte? SourceInventorySlot, RaptureGearsetModule.GearsetItemIndex TargetSlot)>? gearsetRecommendations;
    private int recommendationIndex;

    public override string[]? Commands { get; init; } = ["autoequip", "equiprec"];
    public override string? CommandDescription { get; init; } = "Equips recommended gear";

    public override string Name => nameof(AutoEquipHelper);
    public override string DisplayName => "Equip Recommended Gear";

    protected override int TimeOut { get; set; } = 0;

    internal override void Start()
    {
        if (State == ActionState.Running)
            return;

        this.stopping = false;
        this.completed = false;
        this.useOmniRecommendedGear = false;
        this.omniRunner = null;
        this.statesExecuted = AutoEquipState.None;
        this.recommendationIndex = 0;
        this.gearsetRecommendations = null;
        this.stylistTargets = null;
        Array.Clear(this.expectedItems);
        this.pendingSince = 0;
        this.pendingKind = PendingMoveKind.None;
        this.retryCount = 0;
        this.retryAt = 0;
        this.startedAt = Environment.TickCount64;

        switch (this.ActionConfig.RecommendedGearSource)
        {
            case GearsetUpdateSource.Gearsetter:
                if (!Gearsetter_IPCSubscriber.IsEnabled)
                {
                    this.Fail("ProviderUnavailable", this.ActionConfig.RecommendedGearSource.ToCustomString());
                    return;
                }
                this.operationTimeout = 30_000;
                this.source = GearsetUpdateSource.Gearsetter;
                break;

            case GearsetUpdateSource.Stylist:
                if (!Stylist_IPCSubscriber.IsEnabled)
                {
                    this.Fail("ProviderUnavailable", this.ActionConfig.RecommendedGearSource.ToCustomString());
                    return;
                }
                this.operationTimeout = 30_000;
                this.source = GearsetUpdateSource.Stylist;
                break;

            default:
                this.source = GearsetUpdateSource.Vanilla;
                this.useOmniRecommendedGear = OmniToolbox_IPCSubscriber.IsEnabled;
                this.operationTimeout = this.useOmniRecommendedGear ? 30_000 : 15_000;
                if (this.useOmniRecommendedGear)
                {
                    this.omniRunner = new OmniOperationRunner(
                        "OmniAutoRecommendedGearPoll",
                        OmniToolbox_IPCSubscriber.StartAutoRecommendedGearAsync,
                        OmniToolbox_IPCSubscriber.GetAutoRecommendedGearOperationAsync,
                        OmniToolbox_IPCSubscriber.CancelAutoRecommendedGearAsync);
                }
                break;
        }

        if (!Player.Available)
        {
            this.Fail("Unavailable");
            return;
        }

        RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
        if (gearsetModule == null)
        {
            this.Fail("Unavailable");
            return;
        }

        this.gearsetIndex = gearsetModule->CurrentGearsetIndex;
        this.classJobId = Player.ClassJob.RowId;
        if (this.source != GearsetUpdateSource.Vanilla && !gearsetModule->IsValidGearset(this.gearsetIndex))
        {
            this.Fail("InvalidGearset");
            return;
        }

        base.Start();
    }

    protected override void HelperUpdate(IFramework framework)
    {
        if (this.stopping)
            return;

        try
        {
            if (this.retryAt != 0)
            {
                if (Environment.TickCount64 < this.retryAt)
                    return;

                this.retryAt = 0;
                this.startedAt = Environment.TickCount64;
                this.pendingSince = 0;
                this.pendingKind = PendingMoveKind.None;
                this.recommendationIndex = 0;
                this.gearsetRecommendations = null;
                if (this.source == GearsetUpdateSource.Vanilla)
                {
                    Array.Clear(this.expectedItems);
                    if (this.useOmniRecommendedGear)
                        this.omniRunner?.Reset();
                }

                this.statesExecuted = this.source switch
                {
                    GearsetUpdateSource.Gearsetter => AutoEquipState.Updating_Gearset,
                    GearsetUpdateSource.Stylist when this.stylistTargets != null => AutoEquipState.Updating_Gearset,
                    _ => AutoEquipState.None
                };
            }

            if (Environment.TickCount64 - this.startedAt >= this.operationTimeout)
            {
                this.Fail("TimedOut");
                return;
            }

            if (!Player.Available)
                return;

            RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
            if (gearsetModule == null)
                return;

            if (Player.ClassJob.RowId != this.classJobId || gearsetModule->CurrentGearsetIndex != this.gearsetIndex)
            {
                this.Fail("GearsetChanged");
                return;
            }

            if (this.useOmniRecommendedGear && this.omniRunner != null)
            {
                if (!PlayerHelper.IsReadyFull || PlayerHelper.InCombat)
                    return;

                if (this.omniRunner.Update())
                {
                    if (this.omniRunner.Succeeded)
                    {
                        this.Complete();
                    }
                    else
                    {
                        Svc.Log.Warning($"{this.Name}: OmniToolbox.AutoRecommendedGear returned {this.omniRunner.FailureReason ?? "failed"}; falling back to native equip check");
                        this.useOmniRecommendedGear = false;
                        this.omniRunner = null;
                        this.statesExecuted = AutoEquipState.None;
                    }
                }
                return;
            }

            if (!this.CheckPendingMove() || !PlayerHelper.IsReadyFull || PlayerHelper.InCombat)
                return;

            switch (this.source)
            {
                case GearsetUpdateSource.Vanilla:
                    this.AutoEquipUpdate();
                    break;
                case GearsetUpdateSource.Gearsetter:
                    this.AutoEquipGearSetterUpdate();
                    break;
                case GearsetUpdateSource.Stylist:
                    this.AutoEquipStylistUpdate();
                    break;
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, $"{this.Name}: equipment update failed");
            this.Fail("UnexpectedError");
        }
    }

    internal override void Stop()
    {
        if (this.stopping)
            return;

        this.stopping = true;
        this.omniRunner?.CancelIfRunning();
        this.omniRunner = null;
        base.Stop();

        if (this.completed && Player.Available)
        {
            RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
            if (gearsetModule != null && gearsetModule->CurrentGearsetIndex == this.gearsetIndex && gearsetModule->IsValidGearset(this.gearsetIndex))
                gearsetModule->UpdateGearset(this.gearsetIndex);
            PortraitHelper.Invoke();
        }

        this.statesExecuted = AutoEquipState.None;
        this.recommendationIndex = 0;
        this.gearsetRecommendations = null;
        this.stylistTargets = null;
        this.pendingSince = 0;
        this.pendingKind = PendingMoveKind.None;
        this.retryAt = 0;
    }

    private void Complete()
    {
        this.completed = true;
        this.Stop();
    }

    private void Fail(string reason, params object[] args)
    {
        if (this.stopping)
            return;

        string message = Loc.Get($"LoopActions.AutoEquip.{reason}", args);
        if (State == ActionState.Running && this.retryCount < MAX_RETRIES && reason is not ("GearsetChanged" or "ProviderUnavailable" or "InvalidGearset"))
        {
            this.retryCount++;
            this.retryAt = Environment.TickCount64 + RETRY_DELAY_MS;
            Svc.Log.Warning($"{this.Name}: {Loc.Get("LoopActions.AutoEquip.Retrying", this.retryCount, MAX_RETRIES, message)}");
            return;
        }

        string skipped = Loc.Get("LoopActions.AutoEquip.Skipped", this.retryCount, message);
        Svc.Log.Error($"{this.Name}: {skipped}");
        Svc.Chat.PrintError($"[AutoDuty] {skipped}");
        this.Stop();
        Svc.Toasts.ShowError(skipped);
    }

    private bool CheckPendingMove()
    {
        if (this.pendingSince == 0)
            return true;

        InventoryManager* manager = InventoryManager.Instance();
        InventoryContainer* equippedContainer = manager->GetInventoryContainer(InventoryType.EquippedItems);
        InventoryContainer* targetContainer = manager->GetInventoryContainer(this.pendingInventory);

        bool confirmed = false;
        if (this.pendingKind == PendingMoveKind.FreeArmorySlot)
        {
            InventoryContainer* sourceContainer = manager->GetInventoryContainer(this.pendingSourceInventory);
            if (sourceContainer != null && sourceContainer->IsLoaded && targetContainer != null && targetContainer->IsLoaded)
            {
                InventoryItem* srcSlot = sourceContainer->GetInventorySlot(this.pendingSourceSlot);
                InventoryItem* dstSlot = targetContainer->GetInventorySlot(this.pendingSlot);
                confirmed = srcSlot->IsEmpty() && dstSlot->GetItemId() == this.pendingItemId;
            }
        }
        else if (equippedContainer != null && equippedContainer->IsLoaded && targetContainer != null && targetContainer->IsLoaded)
        {
            InventoryItem* equipSlot = equippedContainer->GetInventorySlot((int)this.pendingEquipSlot);
            InventoryItem* dstSlot = targetContainer->GetInventorySlot(this.pendingSlot);
            confirmed = this.pendingKind == PendingMoveKind.Unequip
                ? equipSlot->IsEmpty() && dstSlot->GetItemId() == this.pendingItemId
                : equipSlot->GetItemId() == this.pendingItemId;
        }

        if (confirmed)
        {
            this.pendingSince = 0;
            this.pendingKind = PendingMoveKind.None;
            return true;
        }

        if (Environment.TickCount64 - this.pendingSince >= 3000)
        {
            uint equippedId = equippedContainer != null && equippedContainer->IsLoaded ? equippedContainer->GetInventorySlot((int)this.pendingEquipSlot)->GetItemId() : 0;
            uint locationId = targetContainer != null && targetContainer->IsLoaded ? targetContainer->GetInventorySlot(this.pendingSlot)->GetItemId() : 0;
            Svc.Log.Warning($"{this.Name}: equipment request unconfirmed; kind={this.pendingKind}, slot={this.pendingEquipSlot}, expected={this.pendingItemId}, equipped={equippedId}, source={this.pendingSourceInventory}/{this.pendingSourceSlot}, location={this.pendingInventory}/{this.pendingSlot}, locationItem={locationId}, retry={this.retryCount}/{MAX_RETRIES}");
            this.Fail(this.pendingKind == PendingMoveKind.Equip ? "EquipFailed" : "MoveFailed", this.pendingEquipSlot.ToCustomString());
        }

        return false;
    }

    private bool TryFreeArmorySlot(RaptureGearsetModule.GearsetItemIndex targetSlot, InventoryType armory, uint excludeItemId = 0)
    {
        (InventoryType bagType, ushort bagSlot) = InventoryHelper.GetFirstAvailableSlot(InventoryHelper.Bag);
        if (bagType == InventoryType.Invalid)
        {
            this.Fail("NoBagSpace", targetSlot.ToCustomString());
            return false;
        }

        if (!InventoryHelper.TryFindArmoryEvictionSlot(armory, out ushort armorySlot, out uint itemId, excludeItemId))
        {
            this.Fail("MoveFailed", targetSlot.ToCustomString());
            return false;
        }

        this.pendingKind = PendingMoveKind.FreeArmorySlot;
        this.pendingSourceInventory = armory;
        this.pendingSourceSlot = armorySlot;
        this.pendingInventory = bagType;
        this.pendingSlot = bagSlot;
        this.pendingEquipSlot = targetSlot;
        this.pendingItemId = itemId;
        this.pendingSince = Environment.TickCount64;
        this.DebugLog($"Moving armory item {itemId} from {armory}/{armorySlot} to {bagType}/{bagSlot} to free space for {targetSlot}");
        InventoryManager.Instance()->MoveItemSlot(armory, armorySlot, bagType, bagSlot, true);
        return true;
    }

    private bool TryEquipItem(InventoryType sourceInventory, ushort sourceSlot, RaptureGearsetModule.GearsetItemIndex targetSlot)
    {
        InventoryManager* manager = InventoryManager.Instance();
        InventoryItem* srcItem = manager->GetInventoryContainer(sourceInventory)->GetInventorySlot(sourceSlot);
        InventoryItem* equippedItem = manager->GetInventoryContainer(InventoryType.EquippedItems)->GetInventorySlot((int)targetSlot);
        InventoryType armoryInventory = GetArmoryInventory(targetSlot);

        bool fromBag = Array.IndexOf(InventoryHelper.Bag, sourceInventory) >= 0;
        bool armoryFull = InventoryHelper.GetFirstAvailableSlot(armoryInventory) == ushort.MaxValue;
        bool moveOldToBag = (fromBag && armoryFull) || (this.source == GearsetUpdateSource.Gearsetter && this.ActionConfig.GearsetterOldToInventory);

        if (fromBag && armoryFull && targetSlot == RaptureGearsetModule.GearsetItemIndex.MainHand && !equippedItem->IsEmpty())
        {
            this.TryFreeArmorySlot(targetSlot, armoryInventory, srcItem->GetItemId());
            return false;
        }

        if (moveOldToBag && targetSlot != RaptureGearsetModule.GearsetItemIndex.MainHand && !equippedItem->IsEmpty())
        {
            (InventoryType bagType, ushort bagSlot) = InventoryHelper.GetFirstAvailableSlot(InventoryHelper.Bag);
            if (bagType == InventoryType.Invalid)
            {
                this.Fail("NoBagSpace", targetSlot.ToCustomString());
                return false;
            }

            this.pendingKind = PendingMoveKind.Unequip;
            this.pendingSourceInventory = InventoryType.EquippedItems;
            this.pendingSourceSlot = (ushort)targetSlot;
            this.pendingInventory = bagType;
            this.pendingSlot = bagSlot;
            this.pendingEquipSlot = targetSlot;
            this.pendingItemId = equippedItem->GetItemId();
            this.pendingSince = Environment.TickCount64;
            this.DebugLog($"Moving old equipment {this.pendingItemId} from {targetSlot} to {bagType}/{bagSlot}");
            manager->MoveItemSlot(InventoryType.EquippedItems, (ushort)targetSlot, bagType, bagSlot, true);
            return false;
        }

        this.pendingKind = PendingMoveKind.Equip;
        this.pendingSourceInventory = sourceInventory;
        this.pendingSourceSlot = sourceSlot;
        this.pendingInventory = sourceInventory;
        this.pendingSlot = sourceSlot;
        this.pendingEquipSlot = targetSlot;
        this.pendingItemId = srcItem->GetItemId();
        this.pendingSince = Environment.TickCount64;
        this.DebugLog($"Equipping {this.pendingItemId} from {sourceInventory}/{sourceSlot} to {targetSlot}");
        manager->MoveItemSlot(sourceInventory, sourceSlot, InventoryType.EquippedItems, (ushort)targetSlot, true);
        return true;
    }

    internal static InventoryType GetArmoryInventory(RaptureGearsetModule.GearsetItemIndex slot) => slot switch
    {
        RaptureGearsetModule.GearsetItemIndex.MainHand => InventoryType.ArmoryMainHand,
        RaptureGearsetModule.GearsetItemIndex.OffHand => InventoryType.ArmoryOffHand,
        RaptureGearsetModule.GearsetItemIndex.Head => InventoryType.ArmoryHead,
        RaptureGearsetModule.GearsetItemIndex.Body => InventoryType.ArmoryBody,
        RaptureGearsetModule.GearsetItemIndex.Hands => InventoryType.ArmoryHands,
        RaptureGearsetModule.GearsetItemIndex.Legs => InventoryType.ArmoryLegs,
        RaptureGearsetModule.GearsetItemIndex.Feet => InventoryType.ArmoryFeets,
        RaptureGearsetModule.GearsetItemIndex.Ears => InventoryType.ArmoryEar,
        RaptureGearsetModule.GearsetItemIndex.Neck => InventoryType.ArmoryNeck,
        RaptureGearsetModule.GearsetItemIndex.Wrists => InventoryType.ArmoryWrist,
        RaptureGearsetModule.GearsetItemIndex.RingRight or RaptureGearsetModule.GearsetItemIndex.RingLeft => InventoryType.ArmoryRings,
        _ => InventoryType.Invalid
    };

    private void AutoEquipUpdate()
    {
        if (!EzThrottler.Throttle(this.Name, 250) || RecommendEquipModule.Instance()->IsUpdating)
            return;

        if (!this.statesExecuted.HasFlag(AutoEquipState.Setting_Up))
        {
            this.DebugLog("RecommendEquipModule - SetupForClassJob");
            if (!RecommendEquipModule.Instance()->SetupForClassJob((byte)Player.ClassJob.RowId))
                this.Fail("SetupFailed");
            else
                this.statesExecuted |= AutoEquipState.Setting_Up;
        }
        else if (!this.statesExecuted.HasFlag(AutoEquipState.Equipping))
        {
            this.DebugLog("RecommendEquipModule - EquipRecommendedGear");
            InventoryItem* recMainHand = RecommendEquipModule.Instance()->RecommendedItems[0].Value;
            if (recMainHand != null && Array.IndexOf(InventoryHelper.Bag, recMainHand->Container) >= 0 &&
                InventoryHelper.GetFirstAvailableSlot(InventoryType.ArmoryMainHand) == ushort.MaxValue)
            {
                InventoryItem* curMainHand = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->GetInventorySlot(0);
                if (curMainHand != null && !curMainHand->IsEmpty() && curMainHand->GetItemId() != recMainHand->GetItemId())
                {
                    this.TryFreeArmorySlot(RaptureGearsetModule.GearsetItemIndex.MainHand, InventoryType.ArmoryMainHand, recMainHand->GetItemId());
                    return;
                }
            }

            for (int i = 0; i < this.expectedItems.Length; i++)
            {
                InventoryItem* rec = RecommendEquipModule.Instance()->RecommendedItems[i].Value;
                if (rec != null)
                    this.expectedItems[i] = rec->GetItemId();
            }

            RecommendEquipModule.Instance()->EquipRecommendedGear();
            this.statesExecuted |= AutoEquipState.Equipping;
        }
        else if (this.ExpectedItemsEquipped())
        {
            this.Complete();
        }
    }

    private bool ExpectedItemsEquipped()
    {
        InventoryContainer* equipped = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems);
        for (int i = 0; i < this.expectedItems.Length; i++)
        {
            if (i is 11 or 12)
                continue;
            if (this.expectedItems[i] != 0 && equipped->GetInventorySlot(i)->GetItemId() != this.expectedItems[i])
                return false;
        }

        uint ringR = equipped->GetInventorySlot(11)->GetItemId();
        uint ringL = equipped->GetInventorySlot(12)->GetItemId();
        return ((this.expectedItems[11] == 0 || ringR == this.expectedItems[11]) && (this.expectedItems[12] == 0 || ringL == this.expectedItems[12])) ||
               ((this.expectedItems[11] == 0 || ringL == this.expectedItems[11]) && (this.expectedItems[12] == 0 || ringR == this.expectedItems[12]));
    }

    private void AutoEquipGearSetterUpdate()
    {
        if (!EzThrottler.Check("AutoEquipGearSetter"))
            return;

        EzThrottler.Throttle("AutoEquipGearSetter", 50);

        if (!this.statesExecuted.HasFlag(AutoEquipState.Updating_Gearset))
        {
            this.DebugLog("RaptureGearsetModule - UpdateGearset");
            RaptureGearsetModule.Instance()->UpdateGearset(RaptureGearsetModule.Instance()->CurrentGearsetIndex);
            this.statesExecuted |= AutoEquipState.Updating_Gearset;
            EzThrottler.Throttle("AutoEquipGearSetter", 500, true);
        }
        else if (!this.statesExecuted.HasFlag(AutoEquipState.Getting_Recommended_Gear))
        {
            this.DebugLog("Gearsetter_IPCSubscriber - GetRecommendationsForGearset");
            this.gearsetRecommendations = Gearsetter_IPCSubscriber.GetRecommendationsForGearset((byte)RaptureGearsetModule.Instance()->CurrentGearsetIndex);
            if (this.CaptureGearsetterTargets())
                this.statesExecuted |= AutoEquipState.Getting_Recommended_Gear;
        }
        else if (this.gearsetRecommendations != null && this.recommendationIndex < this.gearsetRecommendations.Count)
        {
            (uint itemId, InventoryType? sourceInv, byte? sourceSlot, RaptureGearsetModule.GearsetItemIndex targetSlot) = this.gearsetRecommendations[this.recommendationIndex];
            this.DebugLog($"Equip item {itemId} in {targetSlot} from {sourceInv} (slot {sourceSlot})");

            if (sourceInv.HasValue && sourceSlot.HasValue)
            {
                if (!InventoryHelper.GetExcelItem(itemId).HasValue)
                {
                    this.Fail("MissingItem", itemId, targetSlot.ToCustomString());
                    return;
                }

                if (InventoryManager.Instance()->GetInventoryContainer(sourceInv.Value)->Items[sourceSlot.Value].ItemId != itemId)
                {
                    if (this.statesExecuted.HasFlag(AutoEquipState.Getting_Recommended_Gear_Second_Pass))
                    {
                        this.Fail("MissingItem", itemId, targetSlot.ToCustomString());
                    }
                    else
                    {
                        this.DebugLog("Item in slot does not match expected item");
                        this.statesExecuted |= AutoEquipState.Recommended_Gear_Need_Second_Pass;
                        this.recommendationIndex++;
                    }
                }
                else if (this.TryEquipItem(sourceInv.Value, sourceSlot.Value, targetSlot))
                {
                    this.recommendationIndex++;
                }
            }
            else
            {
                this.recommendationIndex++;
            }
        }
        else if (this.statesExecuted.HasFlag(AutoEquipState.Recommended_Gear_Need_Second_Pass) && !this.statesExecuted.HasFlag(AutoEquipState.Updating_Gearset_Second_Pass))
        {
            this.DebugLog("RaptureGearsetModule - UpdateGearsetSecondPass");
            RaptureGearsetModule.Instance()->UpdateGearset(RaptureGearsetModule.Instance()->CurrentGearsetIndex);
            this.statesExecuted |= AutoEquipState.Updating_Gearset_Second_Pass;
            EzThrottler.Throttle("AutoEquipGearSetter", 500, true);
        }
        else if (this.statesExecuted.HasFlag(AutoEquipState.Recommended_Gear_Need_Second_Pass) && !this.statesExecuted.HasFlag(AutoEquipState.Getting_Recommended_Gear_Second_Pass))
        {
            this.DebugLog("Gearsetter_IPCSubscriber - GetRecommendationsForGearset");
            this.gearsetRecommendations = Gearsetter_IPCSubscriber.GetRecommendationsForGearset((byte)RaptureGearsetModule.Instance()->CurrentGearsetIndex);
            if (this.CaptureGearsetterTargets())
            {
                this.recommendationIndex = 0;
                this.statesExecuted |= AutoEquipState.Getting_Recommended_Gear_Second_Pass;
            }
        }
        else
        {
            this.DebugLog("Gearsetter doesn't recommend any more");
            if (this.ExpectedItemsEquipped())
                this.Complete();
            else
                this.Fail("VerificationFailed");
        }
    }

    private bool CaptureGearsetterTargets()
    {
        if (this.gearsetRecommendations == null)
        {
            this.Fail("ProviderUnavailable", "Gearsetter");
            return false;
        }

        foreach ((uint itemId, InventoryType? sourceInv, byte? sourceSlot, RaptureGearsetModule.GearsetItemIndex targetSlot) in this.gearsetRecommendations)
        {
            uint resolvedId = itemId;
            if (sourceInv.HasValue && sourceSlot.HasValue)
            {
                InventoryItem* slot = InventoryManager.Instance()->GetInventoryContainer(sourceInv.Value)->GetInventorySlot(sourceSlot.Value);
                if (slot->ItemId == itemId)
                    resolvedId = slot->GetItemId();
            }
            else
            {
                InventoryItem* slot = InventoryManager.Instance()->GetInventoryContainer(InventoryType.EquippedItems)->GetInventorySlot((int)targetSlot);
                if (slot->ItemId == itemId)
                    resolvedId = slot->GetItemId();
            }

            this.expectedItems[(int)targetSlot] = resolvedId;
        }

        return true;
    }

    private void AutoEquipStylistUpdate()
    {
        if (!EzThrottler.Throttle("AutoEquip_Stylist", 250))
            return;

        switch (this.statesExecuted)
        {
            case AutoEquipState.None:
                if (!Stylist_IPCSubscriber.IsBusy)
                    this.statesExecuted = AutoEquipState.Setting_Up;
                break;

            case AutoEquipState.Setting_Up:
                this.DebugLog("RaptureGearsetModule - UpdateGearset");
                RaptureGearsetModule.Instance()->UpdateGearset(RaptureGearsetModule.Instance()->CurrentGearsetIndex);
                this.statesExecuted = AutoEquipState.Equipping;
                EzThrottler.Throttle("AutoEquip_Stylist", 500, true);
                break;

            case AutoEquipState.Equipping:
                this.DebugLog("Stylist - UpdateCurrentGearset");
                Stylist_IPCSubscriber.UpdateCurrentGearsetEx(true, true);
                RaptureGearsetModule.GearsetEntry* entry = RaptureGearsetModule.Instance()->GetGearset(this.gearsetIndex);
                this.stylistTargets = entry->Items.ToArray();
                for (int i = 0; i < this.stylistTargets.Length; i++)
                    this.expectedItems[i] = this.stylistTargets[i].ItemId;
                this.statesExecuted = AutoEquipState.Updating_Gearset;
                break;

            case AutoEquipState.Updating_Gearset:
                if (!Stylist_IPCSubscriber.IsBusy)
                    this.statesExecuted = AutoEquipState.Getting_Recommended_Gear;
                break;

            case AutoEquipState.Getting_Recommended_Gear:
                this.RecoverStylistEquipment();
                break;

            default:
                this.Fail("UnexpectedError");
                break;
        }
    }

    private void RecoverStylistEquipment()
    {
        if (this.stylistTargets == null)
        {
            this.Fail("UnexpectedError");
            return;
        }

        if (this.ExpectedItemsEquipped())
        {
            this.Complete();
            return;
        }

        InventoryManager* manager = InventoryManager.Instance();
        while (this.recommendationIndex < this.stylistTargets.Length)
        {
            int idx = this.recommendationIndex;
            RaptureGearsetModule.GearsetItem targetItem = this.stylistTargets[idx];
            if (targetItem.ItemId == 0 || idx == 5 ||
                manager->GetInventoryContainer(InventoryType.EquippedItems)->GetInventorySlot(idx)->GetItemId() == targetItem.ItemId)
            {
                this.recommendationIndex++;
                continue;
            }

            RaptureGearsetModule.GearsetItemIndex targetSlot = (RaptureGearsetModule.GearsetItemIndex)idx;
            InventoryType[] searchContainers = [GetArmoryInventory(targetSlot), .. InventoryHelper.Bag];
            foreach (InventoryType containerType in searchContainers)
            {
                InventoryContainer* container = manager->GetInventoryContainer(containerType);
                if (container == null || !container->IsLoaded)
                    continue;

                for (int slotIdx = 0; slotIdx < container->Size; slotIdx++)
                {
                    InventoryItem* item = container->GetInventorySlot(slotIdx);
                    if (item->GetItemId() == targetItem.ItemId &&
                        item->GlamourId == targetItem.GlamourId &&
                        item->Stains[0] == targetItem.Stain0Id &&
                        item->Stains[1] == targetItem.Stain1Id &&
                        ((ReadOnlySpan<ushort>)item->Materia).SequenceEqual(targetItem.Materia) &&
                        ((ReadOnlySpan<byte>)item->MateriaGrades).SequenceEqual(targetItem.MateriaGrades))
                    {
                        if (this.TryEquipItem(containerType, (ushort)slotIdx, targetSlot))
                            this.recommendationIndex++;
                        return;
                    }
                }
            }

            this.Fail("MissingItem", targetItem.ItemId, targetSlot.ToCustomString());
            break;
        }
    }
}
