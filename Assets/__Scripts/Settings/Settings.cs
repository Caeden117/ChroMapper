using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using SimpleJSON;
using UnityEngine;

public class Settings
{
#if UNITY_EDITOR
    // macOS cannot create /root/bs, and concurrent runners must not share generated song folders.
    public static readonly string TestRunnerInstallationDirectory = PathUtils.Combine(
        Path.GetTempPath(),
        "ChroMapper Tests",
        Guid.NewGuid().ToString("N"));

    // Local settings object used when running tests
    public static bool TestMode = false;
    public static Settings TestRunnerSettings = new()
    {
        InstantLoadingTransitions = true, // Run the tests faster
        ChromaticAberration = false,
        Reminder_SettingsFailed = false,
        Reminder_Loading360Levels = false,
        BeatSaberInstallation = TestRunnerInstallationDirectory,
    };
#endif

    private static Settings instance;
    public static Settings Instance => instance ??= Load();

    #region General

    public string Language = "en";
    public bool DiscordRPCEnabled = true;
    public bool DarkTheme = true;

    public string BeatSaberInstallation = "";
    public string CustomSongsFolder => PathUtils.Combine(BeatSaberInstallation, "Beat Saber_Data", "CustomLevels");
    public string CustomWIPSongsFolder => PathUtils.Combine(BeatSaberInstallation, "Beat Saber_Data", "CustomWIPLevels");
    public string CustomPlatformsFolder => PathUtils.Combine(BeatSaberInstallation, "CustomPlatforms");

    public bool AutoSave = true;
    public int AutoSaveInterval = 5;
    public bool FormatJson = false;
    public bool SaveWithoutDefaultValues = false;
    public bool OpenFileExplorerAfterCreatingZip = true;
    public bool InstantEscapeMenuTransitions = false;
    public bool InstantLoadingTransitions = false;
    public bool Waifu = false;
    public bool HelpfulLoadingMessages = false;
    public float UIScale = 1;
    public bool VSync = true;
    public int MaximumFPS = 9999;
    public bool IncludePathForADB = true;
    public bool ShowNonImportantErrors = true;

    #endregion

    #region Mapping

    public float EditorScale = 4;
    public bool EditorScaleBPMIndependent = false;
    public bool NoteJumpSpeedForEditorScale = false;
    public bool RotateTrack = true; // 360/90 mode
    public bool Reset360DisplayOnCompleteTurn = true;
    public bool Reduced360RotationMotion = false;
    public bool Rotation360FollowNote = true;
    public bool Rotation360FollowBomb = true;
    public bool Rotation360FollowArc = true;
    public bool Rotation360FollowChain = true;
    public bool Rotation360FollowWall = true;
    public bool PrecisionPlacementGrid = false; // Old setting, migrated to below
    public PrecisionPlacementMode PrecisionPlacementMode = PrecisionPlacementMode.Off;
    public int PrecisionPlacementGridPrecision = 4;
    public bool ShowMoreAccurateFastWalls = false;
    public bool QuickNoteEditing = false;
    public bool VanillaOnlyShift = true;
    public bool Animations = true;
    public bool SyncCopiedObjectsWithSystemClipboard = true;
    // Controls the visibility and rendering cost of additional GLS group previews in the outer track.
    public float GLSOuterTrackGhostNodeOpacity = 0.8f;
    public float GLSInnerEventPreviewShrink = 0.1f;
    public bool EnableGLSGhostPreview = true;
    public bool DefaultGLSAffectFirst = true;
    public float PastNotesGridScale = 0.5f;
    public float SongSpeedChangeAmount = 2;
    // SongSpeed is a non-persistent setting

    public CountersPlusSettings CountersPlus = new CountersPlusSettings();

    public bool BoxSelect = true;

    public bool Load_Notes = true;
    public bool Load_Events = true;
    public bool Load_Obstacles = true;
    public bool Load_Others = true;
    public bool HideDisablableObjectsOnLoad = false;

    public bool DisplaySongDetailsInEditor = true;
    public bool DisplayDiffDetailsInEditor = true;

    #endregion

    #region Audio

