namespace AutoDuty.Data;

public sealed class JobLevelingTarget
{
    public int GearsetId { get; set; }
    public uint ClassJobId { get; set; }
    public int TargetLevel { get; set; } = 100;
    public bool StopAfter { get; set; }
}
