using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using AutoDuty.External;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace AutoDuty.Helpers;

/// <summary>
/// 轻量路径点底盘跟随器，承接绕过 Navex 网格重算的自定义折线、直线移动与跟随。
/// 签名与移动判定复用 OmniToolbox MovementInputController / WaypointFollower 契约。
/// </summary>
internal static unsafe class NavexWaypointFollower
{
    private const float DEFAULT_TOLERANCE = 0.5f;
    private const float MIN_FINAL_TOLERANCE = 0.1f;
    private const float MIN_INTERMEDIATE_TOLERANCE = 0.35f;
    private const float GROUND_HEIGHT_TOLERANCE = 3.0f;
    private const float FINAL_GROUND_HEIGHT_TOLERANCE = 4.0f;

    private static readonly object SyncRoot = new();

    private static MovementController? controller;
    private static List<Vector3> waypoints = [];
    private static int currentIndex;
    private static bool isFlying;
    private static float tolerance = DEFAULT_TOLERANCE;
    private static bool isPaused;
    private static uint territoryId;
    private static bool isRunning;
    private static bool updateHooked;

    internal static bool IsRunning
    {
        get
        {
            lock (SyncRoot)
                return isRunning && currentIndex < waypoints.Count;
        }
    }

    internal static float Tolerance
    {
        get
        {
            lock (SyncRoot)
                return tolerance;
        }
        set
        {
            if (!float.IsFinite(value) || value <= 0f)
                return;

            lock (SyncRoot)
                tolerance = value;
        }
    }

    internal static int RemainingCount
    {
        get
        {
            lock (SyncRoot)
                return isRunning ? Math.Max(0, waypoints.Count - currentIndex) : 0;
        }
    }

    internal static bool Follow(IReadOnlyList<Vector3> path, bool fly, float arrivalTolerance = DEFAULT_TOLERANCE)
    {
        if (path.Count == 0 || !float.IsFinite(arrivalTolerance) || arrivalTolerance <= 0f)
            return false;

        List<Vector3> filtered = new(path.Count);
        for (int i = 0; i < path.Count; i++)
        {
            Vector3 p = path[i];
            if (float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z))
                filtered.Add(p);
        }

        if (filtered.Count == 0)
            return false;

        bool needHookUpdate = false;
        lock (SyncRoot)
        {
            controller ??= new MovementController();
            if (!controller.IsAvailable)
                return false;

            waypoints = filtered;
            currentIndex = 0;
            isFlying = fly;
            tolerance = arrivalTolerance;
            territoryId = Svc.ClientState.TerritoryType;
            isRunning = true;

            if (!isPaused)
            {
                controller.DesiredPosition = waypoints[0];
                controller.Precision = MathF.Min(MathF.Max(arrivalTolerance, MIN_FINAL_TOLERANCE) * 0.5f, 0.1f);
                controller.Enabled = true;
            }
            else
            {
                controller.Enabled = false;
            }

            if (!updateHooked)
            {
                updateHooked = true;
                needHookUpdate = true;
            }
        }

        if (needHookUpdate)
            Svc.Framework.Update += OnFrameworkUpdate;

