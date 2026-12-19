using Beatmap.Base;
using Beatmap.Shared;
using TMPro;
using UnityEngine;

namespace Beatmap.Containers
{
    public class ObstacleContainer : ObjectContainer
    {
        internal const float AnimationZOffset = 0.25f;
        // Match the shipped obstacle prefab override, not the native constructor default.
        private const float addColorMultiplier = 0.2f;
        private const float coreLerpToWhiteFactor = 0.75f;
        private const float obstacleEdgeSize = 0.05f;

        private static readonly int worldScaleId = Shader.PropertyToID("_WorldScale");
        private static readonly int uvScaleId = Shader.PropertyToID("_UVScale");
        private static readonly int addColorId = Shader.PropertyToID("_AddColor");
        private static readonly int tintColorId = Shader.PropertyToID("_TintColor");
        private static readonly int sizeParamsId = Shader.PropertyToID("_SizeParams");
        private static readonly int handleScaleId = Shader.PropertyToID("_HandleScale");

        [SerializeField] public MeshRenderer CoreRenderer;
        [SerializeField] private Material simpleObstacle;
        [SerializeField] private Material distortObstacle;
        [SerializeField] private Material flatPreviewObstacle;
        [SerializeField] private Material editorOutline;
        [SerializeField] private Material previewOutline;
        [SerializeField] private MeshFilter outlineFilter;
        [SerializeField] private Mesh previewOutlineMesh;

        [Header("Transform")] [SerializeField] public Transform CoreTransform;
        [SerializeField] public Transform OutlineTransform;
        [SerializeField] private TextMeshPro text;

        [Header("State")] [SerializeField] private TracksManager manager;
        public Vector3 ObstacleScale;
        [SerializeField] private MeshRenderer outlineRenderer;

        public BaseObstacle ObstacleData;
        private ScreenDisplacementRenderer displacementRenderer;
        private Mesh editorOutlineMesh;

        public override BaseObject ObjectData
        {
            get => ObstacleData;
            set => ObstacleData = (BaseObstacle)value;
        }

        public bool IsRotatedByNoodleExtensions => ObstacleData.CustomWorldRotation != null;

        // Prevent the wall selection box from scaling proportionally larger than the wall, unlike other outlined objects.
        public override void Setup()
        {
            displacementRenderer = CoreRenderer.GetComponent<ScreenDisplacementRenderer>();
            if (displacementRenderer != null)
                displacementRenderer.BindPropertyBlockController(MpbController);
            // The box-selection prefab has no outline filter; only the obstacle prefab wires one.
            editorOutlineMesh = outlineFilter != null ? outlineFilter.sharedMesh : null;
            SelectionMpbController.Mpb.SetFloat(handleScaleId, 1f);
            SelectionMpbController.ApplyChanges();
        }

        public static ObstacleContainer SpawnObstacle(
            BaseObstacle data,
            TracksManager manager,
            ref GameObject prefab)
        {
            var container = Instantiate(prefab).GetComponent<ObstacleContainer>();
            container.ObstacleData = data;
            container.manager = manager;
            return container;
        }

        public void SwitchMaterial()
        {
            // Native ObstacleMaterialSetter falls back to ObstacleCoreLW when screen displacement is disabled.
            CoreRenderer.sharedMaterial = !UIMode.PreviewMode ? simpleObstacle
                : Animator.Context.ScreenDisplacementEnabled ? distortObstacle : flatPreviewObstacle;
            displacementRenderer.RefreshMaterial();
            outlineFilter.sharedMesh = UIMode.PreviewMode
                ? previewOutlineMesh
                : editorOutlineMesh;
            // Editor frames use bounded transparency so overlapping decorative walls cannot add their colors indefinitely.
            outlineRenderer.sharedMaterial = UIMode.PreviewMode
                ? previewOutline
                : editorOutline;
            MpbController.ApplyChanges();
        }

        public void SetColor(Color c)
        {
            WriteColor(c);
            UpdateMaterials();
        }

        internal void WriteColor(Color c)
        {
            // Native frames retain their RGB when signed alpha suppresses bloom, including HDR prism colors.
            outlineRenderer.enabled = true;
            MpbController.Mpb.SetColor(ColorId, c);
            MpbController.Mpb.SetColor(tintColorId, Color.Lerp(c, Color.white, coreLerpToWhiteFactor));

            var addColor = c * addColorMultiplier;
            addColor.a = 0f;
            MpbController.Mpb.SetColor(addColorId, addColor);
        }

        public void SetScale(Vector3 scale)
        {
            ObstacleScale = scale;

            scale.x *= 0.98f;
            var cubeOffset = scale / 2f;
            cubeOffset.x = 0f;

            var coreScale = scale - (Vector3.one * 0.01f);
            var outlineScale = new Vector3(scale.x, Mathf.Max(scale.y, obstacleEdgeSize), scale.z);
            if (!UIMode.PreviewMode)
            {
                // These editor shaders draw both cube faces. Positive scales preserve the same
                // bounds while avoiding mirrored-transform breaks between instancing batches.
                coreScale = new Vector3(Mathf.Abs(coreScale.x), Mathf.Abs(coreScale.y), Mathf.Abs(coreScale.z));
                outlineScale = new Vector3(Mathf.Abs(outlineScale.x), Mathf.Abs(outlineScale.y), Mathf.Abs(outlineScale.z));
            }
            CoreTransform.localScale = coreScale;
            CoreTransform.localPosition = cubeOffset;

            // The cube adapter needs a visible envelope for native frame beams below their edge thickness.
            OutlineTransform.localScale = outlineScale;
            OutlineTransform.localPosition = cubeOffset;

            MpbController.Mpb.SetVector(worldScaleId, OutlineTransform.localScale);
            MpbController.Mpb.SetVector(uvScaleId, CoreTransform.localScale);
            var absoluteScale = new Vector3(
                Mathf.Abs(scale.x),
                Mathf.Abs(scale.y),
                Mathf.Abs(scale.z));
            MpbController.Mpb.SetVector(
                sizeParamsId,
                new Vector4(
                    absoluteScale.x * 0.5f,
                    absoluteScale.y * 0.5f,
                    absoluteScale.z * 0.5f,
                    obstacleEdgeSize * 0.5f));

            UpdateMaterials();
        }

