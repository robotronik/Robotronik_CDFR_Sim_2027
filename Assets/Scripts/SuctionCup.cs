using UnityEngine;

/// <summary>
/// Fakes a grab when a stone enters the suction cup's trigger.
///
/// Each cup owns a stone already parented to it, disabled at rest. On contact
/// the world stone is erased and that child is enabled, so the held stone rides
/// with the cup without reparenting the real stone. The grab is limited to one
/// stone at a time; releasing hides the child again.
/// </summary>
[RequireComponent(typeof(Collider))]
public class SuctionCup : MonoBehaviour
{
    [SerializeField] private string grab_tag = "Stone";

    [Tooltip("The stone child shown while this cup holds a stone. Disabled at rest.")]
    [SerializeField] private Transform held_stone;

    [Tooltip("Local position the held stone child is pinned to.")]
    [SerializeField] private Vector3 grab_local_position = Vector3.zero;

    [Tooltip("Local rotation the held stone child is pinned to.")]
    [SerializeField] private Vector3 grab_local_euler_angles = Vector3.zero;

    /// <summary>The stone currently shown as held, or null when the cup is empty.</summary>
    public GameObject HeldStone =>
        held_stone != null && held_stone.gameObject.activeSelf ? held_stone.gameObject : null;

    private void Reset()
    {
        // A suction cup detects contact, so its collider must be a trigger.
        GetComponent<Collider>().isTrigger = true;
    }

    private void Awake()
    {
        if (held_stone == null)
        {
            held_stone = FindChildStone();
        }

        if (held_stone == null)
        {
            return;
        }

        held_stone.localPosition = grab_local_position;
        held_stone.localRotation = Quaternion.Euler(grab_local_euler_angles);
        held_stone.localScale = Divide(Vector3.one, transform.lossyScale);

        // The fake stone is visual only: a kinematic body cannot be pushed by
        // the cup's motion and a disabled collider cannot trigger the other cups.
        foreach (Rigidbody body in held_stone.GetComponentsInChildren<Rigidbody>(true))
        {
            body.isKinematic = true;
            body.useGravity = false;
        }
        foreach (Collider collider in held_stone.GetComponentsInChildren<Collider>(true))
        {
            collider.enabled = false;
        }

        held_stone.gameObject.SetActive(false);
    }

    private Transform FindChildStone()
    {
        foreach (Transform child in GetComponentsInChildren<Transform>(true))
        {
            if (child != transform && child.CompareTag(grab_tag))
            {
                return child;
            }
        }
        return null;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (held_stone == null || held_stone.gameObject.activeSelf)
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
        if (!stone.activeInHierarchy)
        {
            return;
        }

        // Erase the world stone; the pre-placed child takes its place on the cup.
        stone.SetActive(false);
        Destroy(stone);

        held_stone.gameObject.SetActive(true);
    }

    /// <summary>Component-wise division that leaves a component untouched when the divisor is zero.</summary>
    private static Vector3 Divide(Vector3 numerator, Vector3 denominator)
    {
        return new Vector3(
            Mathf.Approximately(denominator.x, 0f) ? numerator.x : numerator.x / denominator.x,
            Mathf.Approximately(denominator.y, 0f) ? numerator.y : numerator.y / denominator.y,
            Mathf.Approximately(denominator.z, 0f) ? numerator.z : numerator.z / denominator.z);
    }

    /// <summary>Releases the currently held stone, if any.</summary>
    public void Release()
    {
        if (held_stone != null)
        {
            held_stone.gameObject.SetActive(false);
        }
    }
}
