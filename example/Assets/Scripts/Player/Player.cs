using UnityEngine;

/// <summary>The character the player controls.</summary>
public class Player : Character
{
    Weapon weapon;

    void Start() => weapon = gameObject.AddComponent<Weapon>();

    /// <summary>Fires when the button is pressed.</summary>
    /// <flow>Player shoots</flow>
    void Update()
    {
        // flow ask: Is the fire button down?
        if (Input.GetButtonDown("Fire1"))
        {
            // flow: Fire the weapon
            weapon.Fire(this);
        }
    }
}
