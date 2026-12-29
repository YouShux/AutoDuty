using System;
using System.Threading.Tasks;
using Dalamud.Plugin.Ipc;
using ECommons.DalamudServices;
using ECommons.Throttlers;
using Newtonsoft.Json.Linq;

namespace AutoDuty.IPC;

internal readonly record struct OmniOperationRequest(bool Available, bool Accepted, string? Error, string? OperationId);

internal readonly record struct OmniOperationSnapshot(bool Available, bool Found, string? Error, string? State, string? OperationError)
{
    internal bool IsRunning => string.Equals(State, "Running", StringComparison.OrdinalIgnoreCase);
    internal bool IsSucceeded => string.Equals(State, "Succeeded", StringComparison.OrdinalIgnoreCase);
}

internal readonly record struct OmniServiceStatus(bool Available, bool CanExecute, bool Busy, string? Error);

internal readonly record struct OmniAutoRetainerStatus(bool Available, bool CanExecute, bool Busy, bool DataReady, int? CompletedCount, DateTimeOffset? NextVentureCompleteAt, string? Error);

internal readonly record struct OmniAutomationStatus(bool Available, bool Supported, bool Enabled, bool Busy, string? State, string? Error);

public static class OmniToolbox_IPCSubscriber
{
    internal const string INTERNAL_NAME = "OmniToolbox";

    internal static bool IsEnabled => IPCSubscriber_Common.IsReady(INTERNAL_NAME);

