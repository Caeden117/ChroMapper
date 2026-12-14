using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Beatmap.Base;
using Beatmap.Base.Customs;
using Beatmap.Containers;
using Beatmap.Enums;
using SimpleJSON;
using Random = UnityEngine.Random;

namespace Beatmap.Animations
{
    public class ObjectAnimator : MonoBehaviour
    {
        [SerializeField] public GameObject AnimationThis;
        [SerializeField] private ObjectContainer container;

        public BeatmapRuntimeContext Context;
        public Track AnimationTrack;
        public TracksManager TracksManager;
        internal int AnimationUpdateIndex = -1;
        internal int AnimationSeekIndex = -1;
        internal int AnimationPathUpdateIndex = -1;
        internal bool ParticipatesInSharedSeeks => container is not ObstacleContainer;

        [SerializeField] public Transform LocalTarget;
        public Transform WorldTarget;

        public readonly Aggregator<Quaternion> LocalRotation = new(Quaternion.identity, (a, b) => a * b);
        public Aggregator<Quaternion> WorldRotation = new(Quaternion.identity, (a, b) => a * b);
        public readonly Aggregator<Vector3> OffsetPosition = new(Vector3.zero, (a, b) => a + b);
        public readonly Aggregator<Vector3> LocalPosition = new(Vector3.zero, (a, b) => a + b);
        public readonly Aggregator<Vector3> WorldPosition = new(Vector3.zero, (a, b) => a + b);
        public readonly Aggregator<Vector3> Scale = new(Vector3.one, Vector3.Scale);
        public readonly Aggregator<Color> Colors = new(Color.white, (a, b) => a * b);
        public readonly Aggregator<float> Opacity = new(1f, (a, b) => a * b);
        public readonly Aggregator<float> OpacityArrow = new(1f, (a, b) => a * b);
        public readonly Aggregator<float> Interactable = new(1f, (a, b) => a * b);

        public bool AnimatedTrack { get; private set; }
        public bool AnimatedLife { get; private set; }
        internal bool DisableNoteLook => disableNoteLook;
        public bool ShouldRecycle;
        private bool animatedColorApplied;
        private bool colorRestorePending;
        private bool disableNoteLook;
        private bool hasDefinitePosition;
        private bool hasLocalRotationPath;
        private bool hasLivePosePaths;
        internal const int NoteLookHistoryFrames = 32;
        private const float NoteLookHistoryStart = 0.4f;
        private const int NoteLookCheckpointInterval = 32;
        private const int MinBoundedNoteLookJumpFrames = 128;
        private const int MinNoteLookReplayFrames = 16;
        private const float NoteLookReplayDecay = 8f;
        private bool deferColorUntilBirth;
        private float colorBirthTime;

        public enum TargetTypes
        {
            None,
            GameplayObject,
            Transform,
            Material,
        };

        public TargetTypes TargetType;

        private List<TrackAnimator> tracks = new();
        private TrackAnimator gameplayParentTrack;

        private void RegisterAnimationUpdates()
        {
            if (isActiveAndEnabled)
            {
                TracksManager.ObjectAnimationUpdates.Register(this);
            }
        }

        private bool directEnvironmentTarget;
        private bool directEnvironmentTargetIsV2;
        private bool directEnvironmentTargetIsTrackLaneRing;
        private TrackLaneRing directEnvironmentTrackLaneRing;
        private Vector3 directEnvironmentRingPositionOffset;
        // Keep the light's mesh reference instead of searching for it during animation updates.
        private ParametricBoxLight directEnvironmentBoxLight;
        private bool directEnvironmentHasBoxLight;
        // Save the authored pose so seeks before the first event can restore it.
        private Vector3 directEnvironmentSpawnPosition;
        private Quaternion directEnvironmentSpawnRotation;
        private Vector3 directEnvironmentSpawnScale;
        private ObjectAnimator directEnvironmentParentAnimator;
        private bool directEnvironmentHasParentAnimator;
        private Matrix4x4 directEnvironmentParentMatrix;
        private Vector3 directEnvironmentSpawnLocalPosition;
        private Quaternion directEnvironmentSpawnLocalRotation;
        private Vector3 directEnvironmentOriginalLocalPosition;
        private Quaternion directEnvironmentOriginalLocalRotation;
        private Transform directEnvironmentOriginalParent;
        private int[] directEnvironmentTrackVersions = Array.Empty<int>();
        private DirectEnvironmentSharedTrackBinding directEnvironmentSharedTrackBinding;
        private bool trackParentTarget;
        private TrackAnimator controlledTrack;
        private bool trackParentTargetIsV2;
        private TrackAnimator trackParentPropertySource;
        private int trackParentLastUpdateVersion = -1;
        private ObjectAnimator trackParentAncestor;
        private bool trackParentHasAncestor;
        private Matrix4x4 trackParentRootMatrix;
        private Quaternion trackParentRootRotation;
        private Vector3 trackParentSpawnPosition;
        private Quaternion trackParentSpawnRotation;
        private Vector3 trackParentSpawnScale;
        private AnimateProperty<Vector3> geometryWorldPositionProperty;
        private ObjectAnimator geometryParentAnimator;
        private bool geometryHasParentAnimator;
        private bool geometryHasWorldPositionAnchor;
        private int geometryAnchorUpdateVersion = -1;
        private int[] geometryTrackVersions = Array.Empty<int>();
        private float geometryAnchorTime;
        private Vector3 geometryAnchoredLocalPosition;
        private bool geometryRotationAnchorReady;
        private float geometryRotationAnchorTime;
        private Quaternion geometryAnchoredLocalRotation;
        private Quaternion geometryAnchorWorldRotation;
        // Materials upgraded from Standard to unlit Glowing must keep zero alpha during color animation.
        private bool materialZeroAlpha;
        private bool canRetainMaterialColor;
        private int materialTrackVersion = -1;
        private int materialBlockVersion = -1;
        private bool canRetainGeometryPose;
        private bool hasAppliedGeometryPose;
        private int geometryPoseTrackVersion;
        private int geometryBlockVersion = -1;
        private bool geometryRequiresWorldWrite;
        private float materialCutout;
        internal bool PullsTrackValues { get; private set; }
        internal bool IsNote => container is NoteContainer;
        internal bool NeedsPathUpdate => TargetType == TargetTypes.GameplayObject || materialPathColors.Length > 0;
        private JSONNode materialTrackData;
        private AnimateProperty<Color>[] materialPathColors = Array.Empty<AnimateProperty<Color>>();
        private AnimateProperty<Color>[] chainPathColors = Array.Empty<AnimateProperty<Color>>();

        // Cached container type flags and Unity references avoid repeated managed-to-native null checks,
        // Transform/GameObject property lookups, and activeSelf queries across ~2.4k active walls/frame.
        private bool hasContainer;
        private bool isObstacleContainer;
        private bool isNoteContainer;
        private bool isChainContainer;
        private bool isGeometryContainer;
        private Transform cachedContainerTransform;
        private GameObject cachedLocalTargetGameObject;
        private bool localTargetActive;
        private AudioTimeSyncController cachedClock;
        private bool hasCachedClock;

        private bool hasWorldTarget;
        private int lastNoodleAnimationLifetime;
        private bool hasLivePathBaseProvider;

        private GameplayTransformCache gameplayTransforms;
        private PausedObstacleFrameCache pausedObstacleCache;

        public Dictionary<string, IAnimateProperty> AnimatedProperties = new();
        private IAnimateProperty[] properties = Array.Empty<IAnimateProperty>();
        private List<NotePoseContributor> notePoseContributors;
        private Quaternion? notePathWorldRotation;

        private static readonly PointDefinition<float>.Parser floatParser = PointDataParsers.ParseFloat;
        private static readonly PointDefinition<Color>.Parser colorParser = PointDataParsers.ParseColor;
        private static readonly PointDefinition<Vector3>.Parser vector3Parser = PointDataParsers.ParseVector3;
        private static readonly PointDefinition<Quaternion>.Parser quaternionParser = PointDataParsers.ParseQuaternion;

        private static readonly int colorId = Shader.PropertyToID("_Color");
        private static readonly int cutoutId = Shader.PropertyToID("_Cutout");
        private static readonly int arrowDissolveId = Shader.PropertyToID("_ArrowDissolve");
        private static readonly int cutoutTexOffsetId = Shader.PropertyToID("_CutoutTexOffset");
        private static readonly int animSpawnedId = Shader.PropertyToID("_AnimationSpawned");

        private void InvalidateGameplayStateCache()
        {
            pausedObstacleCache.Invalidate();
            gameplayTransforms.Invalidate();
        }

        private void CacheTargetReferences()
        {
            hasContainer = container != null;
            isObstacleContainer = container is ObstacleContainer;
            isNoteContainer = container is NoteContainer;
            isChainContainer = container is ChainContainer;
            isGeometryContainer = container is GeometryContainer;
            cachedContainerTransform = hasContainer ? container.transform : null;
            cachedLocalTargetGameObject = LocalTarget != null ? LocalTarget.gameObject : null;
            localTargetActive = cachedLocalTargetGameObject != null && cachedLocalTargetGameObject.activeSelf;
            cachedClock = Context != null ? Context.Atsc : null;
            hasCachedClock = cachedClock != null;
        }

        public void ResetData()
        {
            InvalidateGameplayStateCache();
            lastNoodleAnimationLifetime = 0;
            hasLivePathBaseProvider = false;
            hasWorldTarget = false;
            CacheTargetReferences();
            AnimatedProperties.Clear();
            notePoseContributors?.Clear();
            properties = Array.Empty<IAnimateProperty>();

            TargetType = TargetTypes.None;
            // Pooled animators must discard their previous target before attachment.
            directEnvironmentTarget = false;
            directEnvironmentTargetIsV2 = false;
            directEnvironmentTargetIsTrackLaneRing = false;
            directEnvironmentTrackLaneRing = null;
            directEnvironmentRingPositionOffset = Vector3.zero;
            directEnvironmentBoxLight = null;
            directEnvironmentHasBoxLight = false;
            directEnvironmentTrackVersions = Array.Empty<int>();
            directEnvironmentSharedTrackBinding = null;
            directEnvironmentSpawnPosition = Vector3.zero;
            directEnvironmentSpawnRotation = Quaternion.identity;
            directEnvironmentSpawnLocalRotation = Quaternion.identity;
            directEnvironmentSpawnScale = Vector3.one;
            directEnvironmentParentAnimator = null;
            directEnvironmentOriginalParent = null;
            directEnvironmentOriginalLocalPosition = Vector3.zero;
            directEnvironmentOriginalLocalRotation = Quaternion.identity;
            directEnvironmentHasParentAnimator = false;
            trackParentTarget = false;
            controlledTrack = null;
            trackParentTargetIsV2 = false;
            trackParentPropertySource = null;
            trackParentLastUpdateVersion = -1;
            trackParentAncestor = null;
            trackParentHasAncestor = false;
            geometryWorldPositionProperty = null;
            geometryParentAnimator = null;
            geometryHasParentAnimator = false;
            geometryHasWorldPositionAnchor = false;
            geometryRotationAnchorReady = false;
            geometryAnchorUpdateVersion = -1;
            geometryTrackVersions = Array.Empty<int>();
            materialZeroAlpha = false;
            canRetainMaterialColor = false;
            canRetainGeometryPose = false;
            PullsTrackValues = false;
            materialCutout = 0f;
            materialTrackVersion = -1;
            materialBlockVersion = -1;
            hasAppliedGeometryPose = false;
            materialTrackData = null;
            materialPathColors = Array.Empty<AnimateProperty<Color>>();
            chainPathColors = Array.Empty<AnimateProperty<Color>>();

            OnDisable();
            tracks.Clear();
            gameplayParentTrack = null;

            if (AnimatedTrack)
            {
                if (container.transform.IsChildOf(AnimationTrack.transform))
                {
                    var track = TracksManager.GetTrackAtTime(
                        container.ObjectData?.SongBpmTime ?? 0,
                        container.ObjectData is BaseGrid grid ? grid.Rotation : 0);
                    track.AttachContainer(container);
                }

                TracksManager.Remove(AnimationTrack);
                AnimationTrack = null;
                AnimatedTrack = false;
            }

            LocalRotation.Reset();
            WorldRotation.Reset();
            notePathWorldRotation = null;
            OffsetPosition.Reset();
            LocalPosition.Reset();
            WorldPosition.Reset();
            Scale.Reset();
            Colors.Reset();
            if (container != null)
            {
                Colors.Default = container.MpbController.Mpb.GetColor(colorId);
            }
            else
            {
                Colors.Default = Color.white;
            }
            Opacity.Reset();
            OpacityArrow.Reset();
            Interactable.Reset();
            animatedColorApplied = false;
            colorRestorePending = false;
            disableNoteLook = false;
            hasDefinitePosition = false;
            hasLocalRotationPath = false;
            hasLivePosePaths = false;
            deferColorUntilBirth = false;

            time = null;
            AnimatedLife = false;
            ShouldRecycle = false;
            if (container is NoteContainer lookNote)
                lookNote.InvalidateNoteLook();

            if (LocalTarget != null)
            {
                LocalTarget.localEulerAngles = Vector3.zero;
                LocalTarget.localPosition = Vector3.zero;
                LocalTarget.localScale = Vector3.one;
            }

            if (container != null && !(container is GeometryContainer))
            {
                container.UpdateGridPosition();
                container.MpbController.Mpb.SetFloat(cutoutId, 0);
                container.MpbController.Mpb.SetVector(
                    cutoutTexOffsetId,
                    Random.onUnitSphere * 10f);
                container.MpbController.Mpb.SetFloat(animSpawnedId, 0);
                if (container is NoteContainer nc)
                {
                    nc.ArrowMpbController.Mpb.SetFloat(cutoutId, 0);
                    nc.ArrowMpbController.Mpb.SetFloat(arrowDissolveId, 1f);
                    nc.ArrowMpbController.Mpb.SetVector(
                        cutoutTexOffsetId,
                        Random.onUnitSphere * 10f);
                    nc.DirectionTarget.localPosition = Vector3.zero;
                }

                container.UpdateMaterials();
            }
        }

