using System.Numerics;
using AutoDuty.Configurations;
using AutoDuty.IPC;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using ECommons.ExcelServices;

namespace AutoDuty.Helpers;

public class GCTurninHelper : ActiveHelperBase<GCTurninHelper, GCTurnInLoopActionConfig>
{
    public override string Name { get; } = nameof(GCTurninHelper);
    public override string DisplayName { get; } = "GC Turnin";

    public override string[]? Commands { get; init; } = ["turnin", "gcturnin"];
    public override string? CommandDescription { get; init; } = "Automatically turns in items into the Grand Company Supply via OmniToolbox";

    protected override int TimeOut { get; set; } = 600_000;

    internal static Vector3 GCSupplyLocation =>
        PlayerHelper.GetGrandCompany() switch
        {
            GrandCompany.Maelstrom => new Vector3(94.02183f, 40.27537f, 74.475525f),
            GrandCompany.TwinAdder => new Vector3(-68.678566f, -0.5015295f, -8.470145f),
            _ => new Vector3(-142.82619f, 4.0999994f, -106.31349f),
        };

    private OmniOperationRunner? runner;

    internal override void Start()
    {
        if (!OmniToolbox_IPCSubscriber.IsEnabled)
        {
            Svc.Log.Warning("GCTurninHelper requires OmniToolbox (AutoGCSeal module).");
            return;
        }

        if (PlayerHelper.GetGrandCompanyRank() <= 5)
        {
            Svc.Log.Info("GC Turnin requires GC Rank 6 or Higher");
            return;
        }

        this.runner = new OmniOperationRunner(
            "OmniAutoGCSealPoll",
            OmniToolbox_IPCSubscriber.StartAutoGCSealAsync,
            OmniToolbox_IPCSubscriber.GetAutoGCSealOperationAsync,
            OmniToolbox_IPCSubscriber.CancelAutoGCSealAsync);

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
            this.DebugLog("AutoDuty is Started, Stopping GCTurninHelper");
            this.Stop();
            return;
        }

        Plugin.action = Loc.Get("Runtime.Actions.TurningIn");

        if (this.runner == null)
        {
            this.Stop();
            return;
        }

        if (this.runner.Update())
        {
            if (!this.runner.Succeeded && !string.IsNullOrEmpty(this.runner.FailureReason))
                Svc.Log.Warning($"GCTurninHelper (OmniToolbox.AutoGCSeal) finished with error: {this.runner.FailureReason}");
            this.runner = null;
            this.Stop();
        }
    }
}
