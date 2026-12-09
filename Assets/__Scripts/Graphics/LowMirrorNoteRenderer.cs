using System;
using Beatmap.Base;
using Beatmap.Containers;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class LowMirrorNoteRenderer : IDisposable
{
    private static readonly int bodyTransparencyId = Shader.PropertyToID("_FakeMirrorTransparencyMultiplier");
    private static readonly int arrowTransparencyId = Shader.PropertyToID("_MirrorTransparency");
    private readonly BeatmapRuntimeContext context;
    private readonly CameraManager cameras;
    private readonly NoteGridContainer notes;
    private readonly Material bodyMaterial;
    private readonly Material arrowMaterial;
    private Material body;
    private Material arrow;
    private bool subscribed;
    private EnvironmentDescriptor warnedDescriptor;
    private bool warnedUnavailableSettings;

    internal LowMirrorNoteRenderer(
        BeatmapRuntimeContext context,
        CameraManager cameras,
        Material body,
        Material arrow)
    {
        this.context = context;
        this.cameras = cameras;
        notes = BeatmapObjectContainerCollection.GetCollectionForType<NoteGridContainer, BaseNote>();
        bodyMaterial = body;
        arrowMaterial = arrow;
        context.OnDifficultyGraphicsChanged += Refresh;
        UIMode.OnPreviewModeSwitched += Refresh;
    }

    private void Refresh()
    {
        var descriptor = context.Descriptor;
        var settings = descriptor != null ? descriptor.FakeMirrorSettings : null;
        var active = context.UsesFakeMirror && UIMode.PreviewMode
            && settings != null && settings.isActiveAndEnabled && !settings.UseVertexDistortion;
        if (descriptor != warnedDescriptor)
        {
            warnedDescriptor = descriptor;
            warnedUnavailableSettings = false;
        }

        if (context.UsesFakeMirror && UIMode.PreviewMode && descriptor != null && !warnedUnavailableSettings)
        {
            if (settings == null || !settings.isActiveAndEnabled)
            {
                warnedUnavailableSettings = true;
                Debug.LogWarning($"{descriptor.ID} requests the fake mirror but has no enabled FakeMirrorSettings.");
            }
            else if (settings.UseVertexDistortion)
            {
                warnedUnavailableSettings = true;
                Debug.LogWarning($"{descriptor.ID} uses unsupported fake-mirror vertex distortion; note reflections are disabled.");
            }
        }

        if (active)
        {
            if (body == null)
            {
                body = new Material(bodyMaterial);
                arrow = new Material(arrowMaterial);
            }

            body.SetFloat(bodyTransparencyId, settings.Transparency);
            arrow.SetFloat(arrowTransparencyId, settings.Transparency);
        }

        if (active == subscribed)
            return;

        subscribed = active;
        if (active)
            Camera.onPreCull += Render;
        else
            Camera.onPreCull -= Render;
    }

    private void Render(Camera camera)
    {
        if (cameras.SelectedCameraController.Camera != camera)
            return;

        foreach (NoteContainer note in notes.LoadedContainers.Values)
        {
            if (note.Animator.LocalTarget.position.y < 0f)
                continue;

            DrawModels(note.ModelController, body, camera);
            DrawModels(note.ArrowModelController, arrow, camera);
        }
    }

    private static void DrawModels(VisualModelController controller, Material material, Camera camera)
    {
        // Standard note visual data already caches its primary mesh at model bind.
        foreach (var model in controller.Actives)
        {
            if (!model.GameObject.activeInHierarchy || model.OutlineMesh == null || !model.Renderers[0].enabled)
                continue;

            var target = model.OutlineMesh.transform;
            var position = target.position;
            position.y = -position.y;
            var rotation = Quaternion.LookRotation(
                Vector3.Reflect(target.forward, Vector3.up),
                Vector3.Reflect(target.up, Vector3.up));
            Graphics.DrawMesh(
                model.OutlineMesh.sharedMesh,
                Matrix4x4.TRS(position, rotation, target.lossyScale),
                material,
                target.gameObject.layer,
                camera,
                0,
                controller.MpbController.Mpb,
                ShadowCastingMode.Off,
                false,
                null,
                LightProbeUsage.Off,
                null);
        }
    }

    public void Dispose()
    {
        Camera.onPreCull -= Render;
        context.OnDifficultyGraphicsChanged -= Refresh;
        UIMode.OnPreviewModeSwitched -= Refresh;
        if (body != null)
        {
            GameObjectExtensions.DestroySafe(body);
            GameObjectExtensions.DestroySafe(arrow);
        }
    }
}
