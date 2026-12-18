using System;
using System.Collections.Generic;
using System.Linq;
using ZLinq;
using Beatmap.Base;
using Beatmap.Enums;
using Beatmap.Helper;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
///     Big boi master class for everything Selection.
/// </summary>
public class SelectionController : MonoBehaviour, CMInput.ISelectingActions, CMInput.IModifyingSelectionActions
{
    // Equal enhancement instructions can be selected separately and edited in place.
    public static HashSet<BaseObject> SelectedObjects = new(ReferenceIdentityComparer<BaseObject>.Instance);
    public static HashSet<BaseObject> CopiedObjects = new(ReferenceIdentityComparer<BaseObject>.Instance);

    public static Action<BaseObject> OnObjectWasSelected;
    // Estimate for visible GLS groups. Their preview ghosts do not subscribe separately.
    private static readonly FastAction selectionChanged = new(2048);

    // PropEdit is compiled against this Action field. Its initial callback forwards invocations to the fast subscribers.
    public static Action OnSelectionChanged = selectionChanged.Call;

    public static event Action SelectionChangedEvent
    {
        add => selectionChanged.Add(value);
        remove => selectionChanged.Remove(value);
    }

    public static void NotifySelectionChanged() => OnSelectionChanged?.Invoke();

    public static Action<IEnumerable<BaseObject>> OnSelectionPasted;

    private static SelectionController instance;

    [SerializeField] private AudioTimeSyncController atsc;
    [SerializeField] private BeatmapRuntimeContext beatmapRuntimeContext;
    [SerializeField] private EditModeContext editModeContext;
    [SerializeField] private BPMChangeGridContainer bpmChangesContainer;
    [SerializeField] private Material selectionMaterial;
    [SerializeField] private Color selectedColor;
    [SerializeField] private Color copiedColor;
    [SerializeField] private TracksManager tracksManager;

    [Header("Basic Event")] [SerializeField]
    private EventPlacement eventPlacement;

    [SerializeField] private EventGridContainer eventGridContainer;

    [Header("Rotation Event")] [SerializeField]
    private EventPlacement rotationEventPlacement;

    [SerializeField] private RotationEventGridContainer rotationEventGridContainer;

    [Header("GLS Group")] [SerializeField] private GLSGroupGridProvider glsGroupGridProvider;
    [SerializeField] private GLSGroupColorPlacement glsGroupColorPlacement;
    [SerializeField] private GLSGroupColorGridContainer glsGroupColorGridContainer;
    [SerializeField] private GLSGroupRotationPlacement glsGroupRotationPlacement;
    [SerializeField] private GLSGroupRotationGridContainer glsGroupRotationGridContainer;
    [SerializeField] private GLSGroupTranslationPlacement glsGroupTranslationPlacement;
    [SerializeField] private GLSGroupTranslationGridContainer glsGroupTranslationGridContainer;
    [SerializeField] private GLSGroupFloatFXPlacement glsGroupFloatFXPlacement;
    [SerializeField] private GLSGroupFloatFXGridContainer glsGroupFloatFXGridContainer;

    [Header("GLS Event")] [SerializeField] private GLSEventGridProvider glsEventGridProvider;
    [SerializeField] private GLSEventColorPlacement glsEventColorPlacement;
    [SerializeField] private GLSEventRotationPlacement glsEventRotationPlacement;
    [SerializeField] private GLSEventTranslationPlacement glsEventTranslationPlacement;
    [SerializeField] private GLSEventFloatFXPlacement glsEventFloatFXPlacement;
    [SerializeField] private GLSEventGridContainer glsEventGridContainer;

    [SerializeField] private CreateEventTypeLabels labels;
    private bool shiftInPlace;

    private bool shiftInTime;

    public static Color SelectedColor => instance.selectedColor;

    public void HideEventPlacementVisual() => eventPlacement.HideVisual();

    public void ShowEventPlacementVisual() => eventPlacement.ShowVisual();
    public static Color CopiedColor => instance.copiedColor;

    // TODO: perhaps this is useful elsewhere
    private static Dictionary<ObjectType, EditingMode> allowedObjectToEdit = new()
    {
        { ObjectType.Note, EditingMode.Gameplay },
        { ObjectType.Event, EditingMode.BasicEvent },
        { ObjectType.Obstacle, EditingMode.Gameplay },
        { ObjectType.CustomNote, EditingMode.Gameplay },
        { ObjectType.CustomEvent, EditingMode.Gameplay },
        { ObjectType.BpmChange, EditingMode.Gameplay },
        { ObjectType.Arc, EditingMode.Gameplay },
        { ObjectType.Chain, EditingMode.Gameplay },
        { ObjectType.Bookmark, EditingMode.Gameplay },
        { ObjectType.RotationEvent, EditingMode.Gameplay },
        { ObjectType.Waypoint, EditingMode.BasicEvent },
        { ObjectType.NJSEvent, EditingMode.Gameplay },
        { ObjectType.EnvironmentEnhancement, (EditingMode)0xff },
        { ObjectType.GLSColor, EditingMode.GLS },
        { ObjectType.GLSRotation, EditingMode.GLS },
        { ObjectType.GLSTranslation, EditingMode.GLS },
        { ObjectType.GLSFloatFx, EditingMode.GLS },
        { ObjectType.GLSEvent, EditingMode.EventBox }
    };

    // Use this for initialization
    private void Start()
    {
        instance = this;
        SelectedObjects.Clear();
        editModeContext.OnEditModeChanged += HandleEditModeChanged;
    }

    private void OnDestroy() => editModeContext.OnEditModeChanged -= HandleEditModeChanged;

    private void OnApplicationFocus(bool hasFocus) => ClipboardJsonController.HandleApplicationFocusChanged(hasFocus);

    private void HandleEditModeChanged(EditingMode mode)
    {
        if (!editModeContext.IsTemporaryModeChange)
            DeselectAll();
    }

    public void OnPaste(InputAction.CallbackContext context)
    {
        if (context.performed) Paste();
    }

    public void OnOverwritePaste(InputAction.CallbackContext context)
    {
        if (context.performed) Paste(true, true);
    }

    public void OnDeleteObjects(InputAction.CallbackContext context)
    {
        if (context.performed) Delete();
    }

    public void OnCopy(InputAction.CallbackContext context)
    {
        if (context.performed) Copy();
    }

    public void OnCut(InputAction.CallbackContext context)
    {
        if (context.performed) Copy(true);
    }

    public void OnShiftingMovement(InputAction.CallbackContext context)
    {
        if (!context.performed) return;
        var movement = context.ReadValue<Vector2>();

        if (shiftInPlace) ShiftSelection(Mathf.RoundToInt(movement.x), Mathf.RoundToInt(movement.y));

        // Remove JSON precision drift when keyboard-shifting along the grid.
        if (shiftInTime) MoveSelection(movement.y * (1f / atsc.GridMeasureSnapping), true);
    }

    public void OnActivateShiftinTime(InputAction.CallbackContext context) => shiftInTime = context.performed;

    public void OnActivateShiftinPlace(InputAction.CallbackContext context) => shiftInPlace = context.performed;

    public void OnDeselectAll(InputAction.CallbackContext context)
    {
        if (context.performed) DeselectAll();
    }

    private void RefreshMovedEventsAppearance(IEnumerable<BaseEvent> events)
    {
        if (!events.AsValueEnumerable().Any()) return;

        var eventContainer =
            BeatmapObjectContainerCollection.GetCollectionForType<EventGridContainer>(ObjectType.Event);
        eventContainer.MarkEventsToBeRelinked(events);
        eventContainer.LinkAllLightEvents();
        eventContainer.RefreshEventsAppearance(events);
    }

    #region Utils

    /// <summary>
    ///     Does the user have any selected objects?
    /// </summary>
    public static bool HasSelectedObjects() => SelectedObjects.Count > 0;

    /// <summary>
    ///     Does the user have any copied objects?
    /// </summary>
    public static bool HasCopiedObjects() => CopiedObjects.Count > 0;

    /// <summary>
    ///     Returns true if the given container is selected, and false if it's not.
    /// </summary>
    /// <param name="container">Container to check.</param>
    public static bool IsObjectSelected(BaseObject container) => SelectedObjects.Contains(container);

    /// <summary>
    ///     Given a list of generic objects, returns a bitmask of the groups that these objects belong to.
    /// </summary>
    /// <param name="objects">Enumerable group of objects</param>
    public static ObjectType GetObjectTypes(IEnumerable<BaseObject> objects) =>
        objects.Aggregate((ObjectType)0, (current, obj) => current | obj.ObjectType);

