using UnityEngine;

public sealed class DisableWhenMirrorIsEnabled : MonoBehaviour
{
    public PlanarReflection Mirror;

    // Unity clones the active state too; retain whether the mirror caused it, not just whether the object is inactive.
    [SerializeField, HideInInspector] private bool hiddenByMirror;

    internal void RestoreClonedActivation(Transform duplicateRoot)
    {
        // Only restore a child whose controlling mirror was cloned with it. Leave authored root activation alone.
        if (hiddenByMirror && enabled && transform != duplicateRoot && Mirror.transform.IsChildOf(duplicateRoot))
            SetMirrorRendering(false);
    }

    private void Start()
    {
        Mirror.ReflectionRenderingChanged += SetMirrorRendering;
        SetMirrorRendering(Mirror.IsRenderingReflection);
    }

    private void OnDestroy()
    {
        Mirror.ReflectionRenderingChanged -= SetMirrorRendering;
    }

    private void SetMirrorRendering(bool rendered)
    {
        hiddenByMirror = rendered;
        gameObject.SetActive(!rendered);
    }
}
