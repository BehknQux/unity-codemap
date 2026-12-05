/// <summary>A character that the player fights.</summary>
public class Enemy : Character
{
    public override void TakeDamage(int amount)
    {
        base.TakeDamage(amount);
        if (health <= 0) Destroy(gameObject);
    }
}