        // Disabled animators leave the update lists. Reattach them before the next frame or seek.
        private void OnEnable()
        {
            InvalidateGameplayStateCache();
            materialTrackVersion = -1;
            materialBlockVersion = -1;
            hasAppliedGeometryPose = false;
            if (Context == null || Context.Atsc == null) return;
            RegisterAnimationUpdates();

            var reattached = false;
            foreach (var track in tracks)
            {
                if (track != null && !track.Children.Contains(this))
                {
                    track.AddChild(this);
                    track.PushToChild(this);
                    reattached = true;
                }
            }

            // The target may have been reset while disabled without its source track changing.
            // Force the next update to reapply the held pose
            if (trackParentTarget)
                trackParentLastUpdateVersion = -1;

            if (reattached)
                OnTimeChanged();
        }

        private void OnDisable()
        {
            if (TracksManager != null)
            {
                TracksManager.ObjectAnimationUpdates.Unregister(this);
            }
            // Discard pending track values on disable so the next seek cannot combine them with stale contributions.
            if (trackParentTarget)
            {
                FlushPendingAnimations();
            }
            foreach (var track in tracks)
            {
                if (track != null)
                {
                    track.RemoveChild(this);
                }
            }
        }

        // Clear streamed values before a stopped seek pushes values for its new time.
        public void FlushPendingAnimations()
        {
            InvalidateGameplayStateCache();
            // A stopped seek can move before the first time override. Clear it before active tracks resample
            // so a future freeze does not keep the object's lifetime pinned while rewinding.
            time = null;
            FlushTransformAnimations();
            Colors.Flush();
            Opacity.Flush();
            OpacityArrow.Flush();
            Interactable.Flush();
            colorRestorePending |= animatedColorApplied;
        }

        internal void InvalidateGeometryAnchors()
        {
            materialTrackVersion = -1;
            materialBlockVersion = -1;
            hasAppliedGeometryPose = false;
            geometryAnchorUpdateVersion = -1;
            geometryRotationAnchorReady = false;
            if (trackParentTarget)
            {
                trackParentLastUpdateVersion = -1;
                controlledTrack.InvalidateChildGeometryAnchors();
            }
        }

        public void RefreshTrackAnimation()
        {
            if (container is NoteContainer note)
                note.InvalidateNoteLook();

            ApplyTrackAnimation();
        }

        private void ApplyTrackAnimation()
        {
            InvalidateGameplayStateCache();
            if (container is NoteContainer lookNote)
                lookNote.HasHitLookRotation = false;

            ResetNoteJumpRotation();

            // An edit can remove values already queued for LateUpdate. Rebuild all contributions before
            // restoring defaults, including other tracks and the object's own path animation.
            FlushPendingAnimations();
            if (TargetType == TargetTypes.GameplayObject)
                ApplyCurrentPose();
            InvalidateGeometryAnchors();
            foreach (var track in tracks)
                track.PushToChild(this);
            ApplyTrackTime(Context.Atsc.CurrentJsonTime);

            // Recycling clears the container, so there is no remaining pose to apply.
            if (!UpdateAnimationState())
                return;

            // Gameplay defaults were restored before sampling. Reading the new contributions here
            // and again in LateUpdate would consume animated scale and rotation twice.
            if (TargetType != TargetTypes.GameplayObject)
                ApplyCurrentPose();
            ApplyAnimation();
        }

        public void AttachToObject(BaseGrid obj)
        {
            ResetData();

            TargetType = TargetTypes.GameplayObject;
            // A pooled container can carry the parked-hidden visual target from the playback
            // preload lead. Start visible; UpdateAnimationState hides it again when needed.
            cachedLocalTargetGameObject.SetActive(true);
            localTargetActive = true;
            OffsetPosition.HoldUntilFlush = true;
            // A seek can run after Update, so Unity's following LateUpdate must retain its sampled pose.
            LocalRotation.HoldUntilFlush = true;
            WorldRotation.HoldUntilFlush = true;
            Scale.HoldUntilFlush = true;

            enabled = UIMode.AnimationMode && TracksManager != null;
            if (!enabled)
            {
                ApplyEditorObstacleColor(obj);
                return;
            }

            obj.RecomputeSpawnParameters();
            deferColorUntilBirth = container is ObstacleContainer or ArcContainer;
            RefreshColorBirthTime(obj);
            var noteLookKey = TracksManager.IsV2Map ? "_disableNoteLook" : "disableNoteLook";
            disableNoteLook = obj.CustomData?.HasKey(noteLookKey) == true
                && obj.CustomData[noteLookKey].AsBool;
            float duration;
            switch (container)
            {
                case ObstacleContainer obs:
                    duration = obs.ObstacleData.DurationSongBpmTime;
                    OffsetPosition.Preload(obs.ReadPosition() - new Vector3(0, 0, ObstacleContainer.AnimationZOffset));
                    // Multiply track scale by the obstacle's authored visual scale.
                    Scale.Preload(obs.ObstacleData.CustomVisualScale);
                    break;
                case ArcContainer arc:
                    duration = arc.ArcData.DurationSongBpmTime;
                    break;
                case ChainContainer chain:
                    duration = chain.ChainData.DurationSongBpmTime;
                    break;
                default:
                    duration = 0f;
                    break;
            }

            RequireAnimationTrack();
            WorldTarget = AnimationTrack.transform;
            hasWorldTarget = WorldTarget != null;

            if (obj.CustomLocalRotation is JSONNode rot) LocalRotation.Preload(Quaternion.Euler(rot.ReadVector3()));
            switch (obj.CustomWorldRotation)
            {
                case JSONArray wrot:
                    WorldRotation.Preload(Quaternion.Euler(wrot.ReadVector3()));
                    break;
                case JSONNumber yrot:
                    WorldRotation.Preload(Quaternion.Euler(0, yrot, 0));
                    break;
                default:
                    // Keep the cached spawn turn when Noodle composes path and track rotation offsets.
                    WorldRotation.Preload(Quaternion.Euler(AnimationTrack.RotationValue));
                    break;
            }

            timeBegin = obj.SpawnSongBpmTime;
            // Can't use DespawnSongBpmTime because obstacles jump out early
            timeEnd = obj.SongBpmTime + duration + obj.HalfJumpDuration;

            var preparation = TracksManager.PathAnimations.Prepare(obj, BeatSaberSongContainer.Instance.Map);
            foreach (var name in preparation.TrackDefinitions.Names) AddParent(name);
            // Noodle uses an object's curve instead of inherited paths for that property.
            // Bind local curves first so a missing named point still leaves track paths available.
            BindPreparedPathDefinitions(preparation.ObjectDefinitions);
            BindPreparedPathDefinitions(preparation.TrackDefinitions.Definitions, true);
            if (tracks.Count > 0)
                BindGameplayParentTrack();
            hasDefinitePosition = preparation.HasDefinitePosition;

            // AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
            if (hasDefinitePosition
                && (obj.CustomData["_disableNoteGravity"]?.AsBool
                    ?? obj.CustomData["disableNoteGravity"]?.AsBool ?? false))
            {
                Debug.LogError($"disableNoteGravity is bugged when combined with definitePosition, please remove it! {BeatmapLogContext.Describe(obj)}");
                var position = AnimationTrack.ObjectParentTransform.localPosition;
                position.y = (position.y * -0.1f) + 1;
                AnimationTrack.SetObjectParentLocalPosition(position);
            }

            var boundProperties = new List<IAnimateProperty>(AnimatedProperties.Count);
            var sliceColors = new List<AnimateProperty<Color>>();
            foreach (var prop in AnimatedProperties)
            {
                prop.Value.CompletePreparedOrder();
                hasLivePathBaseProvider |= prop.Value.HasBaseProvider;
                if (IsNote)
                    NotePoseContributor.AddTo(ref notePoseContributors, prop.Value);
                if (isChainContainer && IsColorProperty(prop.Key))
                    sliceColors.Add((AnimateProperty<Color>)prop.Value);

                else
                    boundProperties.Add(prop.Value);

            }
            properties = boundProperties.ToArray();
            chainPathColors = sliceColors.ToArray();

            ResetNoteJumpRotation();
            ApplyTrackTime(Context.Atsc.CurrentJsonTime);
            UpdateAnimation();

            RegisterAnimationUpdates();
        }

        private void ResetNoteJumpRotation()
        {
            if (container is not NoteContainer note)
                return;

            note.HasJumpRotation = true;
            // SetToStart leaves identity. A time track starting at the hit skips NoteJump's rotation window.
            var map = BeatSaberSongContainer.Instance.Map;
            var spawnTime = (float)map.SongBpmTimeToJsonTime(note.NoteData.SpawnSongBpmTime)
                .GetValueOrDefault(note.NoteData.JsonTime);
            if (TracksManager.TryGetTrackTime(TracksManager.PathAnimations.GetTrackNames(note.NoteData), spawnTime, out var lifetime)
                && lifetime >= 0f)
            {
                note.HasJumpRotation = lifetime < 0.5f;
            }
        }

        private void ApplyEditorObstacleColor(BaseGrid obj)
        {
            if (container is not ObstacleContainer obstacle || obj.CustomAnimation == null)
                return;

            var key = TracksManager.IsV2Map
                ? AnimationPropertyKeys.LegacyColorKey
                : AnimationPropertyKeys.ColorKey;
            if (!obj.CustomAnimation.HasKey(key))
                return;

            // Editing keeps walls on the grid, but their initial authored color must survive disabling motion.
            var parameters = new IPointDefinition.UntypedParams
            {
                Key = key,
                Points = obj.CustomAnimation[key],
                LogSource = obj,
                Overwrite = true,
                PreparedIndex = 0,
                PreparedLength = 1
            };
            AddPointDef<Color>(null, Colors.Add, colorParser, parameters, Color.white);
            if (!AnimatedProperties.TryGetValue(key, out var property))
                return;

            var colorProperty = (AnimateProperty<Color>)property;
            if (colorProperty.IsEmpty() || colorProperty.PointDefinitions[0].Points.Length == 0)
                return;

            obstacle.SetColor(colorProperty.PointDefinitions[0].Interpolate(0f));
        }

        internal void RefreshColorBirthTime(BaseGrid obj)
        {
            InvalidateGameplayStateCache();
            if (deferColorUntilBirth)
                colorBirthTime = TracksManager.GetColorBirthTime(obj);
        }

        // Event edits rebind affected objects without replacing their authored color with an animated color.
        public void RefreshPathAnimation()
        {
            if (TargetType == TargetTypes.Material)
            {
                var trackData = materialTrackData;
                var zeroAlpha = materialZeroAlpha;
                WriteAuthoredColor();
                container.UpdateMaterials();
                AttachToMaterial((GeometryContainer)container, trackData, zeroAlpha);
                return;
            }
            if (TargetType != TargetTypes.GameplayObject)
                return;

            WriteAuthoredColor();
            container.UpdateMaterials();
            AttachToObject((BaseGrid)container.ObjectData);
        }

        public void AttachToGeometry(BaseEnvironmentEnhancement eh)
        {
            // Use the loaded map's version to choose legacy position units.
            var v2 = BeatSaberSongContainer.Instance.Map.MajorVersion == 2;
            ResetData();

            TargetType = TargetTypes.Transform;
            // Keep multi-track geometry on the existing push order because quaternion composition depends on it.
            canRetainGeometryPose = eh.TrackNames.Count <= 1 && HasStandardMaterialWithoutLight((GeometryContainer)container);
            PullsTrackValues = canRetainGeometryPose;

            LocalTarget = AnimationThis.transform;
            WorldTarget = AnimationThis.transform;
            hasWorldTarget = WorldTarget != null;

            if (eh.Scale is Vector3 scale) Scale.Default = scale;
            if (eh.Position is Vector3 p) OffsetPosition.Default = (v2 ? BeatmapConstant.LaneSize : 1f) * p;
            if (eh.LocalPosition is Vector3 lp) OffsetPosition.Default = (v2 ? BeatmapConstant.LaneSize : 1f) * lp;
            if (eh.Rotation is Vector3 r) LocalRotation.Default = Quaternion.Euler(r.x, r.y, r.z);
            if (eh.LocalRotation is Vector3 lr) LocalRotation.Default = Quaternion.Euler(lr.x, lr.y, lr.z);

            if (eh.TrackNames.Count > 0)
            {
                foreach (var name in eh.TrackNames)
                    AddParent(name);

                container.transform.SetParent(tracks[0].Track.ObjectParentTransform, false);

                // Paradigm's held child positions must move with later parent animations, including
                // stopped seeks across the door cut and the boss streaks (ParadigmMapParityTest).
                var positionKey = v2
                    ? AnimationPropertyKeys.LegacyPositionKey
                    : AnimationPropertyKeys.PositionKey;
                if (tracks[0].AnimatedProperties.TryGetValue(positionKey, out var positionProperty))
                {
                    geometryWorldPositionProperty = positionProperty as AnimateProperty<Vector3>;
                }

                CaptureGeometryParent();
                geometryTrackVersions = new int[tracks.Count];
                for (var i = 0; i < geometryTrackVersions.Length; i++)
                    geometryTrackVersions[i] = -1;

            }

            RegisterAnimationUpdates();

            OnTimeChanged();
        }

