using System;
using System.Collections.Generic;
using System.Linq;
using Content.Shared._SCM.Botany.Selection.Map;

namespace Content.Shared._SCM.Botany.Selection.Effects;

public static class SelectorFreshnessRules
{
    public static readonly decimal RawMinutes=120m;
    public static readonly TimeSpan RawDuration=TimeSpan.FromMinutes(120);
    public static readonly TimeSpan PreparedDuration=TimeSpan.FromMinutes(120);
    public static readonly TimeSpan CutDuration=TimeSpan.FromMinutes(45);

    private static readonly IReadOnlySet<EffectTarget> OtherTargets=
        new HashSet<EffectTarget>(Enum.GetValues<EffectTarget>().Where(t=>t!=EffectTarget.FreshnessMinutes));

    public static TimeSpan SlicedDuration(TimeSpan remaining)=>
        remaining<=TimeSpan.Zero ? TimeSpan.Zero : remaining<CutDuration ? remaining : CutDuration;

    public static bool TryDuration(decimal minutes,out TimeSpan duration)
    {
        duration=TimeSpan.Zero;
        if(minutes<=0m || minutes>TimeSpan.MaxValue.Ticks/(decimal)TimeSpan.TicksPerMinute)
            return false;
        duration=TimeSpan.FromTicks((long)Math.Round(minutes*TimeSpan.TicksPerMinute,MidpointRounding.ToEven));
        return duration>TimeSpan.Zero;
    }

    public static bool TryEvaluate(GenomeMap map,string round,string species,IReadOnlyCollection<string> owned,
        decimal baseMinutes,out decimal minutes)
    {
        minutes=baseMinutes;
        if (baseMinutes<=0m || map.RoundSeed!=round || map.SpeciesId!=species || !owned.Contains("root"))
            return false;
        var byId=map.NodesById;
        foreach(var id in owned)
        {
            if(!byId.TryGetValue(id,out var node) || node.Kind==NodeKind.Transition)
                return false;
            if(node.Kind==NodeKind.Root) continue;
            if(node.PropertyId is null || !EffectCatalog.ById.TryGetValue(node.PropertyId,out var effect) ||
                effect.Kind!=node.Kind)
                return false;
            foreach(var term in effect.Terms.Where(t=>t.Target==EffectTarget.FreshnessMinutes))
                if(term.NeedsGameplayHook || term.When!=Condition.Always || term.Value<0m ||
                    term.Operation is not (EffectOp.Add or EffectOp.Multiply))
                    return false;
        }
        try
        {
            var sample=new GenomeBaseSample(species,0m,0m,1m,1m,1m,0m,0m,0m,0m,0m,baseMinutes,0m,true);
            var evaluated=GenomeEvaluator.Evaluate(sample,map,LearnedGenome.ForMap(map,owned),0,
                new NativeGenomeProfile(_=>(0m,0m),OtherTargets,false));
            if(evaluated.IgnoredStaleSelection || !TryDuration(evaluated.Stats.FreshnessMinutes,out _))
                return false;
            minutes=evaluated.Stats.FreshnessMinutes;
            return true;
        }
        // The pure numeric projection may reject an unrepresentable result; never mutate food.
        catch(Exception){return false;}
    }
}
