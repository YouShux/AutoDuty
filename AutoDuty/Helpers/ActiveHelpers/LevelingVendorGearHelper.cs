using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AutoDuty.Configurations;
using AutoDuty.IPC;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using ECommons;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace AutoDuty.Helpers;

public unsafe class LevelingVendorGearHelper : ActiveHelperBase<LevelingVendorGearHelper, AutoEquipLoopActionConfig>
{
    private enum VendorBuyState
    {
        CheckStatus,
        EvaluateNeed,
        QuerySources,
        WaitSourcesBuild,
        StartPurchase,
        WaitPurchase,
        EquipPurchased,
        PostEquipSettle
    }

    private enum PendingMoveKind
    {
        None,
        Equip,
        Unequip,
        FreeArmorySlot
    }

    private sealed class CatalogItemRecord
    {
        public uint ItemId { get; init; }
        public string Name { get; init; } = string.Empty;
        public uint ItemLevel { get; init; }
        public byte EquipLevel { get; init; }
        public uint PriceGil { get; init; }
        public bool IsUnique { get; init; }
        public EquipSlotCategory EquipSlotCategory { get; init; }
        public ClassJobCategory ClassJobCategory { get; init; }
        public uint[] BaseParamIds { get; init; } = [];
        public bool IsDoHDoLOnly { get; init; }
        public List<(uint VendorId, uint[] RequiredQuests)> Vendors { get; } = [];
    }

    private sealed class VendorCatalog
    {
        public List<CatalogItemRecord> AllItems { get; } = [];
        public Dictionary<uint, List<uint>> TerritoryAetherytes { get; } = [];
        public HashSet<uint> CityTerritories { get; } = [];
        public HashSet<uint> AccessibleIntendedUseTerritories { get; } = [];
    }

    private const int MAX_PURCHASES = 12;
    private const long BUSY_WAIT_TIMEOUT_MS = 15_000;
    private const long SOURCES_BUILD_TIMEOUT_MS = 15_000;
    private const long OPERATION_TIMEOUT_MS = 120_000;
    private const long EQUIP_READY_TIMEOUT_MS = 15_000;
    private const long PENDING_MOVE_TIMEOUT_MS = 3_000;
    private const long POST_EQUIP_SETTLE_MS = 600;
    private const long SHOP_CLOSE_GRACE_MS = 800;
    private const long READY_WAIT_TIMEOUT_MS = 15_000;
    private const long STOP_CLOSE_TIMEOUT_MS = 5_000;

    private static VendorCatalog? cachedCatalog;

    private VendorBuyState state;
    private bool stopping;
    private uint startClassJobId;
    private int gearsetIndex;
    private int purchasesCompleted;
    private Task<string?>? pendingTask;
    private long stateStartedAt;
    private long operationStartedAt;
    private long equipStartedAt;
    private long settleUntil;
    private long stopStartedAt;
    private string? lastClosingAddonName;
    private int lastClosingAddonAttempts;

    private readonly HashSet<uint> exhaustedItemIds = [];
    private readonly HashSet<(RaptureGearsetModule.GearsetItemIndex Slot, uint ItemId)> completedSlotItems = [];
    private readonly Queue<VendorGearPlanner.VendorGearCandidate> candidateQueue = new();

    private VendorGearPlanner.VendorGearCandidate currentCandidate;
    private uint selectedVendorId;
    private string? currentOperationId;
    private string targetDutyName = string.Empty;
    private uint targetDutyIlvl;

    private long pendingSince;
    private PendingMoveKind pendingKind;
    private InventoryType pendingSourceInventory;
    private ushort pendingSourceSlot;
    private InventoryType pendingInventory;
    private ushort pendingSlot;
    private RaptureGearsetModule.GearsetItemIndex pendingEquipSlot;
    private uint pendingItemId;

    public override string Name => nameof(LevelingVendorGearHelper);
    public override string DisplayName => "Buy Leveling Vendor Gear";
    public override string[]? Commands { get; init; } = ["buygear", "vendorbuy"];
    public override string? CommandDescription { get; init; } = "Buys vendor gear for leveling when item level is below the highest available duty";

    protected override int TimeOut { get; set; } = 0;
    protected override string[] AddonsToClose { get; } = ["SelectYesno", "Shop", "ShopExchangeItem", "ShopExchangeCurrency", "SelectIconString", "SelectString"];

    internal override void Start()
    {
        if (State == ActionState.Running)
            return;

        if (!OmniToolbox_IPCSubscriber.IsEnabled)
        {
            string msg = Loc.Get("LoopActions.AutoEquip.VendorBuyUnavailable");
            Svc.Log.Warning($"{this.Name}: {msg}");
            Svc.Chat.PrintError($"[AutoDuty] {msg}");
            Svc.Toasts.ShowError(msg);
            return;
        }

        if (!Player.Available || InDungeon)
            return;

        RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
        if (gearsetModule == null)
            return;

        this.stopping = false;
        this.startClassJobId = Player.ClassJob.RowId;
        this.gearsetIndex = gearsetModule->CurrentGearsetIndex;
        this.purchasesCompleted = 0;
        this.pendingTask = null;
        this.state = VendorBuyState.CheckStatus;
        this.stateStartedAt = Environment.TickCount64;
        this.operationStartedAt = 0;
        this.equipStartedAt = 0;
        this.settleUntil = 0;
        this.exhaustedItemIds.Clear();
        this.completedSlotItems.Clear();
        this.candidateQueue.Clear();
        this.currentCandidate = default;
        this.selectedVendorId = 0;
        this.currentOperationId = null;
        this.targetDutyName = string.Empty;
        this.targetDutyIlvl = 0;
        this.pendingSince = 0;
        this.pendingKind = PendingMoveKind.None;
        this.stopStartedAt = 0;
        this.lastClosingAddonName = null;
        this.lastClosingAddonAttempts = 0;
        base.Start();
    }

