using System;
using System.Collections.Generic;
using AutoDuty.Data;

namespace AutoDuty.Configurations;

public sealed class JobLevelingConfig
{
    public bool Enabled { get; set; }
    public List<JobLevelingTarget> Targets { get; set; } = [];

    public int FindNextTarget(int startIndex, Func<uint, int> getLevel)
    {
        for (int i = Math.Max(0, startIndex); i < this.Targets.Count; i++)
        {
            if (getLevel(this.Targets[i].ClassJobId) < this.Targets[i].TargetLevel)
                return i;
        }
        return -1;
    }
}
