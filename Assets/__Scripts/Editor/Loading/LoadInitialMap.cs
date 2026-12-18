using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

// why the hell so many thing depend on this, what's wrong with ya'll
public class LoadInitialMap : MonoBehaviour
{
    public static event Action OnLevelLoaded;

    internal bool IsReloading { get; private set; }

    internal static bool IsAnyReloadInProgress { get; private set; }

    private static readonly Type[] reloadDisabledActionMaps = typeof(CMInput)
        .GetNestedTypes()
        .Where(t => t.IsInterface && t != typeof(CMInput.IUtilsActions))
        .ToArray();

    [SerializeField] private BeatmapRuntimeContext context;

    [Space] [SerializeField] private NoteGridContainer noteGridContainer;
    [SerializeField] private ObstacleGridContainer obstacleGridContainer;
    [SerializeField] private ArcGridContainer arcGridContainer;
    [SerializeField] private ChainGridContainer chainGridContainer;
    [SerializeField] private EventGridContainer eventGridContainer;
    [SerializeField] private MapLoader loader;

    private void Awake()
    {
        // Prevent UI Start callbacks from restoring the previously opened map before this map has loaded.
        EditorStateService.BeginMapLoad();
        SceneTransitionManager.Instance.AddLoadRoutine(LoadMap());
    }

    private void Start() => LoadedDifficultySelectController.OnLoadedDifficultyChanged += UpdatePlatformColors;

    private void OnDestroy()
    {
        LoadedDifficultySelectController.OnLoadedDifficultyChanged -= UpdatePlatformColors;
        if (IsReloading)
        {
            IsReloading = false;
            IsAnyReloadInProgress = false;
            CMInputCallbackInstaller.ClearDisabledActionMaps(typeof(LoadInitialMap), reloadDisabledActionMaps);
        }
    }

    public IEnumerator LoadMap()
    {
        if (BeatSaberSongContainer.Instance == null) yield break;
        PersistentUI.Instance.LevelLoadSliderLabel.text = "";
        yield return new WaitUntil(() => context.Atsc.Initialized); // Wait until Start has been called

        //Set up some local variables
        var envName = EnvironmentInfoHelper.GetCurrentEnvironment();
        var customPlat = false;

        //Grab platform by name (Official or Custom)
        // if (!string.IsNullOrEmpty(info.CustomEnvironmentMetadata.Name))
        // {
        //     if (CustomPlatformsLoader
        //             .Instance.GetAllEnvironmentIds()
        //             .IndexOf(info.CustomEnvironmentMetadata.Name)
        //         >= 0)
        //     {
        //         customPlat = true;
        //     }
        // }

        //Instantiate platform, grab descriptor
        var platform = context.EnvironmentList.GetEnvironmentOrDefault(envName);

        // if (customPlat)
        //     platform = CustomPlatformsLoader.Instance.LoadPlatform(info.CustomEnvironmentMetadata.Name, platform);

        var sceneLoading = SceneManager.LoadSceneAsync(platform.ID, LoadSceneMode.Additive);
        while (!sceneLoading.isDone) yield return null;

        var descriptor = FindAnyObjectByType<EnvironmentDescriptor>();

        context.SetEnvironment(descriptor);
        yield return descriptor.SpectrogramDataProvider.WaitForPreparation();

        PopulateColorsFromMapInfo();
        // Map overrides are applied after the environment publishes its palette, so publish again before UI caches stale buttons.
        context.NotifyColorScheme();
        UpdateObjectContainerColors();

        loader.UpdateMapData(BeatSaberSongContainer.Instance.Map);
        loader.HardRefreshBeforeEditorStateRestore();
        yield return null;
        // Dispatch owner-specific metadata only after map refresh has finished writing controller defaults.
        EditorStateService.LoadMapData(BeatSaberSongContainer.Instance.Info);
        OnLevelLoaded?.Invoke();
    }

    // Reload map data without replacing the mapper scene. Still reload the environment scene so spawned
    // enhancements and environment state cannot survive from the previous map. Preserve the live editor state.
    public IEnumerator ReloadCurrentMapInPlace() => ReloadMapInPlace(true, null);

    internal IEnumerator ReloadCurrentMapInPlace(Action applyPendingMap) => ReloadMapInPlace(true, applyPendingMap);

    // Loading a different map restores its saved metadata instead of carrying over the outgoing map's live state.
    internal IEnumerator LoadMapInPlace() => ReloadMapInPlace(false, null);