    public static ObjectType GetObjectTypesGrouped(IEnumerable<BaseObject> objects)
    {
        ObjectType grouping = 0;
        foreach (var obj in objects)
        {
            switch (obj.ObjectType)
            {
                case ObjectType.Note:
                case ObjectType.Obstacle:
                case ObjectType.CustomNote:
                case ObjectType.Arc:
                case ObjectType.Chain:
                    grouping |= ObjectType.Note
                        | ObjectType.Obstacle
                        | ObjectType.CustomNote
                        | ObjectType.Arc
                        | ObjectType.Chain;
                    break;
                case ObjectType.Event:
                case ObjectType.CustomEvent:
                    grouping |= ObjectType.Event | ObjectType.CustomEvent;
                    break;
                case ObjectType.BpmChange:
                    grouping |= ObjectType.BpmChange;
                    break;
                case ObjectType.NJSEvent:
                    grouping |= ObjectType.NJSEvent;
                    break;
                case ObjectType.RotationEvent:
                    grouping |= ObjectType.RotationEvent;
                    break;
                default:
                    grouping |= obj.ObjectType;
                    break;
            }
        }

        return grouping;
    }

    /// <summary>
    ///     Invokes a callback for all objects between a time by group
    /// </summary>
    /// <param name="start">Start time in beats</param>
    /// <param name="start">End time in beats</param>
    /// <param name="filterTypes">Which groups to include in the search</param>
    /// <param name="callback">Callback with an object container and the collection it belongs to</param>
    public static void ForEachObjectBetweenSongBpmTimeByGroup(
        float start,
        float end,
        ObjectType filterTypes,
        Action<BeatmapObjectContainerCollection, BaseObject> callback)
    {
        // Consume only requested bits so future object types require no loop-bound update or temporary type collection.
        var remainingTypes = unchecked((uint)filterTypes);
        while (remainingTypes != 0)
        {
            // Consume only requested bits so future object types require no loop-bound update or temporary type collection.
            // Bit witchcraft means we dont scan types that dont have bits set, and also future proofs this loop as new types get added to filterTypes.
            var typeBit = remainingTypes & unchecked(0u - remainingTypes);
            remainingTypes &= remainingTypes - 1;
            var type = (ObjectType)unchecked((int)typeBit);

            var collection = BeatmapObjectContainerCollection.GetCollectionForType(type);
            if (collection == null) continue;

            // Query by object start time only so selection remains independent of loaded visual containers.
            collection.ForEachObjectBetweenSongBpmTime(
                start,
                end,
                callback);
        }
    }

    #endregion

    #region Selection

    /// <summary>
    ///     Select an individual container.
    /// </summary>
    /// <param name="container">The container to select.</param>
    /// <param name="addsToSelection">Whether or not previously selected objects will deselect before selecting this object.</param>
    /// <param name="addActionEvent">If an action event to undo the selection should be made</param>
    public static void Select(
        BaseObject obj,
        bool addsToSelection = false,
        bool automaticallyRefreshes = true,
        bool addActionEvent = true)
    {
        if (LoadInitialMap.IsAnyReloadInProgress)
            return;

        if (!addsToSelection)
            DeselectAll(); //This SHOULD deselect every object unless you otherwise specify, but it aint working.
        var collection = BeatmapObjectContainerCollection.GetCollectionForType(obj.ObjectType);

        if (!collection.ContainsObject(obj)) return;

        SelectedObjects.Add(obj);
        if (collection.LoadedContainers.TryGetValue(obj, out var container))
        {
            container.SetOutlineColor(instance.selectedColor);
            container.Selected = true;
        }

        if (addActionEvent)
        {
            OnObjectWasSelected?.Invoke(obj);
            NotifySelectionChanged();
        }
    }

    /// <summary>
    ///     Selects objects between 2 objects, sorted by group.
    /// </summary>
    /// <param name="first">The beatmap object at the one end of the selection.</param>
    /// <param name="second">The beatmap object at the other end of the selection</param>
    /// <param name="addsToSelection">Whether or not previously selected objects will deselect before selecting this object.</param>
    /// <param name="addActionEvent">If an action event to undo the selection should be made</param>
    public static void SelectBetween(
        BaseObject first,
        BaseObject second,
        bool addsToSelection = false,
        bool addActionEvent = true)
    {
        if (LoadInitialMap.IsAnyReloadInProgress)
            return;

        if (!addsToSelection)
            DeselectAll(); //This SHOULD deselect every object unless you otherwise specify, but it aint working.
        if (first.SongBpmTime > second.SongBpmTime) (first, second) = (second, first);
        var types = GetObjectTypesGrouped(
            new[] { first, second });
        ForEachObjectBetweenSongBpmTimeByGroup(
            first.SongBpmTime,
            second.SongBpmTime,
            types,
            (collection, beatmapObject) =>
            {
                if (!SelectedObjects.Add(beatmapObject)) return;
                if (collection.LoadedContainers.TryGetValue(beatmapObject, out var container))
                {
                    container.SetOutlineColor(instance.selectedColor);
                    container.Selected = true;
                }

                if (addActionEvent) OnObjectWasSelected?.Invoke(beatmapObject);
            });
        if (addActionEvent)
            NotifySelectionChanged();
    }

    /// <summary>
    ///     Deselects a container if it is currently selected
    /// </summary>
    /// <param name="obj">The container to deselect, if it has been selected.</param>
    public static void Deselect(BaseObject obj, bool removeActionEvent = true)
    {
        SelectedObjects.Remove(obj);
        if (BeatmapObjectContainerCollection
                .GetCollectionForType(obj.ObjectType)
                .LoadedContainers.TryGetValue(obj, out var container)
            && container != null)
            container.Selected = false;

        if (removeActionEvent)
            NotifySelectionChanged();
    }

    /// <summary>
    ///     Deselect all selected objects.
    /// </summary>
    public static void DeselectAll(bool removeActionEvent = true)
    {
        foreach (var obj in SelectedObjects.AsValueEnumerable().ToArray()) Deselect(obj, false);
        if (removeActionEvent)
            NotifySelectionChanged();
    }

    /// <summary>
    ///     Can be very taxing. Use sparringly.
    /// </summary>
    internal static void RefreshSelectionMaterial(bool triggersAction = true)
    {
        foreach (var data in SelectedObjects)
        {
            var collection = BeatmapObjectContainerCollection.GetCollectionForType(data.ObjectType);
            if (collection.LoadedContainers.TryGetValue(data, out var con))
            {
                con.SetOutlineColor(instance.selectedColor);
                con.Selected = true;
            }
        }
    }

    #endregion

    #region Manipulation

    /// <summary>
    ///     Deletes and clears the current selection.
    /// </summary>
    public void Delete(bool triggersAction = true)
    {
        if (LoadInitialMap.IsAnyReloadInProgress)
            return;

        var objects = SelectedObjects
            .Where(x =>
                (allowedObjectToEdit[x.ObjectType] & editModeContext.EditingMode) > 0)
            .ToArray();

        if (triggersAction)
        {
            // Inner GLS nodes are stored through one parent group, so delete every selected child with one group replacement action.
            var actions = new List<BeatmapAction>();
            var regularObjects = objects.Where(x => x is not BaseGLSEvent).ToArray();
            if (regularObjects.Length > 0)
            {
                actions.Add(new SelectionDeletedAction(regularObjects));
            }

            var glsEvents = objects.OfType<BaseGLSEvent>().ToArray();
            if (glsEvents.Length > 0)
            {
                var glsCollection = BeatmapObjectContainerCollection.GetCollectionForType<GLSEventGridContainer>(
                    ObjectType.GLSEvent);
                var glsAction = glsCollection.CreateSelectionDeleteAction(glsEvents);
                if (glsAction != null)
                {
                    actions.Add(glsAction);
                }
            }

            if (actions.Count == 1)
            {
                BeatmapActionContainer.AddAction(actions[0], true);
            }
            else if (actions.Count > 1)
            {
                BeatmapActionContainer.AddAction(
                    new ActionCollectionAction(actions, true, true, "Deleted a selection of objects."),
                    true);
            }

            DeselectAll();
            return;
        }

        DeselectAll();
        foreach (var con in objects)
            BeatmapObjectContainerCollection.GetCollectionForType(con.ObjectType).DeleteObject(con, false, false);
    }

    /// <summary>
    ///     Copies the current selection for later Pasting.
    /// </summary>
    /// <param name="cut">Whether or not to delete the original selection after copying them.</param>
    public void Copy(bool cut = false)
    {
        if (LoadInitialMap.IsAnyReloadInProgress)
            return;

        if (!HasSelectedObjects())
            return;

        CopiedObjects.Clear();
        var orderedSelection = BaseObject.InFileOrder(SelectedObjects).ToList();
        var firstJsonTime = orderedSelection.AsValueEnumerable().Min(x => x.JsonTime);
        var clipboardJson = new List<ClipboardJsonObject>(orderedSelection.Count);
        foreach (var data in orderedSelection)
        {
            var collection = BeatmapObjectContainerCollection.GetCollectionForType(data.ObjectType);
            if (collection.LoadedContainers.TryGetValue(data, out var con))
            {
                con.SetOutlineColor(instance.copiedColor);
                con.Selected = true;
            }

            var copy = BeatmapFactory.Clone(data);
            clipboardJson.Add(new ClipboardJsonObject(BeatmapFactory.Clone(data)));

            copy.JsonTime -= firstJsonTime;
            if (copy is BaseSlider slider)
                slider.TailJsonTime -= firstJsonTime;

            CopiedObjects.Add(copy);
        }

        var partialGlsGroup = ClipboardJsonController.CaptureCopiedObjects(clipboardJson);
        if (partialGlsGroup != null)
        {
            partialGlsGroup.JsonTime = 0;
            GLSCommonCommand.RebindGroup(partialGlsGroup);
            CopiedObjects.Add(partialGlsGroup);
        }

        if (cut)
            Delete();
    }

