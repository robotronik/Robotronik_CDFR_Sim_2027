using UnityEngine;

/// <summary>
/// Grabs a stone that enters the suction cup's trigger.
///
/// While held, the stone is parented to this suction cup and pinned to a fixed
/// local position, so it travels with the cup exactly. The grab is limited to
/// one stone at a time; releasing drops it back into the world.
/// </summary>
[RequireComponent(typeof(Collider))]
public class SuctionCup : MonoBehaviour
{
    [SerializeField] private string grab_tag = "Stone";

    [Tooltip("Local position the stone is pinned to while held.")]
    [SerializeField] private Vector3 grab_local_position = Vector3.zero;

    [Tooltip("Local rotation the stone is pinned to while held.")]
    [SerializeField] private Vector3 grab_local_euler_angles = Vector3.zero;

    private GameObject held_stone;
    private Rigidbody held_body;
    private bool held_was_kinematic;

    /// <summary>The stone currently held, or null when the cup is empty.</summary>
    public GameObject HeldStone => held_stone;

    private void Reset()
    {
        // A suction cup detects contact, so its collider must be a trigger.
        GetComponent<Collider>().isTrigger = true;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (held_stone != null)
        {
            return;
        }

        if (!other.CompareTag(grab_tag))
        {
            return;
        }

        Grab(other.gameObject);
    }

    private void Grab(GameObject stone)
    {
        held_stone = stone;

        held_body = stone.GetComponent<Rigidbody>();
        if (held_body != null)
        {
            held_was_kinematic = held_body.isKinematic;

            // A dynamic body parented to a moving transform makes the solver
            // see a huge step each frame, which explodes the simulation. Make
            // it kinematic so it rides along, while keeping its collider active.
            held_body.linearVelocity = Vector3.zero;
            held_body.angularVelocity = Vector3.zero;
            held_body.isKinematic = true;
        }

        Transform stone_transform = stone.transform;

        // Keep the stone's current world size. Reparenting without this would
        // apply the cup's scale on top of the stone's own, visibly resizing it.
        Vector3 world_scale = stone_transform.lossyScale;

        stone_transform.SetParent(transform, true);
        stone_transform.localPosition = grab_local_position;
        stone_transform.localRotation = Quaternion.Euler(grab_local_euler_angles);
        stone_transform.localScale = Divide(world_scale, transform.lossyScale);
    }

    /// <summary>Component-wise division that leaves a component untouched when the divisor is zero.</summary>
    private static Vector3 Divide(Vector3 numerator, Vector3 denominator)
    {
        return new Vector3(
            Mathf.Approximately(denominator.x, 0f) ? numerator.x : numerator.x / denominator.x,
            Mathf.Approximately(denominator.y, 0f) ? numerator.y : numerator.y / denominator.y,
            Mathf.Approximately(denominator.z, 0f) ? numerator.z : numerator.z / denominator.z);
    }

    /// <summary>Releases the currently held stone, if any, back into the world.</summary>
    public void Release()
    {
        if (held_stone == null)
        {
            return;
        }

        if (held_body != null)
        {
            held_body.isKinematic = held_was_kinematic;
        }

        held_stone.transform.SetParent(null, true);

        held_stone = null;
        held_body = null;
    }
}