    internal override void Stop()
    {
        if (this.stopping)
            return;

        this.stopping = true;
        if (!string.IsNullOrEmpty(this.currentOperationId))
        {
            string opId = this.currentOperationId;
            this.currentOperationId = null;
            _ = OmniToolbox_IPCSubscriber.CancelNpcShopAsync(opId);
        }

        if (this.purchasesCompleted > 0 && Player.Available)
        {
            RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
            if (gearsetModule != null && gearsetModule->CurrentGearsetIndex == this.gearsetIndex && gearsetModule->IsValidGearset(this.gearsetIndex))
                gearsetModule->UpdateGearset(this.gearsetIndex);
            PortraitHelper.Invoke();
        }

        this.pendingTask = null;
        this.candidateQueue.Clear();
        this.exhaustedItemIds.Clear();
        this.completedSlotItems.Clear();
        this.pendingSince = 0;
        this.pendingKind = PendingMoveKind.None;
        this.stopStartedAt = Environment.TickCount64;
        this.lastClosingAddonName = null;
        this.lastClosingAddonAttempts = 0;
        base.Stop();
    }

    protected override void HelperStopUpdate(IFramework framework)
    {
        if (Environment.TickCount64 - this.stopStartedAt >= STOP_CLOSE_TIMEOUT_MS || this.TryCloseShopAddons())
        {
            State = ActionState.None;
            Plugin.States &= ~PluginState.Other;
            if (!Plugin.States.HasFlag(PluginState.Looping) && !ActiveHelper.AnyHelperRunning())
                Plugin.SetGeneralSettings(true);
            Svc.Framework.Update -= this.HelperStopUpdate;
        }
    }

    private bool AreShopAddonsClosed()
    {
        if (GenericHelpers.TryGetAddonByName("Talk", out AtkUnitBase* talkAddon) && talkAddon != null && talkAddon->IsVisible)
            return false;

        foreach (string addonName in this.AddonsToClose)
        {
            if (GenericHelpers.TryGetAddonByName(addonName, out AtkUnitBase* addon) && addon != null && addon->IsVisible)
                return false;
        }
        return true;
    }

    private void ClearLingeringEventTarget()
    {
        IPlayerCharacter? player = Player.Object;
        if (player == null)
            return;

        Svc.Targets.Target = Svc.Targets.Target?.EntityId == player.EntityId ? null : player;
    }

    private bool TryCloseShopAddons()
    {
        if (GenericHelpers.TryGetAddonByName("Talk", out AtkUnitBase* talkAddon) && talkAddon != null && GenericHelpers.IsAddonReady(talkAddon))
        {
            AddonHelper.ClickTalk();
            this.ClearLingeringEventTarget();
            return false;
        }

        foreach (string addonName in this.AddonsToClose)
        {
            if (GenericHelpers.TryGetAddonByName(addonName, out AtkUnitBase* addon) && addon != null && GenericHelpers.IsAddonReady(addon))
            {
                if (!EzThrottler.Throttle($"{this.Name}_CloseShop", 400))
                    return false;

                if (this.lastClosingAddonName == addonName)
                    this.lastClosingAddonAttempts++;
                else
                {
                    this.lastClosingAddonName = addonName;
                    this.lastClosingAddonAttempts = 1;
                }

                this.DebugLog($"Closing lingering addon {addonName} (attempt {this.lastClosingAddonAttempts})");
                addon->FireCallbackInt(-1);
                if (this.lastClosingAddonAttempts >= 3)
                    addon->Close(true);
                this.ClearLingeringEventTarget();
                return false;
            }
        }

        if (Svc.Condition[ConditionFlag.OccupiedInEvent])
        {
            if (EzThrottler.Throttle($"{this.Name}_ClearEventTarget", 400))
                this.ClearLingeringEventTarget();
            return false;
        }

        this.lastClosingAddonName = null;
        this.lastClosingAddonAttempts = 0;
        return true;
    }