        // Only supplied track properties overwrite an environment object's authored transform.
        public void AttachToEnvironmentObject(
            Transform target,
            string track,
            bool v2,
            ParametricBoxLight boxLight)
            => AttachToEnvironmentObject(target, new[] { track }, v2, boxLight);

        public void AttachToEnvironmentObject(
            Transform target,
            IReadOnlyList<string> trackNames,
            bool v2,
            ParametricBoxLight boxLight)
        {
            ResetData();

            TargetType = TargetTypes.Transform;
            LocalTarget = target;
            WorldTarget = target;
            hasWorldTarget = WorldTarget != null;
            directEnvironmentTarget = true;
            directEnvironmentTargetIsV2 = v2;
            // Reuse the enhancement's mesh reference to avoid searching during animation updates.
            directEnvironmentBoxLight = boxLight;
            directEnvironmentHasBoxLight = boxLight != null;

            // Cache the ring so position updates can preserve its wave displacement without component searches.
            directEnvironmentTrackLaneRing = target.GetComponent<TrackLaneRing>();
            directEnvironmentTargetIsTrackLaneRing = directEnvironmentTrackLaneRing != null;
            directEnvironmentRingPositionOffset = directEnvironmentTargetIsTrackLaneRing
                ? directEnvironmentTrackLaneRing.PositionOffset : Vector3.zero;

            // Save the post-enhancement pose for seeks before the first animation event.
            directEnvironmentSpawnPosition = target.position;
            directEnvironmentSpawnRotation = target.rotation;
            directEnvironmentSpawnScale = target.localScale;
            directEnvironmentOriginalParent = target.parent;
            directEnvironmentOriginalLocalPosition = target.localPosition;
            directEnvironmentOriginalLocalRotation = target.localRotation;

            foreach (var name in trackNames)
                AddParent(name);

            directEnvironmentTrackVersions = new int[tracks.Count];
            ResetDirectEnvironmentTrackVersions();
            // Physically parent enhanced objects only when their track has an AssignTrackParent ancestor.
            // Other tracks leave the environment's original hierarchy intact.
            var trackAnimator = tracks[^1];
            foreach (var source in tracks)
            {
                if (source.Parents.Count > 0)
                    trackAnimator = source;
            }
            if (trackAnimator.Parents.Count > 0)
            {
                LocalTarget.SetParent(
                    trackAnimator.Track.ObjectParentTransform,
                    trackAnimator.ParentWorldPositionStays);
            }

            CaptureDirectEnvironmentParent(trackAnimator.Parents.Count > 0 ? trackAnimator.Animator : null);
            // Rotation snapshots can be computed while the rendered parent is collapsed or at another beat.
            var pairRotation = target.GetComponent<LightPairRotationEffect>();
            if (pairRotation != null)
                pairRotation.BindPositionSampler(GetEnvironmentPositionZAt);

            RegisterAnimationUpdates();
        }

        // Apply track parenting to enhanced objects attached before the parenting event.
        public void ParentDirectTargetToTrack(Transform trackParent, bool worldPositionStays)
        {
            if (!directEnvironmentTarget)
                return;

            LocalTarget.SetParent(trackParent, worldPositionStays);
            CaptureDirectEnvironmentParent(trackParent.GetComponentInParent<ObjectAnimator>());
        }

        public void ClearDirectTrackParent()
        {
            if (!directEnvironmentTarget)
                return;

            LocalTarget.SetParent(directEnvironmentOriginalParent, false);
            RestoreDirectEnvironmentSpawnPose();
            CaptureDirectEnvironmentParent(null);
            ResetDirectEnvironmentTrackVersions();
        }

        private void CaptureGeometryParent()
        {
            geometryParentAnimator = tracks[0].Animator;
            geometryHasParentAnimator = geometryParentAnimator != null;
            geometryHasWorldPositionAnchor = geometryHasParentAnimator && geometryWorldPositionProperty != null;
        }

        private void BindGameplayParentTrack()
        {
            var parentTrack = tracks[0];
            // Native parenting only moves the object for assigned tracks, in track order at spawn.
            for (var i = tracks.Count - 1; i >= 0; i--)
            {
                if (tracks[i].Parents.Count == 0)
                    continue;

                parentTrack = tracks[i];
                break;
            }

            if (gameplayParentTrack == parentTrack)
                return;

            gameplayParentTrack = parentTrack;
            AnimationTrack.transform.SetParent(parentTrack.Track.ObjectParentTransform, false);
        }

        internal void RefreshTrackParentBinding()
        {
            if (trackParentTarget)
                BindPropertySource(trackParentPropertySource);
            else if (TargetType == TargetTypes.GameplayObject && tracks.Count > 1)
                BindGameplayParentTrack();
            else if (TargetType == TargetTypes.Transform && container is GeometryContainer && tracks.Count == 1)
                CaptureGeometryParent();

            InvalidateGeometryAnchors();
        }

        private void ResetDirectEnvironmentTrackVersions()
        {
            for (var i = 0; i < directEnvironmentTrackVersions.Length; i++)
                directEnvironmentTrackVersions[i] = -1;

        }

        private bool HaveDirectEnvironmentTracksChanged()
        {
            var changed = false;
            for (var i = 0; i < tracks.Count; i++)
            {
                var version = tracks[i].UpdateVersion;
                changed |= version != directEnvironmentTrackVersions[i];
                directEnvironmentTrackVersions[i] = version;
            }
            return changed;
        }

        internal void BindNativeEnvironmentParent(ObjectAnimator parent)
        {
            directEnvironmentSharedTrackBinding = null;
            if (parent == null || tracks.Count != 1 || parent.tracks.Count != 1
                || tracks[0] != parent.tracks[0] || directEnvironmentHasParentAnimator)
            {
                return;
            }
            // The sampled root must be static. Deeper tracked ancestors need a separate transform history.
            if (TracksManager.HasAnimatedEnvironmentAncestor(parent.LocalTarget))
            {
                return;
            }
            var marker = LocalTarget.GetComponent<ChromaIDMarker>();
            var parentMarker = parent.LocalTarget.GetComponent<ChromaIDMarker>();
            if (marker.NativeTransformInstanceId == 0 || parentMarker.NativeTransformInstanceId == 0
                || marker.NativeTransformInstanceId >= parentMarker.NativeTransformInstanceId)
            {
                return;
            }
            directEnvironmentSharedTrackBinding = new DirectEnvironmentSharedTrackBinding(
                tracks[0], directEnvironmentTargetIsV2, parent.directEnvironmentParentMatrix,
                parent.directEnvironmentSpawnLocalPosition, parent.directEnvironmentSpawnRotation,
                parent.directEnvironmentSpawnScale);
            ResetDirectEnvironmentTrackVersions();
        }

