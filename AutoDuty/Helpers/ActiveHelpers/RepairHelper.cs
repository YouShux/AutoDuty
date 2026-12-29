using System;
using AutoDuty.Configurations;
using AutoDuty.IPC;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;

namespace AutoDuty.Helpers;

public class RepairHelper : ActiveHelperBase<RepairHelper, RepairLoopActionConfig>
{
    public override string Name { get; } = nameof(RepairHelper);
    public override string DisplayName { get; } = "Repair Gear";

    public override string[]? Commands { get; init; } = ["repair"];
    public override string? CommandDescription { get; init; } = "Repairs your gear via OmniToolbox";

    protected override int TimeOut => this.ActionConfig.AutoRepairSelf ? 300_000 : 600_000;

    private OmniOperationRunner? runner;

    internal override void Start()
    {
        if (!InventoryHelper.CanRepair(this.ActionConfig.AutoRepairPct))
            return;

        if (!OmniToolbox_IPCSubscriber.IsEnabled)
        {
            Svc.Log.Warning("RepairHelper requires OmniToolbox (AutoRepair module).");
            return;
        }

        int threshold = Math.Clamp((int)this.ActionConfig.AutoRepairPct, 1, 100);
        string mode = this.ActionConfig.AutoRepairSelf ? "self" : "nearbyNpc";
        this.runner = new OmniOperationRunner(
            "OmniAutoRepairPoll",
            () => OmniToolbox_IPCSubscriber.StartAutoRepairAsync(threshold, mode),
            OmniToolbox_IPCSubscriber.GetAutoRepairOperationAsync,
            OmniToolbox_IPCSubscriber.CancelAutoRepairAsync);

        base.Start();
    }

    internal override void Stop()
    {
        this.runner?.CancelIfRunning();
        this.runner = null;
        base.Stop();
    }

    protected override void HelperUpdate(IFramework framework)
    {
        if (Plugin.States.HasFlag(PluginState.Navigating))
        {
            this.Stop();
            return;
        }

        if (!Player.Available)
            return;

        Plugin.action = Loc.Get("Runtime.Actions.Repairing");

        if (this.runner == null)
        {
            this.Stop();
            return;
        }

        if (this.runner.Update())
        {
            if (!this.runner.Succeeded && !string.IsNullOrEmpty(this.runner.FailureReason))
                Svc.Log.Warning($"RepairHelper (OmniToolbox.AutoRepair) finished with error: {this.runner.FailureReason}");
            this.runner = null;
            this.Stop();
        }
    }
}
