using System.Collections.Generic;
using System.Linq;
using Beatmap.Base;
using Beatmap.Base.Customs;
using UnityEngine;

public class MapLoader : MonoBehaviour
{
    [SerializeField] private TracksManager manager;
    [SerializeField] private BeatmapRuntimeContext beatmapRuntimeContext;
    [SerializeField] private LightshowController lightshowController;

    [Space] [SerializeField] private Transform containerCollectionsContainer;

    private BaseDifficulty map;

    public void ResetAnimationTracks() => manager.ResetAnimationTracks();

    public void DestroyTrackBoundEnvironmentObjects()
    {
        manager.DestroyTrackBoundEnvironmentObjects();

        var geometry = BeatmapObjectContainerCollection
            .GetCollectionForType<GeometryGridContainer, BaseEnvironmentEnhancement>();
        if (geometry != null)
        {
            geometry.ClearSpawnedGeometry();
        }
    }

    public void UpdateMapData(BaseDifficulty m)
    {
        map = m;
        map.ConvertCustomBpmToOfficial();
        manager.IsV2Map = map.MajorVersion == 2;
    }

    public void HardRefresh() => HardRefresh(refreshLightshow: true);

    private void HardRefresh(bool refreshLightshow)
    {
        manager.ResetAnimationTracks();

        LoadObjects(map.BpmEvents);

        if (Settings.Instance.Load_Others)
        {
            LoadObjects(map.CustomEvents);
            LoadEnvironmentEnhancements(map.EnvironmentEnhancements, refreshLightshow);
        }

        if (Settings.Instance.Load_Notes)
        {
            LoadObjects(map.Notes);
            LoadObjects(map.Arcs);
            LoadObjects(map.Chains);
        }

        if (Settings.Instance.Load_Obstacles) LoadObjects(map.Obstacles);
        if (Settings.Instance.Load_Events)
        {
            LoadObjects(map.Events);
            LoadObjects(map.LightColorEventBoxGroups);
            LoadObjects(map.LightRotationEventBoxGroups);
            LoadObjects(map.LightTranslationEventBoxGroups);
            LoadObjects(map.VfxEventBoxGroups);
        }

        if (Settings.Instance.Load_Notes || Settings.Instance.Load_Obstacles)
        {
            LoadObjects(map.NJSEvents);
            LoadObjects(map.RotationEvents);
        }

        manager.RefreshTracks();
    }

    internal void HardRefreshBeforeEditorStateRestore()
    {
        // Restoring the cursor dispatches a seek before the level-loaded event. Do not render stale
        // effects while the incoming map can replace targets such as cloned movement rings.
        lightshowController.ClearEffectBindings();
        HardRefresh(refreshLightshow: false);

        // Timing callbacks can sample the descriptor before final population. Refresh snapshots sized for the old rings.
        if (Settings.Instance.Load_Others && map.EnvironmentEnhancements.Count > 0)
            beatmapRuntimeContext.Descriptor.BasicEventEffectManager.ReinitializeRingEffects();
    }

    public void LoadObjects<T>(List<T> objects) where T : BaseObject
    {
        var collection =
            BeatmapObjectContainerCollection.GetCollectionForType<BeatmapObjectContainerCollection<T>, T>();

        if (collection == null) return;

        // Use a stable sort so newly authored events with equal keys keep their insertion order.
        var sorted = objects.OrderBy(it => it, collection.SortComparer).ToList();
        objects.Clear();
        objects.AddRange(sorted);

        collection.MapObjects = objects;

        // Prepare shared path timelines before visuals spawn, so later pool reuse only binds instance data.
        if (objects is IReadOnlyList<BaseGrid> grids)
        {
            for (var i = 0; i < grids.Count; i++)
                manager.PathAnimations.Prepare(grids[i], map);
        }

        if (objects is List<BaseEvent> eventsList)
        {
            var events = collection as EventGridContainer;
            // Build and filter the boost lookup index in one load pass without retaining a linear-scan list.
            events.LoadBoostEvents(eventsList);
            events.AllBpmEvents = eventsList.FindAll(it => it.IsBpmEvent());

            events.LinkAllLightEvents();
            events.LinkRingEvents();
        }

        if (objects is List<BaseCustomEvent> customEventsList)
        {
            var events = collection as CustomEventGridContainer;
            events.LoadAll();
        }

        collection.RefreshPool(true);
    }

    public void LoadEnvironmentEnhancements(List<BaseEnvironmentEnhancement> instructions) =>
        LoadEnvironmentEnhancements(instructions, refreshLightshow: true);

    private void LoadEnvironmentEnhancements(List<BaseEnvironmentEnhancement> instructions, bool refreshLightshow)
    {
        var collection = BeatmapObjectContainerCollection
            .GetCollectionForType<GeometryGridContainer, BaseEnvironmentEnhancement>();
        if (collection == null) return;

        collection.MapObjects = instructions;
        if (beatmapRuntimeContext.Descriptor != null)
            beatmapRuntimeContext.Descriptor.BloomFogParams.ResetToDefaults();
        beatmapRuntimeContext.NotifyEnvironment();

        collection.RefreshPool(true, refreshLightshow);
    }
}
