using ECommons.DalamudServices;
using ECommons.EzIpcManager;
using ECommons.Reflection;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using System.Globalization;
using System.Numerics;
using static ECommons.IPC.ECommonsIPC;
using static global::AutoDuty.Data.Enums;

// ReSharper disable InconsistentNaming
#nullable disable

namespace AutoDuty.IPC;

using Configurations;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Data;
using ECommons.GameFunctions;
using ECommons.IPC.Subscribers.AutoRetainer;
using ECommons.IPC.Subscribers.Lifestream;
using ECommons.IPC.Subscribers.RotationSolverReborn;
using ECommons.IPC.Subscribers.Skippy;
using Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WrathCombo.API;
using WrathCombo.API.Enum;

internal static class AutoRetainer_IPCSubscriber
{
    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("AutoRetainer");

    internal static bool IsBusy() =>
        AutoRetainer.IsBusy();

    internal static void AbortAllTasks() =>
        AutoRetainer.AbortAllTasks();

    internal static void EnableSingleMultiMode(MultiModeType? type) =>
        AutoRetainer.EnableSingleMultiMode(type);

    internal static bool GetMultiModeState() =>
        AutoRetainer.GetMultiModeStatus();
}

internal static class BossMod_IPCSubscriber
{
    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("BossMod") || IPCSubscriber_Common.IsReady("BossModReborn");
    internal static bool IsRebornEnabled => BossModReborn.Available;

    public static bool HasModuleByDataId(uint id) => BossMod.HasModuleByDataId(id);
    public static void DisableModule(string moduleName, bool disable)
    {
        if(AutoDuty.Configuration.DutyConfig.AutoManageBossModAISettings)
        {
            Svc.Log.Debug($"BossMod IPC - Disabling Module: {moduleName}, Disable: {disable}");
            BossMod.DisableModule(moduleName, disable);
        }
    }

    public static void AddPreset(string name, string preset)
    {
        if (BossMod.Presets_Get(name) == null)
            Svc.Log.Debug($"BossMod Adding Preset: {name} {BossMod.Presets_Create(preset, true)}");
    }

    public static void RefreshPreset(string name, string preset)
    {
        if (BossMod.Presets_Get(name) != null)
            BossMod.Presets_Delete(name);
        AddPreset(name, preset);
    }

    public static void SetPreset(string name, string preset)
    {
        if (AutoDuty.Configuration.DutyConfig.AutoManageBossModAISettings)
            if (BossMod.Presets_GetActive() != name)
            {
                Svc.Log.Debug($"BossMod Setting Preset: {name}");
                AddPreset(name, preset);
                BossMod.Presets_SetActive(name);
            }
    }

    public static void DisablePresets()
    {
        if (AutoDuty.Configuration.DutyConfig.AutoManageBossModAISettings)
            if (BossMod.Presets_GetActive() != null)
            {
                Svc.Log.Debug($"BossMod Disabling Presets");
                BossMod.Presets_ClearActive();
            }
    }

    public static readonly Dictionary<string, string> RestoreValues = [];

    public static void SetBasicSettings(bool restore)
    {
        if (!IsEnabled || !Configuration.DutyConfig.AutoManageBossModAISettings)
            return;

        if (restore && BossModReborn.Available)
        {
            BossModReborn.Configuration_ClearTransient();
            return;
        }

        static string SaveKey(string[] cfg) => string.Join(".", cfg);

        void SetBossModConfig(string[] cfg, string value, bool save)
        {
            string saveKey = SaveKey(cfg);

            if (restore)
            {
                if(RestoreValues.TryGetValue(saveKey, out string restoreValue))
                {
                    BossMod.Configuration([.. cfg, restoreValue], save);
                    RestoreValues.Remove(saveKey);
                }
                return;
            }

            if (RestoreValues.ContainsKey(saveKey))
                return;


            if (BossModReborn.Available)
            {
                BossModReborn.Configuration_SetTransient([.. cfg, value]);
                return;
            }

            RestoreValues[saveKey] = BossMod.Configuration(cfg, false)?.FirstOrDefault();
            BossMod.Configuration([..cfg, value], save);
        }

        SetBossModConfig(["ActionTweaksConfig", "PreventMovingWhileCasting"], "true", false);
        SetBossModConfig(["ActionTweaksConfig", "GTMode"],                    "2",    false);
        SetBossModConfig(["ActionTweaksConfig", "DashSafety"],                "true", false);
        SetBossModConfig(["ActionTweaksConfig", "DashSafetyExtra"],           "true", false);
        SetBossModConfig(["BossmoduleConfig", "AllowAutomaticActions"],       "true", false);
        SetBossModConfig(["BossmoduleConfig", "AllowAutomaticInteract"],      "true", true);
    }

    public static void SetRange(float range)
    {
        if (AutoDuty.Configuration.DutyConfig.AutoManageBossModAISettings)
        {
            Svc.Log.Debug($"BossMod Setting Range to: {range}");

            BossMod.Presets_AddTransientStrategy("AutoDuty",         "BossMod.Autorotation.MiscAI.StayCloseToTarget", "range", MathF.Round(range, 1).ToString(CultureInfo.InvariantCulture));
            BossMod.Presets_AddTransientStrategy("AutoDuty Passive", "BossMod.Autorotation.MiscAI.StayCloseToTarget", "range", MathF.Round(range, 1).ToString(CultureInfo.InvariantCulture));
        }
    }

