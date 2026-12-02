// IHealthSource.cs
// Anything that has health a HealthBar can show.
//
// Read-only on purpose: a bar only LOOKS. Who deals damage and who restores it is the
// owner's business (Nexus.Damage / ResetHealth), and a display that could write would be
// one more place a fight's state can change from.

namespace VRMP.Game
{
    public interface IHealthSource
    {
        float Health { get; }
        float MaxHealth { get; }
        bool IsAlive { get; }
    }
}
