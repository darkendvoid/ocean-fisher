using System;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using OceanFisher.Core.Pure;

namespace OceanFisher.Core.Game;

/// <summary>
/// Two hooks into the game's fishing: the animation that plays when something bites (how strong the tug is), and
/// the catch window's update (what was landed). Detours never throw and always call the original. Game thread only.
/// </summary>
public sealed unsafe class FishingHooks : IDisposable
{
    /// <summary>Item ids of HQ items carry this offset.</summary>
    private const uint HqOffset = 1_000_000;

    private readonly IGameInteropProvider interop;
    private readonly IPluginLog log;
    private Hook<AgentCatch.Delegates.UpdateCatch>? updateCatch;
    private Hook<FishingEventHandler.Delegates.PlayAnimation>? playAnimation;

    public FishingHooks(IGameInteropProvider interop, IPluginLog log)
    {
        this.interop = interop;
        this.log = log;
    }

    /// <summary>The strength of the latest bite; stays until <see cref="ClearTug"/> (a cast clears it).</summary>
    public Tug LastTug { get; private set; }

    /// <summary>When the latest bite animation played (DateTime.MinValue when none yet).</summary>
    public DateTime LastTugAt { get; private set; } = DateTime.MinValue;

    /// <summary>A fish was landed: item id (HQ offset removed), amount, whether it was a large specimen.</summary>
    public event Action<uint, int, bool>? Caught;

    /// <summary>The hooks exist and are on.</summary>
    public bool Enabled { get; private set; }

    public void ClearTug() => LastTug = Tug.Unknown;

    /// <summary>Creates (first time) and enables both hooks. False when either could not be set up.</summary>
    public bool Enable()
    {
        if (Enabled) return true;
        try
        {
            updateCatch ??= interop.HookFromAddress<AgentCatch.Delegates.UpdateCatch>(
                (nint)AgentCatch.MemberFunctionPointers.UpdateCatch, UpdateCatchDetour);
            playAnimation ??= interop.HookFromAddress<FishingEventHandler.Delegates.PlayAnimation>(
                (nint)FishingEventHandler.StaticVirtualTablePointer->PlayAnimation, PlayAnimationDetour);
            updateCatch.Enable();
            playAnimation.Enable();
            Enabled = true;
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Couldn't hook the fishing functions");
            Disable();
            return false;
        }
    }

    public void Disable()
    {
        try
        {
            updateCatch?.Disable();
            playAnimation?.Disable();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Couldn't disable the fishing hooks");
        }
        Enabled = false;
    }

    public void Dispose()
    {
        Disable();
        updateCatch?.Dispose();
        playAnimation?.Dispose();
        updateCatch = null;
        playAnimation = null;
    }

    private void UpdateCatchDetour(AgentCatch* thisPtr, uint itemId, bool isLarge, ushort size, byte amount, byte level, byte stars,
        byte oceanStars, bool isMoochable, bool isFirstTimeCatch, byte a11, byte a12)
    {
        updateCatch!.Original(thisPtr, itemId, isLarge, size, amount, level, stars, oceanStars, isMoochable, isFirstTimeCatch, a11, a12);
        try
        {
            var id = itemId >= HqOffset ? itemId - HqOffset : itemId;
            if (id > 0 && Caught is { } handlers)
            {
                // One handler failing must not stop the others hearing about the catch.
                foreach (var handler in handlers.GetInvocationList())
                {
                    try
                    {
                        ((Action<uint, int, bool>)handler)(id, amount, isLarge);
                    }
                    catch (Exception ex)
                    {
                        log.Warning(ex, "Fishing catch handler failed");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Fishing catch handler failed");
        }
    }

    private bool PlayAnimationDetour(FishingEventHandler* thisPtr, Character* chara, ushort actionTimelineId, ulong a4)
    {
        try
        {
            var tug = actionTimelineId switch
            {
                292 => Tug.Weak,
                293 => Tug.Strong,
                294 => Tug.Ferocious,
                _ => Tug.Unknown,
            };
            if (tug != Tug.Unknown)
            {
                LastTug = tug;
                LastTugAt = DateTime.Now;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Fishing animation handler failed");
        }
        return playAnimation!.Original(thisPtr, chara, actionTimelineId, a4);
    }
}