    /// <summary>
    ///     Pastes any copied objects into the map, selecting them immediately.
    /// </summary>
    public void Paste(bool triggersAction = true, bool overwriteSection = false)
    {
        if (LoadInitialMap.IsAnyReloadInProgress)
            return;

        var newObjects = GetNewObjects(CopiedObjects, out var pastedInnerEvents);
        if (newObjects.Count == 0)
            return;

        var pasteOffset = atsc.CurrentJsonTime;
        if (editModeContext.EditingMode != EditingMode.EventBox
            && !CommonBeatmapUtils.TryClampTimeOffset(
                newObjects,
                pasteOffset,
                CommonBeatmapUtils.GetFinalSongJsonTime(atsc),
                out pasteOffset))
        {
            return;
        }

        // A pasted BPM can shorten the remaining song; validate its projected timeline before conflicts or source data are changed.
        if (!CommonBeatmapUtils.TryClampOffsetWhenMovingBpmEvents(
                newObjects,
                atsc,
                true,
                overwriteSection,
                ref pasteOffset,
                out _))
        {
            return;
        }

        var pastesInnerEvents = pastedInnerEvents is { Count: > 0 };
        DeselectAll();

        // Set up stuff that we need
        var pasted = new List<BaseObject>();
        var collections = new Dictionary<ObjectType, BeatmapObjectContainerCollection>();

        // This first loop creates copy of the data to be pasted.
        foreach (var data in newObjects)
        {
            data.JsonTime = pasteOffset + data.JsonTime;
            if (data is BaseSlider slider) slider.TailJsonTime = pasteOffset + slider.TailJsonTime;

            // Generic paste shifts the group but not its owned GLS nodes; recompute node times from the shifted group.
            if (data is BaseEventBoxGroup eventBoxGroup)
            {
                for (var boxIndex = 0; boxIndex < eventBoxGroup.ReadOnlyBoxes.Count; boxIndex++)
                {
                    var box = eventBoxGroup.ReadOnlyBoxes[boxIndex];
                    foreach (var evt in box.ReadOnlyEvents)
                    {
                        evt.EventBoxGroupData = eventBoxGroup;
                        evt.EventBoxData = box;
                        evt.BoxIndex = boxIndex;
                        evt.JsonTime = eventBoxGroup.JsonTime + evt.RelativeJsonTime;
                    }
                }
            }

            if (!collections.TryGetValue(data.ObjectType, out var collection))
            {
                collection = BeatmapObjectContainerCollection.GetCollectionForType(data.ObjectType);
                collections.Add(data.ObjectType, collection);
            }

            pasted.Add(data);
        }

        var totalRemoved = new List<BaseObject>();

        // We remove conflicting objects with our to-be-pasted objects.
        foreach (var (objectType, collection) in collections)
        {
            collection.RemoveConflictingObjects(pasted.Where(x => x.ObjectType == objectType), out var conflicting);
            totalRemoved.AddRange(conflicting);
        }

        // While we're at it, we will also overwrite the entire section if we have to.
        if (overwriteSection)
        {
            var start = (float)short.MaxValue;
            var end = (float)short.MinValue;
            foreach (var beatmapObject in pasted)
            {
                if (start > beatmapObject.SongBpmTime) start = beatmapObject.SongBpmTime;
                if (end < beatmapObject.SongBpmTime) end = beatmapObject.SongBpmTime;
            }

            var types = GetObjectTypesGrouped(pasted);
            var toRemove = new List<(BeatmapObjectContainerCollection, BaseObject)>();
            ForEachObjectBetweenSongBpmTimeByGroup(
                start,
                end,
                types,
                (collection, beatmapObject) =>
                {
                    if (pasted.Contains(beatmapObject)) return;
                    toRemove.Add((collection, beatmapObject));
                });
            foreach (var (collection, beatmapObject) in toRemove)
            {
                collection.DeleteObject(beatmapObject, false, inCollectionOfDeletes: true);
                totalRemoved.Add(beatmapObject);
            }
        }

        // We then spawn our pasted objects into the map and select them.
        foreach (var data in pasted)
        {
            collections[data.ObjectType].SpawnObject(data, false, false, true);
            if (!pastesInnerEvents)
                Select(data, true, false, false);
        }

        // Replacing the open group can clear the provider context, so make the new one the current context if so.
        if (editModeContext.EditingMode == EditingMode.EventBox)
        {
            var pastedGroup = pasted.OfType<BaseEventBoxGroup>().FirstOrDefault();
            if (pastedGroup != null)
            {
                glsEventGridProvider.GroupContext = pastedGroup;
                if (pastesInnerEvents)
                {
                    foreach (var pastedInnerEvent in pastedInnerEvents)
                        Select(pastedInnerEvent, true, false, false);
                }
            }
        }

        RefreshMovedEventsAppearance(SelectedObjects.OfType<BaseEvent>());

        foreach (var collection in collections.Values)
        {
            collection.RefreshPool();

            if (collection is BPMChangeGridContainer con) con.RefreshModifiedBeat();
        }

        if (newObjects.AsValueEnumerable().Any(x => x is BaseRotationEvent)) tracksManager.RefreshTracks();
        if (triggersAction) BeatmapActionContainer.AddAction(new SelectionPastedAction(pasted, totalRemoved));
        OnSelectionPasted?.Invoke(pasted);
        NotifySelectionChanged();

        if (eventPlacement.ObjectContainerCollection.PropagationEditing != EventGridContainer.PropMode.Off)
        {
            eventPlacement.ObjectContainerCollection.PropagationEditing =
                eventPlacement.ObjectContainerCollection.PropagationEditing;
        }

        // Keep successful paste operations silent; failures are reported by their existing error paths.
    }

    // not so elegant but this will do for now
    private HashSet<BaseObject> GetNewObjects(
        HashSet<BaseObject> copiedObjects,
        out List<BaseGLSEvent> pastedInnerEvents)
    {
        pastedInnerEvents = null;
        var selectedType = 0;
        var newObjects = copiedObjects
            .Where(x => x != null)
            .Where(x => (editModeContext.EditingMode & allowedObjectToEdit[x.ObjectType]) > 0)
            .Select(x =>
            {
                selectedType |= (int)x.ObjectType;
                var clone = BeatmapFactory.Clone(x);
                clone.FileOrder = int.MaxValue;
                return clone;
            })
            .ToHashSet(ReferenceIdentityComparer<BaseObject>.Instance);

        var glsMask = (int)ObjectType.GLSColor
            | (int)ObjectType.GLSRotation
            | (int)ObjectType.GLSTranslation
            | (int)ObjectType.GLSFloatFx;

        if ((selectedType & (int)ObjectType.Event) > 0)
        {
            return TryGetModifiedEventOnLanePaste(newObjects);
        }

        if ((selectedType & glsMask) > 0)
        {
            return TryGetModifiedGLSGroupOnLanePaste(newObjects);
        }

        if ((selectedType & (int)ObjectType.GLSEvent) > 0)
        {
            pastedInnerEvents = new List<BaseGLSEvent>();
            return TryGetModifiedGLSEventOnLanePaste(newObjects, pastedInnerEvents);
        }

        return newObjects;
    }

