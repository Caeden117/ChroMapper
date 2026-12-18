using System.Collections.Generic;
using Beatmap.Base;
using Beatmap.Base.Customs;
using Beatmap.Containers;
using UnityEngine;

public class CustomEventPlacement : BasePlacement<BaseCustomEvent, CustomEventContainer, CustomEventGridContainer>
{
    private readonly List<TextAsset> customEventDataPresets = new();
    private PlacementProvider activeProvider;
    public override bool CanClickAndDrag => false;

    public override void Initialize(PlacementProvider provider)
    {
        activeProvider = provider;
        base.Initialize(provider);
    }

    public override void Start()
    {
        gameObject.SetActive(Settings.Instance.AdvancedShit);
        foreach (var asset in Resources.LoadAll<TextAsset>("Custom Event Presets")) customEventDataPresets.Add(asset);
        Debug.Log($"Loaded {customEventDataPresets.Count} presets for custom events.");
        base.Start();
    }

    protected override BeatmapAction GenerateAction(BaseObject spawned, IEnumerable<BaseObject> conflicts) =>
        new BeatmapObjectPlacementAction(spawned, conflicts, "Placed a Custom Event.");

    protected override BaseCustomEvent GenerateOriginalData() => new();

    protected override void HandleHitToPlacement(Intersections.IntersectionHit hit, Vector3 localPoint)
    {
        if (PrecisionPlacementController.IsEnabled && CanPrecisionPlacement)
        {
            base.HandleHitToPlacement(hit, localPoint);
            return;
        }

        var snappedPosition = SnapWithHysteresis(localPoint.x, localPoint.y);
        var placementZ = SongBpmTime * EditorScaleController.EditorScale;
        var sectionOffset = Mathf.RoundToInt(
            (BoundsPosition.x / BeatmapConstant.LaneSize) - ObjectContainerCollection.GetLaneOriginX());
        var laneCount = activeProvider != null && activeProvider.Lane != null
            ? activeProvider.Lane.Lane
            : Mathf.RoundToInt(Bounds.max.x - Bounds.min.x);
        var maxColumn = sectionOffset + Mathf.Max(0, laneCount - 1);

        PlacementVisualContainer.transform.localPosition = new Vector3(
                Mathf.Clamp(snappedPosition.x, sectionOffset, maxColumn),
                0f,
                placementZ)
            + (Vector3)GridOffset;
    }

    protected override void HandlePlacementToData(PlacementInputState inputState)
    {
        var laneIndex = Mathf.FloorToInt(PlacementVisualContainer.transform.localPosition.x);
        var lane = ObjectContainerCollection.GetLaneAtColumn(laneIndex);
        if (lane != null)
            QueuedData.Type = lane.Type;
    }

    public override void HandleApply()
    {
        var laneIndex = Mathf.FloorToInt(PlacementVisualContainer.transform.localPosition.x);
        var lane = ObjectContainerCollection.GetLaneAtColumn(laneIndex);
        if (lane == null)
            return;

        lane.ApplyTo(QueuedData);

        base.HandleApply();
    }

    protected override void TransferQueuedToDraggedObject(ref BaseCustomEvent dragged, BaseCustomEvent queued) { }
}