    public float Volume = 1;
    // Tempo waveform backend: lower samples/peak increases detail and cache memory.
    public int TempoOverviewDisplay = 0; // waveform, spectrogram
    public int TempoEditorDisplay = 2; // waveform, spectrogram, both
    public bool TempoWaveformRectifyPeaks = false;
    public bool TempoFollowPlayback = true;
    public bool TempoPulsePlayhead = true;
    public float SongVolume = 1;
    public float MetronomeVolume = 0;
    public float NoteHitVolume = 0.5f;

    public bool Ding_Red_Notes = true;
    public bool Ding_Blue_Notes = true;
    public bool Ding_Bombs = false;
    public int NoteHitSound = 0;

    public int AudioLatencyCompensation = 0;

    #endregion

    #region Graphics
    public bool EmulateChromaAdvanced = true; //Ring propagation and other advanced chroma features
    public bool EmulateChromaLite = true; //To get Chroma RGB lights
    public bool ColorFakeWalls = true;
    public bool VisualizeChromaGradients = true;
    public bool VisualizeChromaAlpha = true;
    public bool VisualizeGLSLightTransitions = true;
    
    public string NoteModels = "Standard";
    public string EventModels = "Block";
    public bool ShaderCompatibility = true;
    
    // Old setting, migrated to below
    public bool SimpleBlocks;
    public bool SolidChainLink;
    public bool PyramidEventModels; 
    public int EventModel;
    
    public float PastNoteModelAlpha = 0.4f;
    public int ChunkDistance = 5;
    public int Offset_Spawning = 4;
    public int Offset_Despawning = 1;
    public bool DisplayNoteText = true;
    public bool DisplayFloatValueText = true;

    // TODO: Consider whether a spectrogram toggle is necessary (it has a very minimal cost now)
    public bool Spectrogram = true;
    public int SpectrogramSampleSize = 512;
    public int SpectrogramEditorQuality = 8;
    public int SpectrogramShift = 1;
    public bool SpectrogramBilinearFiltering = true;
    public int SpectrogramSlices = 0;
    public float SpectrogramHeight = 0.15f;

    public int MirrorQuality = (int)MirrorRendererSO.MirrorQuality.High;
    public bool Bloom = true;
    public bool ChromaticAberration = true;
    public bool ScreenDisplacement = true;
    public bool EditModeWorldParticles = false;
    public bool EditModeSmoke = false;
    public float CameraFOV = 60f;
    public float PlayerCameraFOV = 60f;
    public float PlayerCameraOffsetZ = 3.6f; // 3.6m => 6 Z
    // Default only applies to new installations, this wont bump anyone already at 0 to 4
    public int CameraAA = 4;
    public int RenderScale = 100;

    #endregion

    #region Appearance

    public bool HighContrastGrids = false;
    public bool DisplayHJDLine = true;
    public float GridTransparency = 0f;
    public float InterfaceOpacity = 0.1f;
    public int TrackLength = 8;
    public float OneBeatWidth = 0.1f;

    public bool AccurateNoteSize = false;
    public float NoteColorMultiplier = 1f;
    public float ArrowColorMultiplier = 1.72f;
    public float ArrowColorWhiteBlend = 0.75f;
    public float ObstacleOpacity = 0.25f;

    public bool DisplayGridBookmarks = true;
    public bool GridBookmarksHasLine = true;
    public bool BookmarkTooltipTimeInfo = false;
    public int BookmarkTimelineWidth = 10;
    public float BookmarkTimelineBrightness = 0.66f;

    #endregion

    #region Controls

    public float Camera_MouseSensitivity = 2;
    public float Camera_MovementSpeed = 15;

    public bool NodeEditor_UseKeybind = true;

    public int NodeEditorTextSize = 10;
    public int NodeEditorSize = 10;

    public bool InvertPrecisionScroll = false;
    public bool InvertNoteControls = true; // See LoadingKeyBindsController.MigrateNoteControls()
    public bool InvertScrollTime = false;
    public bool InvertScrollEventValue = false;
    public bool InvertScrollNoteAngle = false;
    public bool InvertScrollWallDuration = false;
    public bool InvertScrollWallBounds = false;
    public bool InvertScrollArcMultiplier = false;
    public bool InvertScrollChainSquish = false;
    public bool InvertScrollChainSegmentCount = false;
    public bool AllowGLSEventGridScrollingBeforeGroup = false;