    private IEnumerator ReloadMapInPlace(bool preserveEditorState, Action applyPendingMap)
    {
        if (IsReloading || BeatSaberSongContainer.Instance == null)
            yield break;

        IsReloading = true;
        IsAnyReloadInProgress = true;
        CMInputCallbackInstaller.DisableActionMaps(typeof(LoadInitialMap), reloadDisabledActionMaps);
        try
        {
            SelectionController.DeselectAll();
            var clock = context.Atsc;
            while (!clock.Initialized)
                yield return null;

            var currentSongBpmTime = clock.CurrentSongBpmTime;
            var resumePlayback = preserveEditorState && clock.IsPlaying;
            if (resumePlayback)
                clock.TogglePlaying();

            if (preserveEditorState)
                EditorStateService.CaptureMapData(BeatSaberSongContainer.Instance.Info);

            EditorStateService.BeginMapLoad();

            var previousEnvironment = context.Descriptor != null
                ? context.Descriptor.gameObject.scene
                : default;
            if (previousEnvironment.IsValid())
            {
                context.Descriptor.PrepareForUnload();
                // Track parenting moves environment objects into the mapper scene, where environment unload
                // cannot destroy them. Destroy them before resetting the animators that hold their references.
                loader.DestroyTrackBoundEnvironmentObjects();
                // Stop animators before unloading their environment targets so they cannot write to a destroyed object or cleared descriptor.
                loader.ResetAnimationTracks();
                context.SetEnvironment(null);
                var unload = SceneManager.UnloadSceneAsync(previousEnvironment);
                while (!unload.isDone)
                    yield return null;
            }

            var envName = EnvironmentInfoHelper.GetCurrentEnvironment();
            var platform = context.EnvironmentList.GetEnvironmentOrDefault(envName);
            var sceneLoading = SceneManager.LoadSceneAsync(platform.ID, LoadSceneMode.Additive);
            while (!sceneLoading.isDone)
                yield return null;

            context.SetEnvironment(FindAnyObjectByType<EnvironmentDescriptor>());
            yield return context.Descriptor.SpectrogramDataProvider.WaitForPreparation();

            PopulateColorsFromMapInfo();
            context.NotifyColorScheme();
            UpdateObjectContainerColors();

            applyPendingMap?.Invoke();
            var map = BeatSaberSongContainer.Instance.Map;
            loader.UpdateMapData(map);
            if (applyPendingMap != null)
                map.RecomputeAllObjectSongBpmTimes();

            loader.HardRefreshBeforeEditorStateRestore();
            yield return null;
            EditorStateService.LoadMapData(BeatSaberSongContainer.Instance.Info);
            // Metadata restoration snaps the cursor. Restore the exact live time before resuming or notifying callers.
            if (preserveEditorState)
            {
                if (resumePlayback)
                    clock.ResumePlaybackAtSongBpmTime(currentSongBpmTime);
                else
                    clock.MoveToSongBpmTime(currentSongBpmTime);
            }

            OnLevelLoaded?.Invoke();
        }
        finally
        {
            IsReloading = false;
            IsAnyReloadInProgress = false;
            CMInputCallbackInstaller.ClearDisabledActionMaps(typeof(LoadInitialMap), reloadDisabledActionMaps);
        }
    }