    public enum DestinationStrategy { None, Pathfind, Explicit }

    public static void SetMovement(bool on)
    {
        if (AutoDuty.Configuration.DutyConfig.AutoManageBossModAISettings)
        {
            Svc.Log.Debug($"BossMod Setting Movement: {on}");

            string destinationStrategy = (on ? DestinationStrategy.Pathfind : DestinationStrategy.None).ToString();

            BossMod.Presets_AddTransientStrategy("AutoDuty",         "BossMod.Autorotation.MiscAI.NormalMovement", "Destination", destinationStrategy);
            BossMod.Presets_AddTransientStrategy("AutoDuty Passive", "BossMod.Autorotation.MiscAI.NormalMovement", "Destination", destinationStrategy);
        }
    }

    public static void SetPositional(Positional positional)
    {
        if (AutoDuty.Configuration.DutyConfig.AutoManageBossModAISettings)
        {
            Svc.Log.Debug($"BossMod Setting Positional: {positional}");

            BossMod.Presets_AddTransientStrategy("AutoDuty Passive", "BossMod.Autorotation.MiscAI.GoToPositional", "Positional", positional.ToString());
        }
    }

    public static void StayCloseToTank(bool close)
    {
        if (AutoDuty.Configuration.DutyConfig.AutoManageBossModAISettings)
        {
            string role = close ? nameof(Enums.Role.Tank) : "None";

            BossMod.Presets_AddTransientStrategy("AutoDuty",         "BossMod.Autorotation.MiscAI.StayCloseToPartyRole", "Role", role);
            BossMod.Presets_AddTransientStrategy("AutoDuty Passive", "BossMod.Autorotation.MiscAI.StayCloseToPartyRole", "Role", role);
        }
    }
}

    
internal static class YesAlready_IPCSubscriber
{
    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("YesAlready");

    public static bool IsPluginEnabled => YesAlready.IsPluginEnabled();

    public static void SetState(bool on) => 
        YesAlready.SetPluginEnabled(on);
}

internal static class Gearsetter_IPCSubscriber
{
    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("Gearsetter");

    internal static List<(uint ItemId, InventoryType? SourceInventory, byte? SourceInventorySlot, RaptureGearsetModule.GearsetItemIndex TargetSlot)> GetRecommendationsForGearset(byte gearset) =>
        Gearsetter.GetRecommendationsForGearset(gearset);
}

internal static class Stylist_IPCSubscriber
{
    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("Stylist");
    internal static void UpdateCurrentGearsetEx(bool? moveItemsFromInventory, bool? shouldEquip) =>
        Stylist.UpdateCurrentGearsetEx(moveItemsFromInventory, shouldEquip);

    internal static bool IsBusy    => Stylist.IsBusy();
}


#nullable enable
internal static class Navex_IPCSubscriber
{
    internal const string INTERNAL_NAME = "Navex";

    private const int PLAN_POLL_INTERVAL_MS = 16;
    private const int PLAN_MODE_HYBRID = 0;
    private const int PLAN_MODE_GROUND = 1;

    private const int PLAN_STATE_INVALID = 0;
    private const int PLAN_STATE_PLANNING = 1;
    private const int PLAN_STATE_READY = 2;
    private const int PLAN_STATE_MOVING = 3;
    private const int PLAN_STATE_PAUSED = 4;
    private const int PLAN_STATE_ARRIVED = 5;
    private const int PLAN_STATE_CANCELED = 6;
    private const int PLAN_STATE_USER_CANCELED = 7;
    private const int PLAN_STATE_PLAN_FAILED = 8;
    private const int PLAN_STATE_STUCK_ABORTED = 9;

    private static readonly object SyncRoot = new();
    private static readonly HashSet<ulong> PendingQueryPlans = [];

    private static IDalamudPluginInterface? cachedInterface;
    private static ICallGateSubscriber<bool>? navIsReadyIpc;
    private static ICallGateSubscriber<bool>? navIsGroundReadyIpc;
    private static ICallGateSubscriber<bool>? navIsFlightReadyIpc;
    private static ICallGateSubscriber<bool>? navIsFlightSupportedIpc;
    private static ICallGateSubscriber<bool>? navIsBuildingIpc;
    private static ICallGateSubscriber<float>? navGroundProgressIpc;
    private static ICallGateSubscriber<float>? navFlightProgressIpc;
    private static ICallGateSubscriber<bool>? navReloadIpc;
    private static ICallGateSubscriber<bool>? navRebuildIpc;
    private static ICallGateSubscriber<Vector3, Vector3, Vector3?>? queryGroundNearestPointIpc;
    private static ICallGateSubscriber<Vector2, Vector3?>? queryResolveWorldXzIpc;
    private static ICallGateSubscriber<Vector3, Vector3, int, float, ulong>? planCreateIpc;
    private static ICallGateSubscriber<ulong, bool>? planCancelIpc;
    private static ICallGateSubscriber<ulong, (int State, int PathStatus, int CurrentStep, int TotalSteps, int CurrentAction, Vector3? Destination, List<Vector3> Waypoints)>? planGetInfoIpc;
    private static ICallGateSubscriber<ulong, object>? planReleaseIpc;
    private static ICallGateSubscriber<Vector3, int, float, ulong>? moveToIpc;
    private static ICallGateSubscriber<ulong>? moveCurrentPlanIdIpc;
    private static ICallGateSubscriber<object>? moveStopIpc;
    private static ICallGateSubscriber<bool, object>? moveSetPausedIpc;