    #endregion

    #region Experimental

    public int TimeValueDecimalPrecision = 3;
    public int BpmTimeValueDecimalPrecision = 6; // Hidden setting
    public bool AdvancedShit = true; // Custom Events
    public bool LightIDTransitionSupport = false; // Temporary option until lighting transitions are reworked
    public int ReleaseChannel = 0;
    public string ReleaseServer = "https://cm.topc.at";
    public int DSPBufferSize = 10;

    #endregion

    // These settings are hidden as most users will not need to touch these
    #region Power-User

    public bool AutomaticModRequirements = true;
    public bool RemoveNotesOutsideMap = true;
    public bool RemoveEventsOutsideMap = true;
    public bool RemoveObstaclesOutsideMap = true;
    public bool RemoveArcsOutsideMap = true;
    public bool RemoveChainsOutsideMap = true;

    #endregion

    // These settings are not exposed in the settings menu. Mostly used to store session data
    #region Non-Bindable

    public int Waveform = 1; // Old setting, migrated to Spectrogram
    public bool PickColorFromChromaEvents = false;
    public bool PlaceChromaColor = false;
    // Persist the GLS strobe picker independently from the shared Chroma picker.
    public bool PlaceGLSStrobeColor = false;
    public float GLSStrobeColorR = 1f;
    public float GLSStrobeColorG = 0f;
    public float GLSStrobeColorB = 0f;
    public float GLSStrobeColorA = 1f;
    public bool BongoBoye = false; // Old setting, migrated to below
    public int BongoCat = -1;
    public bool Reminder_Loading360Levels = true;
    public bool Reminder_SettingsFailed = true;
    public bool WaveformWorkflow = true;
    public int MapVersion = 3;
    public CameraPosition[] SavedPositions = new CameraPosition[8];

    public bool AlternateLighting = false;
    
    public int CursorPrecisionA = 1;
    public int CursorPrecisionB = 1;

    public float DefaultArcHeadMultiplier = 1f;
    public float DefaultArcTailMultiplier = 1f;
    public float DefaultChainSquish = 1f;
    public int DefaultChainSliceCount = 5;

    public string LastLoadedMap = "";
    public string LastLoadedChar = "";
    public string LastLoadedDiff = "";

#if UNITY_STANDALONE_OSX
    // TODO: Test
    public static string AndroidPlatformTools => PathUtils.Combine(Application.dataPath,"../../", "quest-utils");
#else
    public static string AndroidPlatformTools => PathUtils.Combine(Directory.GetParent(Application.dataPath)!.FullName, "quest-utils");
#endif

    #endregion

    public int LastSongSortType = (int)SongList.SongSortType.Name;

    public MultiSettings MultiSettings = new MultiSettings();

    public static Dictionary<string, FieldInfo> AllFieldInfos = new Dictionary<string, FieldInfo>();
    public static Dictionary<string, object> NonPersistentSettings = new Dictionary<string, object>();

    private static readonly Dictionary<string, Action<object>> nameToActions = new Dictionary<string, Action<object>>();

