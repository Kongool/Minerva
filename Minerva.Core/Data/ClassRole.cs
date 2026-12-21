namespace Minerva;

/// <summary>The static-class spelling BossmodReborn's modules use for role questions on <see cref="Class"/>.</summary>
public static class ClassRole
{
    /// <summary>Tank with tank, healer with healer, and every DPS with every other DPS.</summary>
    public static bool IsSameRole(Actor actor1, Actor actor2)
    {
        var a = actor1.Class.GetClassCategory();
        var b = actor2.Class.GetClassCategory();
        if (a == ClassCategory.Tank && b == ClassCategory.Tank)
            return true;
        if (a == ClassCategory.Healer && b == ClassCategory.Healer)
            return true;
        return actor1.Class.IsDD() && actor2.Class.IsDD();
    }

    /// <summary>Can this job clear a cleansable debuff? Healers, and Bard via the Warden's Paean.</summary>
    public static bool CanEsuna(this Class cls) => cls.GetRole() == Role.Healer || cls == Class.BRD;
}