    private static ulong activeMovePlanId;
    private static bool movementAllowed = true;
    private static float currentTolerance = 0.25f;
    private static bool alignCamera;

    private static IDalamudPluginInterface GetInterface()
    {
        IDalamudPluginInterface current = AutoDuty.PluginInterface;
        if (!ReferenceEquals(cachedInterface, current))
        {
            cachedInterface = current;
            navIsReadyIpc = null;
            navIsGroundReadyIpc = null;
            navIsFlightReadyIpc = null;
            navIsFlightSupportedIpc = null;
            navIsBuildingIpc = null;
            navGroundProgressIpc = null;
            navFlightProgressIpc = null;
            navReloadIpc = null;
            navRebuildIpc = null;
            queryGroundNearestPointIpc = null;
            queryResolveWorldXzIpc = null;
            planCreateIpc = null;
            planCancelIpc = null;
            planGetInfoIpc = null;
            planReleaseIpc = null;
            moveToIpc = null;
            moveCurrentPlanIdIpc = null;
            moveStopIpc = null;
            moveSetPausedIpc = null;
        }
        return current;
    }

    private static ICallGateSubscriber<bool> EnsureNavIsReady() => navIsReadyIpc ??= GetInterface().GetIpcSubscriber<bool>("Navex.Nav.IsReady");
    private static ICallGateSubscriber<bool> EnsureNavIsGroundReady() => navIsGroundReadyIpc ??= GetInterface().GetIpcSubscriber<bool>("Navex.Nav.IsGroundReady");
    private static ICallGateSubscriber<bool> EnsureNavIsFlightReady() => navIsFlightReadyIpc ??= GetInterface().GetIpcSubscriber<bool>("Navex.Nav.IsFlightReady");
    private static ICallGateSubscriber<bool> EnsureNavIsFlightSupported() => navIsFlightSupportedIpc ??= GetInterface().GetIpcSubscriber<bool>("Navex.Nav.IsFlightSupported");
    private static ICallGateSubscriber<bool> EnsureNavIsBuilding() => navIsBuildingIpc ??= GetInterface().GetIpcSubscriber<bool>("Navex.Nav.IsBuilding");
    private static ICallGateSubscriber<float> EnsureNavGroundProgress() => navGroundProgressIpc ??= GetInterface().GetIpcSubscriber<float>("Navex.Nav.GroundProgress");
    private static ICallGateSubscriber<float> EnsureNavFlightProgress() => navFlightProgressIpc ??= GetInterface().GetIpcSubscriber<float>("Navex.Nav.FlightProgress");
    private static ICallGateSubscriber<bool> EnsureNavReload() => navReloadIpc ??= GetInterface().GetIpcSubscriber<bool>("Navex.Nav.Reload");
    private static ICallGateSubscriber<bool> EnsureNavRebuild() => navRebuildIpc ??= GetInterface().GetIpcSubscriber<bool>("Navex.Nav.Rebuild");
    private static ICallGateSubscriber<Vector3, Vector3, Vector3?> EnsureQueryGroundNearestPoint() => queryGroundNearestPointIpc ??= GetInterface().GetIpcSubscriber<Vector3, Vector3, Vector3?>("Navex.Query.Ground.NearestPoint");
    private static ICallGateSubscriber<Vector2, Vector3?> EnsureQueryResolveWorldXz() => queryResolveWorldXzIpc ??= GetInterface().GetIpcSubscriber<Vector2, Vector3?>("Navex.Query.ResolveWorldXZ");
    private static ICallGateSubscriber<Vector3, Vector3, int, float, ulong> EnsurePlanCreate() => planCreateIpc ??= GetInterface().GetIpcSubscriber<Vector3, Vector3, int, float, ulong>("Navex.Plan.Create");
    private static ICallGateSubscriber<ulong, bool> EnsurePlanCancel() => planCancelIpc ??= GetInterface().GetIpcSubscriber<ulong, bool>("Navex.Plan.Cancel");
    private static ICallGateSubscriber<ulong, (int State, int PathStatus, int CurrentStep, int TotalSteps, int CurrentAction, Vector3? Destination, List<Vector3> Waypoints)> EnsurePlanGetInfo() => planGetInfoIpc ??= GetInterface().GetIpcSubscriber<ulong, (int, int, int, int, int, Vector3?, List<Vector3>)>("Navex.Plan.GetInfo");
    private static ICallGateSubscriber<ulong, object> EnsurePlanRelease() => planReleaseIpc ??= GetInterface().GetIpcSubscriber<ulong, object>("Navex.Plan.Release");
    private static ICallGateSubscriber<Vector3, int, float, ulong> EnsureMoveTo() => moveToIpc ??= GetInterface().GetIpcSubscriber<Vector3, int, float, ulong>("Navex.Move.To");
    private static ICallGateSubscriber<ulong> EnsureMoveCurrentPlanId() => moveCurrentPlanIdIpc ??= GetInterface().GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID");
    private static ICallGateSubscriber<object> EnsureMoveStop() => moveStopIpc ??= GetInterface().GetIpcSubscriber<object>("Navex.Move.Stop");
    private static ICallGateSubscriber<bool, object> EnsureMoveSetPaused() => moveSetPausedIpc ??= GetInterface().GetIpcSubscriber<bool, object>("Navex.Move.SetPaused");