    private static Settings Load()
    {
#if UNITY_EDITOR
        if (TestMode)
        {
            // Tests still return the runner settings without file IO, but register every field so
            // ApplyOptionByName works for any setting, matching the non-test load path.
            foreach (var info in typeof(Settings).GetMembers(BindingFlags.Public | BindingFlags.Instance))
            {
                if (info is FieldInfo field)
                {
                    AllFieldInfos.Add(field.Name, field);
                }
            }

            return TestRunnerSettings;
        }
#endif

        //Fixes weird shit regarding how people write numbers (20,35 VS 20.35), causing issues in JSON
        //This should be thread-wide, but I have this set throughout just in case it isnt.
        System.Threading.Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
        System.Threading.Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;

        var settingsFailed = false;

        var settings = new Settings();
        var type = settings.GetType();
        var infos = type.GetMembers(BindingFlags.Public | BindingFlags.Instance);

        // Use default settings if config does not exist
        if (!File.Exists(Application.persistentDataPath + "/ChroMapperSettings.json"))
        {
            foreach (var info in infos)
            {
                if (!(info is FieldInfo field)) continue;
                AllFieldInfos.Add(field.Name, field);
            }
            return settings;
        }

        using (var reader = new StreamReader(Application.persistentDataPath + "/ChroMapperSettings.json"))
        {
            var mainNode = JSON.Parse(reader.ReadToEnd());

            foreach (var info in infos)
            {
                try
                {
                    if (!(info is FieldInfo field)) continue;

                    AllFieldInfos.Add(field.Name, field);

                    var nodeValue = mainNode[field.Name];

                    if (nodeValue != null)
                    {
                        if (nodeValue is JSONArray arr)
                        {
                            var newArr = Array.CreateInstance(field.FieldType.GetElementType(), arr.Count);

                            for (var i = 0; i < arr.Count; i++)
                            {
                                if (arr[i] == null) continue;

                                var elementType = field.FieldType.GetElementType();
                                var element = Activator.CreateInstance(elementType);

                                if (element is IJsonSetting elementJSON)
                                {
                                    elementJSON.FromJson(arr[i]);
                                    newArr.SetValue(elementJSON, i);
                                }
                                else
                                {
                                    newArr.SetValue(Convert.ChangeType(arr[i], elementType), i);
                                }
                            }
                            field.SetValue(settings, newArr);
                        }
                        else if (field.FieldType.BaseType == typeof(Enum))
                        {
                            var parsedEnumValue = Enum.Parse(field.FieldType, nodeValue);
                            field.SetValue(settings, parsedEnumValue);
                        }
                        else if (typeof(IJsonSetting).IsAssignableFrom(field.FieldType))
                        {
                            var elementJSON = (IJsonSetting)Activator.CreateInstance(field.FieldType);
                            elementJSON.FromJson(nodeValue);
                            field.SetValue(settings, elementJSON);
                        }
                        else
                        {
                            field.SetValue(settings, Convert.ChangeType(nodeValue.Value, field.FieldType));
                        }
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"Setting {info.Name} failed to load.\n{e}");
                    settingsFailed = true;
                }
            }
        }

        if (settingsFailed)
        {
            PersistentUI.Instance.StartCoroutine(ShowFailedDialog());
        }

        JSONNumber.CapNumbersToDecimals = true;
        JSONNumber.DecimalPrecision = settings.TimeValueDecimalPrecision;

        settings.UpdateOldSettings();

        return settings;
    }

    public static System.Collections.IEnumerator ShowFailedDialog()
    {
        // Need to wait until the settings instance has been created, just put ourselves at the end of the event loop
        yield return new WaitForEndOfFrame();
        PersistentUI.Instance.ShowDialogBox("PersistentUI", "settings.loadfailed",
                Instance.HandleFailedReminder, PersistentUI.DialogBoxPresetType.OkIgnore, new object[] { Application.persistentDataPath });
    }

    private void HandleFailedReminder(int res) => Reminder_SettingsFailed = res == 0;

    private void UpdateOldSettings()  //Put code in here to transfer any settings that are fundamentally changed and require conversion from an old setting to a new setting
    {
        if (Waveform != -1)
        {
            Spectrogram = Waveform > 0;
            Waveform = -1;
        }
        
        if (PrecisionPlacementGrid)
        {
            PrecisionPlacementMode = PrecisionPlacementMode.Hold;
            PrecisionPlacementGrid = false;
        }

        if (PyramidEventModels)
        {
            EventModels = "Pyramid";
            PyramidEventModels = false;
        }

        // if (SimpleBlocks)
        //     NoteModels = SolidChainLink ? "Simple Solid" : "Simple";
        // else
        //     NoteModels = SolidChainLink ? "Standard Solid" : "Standard";

        if (BongoBoye)
        {
            BongoCat = 0;
            BongoBoye = false;
        }
    }