    protected override void HelperUpdate(IFramework framework)
    {
        if (this.stopping)
            return;

        if (Plugin.States.HasFlag(PluginState.Navigating) || InDungeon)
        {
            this.Stop();
            return;
        }

        if (!Player.Available)
            return;

        if (Player.ClassJob.RowId != this.startClassJobId)
        {
            Svc.Log.Warning($"{this.Name}: job changed during vendor gear purchase; stopping");
            this.Stop();
            return;
        }

        try
        {
            switch (this.state)
            {
                case VendorBuyState.CheckStatus:
                    this.UpdateCheckStatus();
                    break;
                case VendorBuyState.EvaluateNeed:
                    this.UpdateEvaluateNeed();
                    break;
                case VendorBuyState.WaitSourcesBuild:
                    if (Environment.TickCount64 - this.stateStartedAt >= SOURCES_BUILD_TIMEOUT_MS)
                    {
                        this.ExhaustCurrentAndAdvance("ItemSourceInfo build timed out");
                    }
                    else if (EzThrottler.Throttle($"{this.Name}_SourcesBuild", 1000))
                    {
                        this.state = VendorBuyState.QuerySources;
                        this.UpdateQuerySources();
                    }
                    break;
                case VendorBuyState.QuerySources:
                    this.UpdateQuerySources();
                    break;
                case VendorBuyState.StartPurchase:
                    this.UpdateStartPurchase();
                    break;
                case VendorBuyState.WaitPurchase:
                    this.UpdateWaitPurchase();
                    break;
                case VendorBuyState.EquipPurchased:
                    this.UpdateEquipPurchased();
                    break;
                case VendorBuyState.PostEquipSettle:
                    if (Environment.TickCount64 >= this.settleUntil)
                    {
                        this.stateStartedAt = Environment.TickCount64;
                        this.state = VendorBuyState.EvaluateNeed;
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Svc.Log.Error(ex, $"{this.Name}: unexpected error");
            this.Stop();
        }
    }

    private void UpdateCheckStatus()
    {
        if (this.pendingTask == null)
        {
            if (Environment.TickCount64 - this.stateStartedAt >= BUSY_WAIT_TIMEOUT_MS)
            {
                Svc.Log.Warning($"{this.Name}: OmniToolbox NPCShop busy timeout");
                this.Stop();
            }
            else if (EzThrottler.Throttle($"{this.Name}_Status"))
            {
                this.pendingTask = OmniToolbox_IPCSubscriber.GetNpcShopStatusAsync();
            }
            return;
        }

        if (!this.pendingTask.IsCompleted)
            return;

        string? json = this.pendingTask.IsCompletedSuccessfully ? this.pendingTask.Result : null;
        this.pendingTask = null;
        VendorGearPlanner.OmniNpcShopStatusResult status = VendorGearPlanner.ParseNpcShopStatus(json);
        if (!status.Available)
        {
            string msg = Loc.Get("LoopActions.AutoEquip.VendorBuyUnavailable");
            Svc.Log.Warning($"{this.Name}: {msg}");
            Svc.Chat.PrintError($"[AutoDuty] {msg}");
            Svc.Toasts.ShowError(msg);
            this.Stop();
        }
        else if (!status.IsBusy)
        {
            this.state = VendorBuyState.EvaluateNeed;
            this.stateStartedAt = Environment.TickCount64;
        }
    }

    private void UpdateEvaluateNeed()
    {
        if (Svc.Condition[ConditionFlag.OccupiedInEvent] || !this.AreShopAddonsClosed())
            this.TryCloseShopAddons();

        if (!PlayerHelper.IsReadyFull || PlayerHelper.InCombat)
        {
            if (Environment.TickCount64 - this.stateStartedAt >= READY_WAIT_TIMEOUT_MS)
            {
                Svc.Log.Warning($"{this.Name}: Timed out waiting for player ready / shop window to close; stopping");
                this.Stop();
            }
            return;
        }

        LevelingMode mode = Plugin.LevelingEnabled ? Plugin.LevelingModeEnum : LevelingMode.Support;
        Data.Classes.Content? targetContent = LevelingHelper.SelectHighestLevelingDutyIgnoringItemLevel(mode);
        if (targetContent == null || targetContent.ItemLevelRequired == 0)
        {
            this.DebugLog("No item-level-gated leveling duty found; skipping vendor gear purchase");
            this.Stop();
            return;
        }

        this.targetDutyName = targetContent.Name ?? targetContent.EnglishName ?? targetContent.TerritoryType.ToString();
        this.targetDutyIlvl = targetContent.ItemLevelRequired;
        ushort currentIlvl = InventoryHelper.CurrentItemLevel;
        if (currentIlvl >= this.targetDutyIlvl)
        {
            this.InfoLog($"Current item level {currentIlvl} meets {this.targetDutyName} requirement ({this.targetDutyIlvl})");
            this.Stop();
            return;
        }

        if (this.purchasesCompleted >= MAX_PURCHASES)
        {
            Svc.Log.Warning($"{this.Name}: reached max purchases ({MAX_PURCHASES}); current ilvl={currentIlvl}, required={this.targetDutyIlvl} for {this.targetDutyName}");
            this.Stop();
            return;
        }

        this.BuildCandidateQueue();
        if (this.candidateQueue.Count == 0)
        {
            string msg = Loc.Get("LoopActions.AutoEquip.VendorBuyNoUpgrade", currentIlvl, this.targetDutyIlvl, this.targetDutyName);
            Svc.Log.Warning($"{this.Name}: {msg}");
            Svc.Chat.PrintError($"[AutoDuty] {msg}");
            Svc.Toasts.ShowError(msg);
            this.Stop();
            return;
        }

        this.currentCandidate = this.candidateQueue.Dequeue();
        this.selectedVendorId = 0;
        this.stateStartedAt = Environment.TickCount64;
        this.state = VendorBuyState.QuerySources;
    }

    private void UpdateQuerySources()
    {
        if (this.pendingTask == null)
        {
            this.pendingTask = OmniToolbox_IPCSubscriber.GetNpcShopSourcesAsync(this.currentCandidate.ItemId);
            return;
        }

        if (!this.pendingTask.IsCompleted)
            return;

        string? json = this.pendingTask.IsCompletedSuccessfully ? this.pendingTask.Result : null;
        this.pendingTask = null;
        VendorGearPlanner.OmniNpcShopSourcesResult sources = VendorGearPlanner.ParseNpcShopSources(json);
        if (!sources.Available)
        {
            Svc.Log.Warning($"{this.Name}: OmniToolbox NPCShop.GetSources unavailable");
            this.Stop();
            return;
        }

        if (sources.IsBuilding)
        {
            this.state = VendorBuyState.WaitSourcesBuild;
            return;
        }

        InventoryManager* manager = InventoryManager.Instance();
        uint currentGil = manager != null ? (uint)manager->GetGil() : 0u;
        VendorCatalog catalog = GetOrBuildCatalog();
        VendorGearPlanner.OmniNpcShopSource? bestVendor = VendorGearPlanner.SelectBestGilVendor(
            sources,
            this.currentCandidate.ValidGilVendorIds,
            Svc.ClientState.TerritoryType,
            currentGil,
            territoryId => IsTerritoryAccessible(catalog, territoryId),
            territoryId => catalog.CityTerritories.Contains(territoryId));

        if (!bestVendor.HasValue)
        {
            this.ExhaustCurrentAndAdvance($"No accessible Gil vendor found for {this.currentCandidate.Name} ({this.currentCandidate.ItemId})");
            return;
        }

        if (!HasInventorySpaceForPurchase(this.currentCandidate.TargetSlot))
        {
            string msg = Loc.Get("LoopActions.AutoEquip.VendorBuyNoSpace");
            Svc.Log.Error($"{this.Name}: {msg}");
            Svc.Toasts.ShowError(msg);
            this.Stop();
            return;
        }

        this.selectedVendorId = bestVendor.Value.VendorId;
        this.stateStartedAt = Environment.TickCount64;
        this.state = VendorBuyState.StartPurchase;
    }

    private void UpdateStartPurchase()
    {
        if (this.pendingTask == null)
        {
            if (Svc.Condition[ConditionFlag.OccupiedInEvent] || !this.AreShopAddonsClosed())
            {
                if (Environment.TickCount64 - this.stateStartedAt >= READY_WAIT_TIMEOUT_MS)
                {
                    Svc.Log.Warning($"{this.Name}: Timed out waiting for shop window to close before next purchase; stopping");
                    this.Stop();
                }
                else
                {
                    this.TryCloseShopAddons();
                }
                return;
            }

            this.InfoLog($"Requesting OmniToolbox purchase: {this.currentCandidate.Name} ({this.currentCandidate.ItemId}) ilvl={this.currentCandidate.ItemLevel} slot={this.currentCandidate.TargetSlot} vendor={this.selectedVendorId} price={this.currentCandidate.PriceGil}");
            this.pendingTask = OmniToolbox_IPCSubscriber.StartNpcShopPurchaseAsync(this.currentCandidate.ItemId, 1, this.selectedVendorId);
            return;
        }

        if (!this.pendingTask.IsCompleted)
            return;

        string? json = this.pendingTask.IsCompletedSuccessfully ? this.pendingTask.Result : null;
        this.pendingTask = null;
        VendorGearPlanner.OmniOperationRequestResult result = VendorGearPlanner.ParseOperationRequest(json);
        if (!result.Available)
        {
            Svc.Log.Warning($"{this.Name}: OmniToolbox NPCShop.StartPurchase unavailable");
            this.Stop();
            return;
        }

        if (!result.Accepted || string.IsNullOrEmpty(result.OperationId))
        {
            this.ExhaustCurrentAndAdvance($"StartPurchase rejected for {this.currentCandidate.ItemId}: {result.Error ?? "unknown"}");
            return;
        }

        this.currentOperationId = result.OperationId;
        this.operationStartedAt = Environment.TickCount64;
        this.state = VendorBuyState.WaitPurchase;
    }

    private void UpdateWaitPurchase()
    {
        if (string.IsNullOrEmpty(this.currentOperationId))
        {
            this.stateStartedAt = Environment.TickCount64;
            this.state = VendorBuyState.EvaluateNeed;
            return;
        }

        if (this.pendingTask == null)
        {
            if (Environment.TickCount64 - this.operationStartedAt >= OPERATION_TIMEOUT_MS)
            {
                string msg = Loc.Get("LoopActions.AutoEquip.VendorBuyTimeout", this.currentCandidate.Name);
                Svc.Log.Error($"{this.Name}: {msg}");
                Svc.Toasts.ShowError(msg);
                this.Stop();
            }
            else if (EzThrottler.Throttle($"{this.Name}_OpPoll"))
            {
                this.pendingTask = OmniToolbox_IPCSubscriber.GetNpcShopOperationAsync(this.currentOperationId);
            }
            return;
        }

        if (!this.pendingTask.IsCompleted)
            return;

        string? json = this.pendingTask.IsCompletedSuccessfully ? this.pendingTask.Result : null;
        this.pendingTask = null;
        VendorGearPlanner.OmniOperationStateResult op = VendorGearPlanner.ParseOperationStatus(json);
        if (!op.Available)
        {
            this.Stop();
            return;
        }

        if (!op.Found)
        {
            this.currentOperationId = null;
            this.ExhaustCurrentAndAdvance($"Operation not found for {this.currentCandidate.ItemId}: {op.Error ?? "unknown"}");
            return;
        }

        if (string.Equals(op.State, "Running", StringComparison.OrdinalIgnoreCase))
            return;

        this.currentOperationId = null;
        if (string.Equals(op.State, "Succeeded", StringComparison.OrdinalIgnoreCase))
        {
            this.equipStartedAt = Environment.TickCount64;
            this.pendingSince = 0;
            this.pendingKind = PendingMoveKind.None;
            this.state = VendorBuyState.EquipPurchased;
        }
        else
        {
            this.ExhaustCurrentAndAdvance($"Purchase {op.State} for {this.currentCandidate.ItemId}: {op.OperationError ?? op.Error ?? "unknown"}");
        }
    }

    private void UpdateEquipPurchased()
    {
        if (Environment.TickCount64 - this.equipStartedAt >= EQUIP_READY_TIMEOUT_MS)
        {
            this.ExhaustCurrentAndAdvance($"Equip timed out for {this.currentCandidate.Name} ({this.currentCandidate.ItemId})");
            return;
        }

        if (!this.CheckPendingMove())
            return;

        if (!PlayerHelper.IsReadyFull || PlayerHelper.InCombat || Svc.Condition[ConditionFlag.OccupiedInEvent])
        {
            if (Environment.TickCount64 - this.equipStartedAt >= SHOP_CLOSE_GRACE_MS)
                this.TryCloseShopAddons();
            return;
        }

        InventoryManager* manager = InventoryManager.Instance();
        if (manager == null)
            return;

        InventoryContainer* equipped = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped != null && equipped->IsLoaded)
        {
            InventoryItem* slot = equipped->GetInventorySlot((int)this.currentCandidate.TargetSlot);
            if (slot != null && slot->GetItemId() == this.currentCandidate.ItemId)
            {
                this.OnEquipConfirmed();
                return;
            }
        }

        if (!EzThrottler.Throttle($"{this.Name}_Equip", 250))
            return;

        InventoryType[] searchContainers = [AutoEquipHelper.GetArmoryInventory(this.currentCandidate.TargetSlot), .. InventoryHelper.Bag];
        foreach (InventoryType containerType in searchContainers)
        {
            InventoryContainer* container = manager->GetInventoryContainer(containerType);
            if (container == null || !container->IsLoaded)
                continue;

            for (int i = 0; i < container->Size; i++)
            {
                InventoryItem* item = container->GetInventorySlot(i);
                if (item != null && item->GetItemId() == this.currentCandidate.ItemId)
                {
                    this.TryEquipItem(containerType, (ushort)i, this.currentCandidate.TargetSlot);
                    return;
                }
            }
        }

        this.ExhaustCurrentAndAdvance($"Purchased item {this.currentCandidate.ItemId} not found in armory or inventory");
    }

    private void OnEquipConfirmed()
    {
        RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
        if (gearsetModule != null && gearsetModule->CurrentGearsetIndex == this.gearsetIndex && gearsetModule->IsValidGearset(this.gearsetIndex))
            gearsetModule->UpdateGearset(this.gearsetIndex);

        this.purchasesCompleted++;
        this.completedSlotItems.Add((this.currentCandidate.TargetSlot, this.currentCandidate.ItemId));
        this.InfoLog($"Equipped {this.currentCandidate.Name} (ilvl {this.currentCandidate.ItemLevel}) in {this.currentCandidate.TargetSlot}");
        this.settleUntil = Environment.TickCount64 + POST_EQUIP_SETTLE_MS;
        this.state = VendorBuyState.PostEquipSettle;
    }

    private bool CheckPendingMove()
    {
        if (this.pendingSince == 0)
            return true;

        InventoryManager* manager = InventoryManager.Instance();
        InventoryContainer* equipped = manager->GetInventoryContainer(InventoryType.EquippedItems);
        InventoryContainer* target = manager->GetInventoryContainer(this.pendingInventory);

        bool confirmed = false;
        if (this.pendingKind == PendingMoveKind.FreeArmorySlot)
        {
            InventoryContainer* source = manager->GetInventoryContainer(this.pendingSourceInventory);
            if (source != null && source->IsLoaded && target != null && target->IsLoaded)
            {
                confirmed = source->GetInventorySlot(this.pendingSourceSlot)->IsEmpty() &&
                            target->GetInventorySlot(this.pendingSlot)->GetItemId() == this.pendingItemId;
            }
        }
        else if (equipped != null && equipped->IsLoaded && target != null && target->IsLoaded)
        {
            InventoryItem* equipSlot = equipped->GetInventorySlot((int)this.pendingEquipSlot);
            InventoryItem* dstSlot = target->GetInventorySlot(this.pendingSlot);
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

        if (Environment.TickCount64 - this.pendingSince >= PENDING_MOVE_TIMEOUT_MS)
        {
            PendingMoveKind kind = this.pendingKind;
            this.pendingSince = 0;
            this.pendingKind = PendingMoveKind.None;
            this.ExhaustCurrentAndAdvance($"Equip move confirmation timed out for {this.currentCandidate.ItemId} (kind={kind})");
        }

        return false;
    }

    private void TryEquipItem(InventoryType sourceInventory, ushort sourceSlot, RaptureGearsetModule.GearsetItemIndex targetSlot)
    {
        InventoryManager* manager = InventoryManager.Instance();
        InventoryItem* srcItem = manager->GetInventoryContainer(sourceInventory)->GetInventorySlot(sourceSlot);
        InventoryItem* equippedItem = manager->GetInventoryContainer(InventoryType.EquippedItems)->GetInventorySlot((int)targetSlot);
        InventoryType armoryInventory = AutoEquipHelper.GetArmoryInventory(targetSlot);

        bool fromBag = Array.IndexOf(InventoryHelper.Bag, sourceInventory) >= 0;
        bool armoryFull = InventoryHelper.GetFirstAvailableSlot(armoryInventory) == ushort.MaxValue;

        if (fromBag && armoryFull && targetSlot == RaptureGearsetModule.GearsetItemIndex.MainHand && !equippedItem->IsEmpty())
        {
            (InventoryType bagType, ushort bagSlot) = InventoryHelper.GetFirstAvailableSlot(InventoryHelper.Bag);
            if (bagType == InventoryType.Invalid)
            {
                this.ExhaustCurrentAndAdvance($"No bag space to free armory slot for {targetSlot}");
                return;
            }

            if (!InventoryHelper.TryFindArmoryEvictionSlot(armoryInventory, out ushort armorySlot, out uint itemId, srcItem->GetItemId()))
            {
                this.ExhaustCurrentAndAdvance($"No armory item found to move to bag for {targetSlot}");
                return;
            }

            this.pendingKind = PendingMoveKind.FreeArmorySlot;
            this.pendingSourceInventory = armoryInventory;
            this.pendingSourceSlot = armorySlot;
            this.pendingInventory = bagType;
            this.pendingSlot = bagSlot;
            this.pendingEquipSlot = targetSlot;
            this.pendingItemId = itemId;
            this.pendingSince = Environment.TickCount64;
            manager->MoveItemSlot(armoryInventory, armorySlot, bagType, bagSlot, true);
        }
        else if (fromBag && armoryFull && targetSlot != RaptureGearsetModule.GearsetItemIndex.MainHand && !equippedItem->IsEmpty())
        {
            (InventoryType bagType, ushort bagSlot) = InventoryHelper.GetFirstAvailableSlot(InventoryHelper.Bag);
            if (bagType == InventoryType.Invalid)
            {
                this.ExhaustCurrentAndAdvance($"No bag space to swap {targetSlot}");
                return;
            }

            this.pendingKind = PendingMoveKind.Unequip;
            this.pendingSourceInventory = InventoryType.EquippedItems;
            this.pendingSourceSlot = (ushort)targetSlot;
            this.pendingInventory = bagType;
            this.pendingSlot = bagSlot;
            this.pendingEquipSlot = targetSlot;
            this.pendingItemId = equippedItem->GetItemId();
            this.pendingSince = Environment.TickCount64;
            manager->MoveItemSlot(InventoryType.EquippedItems, (ushort)targetSlot, bagType, bagSlot, true);
        }
        else
        {
            this.pendingKind = PendingMoveKind.Equip;
            this.pendingSourceInventory = sourceInventory;
            this.pendingSourceSlot = sourceSlot;
            this.pendingInventory = sourceInventory;
            this.pendingSlot = sourceSlot;
            this.pendingEquipSlot = targetSlot;
            this.pendingItemId = srcItem->GetItemId();
            this.pendingSince = Environment.TickCount64;
            manager->MoveItemSlot(sourceInventory, sourceSlot, InventoryType.EquippedItems, (ushort)targetSlot, true);
        }
    }

    private static bool HasInventorySpaceForPurchase(RaptureGearsetModule.GearsetItemIndex targetSlot)
    {
        if (InventoryHelper.SlotsFree >= 2)
            return true;
        InventoryType armory = AutoEquipHelper.GetArmoryInventory(targetSlot);
        return InventoryHelper.GetFirstAvailableSlot(armory) != ushort.MaxValue && InventoryHelper.SlotsFree >= 1;
    }

    private void ExhaustCurrentAndAdvance(string reason)
    {
        Svc.Log.Warning($"{this.Name}: {reason}");
        if (this.currentCandidate.ItemId != 0)
            this.exhaustedItemIds.Add(this.currentCandidate.ItemId);

        if (this.candidateQueue.Count > 0)
        {
            this.currentCandidate = this.candidateQueue.Dequeue();
            this.selectedVendorId = 0;
            this.stateStartedAt = Environment.TickCount64;
            this.state = VendorBuyState.QuerySources;
        }
        else
        {
            this.stateStartedAt = Environment.TickCount64;
            this.state = VendorBuyState.EvaluateNeed;
        }
    }

    private void BuildCandidateQueue()
    {
        this.candidateQueue.Clear();
        InventoryManager* manager = InventoryManager.Instance();
        if (manager == null)
            return;

        InventoryContainer* equipped = manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null || !equipped->IsLoaded)
            return;

        ExcelSheet<Item>? itemSheet = Svc.Data.GetExcelSheet<Item>();
        if (itemSheet == null)
            return;

        List<VendorGearPlanner.EquippedSlotSnapshot> snapshots = new(VendorGearPlanner.CombatGearSlots.Length);
        foreach (RaptureGearsetModule.GearsetItemIndex slot in VendorGearPlanner.CombatGearSlots)
        {
            InventoryItem* invItem = equipped->GetInventorySlot((int)slot);
            uint itemId = invItem != null ? invItem->GetItemId() : 0;
            if (itemId == 0)
            {
                snapshots.Add(new VendorGearPlanner.EquippedSlotSnapshot(slot, 0, 0));
                continue;
            }

            Item? row = itemSheet.GetRowOrDefault(itemId);
            uint itemLevel = row?.LevelItem.RowId ?? 0;
            EquipSlotCategory? esc = row?.EquipSlotCategory.ValueNullable;
            snapshots.Add(new VendorGearPlanner.EquippedSlotSnapshot(
                slot,
                itemId,
                itemLevel,
                BlocksHead: esc?.Head < 0,
                BlocksBody: esc?.Body < 0,
                BlocksHands: esc?.Gloves < 0,
                BlocksLegs: esc?.Legs < 0,
                BlocksFeet: esc?.Feet < 0,
                BlocksOffHand: esc?.OffHand < 0,
                BlocksEars: esc?.Ears < 0,
                BlocksNeck: esc?.Neck < 0,
                BlocksWrists: esc?.Wrists < 0,
                BlocksRingRight: esc?.FingerR < 0,
                BlocksRingLeft: esc?.FingerL < 0));
        }

        List<VendorGearPlanner.RankedGearSlot> rankedSlots = VendorGearPlanner.RankUpgradeableSlots(snapshots);
        Job job = Player.Job;
        short playerLevel = PlayerHelper.GetCurrentLevelFromSheet(job);
        uint gil = (uint)manager->GetGil();
        uint primaryStatId = VendorGearPlanner.GetPrimaryStatParamId(job);
        bool requireTwoHanded = job is not (Job.GLA or Job.PLD);
        VendorCatalog catalog = GetOrBuildCatalog();

        foreach (VendorGearPlanner.RankedGearSlot slot in rankedSlots)
        {
            List<VendorGearPlanner.VendorGearCandidate> candidates = [];
            foreach (CatalogItemRecord record in catalog.AllItems)
            {
                if (this.exhaustedItemIds.Contains(record.ItemId) ||
                    this.completedSlotItems.Contains((slot.Slot, record.ItemId)) ||
                    record.IsDoHDoLOnly ||
                    record.EquipLevel > playerLevel ||
                    record.ItemLevel <= slot.CurrentItemLevel ||
                    record.PriceGil > gil ||
                    !VendorGearPlanner.CanJobEquip(record.ClassJobCategory, job) ||
                    !VendorGearPlanner.CanEquipInSlot(record.EquipSlotCategory, slot.Slot, requireTwoHanded))
                    continue;

                if (record.IsUnique &&
                    manager->GetInventoryItemCount(record.ItemId, false, true, true, 0) +
                    manager->GetInventoryItemCount(record.ItemId, true, true, true, 0) > 0)
                    continue;

                HashSet<uint> unlockedVendors = [];
                foreach ((uint vendorId, uint[] requiredQuests) in record.Vendors)
                {
                    bool allComplete = true;
                    foreach (uint questId in requiredQuests)
                    {
                        if (questId != 0 && !QuestManager.IsQuestComplete(questId))
                        {
                            allComplete = false;
                            break;
                        }
                    }

                    if (allComplete)
                        unlockedVendors.Add(vendorId);
                }

                if (unlockedVendors.Count == 0)
                    continue;

                bool hasPrimaryStat = primaryStatId != 0 && record.BaseParamIds.Contains(primaryStatId);
                candidates.Add(new VendorGearPlanner.VendorGearCandidate(
                    slot.Slot,
                    record.ItemId,
                    record.Name,
                    record.ItemLevel,
                    record.PriceGil,
                    record.IsUnique,
                    hasPrimaryStat,
                    unlockedVendors));
            }

            if (candidates.Count == 0)
                continue;

            VendorGearPlanner.SortCandidates(candidates);
            foreach (VendorGearPlanner.VendorGearCandidate candidate in candidates)
                this.candidateQueue.Enqueue(candidate);
        }
    }

    private static bool IsTerritoryAccessible(VendorCatalog catalog, uint territoryId)
    {
        if (!catalog.AccessibleIntendedUseTerritories.Contains(territoryId))
            return false;
        if (territoryId == Svc.ClientState.TerritoryType)
            return true;
        if (!catalog.TerritoryAetherytes.TryGetValue(territoryId, out List<uint>? aetherytes))
            return false;

        UIState* uiState = UIState.Instance();
        if (uiState == null)
            return false;

        foreach (uint aetheryteId in aetherytes)
        {
            if (uiState->IsAetheryteUnlocked(aetheryteId))
                return true;
        }
        return false;
    }

    private static VendorCatalog GetOrBuildCatalog()
    {
        if (cachedCatalog != null)
            return cachedCatalog;

        VendorCatalog catalog = new();
        ExcelSheet<TerritoryType>? territorySheet = Svc.Data.GetExcelSheet<TerritoryType>();
        ExcelSheet<Aetheryte>? aetheryteSheet = Svc.Data.GetExcelSheet<Aetheryte>();
        ExcelSheet<ENpcBase>? enpcSheet = Svc.Data.GetExcelSheet<ENpcBase>();
        ExcelSheet<GilShop>? gilShopSheet = Svc.Data.GetExcelSheet<GilShop>();
        SubrowExcelSheet<GilShopItem>? gilShopItemSheet = Svc.Data.GetSubrowExcelSheet<GilShopItem>();
        ExcelSheet<TopicSelect>? topicSelectSheet = Svc.Data.GetExcelSheet<TopicSelect>();
        ExcelSheet<PreHandler>? preHandlerSheet = Svc.Data.GetExcelSheet<PreHandler>();

        if (territorySheet != null)
        {
            foreach (TerritoryType row in territorySheet)
            {
                uint intendedUse = row.TerritoryIntendedUse.RowId;
                uint aetheryteId = row.Aetheryte.RowId;
                if (aetheryteId != 0)
                {
                    if (!catalog.TerritoryAetherytes.TryGetValue(row.RowId, out List<uint>? list))
                    {
                        list = [];
                        catalog.TerritoryAetherytes[row.RowId] = list;
                    }
                    if (!list.Contains(aetheryteId))
                        list.Add(aetheryteId);
                }

                if (intendedUse == 0)
                {
                    catalog.CityTerritories.Add(row.RowId);
                    catalog.AccessibleIntendedUseTerritories.Add(row.RowId);
                }
                else if (intendedUse is 1 or 23)
                {
                    catalog.AccessibleIntendedUseTerritories.Add(row.RowId);
                }
            }
        }

        if (aetheryteSheet != null)
        {
            foreach (Aetheryte row in aetheryteSheet)
            {
                if (!row.IsAetheryte || row.Invisible || row.Territory.RowId == 0)
                    continue;

                if (!catalog.TerritoryAetherytes.TryGetValue(row.Territory.RowId, out List<uint>? list))
                {
                    list = [];
                    catalog.TerritoryAetherytes[row.Territory.RowId] = list;
                }
                if (!list.Contains(row.RowId))
                    list.Add(row.RowId);
            }
        }

        if (enpcSheet != null && gilShopSheet != null && gilShopItemSheet != null)
        {
            Dictionary<uint, CatalogItemRecord> recordsByItem = [];
            foreach (ENpcBase npc in enpcSheet)
            {
                foreach (RowRef dataRef in npc.ENpcData)
                {
                    uint dataId = dataRef.RowId;
                    if (dataId == 0)
                        continue;

                    switch (dataId >> 16)
                    {
                        case 4u:
                            CollectGilShopItems(dataId, npc.RowId, 0, gilShopSheet, gilShopItemSheet, recordsByItem);
                            break;
                        case 50u:
                            if (topicSelectSheet != null && topicSelectSheet.TryGetRow(dataId, out TopicSelect topic))
                            {
                                foreach (RowRef shopRef in topic.Shop)
                                {
                                    uint shopId = shopRef.RowId;
                                    if (shopId == 0)
                                        continue;
                                    switch (shopId >> 16)
                                    {
                                        case 4u:
                                            CollectGilShopItems(shopId, npc.RowId, 0, gilShopSheet, gilShopItemSheet, recordsByItem);
                                            break;
                                        case 54u:
                                            CollectPreHandlerGilShopItems(shopId, npc.RowId, preHandlerSheet, gilShopSheet, gilShopItemSheet, recordsByItem);
                                            break;
                                    }
                                }
                            }
                            break;
                        case 54u:
                            CollectPreHandlerGilShopItems(dataId, npc.RowId, preHandlerSheet, gilShopSheet, gilShopItemSheet, recordsByItem);
                            break;
                    }
                }
            }

            catalog.AllItems.AddRange(recordsByItem.Values);
        }

        cachedCatalog = catalog;
        Svc.Log.Info($"LevelingVendorGearHelper: cached {catalog.AllItems.Count} GilShop combat equipment items");
        return cachedCatalog;
    }

    private static void CollectPreHandlerGilShopItems(
        uint preHandlerRowId,
        uint vendorId,
        ExcelSheet<PreHandler>? preHandlerSheet,
        ExcelSheet<GilShop> gilShopSheet,
        SubrowExcelSheet<GilShopItem> gilShopItemSheet,
        Dictionary<uint, CatalogItemRecord> recordsByItem)
    {
        if (preHandlerSheet != null && preHandlerSheet.TryGetRow(preHandlerRowId, out PreHandler preHandler))
        {
            uint targetId = preHandler.Target.RowId;
            if (targetId >> 16 == 4u)
                CollectGilShopItems(targetId, vendorId, preHandler.UnlockQuest.RowId, gilShopSheet, gilShopItemSheet, recordsByItem);
        }
    }

    private static void CollectGilShopItems(
        uint gilShopRowId,
        uint vendorId,
        uint extraQuestId,
        ExcelSheet<GilShop> gilShopSheet,
        SubrowExcelSheet<GilShopItem> gilShopItemSheet,
        Dictionary<uint, CatalogItemRecord> recordsByItem)
    {
        if (!gilShopSheet.TryGetRow(gilShopRowId, out GilShop shop) || shop.FestivalId != 0)
            return;

        SubrowCollection<GilShopItem>? items = gilShopItemSheet.GetRowOrDefault(gilShopRowId);
        if (!items.HasValue)
            return;

        uint shopQuestId = shop.Quest.RowId;
        foreach (GilShopItem shopItem in items.Value)
        {
            if (shopItem.AchievementRequired.RowId != 0)
                continue;

            Item? itemOpt = shopItem.Item.ValueNullable;
            if (!itemOpt.HasValue)
                continue;

            Item item = itemOpt.Value;
            if (item.RowId == 0 || item.EquipSlotCategory.RowId == 0 || item.LevelItem.RowId == 0 ||
                item.PriceMid == 0 || item.IsPvP || item.RequiredPvpRank != 0 || item.GrandCompany.RowId != 0)
                continue;

            EquipSlotCategory? esc = item.EquipSlotCategory.ValueNullable;
            ClassJobCategory? cjc = item.ClassJobCategory.ValueNullable;
            if (!esc.HasValue || !cjc.HasValue)
                continue;

            if (item.EquipRestriction.RowId != 0 && item.EquipRestriction.ValueNullable is { } race)
            {
                if (!race.Hyur || !race.Elezen || !race.Lalafell || !race.Miqote || !race.Roegadyn ||
                    !race.AuRa || !race.Hrothgar || !race.Viera || !race.Male || !race.Female)
                    continue;
            }

            if (!recordsByItem.TryGetValue(item.RowId, out CatalogItemRecord? record))
            {
                List<uint> paramIds = [];
                bool hasCombatStat = false;
                bool hasCraftGatherStat = false;
                foreach (RowRef<BaseParam> bp in item.BaseParam)
                {
                    if (bp.RowId == 0)
                        continue;
                    paramIds.Add(bp.RowId);
                    if (VendorGearPlanner.IsDoHOrDoLStat(bp.RowId))
                        hasCraftGatherStat = true;
                    else
                        hasCombatStat = true;
                }

                record = new CatalogItemRecord
                {
                    ItemId = item.RowId,
                    Name = item.Name.ToString(),
                    ItemLevel = item.LevelItem.RowId,
                    EquipLevel = item.LevelEquip,
                    PriceGil = item.PriceMid,
                    IsUnique = item.IsUnique,
                    EquipSlotCategory = esc.Value,
                    ClassJobCategory = cjc.Value,
                    BaseParamIds = [.. paramIds],
                    IsDoHDoLOnly = hasCraftGatherStat && !hasCombatStat
                };
                recordsByItem[item.RowId] = record;
            }

            List<uint> quests = [];
            if (extraQuestId != 0) quests.Add(extraQuestId);
            if (shopQuestId != 0) quests.Add(shopQuestId);
            foreach (RowRef<Quest> q in shopItem.QuestRequired)
            {
                if (q.RowId != 0)
                    quests.Add(q.RowId);
            }

            record.Vendors.Add((vendorId, [.. quests]));
        }
    }
}
