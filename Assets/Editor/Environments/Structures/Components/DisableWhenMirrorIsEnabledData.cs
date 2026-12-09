using Newtonsoft.Json;
using UnityEngine;

public class DisableWhenMirrorIsEnabledData : EnvironmentComponentData<DisableWhenMirrorIsEnabled>
{
    public string MirrorObjectId;

    public override void FillComponents(GameObject self, DisableWhenMirrorIsEnabled comp, CreateContainer container)
    {
        var target = container.GetGameObjectOrNull(MirrorObjectId);
        if (target == null || !target.TryGetComponent<PlanarReflection>(out var mirror))
            throw new JsonSerializationException($"{container.EnvironmentId}: missing Mirror on '{MirrorObjectId}'.");

        comp.Mirror = mirror;
        // Runtime exports can record a hidden mask while a planar reflection is rendering.
        // Restore startup activation so the enabled component can subscribe in Start.
        if (comp.enabled)
            self.SetActive(true);
    }
}