        internal bool HasEnvironmentTransformAnimation()
        {
            foreach (var source in tracks)
            {
                foreach (var key in TrackAnimator.TransformPropertyKeys)
                {
                    if (source.AnimatedProperties.ContainsKey(key))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void CaptureDirectEnvironmentParent(ObjectAnimator parentAnimator)
        {
            directEnvironmentParentAnimator = parentAnimator;
            directEnvironmentHasParentAnimator = parentAnimator != null;
            directEnvironmentParentMatrix = LocalTarget.parent != null
                ? LocalTarget.parent.localToWorldMatrix
                : Matrix4x4.identity;
            directEnvironmentSpawnLocalPosition = LocalTarget.localPosition;
            directEnvironmentSpawnLocalRotation = LocalTarget.localRotation;
        }

        // Sample sorted track properties without moving scene objects or changing the playhead.
        // Native laser resets read world Z at dispatch, rather than at snapshot construction.
        private float GetEnvironmentPositionZAt(float jsonTime)
        {
            var parent = directEnvironmentHasParentAnimator
                ? directEnvironmentParentAnimator.GetTrackParentMatrix(jsonTime)
                : directEnvironmentParentMatrix;
            var localKey = directEnvironmentTargetIsV2
                ? AnimationPropertyKeys.LegacyLocalPositionKey
                : AnimationPropertyKeys.LocalPositionKey;
            var worldKey = directEnvironmentTargetIsV2
                ? AnimationPropertyKeys.LegacyPositionKey
                : AnimationPropertyKeys.PositionKey;
            var units = directEnvironmentTargetIsV2 ? BeatmapConstant.LaneSize : 1f;
            var localPosition = Vector3.zero;
            var worldPosition = Vector3.zero;
            var hasLocalPosition = false;
            var hasWorldPosition = false;
            foreach (var source in tracks)
            {
                if (source.AnimatedProperties.TryGetValue(localKey, out var localProperty)
                    && jsonTime >= localProperty.StartTime)
                {
                    localPosition += ((AnimateProperty<Vector3>)localProperty)
                        .GetLerpedValue(jsonTime);
                    hasLocalPosition = true;
                }
                if (source.AnimatedProperties.TryGetValue(worldKey, out var worldProperty)
                    && jsonTime >= worldProperty.StartTime)
                {
                    worldPosition += ((AnimateProperty<Vector3>)worldProperty)
                        .GetLerpedValue(jsonTime);
                    hasWorldPosition = true;
                }
            }
            if (hasLocalPosition)
                return parent.MultiplyPoint3x4(localPosition * units).z;

            if (hasWorldPosition)
            {
                return worldPosition.z * units;
            }

            return parent.MultiplyPoint3x4(directEnvironmentSpawnLocalPosition).z;
        }

        internal void DestroyTrackBoundEnvironmentTarget()
        {
            if (!directEnvironmentTarget) return;
            enabled = false;
            if (LocalTarget == null) return;
            if (LocalTarget.parent == null || LocalTarget.parent.GetComponentInParent<Track>() == null) return;
            DestroyImmediate(LocalTarget.gameObject);
        }

        public void AttachToTrack(Track track, string name, bool isV2Map)
        {
            ResetData();

            TargetType = TargetTypes.Transform;

            trackParentTarget = true;
            controlledTrack = track.GetComponent<TrackAnimator>();
            trackParentTargetIsV2 = isV2Map;
            LocalTarget = track.ObjectParentTransform;
            WorldTarget = track.transform;
            hasWorldTarget = WorldTarget != null;
            trackParentSpawnPosition = WorldTarget.localPosition;
            trackParentSpawnRotation = WorldTarget.localRotation;
            trackParentSpawnScale = WorldTarget.localScale;

            RegisterAnimationUpdates();
        }

        // Reapply held world positions only when the property source changes, allowing ancestor motion to carry the child.
        public void BindPropertySource(TrackAnimator source)
        {
            trackParentPropertySource = source;
            trackParentLastUpdateVersion = -1;
            PullsTrackValues = trackParentTarget && source != null;
            trackParentAncestor = source.Animator;
            trackParentHasAncestor = trackParentAncestor != null;
            trackParentRootMatrix = WorldTarget.parent.localToWorldMatrix;
            trackParentRootRotation = WorldTarget.parent.rotation;
        }

        // Sample the parent pose without depending on Unity's update order or moving the playhead.
        private Matrix4x4 GetTrackParentSelfMatrix(float jsonTime)
        {
            var ancestor = trackParentHasAncestor
                ? trackParentAncestor.GetTrackParentMatrix(jsonTime)
                : trackParentRootMatrix;
            return ComposeTrackParentSelfMatrix(ancestor, SampleTrackParentWorldRotation(jsonTime));
        }

        private Quaternion SampleTrackParentWorldRotation(float jsonTime) => ReadTrackProperty(
            trackParentPropertySource, AnimationPropertyKeys.LegacyRotationKey, AnimationPropertyKeys.RotationKey,
            jsonTime, trackParentSpawnRotation);

        private Matrix4x4 ComposeTrackParentSelfMatrix(Matrix4x4 ancestor, Quaternion rotation) =>
            ancestor * Matrix4x4.TRS(trackParentSpawnPosition, rotation, trackParentSpawnScale);

        internal Matrix4x4 GetTrackParentMatrix(float jsonTime)
        {
            GetTrackParentPose(jsonTime, out var matrix, out _, sampleRotation: false);
            return matrix;
        }

        private Quaternion GetTrackParentRotation(float jsonTime)
        {
            GetTrackParentPose(jsonTime, out _, out var rotation, sampleMatrix: false);
            return rotation;
        }

        private void GetTrackParentPose(
            float jsonTime,
            out Matrix4x4 matrix,
            out Quaternion rotation,
            bool sampleMatrix = true,
            bool sampleRotation = true)
        {
            var ancestorMatrix = trackParentRootMatrix;
            var ancestorRotation = trackParentRootRotation;
            if (trackParentHasAncestor)
            {
                trackParentAncestor.GetTrackParentPose(
                    jsonTime, out ancestorMatrix, out ancestorRotation, sampleMatrix, sampleRotation);
            }

            var source = trackParentPropertySource;
            var worldRotation = SampleTrackParentWorldRotation(jsonTime);
            var localRotation = ReadTrackProperty(source,
                AnimationPropertyKeys.LegacyLocalRotationKey, AnimationPropertyKeys.LocalRotationKey,
                jsonTime, Quaternion.identity);
            // A zero or nonuniform scale cannot be decomposed back into the track's rotation reliably.
            rotation = sampleRotation ? ancestorRotation * worldRotation * localRotation : default;
            if (!sampleMatrix)
            {
                matrix = default;
                return;
            }

            var self = ComposeTrackParentSelfMatrix(ancestorMatrix, worldRotation);
            var scale = ReadTrackProperty(source,
                AnimationPropertyKeys.LegacyScaleKey, AnimationPropertyKeys.ScaleKey, jsonTime, Vector3.one);
            var offset = ReadTrackProperty(source,
                AnimationPropertyKeys.LegacyPositionKey, AnimationPropertyKeys.OffsetPositionKey, jsonTime, Vector3.zero)
                * BeatmapConstant.LaneSize;
            var position = offset;
            if (!trackParentTargetIsV2)
            {
                if (source.AnimatedProperties.TryGetValue(AnimationPropertyKeys.LocalPositionKey, out var localProperty)
                    && jsonTime >= localProperty.StartTime)
                {
                    position = ((AnimateProperty<Vector3>)localProperty)
                        .GetLerpedValue(jsonTime);
                }
                else if (source.AnimatedProperties.TryGetValue(AnimationPropertyKeys.PositionKey, out var worldProperty)
                    && jsonTime >= worldProperty.StartTime)
                {
                    var property = (AnimateProperty<Vector3>)worldProperty;
                    var world = property.GetLerpedValue(jsonTime);
                    var anchorTime = property.GetTransformAnchorTime(jsonTime);
                    var anchor = anchorTime == jsonTime
                        ? self
                        : GetTrackParentSelfMatrix(anchorTime);
                    position = anchor.inverse.MultiplyVector(world);
                }
            }

            matrix = self * Matrix4x4.TRS(position, localRotation, scale);
        }

        internal static T ReadTrackProperty<T>(
            TrackAnimator source, string legacyKey, string key, float time, T defaultValue) where T : struct
        {
            if (!source.AnimatedProperties.TryGetValue(key, out var property))
            {
                source.AnimatedProperties.TryGetValue(legacyKey, out property);
            }

            if (property is AnimateProperty<T> typed && time >= typed.StartTime)
            {
                return typed.GetLerpedValue(time);
            }

            return defaultValue;
        }

        // A changed rotation or scale also makes the native controller rewrite its held world position.
        private float GetGeometryTransformAnchorTime(float jsonTime)
        {
            var anchor = float.NegativeInfinity;
            foreach (var source in tracks)
            {
                anchor = Mathf.Max(anchor, source.GetTransformAnchorTime(jsonTime));
            }
            return anchor;
        }

        // Keep completed world positions relative to the parent's pose at the final write.
        private void ApplyGeometryWorldPosition(Vector3 position)
        {
            if (!geometryHasWorldPositionAnchor)
            {
                WorldTarget.position = position;
                return;
            }

            var jsonTime = Context.Atsc.CurrentJsonTime;
            var anchorTime = GetGeometryTransformAnchorTime(jsonTime);
            var changed = false;
            for (var i = 0; i < tracks.Count; i++)
            {
                var source = tracks[i];
                changed |= geometryTrackVersions[i] != source.UpdateVersion;
                geometryTrackVersions[i] = source.UpdateVersion;
            }
            if (anchorTime == jsonTime)
            {
                // Parent LateUpdate can run after this child, so project through its sampled pose even during an active write.
                LocalTarget.localPosition = geometryParentAnimator.GetTrackParentMatrix(anchorTime)
                    .inverse.MultiplyPoint3x4(position);
                geometryAnchorUpdateVersion = -1;
                return;
            }

            if (geometryAnchorUpdateVersion < 0 || changed || geometryAnchorTime != anchorTime)
            {
                geometryAnchoredLocalPosition = geometryParentAnimator.GetTrackParentMatrix(anchorTime)
                    .inverse.MultiplyPoint3x4(position);
                geometryAnchorUpdateVersion = 0;
                geometryAnchorTime = anchorTime;
            }

            LocalTarget.localPosition = geometryAnchoredLocalPosition;
        }

        public void AttachToMaterial(GeometryContainer con, string track, bool zeroAlpha = false)
            => AttachToMaterial(con, (JSONNode)new JSONString(track), zeroAlpha);

        public void AttachToMaterial(GeometryContainer con, JSONNode trackData, bool zeroAlpha = false)
        {
            ResetData();
            materialZeroAlpha = zeroAlpha;
            materialTrackData = trackData;

            TargetType = TargetTypes.Material;
            container = con;
            Colors.Default = con.MpbController.Mpb.GetColor(colorId);

            enabled = true;
            var preparation = TracksManager.PathAnimations.PrepareTracks(trackData, BeatSaberSongContainer.Instance.Map);

            foreach (var definition in preparation.Definitions)
            {
                if (!ObjectPathAnimationRegistry.IsColor(definition.PropertyName))
                    continue;

                var parameters = definition.Parameters;
                parameters.TimeBegin = 0f;
                parameters.TimeEnd = 1f;
                AddPointDef(parameters, definition.PropertyName, definition.Source);
            }
            var colors = new List<AnimateProperty<Color>>(AnimatedProperties.Count);
            foreach (var property in AnimatedProperties.Values)
            {
                property.CompletePreparedOrder();
                colors.Add((AnimateProperty<Color>)property);
            }
            materialPathColors = colors.ToArray();
            canRetainMaterialColor = materialPathColors.Length == 0 && HasStandardMaterialWithoutLight(con);
            PullsTrackValues = canRetainMaterialColor && preparation.Names.Length <= 1;
            foreach (var name in preparation.Names)
            {
                AddParent(name);
            }
            RegisterAnimationUpdates();
        }

        private static bool HasStandardMaterialWithoutLight(GeometryContainer geometry)
        {
            return (geometry.MaterialDefinition.Shader is null or "Standard")
                && geometry.EnvironmentEnhancement.Components?.HasKey("ILightWithId") != true;
        }

        public void AddParent(string name)
        {
            var track = TracksManager.GetAnimationTrack(name);
            track.AddChild(this);
            tracks.Add(track);
        }

        private float? time;
        private float timeBegin;
        private float timeEnd;

        public void UpdateAnimation() => UpdateAnimationState();

        private void ApplyTrackTime(float? jsonTime)
        {
            if (TargetType != TargetTypes.GameplayObject || tracks.Count == 0)
                return;

            var hasTrackTime = TracksManager.TryGetTrackTime(tracks, jsonTime, out var normalized);
            // A note can spawn after the track update. Keep its bind-time sample until a live value arrives.
            if (hasTrackTime || jsonTime.HasValue)
                SetLifeTime(hasTrackTime ? normalized : -1f);
        }

        private bool IsEligibleForPausedObstacleSkip() =>
            isObstacleContainer
            && TargetType == TargetTypes.GameplayObject
            && !ShouldRecycle
            && !hasLivePathBaseProvider
            && hasCachedClock
            && !cachedClock.IsPlaying
            && !BaseProviderManager.HasLiveTrackPoseInputs;

        private bool CanSkipSettledPausedObstacleFrame(float currentSongBpmTime, float time) =>
            pausedObstacleCache.IsSettled
            && IsEligibleForPausedObstacleSkip()
            && !colorRestorePending
            && pausedObstacleCache.Matches(time, currentSongBpmTime, GetTrackUpdateVersion());

        private void DiscardPendingObstacleContributions()
        {
            LocalRotation.DiscardPending();
            WorldRotation.DiscardPending();
            OffsetPosition.DiscardPending();
            LocalPosition.DiscardPending();
            WorldPosition.DiscardPending();
            Scale.DiscardPending();
            Colors.DiscardPending();
            Opacity.DiscardPending();
            Interactable.DiscardPending();
        }

        private bool UpdateAnimationState()
        {
            var currentSongBpmTime = hasCachedClock ? cachedClock.CurrentSongBpmTime : 0f;
            var time = this.time ?? currentSongBpmTime;
            if (CanSkipSettledPausedObstacleFrame(currentSongBpmTime, time))
            {
                pausedObstacleCache.SkippedUpdate = true;
                return true;
            }

            pausedObstacleCache.SkippedUpdate = false;

            if (hasContainer && container.ObjectData is BaseGrid obj)
            {
                // Track time can hold exactly one. Native fake notes finish there instead of waiting for a later frame.
                var fakeNoteFinished = isNoteContainer && obj.CustomFake && time >= timeEnd;
                var noodleAnimationLifetime = time > timeEnd || fakeNoteFinished ? -1 : 1;
                // Skipping unchanged lifetime writes avoids ~280k redundant _AnimationSpawned MPB calls/capture.
                if (!isChainContainer && noodleAnimationLifetime != lastNoodleAnimationLifetime)
                {
                    container.MpbController.Mpb.SetFloat(
                        animSpawnedId,
                        noodleAnimationLifetime);
                    if (isNoteContainer)
                    {
                        ((NoteContainer)container).ArrowMpbController.Mpb.SetFloat(
                            animSpawnedId,
                            noodleAnimationLifetime);
                    }

                    lastNoodleAnimationLifetime = noodleAnimationLifetime;
                }

                UpdateAnimatedLife(obj, time);
                if (ShouldRecycle)
                {
                    var despawnTime = WorldPosition.Count == 0 && !obj.CustomFake
                        ? obj.SongBpmTime
                        : timeEnd;
                    if (time > despawnTime || fakeNoteFinished)
                    {
                        BeatmapObjectContainerCollection
                            .GetCollectionForType(container.ObjectData.ObjectType)
                            .RecycleContainer(container.ObjectData);
                        AnimatedLife = false;
                        return false;
                    }
                }
            }

            var l = properties.Length;
            for (var i = 0; i < l; ++i)
            {
                var prop = properties[i];
                if (time >= prop.StartTime) prop.UpdateProperty(time);
            }

            foreach (var path in materialPathColors)
            {
                if (path.HasValueAt(time))
                    Colors.Add(path.GetPathValue(time, 0f));

            }

            if (AnimatedTrack)
            {
                var holdDefinite = WorldPosition.Count > 0
                    && (isNoteContainer || isObstacleContainer || timeBegin < time)
                    && time < timeEnd;
                // Skipping this throwaway write avoids redundant track evaluation before HoldDefinitePosition overwrites Z.
                if (!(isObstacleContainer && holdDefinite))
                    AnimationTrack.UpdateTime(time);
                // A container spawned into the playback preload lead parks at JUMP_FAR and would
                // render as distant scenery; native does not create it until the floor-slide
                // start, so keep the visual target hidden until then. An authored _time
                // animation resolves inside the object's lifetime, so it keeps its pose.
                var parkedBeyondVisibleWindow = AnimationTrack.ParkedBeyondVisibleWindow(time);
                if (localTargetActive == parkedBeyondVisibleWindow)
                {
                    localTargetActive = !parkedBeyondVisibleWindow;
                    cachedLocalTargetGameObject.SetActive(localTargetActive);
                }
                // Do not expose normal travel between Update and LateUpdate on definite-position objects.
                if (holdDefinite)
                    AnimationTrack.HoldDefinitePosition(time);
            }

            return true;
        }

        // A refreshed enhancement binds after the track's last update, so publish held values before rendering it.
        internal void RefreshEnvironmentAnimation()
        {
            foreach (var source in tracks)
                source.PushToChild(this);

            if (UpdateAnimationState())
                ApplyAnimation();
        }

        internal void ApplyAnimationFrame()
        {
            var currentSongBpmTime = hasCachedClock ? cachedClock.CurrentSongBpmTime : 0f;
            var time = this.time ?? currentSongBpmTime;
            if (CanSkipSettledPausedObstacleFrame(currentSongBpmTime, time))
            {
                pausedObstacleCache.SkippedUpdate = false;
                DiscardPendingObstacleContributions();
                return;
            }

            // ObjectAnimationUpdateLoop runs before TrackAnimationUpdateLoop. When a track changes after
            // this obstacle skipped Update, replay the object path before pushing track values so the
            // composition remains in path -> track order.
            if (pausedObstacleCache.SkippedUpdate)
            {
                pausedObstacleCache.SkippedUpdate = false;
                FlushPendingAnimations();
                ApplyTrackTime(null);
                if (!UpdateAnimationState())
                    return;
                for (var i = 0; i < tracks.Count; i++)
                    tracks[i].PushEvaluatedValuesToChild(this);
            }

            // Tracks have evaluated this frame. Keep their resolved time for the next object-path update.
            ApplyTrackTime(null);
            ApplyAnimation();
        }

        public void ApplyAnimation()
        {
            if (RetainUnchangedMaterialColor())
            {
                return;
            }
            if (RetainUnchangedGeometryPose())
            {
                return;
            }
            if (RetainUnchangedTrackParentPose())
                return;

            if (PullsTrackValues)
            {
                PullCurrentTrackValues();
                if (canRetainGeometryPose)
                {
                    geometryRequiresWorldWrite = (LocalPosition.Count == 0 && !geometryHasWorldPositionAnchor
                        && (WorldPosition.Count > 0 || OffsetPosition.Count > 0))
                        || (LocalRotation.Count == 0 && WorldRotation.Count > 0 && !geometryHasParentAnimator);
                }
            }
            // Only apply properties supplied by the track. Defaults would reset untouched transform fields.
            if (directEnvironmentTarget)
            {
                ApplyDirectEnvironmentTargets();
                return;
            }

            var time = this.time ?? (hasCachedClock ? cachedClock.CurrentSongBpmTime : 0);
            if (TargetType == TargetTypes.Material)
            {
                materialCutout = 1f - Opacity.Default;
                FlushTransformAnimations();
            }
            else
            {
                ApplyTransformAnimation(time);
                if (trackParentTarget && trackParentPropertySource != null)
                    trackParentLastUpdateVersion = trackParentPropertySource.UpdateVersion;
            }

            var hasChainPathColor = false;
            // Editor preloading can precede native wall and arc creation. Those hidden objects cannot retain earlier colors.
            if (deferColorUntilBirth && cachedClock.CurrentSongBpmTime < colorBirthTime)
            {
                Colors.Flush();
                colorRestorePending |= animatedColorApplied;
            }
            foreach (var path in chainPathColors)
                hasChainPathColor |= path.HasValueAt(time);

            if (container is ObjectContainer && (Colors.Count > 0 || hasChainPathColor
                || OpacityArrow.Count > 0 || Opacity.Count > 0 || colorRestorePending))
            {
                if (Colors.Count > 0 || hasChainPathColor)
                {
                    var color = Colors.Count > 0
                        ? Colors.Get()
                        : Color.white;
                    if (materialZeroAlpha)
                        color.a = 0f;
                    switch (container)
                    {
                        case ObstacleContainer obstacle:
                            obstacle.WriteColor(color);
                            break;
                        case ChainContainer chain:
                            ApplyChainPathColors(chain, color, time);
                            break;
                        case NoteContainer note:
                            note.WriteColor(color);
                            break;
                        default:
                            container.MpbController.Mpb.SetColor(colorId, color);
                            break;
                    }

                    animatedColorApplied = true;
                }
                else if (colorRestorePending)
                {
                    WriteAuthoredColor();
                    animatedColorApplied = false;
                }

                colorRestorePending = false;

                if (container is NoteContainer nc)
                {
                    var arrowDissolve = OpacityArrow.Get();
                    nc.ArrowMpbController.Mpb.SetFloat(cutoutId, 1f - arrowDissolve);
                    nc.ArrowMpbController.Mpb.SetFloat(arrowDissolveId, arrowDissolve);
                }

                var cutout = 1f - Opacity.Get();
                materialCutout = cutout;
                container.MpbController.Mpb.SetFloat(cutoutId, cutout);
                container.UpdateMaterials();
            }

            if (canRetainGeometryPose)
            {
                geometryBlockVersion = ((GeometryContainer)container).MaterialUpdateVersion;
            }
            if (canRetainMaterialColor)
            {
                materialBlockVersion = ((GeometryContainer)container).MaterialUpdateVersion;
            }

            if (UIMode.PreviewMode && !disableNoteLook && container is NoteContainer lookNote
                && lookNote.NoteData.Chains.Count == 0)
            {
                ApplyNoteLook(lookNote, time);
            }

            if (IsEligibleForPausedObstacleSkip())
                pausedObstacleCache.Record(time, cachedClock.CurrentSongBpmTime, GetTrackUpdateVersion());
            else if (isObstacleContainer)
                pausedObstacleCache.IsSettled = false;
        }

        // Standard geometry keeps its pose until a track changes. Rebuild its contributions together
        // so a changed property still combines with the track's other held values.
        private void PullCurrentTrackValues()
        {
            FlushPendingAnimations();
            if (trackParentTarget)
            {
                if (trackParentPropertySource != null)
                    trackParentPropertySource.PushEvaluatedValuesToChild(this);
                return;
            }

            foreach (var source in tracks)
            {
                source.PushEvaluatedValuesToChild(this);
            }
        }

        private void FlushTransformAnimations()
        {
            InvalidateGameplayStateCache();
            LocalRotation.Flush();
            WorldRotation.Flush();
            notePathWorldRotation = null;
            OffsetPosition.Flush();
            LocalPosition.Flush();
            WorldPosition.Flush();
            Scale.Flush();
        }

        private void ApplyTransformAnimation(float time)
        {
            var gameplayObjectTarget = TargetType == TargetTypes.GameplayObject
                && !isGeometryContainer
                && !trackParentTarget;
            if (isGeometryContainer)
                ApplyGeometryRotation(false);
            else if (LocalRotation.Count > 0)
            {
                var rot = LocalRotation.Get();
                // ApplyNoteLook starts from the animated pose, so unchanged note rotations must still be written.
                gameplayTransforms.WriteLocalRotation(
                    LocalTarget,
                    rot,
                    gameplayObjectTarget,
                    forceWrite: isNoteContainer);
            }

            // Choose the version-specific position source before writing transforms.
            if (trackParentTarget || (TargetType == TargetTypes.Transform && isGeometryContainer))
            {
                // Apply rotation first so it cannot move the world position written below.
                if (trackParentTarget && !trackParentTargetIsV2 && hasWorldTarget && WorldRotation.Count > 0)
                    WorldTarget.localRotation = WorldRotation.Get();
                ApplyTransformPosition(false);
            }
            else
            {
                var hasLocalPosition = LocalPosition.Count > 0;
                var localPosition = hasLocalPosition ? LocalPosition.Get() : Vector3.zero;
                var hasOffsetPosition = OffsetPosition.Count > 0;
                var offsetPosition = hasOffsetPosition ? OffsetPosition.Get() : Vector3.zero;
                if (hasLocalPosition || hasOffsetPosition)
                {
                    var pos = hasLocalPosition ? localPosition : offsetPosition;
                    gameplayTransforms.WriteLocalPosition(LocalTarget, pos, gameplayObjectTarget);
                }
            }

            if (Scale.Count > 0)
                gameplayTransforms.WriteLocalScale(LocalTarget, Scale.Get(), gameplayObjectTarget);

            // The v3 parent rotation was already consumed before writing its world position.
            if (hasWorldTarget && WorldRotation.Count > 0
                && !isGeometryContainer && (!trackParentTarget || trackParentTargetIsV2))
            {
                // Notes sample paths before tracks arrive. Noodle applies the path after the track and spawn turns.
                if (notePathWorldRotation is Quaternion pathRotation)
                {
                    WorldRotation.Add(pathRotation);
                    notePathWorldRotation = null;
                }

                gameplayTransforms.WriteWorldRotation(WorldTarget, WorldRotation.Get(), gameplayObjectTarget);
            }

            if (!trackParentTarget && !isGeometryContainer && WorldPosition.Count > 0)
            {
                if ((isNoteContainer || isObstacleContainer || timeBegin < time) && time < timeEnd)
                    AnimationTrack.HoldDefinitePosition(time);

                var wpos = WorldPosition.Get();
                if (hasContainer)
                {
                    gameplayTransforms.WriteContainerPosition(
                        cachedContainerTransform,
                        wpos,
                        gameplayObjectTarget);
                }
                else
                {
                    WorldTarget.localPosition = wpos;
                }
            }
        }

        private int GetTrackUpdateVersion()
        {
            var version = 0;
            for (var i = 0; i < tracks.Count; i++)
            {
                version += tracks[i].UpdateVersion;
            }
            return version;
        }

        private bool RetainUnchangedGeometryPose()
        {
            // Unanchored world positions and rotations must still counter motion of CM's track transform.
            if (canRetainGeometryPose && !geometryRequiresWorldWrite)
            {
                var version = GetTrackUpdateVersion();
                var geometry = (GeometryContainer)container;
                var unchanged = hasAppliedGeometryPose && geometryPoseTrackVersion == version
                    && geometryBlockVersion == geometry.MaterialUpdateVersion;
                geometryPoseTrackVersion = version;
                hasAppliedGeometryPose = true;
                if (unchanged)
                {
                    return true;
                }
            }
            return false;
        }

        private bool RetainUnchangedTrackParentPose()
        {
            if (!trackParentTarget || trackParentPropertySource == null)
                return false;

            return trackParentLastUpdateVersion == trackParentPropertySource.UpdateVersion;
        }

        private bool RetainUnchangedMaterialColor()
        {
            if (!canRetainMaterialColor)
            {
                return false;
            }
            var version = GetTrackUpdateVersion();
            var unchanged = materialTrackVersion == version;
            materialTrackVersion = version;
            if (!unchanged)
            {
                return false;
            }

            // These Standard materials have no light controller or material path replacing their color.
            var geometry = (GeometryContainer)container;
            if (materialBlockVersion != geometry.MaterialUpdateVersion)
            {
                var cutout = materialCutout;
                var mpb = container.MpbController.Mpb;
                // The geometry's transform track can also write dissolve into this block.
                if (mpb.GetFloat(cutoutId) != cutout)
                {
                    mpb.SetFloat(cutoutId, cutout);
                    container.UpdateMaterials();
                }
            }
            materialBlockVersion = geometry.MaterialUpdateVersion;
            if (!PullsTrackValues)
            {
                FlushPendingAnimations();
            }
            colorRestorePending = false;
            return true;
        }

        // Burst slices are native notes with their own cut times. Only color uses these clocks.
        private void ApplyChainPathColors(ChainContainer chain, Color globalColor, float beat)
        {
            chain.WriteColor(globalColor);
            var data = chain.ChainData;
            for (var i = 0; i < data.SliceCount - 1; i++)
            {
                var cutBeat = Mathf.Lerp(
                    data.SongBpmTime,
                    data.TailSongBpmTime,
                    (i + 1f) / (data.SliceCount - 1f));
                var normalized = Mathf.Clamp01(
                    (beat - (cutBeat - data.HalfJumpDuration))
                    / (data.HalfJumpDuration * 2f));
                var color = globalColor;
                foreach (var path in chainPathColors)
                {
                    if (path.HasValueAt(beat))
                        color *= path.GetPathValue(beat, normalized);

                }
                chain.SetNodeColor(i, color);
            }
        }

        private void ApplyNoteLook(NoteContainer note, float beat)
        {
            var data = note.NoteData;
            var clock = Context.Atsc;
            // Live providers read the current scene even when evaluating an earlier song time.
            var preserveHistory = hasLocalRotationPath && !time.HasValue
                && !hasLivePosePaths && !BaseProviderManager.HasLiveTrackPoseInputs;
            if (preserveHistory && note.SeekLookRevision != TracksManager.ObjectAnimationUpdates.NoteLookRevision)
            {
                note.InvalidateSeekLook();
                note.SeekLookRevision = TracksManager.ObjectAnimationUpdates.NoteLookRevision;
            }

            var normalTime = Mathf.Clamp01((beat - data.SpawnSongBpmTime) / (data.HalfJumpDuration * 2f));
            if (normalTime >= 0.5f)
            {
                if (!note.HasHitLookRotation)
                {
                    // Native never writes a facing rotation when track time starts beyond its pre-hit rotation window.
                    if (!note.HasJumpRotation)
                        note.HitLookLocalRotation = Quaternion.identity;
                    // These paths can hold notes for hundreds of beats, outside the short jump history reconstructed below.
                    else if (time.HasValue || hasDefinitePosition)
                    {
                        SampleNotePose(note, 0.5f, false, out var position, out var rotation, out var worldRotation, out _);
                        var jsonHit = (float)BeatSaberSongContainer.Instance.Map
                            .SongBpmTimeToJsonTime(data.SongBpmTime).GetValueOrDefault(data.JsonTime);
                        var head = TracksManager.CameraManager.PlayerCameraController.GetPlayerHeadPosition(jsonHit);
                        var look = CalculateNoteLook(rotation, worldRotation,
                            Track.GetNoteSpawnRotation(note, 0.5f - 0.000001f), head, position, 0.5f);
                        note.HitLookLocalRotation = Quaternion.Inverse(rotation) * look;
                    }
                    else
                    {
                        // NoteJump holds the final pre-hit local rotation while its parent keeps animating.
                        var seconds = TimeHelper.GetPreviousPreviewSeconds(clock.GetSecondsFromBeat(data.SongBpmTime));
                        var lastTime = (clock.GetBeatFromSeconds(seconds) - data.SpawnSongBpmTime)
                            / (data.HalfJumpDuration * 2f);
                        note.HitLookLocalRotation = preserveHistory
                            ? ReconstructNoteLook(note, lastTime)
                            : SampleNoteLookWindow(note, lastTime);
                    }
                    note.HasHitLookRotation = true;
                }
                note.DirectionTarget.localRotation = note.HitLookLocalRotation;
                return;
            }
            note.HasJumpRotation = true;
            note.HasHitLookRotation = false;
            if (preserveHistory)
            {
                note.DirectionTarget.localRotation = ReconstructNoteLook(note, normalTime);
                return;
            }
            if (!time.HasValue && normalTime > 0f && (hasDefinitePosition || normalTime >= NoteLookHistoryStart))
            {
                note.DirectionTarget.localRotation = SampleNoteLookWindow(note, normalTime);
                return;
            }

            var baseRotation = note.DirectionTarget.parent.rotation;
            var target = note.DirectionTarget.position;
            if (!time.HasValue && normalTime > 0f)
            {
                SampleNotePose(
                    note,
                    Mathf.Max(0f, normalTime - GetNoteLookStep(note, TimeHelper.GameplayRenderSampleInterval)),
                    false,
                    out var previousParentLocalPosition,
                    out _,
                    out _,
                    out _,
                    inParentSpace: true);
                target = WorldTarget.parent.TransformPoint(previousParentLocalPosition);
            }

            note.DirectionTarget.rotation = CalculateNoteLook(baseRotation, WorldTarget.rotation,
                Track.GetNoteSpawnRotation(note, normalTime),
                TracksManager.CameraManager.PlayerCameraController.GetPlayerHeadPosition(),
                target, normalTime);
        }

        private Quaternion ReconstructNoteLook(NoteContainer note, float end)
        {
            if (end <= 0f)
                return Quaternion.identity;

            if (note.SeekLookTime == end)
                return note.SeekLookRotation;

            var step = GetNoteLookStep(note, 1f / TimeHelper.PreviewCallbackRate);
            var targetFrame = Mathf.FloorToInt(end / step);
            var targetCheckpoint = targetFrame / NoteLookCheckpointInterval;
            var firstCheckpoint = note.NoteData.CustomFake && MinBoundedNoteLookJumpFrames * step <= 0.5f
                ? GetFirstNoteLookCheckpoint(end, step, targetFrame)
                : 0;
            var checkpoints = note.SeekLookCheckpoints ??= new List<Quaternion>(
                Mathf.Max(4, targetCheckpoint - firstCheckpoint + 1));
            var cachedFirst = note.FirstSeekLookCheckpoint;
            if (firstCheckpoint < cachedFirst || firstCheckpoint >= cachedFirst + checkpoints.Count)
            {
                cachedFirst = firstCheckpoint;
                note.FirstSeekLookCheckpoint = firstCheckpoint;
                note.LastNoteLookFrame = -1;
                checkpoints.Clear();
                checkpoints.Add(firstCheckpoint == 0
                    ? Quaternion.identity
                    : Track.GetNoteSpawnRotation(note, firstCheckpoint * NoteLookCheckpointInterval * step));
            }

            // A rewind can reuse the cache only if its seed is old enough for the new target.
            var checkpointIndex = Mathf.Min(targetCheckpoint - cachedFirst, checkpoints.Count - 1);
            var frame = (cachedFirst + checkpointIndex) * NoteLookCheckpointInterval;
            var local = checkpoints[checkpointIndex];
            var map = BeatSaberSongContainer.Instance.Map;
            var camera = TracksManager.CameraManager.PlayerCameraController;
            Vector3 previousParentLocalPosition;
            if (note.LastNoteLookFrame >= frame && note.LastNoteLookFrame <= targetFrame)
            {
                frame = note.LastNoteLookFrame;
                local = note.LastNoteLookFrameRotation;
                previousParentLocalPosition = note.LastNoteLookFrameParentLocalPosition;
            }
            else
            {
                SampleNotePose(
                    note,
                    frame * step,
                    false,
                    out previousParentLocalPosition,
                    out _,
                    out _,
                    out _,
                    inParentSpace: true);
            }
            for (frame++; frame <= targetFrame; frame++)
            {
                local = SampleNoteLookFrame(
                    note,
                    map,
                    camera,
                    frame * step,
                    previousParentLocalPosition,
                    local,
                    out previousParentLocalPosition);
                if (frame % NoteLookCheckpointInterval == 0
                    && frame / NoteLookCheckpointInterval - cachedFirst == checkpoints.Count)
                {
                    checkpoints.Add(local);
                }
            }

            // Fractional renders can read the last fixed pose, but only complete ticks advance it.
            note.LastNoteLookFrame = targetFrame;
            note.LastNoteLookFrameRotation = local;
            note.LastNoteLookFrameParentLocalPosition = previousParentLocalPosition;
            if (end > targetFrame * step + 0.000001f)
            {
                local = SampleNoteLookFrame(note, map, camera, end, previousParentLocalPosition, local, out _);
            }

            note.SeekLookTime = end;
            note.SeekLookRotation = local;
            return local;
        }

        private static int GetFirstNoteLookCheckpoint(float end, float step, int targetFrame)
        {
            // The previous pose contributes through the look blend, weighted by twice the jump progress.
            // Over n frames their product is approximately exp(-n * (1 - 2 * end) - step * n * n).
            // Solve for enough frames to reach exp(-NoteLookReplayDecay) before rounding to a checkpoint.
            var unblendedWeight = 1f - 2f * end;
            var replayFrames = Mathf.Max(MinNoteLookReplayFrames, Mathf.CeilToInt(2f * NoteLookReplayDecay
                / (unblendedWeight + Mathf.Sqrt(unblendedWeight * unblendedWeight + 4f * step * NoteLookReplayDecay))));
            return Mathf.Max(0, targetFrame - replayFrames) / NoteLookCheckpointInterval;
        }

        private Quaternion SampleNoteLookFrame(
            NoteContainer note,
            BaseDifficulty map,
            CameraController camera,
            float lifetime,
            Vector3 previousParentLocalPosition,
            Quaternion previousLocal,
            out Vector3 parentLocalPosition)
        {
            var data = note.NoteData;
            var beat = Mathf.LerpUnclamped(data.SpawnSongBpmTime, data.DespawnSongBpmTime, lifetime);
            var jsonTime = (float)map.SongBpmTimeToJsonTime(beat).GetValueOrDefault(beat);
            SampleNotePoseAtTime(
                note,
                lifetime,
                false,
                beat,
                jsonTime,
                out parentLocalPosition,
                out var rotation,
                out var world,
                out _,
                out var parent);
            // Native keeps the previous jump position in the current parent frame.
            var target = parent.MultiplyPoint3x4(previousParentLocalPosition);
            var look = CalculateNoteLook(
                rotation,
                world,
                Track.GetNoteSpawnRotation(note, lifetime),
                camera.GetPlayerHeadPosition(jsonTime),
                target,
                lifetime,
                rotation * previousLocal * Vector3.up);
            return Quaternion.Inverse(rotation) * look;
        }

        private float GetNoteLookStep(NoteContainer note, float sampleInterval) =>
            Context.Atsc.GetBeatFromSeconds(sampleInterval)
            / (note.NoteData.HalfJumpDuration * 2f);

        private Quaternion SampleNoteLookWindow(NoteContainer note, float end)
        {
            var map = BeatSaberSongContainer.Instance.Map;
            // A bounded replay starts mid-jump. Seed it with the authored turn so near-hit samples
            // retain the cut direction when the blend gives almost all its weight to the previous facing.
            var step = GetNoteLookStep(note, TimeHelper.GameplayRenderSampleInterval);
            var frameCount = Mathf.Clamp(Mathf.CeilToInt(end / step), 0, NoteLookHistoryFrames);
            var seedTime = Mathf.Max(0f, end - (frameCount + 1) * step);
            var local = Track.GetNoteSpawnRotation(note, seedTime);
            var camera = TracksManager.CameraManager.PlayerCameraController;
            SampleNotePose(
                note,
                seedTime,
                false,
                out var previousParentLocalPosition,
                out _,
                out _,
                out _,
                inParentSpace: true);
            for (var i = frameCount; i >= 0; i--)
            {
                var sampleTime = Mathf.Max(0f, end - i * step);
                local = SampleNoteLookFrame(
                    note,
                    map,
                    camera,
                    sampleTime,
                    previousParentLocalPosition,
                    local,
                    out previousParentLocalPosition);
            }

            return local;
        }

        private static Quaternion CalculateNoteLook(
            Quaternion baseRotation,
            Quaternion worldRotation,
            Quaternion spawnRotation,
            Vector3 headPos,
            Vector3 target,
            float normalTime) => CalculateNoteLook(baseRotation, worldRotation, spawnRotation, headPos,
                target, normalTime, baseRotation * spawnRotation * Vector3.up);

        private static Quaternion CalculateNoteLook(
            Quaternion baseRotation,
            Quaternion worldRotation,
            Quaternion spawnRotation,
            Vector3 headPos,
            Vector3 target,
            float normalTime,
            Vector3 up)
        {
            var authoredRotation = baseRotation * spawnRotation;
            var inverseWorldRotation = Quaternion.Inverse(worldRotation);
            var headHeight = (inverseWorldRotation * headPos).y;
            var targetHeight = (inverseWorldRotation * target).y;
            headPos += worldRotation * Vector3.up * (Mathf.Lerp(headHeight, targetHeight, 0.8f) - headHeight);
            var direction = target - headPos;
            if (direction.sqrMagnitude < 0.0001f)
                return authoredRotation;

            // Noodle rotates the head ray through the authored base pose. Spawn progress remains independent of travel.
            var lookDirection = baseRotation * (inverseWorldRotation * direction.normalized);
            var look = Quaternion.LookRotation(lookDirection, up);
            return Quaternion.Lerp(authoredRotation, look, normalTime * 2f);
        }

        private void WriteAuthoredColor()
        {
            var scheme = Context != null ? Context.ColorScheme : null;
            switch (container)
            {
                case NoteContainer note:
                {
                    var data = note.NoteData;
                    if (data == null)
                        break;

                    if (data.CustomColor is Color customColor)
                    {
                        note.WriteColor(customColor);
                    }
                    else if (scheme != null
                        && (data.Type == (int)NoteType.Red || data.Type == (int)NoteType.Blue))
                    {
                        note.WriteColor(data.Type == (int)NoteType.Red
                            ? scheme.LeftNoteColor
                            : scheme.RightNoteColor);
                    }
                    else
                    {
                        note.WriteColor(null);
                    }

                    break;
                }
                case ChainContainer chain:
                {
                    var data = chain.ChainData;
                    if (data == null)
                        break;

                    if (data.CustomColor is Color customColor)
                    {
                        chain.WriteColor(customColor);
                    }
                    else if (scheme != null
                        && (data.Color == (int)NoteColor.Red || data.Color == (int)NoteColor.Blue))
                    {
                        chain.WriteColor(data.Color == (int)NoteColor.Red
                            ? scheme.LeftNoteColor
                            : scheme.RightNoteColor);
                    }

                    break;
                }
                case ArcContainer arc:
                    arc.WriteColor(arc.ArcData.CustomColor
                        ?? (arc.ArcData.Color == (int)NoteColor.Red ? scheme.LeftNoteColor : scheme.RightNoteColor));
                    break;
                case ObstacleContainer obstacle:
                    obstacle.WriteColor(obstacle.ObstacleData.CustomColor ?? Colors.Default);
                    break;
                case GeometryContainer geometry:
                    geometry.MpbController.Mpb.SetColor(colorId, Colors.Default);
                    break;
            }
        }

        private void ApplyDirectEnvironmentTargets()
        {
            var positionChanged = false;
            var scaleChanged = false;

            var hasLocalRotation = LocalRotation.Count > 0;
            var localRotation = hasLocalRotation ? LocalRotation.Get() : Quaternion.identity;

            var hasLocalPosition = LocalPosition.Count > 0;
            var localPosition = hasLocalPosition ? LocalPosition.Get() : Vector3.zero;
            var hasWorldPosition = WorldPosition.Count > 0;
            var worldPosition = hasWorldPosition ? WorldPosition.Get() : Vector3.zero;
            var hasOffsetPosition = OffsetPosition.Count > 0;
            var offsetPosition = hasOffsetPosition ? OffsetPosition.Get() : Vector3.zero;
            var hasScale = Scale.Count > 0;
            var scale = hasScale ? Scale.Get() : Vector3.one;
            var hasWorldRotation = WorldRotation.Count > 0;
            var worldRotation = hasWorldRotation ? WorldRotation.Get() : Quaternion.identity;

            if (!HaveDirectEnvironmentTracksChanged())
                return;

            if (hasLocalRotation)
                LocalTarget.localRotation = localRotation;

            if (hasLocalPosition || hasWorldPosition || hasOffsetPosition)
            {
                var selectedPosition = hasLocalPosition
                    ? localPosition
                    : hasWorldPosition
                        ? worldPosition
                        : offsetPosition;
                ApplyDirectEnvironmentPosition(
                    selectedPosition,
                    !hasLocalPosition && (hasWorldPosition || directEnvironmentTargetIsV2));
                positionChanged = true;
            }

            if (hasScale)
            {
                LocalTarget.localScale = scale;
                scaleChanged = true;
            }

            if (hasWorldRotation && !hasLocalRotation)
            {
                if (directEnvironmentSharedTrackBinding != null
                    && directEnvironmentSharedTrackBinding.TryGetLocalRotation(
                        Context.Atsc.CurrentJsonTime, worldRotation, out var anchoredLocalRotation))
                {
                    LocalTarget.localRotation = anchoredLocalRotation;
                }
                else
                {
                    WorldTarget.rotation = worldRotation;
                }
            }

            // Update only animated mesh overrides; untouched fields stay under the light controller's control.
            if (directEnvironmentHasBoxLight)
            {
                if (positionChanged)
                    directEnvironmentBoxLight.CaptureAuthoredPosition();

                if (scaleChanged)
                    directEnvironmentBoxLight.CaptureAuthoredScale();
            }
        }

        // Heck chooses localRotation over rotation for a transform target. Sharing the two aggregators
        // multiplied noncommuting quaternions in dictionary order, which changed after deleting and undoing events.
        private void ApplyGeometryRotation(bool restoreDefault)
        {
            var hasLocal = LocalRotation.Count > 0;
            var hasWorld = WorldRotation.Count > 0;
            var local = LocalRotation.Get();
            var world = WorldRotation.Get();
            if (hasLocal || (restoreDefault && !hasWorld))
            {
                LocalTarget.localRotation = local;
                geometryRotationAnchorReady = false;
            }
            else if (hasWorld)
            {
                if (!geometryHasParentAnimator)
                {
                    WorldTarget.rotation = world;
                    return;
                }
                var jsonTime = Context.Atsc.CurrentJsonTime;
                var anchorTime = GetGeometryTransformAnchorTime(jsonTime);
                if (anchorTime == jsonTime)
                {
                    LocalTarget.localRotation = Quaternion.Inverse(geometryParentAnimator.GetTrackParentRotation(anchorTime)) * world;
                    geometryRotationAnchorReady = false;
                    return;
                }
                // A held world rotation must inherit later parent rotation, just as its held world position does.
                if (!geometryRotationAnchorReady || geometryRotationAnchorTime != anchorTime || geometryAnchorWorldRotation != world)
                {
                    geometryAnchoredLocalRotation = Quaternion.Inverse(geometryParentAnimator.GetTrackParentRotation(anchorTime)) * world;
                    geometryRotationAnchorTime = anchorTime;
                    geometryAnchorWorldRotation = world;
                    geometryRotationAnchorReady = true;
                }
                LocalTarget.localRotation = geometryAnchoredLocalRotation;
            }
        }

        public void RestoreRemovedTrackProperty(string key)
        {
            InvalidateGameplayStateCache();
            if (key is AnimationPropertyKeys.LegacyTimeKey or AnimationPropertyKeys.TimeKey)
                SetLifeTime(-1);

            if ((key is AnimationPropertyKeys.LegacyDissolveKey or AnimationPropertyKeys.DissolveKey) && container != null)
            {
                Opacity.Flush();
                container.MpbController.Mpb.SetFloat(cutoutId, 1f - Opacity.Get());
                container.UpdateMaterials();
            }

            if (!directEnvironmentTarget)
                return;

            // Other properties can remain animated when one is deleted, so a whole-pose scrub reset is insufficient.
            switch (key)
            {
                case AnimationPropertyKeys.LegacyScaleKey:
                case AnimationPropertyKeys.ScaleKey:
                    LocalTarget.localScale = directEnvironmentSpawnScale;
                    if (directEnvironmentHasBoxLight)
                        directEnvironmentBoxLight.CaptureAuthoredScale();

                    break;
                case AnimationPropertyKeys.LegacyPositionKey:
                case AnimationPropertyKeys.PositionKey:
                case AnimationPropertyKeys.LegacyLocalPositionKey:
                case AnimationPropertyKeys.LocalPositionKey:
                    ApplyDirectEnvironmentPosition(directEnvironmentSpawnLocalPosition, false);
                    if (directEnvironmentHasBoxLight)
                        directEnvironmentBoxLight.CaptureAuthoredPosition();

                    break;
                case AnimationPropertyKeys.LegacyRotationKey:
                case AnimationPropertyKeys.RotationKey:
                case AnimationPropertyKeys.LegacyLocalRotationKey:
                case AnimationPropertyKeys.LocalRotationKey:
                    // The enhancement's local pose follows its current parent, including a rotating square frame.
                    LocalTarget.localRotation = directEnvironmentSpawnLocalRotation;
                    break;
            }
        }

        private void ApplyTransformPosition(bool includeSpawnDefault)
        {
            var hasLocalPosition = LocalPosition.Count > 0;
            var localPosition = hasLocalPosition ? LocalPosition.Get() : Vector3.zero;
            var hasWorldPosition = WorldPosition.Count > 0;
            var worldPosition = hasWorldPosition ? WorldPosition.Get() : Vector3.zero;
            var hasOffsetPosition = OffsetPosition.Count > 0;
            var offsetPosition = hasOffsetPosition || includeSpawnDefault
                ? OffsetPosition.Get()
                : Vector3.zero;

            if (trackParentTargetIsV2)
            {
                if (hasOffsetPosition || includeSpawnDefault)
                    LocalTarget.localPosition = offsetPosition;
                return;
            }

            if (hasLocalPosition)
                LocalTarget.localPosition = localPosition;
            else if (hasWorldPosition)
            {
                if (trackParentTarget)
                {
                    var source = trackParentPropertySource;
                    if (source == null)
                        LocalTarget.position = worldPosition + WorldTarget.position;
                    else if (source.UpdateVersion != trackParentLastUpdateVersion)
                    {
                        // Completed positions keep the parent's pose at their final write. Using the current pose
                        // when preview reactivates a track shifts Censored's text after a saved-cursor restore.
                        var property = (AnimateProperty<Vector3>)source.AnimatedProperties[AnimationPropertyKeys.PositionKey];
                        var anchorTime = property.GetTransformAnchorTime(Context.Atsc.CurrentJsonTime);
                        LocalTarget.localPosition = GetTrackParentSelfMatrix(anchorTime)
                            .inverse.MultiplyVector(worldPosition);
                        trackParentLastUpdateVersion = source.UpdateVersion;
                    }
                }
                else
                {
                    ApplyGeometryWorldPosition(worldPosition);
                }
            }
            else if (hasOffsetPosition)
            {
                if (trackParentTarget)
                    LocalTarget.localPosition = offsetPosition;
                else
                {
                    ApplyGeometryWorldPosition(offsetPosition);
                }
            }
            else if (includeSpawnDefault)
                LocalTarget.localPosition = offsetPosition;
        }

        // Restore the local pose because the original parent can animate while this target is reparented.
        // Rings retain their wave displacement, and box lights recapture the pose before refreshing.
        private void RestoreDirectEnvironmentSpawnPose()
        {
            if (directEnvironmentTargetIsTrackLaneRing && directEnvironmentTrackLaneRing != null)
            {
                // The transform already includes the ring's wave displacement, which is separate from its base offset.
                directEnvironmentTrackLaneRing.RebasePositionOffset(directEnvironmentRingPositionOffset);
                LocalTarget.localRotation = directEnvironmentOriginalLocalRotation;
                LocalTarget.localScale = directEnvironmentSpawnScale;
                if (directEnvironmentHasBoxLight)
                    directEnvironmentBoxLight.RecaptureAuthoredTransform();
                return;
            }

            LocalTarget.SetLocalPositionAndRotation(
                directEnvironmentOriginalLocalPosition,
                directEnvironmentOriginalLocalRotation);
            LocalTarget.localScale = directEnvironmentSpawnScale;
            if (directEnvironmentHasBoxLight)
                directEnvironmentBoxLight.RecaptureAuthoredTransform();
        }

        // Rebase animated ring positions while retaining each segment's wave displacement.
        // Setting position directly would collapse the segments onto the same point.
        private void ApplyDirectEnvironmentPosition(Vector3 position, bool worldSpace)
        {
            if (directEnvironmentTargetIsTrackLaneRing)
            {
                var localPosition = worldSpace && LocalTarget.parent != null
                    ? LocalTarget.parent.InverseTransformPoint(position)
                    : position;
                directEnvironmentTrackLaneRing.RebasePositionOffset(localPosition);
                return;
            }

            if (worldSpace)
            {
                // A native child updated before its parent keeps the local position written at an instant cut.
                if (directEnvironmentSharedTrackBinding != null
                    && directEnvironmentSharedTrackBinding.TryGetLocalPosition(
                        Context.Atsc.CurrentJsonTime, position, out var localPosition))
                {
                    LocalTarget.localPosition = localPosition;
                }
                else
                {
                    LocalTarget.position = position;
                }
            }
            else
            {
                LocalTarget.localPosition = position;
            }
        }

        public void SetLifeTime(float normalTime)
        {
            InvalidateGameplayStateCache();
            time = normalTime < 0
                ? null
                : Mathf.LerpUnclamped(timeBegin, timeEnd, normalTime);
        }

        private void UpdateAnimatedLife(BaseGrid obj, float animationTime)

        {

            AnimatedLife =

                (time != null && time < obj.SongBpmTime)

                || WorldPosition.Count > 0

                || (obj.CustomFake && animationTime < timeEnd);

        }



        // Birth sampling must not move the playhead or rewrite live tracks during a seek.

        internal void GetNoteSpawnPose(

            NoteContainer note,

            out Vector3 position,

            out Quaternion rotation,

            out Color color)

        {

            SampleNotePose(note, 0f, true, out position, out rotation, out _, out color);

        }



        private void SampleNotePose(

            NoteContainer note,

            float lifetime,
            bool sampleSpawn,
            out Vector3 position,

            out Quaternion rotation,

            out Quaternion worldRotation,

            out Color color,

            bool inParentSpace = false)

        {

            var data = note.NoteData;

            var sampleBeat = Mathf.LerpUnclamped(data.SpawnSongBpmTime, data.DespawnSongBpmTime, lifetime);

            var jsonSample = (float)BeatSaberSongContainer.Instance.Map.SongBpmTimeToJsonTime(sampleBeat)

                .GetValueOrDefault(sampleBeat);
            SampleNotePoseAtTime(
                note,
                lifetime,
                sampleSpawn,
                sampleBeat,
                jsonSample,
                out var parentSpacePosition,
                out rotation,
                out worldRotation,
                out color,
                out var parent);
            position = inParentSpace
                ? parentSpacePosition
                : parent.MultiplyPoint3x4(parentSpacePosition);
        }

        private void SampleNotePoseAtTime(
            NoteContainer note,
            float lifetime,
            bool sampleSpawn,
            float sampleBeat,
            float jsonSample,
            out Vector3 parentSpacePosition,
            out Quaternion rotation,
            out Quaternion worldRotation,
            out Color color,
            out Matrix4x4 parent)
        {
            var data = note.NoteData;
            var values = new SpawnPoseValues

            {

                Rotation = AnimatedTrack ? WorldRotation.BaseValue : Quaternion.Euler(note.AssignedTrack.RotationValue),

                LocalRotation = AnimatedTrack ? LocalRotation.BaseValue : Quaternion.identity,
                Color = sampleSpawn && data.Type == (int)NoteType.Bomb
                    ? data.CustomColor ?? new Color(0.1f, 0.1f, 0.1f)

                    : Colors.Default

            };

            parent = Matrix4x4.identity;

            var parentRotation = Quaternion.identity;

            if (AnimatedTrack)

            {

                var pathTime = sampleBeat;
                if (sampleSpawn
                    && TracksManager.TryGetTrackTime(TracksManager.PathAnimations.GetTrackNames(data), jsonSample, out var lifetimeAtSpawn)
                    && lifetimeAtSpawn >= 0f)
                {
                    pathTime = Mathf.LerpUnclamped(timeBegin, timeEnd, lifetimeAtSpawn);
                }

                foreach (var source in tracks)
                {
                    foreach (var contributor in source.NotePoseContributors)
                        values.Add(contributor, jsonSample, sampleSpawn);
                }

                if (notePoseContributors != null)
                {
                    foreach (var contributor in notePoseContributors)
                        values.Add(contributor, pathTime, sampleSpawn);
                }



                if (tracks.Count > 0)

                {

                    var source = gameplayParentTrack;
                    if (source.Animator != null)
                    {
                        source.Animator.GetTrackParentPose(jsonSample, out parent, out parentRotation);
                    }
                    else
                    {
                        var parentTransform = source.Track.ObjectParentTransform;
                        parent = parentTransform.localToWorldMatrix;
                        parentRotation = parentTransform.rotation;
                    }

                }

            }

            var jump = Track.GetNoteJumpPosition(note, lifetime);

            var start = new Vector3(Track.GetNoteJumpHorizontalPosition(note, lifetime), jump.x, jump.y);

            if (values.HasDefinitePosition)

            {
                var lanePosition = data.GetPosition();
                start = new Vector3(

                    lanePosition.x,

                    lanePosition.y + BeatmapConstant.YOffset + BeatmapConstant.PlayerYOffset,

                    0f);

                start += values.DefinitePosition;

            }

            parentSpacePosition = values.Rotation * (start + values.Offset);

            worldRotation = parentRotation * values.Rotation;

            rotation = worldRotation * values.LocalRotation;

            color = values.Color;

        }



        internal readonly struct NotePoseContributor
        {
            internal readonly IAnimateProperty Property;
            internal readonly NotePoseChannel Channel;

            private NotePoseContributor(IAnimateProperty property, NotePoseChannel channel)
            {
                Property = property;
                Channel = channel;
            }

            internal static void AddTo(ref List<NotePoseContributor> contributors, IAnimateProperty property)
            {
                var channel = property switch
                {
                    AnimateProperty<Vector3> vector => vector.PoseChannel,
                    AnimateProperty<Quaternion> rotation => rotation.PoseChannel,
                    AnimateProperty<Color> color => color.PoseChannel,
                    _ => NotePoseChannel.None
                };
                if (channel != NotePoseChannel.None)
                    (contributors ??= new List<NotePoseContributor>()).Add(new NotePoseContributor(property, channel));
            }
        }

        private struct SpawnPoseValues

        {

            public Vector3 Offset;

            public Vector3 DefinitePosition;

            public bool HasDefinitePosition;

            public Quaternion Rotation;

            public Quaternion LocalRotation;

            public Color Color;

            public void Add(NotePoseContributor contributor, float time, bool sampleColor)
            {
                var property = contributor.Property;
                switch (contributor.Channel)
                {
                    case NotePoseChannel.Offset when TrySample<Vector3>(property, time, out var offset):
                        Offset += offset * BeatmapConstant.LaneSize;
                        break;
                    case NotePoseChannel.DefinitePosition when TrySample<Vector3>(property, time, out var definitePosition):
                        DefinitePosition += definitePosition * BeatmapConstant.LaneSize;
                        HasDefinitePosition = true;
                        break;
                    case NotePoseChannel.WorldRotation when TrySample<Quaternion>(property, time, out var worldRotation):
                        Rotation *= worldRotation;
                        break;
                    case NotePoseChannel.LocalRotation when TrySample<Quaternion>(property, time, out var localRotation):
                        LocalRotation *= localRotation;
                        break;
                    case NotePoseChannel.Color when sampleColor && TrySample<Color>(property, time, out var color):
                        Color *= color;
                        break;
                }
            }

            private static bool TrySample<T>(IAnimateProperty property, float time, out T value) where T : struct
            {
                var typed = (AnimateProperty<T>)property;
                if (time >= typed.StartTime && typed.HasValueAt(time))
                {
                    value = typed.GetLerpedValue(time);
                    return true;
                }

                value = default;
                return false;
            }
        }

        private void OnTimeChanged()
        {
            if (Context.Atsc.IsPlaying) return;

            // A seek can recreate a frozen wall immediately before resume. Update its lifetime before the next despawn check.

            if (container != null && container.ObjectData is BaseGrid obj)

            {

                UpdateAnimatedLife(obj, time ?? Context.Atsc.CurrentSongBpmTime);

            }



            ApplyStoppedSeek();

        }



        internal void ApplyStoppedSeek()

        {

            if (TargetType == TargetTypes.GameplayObject)

            {
                ApplyTrackAnimation();
                return;

            }


            ApplyCurrentPose();
        }

        private void ApplyCurrentPose()
        {
            InvalidateGameplayStateCache();
            hasAppliedGeometryPose = false;
            if (PullsTrackValues && TargetType != TargetTypes.Material)
            {
                PullCurrentTrackValues();
            }
            // Material color and dissolve reach the renderer in ApplyAnimation.
            // The empty material target needs no transform reset during a seek.
            if (TargetType == TargetTypes.Material)
            {
                return;
            }

            if (directEnvironmentTarget)
            {
                ApplyDirectEnvironmentTargets();
                return;
            }

            if (container is GeometryContainer)
                ApplyGeometryRotation(true);
            else
                LocalTarget.localRotation = LocalRotation.Get();

            if (trackParentTarget || (TargetType == TargetTypes.Transform && container is GeometryContainer))
            {
                // Keep stopped-seek ordering consistent with LateUpdate: rotation before world position.
                if (trackParentTarget && !trackParentTargetIsV2 && WorldTarget is Transform)
                    WorldTarget.localRotation = WorldRotation.Get();
                ApplyTransformPosition(true);
            }
            else
            {
                var offsetPosition = OffsetPosition.Get();
                LocalTarget.localPosition = LocalPosition.Count > 0
                    ? LocalPosition.Get()
                    : offsetPosition;
            }

            LocalTarget.localScale = Scale.Get();

            if (TargetType == TargetTypes.Transform && container == null && !trackParentTarget
                && WorldPosition.Count > 0)
            {
                WorldTarget.localPosition = WorldPosition.Get();
            }

            if (WorldTarget is Transform)
            {
                // The V3 parent rotation was consumed before the position write.
                if (!(container is GeometryContainer) && (!trackParentTarget || trackParentTargetIsV2))
                    WorldTarget.localRotation = WorldRotation.Get();
            }

            if (trackParentTarget && trackParentPropertySource != null)
                trackParentLastUpdateVersion = trackParentPropertySource.UpdateVersion;
        }

        private void RequireAnimationTrack()
        {
            if (AnimationTrack == null)
            {
                AnimationTrack = TracksManager.CreateIndividualTrack(container.ObjectData as BaseGrid);
                AnimationTrack.AttachContainer(container);
                AnimationTrack.SetObjectParentLocalPosition(new Vector3(
                    container.transform.localPosition.x,
                    container.transform.localPosition.y,
                    0));
                AnimationTrack.transform.localPosition = Vector3.zero;
                container.transform.localPosition = Vector3.zero;
                AnimatedTrack = true;
            }
        }

        private static bool IsColorProperty(string key) => ObjectPathAnimationRegistry.IsColor(key)
            || key.StartsWith("track_" + AnimationPropertyKeys.ColorKey + "_", StringComparison.Ordinal)
            || key.StartsWith("track_" + AnimationPropertyKeys.LegacyColorKey + "_", StringComparison.Ordinal);

        private void BindPreparedPathDefinitions(
            ObjectPathAnimationRegistry.Definition[] definitions,
            bool skipObjectOverrides = false)
        {
            foreach (var definition in definitions)
            {
                if (skipObjectOverrides && AnimatedProperties.ContainsKey(definition.PropertyName))
                    continue;

                BindPreparedPathDefinition(definition);
            }
        }

        private void BindPreparedPathDefinition(ObjectPathAnimationRegistry.Definition definition)
        {
            var parameters = definition.Parameters;
            parameters.TimeBegin = timeBegin;
            parameters.TimeEnd = timeEnd;
            if (ObjectPathAnimationRegistry.IsColor(definition.PropertyName))
            {
                if (container is ArcContainer arc)
                {
                    // Native SliderUpdateColorize divides by jumpDuration + .75 * jumpDuration + span.
                    parameters.TimeEnd = timeBegin + (arc.ArcData.HalfJumpDuration * 3.5f)
                        + arc.ArcData.DurationSongBpmTime;
                }
                else if (container is ChainContainer)
                {
                    parameters.TimeBegin = 0f;
                    parameters.TimeEnd = 1f;
                }
            }
            AddPointDef(parameters, definition.PropertyName, definition.Source);
            if (definition.PropertyName is AnimationPropertyKeys.LegacyLocalRotationKey or AnimationPropertyKeys.LocalRotationKey
                && AnimatedProperties.ContainsKey(parameters.Key))
            {
                hasLocalRotationPath = true;
            }
        }

        private void AddNotePathWorldRotation(Quaternion rotation)
        {
            notePathWorldRotation = notePathWorldRotation is Quaternion accumulated
                ? accumulated * rotation
                : rotation;
        }

        private void AddPointDef(IPointDefinition.UntypedParams p, string key, BaseCustomEvent source)
        {
            switch (key)
            {
                case AnimationPropertyKeys.LegacyDissolveKey:
                case AnimationPropertyKeys.DissolveKey:
                    AddPointDef(source, f => Opacity.Add(f), floatParser, p, 0);
                    break;
                case AnimationPropertyKeys.LegacyDissolveArrowKey:
                case AnimationPropertyKeys.DissolveArrowKey:
                    AddPointDef(source, f => OpacityArrow.Add(f), floatParser, p, 0);
                    break;
                case AnimationPropertyKeys.LegacyLocalRotationKey:
                case AnimationPropertyKeys.LocalRotationKey:
                    AddPointDef(
                        source,
                        q => LocalRotation.Add(q),
                        quaternionParser,
                        p,
                        Quaternion.identity,
                        NotePoseChannel.LocalRotation);
                    break;
                case AnimationPropertyKeys.LegacyRotationKey:
                case AnimationPropertyKeys.OffsetWorldRotationKey:
                    AddPointDef(
                        source,
                        IsNote ? AddNotePathWorldRotation : v => WorldRotation.Add(v),
                        quaternionParser,
                        p,
                        Quaternion.identity,
                        NotePoseChannel.WorldRotation);
                    break;
                case AnimationPropertyKeys.LegacyPositionKey:
                case AnimationPropertyKeys.OffsetPositionKey:
                    AddPointDef(
                        source,
                        v => OffsetPosition.Add(v * BeatmapConstant.LaneSize),
                        vector3Parser,
                        p,
                        Vector3.zero,
                        NotePoseChannel.Offset);
                    break;
                case AnimationPropertyKeys.LegacyDefinitePositionKey:
                case AnimationPropertyKeys.DefinitePositionKey:
                    AddPointDef(
                        source,
                        v => WorldPosition.Add(v * BeatmapConstant.LaneSize),
                        vector3Parser,
                        p,
                        Vector3.zero,
                        NotePoseChannel.DefinitePosition);
                    break;
                case AnimationPropertyKeys.LegacyScaleKey:
                case AnimationPropertyKeys.ScaleKey:
                    AddPointDef(
                        source,
                        v => Scale.Add(v),
                        vector3Parser,
                        p,
                        Vector3.one);
                    break;
                case AnimationPropertyKeys.LegacyColorKey:
                case AnimationPropertyKeys.ColorKey:
                    AddPointDef<Color>(source, (Color c) => Colors.Add(c), colorParser, p, Color.white, NotePoseChannel.Color);
                    break;
                case AnimationPropertyKeys.LegacyInteractableKey:
                case AnimationPropertyKeys.InteractableKey:
                    AddPointDef(source, f => Interactable.Add(f), floatParser, p, 1);
                    break;
            }
        }

        private void AddPointDef<T>(
            BaseCustomEvent source,
            Action<T> setter,
            PointDefinition<T>.Parser parser,
            IPointDefinition.UntypedParams p,
            T @default,
            NotePoseChannel poseChannel = NotePoseChannel.None) where T : struct
        {
            if (typeof(T) == typeof(Color) && (p.Points == null || p.Points.IsNull))
            {
                if (source != null)
                {
                    var property = GetAnimateProperty(p.Key, setter, @default);
                    property.PoseChannel = poseChannel;
                    property.UsePathClock = true;
                    property.AddNullDefinition(p.Time, source);
                }
                return;
            }
            if (AnimateProperty<T>.SkipsMissingPointDefinition(p, source))
                return;

            try
            {
                if (p.Overwrite)
                {
                    AnimatedProperties[p.Key] = new AnimateProperty<T>(
                        new List<PointDefinition<T>>(),
                        setter,
                        @default
                    );
                }

                var property = GetAnimateProperty(p.Key, setter, @default);
                property.PoseChannel = poseChannel;
                // A first AssignPathAnimation has no previous path to blend from, even with a duration.
                property.UsePathClock = true;
                property.AddPreparedPointDef(parser, p, source);
                hasLivePosePaths |= property.PointDefinitions[^1].ReadsLivePose;
            }
            catch (Exception e)
            {
                Debug.LogError($"Could not load animation property. {new AnimationLogContext(p, source).Describe()}\n{e}");
            }
        }

        private AnimateProperty<T> GetAnimateProperty<T>(string key, Action<T> setter, T @default) where T : struct
        {
            if (!AnimatedProperties.ContainsKey(key))
            {
                AnimatedProperties[key] = new AnimateProperty<T>(
                    new List<PointDefinition<T>>(),
                    setter,
                    @default
                );
            }

            return AnimatedProperties[key] as AnimateProperty<T>;
        }

        private static float minWall = 0.06f;

        private static float WallClamp(float a)
        {
            if (-minWall < a && a < minWall) return minWall;

            return a;
        }

        // Skips redundant path/track/transform evaluation on paused walls whose song time, effective
        // lifetime time, and bound track versions are unchanged (~13 ms/frame saved on ~2.4k active paused walls).
        private struct PausedObstacleFrameCache
        {
            public bool IsSettled;
            public bool SkippedUpdate;
            private float time;
            private float songBpmTime;
            private int trackVersion;

            public void Invalidate()
            {
                IsSettled = false;
                SkippedUpdate = false;
            }

            public bool Matches(float currentTime, float currentSongBpmTime, int currentTrackVersion) =>
                time == currentTime
                && songBpmTime == currentSongBpmTime
                && trackVersion == currentTrackVersion;

            public void Record(float currentTime, float currentSongBpmTime, int currentTrackVersion)
            {
                time = currentTime;
                songBpmTime = currentSongBpmTime;
                trackVersion = currentTrackVersion;
                IsSettled = true;
            }
        }

        // Suppresses identical native Transform setter calls during gameplay playback (~1.4M redundant
        // set_localPosition/Rotation/Scale calls across a 94-frame dense-wall capture).
        private struct GameplayTransformCache
        {
            private bool hasLocalPosition;
            private Vector3 lastLocalPosition;
            private bool hasLocalRotation;
            private Quaternion lastLocalRotation;
            private bool hasLocalScale;
            private Vector3 lastLocalScale;
            private bool hasWorldRotation;
            private Quaternion lastWorldRotation;
            private bool hasContainerPosition;
            private Vector3 lastContainerPosition;

            public void Invalidate()
            {
                hasLocalPosition = false;
                hasLocalRotation = false;
                hasLocalScale = false;
                hasWorldRotation = false;
                hasContainerPosition = false;
            }

            public void WriteLocalPosition(Transform target, Vector3 value, bool cache)
            {
                if (!cache || ShouldWrite(ref hasLocalPosition, ref lastLocalPosition, value))
                    target.localPosition = value;
            }

            public void WriteLocalRotation(Transform target, Quaternion value, bool cache, bool forceWrite)
            {
                if (!cache || ShouldWrite(ref hasLocalRotation, ref lastLocalRotation, value, forceWrite))
                    target.localRotation = value;
            }

            public void WriteLocalScale(Transform target, Vector3 value, bool cache)
            {
                if (!cache || ShouldWrite(ref hasLocalScale, ref lastLocalScale, value))
                    target.localScale = value;
            }

            public void WriteWorldRotation(Transform target, Quaternion value, bool cache)
            {
                if (!cache || ShouldWrite(ref hasWorldRotation, ref lastWorldRotation, value))
                    target.localRotation = value;
            }

            public void WriteContainerPosition(Transform target, Vector3 value, bool cache)
            {
                if (!cache || ShouldWrite(ref hasContainerPosition, ref lastContainerPosition, value))
                    target.localPosition = value;
            }

            private static bool ShouldWrite(ref bool has, ref Vector3 last, Vector3 value)
            {
                if (has && value.x == last.x && value.y == last.y && value.z == last.z)
                    return false;

                has = true;
                last = value;
                return true;
            }

            private static bool ShouldWrite(
                ref bool has, ref Quaternion last, Quaternion value, bool forceWrite = false)
            {
                if (!forceWrite && has && value.x == last.x && value.y == last.y
                    && value.z == last.z && value.w == last.w)
                {
                    return false;
                }

                has = true;
                last = value;
                return true;
            }
        }

        public class Aggregator<T> where T : struct
        {
            public int Count;
            public readonly Func<T, T, T> Func;
            public T Default;
            private readonly T instancedDefault;
            public int Keep;
            private T value;
            private T retainedValue;

            // Pose sampling needs the fixed contributions without consuming the current frame's animated values.
            public T BaseValue => Keep > 0 ? retainedValue : Default;

            public Aggregator(T def, Func<T, T, T> func)
            {
                Default = def;
                instancedDefault = def;
                Func = func;
            }

            // Track arrays have no contributor limit. Fold their values without allocating each frame.
            public void Add(T contribution)
            {
                value = Count == 0
                    ? contribution
                    : Func(value, contribution);
                Count++;
            }

            public void Preload(T contribution)
            {
                Add(contribution);
                retainedValue = Keep == 0
                    ? contribution
                    : Func(retainedValue, contribution);
                Keep++;
            }

            public bool HoldUntilFlush;
            private bool hasHeldValue;
            private T heldValue;

            public T Get()
            {
                if (HoldUntilFlush && hasHeldValue && Count == Keep)
                    return heldValue;

                if (Count == 0)
                    return Default;

                var result = value;
                if (HoldUntilFlush && Count > Keep)
                {
                    heldValue = result;
                    hasHeldValue = true;
                }
                Count = Keep;
                value = retainedValue;
                return result;
            }

            // Drops per-frame track pushes without clearing HoldUntilFlush state when a paused obstacle skips LateUpdate.
            public void DiscardPending()
            {
                Count = Keep;
                value = retainedValue;
            }

            public void Flush()
            {
                Count = Keep;
                value = retainedValue;
                hasHeldValue = false;
            }

            public void Reset()
            {
                Default = instancedDefault;
                Count = 0;
                Keep = 0;
                HoldUntilFlush = false;
                hasHeldValue = false;
                heldValue = default;
                value = default;
                retainedValue = default;
            }
        }

    }
}