    private HashSet<BaseObject> TryGetModifiedEventOnLanePaste(HashSet<BaseObject> newObjects)
    {
        if (eventPlacement.IsIdle || eventPlacement.QueuedData == null)
        {
            return newObjects;
        }

        if (newObjects.AsValueEnumerable().Any(obj => obj is not BaseEvent))
            return newObjects;
        var offsetTime = eventPlacement.QueuedData.JsonTime - atsc.CurrentJsonTime;

        // Ordinary Basic Events lanes may contain different event types and must retain their lane spacing.
        if (eventGridContainer.PropagationEditing == EventGridContainer.PropMode.Off)
            return GetModifiedBasicEventsOnLanePaste(newObjects, offsetTime);

        var copiedEvents = new HashSet<BaseObject>();

        var expectedType = -1;
        var first = true;
        var isSingleIds = true;
        int[] lightIds = null;
        var hasNullId = false;

        foreach (var obj in newObjects)
        {
            var ev = (BaseEvent)BeatmapFactory.Clone(obj);
            if (first) expectedType = ev.Type;
            if (ev.Type != expectedType) return newObjects;

            ev.Type = eventPlacement.QueuedData.Type;
            ev.JsonTime += offsetTime;

            if (first) lightIds = ev.CustomLightID;

            if (ev.CustomLightID != null)
            {
                if (!first && (lightIds == null || ev.CustomLightID.Length != lightIds.Length)) isSingleIds = false;

                if (!first
                    && lightIds != null
                    && ev.CustomLightID.Length == lightIds.Length
                    && !lightIds.OrderBy(s => s).SequenceEqual(ev.CustomLightID.OrderBy(s => s)))
                    isSingleIds = false;
            }
            else
                hasNullId = true;

            first = false;
            copiedEvents.Add(ev);
        }

        switch (eventGridContainer.PropagationEditing)
        {
            case EventGridContainer.PropMode.Prop when isSingleIds:
            case EventGridContainer.PropMode.Light when hasNullId && isSingleIds:
                {
                    foreach (var ev in copiedEvents.Cast<BaseEvent>())
                    {
                        ev.Type = eventGridContainer.EventTypeToPropagate;
                        ev.CustomLightID = eventPlacement.QueuedData.CustomLightID;
                    }

                    break;
                }
            case EventGridContainer.PropMode.Light when !hasNullId:
                {
                    // Shift through environment lane mappings because raw light IDs are not guaranteed to be contiguous.
                    copiedEvents = GetModifiedLightIdEventsOnLanePaste(copiedEvents, expectedType);

                    break;
                }
            case EventGridContainer.PropMode.Off:
            default:
                break;
        }

        return copiedEvents;
    }

    // Anchor the left-most copied light-ID lane at the hovered Alt+P lane while preserving relative lane offsets.
    private HashSet<BaseObject> GetModifiedLightIdEventsOnLanePaste(
        HashSet<BaseObject> copiedEvents,
        int eventType)
    {
        var destinationEventType = eventGridContainer.EventTypeToPropagate;

        // PastingLightIdEventOntoAllLightsLaneClearsLightId: lane zero is an intentional global-light destination,
        // so clear every copied light ID instead of treating its null queued ID as an unresolved lane mapping.
        // Only affects when pasting in light id mode from a light id lane into the 'all lights' lane.
        if (eventPlacement.QueuedData.CustomLightID is not { Length: > 0 })
        {
            foreach (var copiedEvent in copiedEvents)
            {
                var evt = (BaseEvent)copiedEvent;
                evt.Type = destinationEventType;
                evt.CustomLightID = null;
            }

            return copiedEvents;
        }

        // Resolve an authored target ID only after the global lane has been handled above.
        var targetLightId = eventPlacement.QueuedData.CustomLightID[0];
        var targetLane = labels.LightIDToLane(destinationEventType, targetLightId);
        // Compute the paste anchor only from physical lanes that are actually visible in Alt+P mode.
        var sourceLanes = copiedEvents.AsValueEnumerable()
            .Cast<BaseEvent>()
            .Select(evt => labels.LightIDsToVisibleLane(eventType, evt.CustomLightID))
            .Where(lane => lane >= 0)
            .ToList();
        if (targetLane < 0 || sourceLanes.Count == 0)
        {
            // Preserve copied IDs when either the source or hovered environment lane cannot be resolved.
            return copiedEvents;
        }

        var sourceLane = sourceLanes.Min();
        var laneOffset = targetLane - sourceLane;
        var shiftedEvents = new HashSet<BaseObject>();
        foreach (var evt in copiedEvents.Cast<BaseEvent>())
        {
            // Shift the one displayed node lane; hidden IDs must not affect or survive the visible-lane paste.
            var sourceEventLane = labels.LightIDsToVisibleLane(eventType, evt.CustomLightID);
            if (sourceEventLane < 0) continue;
            var shiftedLightId = labels.LaneToLightID(destinationEventType, sourceEventLane + laneOffset);
            if (shiftedLightId < 0) continue;

            // Keep all pasted nodes on the active propagated event type while applying their shifted light IDs.
            evt.Type = destinationEventType;
            evt.CustomLightID = new[] { shiftedLightId };
            shiftedEvents.Add(evt);
        }

        // Keep the resolved lane anchors visible until Alt+P paste behavior is confirmed at runtime.
        return shiftedEvents;
    }

    // Anchor the earliest left-most copied Basic Event at the hovered beat and lane while preserving all offsets.
    private HashSet<BaseObject> GetModifiedBasicEventsOnLanePaste(HashSet<BaseObject> newObjects, float offsetTime)
    {
        var events = newObjects.AsValueEnumerable().OfType<BaseEvent>().ToList();

        var sourceLanes = events.ToDictionary(evt => evt, labels.EventToLaneId);
        if (sourceLanes.Values.Any(lane => lane < 0))
        {
            // Preserve the previous fallback when an environment does not expose one of the copied event lanes.
            return newObjects;
        }

        var targetLane = labels.EventToLaneId(eventPlacement.QueuedData);
        if (targetLane < 0)
        {
            // Preserve the previous fallback when the hovered lane cannot be resolved from its queued event.
            return newObjects;
        }

        var sourceLane = sourceLanes.Values.Min();
        var laneOffset = targetLane - sourceLane;
        var copiedEvents = new HashSet<BaseObject>();
        foreach (var evt in events)
        {
            var destinationLane = sourceLanes[evt] + laneOffset;
            var destinationType = labels.LaneIdToEventType(destinationLane);
            if (destinationType < 0)
                continue;

            var copy = (BaseEvent)BeatmapFactory.Clone(evt);
            copy.Type = destinationType;
            copy.JsonTime += offsetTime;
            copiedEvents.Add(copy);
        }

        // Keep the computed anchors visible until multi-lane Basic Events paste is confirmed at runtime.
        return copiedEvents;
    }

    // it got really ridiculous
    private HashSet<BaseObject> TryGetModifiedGLSGroupOnLanePaste(HashSet<BaseObject> newObjects)
    {
        var groups = newObjects.AsValueEnumerable()
            .Cast<BaseEventBoxGroup>()
            .Select(x => beatmapRuntimeContext.TrackDefinitions.GetGlsOrDefault(x.ID).Group)
            .Distinct()
            .ToList();
        if (groups.Count != 1) return new HashSet<BaseObject>();

        var oldIdToOrder = beatmapRuntimeContext
            .TrackDefinitions.Gls.Values.AsValueEnumerable()
            .Where(x => groups[0] == x.Group)
            .Select((x, i) => (x, i))
            .ToDictionary(x => x.x.ID, x => x.i);
        var newIdToOrder = beatmapRuntimeContext
            .TrackDefinitions.Gls.Values.AsValueEnumerable()
            .Where(x => glsGroupGridProvider.CurrentGroup == x.Group)
            .Select((x, i) => (x, i))
            .ToDictionary(x => x.x.ID, x => x.i);
        var newOrderToId = beatmapRuntimeContext
            .TrackDefinitions.Gls.Values.AsValueEnumerable()
            .Where(x => glsGroupGridProvider.CurrentGroup == x.Group)
            .Select((x, i) => (x, i))
            .ToDictionary(x => x.i, x => x.x.ID);

        var minOrder = newObjects.AsValueEnumerable().Cast<BaseEventBoxGroup>().Select(x => oldIdToOrder[x.ID]).Min();

        var offsetTime = 0f;
        var offsetOrder = 0;
        if (!glsGroupColorPlacement.IsIdle && glsGroupColorPlacement.QueuedData != null)
        {
            offsetTime = glsGroupColorPlacement.QueuedData.JsonTime - atsc.CurrentJsonTime;
            offsetOrder = newIdToOrder[glsGroupColorPlacement.QueuedData.ID] - minOrder;
        }
        else if (!glsGroupRotationPlacement.IsIdle && glsGroupRotationPlacement.QueuedData != null)
        {
            offsetTime = glsGroupRotationPlacement.QueuedData.JsonTime - atsc.CurrentJsonTime;
            offsetOrder = newIdToOrder[glsGroupRotationPlacement.QueuedData.ID] - minOrder;
        }
        else if (!glsGroupTranslationPlacement.IsIdle && glsGroupTranslationPlacement.QueuedData != null)
        {
            offsetTime = glsGroupTranslationPlacement.QueuedData.JsonTime - atsc.CurrentJsonTime;
            offsetOrder = newIdToOrder[glsGroupTranslationPlacement.QueuedData.ID] - minOrder;
        }
        else if (!glsGroupFloatFXPlacement.IsIdle && glsGroupFloatFXPlacement.QueuedData != null)
        {
            offsetTime = glsGroupFloatFXPlacement.QueuedData.JsonTime - atsc.CurrentJsonTime;
            offsetOrder = newIdToOrder[glsGroupFloatFXPlacement.QueuedData.ID] - minOrder;
        }

        var newGls = new HashSet<BaseObject>();
        foreach (var obj in newObjects.Cast<BaseEventBoxGroup>())
        {
            if (!newOrderToId.TryGetValue(oldIdToOrder[obj.ID] + offsetOrder, out var newId)) continue;
            var trackDefinition = beatmapRuntimeContext.TrackDefinitions.GetGlsOrDefault(newId);
            switch (obj)
            {
                case BaseLightColorEventBoxGroup:
                    if (!trackDefinition.ColorTrack) continue;
                    break;
                case ILightTransformEventBoxGroup transformGroup:
                    if (!transformGroup.GetEnabledAxes(trackDefinition).Any(x => x)) continue;
                    break;
                case BaseVfxEventEventBoxGroup:
                    if (!trackDefinition.FloatFXTrack) continue;
                    break;
            }

            obj.ID = newId;
            obj.JsonTime += offsetTime;
            newGls.Add(obj);
        }

        return newGls;
    }