    public void Save()
    {
#if UNITY_EDITOR
        if (TestMode || this == TestRunnerSettings) return;
#endif

        var mainNode = new JSONObject();
        var type = GetType();
        var infos = type.GetMembers(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x is FieldInfo)
            .OrderBy(x => x.Name)
            .Cast<FieldInfo>()
            .ToArray();

        foreach (var info in infos)
        {
            var val = info.GetValue(this);

            if (info.FieldType.IsArray)
            {
                var arr = new JSONArray();
                foreach (var item in (object[])val)
                {
                    if (item == null)
                    {
                        arr.Add(null);
                    }
                    else if (item is IJsonSetting setting)
                    {
                        arr.Add(setting.ToJson());
                    }
                    else
                    {
                        arr.Add(item.ToString());
                    }
                }
                mainNode[info.Name] = arr;
            }
            else if (val is IJsonSetting jsonVal)
            {
                mainNode[info.Name] = jsonVal.ToJson();
            }
            else if (val != null)
            {
                mainNode[info.Name] = val.ToString();
            }
        }

        using (var writer = new StreamWriter(Application.persistentDataPath + "/ChroMapperSettings.json", false))
            writer.Write(mainNode.ToString(2));
    }

    public static Dictionary<string, Type> GetAllFieldInfos()
    {
        var infoNames = new Dictionary<string, Type>();
        var type = typeof(Settings);
        var infos = type.GetMembers(BindingFlags.Public | BindingFlags.Instance);

        foreach (var info in infos)
        {
            if (!(info is FieldInfo field)) continue;
            infoNames.Add(field.Name, field.FieldType);
        }
        return infoNames;
    }

    public static void ApplyOptionByName(string name, object value)
    {
        if (AllFieldInfos.TryGetValue(name, out var fieldInfo))
        {
            fieldInfo.SetValue(Instance, value);
            ManuallyNotifySettingUpdatedEvent(name, value);
        }
        else
        {
            throw new ArgumentException($"Setting {name} does not exist.");
        }
    }

    /// <summary>
    /// Attach an <see cref="Action"/> to an ID that will be triggered when a setting associated with that ID has been changed.
    /// This is purposefully designed to accept IDs that are not defined in the <see cref="Settings"/> object.
    /// </summary>
    public static void NotifyBySettingName(string name, Action<object> callback)
    {
        if (callback == null)
            return;

        if (nameToActions.ContainsKey(name))
        {
            nameToActions[name] += callback;
        }
        else
        {
            nameToActions.Add(name, callback);
        }
    }

    public static void StopNotifyingBySettingName(string name, Action<object> callback)
    {
        if (!nameToActions.TryGetValue(name, out var actions) || callback == null) return;
        actions -= callback;
        if (actions == null)
            nameToActions.Remove(name);
        else
            nameToActions[name] = actions;
    }

    /// <summary>
    /// Clear all <see cref="Action"/>s associated with the given ID.
    /// </summary>
    public static void ClearSettingNotifications(string name) => nameToActions.Remove(name);

    /// <summary>
    /// Manually trigger an event given an ID and the object to pass through.
    /// </summary>
    public static void ManuallyNotifySettingUpdatedEvent(string name, object value)
    {
        if (NonPersistentSettings.ContainsKey(name)) NonPersistentSettings[name] = value;
        if (!nameToActions.TryGetValue(name, out var actions)) return;

        // This static list outlives scene reloads, so drop subscribers bound to destroyed Unity objects
        // instead of invoking a dead target.
        Action<object> liveActions = null;
        foreach (var subscriber in actions.GetInvocationList())
        {
            if (subscriber.Target is UnityEngine.Object unityTarget && unityTarget == null) continue;
            liveActions += (Action<object>)subscriber;
        }

        if (liveActions == null)
            nameToActions.Remove(name);
        else
            nameToActions[name] = liveActions;

        liveActions?.Invoke(value);
    }

    public static bool ValidateDirectory(Action<string> errorFeedback = null)
    {
        if (!Directory.Exists(Instance.BeatSaberInstallation))
        {
            errorFeedback?.Invoke("validate.missing");
            return false;
        }
        if (!Directory.Exists(Instance.CustomSongsFolder))
        {
            errorFeedback?.Invoke("validate.nofolders");
            return false;
        }
        if (!Directory.Exists(Instance.CustomWIPSongsFolder))
        {
            errorFeedback?.Invoke("validate.nowip");
            return false;
        }
        return true;
    }
}
