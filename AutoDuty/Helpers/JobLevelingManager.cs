using System;
using AutoDuty.Configurations;
using AutoDuty.Data;
using AutoDuty.Windows;
using Dalamud.Game.ClientState.Conditions;
using ECommons.Automation.NeoTaskManager;
using ECommons.DalamudServices;
using ECommons.ExcelServices;
using ECommons.GameFunctions;
using ECommons.Throttlers;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace AutoDuty.Helpers;

internal static class JobLevelingManager
{
    private static LevelingMode requestedMode;

    internal static bool Enabled =>
        AutoDuty.Configuration.Meta.AutoDutyModeEnum == AutoDutyMode.Looping &&
        AutoDuty.Configuration.Meta.JobLeveling.Enabled &&
        Plugin.LevelingEnabled;

    internal static bool IsActive { get; private set; }
    internal static bool IsSwitching { get; private set; }
    internal static int CurrentIndex { get; private set; } = -1;

    internal static void Start(Action onReady)
    {
        JobLevelingConfig config = AutoDuty.Configuration.Meta.JobLeveling;
        if (config.Targets.Count == 0)
        {
            MainWindow.ShowPopup(Loc.Get("MainTab.JobLeveling.Title"), Loc.Get("MainTab.JobLeveling.Empty"));
            return;
        }

        if (config.FindNextTarget(0, GetLevel) < 0)
        {
            MainWindow.ShowPopup(Loc.Get("MainTab.JobLeveling.Title"), Loc.Get("MainTab.JobLeveling.AllComplete"));
            return;
        }

        requestedMode = Plugin.LevelingModeEnum;
        CurrentIndex = -1;
        IsActive = true;
        Plugin.Stage = Stage.Looping;
        Plugin.States |= PluginState.Looping;
        Plugin.taskManager.Abort();
        PrepareNextJob(onReady, () => Plugin.Stage = Stage.Stopped);
    }

    internal static void PrepareNextJob(Action onReady, Action onComplete)
    {
        Plugin.taskManager.Enqueue(() =>
        {
            JobLevelingConfig config = AutoDuty.Configuration.Meta.JobLeveling;
            if (CurrentIndex >= 0 && CurrentIndex < config.Targets.Count)
            {
                JobLevelingTarget current = config.Targets[CurrentIndex];
                if (GetLevel(current.ClassJobId) >= current.TargetLevel)
                {
                    Svc.Log.Info($"Job leveling target reached: job={current.ClassJobId}, level={current.TargetLevel}");
                    if (current.StopAfter)
                    {
                        IsActive = false;
                        onComplete();
                        return;
                    }
                    CurrentIndex++;
                }
            }

            CurrentIndex = config.FindNextTarget(CurrentIndex, GetLevel);
            if (CurrentIndex < 0)
            {
                IsActive = false;
                Svc.Log.Info("All job leveling targets completed");
                onComplete();
                return;
            }

            JobLevelingTarget target = config.Targets[CurrentIndex];
            if (!IsValidTarget(target))
            {
                Fail(Loc.Get("MainTab.JobLeveling.InvalidTarget", CurrentIndex + 1));
                return;
            }

            IsSwitching = true;
            long startedAt = 0;
            Plugin.taskManager.Enqueue(() =>
            {
                startedAt = startedAt == 0 ? Environment.TickCount64 : startedAt;
                if (Environment.TickCount64 - startedAt >= 20_000)
                {
                    Fail(Loc.Get("MainTab.JobLeveling.SwitchFailed", target.GearsetId + 1));
                    return true;
                }
                return TryEquipTarget(target);
            }, "JobLeveling-EquipGearset", new TaskManagerConfiguration(30_000));

            Plugin.taskManager.EnqueueDelay(500);
            Plugin.taskManager.Enqueue(() =>
            {
                if (!IsValidTarget(target) || (uint)Player.Job != (byte)target.ClassJobId)
                {
                    Fail(Loc.Get("MainTab.JobLeveling.SwitchFailed", target.GearsetId + 1));
                    return;
                }

                AutoDuty.Configuration.Meta.dutyModeEnum = requestedMode.IsTrustLeveling() ? DutyMode.Trust : DutyMode.Support;
                Plugin.LevelingModeEnum = requestedMode;
                IsSwitching = false;

                if (Plugin.CurrentTerritoryContent == null)
                {
                    Fail(Loc.Get("MainTab.JobLeveling.NoDuty", target.GearsetId + 1));
                    return;
                }

                SchedulerHelper.ScheduleAction(
                    "JobLevelingContinue",
                    onReady,
                    () => IsActive && Plugin.Stage != Stage.Paused && !Plugin.taskManager.IsBusy);
            }, "JobLeveling-SelectDuty");
        }, "JobLeveling-PrepareTarget");
    }

    private static int GetLevel(uint classJobId) =>
        PlayerHelper.GetCurrentLevelFromSheet((Job)classJobId);

    internal static unsafe bool IsValidTarget(JobLevelingTarget target)
    {
        if (target.GearsetId is < 0 or >= 100 || target.ClassJobId == 0 || target.TargetLevel is < 1 or > 100)
            return false;

        RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
        if (gearsetModule == null || !gearsetModule->IsValidGearset(target.GearsetId))
            return false;

        Job job = (Job)target.ClassJobId;
        int minLevel = requestedMode.IsTrustLeveling() ? 71 : 15;
        return gearsetModule->GetGearset(target.GearsetId)->ClassJob == target.ClassJobId &&
               job.GetCombatRole() != CombatRole.NonCombat &&
               job is not (Job.BLU or Job.BST) &&
               GetLevel(target.ClassJobId) >= minLevel;
    }

    private static unsafe bool TryEquipTarget(JobLevelingTarget target)
    {
        if (!PlayerHelper.IsReadyFull || InDungeon || Svc.Condition[ConditionFlag.InCombat])
            return false;

        if (!IsValidTarget(target))
        {
            Fail(Loc.Get("MainTab.JobLeveling.InvalidTarget", CurrentIndex + 1));
            return true;
        }

        RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
        if (gearsetModule->CurrentGearsetIndex == target.GearsetId && (uint)Player.Job == (byte)target.ClassJobId)
            return true;

        if (EzThrottler.Throttle("JobLevelingEquipGearset", 1000))
            gearsetModule->EquipGearset(target.GearsetId);

        return false;
    }

    private static void Fail(string message)
    {
        Svc.Log.Error(message);
        Plugin.Stage = Stage.Stopped;
        MainWindow.ShowPopup(Loc.Get("MainTab.JobLeveling.Title"), message);
    }

    internal static void Reset()
    {
        IsActive = false;
        IsSwitching = false;
        CurrentIndex = -1;
        SchedulerHelper.DescheduleAction("JobLevelingContinue");
        SchedulerHelper.DescheduleAction("LoopContinueTask");
    }
}