        return true;
    }

    internal static void SetPaused(bool paused)
    {
        lock (SyncRoot)
        {
            isPaused = paused;
            if (controller == null)
                return;

            if (paused || !isRunning || currentIndex >= waypoints.Count)
            {
                controller.Enabled = false;
            }
            else
            {
                controller.DesiredPosition = waypoints[currentIndex];
                controller.Enabled = true;
            }
        }
    }

    internal static void Stop()
    {
        bool needUnhook = false;
        lock (SyncRoot)
        {
            isRunning = false;
            currentIndex = 0;
            waypoints.Clear();
            if (controller != null)
                controller.Enabled = false;
            if (updateHooked)
            {
                updateHooked = false;
                needUnhook = true;
            }
        }

        if (needUnhook)
            Svc.Framework.Update -= OnFrameworkUpdate;
    }

    internal static void Shutdown()
    {
        Stop();
        MovementController? toDispose;
        lock (SyncRoot)
        {
            toDispose = controller;
            controller = null;
            isPaused = false;
            tolerance = DEFAULT_TOLERANCE;
        }

        toDispose?.Dispose();
    }

    private static void OnFrameworkUpdate(IFramework _)
    {
        var player = Svc.Objects.LocalPlayer;
        if (player == null ||
            Svc.Condition[ConditionFlag.BetweenAreas] ||
            Svc.Condition[ConditionFlag.BetweenAreas51] ||
            Svc.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
            Svc.Condition[ConditionFlag.Unconscious])
        {
            Stop();
            return;
        }

        uint currentTerritory = Svc.ClientState.TerritoryType;
        Vector3 position = player.Position;
        bool inAirOrWater = Svc.Condition[ConditionFlag.InFlight] || Svc.Condition[ConditionFlag.Diving];

        lock (SyncRoot)
        {
            if (!isRunning || currentIndex >= waypoints.Count || currentTerritory != territoryId)
            {
                StopLockedOnFrame();
                return;
            }

            if (isPaused)
            {
                if (controller != null)
                    controller.Enabled = false;
                return;
            }

            bool use3D = isFlying || inAirOrWater;
            while (currentIndex < waypoints.Count)
            {
                Vector3 target = waypoints[currentIndex];
                bool isLast = currentIndex == waypoints.Count - 1;
                float reachRadius = isLast
                    ? MathF.Max(tolerance, MIN_FINAL_TOLERANCE)
                    : MathF.Max(tolerance, MIN_INTERMEDIATE_TOLERANCE);

                if (!HasReachedWaypoint(position, target, reachRadius, use3D, isLast))
                    break;

                currentIndex++;
            }

            if (currentIndex >= waypoints.Count)
            {
                StopLockedOnFrame();
                return;
            }

            if (controller != null)
            {
                controller.DesiredPosition = waypoints[currentIndex];
                controller.Precision = MathF.Min(MathF.Max(tolerance, MIN_FINAL_TOLERANCE) * 0.5f, 0.1f);
                controller.Enabled = true;
            }
        }
    }

    private static void StopLockedOnFrame()
    {
        isRunning = false;
        currentIndex = 0;
        waypoints.Clear();
        if (controller != null)
            controller.Enabled = false;
        if (updateHooked)
        {
            updateHooked = false;
            Svc.Framework.Update -= OnFrameworkUpdate;
        }
    }

    private static bool HasReachedWaypoint(Vector3 playerPos, Vector3 target, float reachRadius, bool use3D, bool isLast)
    {
        if (use3D)
            return Vector3.DistanceSquared(playerPos, target) <= reachRadius * reachRadius;

        float dx = playerPos.X - target.X;
        float dz = playerPos.Z - target.Z;
        if (dx * dx + dz * dz > reachRadius * reachRadius)
            return false;

        float maxHeightDiff = isLast ? FINAL_GROUND_HEIGHT_TOLERANCE : GROUND_HEIGHT_TOLERANCE;
        return MathF.Abs(playerPos.Y - target.Y) <= maxHeightDiff;
    }

    private sealed class MovementController : IDisposable
    {
        private const string RMI_WALK_ENABLED1_SIG = "E8 ?? ?? ?? ?? 84 C0 75 10 38 43 3C";
        private const string RMI_WALK_ENABLED2_SIG = "E8 ?? ?? ?? ?? 84 C0 75 03 88 47 3F";
        private const string RMI_WALK_SIG = "E8 ?? ?? ?? ?? 80 7B 3E 00 48 8D 3D";
        private const string RMI_FLY_SIG = "E8 ?? ?? ?? ?? 0F B6 0D ?? ?? ?? ?? B8";

        private delegate bool RMIWalkIsInputEnabledDelegate(void* self);
        private delegate void RMIWalkDelegate(void* self, float* sumLeft, float* sumForward, float* sumTurnLeft, byte* haveBackwardOrStrafe, byte* a6, byte bAdditiveUnk);
        private delegate void RMIFlyDelegate(void* self, PlayerMoveControllerFlyInput* result);

        private readonly RMIWalkIsInputEnabledDelegate? rmiWalkEnabled1;
        private readonly RMIWalkIsInputEnabledDelegate? rmiWalkEnabled2;
        private readonly Hook<RMIWalkDelegate>? rmiWalkHook;
        private readonly Hook<RMIFlyDelegate>? rmiFlyHook;

        internal bool IsAvailable => rmiWalkEnabled1 != null && rmiWalkEnabled2 != null && rmiWalkHook != null;

        internal Vector3 DesiredPosition { get; set; }
        internal float Precision { get; set; } = 0.05f;

        internal bool Enabled
        {
            get => rmiWalkHook?.IsEnabled ?? false;
            set
            {
                if (Enabled == value)
                    return;

                if (value)
                {
                    rmiWalkHook?.Enable();
                    rmiFlyHook?.Enable();
                }
                else
                {
                    rmiWalkHook?.Disable();
                    rmiFlyHook?.Disable();
                }
            }
        }

        internal MovementController()
        {
            try
            {
                nint enabled1Addr = Svc.SigScanner.ScanText(RMI_WALK_ENABLED1_SIG);
                nint enabled2Addr = Svc.SigScanner.ScanText(RMI_WALK_ENABLED2_SIG);
                if (enabled1Addr != 0 && enabled2Addr != 0)
                {
                    rmiWalkEnabled1 = Marshal.GetDelegateForFunctionPointer<RMIWalkIsInputEnabledDelegate>(enabled1Addr);
                    rmiWalkEnabled2 = Marshal.GetDelegateForFunctionPointer<RMIWalkIsInputEnabledDelegate>(enabled2Addr);
                }

                rmiWalkHook = Svc.Hook.HookFromSignature<RMIWalkDelegate>(RMI_WALK_SIG, RMIWalkDetour);
                rmiFlyHook = Svc.Hook.HookFromSignature<RMIFlyDelegate>(RMI_FLY_SIG, RMIFlyDetour);
            }
            catch (Exception ex)
            {
                Svc.Log.Error($"NavexWaypointFollower failed to initialize movement hooks: {ex.Message}");
                Dispose();
            }
        }

        public void Dispose()
        {
            rmiWalkHook?.Dispose();
            rmiFlyHook?.Dispose();
        }

        private void RMIWalkDetour(void* self, float* sumLeft, float* sumForward, float* sumTurnLeft, byte* haveBackwardOrStrafe, byte* a6, byte bAdditiveUnk)
        {
            rmiWalkHook!.Original(self, sumLeft, sumForward, sumTurnLeft, haveBackwardOrStrafe, a6, bAdditiveUnk);

            if (bAdditiveUnk != 0 || rmiWalkEnabled1 == null || rmiWalkEnabled2 == null ||
                !rmiWalkEnabled1(self) || !rmiWalkEnabled2(self))
                return;

            if (TryGetDirection(DesiredPosition, false, Precision, out float dirH, out _))
            {
                *sumLeft = MathF.Sin(dirH);
                *sumForward = MathF.Cos(dirH);
            }
        }

        private void RMIFlyDetour(void* self, PlayerMoveControllerFlyInput* result)
        {
            rmiFlyHook!.Original(self, result);

            if (TryGetDirection(DesiredPosition, true, Precision, out float dirH, out float dirV))
            {
                result->Left = MathF.Sin(dirH);
                result->Forward = MathF.Cos(dirH);
                result->Up = dirV;
            }
        }

        private static bool TryGetDirection(Vector3 desiredPosition, bool allowVertical, float precision, out float dirH, out float dirV)
        {
            dirH = 0f;
            dirV = 0f;

            var localPlayer = Svc.Objects.LocalPlayer;
            if (localPlayer == null)
                return false;

            Vector3 dist = desiredPosition - localPlayer.Position;
            if (dist.LengthSquared() <= precision * precision)
                return false;

            float targetH = MathF.Atan2(dist.X, dist.Z);
            dirV = allowVertical
                ? MathF.Atan2(dist.Y, new Vector2(dist.X, dist.Z).Length())
                : 0f;

            float refH;
            if (Svc.GameConfig.UiControl.TryGetUInt("MoveMode", out uint mode) && mode == 1)
            {
                CameraEx* cam = (CameraEx*)CameraManager.Instance()->GetActiveCamera();
                refH = cam != null ? cam->DirH + MathF.PI : localPlayer.Rotation;
            }
            else
            {
                refH = localPlayer.Rotation;
            }

            dirH = targetH - refH;
            return true;
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PlayerMoveControllerFlyInput
        {
            [FieldOffset(0)] public float Forward;
            [FieldOffset(4)] public float Left;
            [FieldOffset(8)] public float Up;
        }
    }
}