    private static T TryCall<T>(Func<ICallGateSubscriber<T>> getter, T fallback = default!)
    {
        if (!IPCSubscriber_Common.IsReady(INTERNAL_NAME))
            return fallback;
        try
        {
            ICallGateSubscriber<T> sub = getter();
            return sub.HasFunction ? sub.InvokeFunc() : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static TResult TryCall<T1, TResult>(Func<ICallGateSubscriber<T1, TResult>> getter, T1 a1, TResult fallback = default!)
    {
        if (!IPCSubscriber_Common.IsReady(INTERNAL_NAME))
            return fallback;
        try
        {
            ICallGateSubscriber<T1, TResult> sub = getter();
            return sub.HasFunction ? sub.InvokeFunc(a1) : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static TResult TryCall<T1, T2, TResult>(Func<ICallGateSubscriber<T1, T2, TResult>> getter, T1 a1, T2 a2, TResult fallback = default!)
    {
        if (!IPCSubscriber_Common.IsReady(INTERNAL_NAME))
            return fallback;
        try
        {
            ICallGateSubscriber<T1, T2, TResult> sub = getter();
            return sub.HasFunction ? sub.InvokeFunc(a1, a2) : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static TResult TryCall<T1, T2, T3, TResult>(Func<ICallGateSubscriber<T1, T2, T3, TResult>> getter, T1 a1, T2 a2, T3 a3, TResult fallback = default!)
    {
        if (!IPCSubscriber_Common.IsReady(INTERNAL_NAME))
            return fallback;
        try
        {
            ICallGateSubscriber<T1, T2, T3, TResult> sub = getter();
            return sub.HasFunction ? sub.InvokeFunc(a1, a2, a3) : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static TResult TryCall<T1, T2, T3, T4, TResult>(Func<ICallGateSubscriber<T1, T2, T3, T4, TResult>> getter, T1 a1, T2 a2, T3 a3, T4 a4, TResult fallback = default!)
    {
        if (!IPCSubscriber_Common.IsReady(INTERNAL_NAME))
            return fallback;
        try
        {
            ICallGateSubscriber<T1, T2, T3, T4, TResult> sub = getter();
            return sub.HasFunction ? sub.InvokeFunc(a1, a2, a3, a4) : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static void TryInvokeAction(Func<ICallGateSubscriber<object>> getter)
    {
        if (!IPCSubscriber_Common.IsReady(INTERNAL_NAME))
            return;
        try
        {
            ICallGateSubscriber<object> sub = getter();
            if (sub.HasAction)
                sub.InvokeAction();
        }
        catch
        {
        }
    }

    private static void TryInvokeAction<T1>(Func<ICallGateSubscriber<T1, object>> getter, T1 a1)
    {
        if (!IPCSubscriber_Common.IsReady(INTERNAL_NAME))
            return;
        try
        {
            ICallGateSubscriber<T1, object> sub = getter();
            if (sub.HasAction)
                sub.InvokeAction(a1);
        }
        catch
        {
        }
    }

    internal static bool IsEnabled => IPCSubscriber_Common.IsReady(INTERNAL_NAME) && EnsureNavIsReady().HasFunction;

    internal static bool Nav_IsReady => TryCall(EnsureNavIsReady) || TryCall(EnsureNavIsGroundReady);

    internal static bool Nav_IsBuilding => TryCall(EnsureNavIsBuilding);

    internal static bool GetNav_Reload() => TryCall(EnsureNavReload);

    internal static bool GetNav_Rebuild() => TryCall(EnsureNavRebuild);

    internal static float Nav_BuildProgress
    {
        get
        {
            float gp = TryCall(EnsureNavGroundProgress, -1f);
            if (gp is >= 0f and <= 1f)
                return gp;
            float fp = TryCall(EnsureNavFlightProgress, -1f);
            return fp is >= 0f and <= 1f ? fp : -1f;
        }
    }

    internal static bool SimpleMove_PathfindInProgress => GetActivePlanState() == PLAN_STATE_PLANNING;

    internal static bool Path_IsRunning
    {
        get
        {
            if (NavexWaypointFollower.IsRunning)
                return true;
            int state = GetActivePlanState();
            return state is PLAN_STATE_MOVING or PLAN_STATE_PAUSED;
        }
    }

    internal static int Path_NumWaypoints
    {
        get
        {
            if (NavexWaypointFollower.IsRunning)
                return NavexWaypointFollower.RemainingCount;
            return GetActivePlanInfo().Waypoints?.Count ?? 0;
        }
    }

    internal static float Path_GetTolerance
    {
        get
        {
            lock (SyncRoot)
                return currentTolerance;
        }
    }

    internal static void Path_SetTolerance(float tolerance)
    {
        if (!float.IsFinite(tolerance) || tolerance < 0f)
            return;
        lock (SyncRoot)
            currentTolerance = tolerance;
        if (tolerance > 0f)
            NavexWaypointFollower.Tolerance = tolerance;
    }

    internal static bool Path_GetAlignCamera => alignCamera;

    internal static void Path_SetAlignCamera(bool align) => alignCamera = align;

    internal static void Path_Stop()
    {
        NavexWaypointFollower.Stop();
        ReleaseTrackedMovePlan(stopNavex: true);
    }

    internal static void Path_MoveTo(List<Vector3> points, bool fly)
    {
        if (points == null || points.Count == 0)
            return;
        ReleaseTrackedMovePlan(stopNavex: true);
        float tol = Path_GetTolerance;
        NavexWaypointFollower.Follow(points, fly, tol > 0f ? tol : 0.25f);
    }

    internal static bool SimpleMove_PathfindAndMoveTo(Vector3 position, bool canFly)
    {
        NavexWaypointFollower.Stop();
        ReleaseTrackedMovePlan(stopNavex: false);

        int mode = canFly && TryCall(EnsureNavIsFlightSupported) ? PLAN_MODE_HYBRID : PLAN_MODE_GROUND;
        float tol;
        lock (SyncRoot)
            tol = currentTolerance;

        ulong planId = TryCall(EnsureMoveTo, position, mode, MathF.Max(0f, tol), 0UL);
        if (planId == 0UL)
            return false;

        bool paused;
        lock (SyncRoot)
        {
            activeMovePlanId = planId;
            paused = !movementAllowed;
        }

        if (paused)
            TryInvokeAction(EnsureMoveSetPaused, true);

        return true;
    }

    internal static Vector3? Query_Mesh_PointOnFloor(Vector3 p, bool allowUnlandable, float halfExtentXZ)
    {
        float maxDistSq = halfExtentXZ * halfExtentXZ;
        Vector3? ground = TryCall(EnsureQueryGroundNearestPoint, p, new Vector3(halfExtentXZ, 2048f, halfExtentXZ), (Vector3?)null);
        if (ground.HasValue && PlanarDistanceSquared(ground.Value, p) <= maxDistSq)
            return ground;

        Vector3? resolved = TryCall(EnsureQueryResolveWorldXz, new Vector2(p.X, p.Z), (Vector3?)null);
        if (resolved.HasValue && PlanarDistanceSquared(resolved.Value, p) <= maxDistSq)
            return resolved;

        return null;
    }

    internal static Task<List<Vector3>> Nav_Pathfind(Vector3 from, Vector3 to)
    {
        if (!IsEnabled || !Nav_IsReady)
            return Task.FromResult<List<Vector3>>([]);

        ulong planId = TryCall(EnsurePlanCreate, from, to, PLAN_MODE_GROUND, 0f, 0UL);
        if (planId == 0UL)
            return Task.FromResult<List<Vector3>>([]);

        lock (SyncRoot)
            PendingQueryPlans.Add(planId);

        return WaitForPlanAsync(planId);
    }

    internal static void SetMovementAllowed(bool move)
    {
        lock (SyncRoot)
            movementAllowed = move;

        NavexWaypointFollower.SetPaused(!move);
        if (TryCall(EnsureMoveCurrentPlanId, 0UL) != 0UL)
            TryInvokeAction(EnsureMoveSetPaused, !move);
    }

    internal static void Shutdown()
    {
        ulong[] pending;
        lock (SyncRoot)
        {
            pending = [.. PendingQueryPlans];
            PendingQueryPlans.Clear();
        }

        foreach (ulong planId in pending)
        {
            TryCall(EnsurePlanCancel, planId, false);
            TryInvokeAction(EnsurePlanRelease, planId);
        }

        Path_Stop();
        NavexWaypointFollower.Shutdown();

        lock (SyncRoot)
        {
            movementAllowed = true;
            currentTolerance = 0.25f;
        }
    }

    private static async Task<List<Vector3>> WaitForPlanAsync(ulong planId)
    {
        try
        {
            long deadline = Environment.TickCount64 + 10_000;
            while (Environment.TickCount64 < deadline)
            {
                var (state, _, _, _, _, _, waypoints) = TryCall(EnsurePlanGetInfo, planId, (PLAN_STATE_INVALID, -1, 0, 0, -1, (Vector3?)null, (List<Vector3>)null!));
                if (state != PLAN_STATE_PLANNING)
                    return state is PLAN_STATE_READY or PLAN_STATE_ARRIVED ? (waypoints ?? []) : [];

                await Task.Delay(PLAN_POLL_INTERVAL_MS).ConfigureAwait(false);
            }

            TryCall(EnsurePlanCancel, planId, false);
            return [];
        }
        finally
        {
            lock (SyncRoot)
                PendingQueryPlans.Remove(planId);

            TryInvokeAction(EnsurePlanRelease, planId);
        }
    }

    private static int GetActivePlanState() => GetActivePlanInfo().State;

    private static (int State, int PathStatus, int CurrentStep, int TotalSteps, int CurrentAction, Vector3? Destination, List<Vector3>? Waypoints) GetActivePlanInfo()
    {
        ulong currentId = TryCall(EnsureMoveCurrentPlanId, 0UL);
        ulong trackedId;
        lock (SyncRoot)
            trackedId = activeMovePlanId;

        ulong queryId = currentId != 0UL ? currentId : trackedId;
        if (queryId == 0UL)
            return (PLAN_STATE_INVALID, -1, 0, 0, -1, null, null);

        var (state, pathStatus, currentStep, totalSteps, currentAction, destination, waypoints) = TryCall(EnsurePlanGetInfo, queryId, (PLAN_STATE_INVALID, -1, 0, 0, -1, (Vector3?)null, (List<Vector3>)null!));
        if (currentId == 0UL && trackedId != 0UL && IsTerminalState(state))
            ReleaseFinishedTrackedPlan(trackedId);

        return (state, pathStatus, currentStep, totalSteps, currentAction, destination, waypoints);
    }

    private static void ReleaseFinishedTrackedPlan(ulong planId)
    {
        bool shouldRelease = false;
        lock (SyncRoot)
        {
            if (activeMovePlanId == planId)
            {
                activeMovePlanId = 0UL;
                shouldRelease = true;
            }
        }

        if (shouldRelease)
            TryInvokeAction(EnsurePlanRelease, planId);
    }

    private static void ReleaseTrackedMovePlan(bool stopNavex)
    {
        ulong previousId;
        lock (SyncRoot)
        {
            previousId = activeMovePlanId;
            activeMovePlanId = 0UL;
        }

        if (stopNavex)
            TryInvokeAction(EnsureMoveStop);

        if (previousId != 0UL)
        {
            TryCall(EnsurePlanCancel, previousId, false);
            TryInvokeAction(EnsurePlanRelease, previousId);
        }
    }

    private static bool IsTerminalState(int state) =>
        state is PLAN_STATE_INVALID or PLAN_STATE_ARRIVED or PLAN_STATE_CANCELED or PLAN_STATE_USER_CANCELED or PLAN_STATE_PLAN_FAILED or PLAN_STATE_STUCK_ABORTED;

    private static float PlanarDistanceSquared(Vector3 left, Vector3 right)
    {
        float dx = left.X - right.X;
        float dz = left.Z - right.Z;
        return dx * dx + dz * dz;
    }
}
#nullable disable

internal static class PandorasBox_IPCSubscriber
{
    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("PandorasBox");

    internal static void  SetFeatureEnabled(string feature, bool enabled) => PandorasBox.SetFeatureEnabled(feature, enabled);
    internal static bool? GetFeatureEnabled(string feature) => PandorasBox.GetFeatureEnabled(feature);
}

public static class Wrath_IPCSubscriber
{
    private static Guid? _curLease;

    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("WrathCombo");
        
    /// <summary>
    ///     Checks if the current job has a Single and Multi-Target combo configured
    ///     that are enabled in Auto-Mode.
    /// </summary>
    /// <returns>
    ///     If the user's current job is fully ready for Auto-Rotation.
    /// </returns>
    internal static bool IsCurrentJobAutoRotationReady => WrathIPCWrapper.IsCurrentJobAutoRotationReady();


    private static bool DoThing(Func<SetResult> action)
    {
        SetResult result = action();
        bool      check  = result.CheckResult();
        if (!check && result == SetResult.InvalidLease)
            check = action().CheckResult();
        return check;
    }

    private static bool CheckResult(this SetResult result)
    {
        switch (result)
        {
            case SetResult.Okay:
            case SetResult.OkayWorking:
                return true;
            case SetResult.InvalidLease:
                _curLease = null;
                Register();
                return false;
            case SetResult.BlacklistedLease:
                AutoDuty.Configuration.DutyConfig.AutoManageRotationPluginState = false;
                ConfigurationProfileV2.Save();
                return false;
            case SetResult.IPCDisabled:
            case SetResult.Duplicate:
            case SetResult.PlayerNotAvailable:
            case SetResult.InvalidConfiguration:
            case SetResult.InvalidValue:
            case SetResult.IGNORED:
                return false;
            default:
                throw new ArgumentOutOfRangeException(nameof(result), result, null);
        }
    }

    internal static bool SetJobAutoReady() => 
        Register() && DoThing(() => WrathIPCWrapper.SetCurrentJobAutoRotationReady(_curLease!.Value));

    internal static void SetAutoMode(bool on)
    {
        if (Register())
        {
            bool autoRotationState = DoThing(() => WrathIPCWrapper.SetAutoRotationState(_curLease!.Value, on));
            if (autoRotationState && on)
            {
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.InCombatOnly,       false);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.AutoRez,            true);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.AutoRezDPSJobs,     true);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.IncludeNPCs,        true);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.OnlyAttackInCombat, false);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.AutoCleanse,        true);

                DPSRotationMode dpsConfig = Plugin.currentPlayerItemLevelAndClassJob.Value.GetCombatRole() == CombatRole.Tank ?
                                                AutoDuty.Configuration.DutyConfig.Wrath.TargetingTank :
                                                AutoDuty.Configuration.DutyConfig.Wrath.TargetingNonTank;
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.DPSRotationMode,              dpsConfig);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.HealerRotationMode,           HealerRotationMode.Lowest_Current);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.DPSAlwaysHardTarget,          true);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.HealerAlwaysHardTarget,       true);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.UnTargetAndDisableForPenalty, true);
                WrathIPCWrapper.SetAutoRotationConfigState(_curLease.Value, AutoRotationConfigOption.IgnoreRangeInBoss,            true);
                WrathIPCWrapper.SetVariantReadyForJob(_curLease.Value, (uint) (Plugin.currentPlayerItemLevelAndClassJob.Value ?? Plugin.jobLastKnown), true);
            }
        }
    }

    private static bool Register()
    {
        if (_curLease == null)
        {
            _curLease = WrathIPCWrapper.RegisterForLeaseWithCallback("AutoDuty", "AutoDuty", null);

            if (_curLease == null && IsEnabled)
            {
                AutoDuty.Configuration.DutyConfig.AutoManageRotationPluginState = false;
                ConfigurationProfileV2.Save();
            }
        }
        return _curLease != null;
    }

    internal static void CancelActions(int reason, string s)
    {
        switch ((CancellationReason) reason)
        {
            case CancellationReason.WrathUserManuallyCancelled:
                AutoDuty.Configuration.DutyConfig.AutoManageRotationPluginState = false;
                ConfigurationProfileV2.Save();
                break;
            case CancellationReason.LeaseePluginDisabled:
            case CancellationReason.WrathPluginDisabled:
            case CancellationReason.LeaseeReleased:
            case CancellationReason.AllServicesSuspended:
            case CancellationReason.JobChanged:
            default:
                break;
        }

        _curLease = null;
        Svc.Log.Info($"Wrath lease cancelled via {(CancellationReason) reason} for: {s}");
    }

    internal static void Release()
    {
        if (_curLease.HasValue)
        {
            WrathIPCWrapper.ReleaseControl(_curLease.Value);
            _curLease = null;
        }
    }
}

