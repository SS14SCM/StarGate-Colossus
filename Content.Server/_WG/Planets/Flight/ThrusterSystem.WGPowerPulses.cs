using Content.Server._WG.Planets.Flight;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Server.Power.Pow3r;
using Content.Shared._WG.Planets.Flight;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map.Components; // SCM

namespace Content.Server.Shuttles.Systems;

public sealed partial class ThrusterSystem
{
    public static readonly TimeSpan WgOverloadRest = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan WgOverloadBurst = TimeSpan.FromSeconds(1);

    private bool WgCooling(EntityUid uid) =>
        TryComp<WGAtmosphereThrusterComponent>(uid, out var state) && state.Cooling;

    // SCM-start
    private readonly Dictionary<PowerState.Network, (float Requested, float Available)> _wgPowerForecast = new();
    private readonly Dictionary<EntityUid, PowerState.Network> _wgPowerConsumers = new();

    /// <summary>Snapshot whole electrical networks before changing any loads, including docked engines.</summary>
    private void WgUpdatePowerPulses()
    {
        var groups = _wgThrusterIndex.GetGroups();
        while (groups.MoveNext())
        {
            var (parent, engines) = groups.Current;
            // A container can move between grids without changing the thruster's direct parent.
            if (!TryComp(parent, out TransformComponent? xform) || xform.GridUid is not { } grid || !WgInAtmosphere(grid))
                continue;

            var mapGrid = HasComp<MapComponent>(grid);
            foreach (var uid in engines)
            {
                if (!TryComp<ThrusterComponent>(uid, out var engine) || engine.Type != ThrusterType.Linear || IsPaused(uid))
                    continue;

                if (!engine.Enabled || !Transform(uid).Anchored || WgRestingWreck(grid) ||
                    !TryComp<ApcPowerReceiverComponent>(uid, out var receiver) || !receiver.NeedsPower ||
                    receiver.PowerDisabled || receiver.Provider?.Net is not { } net)
                {
                    if (!mapGrid)
                        WgAtmosphereState(uid, engine);
                    continue;
                }

                var state = WgAtmosphereState(uid, engine);
                var network = net.NetworkNode;
                if (!_wgPowerForecast.TryGetValue(network, out var forecast))
                {
                    var valid = WgTryGetPowerStatistics(network, out var stats);
                    forecast = (stats.Consumption, valid ? stats.SupplyCurrent + 1f : float.NegativeInfinity);
                }

                var converted = HasComp<WGLandingThrusterComponent>(uid);
                forecast.Requested += state.RatedLoad * (converted ? 1f : WgAtmospherePowerMultiplier) - receiver.Load;
                _wgPowerForecast[network] = forecast;
                if (!converted)
                    _wgPowerConsumers[uid] = network;
            }
        }

        // Include previously overloaded engines that left the atmosphere or disconnected.
        var query = EntityQueryEnumerator<WGAtmosphereThrusterComponent, ThrusterComponent, ApcPowerReceiverComponent>();
        while (query.MoveNext(out var uid, out var state, out var engine, out _))
        {
            if (engine.Type != ThrusterType.Linear)
                continue;

            if (_wgPowerConsumers.TryGetValue(uid, out var network))
            {
                var forecast = _wgPowerForecast[network];
                WgSetPowerPulse(state, forecast.Requested > forecast.Available);
            }
            else
                WgSetPowerPulse(state, false);
        }

        _wgPowerConsumers.Clear();
        _wgPowerForecast.Clear();
    }
    // SCM-end

    // Destroyed nodes linger until the next reconnect pass, so a missing network means no forecast.
    private bool WgTryGetPowerStatistics(PowerState.Network network, out NetworkPowerStatistics statistics)
    {
        try
        {
            statistics = _wgPowerNet.GetNetworkStatistics(network);
            return true;
        }
        catch (KeyNotFoundException)
        {
            statistics = default;
            return false;
        }
    }

    /// <summary>Cycles an overloaded engine between resting and bursting; clears it once power is sufficient.</summary>
    public void WgSetPowerPulse(WGAtmosphereThrusterComponent state, bool overloaded)
    {
        if (!overloaded)
        {
            state.PowerLimited = false;
            state.Cooling = false;
            state.PulseAt = TimeSpan.Zero;
            return;
        }
        if (!state.PowerLimited)
        {
            state.PowerLimited = true;
            state.Cooling = true;
            state.PulseAt = _timing.CurTime + WgOverloadRest;
        }
        else if (_timing.CurTime >= state.PulseAt)
        {
            state.Cooling = !state.Cooling;
            state.PulseAt = _timing.CurTime + (state.Cooling ? WgOverloadRest : WgOverloadBurst);
        }
    }
}
