namespace AutoDuty.External;

using System;
using Dalamud.Hooking;
using ECommons.DalamudServices;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

public static class InstanceContentCrucible
{
    public unsafe delegate void UseItemDelegate(InstanceContentDirector*  thisPtr, uint slot, int beastId);
    public unsafe delegate void SellItemDelegate(InstanceContentDirector* thisPtr, uint slot);
    public unsafe delegate void SellGearDelegate(InstanceContentDirector* thisPtr, uint slot);

    private const string UseItemSig  = "E8 ?? ?? ?? ?? 83 7F 44 00 48 8D 57 44";
    private const string SellItemSig = "E8 ?? ?? ?? ?? EB ?? 83 F9 ?? 73";
    private const string SellGearSig = "E8 ?? ?? ?? ?? 84 C0 75 ?? 41 C7 86";

    private static Hook<UseItemDelegate>?  useItemDelegate;
    private static Hook<SellItemDelegate>? sellItemDelegate;
    private static Hook<SellGearDelegate>? sellGearDelegate;

    static unsafe InstanceContentCrucible()
    {
        useItemDelegate  = TryCreateHook<UseItemDelegate>(UseItemSig, UseItem, nameof(UseItem));
        sellItemDelegate = TryCreateHook<SellItemDelegate>(SellItemSig, SellItem, nameof(SellItem));
        sellGearDelegate = TryCreateHook<SellGearDelegate>(SellGearSig, SellGear, nameof(SellGear));
    }

    private static Hook<T>? TryCreateHook<T>(string signature, T detour, string label) where T : Delegate
    {
        try
        {
            Hook<T> hook = Svc.Hook.HookFromSignature(signature, detour);
            hook.Enable();
            return hook;
        }
        catch (Exception ex)
        {
            Svc.Log.Warning($"[InstanceContentCrucible] Failed to initialize {label} hook: {ex.Message}");
            return null;
        }
    }

    public static void Dispose()
    {
        useItemDelegate?.Dispose();
        sellItemDelegate?.Dispose();
        sellGearDelegate?.Dispose();
    }

    public static bool CanSellItem => sellItemDelegate is { IsEnabled: true };
    public static bool CanSellGear => sellGearDelegate is { IsEnabled: true };

    public static unsafe void UseItem(uint slot, int beastId)
    {
        if (useItemDelegate is not { IsEnabled: true })
            InteropGenerator.Runtime.ThrowHelper.ThrowNullAddress("InstanceContentCrucible.UseItem", UseItemSig);
        UseItem(EventFramework.Instance()->GetInstanceContentDirector(), slot, beastId);
    }

    private static unsafe void UseItem(InstanceContentDirector* instance, uint slot, int beastId) =>
        useItemDelegate!.OriginalDisposeSafe(instance, slot, beastId);

    public static unsafe void SellItem(uint slot)
    {
        if (sellItemDelegate is not { IsEnabled: true })
            InteropGenerator.Runtime.ThrowHelper.ThrowNullAddress("InstanceContentCrucible.SellItem", SellItemSig);
        SellItem(EventFramework.Instance()->GetInstanceContentDirector(), slot);
    }

    private static unsafe void SellItem(InstanceContentDirector* instance, uint slot) =>
        sellItemDelegate!.OriginalDisposeSafe(instance, slot);

    public static unsafe void SellGear(uint slot)
    {
        if (sellGearDelegate is not { IsEnabled: true })
            InteropGenerator.Runtime.ThrowHelper.ThrowNullAddress("InstanceContentCrucible.SellGear", SellGearSig);
        SellGear(EventFramework.Instance()->GetInstanceContentDirector(), slot);
    }

    private static unsafe void SellGear(InstanceContentDirector* instance, uint slot) =>
        sellGearDelegate!.OriginalDisposeSafe(instance, slot);
}