public static class RSR_IPCSubscriber
{
    public static string GetHostileTypeDescription(RotationSolverRebornIPC.TargetHostileType type) =>
        type switch
        {
            RotationSolverRebornIPC.TargetHostileType.AllTargetsCanAttack => "All Targets Can Attack aka Tank/Autoduty Mode",
            RotationSolverRebornIPC.TargetHostileType.TargetsHaveTarget => "Targets Have A Target",
            RotationSolverRebornIPC.TargetHostileType.AllTargetsWhenSoloInDuty => "All Targets When Solo In Duty",
            RotationSolverRebornIPC.TargetHostileType.AllTargetsWhenSolo => "All Targets When Solo",
            _ => "Unknown Target Type"
        };

    internal static         bool                 IsEnabled => IPCSubscriber_Common.IsReady("RotationSolver");

    public static void RotationAuto()
    {
        RotationSolverReborn.AutodutyChangeOperatingModeWithOverrides(RotationSolverRebornIPC.StateCommandType.AutoDuty, Plugin.currentPlayerItemLevelAndClassJob.Value.GetCombatRole() == CombatRole.Tank ?
                                                                                                                             Configuration.DutyConfig.RSR.TargetingTypeTank :
                                                                                                                             Configuration.DutyConfig.RSR.TargetingTypeNonTank, 
                                                                      Configuration.DutyConfig.RSR.TargetHostileType, 
                                                                      RotationSolverRebornIPC.SettingOverride.ForceOn, 
                                                                      RotationSolverRebornIPC.SettingOverride.ForceOff, 
                                                                      RotationSolverRebornIPC.SettingOverride.ForceOn);
    }