    private HashSet<BaseObject> TryGetModifiedGLSEventOnLanePaste(
        HashSet<BaseObject> newObjects,
        List<BaseGLSEvent> pastedInnerEvents)
    {
        var firstObject = newObjects.First();

        var context = glsEventGridProvider.GroupContext;
        if ((firstObject is BaseLightColorBase && context is not BaseLightColorEventBoxGroup)
            || (firstObject is BaseLightRotationBase && context is not BaseLightRotationEventBoxGroup)
            || (firstObject is BaseLightTranslationBase && context is not BaseLightTranslationEventBoxGroup)
            || (firstObject is BaseFxEventFloat && context is not BaseVfxEventEventBoxGroup))
        {
            return new HashSet<BaseObject>();
        }

        var newGroup = BeatmapFactory.Clone(context);

        var minOrder = newObjects.AsValueEnumerable().Cast<BaseGLSEvent>().Select(x => x.BoxIndex).Min();

        var offsetTime = 0f;
        BaseGLSEvent pastePlacement = null;
        if (!glsEventColorPlacement.IsIdle && glsEventColorPlacement.QueuedData != null)
        {
            pastePlacement = glsEventColorPlacement.QueuedData;
        }
        else if (!glsEventRotationPlacement.IsIdle && glsEventRotationPlacement.QueuedData != null)
        {
            pastePlacement = glsEventRotationPlacement.QueuedData;
        }
        else if (!glsEventTranslationPlacement.IsIdle && glsEventTranslationPlacement.QueuedData != null)
        {
            pastePlacement = glsEventTranslationPlacement.QueuedData;
        }
        else if (!glsEventFloatFXPlacement.IsIdle && glsEventFloatFXPlacement.QueuedData != null)
        {
            pastePlacement = glsEventFloatFXPlacement.QueuedData;
        }

        var destinationBoxIndex = minOrder;
        if (pastePlacement != null)
        {
            offsetTime = pastePlacement.RelativeJsonTime;
            destinationBoxIndex = pastePlacement.BoxIndex;
        }

        // materialize a hovered ghost before applying lane offsets.
        if (destinationBoxIndex < 0
            && !GLSCommonCommand.TryMaterializeAutomaticAxisLane(
                newGroup,
                pastePlacement.EventBoxData,
                out _,
                out destinationBoxIndex))
        {
            return new HashSet<BaseObject>();
        }

        var sourceGroups = newObjects
            .Cast<BaseGLSEvent>()
            .Select(evt => evt.EventBoxGroupData)
            .Distinct()
            .ToList();
        if (sourceGroups.Count == 1
            && sourceGroups[0] != null
            && newObjects.Cast<BaseGLSEvent>().Select(evt => evt.BoxIndex).Distinct().Count() > 1)
        {
            return MergeGLSEventsByFilter(
                newObjects,
                newGroup,
                sourceGroups[0],
                offsetTime,
                pastePlacement != null ? destinationBoxIndex : null,
                pastedInnerEvents);
        }

        var offsetOrder = destinationBoxIndex - minOrder;

        var sourceJsonTime = newObjects.AsValueEnumerable().Cast<BaseGLSEvent>().Min(x => x.JsonTime);
        var latestJsonTime = newObjects.AsValueEnumerable().Max(obj => obj.JsonTime);
        var maximumAnchor = CommonBeatmapUtils.GetFinalSongJsonTime(atsc) - context.JsonTime
            - (latestJsonTime - sourceJsonTime);
        if (maximumAnchor < 0f)
            return new HashSet<BaseObject>();
        offsetTime = Mathf.Min(offsetTime, maximumAnchor);

        // i have never been so disgusted by this
        foreach (var obj in newObjects.Cast<BaseGLSEvent>())
        {
            var boxIndex = obj.BoxIndex + offsetOrder;
            if (boxIndex < 0 || boxIndex >= newGroup.ReadOnlyBoxes.Count)
                continue;

            // Rebind before setting JsonTime because BaseGLSEvent.RecomputeSongBpmTime uses EventBoxGroupData.
            obj.EventBoxGroupData = newGroup;
            obj.EventBoxData = newGroup.ReadOnlyBoxes[boxIndex];
            obj.BoxIndex = boxIndex;

            // Preserve each copied node's spacing from the earliest copied node while targeting the hovered absolute group time.
            var copiedRelativeTime = obj.JsonTime - sourceJsonTime;
            obj.RelativeJsonTime = Mathf.Max(0f, offsetTime + copiedRelativeTime);
            // BaseGLSEvent owns its absolute time through its destination group and relative time; recompute after rebinding instead of assigning JsonTime directly.
            obj.RecomputeSongBpmTime();
            if (obj.JsonTime < newGroup.JsonTime)
                continue;

            var destinationBox = newGroup.ReadOnlyBoxes[boxIndex];
            destinationBox.SetEvents(destinationBox.ReadOnlyEvents
                .Where(existing => Mathf.Abs(existing.RelativeJsonTime - obj.RelativeJsonTime)
                    >= BeatmapObjectContainerCollection.Epsilon)
                .Append(obj)
                .OrderBy(evt => evt.RelativeJsonTime)
                .ToArray());
            pastedInnerEvents.Add(obj);
        }

        newGroup.JsonTime = context.JsonTime - atsc.CurrentJsonTime;
        GLSCommonCommand.RebindGroup(newGroup);
        var result = new HashSet<BaseObject> { newGroup };
        return result;
    }

    private HashSet<BaseObject> MergeGLSEventsByFilter(
        HashSet<BaseObject> newObjects,
        BaseEventBoxGroup destinationGroup,
        BaseEventBoxGroup sourceGroup,
        float pasteRelativeJsonTime,
        int? hoveredDestinationBoxIndex,
        List<BaseGLSEvent> pastedInnerEvents)
    {
        var selectedEvents = newObjects.Cast<BaseGLSEvent>().ToList();
        var sourceJsonTime = selectedEvents.Min(evt => evt.JsonTime);
        destinationGroup.CustomData = sourceGroup.CustomData?.Clone();

        switch (destinationGroup)
        {
            case BaseLightColorEventBoxGroup destinationColor
                when sourceGroup is BaseLightColorEventBoxGroup:
                destinationColor.Boxes = MergeEventBoxes<BaseLightColorEventBox>(
                    destinationColor.Boxes,
                    sourceGroup,
                    selectedEvents,
                    sourceJsonTime,
                    pasteRelativeJsonTime,
                    hoveredDestinationBoxIndex,
                    pastedInnerEvents);
                break;
            case BaseLightRotationEventBoxGroup destinationRotation
                when sourceGroup is BaseLightRotationEventBoxGroup:
                destinationRotation.Boxes = MergeEventBoxes<BaseLightRotationEventBox>(
                    destinationRotation.Boxes,
                    sourceGroup,
                    selectedEvents,
                    sourceJsonTime,
                    pasteRelativeJsonTime,
                    hoveredDestinationBoxIndex,
                    pastedInnerEvents);
                break;
            case BaseLightTranslationEventBoxGroup destinationTranslation
                when sourceGroup is BaseLightTranslationEventBoxGroup:
                destinationTranslation.Boxes = MergeEventBoxes<BaseLightTranslationEventBox>(
                    destinationTranslation.Boxes,
                    sourceGroup,
                    selectedEvents,
                    sourceJsonTime,
                    pasteRelativeJsonTime,
                    hoveredDestinationBoxIndex,
                    pastedInnerEvents);
                break;
            case BaseVfxEventEventBoxGroup destinationVfx
                when sourceGroup is BaseVfxEventEventBoxGroup sourceVfx:
                destinationVfx.Type = sourceVfx.Type;
                destinationVfx.Boxes = MergeEventBoxes<BaseVfxEventEventBox>(
                    destinationVfx.Boxes,
                    sourceGroup,
                    selectedEvents,
                    sourceJsonTime,
                    pasteRelativeJsonTime,
                    hoveredDestinationBoxIndex,
                    pastedInnerEvents);
                break;
            default:
                return new HashSet<BaseObject>();
        }

        destinationGroup.JsonTime = glsEventGridProvider.GroupContext.JsonTime - atsc.CurrentJsonTime;
        GLSCommonCommand.RebindGroup(destinationGroup);
        return new HashSet<BaseObject> { destinationGroup };
    }