    private static async Task<string?> InvokeAsync(string endpoint)
    {
        if (!IsEnabled)
            return null;
        try
        {
            ICallGateSubscriber<Task<string>> sub = AutoDuty.PluginInterface.GetIpcSubscriber<Task<string>>(endpoint);
            if (!sub.HasFunction)
                return null;
            return await sub.InvokeFunc().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning($"OmniToolbox {endpoint} IPC failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> InvokeAsync<T1>(string endpoint, T1 arg1)
    {
        if (!IsEnabled)
            return null;
        try
        {
            ICallGateSubscriber<T1, Task<string>> sub = AutoDuty.PluginInterface.GetIpcSubscriber<T1, Task<string>>(endpoint);
            if (!sub.HasFunction)
                return null;
            return await sub.InvokeFunc(arg1).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning($"OmniToolbox {endpoint} IPC failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> InvokeAsync<T1, T2>(string endpoint, T1 arg1, T2 arg2)
    {
        if (!IsEnabled)
            return null;
        try
        {
            ICallGateSubscriber<T1, T2, Task<string>> sub = AutoDuty.PluginInterface.GetIpcSubscriber<T1, T2, Task<string>>(endpoint);
            if (!sub.HasFunction)
                return null;
            return await sub.InvokeFunc(arg1, arg2).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning($"OmniToolbox {endpoint} IPC failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<string?> InvokeAsync<T1, T2, T3>(string endpoint, T1 arg1, T2 arg2, T3 arg3)
    {
        if (!IsEnabled)
            return null;
        try
        {
            ICallGateSubscriber<T1, T2, T3, Task<string>> sub = AutoDuty.PluginInterface.GetIpcSubscriber<T1, T2, T3, Task<string>>(endpoint);
            if (!sub.HasFunction)
                return null;
            return await sub.InvokeFunc(arg1, arg2, arg3).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Svc.Log.Warning($"OmniToolbox {endpoint} IPC failed: {ex.Message}");
            return null;
        }
    }

    internal static bool HasTeleportStart
    {
        get
        {
            if (!IsEnabled)
                return false;
            try
            {
                return AutoDuty.PluginInterface.GetIpcSubscriber<string, Task<string>>("OmniToolbox.Teleport.Start").HasFunction;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static bool HasOpenTreasure
    {
        get
        {
            if (!IsEnabled)
                return false;
            try
            {
                return AutoDuty.PluginInterface.GetIpcSubscriber<uint, Task<string>>("OmniToolbox.AutoOpenTreasures.Open").HasFunction;
            }
            catch
            {
                return false;
            }
        }
    }

    // NPCShop (for leveling vendor gear)
    public static Task<string?> GetNpcShopStatusAsync() => InvokeAsync("OmniToolbox.NPCShop.GetStatus");
    public static Task<string?> GetNpcShopSourcesAsync(uint itemId) => itemId == 0 ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.NPCShop.GetSources", itemId);
    public static Task<string?> StartNpcShopPurchaseAsync(uint itemId, uint quantity, uint vendorId = 0) => itemId == 0 || quantity == 0 ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.NPCShop.StartPurchase", itemId, quantity, vendorId);
    public static Task<string?> GetNpcShopOperationAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.NPCShop.GetOperation", operationId);
    public static Task<string?> CancelNpcShopAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.NPCShop.Cancel", operationId);

    // AutoRepair
    public static Task<string?> GetAutoRepairStatusAsync() => InvokeAsync("OmniToolbox.AutoRepair.GetStatus");
    public static Task<string?> StartAutoRepairAsync(int thresholdPercent, string mode) => InvokeAsync("OmniToolbox.AutoRepair.Start", Math.Clamp(thresholdPercent, 1, 100), mode);
    public static Task<string?> GetAutoRepairOperationAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoRepair.GetOperation", operationId);
    public static Task<string?> CancelAutoRepairAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoRepair.Cancel", operationId);

    // AutoMateriaExtraction
    public static Task<string?> GetAutoMateriaExtractionStatusAsync() => InvokeAsync("OmniToolbox.AutoMateriaExtraction.GetStatus");
    public static Task<string?> StartAutoMateriaExtractionAsync(string scope) => InvokeAsync("OmniToolbox.AutoMateriaExtraction.Start", scope);
    public static Task<string?> GetAutoMateriaExtractionOperationAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoMateriaExtraction.GetOperation", operationId);
    public static Task<string?> CancelAutoMateriaExtractionAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoMateriaExtraction.Cancel", operationId);

    // AutoRecommendedGear
    public static Task<string?> GetAutoRecommendedGearStatusAsync() => InvokeAsync("OmniToolbox.AutoRecommendedGear.GetStatus");
    public static Task<string?> StartAutoRecommendedGearAsync() => InvokeAsync("OmniToolbox.AutoRecommendedGear.Start");
    public static Task<string?> GetAutoRecommendedGearOperationAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoRecommendedGear.GetOperation", operationId);
    public static Task<string?> CancelAutoRecommendedGearAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoRecommendedGear.Cancel", operationId);

    // AutoGCSeal
    public static Task<string?> GetAutoGCSealStatusAsync() => InvokeAsync("OmniToolbox.AutoGCSeal.GetStatus");
    public static Task<string?> StartAutoGCSealAsync() => InvokeAsync("OmniToolbox.AutoGCSeal.Start");
    public static Task<string?> GetAutoGCSealOperationAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoGCSeal.GetOperation", operationId);
    public static Task<string?> CancelAutoGCSealAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoGCSeal.Cancel", operationId);

    // AutoRetainer
    public static Task<string?> GetAutoRetainerStatusAsync() => InvokeAsync("OmniToolbox.AutoRetainer.GetStatus");
    public static Task<string?> StartAutoRetainerAsync(string action) => InvokeAsync("OmniToolbox.AutoRetainer.Start", action);
    public static Task<string?> GetAutoRetainerOperationAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoRetainer.GetOperation", operationId);
    public static Task<string?> CancelAutoRetainerAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoRetainer.Cancel", operationId);

    // AutoOpenTreasures
    public static Task<string?> OpenTreasureAsync(uint entityId) => entityId == 0 ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.AutoOpenTreasures.Open", entityId);

    // Teleport
    public static Task<string?> GetTeleportStatusAsync() => InvokeAsync("OmniToolbox.Teleport.GetStatus");
    public static Task<string?> StartTeleportAsync(string destination) => string.IsNullOrWhiteSpace(destination) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.Teleport.Start", destination);
    public static Task<string?> GetTeleportOperationAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.Teleport.GetOperation", operationId);
    public static Task<string?> CancelTeleportAsync(string operationId) => string.IsNullOrWhiteSpace(operationId) ? Task.FromResult<string?>(null) : InvokeAsync("OmniToolbox.Teleport.Cancel", operationId);

    // Module & Automation
    public static Task<string?> GetModuleStatusAsync(string moduleName) => InvokeAsync("OmniToolbox.Module.GetStatus", moduleName);
    public static Task<string?> SetModuleEnabledAsync(string moduleName, bool enabled, bool affectConfig = false) => InvokeAsync("OmniToolbox.Module.SetEnabled", moduleName, enabled, affectConfig);
    public static Task<string?> GetAutomationStatusAsync(string moduleName) => InvokeAsync("OmniToolbox.Automation.GetStatus", moduleName);
    public static Task<string?> StartAutomationAsync(string moduleName, string action, string arguments = "") => InvokeAsync("OmniToolbox.Automation.Start", moduleName, action, arguments);
    public static Task<string?> StopAutomationAsync(string moduleName) => InvokeAsync("OmniToolbox.Automation.Stop", moduleName);

    internal static OmniServiceStatus ParseServiceStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            return new OmniServiceStatus(
                obj.Value<bool?>("available") == true,
                obj.Value<bool?>("canExecute") == true,
                obj.Value<bool?>("busy") == true,
                obj.Value<string>("error"));
        }
        catch
        {
            return default;
        }
    }

    internal static OmniOperationRequest ParseOperationRequest(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            return new OmniOperationRequest(
                obj.Value<bool?>("available") == true,
                obj.Value<bool?>("accepted") == true,
                obj.Value<string>("error"),
                obj.Value<string>("operationID"));
        }
        catch
        {
            return default;
        }
    }

    internal static OmniOperationSnapshot ParseOperationSnapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            JObject? op = obj["operation"] as JObject;
            return new OmniOperationSnapshot(
                obj.Value<bool?>("available") == true,
                obj.Value<bool?>("found") == true,
                obj.Value<string>("error"),
                op?.Value<string>("state"),
                op?.Value<string>("error"));
        }
        catch
        {
            return default;
        }
    }

    internal static OmniAutoRetainerStatus ParseAutoRetainerStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            DateTimeOffset? nextAt = null;
            string? nextRaw = obj.Value<string>("nextVentureCompleteAt");
            if (!string.IsNullOrWhiteSpace(nextRaw) && DateTimeOffset.TryParse(nextRaw, out DateTimeOffset parsed))
                nextAt = parsed;

            return new OmniAutoRetainerStatus(
                obj.Value<bool?>("available") == true,
                obj.Value<bool?>("canExecute") == true,
                obj.Value<bool?>("busy") == true,
                obj.Value<bool?>("dataReady") == true,
                obj.Value<int?>("completedCount"),
                nextAt,
                obj.Value<string>("error"));
        }
        catch
        {
            return default;
        }
    }

    internal static OmniAutomationStatus ParseAutomationStatus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return default;
        try
        {
            JObject obj = JObject.Parse(json);
            return new OmniAutomationStatus(
                obj.Value<bool?>("available") == true,
                obj.Value<bool?>("supported") == true,
                obj.Value<bool?>("enabled") == true,
                obj.Value<bool?>("busy") == true,
                obj.Value<string>("state"),
                obj.Value<string>("error"));
        }
        catch
        {
            return default;
        }
    }
}

/// <summary>
/// 非阻塞驱动 OmniToolbox 长流程 IPC（Start -> 轮询 GetOperation -> Cancel），禁止在 Framework 主线程同步阻塞。
/// </summary>
internal sealed class OmniOperationRunner
{
    private enum RunnerPhase
    {
        Idle,
        Starting,
        Polling,
        Done
    }

    private readonly string throttleKey;
    private readonly Func<Task<string?>> startCall;
    private readonly Func<string, Task<string?>> getOperationCall;
    private readonly Func<string, Task<string?>> cancelCall;

    private RunnerPhase phase = RunnerPhase.Idle;
    private Task<string?>? pendingTask;
    private string? operationId;

    internal bool IsFinished => phase == RunnerPhase.Done;
    internal bool Succeeded { get; private set; }
    internal string? FailureReason { get; private set; }

    internal OmniOperationRunner(
        string throttleKey,
        Func<Task<string?>> startCall,
        Func<string, Task<string?>> getOperationCall,
        Func<string, Task<string?>> cancelCall)
    {
        this.throttleKey = throttleKey;
        this.startCall = startCall;
        this.getOperationCall = getOperationCall;
        this.cancelCall = cancelCall;
    }

    internal void Reset()
    {
        phase = RunnerPhase.Idle;
        pendingTask = null;
        operationId = null;
        Succeeded = false;
        FailureReason = null;
    }

    internal void CancelIfRunning()
    {
        if (!string.IsNullOrEmpty(operationId))
        {
            string id = operationId;
            operationId = null;
            _ = cancelCall(id);
        }

        phase = RunnerPhase.Done;
        pendingTask = null;
    }

    internal bool Update()
    {
        switch (phase)
        {
            case RunnerPhase.Idle:
                pendingTask = startCall();
                phase = RunnerPhase.Starting;
                return false;

            case RunnerPhase.Starting:
                if (pendingTask == null || !pendingTask.IsCompleted)
                    return false;

                string? startJson = pendingTask.IsCompletedSuccessfully ? pendingTask.Result : null;
                pendingTask = null;
                OmniOperationRequest req = OmniToolbox_IPCSubscriber.ParseOperationRequest(startJson);
                if (!req.Available)
                {
                    Finish(false, req.Error ?? "omni_unavailable");
                    return true;
                }

                if (!req.Accepted || string.IsNullOrEmpty(req.OperationId))
                {
                    Finish(false, req.Error ?? "request_rejected");
                    return true;
                }

                operationId = req.OperationId;
                phase = RunnerPhase.Polling;
                return false;

            case RunnerPhase.Polling:
                if (string.IsNullOrEmpty(operationId))
                {
                    Finish(false, "missing_operation_id");
                    return true;
                }

                if (pendingTask == null)
                {
                    if (EzThrottler.Throttle(throttleKey, 400))
                        pendingTask = getOperationCall(operationId);
                    return false;
                }

                if (!pendingTask.IsCompleted)
                    return false;

                string? pollJson = pendingTask.IsCompletedSuccessfully ? pendingTask.Result : null;
                pendingTask = null;
                OmniOperationSnapshot snap = OmniToolbox_IPCSubscriber.ParseOperationSnapshot(pollJson);
                if (!snap.Available)
                {
                    Finish(false, snap.Error ?? "omni_unavailable");
                    return true;
                }

                if (!snap.Found)
                {
                    operationId = null;
                    Finish(false, snap.Error ?? "operation_not_found");
                    return true;
                }

                if (snap.IsRunning)
                    return false;

                operationId = null;
                Finish(snap.IsSucceeded, snap.IsSucceeded ? null : (snap.OperationError ?? snap.Error ?? snap.State ?? "failed"));
                return true;

            case RunnerPhase.Done:
            default:
                return true;
        }
    }

    private void Finish(bool succeeded, string? reason)
    {
        Succeeded = succeeded;
        FailureReason = reason;
        phase = RunnerPhase.Done;
    }
}
