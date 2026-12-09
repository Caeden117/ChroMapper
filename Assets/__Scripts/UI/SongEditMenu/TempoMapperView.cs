using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Beatmap.Info;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;

/// <summary>Audio-time tempo editing over the serialized Tempo Mapper workspace prefab.</summary>
public partial class TempoMapperView : MonoBehaviour, CMInput.ITimelineActions, CMInput.IActionsActions,
    CMInput.IPlaybackActions, CMInput.ISavingActions, CMInput.IMenusExtendedActions
{
    public TempoMap Map { get; private set; }
    public int Sample { get; private set; }
    public int SelectedRegion { get; private set; }
    public double ViewStart { get; private set; }
    public double ViewEnd { get; private set; }
    public int Subdivision { get; private set; }
    public bool ShiftTimeline => false;
    public float PlaybackMarkerPulse => Settings.Instance.TempoPulsePlayhead && music != null && music.isPlaying && Map != null
        ? (float)Math.Exp(-(Map.BeatAt(Sample) - Math.Floor(Map.BeatAt(Sample))) * 4)
        : 0;
    public bool IsFollowingPlayback => music != null && music.isPlaying && Settings.Instance.TempoFollowPlayback;
    public bool PrecisionScrollActive => CMInputCallbackInstaller.InputInstance?.Timeline.ChangePrecisionModifier.IsPressed() == true;

    [SerializeField] private AudioSource music;
    [SerializeField] private AudioSource metronome;
    [SerializeField] private AudioClip tick;
    [SerializeField] private TempoGridOverlay grid;
    [SerializeField] private TempoGridOverlay overview;
    [SerializeField] private TempoGridOverlay waveformGrid;
    [SerializeField] private TempoWaveformGraphic waveform;
    [SerializeField] private TempoWaveformGraphic overviewWaveform;
    [SerializeField] private ComputeShader waveformShader;
    [SerializeField] private RawImage mainSpectrogram;
    [SerializeField] private RawImage overviewSpectrogram;
    [SerializeField] private LayoutElement spectrogramLayout;
    [SerializeField] private TempoBeatRuler beatRuler;
    [SerializeField] private TextComponent position;
    [SerializeField] private TextComponent status;
    [SerializeField] private TextBoxFloatComponent bpm;
    [SerializeField] private TextBoxFloatComponent beats;
    private int displayedRegion = -1;
    [SerializeField] private TextBoxIntComponent subdivisionField;
    [SerializeField] private Toggle shift;
    [SerializeField] private ButtonComponent play;
    [SerializeField] private ButtonComponent undoButton;
    [SerializeField] private ButtonComponent redoButton;
    [SerializeField] private ButtonComponent saveButton;
    [SerializeField] private ButtonComponent detectBpmButton;
    [SerializeField] private Button settingsButton;
    [SerializeField] private Button backButton;
    [SerializeField] private Image playIcon;
    [SerializeField] private Sprite playSprite;
    [SerializeField] private Sprite pauseSprite;
    [SerializeField] private TempoMapperSlider zoom;
    [SerializeField] private TempoMapperSlider speed;
    [SerializeField] private TempoMapperSlider metronomeVolume;
    [SerializeField] private TempoMapperSlider volume;
    [SerializeField] private int tempoOptionsTab;

    private AudioPreviewGenerator preview;
    private DifficultySelect difficulties;
    private Material overviewMaterial;
    private Material scrollingSpectrogramMaterial;
    private TempoWaveformData waveformData;
    private IEnumerator waveformRoutine;
    private Coroutine waveformGeneration;
    private bool initialized;
    private bool confirmationOpen;
    private Tooltip playTooltip;
    private bool? displayedPlaying;
    private UnityEngine.Localization.Locale playTooltipLocale;
    private bool playbackClockRunning;
    private double playbackClockTime;
    private double playbackClockSample;
    private float playbackClockPitch = 1;
    private int audioDriftTolerance;
    private double lastReadoutTime = double.NegativeInfinity;
    private double previousZoomFactor = double.NaN;
    private int previousBeat = -1;
    private readonly Stack<TempoMap> undo = new();
    private readonly Stack<TempoMap> redo = new();
    private TempoMap gesture;
    private TempoMap saved;

    private static readonly string[] displaySettings =
    {
        nameof(Settings.TempoOverviewDisplay), nameof(Settings.TempoEditorDisplay),
        nameof(Settings.TempoWaveformRectifyPeaks),
        nameof(Settings.SpectrogramBilinearFiltering),
        nameof(Settings.SpectrogramShift)
    };

    private static readonly Type[] blockedInputs = typeof(CMInput).GetNestedTypes()
        .Where(type => type.IsInterface && type != typeof(CMInput.IUtilsActions)).ToArray();

    private static string Text(string key, params object[] args)
    {
        const string table = "SongEditMenu";
        var entryKey = "tempo." + key;
        var database = LocalizationSettings.StringDatabase;
        var entry = database.GetTableEntry(table, entryKey);
        var locale = entry.Entry == null ? LocalizationSettings.AvailableLocales.GetLocale("en") : null;
        return database.GetLocalizedString(table, entryKey, args, locale);
    }

    public static TempoMapperView Open(AudioClip clip, AudioPreviewGenerator preview,
        DifficultySelect difficulties, TempoMapperView prefab)
    {
        TempoMapperView view = null;
        try
        {
            var info = BeatSaberSongContainer.Instance.Info;
            var source = difficulties.CurrentDiff;
            var map = source != null
                ? TempoMapFileStore.Load(info, source, clip.samples - 1, clip.frequency,
                    BeatSaberSongContainer.Instance.MapDifficultyInfo?.CustomData)
                : TempoMapFileStore.LoadWithoutDifficulty(info,
                    difficulties.Characteristics.Values.Any(characteristic => characteristic.Count > 0),
                    clip.samples - 1, clip.frequency);
            if (map == null)
            {
                PersistentUI.Instance.ShowDialogBox(Text("source.required"), null, PersistentUI.DialogBoxPresetType.Ok);
                return null;
            }
            // A root canvas keeps this workspace independent of the persistent UI width-based scale.
            view = Instantiate(prefab);
            view.Initialize(clip, preview, difficulties, map);
            if (map.RecoveredFromAudioChange)
                PersistentUI.Instance.ShowDialogBox(Text("audio.recovered"), null, PersistentUI.DialogBoxPresetType.Ok);
            return view;
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            if (view != null) Destroy(view.gameObject);
            PersistentUI.Instance.ShowDialogBox(Text("error", exception.Message), null, PersistentUI.DialogBoxPresetType.Ok);
            return null;
        }
    }

    private void Initialize(AudioClip clip, AudioPreviewGenerator audioPreview, DifficultySelect selector, TempoMap map)
    {
        preview = audioPreview;
        difficulties = selector;
        Map = map;
        saved = map.Copy();
        music.clip = clip;
        music.volume = Settings.Instance.SongVolume;
        metronome.volume = Settings.Instance.MetronomeVolume;
        ViewEnd = Math.Min(Map.EndSample, Map.Frequency * 12d);
        Subdivision = Math.Clamp(Settings.Instance.CursorPrecisionA, 1, 64);
        subdivisionField.SetValueWithoutNotify(Subdivision);

        // RawImage must not query _MainTex on the shared buffer-driven shader.
        mainSpectrogram.texture = overviewSpectrogram.texture = Texture2D.whiteTexture;
        scrollingSpectrogramMaterial = new Material(mainSpectrogram.material);
        scrollingSpectrogramMaterial.SetFloat("_UseLocalSpectrogram", 1);
        mainSpectrogram.material = scrollingSpectrogramMaterial;
        overviewMaterial = new Material(overviewSpectrogram.material);
        overviewMaterial.SetFloat("_UseLocalSpectrogram", 1);
        overviewMaterial.SetVector("_LocalSpectrogramBounds", new Vector4(0, clip.length, 0, 0));
        overviewSpectrogram.material = overviewMaterial;

        BindRegionFields();
        subdivisionField.OnEndEdit(SetSubdivision);
        undoButton.OnClick(Undo);
        redoButton.OnClick(Redo);
        playTooltip = play.GetComponent<Tooltip>();
        play.OnClick(TogglePlaying);
        saveButton.OnClick(Save);
        detectBpmButton.OnClick(ConfirmBpmDetection);
        settingsButton.onClick.AddListener(OpenSettings);
        backButton.onClick.AddListener(RequestClose);
        shift.gameObject.SetActive(false);

        zoom.Initialize((float)(Math.Log(Math.Max(1, Map.EndSample / (Map.Frequency * 12d)), 2) / 8),
            SetZoom, value => $"{Math.Pow(2, value * 8):F1}x");
        zoom.Slider.maxValue = Math.Max(1, (float)(Math.Log(Math.Max(1, Map.EndSample / (Map.Frequency * 0.1)), 2) / 8));
        speed.Initialize(1, SetPlaybackSpeed, value => $"{value:F2}x");
        metronomeVolume.Initialize(metronome.volume, value => metronome.volume = value, value => $"{value:P0}");
        volume.Initialize(music.volume, value => music.volume = value, value => $"{value:P0}");

        foreach (var setting in displaySettings) Settings.NotifyBySettingName(setting, DisplaySettingChanged);
        initialized = true;
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        InstallInput();
        ApplyDisplaySettings();
        RebuildWaveform();
    }

    private void DisplaySettingChanged(object value) => ApplyDisplaySettings();

    private void RebuildWaveform()
    {
        StopWaveformGeneration();
        waveformRoutine = TempoWaveformData.Generate(music.clip, waveformShader, data =>
        {
            var previous = waveformData;
            waveformData = data;
            waveform.Data = overviewWaveform.Data = data;
            previous?.Dispose();
        });
        waveformGeneration = StartCoroutine(waveformRoutine);
    }

    private void StopWaveformGeneration()
    {
        if (waveformGeneration != null) StopCoroutine(waveformGeneration);
        // Explicit disposal also releases an unfinished upload when Unity stops the coroutine.
        (waveformRoutine as IDisposable)?.Dispose();
        waveformRoutine = null;
        waveformGeneration = null;
    }

    private void ApplyDisplaySettings()
    {
        var settings = Settings.Instance;
        var waveformVisible = settings.TempoEditorDisplay != 1;
        var spectrumVisible = settings.TempoEditorDisplay != 0;
        waveform.transform.parent.gameObject.SetActive(waveformVisible);
        mainSpectrogram.transform.parent.gameObject.SetActive(spectrumVisible);
        var waveSize = waveform.transform.parent.GetComponent<LayoutElement>();
        waveSize.minHeight = spectrogramLayout.minHeight = 40;
        waveSize.preferredHeight = spectrogramLayout.preferredHeight = 112;
        waveSize.flexibleHeight = spectrogramLayout.flexibleHeight = 1;
        overviewWaveform.enabled = settings.TempoOverviewDisplay == 0;
        overviewSpectrogram.enabled = settings.TempoOverviewDisplay == 1;
        waveform.RectifyPeaks = overviewWaveform.RectifyPeaks = settings.TempoWaveformRectifyPeaks;
        var spectrogramSettings = new Vector4(settings.SpectrogramShift, settings.SpectrogramBilinearFiltering ? 1 : 0, 0, 0);
        scrollingSpectrogramMaterial.SetVector("_LocalSpectrogramSettings", spectrogramSettings);
        overviewMaterial.SetVector("_LocalSpectrogramSettings", spectrogramSettings);
        if (spectrumVisible || settings.TempoOverviewDisplay == 1) preview.PrepareTempoMapper();
        Refresh();
    }


    private void OpenSettings()
    {
        if (OptionsController.IsActive) return;
        PausePlayback();
        OptionsController.ShowOptions(tempoOptionsTab);
    }

    private void SetSubdivision(int value)
    {
        Subdivision = Math.Clamp(value, 1, 64);
        subdivisionField.SetValueWithoutNotify(Subdivision);
        Refresh();
    }

    internal static int StepSubdivision(int current, float scroll, bool precise)
    {
        if (scroll == 0) return current;
        var increase = (scroll > 0) != Settings.Instance.InvertPrecisionScroll;
        return Mathf.Clamp(precise ? current + (increase ? 1 : -1)
            : Mathf.RoundToInt(current * (increase ? 2f : 0.5f)), 1, 64);
    }
    private void ResetPlaybackClock(double sample)
    {
        playbackClockTime = Time.realtimeSinceStartupAsDouble;
        playbackClockSample = sample;
        playbackClockPitch = music.pitch;
        playbackClockRunning = music.isPlaying;
        AudioSettings.GetDSPBufferSize(out var size, out _);
        audioDriftTolerance = Math.Max(size * 2, music.clip.frequency / 10);
    }

    private double PlaybackSampleNow() => playbackClockSample
        + (Time.realtimeSinceStartupAsDouble - playbackClockTime) * music.clip.frequency * playbackClockPitch;

    private void SetPlaybackSpeed(float value)
    {
        var sample = playbackClockRunning ? PlaybackSampleNow() : Sample;
        music.pitch = value;
        ResetPlaybackClock(sample);
    }

    private void PausePlayback(bool refresh = true)
    {
        heldPlayback = false;
        music.Pause();
        playbackClockRunning = false;
        Sample = Math.Clamp(music.timeSamples, 0, Map.EndSample);
        SelectedRegion = Map.RegionAt(Sample);
        if (refresh) Refresh(false);
    }

    private void BindRegionFields()
    {
        bpm.OnSelect(_ => BeginRegionEdit(bpm));
        beats.OnSelect(_ => BeginRegionEdit(beats));
        bpm.OnEndEdit(value => Edit(map => map.SetBpm(SelectedRegion, value)));
        beats.OnEndEdit(value => Edit(map => map.SetBeats(SelectedRegion, value)));
    }

    private void BeginRegionEdit(TextBoxFloatComponent field)
    {
        PausePlayback(false);
        RefreshRegionFields(true);
        // The normal binder intentionally leaves focused text alone. On entering an edit, show
        // the paused region's value before accepting input so an earlier region cannot be submitted.
        if (field.Selectable is TMP_InputField input)
            input.SetTextWithoutNotify(field.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused) playbackClockRunning = false;
    }

    private void SetZoom(float value)
    {
        var target = Map.EndSample / Math.Pow(2, value * 8);
        Zoom(target / (ViewEnd - ViewStart), Sample);
    }

    public void ShiftGesture(int delta)
    {
        if (gesture == null) return;
        var next = gesture.Copy();
        if (!next.ShiftTimeline(delta)) return;
        Map = next;
        Refresh();
    }

    public void Seek(int sample)
    {
        Sample = Mathf.Clamp(sample, 0, Map.EndSample);
        SelectedRegion = Map.RegionAt(Sample);
        music.timeSamples = Math.Min(Sample, music.clip.samples - 1);
        ResetPlaybackClock(Sample);
        previousBeat = -1;
        EnsureVisible();
        Refresh();
    }

    public void Zoom(double factor, int center)
    {
        var span = Math.Clamp((ViewEnd - ViewStart) * factor, Map.Frequency * 0.1, Map.EndSample);
        ViewStart = Math.Clamp(center - span / 2, 0, Map.EndSample - span);
        ViewEnd = ViewStart + span;
        Refresh();
    }

    public void Pan(double samples)
    {
        var span = ViewEnd - ViewStart;
        ViewStart = Math.Clamp(ViewStart + samples, 0, Map.EndSample - span);
        ViewEnd = ViewStart + span;
        Refresh();
    }

    public void Split(int sample) => Edit(m => m.Split(sample));
    public void MergeBoundary(int right) => Edit(m => m.MergeNext(right - 1));

    private void Edit(Func<TempoMap, bool> operation)
    {
        var next = Map.Copy();
        if (!operation(next)) { status.gameObject.SetActive(true); status.Value = Text("invalid"); return; }
        try { next.Validate(); }
        catch (ArgumentException) { status.gameObject.SetActive(true); status.Value = Text("invalid"); return; }
        ReplaceMap(next);
    }

    private void ReplaceMap(TempoMap next)
    {
        undo.Push(Map);
        redo.Clear();
        Map = next;
        SelectedRegion = Map.RegionAt(Sample);
        previousBeat = -1;
        Refresh();
    }

    private void ConfirmBpmDetection()
    {
        if (confirmationOpen || gesture != null || !detectBpmButton.Selectable.interactable) return;
        PausePlayback();
        confirmationOpen = true;
        var confirm = PersistentUI.Instance.CreateNewDialogBox().WithTitle("SongEditMenu", "tempo.detect");
        confirm.AddComponent<TextComponent>().WithInitialValue(Text("detect.confirm"));
        confirm.AddFooterButton(DetectBpm, "SongEditMenu", "tempo.detect");
        confirm.AddFooterButton(() => { }, "PersistentUI", "cancel");
        confirm.Open();
        StartCoroutine(WaitForConfirmation(confirm));
    }

    private async void DetectBpm()
    {
        var source = Map;
        var clip = music.clip;
        var cancellation = destroyCancellationToken;
        detectBpmButton.Selectable.interactable = false;
        try
        {
            detectBpmButton.SetLabelText(Text("detect.running"));
            // Unity owns the clip. Read PCM in bounded chunks on the main thread,
            // then run the analysis on a worker with only managed data.
            var stride = Math.Max(1, clip.frequency / 8000);
            var channels = clip.channels;
            var samples = new float[clip.samples / stride];
            var block = new float[Math.Min(16384, samples.Length) * stride * channels];
            var blockSize = block.Length / (stride * channels);
            for (var offset = 0; offset < samples.Length; offset += blockSize)
            {
                await Task.Yield();
                cancellation.ThrowIfCancellationRequested();
                if (!clip.GetData(block, offset * stride))
                    throw new InvalidOperationException(Text("detect.read.error"));

                var count = Math.Min(blockSize, samples.Length - offset);
                for (var i = 0; i < count; i++)
                {
                    var sum = 0f;
                    var start = i * stride * channels;
                    for (var j = 0; j < stride * channels; j++) sum += block[start + j];
                    samples[offset + i] = sum / (stride * channels);
                }
            }

            var rate = clip.frequency / (double)stride;
            var hint = BeatSaberSongContainer.Instance.Info.BeatsPerMinute;
            var detected = await Task.Run(() => TempoDetector.Detect(samples, rate, source.Frequency,
                source.EndSample, hint, cancellation, source), cancellation);
            cancellation.ThrowIfCancellationRequested();

            if (Map != source || gesture != null)
                ShowDetectionMessage(Text("detect.edited"));
            else if (detected == null)
                ShowDetectionMessage(Text("detect.none"));
            else if (!Map.Regions.SequenceEqual(detected.Regions))
                ReplaceMap(detected);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            if (!cancellation.IsCancellationRequested) ShowDetectionMessage(Text("error", exception.Message));
        }
        finally
        {
            if (!cancellation.IsCancellationRequested)
            {
                detectBpmButton.SetLabelText(Text("detect"));
                detectBpmButton.Selectable.interactable = true;
            }
        }
    }

    private static void ShowDetectionMessage(string message) =>
        PersistentUI.Instance.ShowDialogBox(message, null, PersistentUI.DialogBoxPresetType.Ok);

    public void BeginGesture() => gesture = Map.Copy();

    public void Drag(int boundary, int region, double beat, int sample)
    {
        if (gesture == null) return;
        var next = gesture.Copy();
        var changed = boundary > 0 ? next.MoveBoundary(boundary, sample) : next.MoveBeat(region, beat, sample);
        if (!changed) return;
        Map = next;
        Refresh();
    }

    public void EndGesture(bool cancel = false)
    {
        if (gesture == null) return;
        if (cancel) Map = gesture;
        else if (!Map.Regions.SequenceEqual(gesture.Regions)) { undo.Push(gesture); redo.Clear(); }
        gesture = null;
        Refresh();
    }

    private void Undo()
    {
        if (undo.Count == 0) return;
        redo.Push(Map);
        Map = undo.Pop();
        Refresh();
    }

    private void Redo()
    {
        if (redo.Count == 0) return;
        undo.Push(Map);
        Map = redo.Pop();
        Refresh();
    }

    private void TogglePlaying()
    {
        if (music.isPlaying) PausePlayback();
        else { if (Sample >= Map.EndSample) Seek(0); music.Play(); ResetPlaybackClock(Sample); }
        RefreshPlayButton();
    }

    private void RefreshPlayButton()
    {
        var playing = music.isPlaying;
        var locale = LocalizationSettings.SelectedLocale;
        if (displayedPlaying == playing && playTooltipLocale == locale) return;
        if (displayedPlaying != playing && playIcon != null)
            playIcon.sprite = playing ? pauseSprite : playSprite;
        if (playTooltip != null) playTooltip.TooltipOverride = Text(playing ? "pause" : "play");
        displayedPlaying = playing;
        playTooltipLocale = locale;
    }

    private void Update()
    {
        if (!initialized || music == null || grid == null) return;
        RefreshPlayButton();
        if (music.isPlaying)
        {
            if (!playbackClockRunning) ResetPlaybackClock(music.timeSamples);
            var predicted = PlaybackSampleNow();
            // AudioSource.timeSamples advances in mixer blocks; use it for large-drift recovery, not frame positions.
            if (Math.Abs(predicted - music.timeSamples) > audioDriftTolerance)
            {
                var correction = Math.Clamp(music.timeSamples - predicted,
                    -music.clip.frequency * Time.unscaledDeltaTime * 0.02,
                    music.clip.frequency * Time.unscaledDeltaTime * 0.02);
                playbackClockSample += correction;
                predicted = PlaybackSampleNow();
            }
            Sample = (int)Math.Clamp(Math.Round(predicted), 0, Map.EndSample);
            SelectedRegion = Map.RegionAt(Sample);
            var beat = (int)Math.Floor(Map.BeatAt(Sample));
            if (beat != previousBeat && metronome.volume > 0 && tick != null) metronome.PlayOneShot(tick);
            previousBeat = beat;
            if (Settings.Instance.TempoFollowPlayback)
            {
                var span = ViewEnd - ViewStart;
                var editingGrid = waveformGrid.isActiveAndEnabled ? waveformGrid : grid;
                var pixels = Math.Max(1, editingGrid.rectTransform.rect.width * editingGrid.canvas.scaleFactor);
                var samplesPerPixel = span / pixels;
                // Translate every audio layer by the same whole-pixel step; fractional raster phase stays fixed.
                ViewStart = Math.Round((predicted - span / 2) / samplesPerPixel) * samplesPerPixel;
                ViewEnd = ViewStart + span;
            }
            else if (Sample < ViewStart || Sample >= ViewEnd)
            {
                // Page forward only on leaving the current window; do not continuously center playback.
                var span = ViewEnd - ViewStart;
                ViewStart = Math.Clamp(Sample, 0, Math.Max(0, Map.EndSample - span));
                ViewEnd = ViewStart + span;
            }
            Refresh(false);
        }
        else if (playbackClockRunning)
        {
            playbackClockRunning = false;
            Sample = Map.EndSample;
            Refresh();
        }
    }

    private void EnsureVisible()
    {
        var span = ViewEnd - ViewStart;
        if (Sample < ViewStart || Sample > ViewEnd)
        {
            ViewStart = Math.Clamp(Sample - span / 2, 0, Map.EndSample - span);
            ViewEnd = ViewStart + span;
        }
    }

    private void Refresh(bool inspector = true)
    {
        SelectedRegion = Math.Clamp(SelectedRegion, 0, Map.Regions.Count - 1);
        scrollingSpectrogramMaterial.SetVector("_LocalSpectrogramBounds",
            new Vector4((float)(ViewStart / Map.Frequency), (float)(ViewEnd / Map.Frequency), 0, 0));
        grid.SetVerticesDirty();
        overview.SetVerticesDirty();
        waveformGrid.SetVerticesDirty();
        if (beatRuler != null) beatRuler.Refresh();
        if (zoom != null)
        {
            var factor = Map.EndSample / Math.Max(1, ViewEnd - ViewStart);
            if (factor != previousZoomFactor)
            {
                zoom.SetValueWithoutNotify((float)(Math.Log(factor, 2) / 8));

                previousZoomFactor = factor;
            }
        }
        waveform.SetWindow(ViewStart, ViewEnd);
        overviewWaveform.SetWindow(0, Map.EndSample);
        if (inspector || Time.realtimeSinceStartupAsDouble - lastReadoutTime >= 0.05)
        {
            lastReadoutTime = Time.realtimeSinceStartupAsDouble;
            RefreshPositionReadout();
        }
        RefreshRegionFields(inspector);
    }

    private void RefreshPositionReadout()
    {
        var seconds = Sample / (double)Map.Frequency;
        var lastMinute = Map.EndSample / (60d * Map.Frequency);
        var regionCount = Map.Regions.Count;
        var readout = Text("statistics", new ReadoutNumber((int)(seconds / 60), (int)lastMinute), seconds % 60,
            new ReadoutNumber(Map.BeatAt(Sample), Map.Regions[^1].EndBeat),
            new ReadoutNumber(SelectedRegion + 1, regionCount), regionCount);
        position.Value = $"<mspace=0.4em>{readout}</mspace>";
    }

    // Respect the locale's format while reserving enough cells for the largest value in the map.
    private readonly struct ReadoutNumber : IFormattable
    {
        private readonly double value;
        private readonly double maximum;

        public ReadoutNumber(double value, double maximum) => (this.value, this.maximum) = (value, maximum);

        public string ToString(string format, IFormatProvider provider) =>
            value.ToString(format, provider).PadLeft(maximum.ToString(format, provider).Length);
    }

    private void RefreshRegionFields(bool inspector)
    {
        if (inspector || displayedRegion != SelectedRegion)
        {
            displayedRegion = SelectedRegion;
            bpm.SetValueWithoutNotify((float)Map.Bpm(SelectedRegion));
            var region = Map.Regions[SelectedRegion];
            beats.SetValueWithoutNotify(region.EndBeat - region.StartBeat);
            status.Value = "";
            status.gameObject.SetActive(false);
        }
    }

    private void Save()
    {
        try
        {
            EndGesture();
            var migrated = TempoMapFileStore.Save(BeatSaberSongContainer.Instance.Info, Map,
                difficulties.Characteristics.Values.SelectMany(c => c.Values));
            saved = Map.Copy();
            Refresh();
            if (migrated)
                PersistentUI.Instance.ShowDialogBox("Mapper", "custom.bpm.convert", null,
                    PersistentUI.DialogBoxPresetType.Ok);
        }
        catch (Exception exception) { Debug.LogException(exception); status.gameObject.SetActive(true); status.Value = Text("error", exception.Message); }
    }


    private void RequestClose()
    {
        if (confirmationOpen || OptionsController.IsActive) return;
        if (gesture != null)
        {
            EndGesture(true);
            return;
        }
        PausePlayback();
        if (Map.Regions.SequenceEqual(saved.Regions))
        {
            Close();
            return;
        }

        confirmationOpen = true;
        var confirm = PersistentUI.Instance.CreateNewDialogBox().WithTitle("SongEditMenu", "tempo.unsaved");
        confirm.AddComponent<TextComponent>().WithInitialValue("SongEditMenu", "tempo.discard.prompt");
        confirm.AddFooterButton(Close, "SongEditMenu", "tempo.discard");
        confirm.AddFooterButton(() => { }, "SongEditMenu", "tempo.keep.editing");
        confirm.Open();
        StartCoroutine(WaitForConfirmation(confirm));
    }

    private IEnumerator WaitForConfirmation(DialogBox confirm)
    {
        yield return new WaitUntil(() => confirm == null || !confirm.gameObject.activeSelf);
        confirmationOpen = false;
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
    }

    private void Close()
    {
        gameObject.SetActive(false);
        Destroy(gameObject);
    }

    private void OnDestroy()
    {
        StopWaveformGeneration();
        waveformData?.Dispose();
        if (overviewMaterial != null) Destroy(overviewMaterial);
        if (scrollingSpectrogramMaterial != null) Destroy(scrollingSpectrogramMaterial);
        if (!initialized) return;
        UninstallInput();
        foreach (var setting in displaySettings) Settings.StopNotifyingBySettingName(setting, DisplaySettingChanged);
        if (preview != null) preview.UpdatePreviewSelection();
    }
}