    public static void RotationStop() => RotationSolverReborn.ChangeOperatingModeWithOverrides(RotationSolverRebornIPC.StateCommandType.Off, RotationSolverRebornIPC.TargetHostileType.AllTargetsCanAttack, RotationSolverRebornIPC.SettingOverride.UseSetting, RotationSolverRebornIPC.SettingOverride.UseSetting, RotationSolverRebornIPC.SettingOverride.UseSetting);
}

public static class Skippy_IPCSubscriber
{
    internal static bool                     IsEnabled   => IPCSubscriber_Common.IsReady("Skippy") && Skippy.IsEnabled();
    public static   Dictionary<string, bool> GetConfig() => Skippy.GetConfig();
    public static bool MSQSkipEnabled() => 
        IsEnabled && Skippy.GetSkippedCategories().Contains(SkippyIPC.SkippedCategory.SkipMSQRoulette);
}

public static class Lifestream_IPCSubscriber
{
    internal static bool IsEnabled => 
        IPCSubscriber_Common.IsReady("Lifestream");

    public static void ChangeCharacter(ConfigurationMain.CharData ch) =>
        Lifestream.ChangeCharacter(ch.Name, ch.World);

    public static void ChangeCharacter(string name, string world) =>
        Lifestream.ChangeCharacter(name, world);

