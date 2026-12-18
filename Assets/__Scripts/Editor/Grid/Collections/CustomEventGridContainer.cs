using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Beatmap.Animations;
using Beatmap.Base;
using Beatmap.Base.Customs;
using Beatmap.Comparers;
using Beatmap.Containers;
using Beatmap.Enums;
using Beatmap.Helper;
using SimpleJSON;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

public class CustomEventGridContainer : BeatmapObjectContainerCollection<BaseCustomEvent>,
                                        CMInput.ICustomEventsContainerActions
{
    public override IComparer<BaseCustomEvent> SortComparer => EventOrderComparer.Instance;

    [SerializeField] private GameObject customEventPrefab;
    [SerializeField] private TextMeshProUGUI customEventLabelPrefab;
    [SerializeField] private Transform customEventLabelTransform;
    [SerializeField] private GLSGroupTrack groupLabelTemplate;
    [SerializeField] private GridChild gridChild;
    [SerializeField] private TracksManager tracksManager;
    [SerializeField] private CameraController playerCamera;
    private readonly List<string> customEventTypes = new();
    private ReadOnlyCollection<string> readOnlyCustomEventTypes;
    private readonly CustomEventLaneIndex laneIndex = new();
    private readonly List<TextMeshProUGUI> laneLabels = new();
    private bool lanesDirty;
    private CustomEventLaneSections laneSections;
    public override ObjectType ContainerType => ObjectType.CustomEvent;

    public ReadOnlyCollection<string> CustomEventTypes => readOnlyCustomEventTypes;

    public IReadOnlyList<CustomEventLaneIndex.Lane> Lanes => laneIndex.Lanes;

    public IReadOnlyList<CustomEventLaneIndex.Section> LaneSections => laneIndex.Sections;

    public int GetLaneIndex(BaseCustomEvent ev) => laneIndex.GetLaneIndex(ev);

    public CustomEventLaneIndex.Lane GetLaneAtColumn(int column) => laneIndex.GetLaneAtColumn(column);

    public float GetLaneOriginX() => gridChild.transform.localPosition.x / BeatmapConstant.LaneSize;

    public Dictionary<string, List<BaseCustomEvent>> EventsByTrack;
    private readonly List<FogAnimator> legacyFogAnimators = new();
    private readonly Dictionary<string, List<BaseCustomEvent>> parentAssignments = new();
    private readonly List<BaseCustomEvent> parentAssignmentTimeline = new();
    private readonly HashSet<string> rewoundParentTracks = new();
    private int appliedParentAssignmentCount;
    private readonly List<BaseCustomEvent> playerAssignments = new();
    private bool playerPreviewHasRoot;
    private bool playerPreviewHasHead;
    private bool reportedMixedPlayerTargets;
    private bool loadingEvents;
    private readonly HashSet<TrackAnimator> pendingTrackAnimations = new();
    private readonly HashSet<FogAnimator> pendingFogAnimations = new();
    private readonly HashSet<TubeBloomAnimator> pendingTubeAnimations = new();
    private LegacyFogBinding legacyFogBinding;
    private const int denseEditEventCount = 2000;
    private bool denseEditWindow;
    private float previousDenseEditBeat = float.NaN;

    private void Start()
    {
        if (Settings.Instance.SplitCustomEventsByTrack)
            InitializeLaneSections();

        RefreshTrack();
        if (!Settings.Instance.AdvancedShit)
        {
            Debug.LogWarning("Disabling some objects since an Advanced setting is not enabled...");
            gridChild.Hide = true;
        }
    }

    public void LoadAll()
    {
        tracksManager.PathAnimations.Reset();
        EventsByTrack = new Dictionary<string, List<BaseCustomEvent>>();
        parentAssignments.Clear();
        parentAssignmentTimeline.Clear();
        rewoundParentTracks.Clear();
        appliedParentAssignmentCount = 0;
        playerAssignments.Clear();
        legacyFogBinding = null;
        // The camera rig survives map swaps, but player-track assignments belong to one map. Clear its
        // previous bindings before loading the new map's assignments.
        ClearPlayerPreview();

        var span = MapObjects.AsSpan();

        loadingEvents = true;
        foreach (var ev in span) AddCustomEvent(ev);
        loadingEvents = false;
        CompleteAnimationEventLoad();
        SynchronizeParentAssignmentsAt(0f);
        // Build the V2 fog assignment timeline after parsing all events so it retains callback times and file order.
        RebuildV2FogBinding();
    }

    // Parse the complete timeline before sorting. Parenting can sample existing track values, so flush
    // the preceding events before applying an assignment as well as at the end of loading.
    private void CompleteAnimationEventLoad()
    {
        foreach (var animator in pendingTrackAnimations)
            animator.CompleteEventLoad();
        foreach (var animator in pendingFogAnimations)
            animator.CompleteEventLoad();
        foreach (var animator in pendingTubeAnimations)
            animator.CompleteEventLoad();
        pendingTrackAnimations.Clear();
        pendingFogAnimations.Clear();
        pendingTubeAnimations.Clear();
    }

    public void RefreshBpmTiming(float jsonTime) => tracksManager.RefreshBpmTiming(jsonTime);

    public void OnAssignObjectstoTrack(InputAction.CallbackContext context)
    {
        if (EditContext.EditingMode.HasFlag(ViewableMode)
            && Settings.Instance.AdvancedShit
            && context.performed
            && !PersistentUI.Instance.InputBoxIsEnabled)
        {
            PersistentUI.Instance.ShowInputBox(
                "Assign the selected objects to a track ID.\n\n" + "If you dont know what you're doing, turn back now.",
                HandleTrackAssign);
        }
    }

    public void OnSetTrackFilter(InputAction.CallbackContext context)
    {
        if (Settings.Instance.AdvancedShit && context.performed && !PersistentUI.Instance.InputBoxIsEnabled)
            SetTrackFilter();
    }

    public void OnCreateNewEventType(InputAction.CallbackContext context)
    {
        if (Settings.Instance.AdvancedShit && context.performed && !PersistentUI.Instance.InputBoxIsEnabled)
            CreateNewType();
    }

    protected override void HandleObjectSpawned(BaseObject obj, bool inCollection = false)
    {
        var customEvent = obj as BaseCustomEvent;
        if (!customEventTypes.Contains(customEvent.Type))
            customEventTypes.Add(customEvent.Type);

        lanesDirty |= laneIndex.Add(customEvent);
        AddCustomEvent(customEvent);
        if (Settings.Instance.MapVersion == 2) RebuildV2FogBinding();
    }

    protected override void HandleObjectDelete(BaseObject obj, bool inCollection = false)
    {
        var ev = obj as BaseCustomEvent;
        tracksManager.ObjectAnimationUpdates.InvalidateNoteLookHistory();
        lanesDirty |= laneIndex.Remove(ev);

        var tracks = ev.CustomTrack switch
        {
            JSONString s => new List<string> { s },
            JSONArray arr => new List<string>(arr.Children.Select(c => (string)c)),
            _ => new List<string>()
        };

        foreach (var track in tracks)
        {
            EventsByTrack[track].Remove(ev);
            if (EventsByTrack[track].Count == 0)
            {
                EventsByTrack.Remove(track);
            }

            if (ev.Type == "AssignPathAnimation")
            {
                tracksManager.PathAnimations.Remove(track, ev);
                tracksManager.GetAnimationTrack(track).RefreshPathAnimations();
            }

            // Removing a V2 AnimateTrack event must stop both its fog properties and its object transforms.
            if (ev.Type == "AnimateTrack")
            {
                tracksManager.GetAnimationTrack(track).RemoveEvent(ev);
                if (Settings.Instance.MapVersion == 2 && HasLegacyFogProperty(ev))
                {
                    GetFogAnimator(track).RemoveEvent(ev);
                }
            }

            if (ev.Type == "AssignFogTrack" && Settings.Instance.MapVersion == 2)
                RebuildV2FogBinding();

            if (ev.Type == "AnimateComponent")
            {
                if (ev.Data?.HasKey("BloomFogEnvironment") == true)
                {
                    GetFogAnimator(track).RemoveEvent(ev);
                }

                if (ev.Data?.HasKey("TubeBloomPrePassLight") == true)
                {
                    GetTubeBloomAnimator(track).RemoveEvent(ev);
                }
            }
        }

        RemoveAssignment(ev);
    }

    private void RemoveAssignment(BaseCustomEvent ev)
    {
        if (ev.Type == "AssignTrackParent")
        {
            parentAssignmentTimeline.Remove(ev);
            foreach (var child in ParentChildren(ev))
            {
                parentAssignments[child].Remove(ev);
                RebuildParentAssignment(child);
            }
            appliedParentAssignmentCount = GetParentAssignmentCount(BeatmapContext.Atsc.CurrentJsonTime);
        }

        if (ev.Type == "AssignPlayerToTrack")
        {
            playerAssignments.Remove(ev);
            RebuildPlayerAssignments();
        }
    }

    private void AddCustomEvent(BaseCustomEvent ev)
    {
        if (!loadingEvents)
            tracksManager.ObjectAnimationUpdates.InvalidateNoteLookHistory();

        var tracks = ev.CustomTrack switch
        {
            JSONString s => new List<string> { s },
            JSONArray arr => new List<string>(arr.Children.Select(c => (string)c)),
            _ => new List<string>()
        };

        foreach (var track in tracks)
        {
            if (!EventsByTrack.ContainsKey(track))
            {
                EventsByTrack[track] = new List<BaseCustomEvent>();
            }

            EventsByTrack[track].Add(ev);

            if (ev.Type == "AssignPathAnimation")
            {
                tracksManager.PathAnimations.Add(track, ev);
                tracksManager.GetAnimationTrack(track).RefreshPathAnimations();
            }

            if (ev.Type == "AnimateTrack")
            {
                var at = tracksManager.GetAnimationTrack(track);
                at.AddEvent(ev, !loadingEvents);
                if (loadingEvents)
                    pendingTrackAnimations.Add(at);

                // V2 fog parameters arrive through AnimateTrack. They can be parsed before AssignFogTrack
                // because the fog animator writes only while bound.
                if (Settings.Instance.MapVersion == 2 && HasLegacyFogProperty(ev))
                {
                    var fog = GetFogAnimator(track);
                    fog.AddLegacyEvent(ev, !loadingEvents);
                    if (loadingEvents)
                        pendingFogAnimations.Add(fog);
                }
            }

            // AnimateTrack drives object transforms. Give each supported environment component its own
            // animator on the named track so AnimateComponent can drive its properties independently.
            if (ev.Type == "AnimateComponent")
            {
                if (ev.Data?.HasKey("BloomFogEnvironment") == true)
                {
                    var fog = GetFogAnimator(track);
                    fog.AddEvent(ev, !loadingEvents);
                    if (loadingEvents)
                        pendingFogAnimations.Add(fog);
                }

                if (ev.Data?.HasKey("TubeBloomPrePassLight") == true)
                {
                    var tube = GetTubeBloomAnimator(track);
                    tube.AddEvent(ev, !loadingEvents);
                    if (loadingEvents)
                        pendingTubeAnimations.Add(tube);
                }
            }
        }

        switch (ev.Type)
        {
            case "AssignTrackParent":
                if (ev.DataParentTrack == null) return;
                if (loadingEvents)
                    CompleteAnimationEventLoad();
                tracksManager.GetAnimationTrack(ev.DataParentTrack);
                parentAssignmentTimeline.Insert(
                    parentAssignmentTimeline.AsSpan().UpperBoundBy(ev, item => item, SortComparer), ev);
                foreach (var child in ParentChildren(ev))
                {
                    tracksManager.GetAnimationTrack(child);
                    if (!parentAssignments.TryGetValue(child, out var assignments))
                    {
                        assignments = new List<BaseCustomEvent>();
                        parentAssignments.Add(child, assignments);
                    }

                    assignments.Insert(assignments.AsSpan().UpperBoundBy(ev, item => item, SortComparer), ev);
                    if (!loadingEvents)
                        RebuildParentAssignment(child);
                }

                if (!loadingEvents)
                    appliedParentAssignmentCount = GetParentAssignmentCount(BeatmapContext.Atsc.CurrentJsonTime);

                break;
            case "AssignPlayerToTrack":
                if (loadingEvents)
                    CompleteAnimationEventLoad();
                playerAssignments.Insert(playerAssignments.AsSpan().UpperBoundBy(ev, item => item, SortComparer), ev);
                if (loadingEvents)
                    ApplyPlayerAssignment(ev);
                else
                    RebuildPlayerAssignments();
                break;
        }
    }

    private static IEnumerable<string> ParentChildren(BaseCustomEvent ev) => ev.DataChildrenTracks switch
    {
        JSONString name => new[] { name.Value },
        JSONArray names => names.Children.Select(name => name.Value),
        _ => System.Array.Empty<string>()
    };

    private void ApplyParentAssignment(BaseCustomEvent ev, string child)
    {
        var parentName = (string)ev.DataParentTrack;
        var parent = tracksManager.GetAnimationTrack(parentName);
        var at = tracksManager.GetAnimationTrack(child);
        var parentTarget = parent.Track.ObjectParentTransform;
        var childTransform = at.Track.transform;
        // Unity rejects the transform change, but the animator would still follow the invalid parent link.
        if (parentTarget.IsChildOf(childTransform))
        {
            Debug.LogWarning(
                $"AssignTrackParent would create a cycle for track [{child}] under [{parentName}]. "
                + Beatmap.BeatmapLogContext.Describe(ev));
            return;
        }

        // Reassignment must disconnect the previous source before the proxy is reset and rebound.
        // Otherwise both parents push values, even when the new parent has no animation.
        foreach (var previousParent in at.Parents)
            previousParent.RemoveChild(at.Animator);

        at.Parents.Clear();
        at.ParentWorldPositionStays = ev.DataWorldPositionStays ?? false;
        childTransform.SetParent(parentTarget, at.ParentWorldPositionStays);
        if (at.Animator == null)
        {
            at.Animator = at.gameObject.GetOrAddComponent<ObjectAnimator>();
            at.Animator.Context = BeatmapContext;
            at.Animator.TracksManager = tracksManager;
        }

        at.Animator.AttachToTrack(at.Track, child, tracksManager.IsV2Map);
        at.Animator.BindPropertySource(parent);

        if (!parent.Children.Contains(at.Animator))
        {
            at.Parents.Add(parent);
            at.OnChildrenChanged();
            parent.AddChild(at.Animator);
        }

        foreach (var target in at.Children)
        {
            target.ParentDirectTargetToTrack(at.Track.ObjectParentTransform, at.ParentWorldPositionStays);
            target.RefreshTrackParentBinding();
        }
    }

    private void RebuildParentAssignment(string child)
    {
        // Rebuild only the edited child from its surviving assignments, after discarding the old parent's pose.
        tracksManager.ResetTrackParent(child);
        var time = GetParentAssignmentTime(BeatmapContext.Atsc.CurrentJsonTime);
        foreach (var assignment in parentAssignments[child])
        {
            if (assignment.JsonTime <= time)
                ApplyParentAssignment(assignment, child);
        }
    }

    private float GetParentAssignmentTime(float jsonTime)
    {
        if (jsonTime != 0f || !UIMode.PreviewMode || BeatmapContext.Atsc.IsPlaying)
            return jsonTime;

        // At paused zero, expose the opening hierarchy without advancing track animations or playback.
        var map = BeatSaberSongContainer.Instance.Map;
        var seconds = BeatmapContext.Atsc.GetSecondsFromBeat((float)map.JsonTimeToSongBpmTime(0f));
        var beat = BeatmapContext.Atsc.GetBeatFromSeconds(seconds + 1f / TimeHelper.PreviewCallbackRate);
        return (float)map.SongBpmTimeToJsonTime(beat);
    }

    private int GetParentAssignmentCount(float jsonTime) =>
        parentAssignmentTimeline.AsSpan().UpperBoundBy(GetParentAssignmentTime(jsonTime), assignment => assignment.JsonTime);

    private void SynchronizeParentAssignments() =>
        SynchronizeParentAssignmentsAt(BeatmapContext.Atsc.CurrentJsonTime);

    private void SynchronizeParentAssignmentsOnPlay(bool playing)
    {
        // Discard paused-zero lookahead before the first playback tick can keep only part of it.
        if (playing)
            SynchronizeParentAssignments();
    }

    private void SynchronizeParentAssignmentsAt(float jsonTime)
    {
        var count = GetParentAssignmentCount(jsonTime);
        if (count == appliedParentAssignmentCount)
            return;

        // Historical pose sampling uses the bound hierarchy. Rebuild cached look poses when it changes.
        tracksManager.ObjectAnimationUpdates.InvalidateNoteLookHistory();
        if (count < appliedParentAssignmentCount)
        {
            rewoundParentTracks.Clear();
            for (var index = count; index < appliedParentAssignmentCount; index++)
            {
                foreach (var child in ParentChildren(parentAssignmentTimeline[index]))
                    rewoundParentTracks.Add(child);
            }
            foreach (var child in rewoundParentTracks)
                RebuildParentAssignment(child);
        }
        else
        {
            // Reparent only when the callback is reached. Early parenting detaches lasers from animated pillars.
            for (var index = appliedParentAssignmentCount; index < count; index++)
            {
                var assignment = parentAssignmentTimeline[index];
                foreach (var child in ParentChildren(assignment))
                    ApplyParentAssignment(assignment, child);
            }
        }
        appliedParentAssignmentCount = count;
    }

    private void ClearPlayerPreview()
    {
        playerPreviewHasRoot = false;
        playerPreviewHasHead = false;
        reportedMixedPlayerTargets = false;
        playerCamera.ClearPlayerTracks();
    }

    private void RebuildPlayerAssignments()
    {
        ClearPlayerPreview();
        foreach (var assignment in playerAssignments)
            ApplyPlayerAssignment(assignment);
    }

    private void ApplyPlayerAssignment(BaseCustomEvent ev)
    {
        if (ev.CustomTrack == null)
            return;

        var targetKey = tracksManager.IsV2Map
            ? "_target"
            : "target";
        var playerTarget = ev.Data?.HasKey(targetKey) == true
            ? (string)ev.Data[targetKey]
            : "Root";
        if (playerTarget is not ("Root" or "Head"))
        {
            Debug.LogWarning(
                $"AssignPlayerToTrack target [{playerTarget}] has no editor preview representation; the event was skipped. {Beatmap.BeatmapLogContext.Describe(ev)}");
            return;
        }

        var isHead = playerTarget == "Head";
        playerPreviewHasHead |= isHead;
        playerPreviewHasRoot |= !isHead;
        if (playerPreviewHasRoot && playerPreviewHasHead && !reportedMixedPlayerTargets)
        {
            reportedMixedPlayerTargets = true;
            Debug.LogWarning("AssignPlayerToTrack uses both Root and Head, which need separate rigs in-game. "
                + "Preview follows the Head track from its first assignment. " + Beatmap.BeatmapLogContext.Describe(ev));
        }

        // The editor has one player camera. Root can drive it only until the map assigns Head.
        if (!isHead && playerPreviewHasHead)
            return;

        playerCamera.gameObject.SetActive(true);
        playerCamera.AddPlayerTrack(ev.JsonTime, tracksManager.GetAnimationTrack(ev.CustomTrack), tracksManager);
    }

    private FogAnimator GetFogAnimator(string track)
    {
        var fog = tracksManager.GetAnimationTrack(track).gameObject.GetOrAddComponent<FogAnimator>();
        if (fog.Atsc == null)
        {
            fog.Atsc = BeatmapContext.Atsc;
            fog.Context = BeatmapContext;
            BeatmapContext.Atsc.OnTimeChangedEarly += fog.PushOnStoppedTimeChanged;
        }

        return fog;
    }

    // A sorted assignment timeline selects the active V2 fog track at each seek. Enabling every track during
    // loading would make later assignments affect earlier times.
    private void RebuildV2FogBinding()
    {
        legacyFogBinding?.RestoreBaseline();
        foreach (var animator in legacyFogAnimators) animator.SetLegacyBinding(null, false);
        legacyFogAnimators.Clear();
        if (Settings.Instance.MapVersion != 2) return;

        var binding = new LegacyFogBinding(BeatmapContext);
        legacyFogBinding = binding;
        FogAnimator controller = null;
        foreach (var ev in MapObjects)
        {
            if (ev.Type != "AssignFogTrack" || ev.CustomTrack is not JSONString track) continue;
            var animator = GetFogAnimator(track.Value);
            binding.Add(ev.JsonTime, animator);
            if (controller == null) controller = animator;
            if (!legacyFogAnimators.Contains(animator)) legacyFogAnimators.Add(animator);
        }

        if (controller == null) return;
        foreach (var animator in legacyFogAnimators)
            animator.SetLegacyBinding(binding, animator == controller);
    }

    private static bool HasLegacyFogProperty(BaseCustomEvent ev) =>
        ev.Data?.HasKey("_attenuation") == true
        || ev.Data?.HasKey("_offset") == true
        || ev.Data?.HasKey("_height") == true
        || ev.Data?.HasKey("_startY") == true;

    private TubeBloomAnimator GetTubeBloomAnimator(string track)
    {
        var tubeBloom = tracksManager.GetAnimationTrack(track).gameObject.GetOrAddComponent<TubeBloomAnimator>();
        if (tubeBloom.Atsc == null)
        {
            tubeBloom.Atsc = BeatmapContext.Atsc;
            BeatmapContext.Atsc.OnTimeChangedEarly += tubeBloom.PushOnStoppedTimeChanged;
        }

        return tubeBloom;
    }

    private void OnUIPreviewModeSwitch() => RefreshPool(true);

    internal override void LateUpdate()
    {
        if (lanesDirty)
            RefreshTrack();

        if (UIMode.AnimationMode)
        {
            return;
        }
        if (!denseEditWindow)
        {
            base.LateUpdate();
            return;
        }
        var time = BeatmapContext.Atsc.CurrentSongBpmTime;
        if (time != previousDenseEditBeat)
        {
            previousDenseEditBeat = time;
            RefreshPool(false);
        }
    }

    protected override void RefreshChunkWindow(float lowerBound, float upperBound, bool forceRefresh)
    {
        // AnimateTrack maps can stack thousands of edit nodes. Their complete timelines remain in LoadAll.
        denseEditWindow = ClampDenseEditWindow(denseEditEventCount, ref lowerBound, ref upperBound);
        base.RefreshChunkWindow(lowerBound, upperBound, forceRefresh);
    }

    public override void RefreshPool(bool force)
    {
        if (lanesDirty)
            RefreshTrack();

        if (UIMode.AnimationMode)
        {
            while (ObjectsWithContainers.Count > 0)
            {
                RecycleContainer(ObjectsWithContainers[ObjectsWithContainers.Count - 1], indexInObjectsWithContainers: ObjectsWithContainers.Count - 1); // Clearing list from index 0 made this O(N^2) including N^2/2 position shifts.... clearing from the back to front is O(N) if we dont scan with .Remove
            }
        }
        else
        {
            base.RefreshPool(force);
        }
    }

    private void RefreshTrack()
    {
        lanesDirty = false;
        laneIndex.SortLanes();
        if (laneSections != null)
        {
            laneSections.UpdateLayout(
                laneIndex.Sections,
                Lanes.Count,
                Settings.Instance.SplitCustomEventsByTrack);
        }
        else
        {
            gridChild.Hide = Lanes.Count == 0;
            gridChild.Lane = Lanes.Count;
        }

        while (laneLabels.Count > Lanes.Count)
        {
            var index = laneLabels.Count - 1;
            laneLabels[index].gameObject.SetActive(false);
            Destroy(laneLabels[index].gameObject);
            laneLabels.RemoveAt(index);
        }

        for (var index = 0; index < Lanes.Count; index++)
        {
            if (index == laneLabels.Count)
                laneLabels.Add(Instantiate(customEventLabelPrefab, customEventLabelTransform));

            var label = laneLabels[index];
            label.rectTransform.localPosition = new Vector3(Lanes[index].Column, 0.25f, 0);
            label.richText = !Settings.Instance.SplitCustomEventsByTrack && customEventLabelPrefab.richText;
            label.text = Lanes[index].Label;
        }

        foreach (var obj in LoadedContainers.Values)
            obj.UpdateGridPosition();
    }

    internal override void SubscribeToCallbacks()
    {
        // Subscribe before tracks are created so parenting runs before their time-change updates.
        BeatmapContext.Atsc.OnTimeChangedEarly += SynchronizeParentAssignments;
        BeatmapContext.Atsc.OnPlayToggled += SynchronizeParentAssignmentsOnPlay;
        readOnlyCustomEventTypes = customEventTypes.AsReadOnly();
        EditorScaleController.OnEditorScaleChanged += HandleEditorScaleChanged;
        BeatmapVersionSwitchInputController.OnMapVersionChanged += HandleMapVersionChanged;
        UIMode.OnPreviewModeSwitched += OnUIPreviewModeSwitch;
        Settings.NotifyBySettingName(nameof(Settings.SplitCustomEventsByTrack), HandleLaneSettingChanged);
        OnMapObjectAdded += HandleMapObjectAdded;
        OnMapObjectRemoved += HandleMapObjectRemoved;
    }

    internal override void UnsubscribeToCallbacks()
    {
        BeatmapContext.Atsc.OnTimeChangedEarly -= SynchronizeParentAssignments;
        BeatmapContext.Atsc.OnPlayToggled -= SynchronizeParentAssignmentsOnPlay;
        EditorScaleController.OnEditorScaleChanged -= HandleEditorScaleChanged;
        BeatmapVersionSwitchInputController.OnMapVersionChanged -= HandleMapVersionChanged;
        UIMode.OnPreviewModeSwitched -= OnUIPreviewModeSwitch;
        Settings.StopNotifyingBySettingName(nameof(Settings.SplitCustomEventsByTrack), HandleLaneSettingChanged);
        OnMapObjectAdded -= HandleMapObjectAdded;
        OnMapObjectRemoved -= HandleMapObjectRemoved;
        laneSections?.Dispose();
    }

    protected override void OnMapObjectsAssigned() => RebuildLanes();

    internal void RefreshLanesAfterMapReload()
    {
        if (!Settings.Instance.SplitCustomEventsByTrack)
            return;

        RebuildLanes();
        RefreshTrack();
    }

    private void HandleMapVersionChanged(int version)
    {
        var span = MapObjects.AsSpan();
        for (var index = 0; index < span.Length; index++)
            span[index].RefreshCustom();

        RebuildLanes();
        RefreshTrack();
        RebuildV2FogBinding();
    }

    private void HandleLaneSettingChanged(object value)
    {
        if ((bool)value)
            InitializeLaneSections();

        RebuildLanes();
        RefreshTrack();
    }

    private void InitializeLaneSections()
    {
        if (laneSections == null)
        {
            laneSections = new CustomEventLaneSections(
                (GridLane)gridChild,
                groupLabelTemplate);
        }
    }

    private void HandleMapObjectAdded(BaseObject obj) => lanesDirty |= laneIndex.AddTrackReferences(obj);

    private void HandleMapObjectRemoved(BaseObject obj) => lanesDirty |= laneIndex.RemoveTrackReferences(obj);

    private void RebuildLanes()
    {
        var span = MapObjects.AsSpan();

        for (var i = 0; i < span.Length; i++)
        {
            var customEvent = span[i];

            if (!customEventTypes.Contains(customEvent.Type))
                customEventTypes.Add(customEvent.Type);
        }

        laneIndex.Rebuild(customEventTypes, MapObjects, Settings.Instance.SplitCustomEventsByTrack);
        if (Settings.Instance.SplitCustomEventsByTrack)
        {
            var map = BeatSaberSongContainer.Instance.Map;
            AddTrackReferences(map.Notes);
            AddTrackReferences(map.Obstacles);
            AddTrackReferences(map.Arcs);
            AddTrackReferences(map.Chains);
            AddTrackReferences(map.Waypoints);
            AddTrackReferences(map.Events);
            AddTrackReferences(map.RotationEvents);
            AddTrackReferences(map.NJSEvents);
            AddTrackReferences(map.BpmEvents);
            AddTrackReferences(map.Bookmarks);
            AddTrackReferences(map.EnvironmentEnhancements);
            AddTrackReferences(map.LightColorEventBoxGroups);
            AddTrackReferences(map.LightRotationEventBoxGroups);
            AddTrackReferences(map.LightTranslationEventBoxGroups);
            AddTrackReferences(map.VfxEventBoxGroups);
            foreach (var material in map.Materials.Values)
                laneIndex.AddTrackReferences(material);
        }

        lanesDirty = true;
    }

    private void AddTrackReferences<T>(IEnumerable<T> objects) where T : BaseObject
    {
        foreach (var obj in objects)
            laneIndex.AddTrackReferences(obj);
    }

    private void HandleEditorScaleChanged(float obj) => RefreshPool(true);

    private void CreateNewType()
    {
        if (PersistentUI.Instance.InputBoxIsEnabled) return;
        PersistentUI.Instance.ShowInputBox(
            "A new custom event type, I see?\n\n"
            + "Custom event types are for the advanced of advanced users. Node Editor and JSON knowledge are required for these babies.\n\n"
            + "If you dont know what these do, or don't have the documentation for them, turn back now.\n\n"
            + "But if you do, what would you like to name this new event type?",
            HandleNewTypeCreation,
            "NewCustomEventType");
    }

    private void HandleNewTypeCreation(string res)
    {
        if (string.IsNullOrEmpty(res) || string.IsNullOrWhiteSpace(res)) return;
        customEventTypes.Add(res);
        customEventTypes.Sort();
        RebuildLanes();
        RefreshTrack();
    }

    private void HandleTrackAssign(string res)
    {
        if (res is null) return;
        var modified = new List<BaseObject>();
        var value = (res == "")
            ? null
            : res;
        foreach (var obj in SelectionController.SelectedObjects)
        {
            var mod = BeatmapFactory.Clone(obj);
            modified.Add(mod);

            mod.CustomTrack = value;
            mod.WriteCustom();
        }

        BeatmapActionContainer.AddAction(
            new BeatmapObjectModifiedCollectionAction(
                modified,
                SelectionController.SelectedObjects.ToList(),
                $"Assigned track to ({SelectionController.SelectedObjects.Count}) objects."),
            true);
    }

    public override ObjectContainer CreateContainer() =>
        CustomEventContainer.SpawnCustomEvent(null, this, ref customEventPrefab);

    protected override void UpdateContainerData(ObjectContainer con, BaseObject obj) =>
        con.transform.localScale = Vector3.one * 0.75f;
}