    private static List<TBox> MergeEventBoxes<TBox>(
        List<TBox> destinationBoxes,
        BaseEventBoxGroup sourceGroup,
        IReadOnlyList<BaseGLSEvent> selectedEvents,
        float sourceJsonTime,
        float pasteRelativeJsonTime,
        int? hoveredDestinationBoxIndex,
        List<BaseGLSEvent> pastedInnerEvents)
        where TBox : BaseEventBox
    {
        var laneOffset = hoveredDestinationBoxIndex.HasValue
            ? hoveredDestinationBoxIndex.Value - selectedEvents.Min(evt => evt.BoxIndex)
            : 0;
        foreach (var selectedBoxEvents in selectedEvents.GroupBy(evt => evt.BoxIndex).OrderBy(group => group.Key))
        {
            if (selectedBoxEvents.Key < 0 || selectedBoxEvents.Key >= sourceGroup.ReadOnlyBoxes.Count)
            {
                continue;
            }

            var sourceBox = sourceGroup.ReadOnlyBoxes[selectedBoxEvents.Key] as TBox;
            if (sourceBox == null)
            {
                continue;
            }

            var destinationBoxIndex = hoveredDestinationBoxIndex.HasValue
                ? selectedBoxEvents.Key + laneOffset
                : destinationBoxes.FindIndex(box => HaveSameFilterLane(box, sourceBox));
            if (hoveredDestinationBoxIndex.HasValue
                && (destinationBoxIndex < 0 || destinationBoxIndex >= destinationBoxes.Count))
            {
                continue;
            }

            var pastedEvents = selectedBoxEvents.ToArray();
            pastedInnerEvents.AddRange(pastedEvents);
            for (var eventIndex = 0; eventIndex < pastedEvents.Length; eventIndex++)
            {
                var pastedEvent = pastedEvents[eventIndex];
                pastedEvent.RelativeJsonTime = Mathf.Max(
                    0f,
                    pasteRelativeJsonTime + pastedEvent.JsonTime - sourceJsonTime);
            }

            var mergedBox = (TBox)sourceBox.Clone();
            if (hoveredDestinationBoxIndex.HasValue)
            {
                // A hover changes the target lane, while the destination filter and axis still define that lane.
                mergedBox.IndexFilter = (BaseIndexFilter)destinationBoxes[destinationBoxIndex].IndexFilter.Clone();
                if (mergedBox is BaseLightTransformEventBox mergedTransform
                    && destinationBoxes[destinationBoxIndex] is BaseLightTransformEventBox destinationTransform)
                {
                    mergedTransform.Axis = destinationTransform.Axis;
                }
            }
            var mergedEvents = destinationBoxIndex >= 0
                ? destinationBoxes[destinationBoxIndex].ReadOnlyEvents
                    .Where(existingEvent => !pastedEvents.Any(pastedEvent =>
                        Mathf.Abs(existingEvent.RelativeJsonTime - pastedEvent.RelativeJsonTime)
                        < BeatmapObjectContainerCollection.Epsilon))
                    .Concat(pastedEvents)
                    .OrderBy(evt => evt.RelativeJsonTime)
                    .ToArray()
                : pastedEvents.OrderBy(evt => evt.RelativeJsonTime).ToArray();
            mergedBox.SetEvents(mergedEvents);

            if (destinationBoxIndex >= 0)
            {
                destinationBoxes[destinationBoxIndex] = mergedBox;
            }
            else
            {
                destinationBoxes.Add(mergedBox);
            }
        }

        return destinationBoxes;
    }

    private static bool HaveSameFilterLane(BaseEventBox left, BaseEventBox right)
    {
        var leftFilter = left.IndexFilter;
        var rightFilter = right.IndexFilter;
        return left.GetAxis() == right.GetAxis()
            && leftFilter.Type == rightFilter.Type
            && leftFilter.Param0 == rightFilter.Param0
            && leftFilter.Param1 == rightFilter.Param1
            && leftFilter.Reverse == rightFilter.Reverse
            && leftFilter.Chunks == rightFilter.Chunks
            && leftFilter.Random == rightFilter.Random
            && leftFilter.Seed == rightFilter.Seed
            && Mathf.Approximately(leftFilter.Limit, rightFilter.Limit)
            && leftFilter.LimitAffectsType == rightFilter.LimitAffectsType;
    }

    public void MoveSelection(float beats, bool snapObjects = false)
    {
        if (LoadInitialMap.IsAnyReloadInProgress)
            return;

        // GLS inner events cannot exist before the zero offset of their event box group; reject the whole shift atomically.
        if (SelectedObjects.AsValueEnumerable().OfType<BaseGLSEvent>().Any(evt => evt.RelativeJsonTime + beats < 0f))
        {
            return;
        }

        var finalJsonTime = CommonBeatmapUtils.GetFinalSongJsonTime(atsc);
        if (!CommonBeatmapUtils.TryClampTimeOffset(SelectedObjects, beats, finalJsonTime, out var boundedBeats)
            || boundedBeats == 0f)
        {
            return;
        }
        if (!CommonBeatmapUtils.TryClampOffsetWhenMovingBpmEvents(SelectedObjects, atsc, false, false, ref boundedBeats, out var changesTempo))
            return;
        snapObjects &= boundedBeats == beats && !changesTempo;
        beats = boundedBeats;

        var actions = new List<BeatmapAction>();
        var originalObjects = new List<BaseObject>();
        var editedObjects = new List<BaseObject>();

        // GLS inner events are owned by their parent group; index source references once before cloning that group.
        var selectedGlsGroups = GLSEventLookupIndex.GroupSelectedEvents(SelectedObjects);
        foreach (var groupEntry in selectedGlsGroups)
        {
            var originalGroup = groupEntry.Key;
            var groupEvents = groupEntry.Value;
            var editedGroup = BeatmapFactory.Clone(originalGroup);
            var sourceIndex = new GLSEventLookupIndex(originalGroup);
            var editedSelectedGlsEvents = new List<BaseGLSEvent>(groupEvents.Count);

            foreach (var originalEvent in groupEvents)
            {
                if (!sourceIndex.TryGetCloneEvent(
                        originalEvent,
                        editedGroup,
                        out _,
                        out var editedEvent))
                {
                    continue;
                }

                editedEvent.RelativeJsonTime += beats;
                // A near-grid audio endpoint must not snap an otherwise valid GLS node beyond the song.
                if (snapObjects)
                    editedEvent.RelativeJsonTime = SnapTimeToCurrentGridWithinJsonPrecision(
                        editedEvent.RelativeJsonTime, 0f, finalJsonTime - editedGroup.JsonTime);
                editedEvent.JsonTime = editedGroup.JsonTime + editedEvent.RelativeJsonTime;
                editedSelectedGlsEvents.Add(editedEvent);
            }

            // Shifting selected nodes can change overall order or create equal-beat conflicts.
            // SetEvents resolves both before the modified group is applied.
            foreach (var box in editedGroup.ReadOnlyBoxes)
            {
                box.SetEvents(box.ReadOnlyEvents.ToArray());
            }
            actions.Add(new BeatmapGLSEventBoxModifiedAction(
                editedGroup,
                originalGroup,
                "Shifted GLS events.",
                originalSelectedEvents: groupEvents,
                editedSelectedEvents: editedSelectedGlsEvents));
        }

        foreach (var original in SelectedObjects.AsValueEnumerable().Where(obj => obj is not BaseGLSEvent))
        {
            var edited = BeatmapFactory.Clone(original);

            edited.JsonTime += beats;

            // Snap the destination; snapping the delta preserves source-time drift.
            if (snapObjects)
            {
                CommonBeatmapUtils.GetJsonTimeRange(original, out var start, out var end);
                edited.JsonTime = SnapTimeToCurrentGridWithinJsonPrecision(edited.JsonTime,
                    original.JsonTime - start, finalJsonTime - (end - original.JsonTime));
            }

            if (edited is BaseSlider slider)
            {
                slider.TailJsonTime += beats;
                if (snapObjects)
                {
                    slider.TailJsonTime = SnapTimeToCurrentGridWithinJsonPrecision(slider.TailJsonTime, 0f, finalJsonTime);
                }
            }

            editedObjects.Add(edited);
            originalObjects.Add(original);
        }

        RefreshMovedEventsAppearance(SelectedObjects.OfType<BaseEvent>());
        if (editedObjects.Count > 0)
        {
            actions.Add(new BeatmapObjectModifiedCollectionAction(
                editedObjects,
                originalObjects,
                "Shifted a selection of objects."));
        }

        if (actions.Count == 1)
        {
            BeatmapActionContainer.AddAction(actions[0], true);
        }
        else if (actions.Count > 1)
        {
            BeatmapActionContainer.AddAction(
                new ActionCollectionAction(actions, true, true, "Shifted a selection of objects."),
                true);
        }
    }