    public static bool IsEstateRegistered(bool fc) =>
        Player.Available && ((fc ? Lifestream.HasFreeCompanyHouse() : Lifestream.HasPrivateHouse()) ?? false);

    public static void Teleport(PropertyType type) =>
        Lifestream.EnqueuePropertyShortcut(type, HouseEnterMode.Enter_house);

    public static bool IsBusy =>
        Lifestream.IsBusy();
}

public static class SND_IPCSubscriber
{
    internal static bool IsEnabled       => IPCSubscriber_Common.IsReady("SomethingNeedDoing");
    public static   bool AnyMacroRunning => SomethingNeedDoing.IsAnyMacroRunning();

}

public static class GlamourLog_IPCSubscriber
{
    internal static bool IsEnabled => GlamourLog.Available;

    public static List<uint> FromDungeon(uint territory) => 
        !ContentHelper.DictionaryContent.TryGetValue(territory, out Classes.Content items) ? 
            [] : 
            GlamourLog.GetItemsFromContent(items.RowId);
        
    public static bool Busy =>
        !GlamourLog.Available || GlamourLog.IsBusy();

    public static bool Entrust() => 
        GlamourLog.Available && GlamourLog.EntrustAll();

    public static bool IsStored(uint itemId) => 
        GlamourLog.IsItemOwned(itemId);
        
