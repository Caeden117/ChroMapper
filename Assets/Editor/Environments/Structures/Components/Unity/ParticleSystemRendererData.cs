using UnityEngine;

public class ParticleSystemRendererData : EnvironmentComponentData<ParticleSystemRenderer>
{
    public override void FillComponents(GameObject self, ParticleSystemRenderer comp, CreateContainer container)
    {
        var visibility = self.GetOrAddComponent<WorldParticleVisibility>();
        visibility.enabled = true;
        visibility.Renderer = comp;
        visibility.IsSmoke = WorldParticleVisibility.IsSmokeMaterial(comp);
        // Smoke sorted above the default layer order must also follow the displacement cores drawn by CM's command buffer.
        if (visibility.IsSmoke && comp.sortingOrder > 0)
            self.GetOrAddComponent<ScreenDisplacementRenderer>().ConfigureAfterDisplacement();
    }
}