        public float GetLength(float scale)
        {
            if (ObstacleData.CustomSize != null
                && ObstacleData.CustomSize.IsArray
                && ObstacleData.CustomSize.Count > 2
                && ObstacleData.CustomSize[2].IsNumber)
                return ObstacleData.CustomSize[2].AsFloat * BeatmapConstant.LaneSize;

            var length = ObstacleData.DurationSongBpmTime;

            //Take half jump duration into account if the setting is enabled.
            if (ObstacleData.Duration < 0 && Settings.Instance.ShowMoreAccurateFastWalls && !UIMode.AnimationMode)
                length -= length * Mathf.Abs(length / ObstacleData.HalfJumpDuration);

            length *= scale;

            return float.IsFinite(length) ? length : float.Epsilon;
        }

        private static Vector3 PositionFromBounds(ObstacleBounds bounds) =>
            new Vector3(
                    bounds.Position + (bounds.Width / 2.0f),
                    bounds.StartHeight + (bounds.Height < 0f ? bounds.Height : 0f),
                    0f
                )
                * BeatmapConstant.LaneSize;

        private static Vector3 SizeFromBounds(ObstacleBounds bounds) =>
            new Vector3(
                    Mathf.Abs(bounds.Width),
                    Mathf.Abs(bounds.Height),
                    0f
                )
                * BeatmapConstant.LaneSize;

        public Vector3 ReadSize() => SizeFromBounds(ObstacleData.GetShape());

        public Vector3 ReadPosition() => PositionFromBounds(ObstacleData.GetShape());

        public void UpdateScaleWithLength(float length)
        {
            var size = ReadSize();
            size.z = length;
            SetScale(size);
        }

        public override void UpdateScalable(float scale)
        {
            var length = Mathf.Abs(GetLength(scale));
            var size = ObstacleScale;
            size.z = length;
            SetScale(size);
        }

        public override void UpdateGridPosition()
        {
            var localRotation = Vector3.zero;
            // Match Track.UpdateSpawning's distance per beat so refreshing a retained wall cannot change its length.
            var length = GetLength(
                UIMode.AnimationMode
                    ? ObstacleData.HalfJumpDistance / ObstacleData.HalfJumpDuration
                    : EditorScaleController.EditorScale * BeatmapConstant.LaneSize);

            if (ObstacleData.CustomLocalRotation != null)
                localRotation = ObstacleData.CustomLocalRotation.ReadVector3();
            if (ObstacleData.CustomWorldRotation != null && !Animator.AnimatedTrack)
            {
                if (ObstacleData.CustomWorldRotation.IsNumber)
                    manager.CreateTrack(new Vector3(0, ObstacleData.CustomWorldRotation, 0)).AttachContainer(this);
                else
                    manager.CreateTrack(ObstacleData.CustomWorldRotation.ReadVector3()).AttachContainer(this);
            }

            // Enforce positive scale, offset our obstacles to match.
            // Editor-scale changes redraw retained walls too. Their animation track already owns
            // travel, so putting editor depth on the container would add that depth a second time.
            transform.localPosition = UIMode.AnimationMode && Animator.AnimatedTrack
                ? Vector3.zero
                : new Vector3(
                    0f,
                    BeatmapConstant.YOffset + BeatmapConstant.ObstacleYOffset,
                    (ObstacleData.SongBpmTime * EditorScaleController.EditorScale * BeatmapConstant.LaneSize)
                    + (length < 0f ? length : 0f)
                    + BeatmapConstant.ZOffset);
            var bounds = ObstacleData.GetShape();
            Animator.LocalTarget.localPosition = PositionFromBounds(bounds);
            // Noodle "scale" resizes the visual child. Scaling the container root would also move
            // its coordinate-derived position.
            Animator.LocalTarget.localScale = ObstacleData.CustomVisualScale;

            var size = SizeFromBounds(bounds);
            size.z = length;
            SetScale(size);

            if (localRotation != Vector3.zero) Animator.LocalTarget.localEulerAngles = localRotation;

            UpdateCollisionGroups();
        }
        
        public void SetText(string str)
        {
            if (string.IsNullOrEmpty(str))
                text.enabled = false;
            else
            {
                text.enabled = true;
                text.SetText(str);
            }
        }

        // Decorative walls usually have no rotation label. Leave their prefab text inactive
        // so growing the wall pool does not subscribe thousands of unused TextMeshPro labels.
        public void SetIndicators(bool visible) =>
            text.gameObject.SetActive(visible && Settings.Instance.DisplayNoteText && ObstacleData.Rotation != 0);
    }

}
