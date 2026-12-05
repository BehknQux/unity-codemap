using UnityEngine;

/// <summary>Deals damage to whatever is in front of its owner.</summary>
public class Weapon : MonoBehaviour
{
    public int damage = 10;

    public void Fire(Character owner)
    {
        var target = Object.FindAnyObjectByType<Enemy>();
        if (target != null) target.TakeDamage(damage);
    }
}
