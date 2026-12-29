using AutoDuty.Configurations;
using AutoDuty.IPC;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AutoDuty.Helpers;

public class ExtractHelper : ActiveHelperBase<ExtractHelper, ExtractLoopActionConfig>
{
    public override string Name => nameof(ExtractHelper);
    public override string DisplayName => "Extracting Materia";

    public override string[]? Commands { get; init; } = ["extract"];
    public override string? CommandDescription { get; init; } = "Extracts materia from equipment via OmniToolbox";

    private OmniOperationRunner? runner;

    internal override void Start()
    {
        if (!QuestManager.IsQuestComplete(66174))
        {
            Svc.Log.Info("Materia Extraction requires having completed quest: Forging the Spirit");
            return;
        }

        if (!OmniToolbox_IPCSubscriber.IsEnabled)
        {
            Svc.Log.Warning("ExtractHelper requires OmniToolbox (AutoMateriaExtraction module).");
            return;
        }

        string scope = this.ActionConfig.AutoExtractAll ? "all" : "equipped";
        this.runner = new OmniOperationRunner(
            "OmniAutoMateriaExtractionPoll",
            () => OmniToolbox_IPCSubscriber.StartAutoMateriaExtractionAsync(scope),
            OmniToolbox_IPCSubscriber.GetAutoMateriaExtractionOperationAsync,
            OmniToolbox_IPCSubscriber.CancelAutoMateriaExtractionAsync);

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
        if (Plugin.States.HasFlag(PluginState.Navigating) || InDungeon)
        {
            this.Stop();
            return;
        }

        Plugin.action = Loc.Get("Runtime.Actions.Extract");

        if (this.runner == null)
        {
            this.Stop();
            return;
        }

        if (this.runner.Update())
        {
            if (!this.runner.Succeeded && !string.IsNullOrEmpty(this.runner.FailureReason))
                Svc.Log.Warning($"ExtractHelper (OmniToolbox.AutoMateriaExtraction) finished with error: {this.runner.FailureReason}");
            this.runner = null;
            this.Stop();
        }
    }
}
