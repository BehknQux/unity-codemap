using UnityEngine;

/// <summary>Anything with health.</summary>
public abstract class Character : MonoBehaviour
{
    public int health = 100;

    public virtual void TakeDamage(int amount) => health -= amount;
}