    public static bool AllStoredFromDungeon(uint territoryType) => 
        IsEnabled                                                                               &&
        ContentHelper.DictionaryContent.TryGetValue(territoryType, out Classes.Content content) && 
        GlamourLog.IsContentComplete(content.RowId);
}

public static class Knightshopper_IPCSubscriber
{
    private static  EzIPCDisposalToken[] _disposalTokens = EzIPC.Init(typeof(Knightshopper_IPCSubscriber), "Knightshopper");
    internal static bool IsEnabled => IPCSubscriber_Common.IsReady("Knightshopper");

    public enum CurrencyId
    {
        BicolorGemstone = 0,

        // 1 is reserved for unsupported company seals; keep existing IDs unchanged.
        Gil            = 2,
        Hunt           = 3,
        MGP            = 4,
        PVP            = 5,
        Scrip          = 6,
        Tomestone      = 7,
        Firmament      = 8,
        Cosmocredits   = 9,
        OccultCrescent = 10,
    }

    public enum StartResult
    {
        Started         = 0,
        Busy            = 1,
        InvalidCurrency = 2,
        EmptyList       = 3,
        NotReady        = 4,
        NotLoggedIn     = 5,
        NotAllowed      = 6,
        ItemUnavailable = 7,
        InvalidQuantity = 8,
    }

    public enum PurchaseState
    {
        Unknown               = 0,
        Running               = 1,
        CancellationRequested = 2,
        Succeeded             = 3,
        Failed                = 4,
        Cancelled             = 5,
    }

    extension(PurchaseState State)
    {
        public bool IsFinished() => State is PurchaseState.Succeeded or PurchaseState.Failed or PurchaseState.Cancelled;
    }

    [EzIPC]                        private static Func<int>                                                      ApiVersion;
    [EzIPC]                        private static Func<bool>                                                     IsBusy;
    [EzIPC("Purchase.Start")]      private static Func<int, (int, Guid, string)>                                 PurchaseStart;
    [EzIPC("Purchase.StartItems")] private static Func<int, (uint ItemId, uint Quantity)[], (int, Guid, string)> PurchaseStartItems;
    [EzIPC("Purchase.GetStatus")]  private static Func<Guid, (int, int, int, uint, string)>                      PurchaseGetStatus;
    [EzIPC("Purchase.IsRunning")]  private static Func<Guid, bool>                                               PurchaseIsRunning;
    [EzIPC("Purchase.Cancel")]     private static Func<Guid, bool>                                               PurchaseCancel;

    private static Guid currentPurchase = Guid.Empty;

    public static void ResetPurchaseStatus() => currentPurchase = Guid.Empty;

    public static bool StartShopping(CurrencyId currency)
    {
        (int, Guid, string) response = PurchaseStart((int)currency);

        switch ((StartResult)response.Item1)
        {
            case StartResult.Started:
                currentPurchase = response.Item2;
                return true;
            case StartResult.Busy:
            case StartResult.InvalidCurrency:
            case StartResult.EmptyList:
            case StartResult.NotReady:
            case StartResult.NotLoggedIn:
            case StartResult.NotAllowed:
            case StartResult.ItemUnavailable:
            case StartResult.InvalidQuantity:
            default:
                Svc.Log.Info($"Knightshopper rejected: {(StartResult)response.Item1} | {response.Item3}");
                return false;
        }
    }

    // Quantities are target inventory totals. Duplicate IDs use the largest quantity.
    // Unique items are capped at one. Purchases are grouped across the fewest unlocked vendors.
    // Full inventory or a rejected transaction fails the operation and reports a message.
    /*
    public static StartResponse StartShoppingForItems(CurrencyId currency, (uint ItemId, uint Quantity)[] items)
    {
        (int, Guid, string) response = PurchaseStartItems((int)currency, items);
        return new StartResponse((StartResult)response.Item1, response.Item2, response.Item3);
    }*/

    public static PurchaseState GetStatus()
    {
        if(currentPurchase == Guid.Empty)
            return PurchaseState.Unknown;

        (int, int, int, uint, string) status = PurchaseGetStatus(currentPurchase);
        return (PurchaseState) status.Item1;
    }

    public static bool IsRunning() => PurchaseIsRunning(currentPurchase);

    public static bool Cancel() => PurchaseCancel(currentPurchase);

    internal static void Dispose() => IPCSubscriber_Common.DisposeAll(_disposalTokens);
}

internal static class IPCSubscriber_Common
{
    internal static bool IsReady(string pluginName) => DalamudReflector.TryGetDalamudPlugin(pluginName, out _, false, true);

    internal static Version Version(string pluginName) => DalamudReflector.TryGetDalamudPlugin(pluginName, out object dalamudPlugin, false, true) ? dalamudPlugin.GetType().Assembly.GetName().Version : new Version(0, 0, 0, 0);

    internal static void DisposeAll(EzIPCDisposalToken[] _disposalTokens)
    {
        foreach (EzIPCDisposalToken token in _disposalTokens)
            try
            {
                token.Dispose();
            }
            catch (Exception ex)
            {
                Svc.Log.Error($"Error while unregistering IPC: {ex}");
            }
    }
}
