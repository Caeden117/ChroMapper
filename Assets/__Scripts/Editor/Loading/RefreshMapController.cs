using System.Collections;
using Beatmap.Base;
using Beatmap.Info;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

public class RefreshMapController : MonoBehaviour, CMInput.IRefreshMapActions
{
    [SerializeField] private MapLoader loader;
    [SerializeField] private TracksManager tracksManager;
    [SerializeField] private AudioTimeSyncController atsc;
    [SerializeField] private Material cancelFontMaterial;
    [SerializeField] private Material moreOptionsFontMaterial;
    [SerializeField] private Material thingYouCanRefreshFontMaterial;
    private LoadInitialMap initialMapLoader;
    private NoteManager noteManager;
    private BasicEventManager basicEventManager;

    private void Awake()
    {
        initialMapLoader = FindAnyObjectByType<LoadInitialMap>();
        noteManager = FindAnyObjectByType<NoteManager>();
        basicEventManager = FindAnyObjectByType<BasicEventManager>();
    }

    public void OnRefreshMap(InputAction.CallbackContext context)
    {
        if (context.performed) InitiateRefreshConversation();
    }

    public void InitiateRefreshConversation() =>
        PersistentUI.Instance.ShowDialogBox(
            "Mapper",
            "refreshmap",
            HandleFirstLayerConversation,
            new[]
            {
                "refreshmap.notes",
                "refreshmap.walls",
                "refreshmap.events",
                "refreshmap.other",
                "refreshmap.full",
                "refreshmap.cancel"
            },
            new[]
            {
                thingYouCanRefreshFontMaterial,
                thingYouCanRefreshFontMaterial,
                thingYouCanRefreshFontMaterial,
                thingYouCanRefreshFontMaterial,
                thingYouCanRefreshFontMaterial,
                cancelFontMaterial
            });

    private void HandleFirstLayerConversation(int res)
    {
        switch (res)
        {
            case 0:
                RefreshMap(true, false, false, false, false);
                break;
            case 1:
                RefreshMap(false, true, false, false, false);
                break;
            case 2:
                RefreshMap(false, false, true, false, false);
                break;
            case 3:
                RefreshMap(false, false, false, true, false);
                break;
            case 4:
                RefreshMap(false, false, false, false, true);
                break;
        }
    }

    private void RefreshMap(bool notes, bool obstacles, bool events, bool others, bool full) =>
        StartCoroutine(ReloadMap(notes, obstacles, events, others, full));

    private IEnumerator ReloadMap(bool notes, bool obstacles, bool events, bool others, bool full)
    {
        if (initialMapLoader.IsReloading)
            yield break;

        var infoDifficulty = BeatSaberSongContainer.Instance.MapDifficultyInfo;
        var info = BeatSaberSongContainer.Instance.Info;
        var reloaded = BeatSaberSongUtils.GetMapFromInfoFiles(info, infoDifficulty);
        if (reloaded == null)
        {
            Debug.LogWarning($"Failed to reload difficulty file '{infoDifficulty.BeatmapFileName}'; keeping the current map.");
            yield break;
        }

        // Reload the environment as well so removed lights and cloned rings cannot survive in its cached effect targets.
        if (full || others)
        {
            yield return initialMapLoader.StartCoroutine(
                initialMapLoader.ReloadCurrentMapInPlace(
                    () => ApplyReloadedMap(reloaded, info, notes, obstacles, events, others, full)));
            yield break;
        }

        // Partial reloads retain unselected collections. Bind their timing and future refreshes to the merged map.
        ApplyReloadedMap(reloaded, info, notes, obstacles, events, others, full);
        var map = BeatSaberSongContainer.Instance.Map;
        loader.UpdateMapData(map);
        map.RecomputeAllObjectSongBpmTimes();

        var currentSongBpmTime = atsc.CurrentSongBpmTime;
        var resumePlayback = atsc.IsPlaying;
        // Partial object reloads also need stopped-seek callbacks to rebuild their pools.
        if (resumePlayback)
            atsc.TogglePlaying();

        SelectionController.DeselectAll();
        atsc.MoveToSongBpmTime(0);
        loader.LoadObjects(map.BpmEvents);
        if (notes)
        {
            loader.LoadObjects(map.Notes);
            loader.LoadObjects(map.Arcs);
            loader.LoadObjects(map.Chains);
            if (noteManager != null)
                noteManager.Refresh();
        }

        if (obstacles)
            loader.LoadObjects(map.Obstacles);

        if (events)
        {
            loader.LoadObjects(map.Events);
            if (basicEventManager != null)
                basicEventManager.MarkEventsReplaced();
        }

        BeatmapObjectContainerCollection.RefreshAfterMapReload();
        tracksManager.RefreshTracks();
        if (resumePlayback)
            atsc.ResumePlaybackAtSongBpmTime(currentSongBpmTime);
        else
            atsc.MoveToSongBpmTime(currentSongBpmTime);
    }

    private static void ApplyReloadedMap(
        BaseDifficulty reloaded,
        BaseInfo info,
        bool notes,
        bool obstacles,
        bool events,
        bool others,
        bool full)
    {
        if (full)
        {
            BeatSaberSongContainer.Instance.Map = reloaded;
            return;
        }

        reloaded.ConvertCustomBpmToOfficial();
        var current = BeatSaberSongContainer.Instance.Map;
        current.BpmEvents = reloaded.BpmEvents;
        if (notes)
        {
            current.Notes = reloaded.Notes;
            current.Arcs = reloaded.Arcs;
            current.Chains = reloaded.Chains;
        }

        if (obstacles)
            current.Obstacles = reloaded.Obstacles;

        if (events)
            current.Events = reloaded.Events;

        if (others)
        {
            current.CustomEvents = reloaded.CustomEvents;
            current.PointDefinitions = reloaded.PointDefinitions;
            current.Materials = reloaded.Materials;
            current.EnvironmentEnhancements = reloaded.EnvironmentEnhancements;
        }

        current.BootstrapBpmEvents(info.BeatsPerMinute);
    }
}
