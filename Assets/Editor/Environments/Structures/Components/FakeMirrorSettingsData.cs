using UnityEngine;

public class FakeMirrorSettingsData : EnvironmentComponentData<FakeMirrorSettings>
{
    public float FakeMirrorTransparency;
    public bool UseVertexDistortion;
    public float VertexDistortionNoiseScale;
    public float VertexDistortionStrength;
    public Vector3 VertexDistortionDirectionality;
    public float VertexDistortionZposMultiplier;

    public override void FillComponents(GameObject self, FakeMirrorSettings comp, CreateContainer container)
    {
        comp.Transparency = FakeMirrorTransparency;
        comp.UseVertexDistortion = UseVertexDistortion;
        comp.VertexDistortionNoiseScale = VertexDistortionNoiseScale;
        comp.VertexDistortionStrength = VertexDistortionStrength;
        comp.VertexDistortionDirectionality = VertexDistortionDirectionality;
        comp.VertexDistortionZposMultiplier = VertexDistortionZposMultiplier;
        container.Descriptor.FakeMirrorSettings = comp;
    }
}
