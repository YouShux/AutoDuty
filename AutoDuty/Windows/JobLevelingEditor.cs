using System;
using AutoDuty.Configurations;
using AutoDuty.Data;
using AutoDuty.Helpers;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using ECommons.ExcelServices;
using ECommons.GameFunctions;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace AutoDuty.Windows;

internal static class JobLevelingEditor
{
    internal static unsafe void Draw()
    {
        JobLevelingConfig jobLeveling = AutoDuty.Configuration.Meta.JobLeveling;
        bool enabled = jobLeveling.Enabled;
        if (ImGui.Checkbox(Loc.Get("MainTab.JobLeveling.Enable"), ref enabled))
        {
            jobLeveling.Enabled = enabled;
            if (enabled && !Plugin.LevelingEnabled)
                Plugin.LevelingModeEnum = AutoDuty.Configuration.Meta.DutyModeEnum == DutyMode.Trust ? LevelingMode.Trust_Solo : LevelingMode.Support;
            ConfigurationProfileV2.Save();
        }

        if (!jobLeveling.Enabled)
            return;

        ImGui.TextWrapped(Loc.Get("MainTab.JobLeveling.Help"));
        DrawProgress();

        RaptureGearsetModule* gearsetModule = RaptureGearsetModule.Instance();
        int removeIndex = -1;
        int swapFrom = -1;
        int swapTo = -1;

        for (int i = 0; i < jobLeveling.Targets.Count; i++)
        {
            using ImRaii.IdDisposable idScope = ImRaii.PushId($"JobLeveling{i}");
            JobLevelingTarget target = jobLeveling.Targets[i];

            string gearsetLabel = Loc.Get("MainTab.JobLeveling.InvalidGearset", target.GearsetId + 1);
            if (target.GearsetId is >= 0 and < 100 && gearsetModule != null && gearsetModule->IsValidGearset(target.GearsetId))
                gearsetLabel = $"{target.GearsetId + 1}: {gearsetModule->GetGearset(target.GearsetId)->NameString}";

            ImGui.Text($"{i + 1}. {(Job)target.ClassJobId} Lv.{PlayerHelper.GetCurrentLevelFromSheet((Job)target.ClassJobId)}");
            ImGui.SameLine();

            using (ImRaii.Disabled(i == 0))
            {
                if (ImGui.SmallButton("↑"))
                {
                    swapFrom = i;
                    swapTo = i - 1;
                }
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(i == jobLeveling.Targets.Count - 1))
            {
                if (ImGui.SmallButton("↓"))
                {
                    swapFrom = i;
                    swapTo = i + 1;
                }
            }

            ImGui.SameLine();
            if (ImGui.SmallButton(Loc.Get("MainTab.JobLeveling.Remove")))
                removeIndex = i;

            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            if (ImGui.BeginCombo("##Gearset", gearsetLabel))
            {
                if (gearsetModule != null)
                {
                    for (int gs = 0; gs < 100; gs++)
                    {
                        if (!IsLevelingGearset(gearsetModule, gs))
                            continue;

                        RaptureGearsetModule.GearsetEntry* entry = gearsetModule->GetGearset(gs);
                        if (ImGui.Selectable($"{gs + 1}: {entry->NameString}##{gs}", target.GearsetId == gs))
                        {
                            target.GearsetId = gs;
                            target.ClassJobId = entry->ClassJob;
                            ConfigurationProfileV2.Save();
                        }
                    }
                }
                ImGui.EndCombo();
            }

            int targetLevel = target.TargetLevel;
            ImGui.SetNextItemWidth(100f * ImGuiHelpers.GlobalScale);
            if (ImGui.InputInt(Loc.Get("MainTab.JobLeveling.TargetLevel"), ref targetLevel, 0, 0))
            {
                target.TargetLevel = Math.Clamp(targetLevel, 1, 100);
                ConfigurationProfileV2.Save();
            }

            bool stopAfter = target.StopAfter;
            if (ImGui.Checkbox(Loc.Get("MainTab.JobLeveling.StopAfter"), ref stopAfter))
            {
                target.StopAfter = stopAfter;
                ConfigurationProfileV2.Save();
            }

            ImGui.Separator();
        }

        if (removeIndex >= 0)
        {
            jobLeveling.Targets.RemoveAt(removeIndex);
            ConfigurationProfileV2.Save();
        }
        else if (swapFrom >= 0)
        {
            (jobLeveling.Targets[swapFrom], jobLeveling.Targets[swapTo]) = (jobLeveling.Targets[swapTo], jobLeveling.Targets[swapFrom]);
            ConfigurationProfileV2.Save();
        }

        if (!ImGui.BeginCombo("##AddLevelingJob", Loc.Get("MainTab.JobLeveling.Add")))
            return;

        if (gearsetModule != null)
        {
            for (int gs = 0; gs < 100; gs++)
            {
                if (!IsLevelingGearset(gearsetModule, gs))
                    continue;

                RaptureGearsetModule.GearsetEntry* entry = gearsetModule->GetGearset(gs);
                if (ImGui.Selectable($"{gs + 1}: {entry->NameString}##Add{gs}", false))
                {
                    jobLeveling.Targets.Add(new JobLevelingTarget
                    {
                        GearsetId = gs,
                        ClassJobId = entry->ClassJob
                    });
                    ConfigurationProfileV2.Save();
                }
            }
        }
        ImGui.EndCombo();
    }

    private static unsafe bool IsLevelingGearset(RaptureGearsetModule* module, int gearsetId)
    {
        if (!module->IsValidGearset(gearsetId))
            return false;

        Job job = (Job)module->GetGearset(gearsetId)->ClassJob;
        return job != Job.ADV && job.GetCombatRole() != CombatRole.NonCombat && job is not (Job.BLU or Job.BST);
    }

    internal static void DrawProgress()
    {
        int currentIndex = JobLevelingManager.CurrentIndex;
        if (JobLevelingManager.IsActive && currentIndex >= 0 && currentIndex < AutoDuty.Configuration.Meta.JobLeveling.Targets.Count)
        {
            JobLevelingTarget target = AutoDuty.Configuration.Meta.JobLeveling.Targets[currentIndex];
            ImGui.TextWrapped(Loc.Get(
                "MainTab.JobLeveling.Progress",
                currentIndex + 1,
                AutoDuty.Configuration.Meta.JobLeveling.Targets.Count,
                (Job)target.ClassJobId,
                PlayerHelper.GetCurrentLevelFromSheet((Job)target.ClassJobId),
                target.TargetLevel));
        }
    }
}
