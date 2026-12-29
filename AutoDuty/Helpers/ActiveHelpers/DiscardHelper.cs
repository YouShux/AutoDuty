using System.Threading.Tasks;
using AutoDuty.Configurations;
using AutoDuty.IPC;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.Throttlers;

namespace AutoDuty.Helpers;

public class DiscardHelper : ActiveHelperBase<DiscardHelper, DiscardItemsLoopActionConfig>
{
    private const string MODULE_NAME = "ItemManagement";

    public override string Name { get; } = nameof(DiscardHelper);
    public override string DisplayName { get; } = "Discarding Items";

    private bool started;
    private Task<string?>? pendingTask;

    internal override void Start()
    {
        if (!OmniToolbox_IPCSubscriber.IsEnabled)
        {
            Svc.Log.Warning("DiscardHelper requires OmniToolbox (ItemManagement module).");
            return;
        }

        this.started = false;
        this.pendingTask = null;
        base.Start();
    }

    internal override void Stop()
    {
        if (this.started && OmniToolbox_IPCSubscriber.IsEnabled)
            _ = OmniToolbox_IPCSubscriber.StopAutomationAsync(MODULE_NAME);
        this.started = false;
        this.pendingTask = null;
        base.Stop();
    }

    protected override void HelperUpdate(IFramework framework)
    {
        if (!this.UpdateBase() || !PlayerHelper.IsReadyFull)
            return;

        if (!this.started)
        {
            if (this.pendingTask == null)
            {
                this.pendingTask = OmniToolbox_IPCSubscriber.StartAutomationAsync(MODULE_NAME, "run", string.Empty);
                return;
            }

            if (!this.pendingTask.IsCompleted)
                return;

            string? json = this.pendingTask.IsCompletedSuccessfully ? this.pendingTask.Result : null;
            this.pendingTask = null;
            OmniOperationRequest req = OmniToolbox_IPCSubscriber.ParseOperationRequest(json);
            if (!req.Available || !req.Accepted)
            {
                Svc.Log.Warning($"DiscardHelper (OmniToolbox ItemManagement) rejected: {req.Error ?? "unavailable"}");
                this.Stop();
                return;
            }

            this.started = true;
            return;
        }

        if (this.pendingTask == null)
        {
            if (EzThrottler.Throttle("OmniItemManagementPoll", 400))
                this.pendingTask = OmniToolbox_IPCSubscriber.GetAutomationStatusAsync(MODULE_NAME);
            return;
        }

        if (!this.pendingTask.IsCompleted)
            return;

        string? statusJson = this.pendingTask.IsCompletedSuccessfully ? this.pendingTask.Result : null;
        this.pendingTask = null;
        OmniAutomationStatus status = OmniToolbox_IPCSubscriber.ParseAutomationStatus(statusJson);
        if (!status.Available || !status.Busy)
        {
            this.started = false;
            this.Stop();
        }
    }
}
