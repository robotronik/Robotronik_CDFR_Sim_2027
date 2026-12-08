using UnityEngine;

/// <summary>
/// Keeps a redaction volume (the blurred sphere) on a humanoid's head bone.
///
/// Parent the volume to the head bone in the hierarchy for a zero-setup
/// solution; attach this instead when you want to drive it from code. It runs
/// in LateUpdate so it tracks after the animation has been applied and does
/// not lag a frame behind.
/// </summary>
public class RedactFollow : MonoBehaviour
{
    [SerializeField] private Animator target;
    [SerializeField] private Vector3 offset = new Vector3(0f, 0.08f, 0.06f);
    [SerializeField] private float diameter = 0.3f;

    private Transform head;

    private void Start()
    {
        if (target != null)
        {
            head = target.GetBoneTransform(HumanBodyBones.Head);
        }
    }

    private void LateUpdate()
    {
        if (head == null)
        {
            return;
        }

        transform.position = head.TransformPoint(offset);
        transform.localScale = Vector3.one * diameter;
    }
}