    // Snap only offsets representable by the configured JSON precision.
    private float SnapTimeToCurrentGridWithinJsonPrecision(float jsonTime, float minimumJsonTime, float maximumJsonTime)
    {
        // Authored objects break exact ties backward; this runtime lacks MidpointRounding.ToZero.
        var scaledGridTime = jsonTime * (double)atsc.GridMeasureSnapping;
        var roundedGridIndex = Math.Sign(scaledGridTime)
            * Math.Ceiling(Math.Abs(scaledGridTime) - 0.5d);
        var snappedJsonTime = (float)(roundedGridIndex / atsc.GridMeasureSnapping);
        return snappedJsonTime >= minimumJsonTime && snappedJsonTime <= maximumJsonTime
            && Mathf.Abs(jsonTime - snappedJsonTime) <= BeatmapObjectContainerCollection.Epsilon
            ? snappedJsonTime
            : jsonTime;
    }

    public void ShiftSelection(int leftRight, int upDown)
    {
        if (LoadInitialMap.IsAnyReloadInProgress)
            return;

        // GLS events are owned by their parent group, so move them between box lanes through one rebuilt group per selection.
        var shiftedGlsEvents = new List<BaseGLSEvent>();
        var glsActions = CreateShiftedGlsEventActions(leftRight, shiftedGlsEvents);
        var editedObjects = SelectedObjects
            .Where(original => original is not BaseGLSEvent)
            .AsParallel()
            .Select(original =>
            {
                var edited = BeatmapFactory.Clone(original);
                if (edited is BaseNote note)
                {
                    if (note.CustomCoordinate != null && note.CustomCoordinate.IsArray)
                        ShiftCustomCoordinates(note, leftRight, upDown);
                    else
                    {
                        var outsideVanillaBounds = false;
                        if (note.PosX >= 1000)
                        {
                            note.PosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (note.PosX < 1000) note.PosX = 1000;
                        }
                        else if (note.PosX <= -1000)
                        {
                            note.PosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (note.PosX > -1000) note.PosX = -1000;
                        }
                        else
                        {
                            note.PosX += leftRight;
                            if (Settings.Instance.VanillaOnlyShift)
                                note.PosX = Mathf.Clamp(note.PosX, 0, 3);
                            else if (note.PosX < 0 || note.PosX > 3) outsideVanillaBounds = true;
                        }

                        note.PosY += upDown;
                        if (Settings.Instance.VanillaOnlyShift)
                            note.PosY = Mathf.Clamp(note.PosY, 0, 2);
                        else if (note.PosY < 0 || note.PosY > 2) outsideVanillaBounds = true;

                        if (outsideVanillaBounds)
                        {
                            note.CustomCoordinate = new Vector2(note.PosX - 2f, note.PosY);
                            note.PosX = note.PosY = 0;
                        }
                    }
                }
                else if (edited is BaseObstacle obstacle)
                {
                    if (obstacle.CustomCoordinate != null && obstacle.CustomCoordinate.IsArray)
                        ShiftCustomCoordinates(obstacle, leftRight, upDown);
                    else
                    {
                        if (obstacle.PosX >= 1000)
                        {
                            obstacle.PosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (obstacle.PosX < 1000) obstacle.PosX = 1000;
                        }
                        else if (obstacle.PosX <= -1000)
                        {
                            obstacle.PosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (obstacle.PosX > -1000) obstacle.PosX = -1000;
                        }
                        else
                            obstacle.PosX += leftRight;
                    }
                }
                else if (edited is BaseLightColorEventBoxGroup colorGroup)
                {
                    var sourceTrack = beatmapRuntimeContext.TrackDefinitions.GetGlsOrDefault(colorGroup.ID);
                    var colorTrackIds = beatmapRuntimeContext.TrackDefinitions.Gls
                        .Where(entry => entry.Value.ColorTrack && entry.Value.Group == sourceTrack.Group)
                        .Select(entry => entry.Key)
                        .ToArray();
                    var sourceIndex = Array.IndexOf(colorTrackIds, colorGroup.ID);
                    if (sourceIndex >= 0 && colorTrackIds.Length > 0)
                    {
                        var destinationIndex = Mathf.Clamp(sourceIndex + leftRight, 0, colorTrackIds.Length - 1);
                        colorGroup.ID = colorTrackIds[destinationIndex];
                        GLSCommonCommand.RebindGroup(colorGroup);
                    }
                }
                else if (edited is BaseEvent e)
                {
                    var events = eventPlacement.ObjectContainerCollection;
                    if (eventPlacement.ObjectContainerCollection.PropagationEditing
                        == EventGridContainer.PropMode.Light)
                    {
                        var max = events.TypeToManager[events.EventTypeToPropagate]
                                .LaneToLightID
                                .Count
                            - 1;

                        var curLane = e.CustomLightID is { Length: > 0 }
                            ? labels.LightIDToLane(e.Type, e.CustomLightID[0])
                            : -1;
                        var newLane = Math.Min(curLane + leftRight, max);
                        if (newLane < 0)
                            e.CustomLightID = null;
                        else
                        {
                            var newId = labels.LaneToLightID(e.Type, newLane);
                            e.CustomLightID = new[] { newId };
                        }
                    }
                    else if (eventPlacement.ObjectContainerCollection.PropagationEditing
                        == EventGridContainer.PropMode.Prop)
                    {
                        var oldId = (e.CustomLightID != null
                                ? labels.LightIdsToPropId(events.EventTypeToPropagate, e.CustomLightID)
                                : null)
                            ?? -1;
                        var max = events.TypeToManager[events.EventTypeToPropagate]
                            .LaneToLightIDs
                            .Count;
                        var newId = Math.Min(oldId + leftRight, max - 1);

                        if (newId < 0)
                            e.CustomLightID = null;
                        else
                            e.CustomLightID = labels.PropIdToLightIds(events.EventTypeToPropagate, newId);
                    }
                    else
                    {
                        var oldType = e.Type;

                        var modified = labels.EventTypeToLaneId(e.Type);

                        modified += leftRight;

                        if (modified < 0) modified = 0;

                        var laneCount = labels.MaxLaneId();

                        if (modified > laneCount) modified = laneCount;

                        e.Type = labels.LaneIdToEventType(modified);

                        if (e.CustomLightID is { Length: > 0 })
                        {
                            var editorID = labels.LightIDToLane(oldType, e.CustomLightID[0]);
                            e.CustomLightID = new[] { labels.LaneToLightID(e.Type, editorID) };
                        }

                    }

                    if (original.CustomData?.Count <= 0) original.CustomData = null;
                }
                else if (edited is BaseSlider slider)
                {
                    var headOutsideVanillaBounds = false;
                    if (slider.CustomCoordinate != null && slider.CustomCoordinate.IsArray)
                        ShiftCustomCoordinates(slider, leftRight, upDown);
                    else
                    {
                        if (slider.PosX >= 1000)
                        {
                            slider.PosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (slider.PosX < 1000) slider.PosX = 1000;
                        }
                        else if (slider.PosX <= -1000)
                        {
                            slider.PosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (slider.PosX > -1000) slider.PosX = -1000;
                        }
                        else
                        {
                            slider.PosX += leftRight;
                            if (Settings.Instance.VanillaOnlyShift)
                                slider.PosX = Mathf.Clamp(slider.PosX, 0, 3);
                            else if (slider.PosY < 0 || slider.PosY > 2) headOutsideVanillaBounds = true;
                        }

                        slider.PosY += upDown;
                        if (Settings.Instance.VanillaOnlyShift)
                            slider.PosY = Mathf.Clamp(slider.PosY, 0, 2);
                        else if (slider.PosY < 0 || slider.PosY > 2) headOutsideVanillaBounds = true;

                        if (headOutsideVanillaBounds)
                        {
                            slider.CustomCoordinate = new Vector2(slider.PosX + 1f, slider.PosY);
                            slider.PosX = slider.PosY = 0;
                        }
                    }

                    var tailOutsideVanillaBounds = false;
                    if (slider.CustomTailCoordinate != null && slider.CustomTailCoordinate.IsArray)
                        ShiftCustomTailCoordinates(slider, leftRight, upDown);
                    else
                    {
                        if (slider.TailPosX >= 1000)
                        {
                            slider.TailPosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (slider.TailPosX < 1000) slider.TailPosX = 1000;
                        }
                        else if (slider.TailPosX <= -1000)
                        {
                            slider.TailPosX += Mathf.RoundToInt(1f / atsc.GridMeasureSnapping * 1000 * leftRight);
                            if (slider.TailPosX > -1000) slider.TailPosX = -1000;
                        }
                        else
                        {
                            slider.TailPosX += leftRight;
                            if (Settings.Instance.VanillaOnlyShift)
                                slider.TailPosX = Mathf.Clamp(slider.TailPosX, 0, 3);
                        }

                        slider.TailPosY += upDown;
                        if (Settings.Instance.VanillaOnlyShift)
                            slider.TailPosY = Mathf.Clamp(slider.TailPosY, 0, 2);
                        else if (slider.PosY < 0 || slider.PosY > 2) tailOutsideVanillaBounds = true;

                        if (tailOutsideVanillaBounds)
                        {
                            slider.CustomTailCoordinate = new Vector2(slider.TailPosX + 1f, slider.TailPosY);
                            slider.TailPosX = slider.TailPosY = 0;
                        }
                    }
                }

                edited.SaveCustom();

                return edited;
            })
            .ToList();

        var originalObjects = SelectedObjects.AsValueEnumerable().Where(original => original is not BaseGLSEvent).ToList();

        // Keep ordinary grid shifts and GLS lane shifts in one undo step when both are selected together.
        if (editedObjects.Count > 0)
        {
            glsActions.Add(new BeatmapObjectModifiedCollectionAction(
                editedObjects,
                originalObjects,
                "Shifted a selection of objects."));
        }

        if (glsActions.Count == 1)
        {
            BeatmapActionContainer.AddAction(glsActions[0], true);
        }
        else if (glsActions.Count > 1)
        {
            BeatmapActionContainer.AddAction(
                new ActionCollectionAction(glsActions, true, true, "Shifted a selection of objects."),
                true);
        }

        // Replacing a parent group recreates its inner nodes and clears selection, so restore the moved node instances.
        foreach (var shiftedGlsEvent in shiftedGlsEvents)
        {
            Select(shiftedGlsEvent, true, false, false);
        }

        if (shiftedGlsEvents.Count > 0)
            NotifySelectionChanged();
        // Spatial lane shifts do not change object time or rotation, so existing track attachments remain valid.
    }

