using System;
using System.Threading.Tasks;
using AutoDuty.Configurations;
using AutoDuty.IPC;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AutoDuty.Helpers;

public class AutoRetainerHelper : ActiveHelperBase<AutoRetainerHelper, AutoRetainerLoopActionConfig>
{
    private enum RetainerPhase
    {
        CheckStatus,
        WaitWindow,
        Running
    }

    public override string Name { get; } = nameof(AutoRetainerHelper);
    public override string DisplayName { get; } = "AutoRetainer";

    public override string[]? Commands { get; init; } = ["ar", "autoretainer"];
    public override string? CommandDescription { get; init; } = "Automatically manages retainers via OmniToolbox";

    protected override int TimeOut => 600_000 + ((int)this.ActionConfig.AutoRetainerRemainingTime * 1000);
    protected override string[] AddonsToClose { get; } = ["RetainerList", "SelectYesno", "SelectString", "RetainerTaskAsk"];

    private RetainerPhase phase;
    private Task<string?>? statusTask;
    private OmniOperationRunner? runner;

    internal override void Start()
    {
        if (!OmniToolbox_IPCSubscriber.IsEnabled)
        {
            Svc.Log.Warning("AutoRetainerHelper requires OmniToolbox (AutoRetainer module).");
            return;
        }

        if (State == ActionState.Running)
            return;

        this.phase = RetainerPhase.CheckStatus;
        this.statusTask = null;
        this.runner = null;
        base.Start();
    }

    internal override void Stop()
    {
        this.runner?.CancelIfRunning();
        this.runner = null;
        this.statusTask = null;
        base.Stop();
    }

    protected override unsafe void HelperUpdate(IFramework framework)
    {
        if (!this.UpdateBase())
            return;

        if (!PlayerHelper.IsValid)
            return;

        if (InventoryManager.Instance()->GetEmptySlotsInBag() <= 1)
        {
            this.DebugLog("Not enough inventory space, stopping");
            this.Stop();
            return;
        }

        switch (this.phase)
        {
            case RetainerPhase.CheckStatus:
            case RetainerPhase.WaitWindow:
                if (this.statusTask == null)
                {
                    if (EzThrottler.Throttle("OmniAutoRetainerStatus", 500))
                        this.statusTask = OmniToolbox_IPCSubscriber.GetAutoRetainerStatusAsync();
                    return;
                }

                if (!this.statusTask.IsCompleted)
                    return;

                string? json = this.statusTask.IsCompletedSuccessfully ? this.statusTask.Result : null;
                this.statusTask = null;
                OmniAutoRetainerStatus status = OmniToolbox_IPCSubscriber.ParseAutoRetainerStatus(json);
                if (!status.Available || (!status.CanExecute && !status.Busy))
                {
                    Svc.Log.Warning($"AutoRetainerHelper (OmniToolbox.AutoRetainer) unavailable: {status.Error ?? "module_unavailable"}");
                    this.Stop();
                    return;
                }

                if (status.Busy)
                    return;

                bool hasCompleted = (status.CompletedCount ?? 0) > 0;
                bool withinWaitWindow = status.NextVentureCompleteAt.HasValue &&
                                        status.NextVentureCompleteAt.Value <= DateTimeOffset.UtcNow.AddSeconds(this.ActionConfig.AutoRetainerRemainingTime);

                if (!hasCompleted && !withinWaitWindow)
                {
                    this.Stop();
                    return;
                }

                if (!hasCompleted && withinWaitWindow)
                {
                    this.phase = RetainerPhase.WaitWindow;
                    return;
                }

                this.runner = new OmniOperationRunner(
                    "OmniAutoRetainerPoll",
                    () => OmniToolbox_IPCSubscriber.StartAutoRetainerAsync("collect"),
                    OmniToolbox_IPCSubscriber.GetAutoRetainerOperationAsync,
                    OmniToolbox_IPCSubscriber.CancelAutoRetainerAsync);
                this.phase = RetainerPhase.Running;
                break;

            case RetainerPhase.Running:
                if (this.runner == null)
                {
                    this.Stop();
                    return;
                }

                if (this.runner.Update())
                {
                    if (!this.runner.Succeeded && !string.IsNullOrEmpty(this.runner.FailureReason))
                        Svc.Log.Warning($"AutoRetainerHelper (OmniToolbox.AutoRetainer) finished with error: {this.runner.FailureReason}");
                    this.runner = null;
                    this.Stop();
                }
                break;
        }
    }
}
