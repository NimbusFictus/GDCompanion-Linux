using System.Globalization;

namespace GrimDawnCompanion.Core;

/// <summary>
/// Relative weapon DPS from the item record only: average hit of every damage type (base damage + flat bonus, times the weapon's own % modifiers)
/// multiplied by the attack-speed factor (1 + characterBaseAttackSpeed + the weapon's own attack speed bonus).
/// It does not know skills, the character's bonuses, critical hits or damage over time; it is a fair way to compare weapons, not the number the game shows.
/// </summary>
public static class WeaponDps
{
    private static readonly (string Key, string Label)[] Types =
    {
        ("Physical","Physical"),("Pierce","Pierce"),("Fire","Fire"),("Cold","Cold"),("Lightning","Lightning"),("Poison","Acid"),("Life","Vitality"),
        ("Aether","Aether"),("Chaos","Chaos"),("Elemental","Elemental"),("Bleeding","Bleeding"),("Stun","Stun"),
    };

    public static ItemRecord WithWeaponDps(this ItemRecord item, string className, IReadOnlyDictionary<string, double> n)
    {
        if (!(className.StartsWith("WeaponMelee_", StringComparison.Ordinal) || className.StartsWith("WeaponHunting_", StringComparison.Ordinal) || className.StartsWith("WeaponMagical_", StringComparison.Ordinal))) return item;
        double V(string k) => n.TryGetValue(k, out var v) ? v : 0;
        var total = 0d; var parts = new List<string>();
        var allModifier = V("offensiveTotalDamageModifier");
        foreach (var (key, label) in Types)
        {
            var baseAvg = (V("offensiveBase" + key + "Min") + V("offensiveBase" + key + "Max")) / 2;
            var flatAvg = (V("offensive" + key + "Min") + V("offensive" + key + "Max")) / 2;
            var raw = baseAvg + flatAvg;
            if (raw <= 0) continue;
            var modifier = V("offensive" + key + "Modifier") + allModifier;
            var value = raw * (1 + modifier / 100);
            total += value;
            parts.Add($"{label} {raw.ToString("0.#", CultureInfo.InvariantCulture)}" + (modifier != 0 ? $" +{modifier.ToString("0.#", CultureInfo.InvariantCulture)}% = {value.ToString("0.#", CultureInfo.InvariantCulture)}" : ""));
        }
        if (total <= 0) return item;
        var speed = Math.Max(0.1, 1 + V("characterBaseAttackSpeed") + V("characterAttackSpeedModifier") / 100);
        var dps = total * speed;
        var breakdown = $"Per hit: {string.Join(" + ", parts)} = {total.ToString("0.#", CultureInfo.InvariantCulture)}. Speed factor {speed.ToString("0.00", CultureInfo.InvariantCulture)} " +
            $"(weapon base {V("characterBaseAttackSpeed").ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)}" + (V("characterAttackSpeedModifier") != 0 ? $", bonus {V("characterAttackSpeedModifier").ToString("+0.#;-0.#", CultureInfo.InvariantCulture)}%" : "") +
            $"). DPS index {dps.ToString("0.#", CultureInfo.InvariantCulture)}.";
        return item with { DamagePerHit = Math.Round(total, 1), AttackSpeedFactor = Math.Round(speed, 3), Dps = Math.Round(dps, 1), DpsBreakdown = breakdown };
    }
}