    private List<BeatmapAction> CreateShiftedGlsEventActions(
        int laneOffset,
        List<BaseGLSEvent> shiftedGlsEvents)
    {
        var actions = new List<BeatmapAction>();
        if (laneOffset == 0) return actions;

        // Resolve every selected source reference once before mutable lane lists reorder the cloned events.
        var selectedGlsGroups = GLSEventLookupIndex.GroupSelectedEvents(SelectedObjects);
        foreach (var groupEntry in selectedGlsGroups)
        {
            var originalGroup = groupEntry.Key;
            var groupEvents = groupEntry.Value;
            var editedGroup = BeatmapFactory.Clone(originalGroup);
            var sourceIndex = new GLSEventLookupIndex(originalGroup);
            var eventsByBox = new Dictionary<BaseEventBox, List<BaseGLSEvent>>(editedGroup.ReadOnlyBoxes.Count + 1);
            for (var boxIndex = 0; boxIndex < editedGroup.ReadOnlyBoxes.Count; boxIndex++)
            {
                var box = editedGroup.ReadOnlyBoxes[boxIndex];
                var events = box.ReadOnlyEvents;
                var copiedEvents = new List<BaseGLSEvent>(events.Count);
                for (var eventIndex = 0; eventIndex < events.Count; eventIndex++)
                {
                    copiedEvents.Add(events[eventIndex]);
                }

                eventsByBox.Add(box, copiedEvents);
            }

            var useDisplayedLanes = ReferenceEquals(glsEventGridProvider.GroupContext, originalGroup);
            var displayedLaneCount = useDisplayedLanes
                ? glsEventGridProvider.DisplayedLaneCount
                : editedGroup.ReadOnlyBoxes.Count;
            if (displayedLaneCount == 0)
            {
                continue;
            }

            var displayedToEditedBox = new BaseEventBox[displayedLaneCount];
            for (var displayedLane = 0; displayedLane < displayedLaneCount; displayedLane++)
            {
                var authoredBoxIndex = useDisplayedLanes
                    ? glsEventGridProvider.GetAuthoredBoxIndex(displayedLane)
                    : displayedLane;
                displayedToEditedBox[displayedLane] = authoredBoxIndex >= 0
                    ? editedGroup.ReadOnlyBoxes[authoredBoxIndex]
                    : null;
            }

            var eventsToShift = new List<(BaseEventBox SourceBox, int SourceDisplayLane, BaseGLSEvent EditedEvent)>(groupEvents.Count);
            foreach (var originalEvent in groupEvents)
            {
                if (!sourceIndex.TryGetCloneEvent(
                        originalEvent,
                        editedGroup,
                        out var location,
                        out var editedEvent)
                    || location.BoxIndex >= editedGroup.ReadOnlyBoxes.Count)
                {
                    continue;
                }

                var sourceDisplayLane = useDisplayedLanes
                    ? glsEventGridProvider.GetDisplayedLaneIndex(location.BoxIndex)
                    : location.BoxIndex;
                eventsToShift.Add((editedGroup.ReadOnlyBoxes[location.BoxIndex], sourceDisplayLane, editedEvent));
            }

            var changed = false;
            foreach (var (sourceBox, sourceDisplayLane, editedEvent) in eventsToShift)
            {
                var destinationDisplayLane = Mathf.Clamp(
                    sourceDisplayLane + laneOffset,
                    0,
                    displayedLaneCount - 1);
                if (destinationDisplayLane == sourceDisplayLane)
                {
                    continue;
                }

                var destinationBox = displayedToEditedBox[destinationDisplayLane];
                if (destinationBox == null)
                {
                    if (!glsEventGridProvider.TryGetDisplayedBox(destinationDisplayLane, out var displayBox)
                        || !GLSCommonCommand.TryMaterializeAutomaticAxisLane(
                            editedGroup,
                            displayBox,
                            out destinationBox,
                            out _))
                    {
                        continue;
                    }

                    displayedToEditedBox[destinationDisplayLane] = destinationBox;
                    eventsByBox.Add(destinationBox, new List<BaseGLSEvent>());
                }

                eventsByBox[sourceBox].Remove(editedEvent);
                eventsByBox[destinationBox].Add(editedEvent);
                changed = true;
            }

            if (!changed)
                continue;

            // A group replacement clears all child selection, including selected nodes already at a lane boundary.
            foreach (var (_, _, editedEvent) in eventsToShift)
            {
                shiftedGlsEvents.Add(editedEvent);
            }

            // Write each mutable lane once before stable axis sorting and shared ownership finalization.
            for (var boxIndex = 0; boxIndex < editedGroup.ReadOnlyBoxes.Count; boxIndex++)
            {
                var box = editedGroup.ReadOnlyBoxes[boxIndex];
                // Sort the owned mutable lane buffer in place before serializing it back to the cloned event box.
                var boxEvents = eventsByBox[box];
                boxEvents.Sort(static (left, right) => left.RelativeJsonTime.CompareTo(right.RelativeJsonTime));
                box.SetEvents(boxEvents.ToArray());
            }

            GLSCommonCommand.RebindGroup(editedGroup);
            editedGroup.PruneEmptyAutomaticAxisLanes();
            actions.Add(new BeatmapGLSEventBoxModifiedAction(
                editedGroup,
                originalGroup,
                "Shifted GLS events between filter lanes."));
        }

        return actions;
    }

    private void ShiftCustomCoordinates(BaseGrid gridObject, int leftRight, int upDown)
    {
        var position = new Vector2(gridObject.PosX - 2f, gridObject.PosY);
        if (gridObject.CustomCoordinate[0].IsNumber) position.x = gridObject.CustomCoordinate[0];
        if (gridObject.CustomCoordinate[1].IsNumber) position.y = gridObject.CustomCoordinate[1];

        gridObject.CustomCoordinate = new Vector2(
            position.x + (1f / atsc.GridMeasureSnapping * leftRight),
            position.y + (1f / atsc.GridMeasureSnapping * upDown));
    }

    private void ShiftCustomTailCoordinates(BaseSlider slider, int leftRight, int upDown)
    {
        var tailPosition = new Vector2(slider.TailPosX - 2f, slider.TailPosY);
        if (slider.CustomTailCoordinate[0].IsNumber) tailPosition.x = slider.CustomTailCoordinate[0];
        if (slider.CustomTailCoordinate[1].IsNumber) tailPosition.y = slider.CustomTailCoordinate[1];

        slider.CustomTailCoordinate = new Vector2(
            tailPosition.x + (1f / atsc.GridMeasureSnapping * leftRight),
            tailPosition.y + (1f / atsc.GridMeasureSnapping * upDown));
    }

    #endregion
}
