namespace WCS2.Skills;

// Per-life state. Retain weaker effects only if they can outlast the stronger one.
internal sealed class DamageResistances
{
    internal const string StateKey = "wcs2.damage_resistances";
    private readonly record struct Grant(string Type, float Fraction, float Until, float Start);
    private readonly List<Grant> _grants = new();

    internal void Add(string type, float fraction, float duration, float now)
    {
        if (!float.IsFinite(fraction) || fraction <= 0 || !float.IsFinite(duration) || duration < 0 ||
            string.IsNullOrWhiteSpace(type)) return;
        fraction = Math.Min(1f, fraction);
        float until = duration == 0 ? float.PositiveInfinity : now + duration;
        for (int i = _grants.Count - 1; i >= 0; --i)
        {
            var g = _grants[i];
            if (g.Until <= now) { _grants.RemoveAt(i); continue; }
            if (g.Type != type) continue;
            if (g.Fraction >= fraction && g.Until >= until) return;
            if (fraction >= g.Fraction && until >= g.Until) _grants.RemoveAt(i);
        }
        _grants.Add(new(type, fraction, until, now));
    }

    internal IEnumerable<(string Type, float Fraction, float Start, float Duration)> Active(float now)
    {
        foreach (var group in _grants.Where(g => g.Until > now).GroupBy(g => g.Type))
        {
            var g = group.MaxBy(grant => grant.Fraction);
            yield return (g.Type, g.Fraction, g.Start, float.IsFinite(g.Until) ? g.Until - g.Start : 0);
        }
    }

    internal float Reduce(string type, float damage, float now)
    {
        float strongest = 0;
        foreach (var g in _grants)
            if (g.Type == type && now < g.Until)
                strongest = Math.Max(strongest, g.Fraction);
        return damage * (1f - strongest);
    }
}
