using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Beatmap.Info;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

public class LoadedDifficultySelectController : MonoBehaviour
{
    [SerializeField] private BeatmapRuntimeContext context;
    [SerializeField] private MapLoader mapLoader;
    [SerializeField] private TMP_Dropdown dropdown;
    [SerializeField] private EnvironmentListSO environmentList;

    public static event Action OnLoadedDifficultyChanged;

    // Checking for unsaved changes before switching
    [SerializeField] private BeatmapActionContainer beatmapActionContainer;
    [SerializeField] private AutoSaveController autoSaveController;

    private int queuedDropdownValue;
    private int previousDropdownValue;

    private List<InfoDifficulty> setDifficulties;

    private void Start()
    {
        // ToList() to keep the ordering the same in case the ordering changes on save (which it currently does)
        setDifficulties = BeatSaberSongContainer.Instance.MapDifficultyInfo.ParentSet.Difficulties.ToList();

        var options = setDifficulties.Select(x => Settings.Instance.DisplayDiffDetailsInEditor
            ? new TMP_Dropdown.OptionData(!string.IsNullOrWhiteSpace(x.CustomLabel) ? x.CustomLabel : x.Difficulty)
            : new TMP_Dropdown.OptionData(x.Difficulty));

        dropdown.options = new List<TMP_Dropdown.OptionData>(options);
        dropdown.value = setDifficulties.IndexOf(BeatSaberSongContainer.Instance.MapDifficultyInfo);
        previousDropdownValue = dropdown.value;

        if (BeatSaberSongContainer.Instance.MultiMapperConnection != null)
        {
            // Disable in MultiMapper
            gameObject.SetActive(false);
            return;
        }

        if (setDifficulties.Count == 1)
        {
            // No other diffs to switch so disable the dropdown
            dropdown.interactable = false;
        }
        else
            dropdown.onValueChanged.AddListener(OnDropdownChange);
    }

    private void OnDropdownChange(int value)
    {
        queuedDropdownValue = value;

        // => Map is dirty
        if (beatmapActionContainer.ContainsUnsavedActions)
        {
            PersistentUI.Instance.ShowDialogBox(
                "Mapper",
                "save.unsaved.changes.switch",
                UnsavedChangesDialogueResult,
                PersistentUI.DialogBoxPresetType.YesNoCancel);
            return;
        }

        StartCoroutine(SelectDifficulty(queuedDropdownValue));
    }

    private void UnsavedChangesDialogueResult(int result)
    {
        if (result == 0) // 0 - Yes
        {
            autoSaveController.Save();
            StartCoroutine(SelectDifficulty(queuedDropdownValue));
        }
        else if (result == 1) // 1 - No
            StartCoroutine(SelectDifficulty(queuedDropdownValue));
        else // 2 - Cancel
            dropdown.SetValueWithoutNotify(previousDropdownValue);
    }

    private IEnumerator SelectDifficulty(int value)
    {
        // If saving, wait until it's done
        while (autoSaveController.IsSaving) ;

        var song = BeatSaberSongContainer.Instance;
        var infoDifficulty = setDifficulties[value];
        var newMap = BeatSaberSongUtils.GetMapFromInfoFiles(song.Info, infoDifficulty);
        if (newMap == null)
        {
            dropdown.SetValueWithoutNotify(previousDropdownValue);
            yield break;
        }

        var descriptor = context.Descriptor;
        var platform = context.EnvironmentList.GetEnvironmentOrDefault(
            EnvironmentInfoHelper.GetCurrentEnvironment(infoDifficulty));

        // Enhancements and legacy removal change the scene's objects even when the environment ID stays the same.
        var reloadEnvironment = descriptor.ID != platform.ID
            || song.Map.EnvironmentEnhancements.Count > 0
            || HasEnvironmentRemoval(song.MapDifficultyInfo, song.Map.MajorVersion)
            || HasEnvironmentRemoval(infoDifficulty, newMap.MajorVersion);
        if (reloadEnvironment)
            descriptor.PrepareForUnload();

        mapLoader.DestroyTrackBoundEnvironmentObjects();
        if (reloadEnvironment)
        {
            var previousScene = descriptor.gameObject.scene;
            context.SetEnvironment(null);
            var sceneUnload = SceneManager.UnloadSceneAsync(previousScene);
            while (!sceneUnload.isDone)
                yield return null;

            var sceneLoad = SceneManager.LoadSceneAsync(platform.ID, LoadSceneMode.Additive);
            while (!sceneLoad.isDone)
                yield return null;

            descriptor = FindAnyObjectByType<EnvironmentDescriptor>();
        }

        // Environment initialization reads the incoming difficulty's removal instructions and map version.
        song.MapDifficultyInfo = infoDifficulty;
        song.Map = newMap;
        if (reloadEnvironment)
        {
            context.SetEnvironment(descriptor);
            yield return descriptor.SpectrogramDataProvider.WaitForPreparation();
        }
        else
            context.ApplyDifficultyGraphics(infoDifficulty);

        mapLoader.UpdateMapData(newMap);
        mapLoader.HardRefreshBeforeEditorStateRestore();

        previousDropdownValue = value;

        beatmapActionContainer.ClearBeatmapActions();
        SelectionController.DeselectAll();

        OnLoadedDifficultyChanged?.Invoke();
    }

    private static bool HasEnvironmentRemoval(InfoDifficulty difficulty, int mapVersion) =>
        BeatmapRuntimeContext.GetEnvironmentRemovals(difficulty) is { } removals
        && (mapVersion == 2 || removals.Count > 0);

    public void Disable() => gameObject.SetActive(false);
}