    public void PopulateColorsFromMapInfo()
    {
        var infoDifficulty = BeatSaberSongContainer.Instance.MapDifficultyInfo;
        var infoColorScheme =
            0 <= infoDifficulty.ColorSchemeIndex
            && infoDifficulty.ColorSchemeIndex < BeatSaberSongContainer.Instance.Info.ColorSchemes.Count
                ? BeatSaberSongContainer.Instance.Info.ColorSchemes[infoDifficulty.ColorSchemeIndex]
                : null;

        if (infoDifficulty.CustomColorLeft != null)
            context.ColorScheme.LeftNoteColor = infoDifficulty.CustomColorLeft.Value;
        else if (infoColorScheme is { OverrideNotes: true })
            context.ColorScheme.LeftNoteColor = infoColorScheme.SaberAColor;
        if (infoDifficulty.CustomColorRight != null)
            context.ColorScheme.RightNoteColor = infoDifficulty.CustomColorRight.Value;
        else if (infoColorScheme is { OverrideNotes: true })
            context.ColorScheme.RightNoteColor = infoColorScheme.SaberBColor;

        if (infoDifficulty.CustomColorObstacle != null)
            context.ColorScheme.ObstacleColor = infoDifficulty.CustomColorObstacle.Value;
        else if (infoColorScheme is { OverrideNotes: true })
            context.ColorScheme.ObstacleColor = infoColorScheme.ObstaclesColor;

        if (infoDifficulty.CustomEnvColorLeft != null)
            context.ColorScheme.EnvironmentLeftColor = infoDifficulty.CustomEnvColorLeft.Value;
        else if (infoDifficulty.CustomColorLeft != null)
            context.ColorScheme.EnvironmentLeftColor = infoDifficulty.CustomColorLeft.Value;
        else if (infoColorScheme is { OverrideLights: true })
            context.ColorScheme.EnvironmentLeftColor = infoColorScheme.EnvironmentColor0;
        if (infoDifficulty.CustomEnvColorRight != null)
            context.ColorScheme.EnvironmentRightColor = infoDifficulty.CustomEnvColorRight.Value;
        else if (infoDifficulty.CustomColorRight != null)
            context.ColorScheme.EnvironmentRightColor = infoDifficulty.CustomColorRight.Value;
        else if (infoColorScheme is { OverrideLights: true })
            context.ColorScheme.EnvironmentRightColor = infoColorScheme.EnvironmentColor1;

        if (infoDifficulty.CustomEnvColorWhite != null)
        {
            context.ColorScheme.EnvironmentWhiteColor =
                infoDifficulty.CustomEnvColorWhite.Value;
        }
        else if (infoColorScheme is { OverrideLights: true, EnvironmentColorW: not null })
            context.ColorScheme.EnvironmentWhiteColor = infoColorScheme.EnvironmentColorW.Value;

        if (infoDifficulty.CustomEnvColorBoostLeft != null)
            context.ColorScheme.EnvironmentLeftBoostColor = infoDifficulty.CustomEnvColorBoostLeft.Value;
        else if (infoDifficulty.CustomEnvColorLeft != null)
            context.ColorScheme.EnvironmentLeftBoostColor = infoDifficulty.CustomEnvColorLeft.Value;
        else if (infoDifficulty.CustomColorLeft != null)
            context.ColorScheme.EnvironmentLeftBoostColor = infoDifficulty.CustomColorLeft.Value;
        else if (infoColorScheme is { OverrideLights: true })
            context.ColorScheme.EnvironmentLeftBoostColor = infoColorScheme.EnvironmentColor0Boost;
        if (infoDifficulty.CustomEnvColorBoostRight != null)
            context.ColorScheme.EnvironmentRightBoostColor = infoDifficulty.CustomEnvColorBoostRight.Value;
        else if (infoDifficulty.CustomEnvColorRight != null)
            context.ColorScheme.EnvironmentRightBoostColor = infoDifficulty.CustomEnvColorRight.Value;
        else if (infoDifficulty.CustomColorRight != null)
            context.ColorScheme.EnvironmentRightBoostColor = infoDifficulty.CustomColorRight.Value;
        else if (infoColorScheme is { OverrideLights: true })
            context.ColorScheme.EnvironmentRightBoostColor = infoColorScheme.EnvironmentColor1Boost;

        if (infoDifficulty.CustomEnvColorBoostWhite != null)
        {
            context.ColorScheme.EnvironmentWhiteBoostColor =
                infoDifficulty.CustomEnvColorBoostWhite.Value;
        }
        else if (infoColorScheme is { OverrideLights: true, EnvironmentColorWBoost: not null })
            context.ColorScheme.EnvironmentWhiteBoostColor = infoColorScheme.EnvironmentColorWBoost.Value;
    }

    private void UpdateObjectContainerColors()
    {
        var leftNoteColor = context.ColorScheme.LeftNoteColor;
        var rightNoteColor = context.ColorScheme.RightNoteColor;
        noteGridContainer.UpdateColor(leftNoteColor, rightNoteColor);
        arcGridContainer.UpdateColor(leftNoteColor, rightNoteColor);
        chainGridContainer.UpdateColor(leftNoteColor, rightNoteColor);

        obstacleGridContainer.UpdateColor(context.ColorScheme.ObstacleColor);

        eventGridContainer.UpdateColor(
            context.ColorScheme.EnvironmentLeftColor,
            context.ColorScheme.EnvironmentLeftBoostColor,
            context.ColorScheme.EnvironmentRightColor,
            context.ColorScheme.EnvironmentRightBoostColor,
            context.ColorScheme.EnvironmentWhiteColor,
            context.ColorScheme.EnvironmentWhiteBoostColor
        );
    }

    private void UpdatePlatformColors()
    {
        var previousColors = context.ColorScheme.Clone();

        PopulateColorsFromMapInfo();
        UpdateObjectContainerColors();

        // We only want to refresh pools if the colours have changed as refreshing is pretty expensive
        var currentColors = context.ColorScheme;

        var obstacleColorChanged = previousColors.ObstacleColor != currentColors.ObstacleColor;
        if (obstacleColorChanged) obstacleGridContainer.RefreshPool(true);

        var noteColorChanged = previousColors.RightNoteColor != currentColors.RightNoteColor
            || previousColors.LeftNoteColor != currentColors.LeftNoteColor;
        if (noteColorChanged)
        {
            noteGridContainer.RefreshPool(true);
            arcGridContainer.RefreshPool(true);
            chainGridContainer.RefreshPool(true);
        }

        var lightColorChanged = previousColors.EnvironmentRightColor != currentColors.EnvironmentRightColor
            || previousColors.EnvironmentLeftColor != currentColors.EnvironmentLeftColor
            || previousColors.EnvironmentWhiteColor != currentColors.EnvironmentWhiteColor
            || previousColors.EnvironmentRightBoostColor != currentColors.EnvironmentRightBoostColor
            || previousColors.EnvironmentLeftBoostColor != currentColors.EnvironmentLeftBoostColor
            || previousColors.EnvironmentWhiteBoostColor != currentColors.EnvironmentWhiteBoostColor;
        if (lightColorChanged) eventGridContainer.RefreshPool(true);

        context.NotifyColorScheme();
    }
}
