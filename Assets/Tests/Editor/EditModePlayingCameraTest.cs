using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    public class EditModePlayingCameraTest : PreviewWorkflowTestBase
    {
        [UnityTest]
        public IEnumerator ReturningFromPlayingPreservesGlsCursorAndSnapping()
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var editMode = Object.FindAnyObjectByType<EditModeContext>();
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var previousSnapping = atsc.GridMeasureSnapping;
            try
            {
                editMode.EditingMode = EditingMode.GLS;
                yield return null;
                atsc.GridMeasureSnapping = 8;
                atsc.MoveToJsonTime(12.375f);
                Assert.That(atsc.IsSnapped, Is.True);
                uiMode.SetUIMode(UIModeType.Playing, false);
                yield return null;
                uiMode.TryExitPreviewMode();
                yield return null;
                Assert.That(editMode.EditingMode, Is.EqualTo(EditingMode.GLS));
                Assert.That(atsc.CurrentJsonTime, Is.EqualTo(12.375f), "Leaving Playing reset the GLS cursor.");
                Assert.That(atsc.GridMeasureSnapping, Is.EqualTo(8));
                Assert.That(atsc.IsSnapped, Is.True);
            }
            finally
            {
                atsc.GridMeasureSnapping = previousSnapping;
            }
        }

        [UnityTest]
        public IEnumerator ReturningFromPlayingPreservesGlsNodeGridOrigin()
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var editMode = Object.FindAnyObjectByType<EditModeContext>();
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var previousSnapping = atsc.GridMeasureSnapping;
            try
            {
                editMode.EditingMode = EditingMode.EventBox;
                atsc.GridMeasureSnapping = 8;
                atsc.VisualBeatOrigin = 22.07f;
                atsc.MoveToJsonTime(23.07f);
                Assert.That(atsc.IsSnapped, Is.True);
                uiMode.SetUIMode(UIModeType.Playing, false);
                yield return null;
                uiMode.TryExitPreviewMode();
                yield return null;
                Assert.That(editMode.EditingMode, Is.EqualTo(EditingMode.EventBox));
                Assert.That(atsc.VisualBeatOrigin, Is.EqualTo(22.07f),
                    "Leaving Playing reset the node grid's relative beat labels and snap origin.");
                Assert.That(atsc.CurrentJsonTime, Is.EqualTo(23.07f));
                Assert.That(atsc.IsSnapped, Is.True);
            }
            finally
            {
                atsc.VisualBeatOrigin = 0f;
                atsc.GridMeasureSnapping = previousSnapping;
            }
        }

        // SwitchingToGlsWhilePlayingKeepsTheGameplayWorkspace reproduces issue 51a19: F2 must not disable the
        // gameplay tracks that drive the playing camera while the editor is in a preview UI mode.
        [Test]
        public void SwitchingToGlsWhilePlayingKeepsTheGameplayWorkspace()
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var editMode = Object.FindAnyObjectByType<EditModeContext>();
            InputAction glsShortcut = null;

            try
            {
                uiMode.SetUIMode(UIModeType.Playing, false);
                editMode.EditingMode = EditingMode.Gameplay;

                InitializeVirtualInput(includeKeyboard: true);
                var keyboard = VirtualKeyboard;
                glsShortcut = new InputAction(binding: "<Keyboard>/f2");
                glsShortcut.performed += editMode.OnGLSEdit;
                glsShortcut.Enable();

                PressVirtualButton(keyboard.f2Key);

                Assert.That(
                    editMode.EditingMode,
                    Is.EqualTo(EditingMode.Gameplay),
                    "F2 changed the editing workspace while Playing mode still depended on gameplay camera tracks.");
            }
            finally
            {
                glsShortcut?.Dispose();
                TearDownVirtualInput();
                uiMode.SetUIMode(UIModeType.Normal, false);
                editMode.EditingMode = EditingMode.Gameplay;
            }
        }

        // SwitchingToBasicEventsWhilePlayingKeepsTheGameplayWorkspace checks the unguarded F3 sibling of issue 51a19.
        [Test]
        public void SwitchingToBasicEventsWhilePlayingKeepsTheGameplayWorkspace()
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var editMode = Object.FindAnyObjectByType<EditModeContext>();
            InputAction basicEventShortcut = null;

            try
            {
                uiMode.SetUIMode(UIModeType.Playing, false);
                editMode.EditingMode = EditingMode.Gameplay;

                InitializeVirtualInput(includeKeyboard: true);
                var keyboard = VirtualKeyboard;
                basicEventShortcut = new InputAction(binding: "<Keyboard>/f3");
                basicEventShortcut.performed += editMode.OnBasicEventEdit;
                basicEventShortcut.Enable();

                PressVirtualButton(keyboard.f3Key);

                Assert.That(
                    editMode.EditingMode,
                    Is.EqualTo(EditingMode.Gameplay),
                    "F3 changed the editing workspace while Playing mode still depended on gameplay camera tracks.");
            }
            finally
            {
                basicEventShortcut?.Dispose();
                TearDownVirtualInput();
                uiMode.SetUIMode(UIModeType.Normal, false);
                editMode.EditingMode = EditingMode.Gameplay;
            }
        }

        // EnteringPlayingFromAnotherWorkspaceKeepsGameplayCameraTracksActive checks the alternate issue 51a19
        // sequence where the workspace changes before the transient playing camera is selected.
        [TestCase(EditingMode.GLS)]
        [TestCase(EditingMode.BasicEvent)]
        public void EnteringPlayingFromAnotherWorkspaceKeepsGameplayCameraTracksActive(EditingMode initialMode)
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var editMode = Object.FindAnyObjectByType<EditModeContext>();
            var cameraManager = Object.FindAnyObjectByType<CameraManager>();
            var gameplayTracks = FindGameplayTracks();
            InputAction playingShortcut = null;

            try
            {
                uiMode.SetUIMode(UIModeType.Normal, false);
                editMode.EditingMode = initialMode;

                InitializeVirtualInput(includeKeyboard: true);
                var keyboard = VirtualKeyboard;
                playingShortcut = new InputAction(binding: "<Keyboard>/5");
                playingShortcut.performed +=
                    ((CMInput.IUIModeActions)uiMode).OnToggleUIModePlaying;
                playingShortcut.Enable();

                PressVirtualButton(keyboard.digit5Key);

                Assert.That(UIMode.SelectedMode, Is.EqualTo(UIModeType.Playing));
                Assert.That(
                    cameraManager.SelectedCameraController,
                    Is.SameAs(cameraManager.CameraControllers[1]),
                    "Playing mode did not select the transient playing camera.");
                Assert.That(
                    gameplayTracks.activeInHierarchy,
                    Is.True,
                    $"Entering Playing from {initialMode} left its camera-driving gameplay tracks inactive.");
                uiMode.SetUIMode(UIModeType.Normal, false);
                Assert.That(
                    editMode.EditingMode,
                    Is.EqualTo(initialMode),
                    "Leaving Playing did not restore the editing workspace that was active before playback preview.");
            }
            finally
            {
                playingShortcut?.Dispose();
                TearDownVirtualInput();
                cameraManager.SelectCamera(CameraType.Editing);
                uiMode.SetUIMode(UIModeType.Normal, false);
                editMode.EditingMode = EditingMode.Gameplay;
            }
        }

        // EscapingPlayingBeforePauseRestoresEditingCamera checks that mode 5 exits to its prior mode and editing
        // camera before a fresh second Escape opens pause.
        [Test]
        public void EscapingPlayingBeforePauseRestoresEditingCamera()
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var pauseManager = Object.FindAnyObjectByType<PauseManager>();
            var cameraManager = Object.FindAnyObjectByType<CameraManager>();
            InputAction playingAction = null;
            InputAction escapeAction = null;

            try
            {
                InitializeVirtualInput(includeKeyboard: true);
                var keyboard = VirtualKeyboard;
                playingAction = new InputAction(binding: "<Keyboard>/5");
                playingAction.performed +=
                    ((CMInput.IUIModeActions)uiMode).OnToggleUIModePlaying;
                escapeAction = new InputAction(binding: "<Keyboard>/escape");
                escapeAction.performed += pauseManager.OnPauseEditor;
                playingAction.Enable();
                escapeAction.Enable();

                PressVirtualButton(keyboard.digit5Key);
                Assert.That(cameraManager.SelectedCameraController, Is.SameAs(cameraManager.CameraControllers[1]));
                PressVirtualButton(keyboard.escapeKey);

                Assert.That(PauseManager.IsPaused, Is.False, "The first Escape opened pause instead of exiting Playing.");
                Assert.That(UIMode.SelectedMode, Is.EqualTo(UIModeType.Normal));
                Assert.That(
                    cameraManager.SelectedCameraController,
                    Is.SameAs(cameraManager.CameraControllers[0]),
                    "Exiting Playing restored the Normal enum without restoring its editing camera.");

                ReleaseVirtualButton(keyboard.escapeKey);
                PressVirtualButton(keyboard.escapeKey);
                Assert.That(PauseManager.IsPaused, Is.True, "A fresh second Escape did not open pause normally.");
            }
            finally
            {
                playingAction?.Dispose();
                escapeAction?.Dispose();
                if (PauseManager.IsPaused)
                    pauseManager.TogglePause();
                TearDownVirtualInput();
                cameraManager.SelectCamera(CameraType.Editing);
                uiMode.SetUIMode(UIModeType.Normal, false);
            }
        }

        // SwitchingPreviewModesKeepsOriginalEditorReturnMode ensures Preview and Playing share one editor-mode
        // return target instead of treating either transient mode as the other's previous mode.
        [TestCase(UIModeType.Playing, UIModeType.Preview)]
        [TestCase(UIModeType.Preview, UIModeType.Playing)]
        public void SwitchingPreviewModesKeepsOriginalEditorReturnMode(
            UIModeType firstPreviewMode,
            UIModeType secondPreviewMode)
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var pauseManager = Object.FindAnyObjectByType<PauseManager>();
            var cameraManager = Object.FindAnyObjectByType<CameraManager>();
            InputAction playingAction = null;
            InputAction previewAction = null;
            InputAction escapeAction = null;

            try
            {
                uiMode.SetUIMode(UIModeType.HideGrids, false);
                InitializeVirtualInput(includeKeyboard: true);
                var keyboard = VirtualKeyboard;
                playingAction = new InputAction(binding: "<Keyboard>/5");
                playingAction.performed +=
                    ((CMInput.IUIModeActions)uiMode).OnToggleUIModePlaying;
                previewAction = new InputAction(binding: "<Keyboard>/4");
                previewAction.performed +=
                    ((CMInput.IUIModeActions)uiMode).OnToggleUIModePreview;
                escapeAction = new InputAction(binding: "<Keyboard>/escape");
                escapeAction.performed += pauseManager.OnPauseEditor;
                playingAction.Enable();
                previewAction.Enable();
                escapeAction.Enable();

                var firstKey = firstPreviewMode == UIModeType.Playing
                    ? keyboard.digit5Key
                    : keyboard.digit4Key;
                var secondKey = secondPreviewMode == UIModeType.Playing
                    ? keyboard.digit5Key
                    : keyboard.digit4Key;
                PressVirtualButton(firstKey);
                ReleaseVirtualButton(firstKey);
                PressVirtualButton(secondKey);
                PressVirtualButton(keyboard.escapeKey);

                Assert.That(UIMode.SelectedMode, Is.EqualTo(UIModeType.HideGrids));
                Assert.That(PauseManager.IsPaused, Is.False, "Escape opened pause instead of restoring Hide Grids.");
                Assert.That(
                    cameraManager.SelectedCameraController,
                    Is.SameAs(cameraManager.CameraControllers[0]),
                    "Escape did not restore the editing camera after switching transient preview modes.");
            }
            finally
            {
                playingAction?.Dispose();
                previewAction?.Dispose();
                escapeAction?.Dispose();
                if (PauseManager.IsPaused)
                    pauseManager.TogglePause();
                TearDownVirtualInput();
                cameraManager.SelectCamera(CameraType.Editing);
                uiMode.SetUIMode(UIModeType.Normal, false);
            }
        }

        // Regression source: "G1ll35 d3 R415", mapped by Salty (BeatSaver ID: 4b476).
        // This case reproduces its camera-disable sequence without loading the original map.
        // DisabledPlayingCameraDoesNotBreakEditingCameraCursorLock exercises the deployed Salty-load NRE
        // hazard: CameraController.OnDisable unconditionally clears the static `instance` even on the
        // playing camera, although only the editing camera's Start owns it, so disabling the playing
        // controller must not break the surviving editing controller's cursor-lock path.
        [Test]
        public void DisabledPlayingCameraDoesNotBreakEditingCameraCursorLock()
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            var cameraManager = Object.FindAnyObjectByType<CameraManager>();

            try
            {
                InitializeVirtualInput(includeKeyboard: true);

                uiMode.SetUIMode(UIModeType.Preview, false);
                cameraManager.SelectCamera(CameraType.Editing);
                var editingController = cameraManager.CameraControllers[0];
                var playingController = cameraManager.CameraControllers[1];
                var wasPlayingEnabled = playingController.enabled;
                var previousLockState = Cursor.lockState;

                try
                {
                    playingController.enabled = false;
                    editingController.SetLockState(true);
                    var instance = typeof(CameraController)
                        .GetField("instance", BindingFlags.Static | BindingFlags.NonPublic)
                        .GetValue(null);
                    Assert.That(
                        instance,
                        Is.SameAs(editingController),
                        "Disabling the playing camera cleared the editing camera's static owner.");
                    // Batch mode never applies an OS cursor lock, so only verify it where it can take.
                    if (!Application.isBatchMode)
                    {
                        Assert.That(
                            Cursor.lockState,
                            Is.EqualTo(CursorLockMode.Locked),
                            "Disabling the playing camera broke the editing camera's cursor lock.");
                    }
                }
                finally
                {
                    playingController.enabled = wasPlayingEnabled;
                    // SetLockState tracks a logical lock owner even when batch mode never applies the
                    // native lock, so release editing's claim here before restoring the raw lock state —
                    // otherwise the leaked owner blocks a later test's unlock.
                    editingController.SetLockState(false);
                    Cursor.lockState = previousLockState;
                }
            }
            finally
            {
                TearDownVirtualInput();
                cameraManager.SelectCamera(CameraType.Editing);
                uiMode.SetUIMode(UIModeType.Normal, false);
            }
        }

        // Camera softlock tests inspect the authoritative scene object even after a workspace deactivates it.
        private static GameObject FindGameplayTracks() => Object
            .FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Single(transform => transform.name == "Gameplay Container Tracks")
            .gameObject;
    }

    // ResumingPlayingDoesNotRestoreEditingCameraMousePosition reproduces the reported resume bug directly:
    // a right-click camera move in Normal leaves the editing CameraController enabled with a stale
    // saved cursor position. Playing deliberately leaves the cursor free — the historical UIMode.OnPlayToggle
    // lock through the playing controller never reliably held, and the idle editing controller's Update
    // could steal it and warp the cursor back to that stale spot, so resume must not recreate the warp.
    // The cursor calls are recorded through the CameraController.CursorState seam because batch mode owns
    // no OS cursor, and the test invokes the real OnPlayToggle subscriber instead of starting native
    // audio, so the case has no audio-backend or window-focus dependency.
    public class CameraCursorLockTest : InputTestBase
    {
        private CameraManager cameras;
        private UIMode uiMode;
        private CameraController.ICursorState previousCursor;
        private RecordingCursor cursor;
        private bool previousAnimations;

        [SetUp]
        public void SetUpCursor()
        {
            previousAnimations = Settings.Instance.Animations;
            cameras = Object.FindAnyObjectByType<CameraManager>();
            uiMode = Object.FindAnyObjectByType<UIMode>();
            previousCursor = CameraController.CursorState;
            InitializeVirtualInput(includeKeyboard: true);
            cursor = new RecordingCursor(VirtualMouse);
            CameraController.CursorState = cursor;
        }

        // Entering Playing via SetUIMode plus a mid-test failure can leave preview mode and the playing
        // camera selected across the teardown map reload, which crashes the runner — restore Normal and
        // the editing camera here rather than inline after the assertions.
        [UnityTearDown]
        public IEnumerator RestoreCursor()
        {
            uiMode.SetUIMode(UIModeType.Normal, false);
            cameras.SelectCamera(CameraType.Editing);
            cameras.CameraControllers[0].SetLockState(false);
            cameras.CameraControllers[1].SetLockState(false);
            Settings.Instance.Animations = previousAnimations;
            CameraController.CursorState = previousCursor;
            TearDownVirtualInput();
            var pauseManager = Object.FindAnyObjectByType<PauseManager>();
            if (PauseManager.IsPaused && pauseManager != null)
                pauseManager.TogglePause();
            TestUtils.ResetSharedInputState();
            yield break;
        }

        [Test]
        public void ResumingPlayingDoesNotRestoreEditingCameraMousePosition()
        {
            var editing = cameras.CameraControllers[0];
            var editingPosition = new Vector2(123, 234);
            var resumePosition = new Vector2(456, 345);

            SetVirtualControl(VirtualMouse.position, editingPosition);
            editing.SetLockState(true);
            editing.SetLockState(false);
            Assert.That(cursor.Warps, Is.EqualTo(new[] { editingPosition }));

            uiMode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
            Assert.That(editing.enabled, Is.True);
            Assert.That(editing.Camera.enabled, Is.False);

            SetVirtualControl(VirtualMouse.position, resumePosition);
            cursor.Warps.Clear();
            TogglePlayingCursor(true);
            // Playing deliberately leaves the cursor free: playback never reliably held a lock anyway,
            // and an unowned cursor lets the idle editing camera avoid stealing it to warp stale.
            Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.None));
            Assert.That(cursor.Warps, Is.Empty,
                "Resuming Playing warped the cursor even though playback owns no cursor lock.");

            // Simulates the next idle frame after resume: the still-enabled editing controller runs its
            // Update while Playing owns no lock, which is the path that warped the cursor back to the
            // stale right-click position in the reported bug.
            typeof(CameraController).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(editing, null);
            Assert.That(cursor.Warps, Is.Empty,
                "The idle editing camera warped the cursor to its stale right-click position while Playing resumed.");
            Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.None));

            TogglePlayingCursor(false);
            Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.None));
            Assert.That(cursor.Warps, Is.Empty,
                "Stopping Playing warped the cursor even though playback owned no cursor lock.");
        }

        [UnityTest]
        public IEnumerator EscapeWhileHoldingRightClickDoesNotPauseOrTrapCursor()
        {
            var editing = cameras.CameraControllers[0];
            var pauseManager = Object.FindAnyObjectByType<PauseManager>();
            using var input = new CMInput();
            input.Camera.AddCallbacks(editing);
            input.PauseMenu.AddCallbacks(pauseManager);
            input.Camera.Enable();
            input.PauseMenu.Enable();

            var startPosition = new Vector2(200, 200);
            cursor.DesktopPosition = startPosition;
            SetVirtualControl(VirtualMouse.position, startPosition);
            try
            {
                PressVirtualButton(VirtualMouse.rightButton);
                yield return null;
                Assert.That(editing.MovingCamera, Is.True);
                Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.Locked));

                PressVirtualButton(VirtualKeyboard.escapeKey);
                yield return null;
                Assert.That(PauseManager.IsPaused, Is.False);
                Assert.That(editing.MovingCamera, Is.True);
                Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.Locked));
                Assert.That(
                    CMInputCallbackInstaller.IsActionMapDisabled(typeof(CMInput.IPauseMenuActions)),
                    Is.True);

                ReleaseVirtualButton(VirtualKeyboard.escapeKey);
                ReleaseVirtualButton(VirtualMouse.rightButton);
                yield return null;
                Assert.That(editing.MovingCamera, Is.False);
                Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.None));
                Assert.That(cursor.Warps, Is.EqualTo(new[] { startPosition }));
                Assert.That(
                    CMInputCallbackInstaller.IsActionMapDisabled(typeof(CMInput.IPauseMenuActions)),
                    Is.False);

                PressVirtualButton(VirtualKeyboard.escapeKey);
                yield return null;
                ReleaseVirtualButton(VirtualKeyboard.escapeKey);
                yield return null;
                Assert.That(PauseManager.IsPaused, Is.True);
                Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.None));
            }
            finally
            {
                ReleaseVirtualButton(VirtualMouse.rightButton);
                ReleaseVirtualButton(VirtualKeyboard.escapeKey);
                if (PauseManager.IsPaused)
                    pauseManager.TogglePause();
            }
        }

#if UNITY_EDITOR_WIN
        [Test]
        public void LosingRawMouseRegistrationAfterFullscreenDoesNotBlockCameraRotationAfterPlaying()
        {
            var editing = cameras.CameraControllers[0];
            using var input = new CMInput();
            input.Camera.AddCallbacks(editing);
            input.Camera.Enable();
            input.PauseMenu.SetCallbacks(Object.FindAnyObjectByType<PauseManager>());
            input.PauseMenu.Enable();

            uiMode.SetUIMode(UIModeType.Playing, false);
            PressVirtualButton(VirtualKeyboard.escapeKey);
            ReleaseVirtualButton(VirtualKeyboard.escapeKey);
            Assert.That(UIMode.SelectedMode, Is.EqualTo(UIModeType.Normal));
            Assert.That(cameras.SelectedCameraController, Is.SameAs(editing));

            const int rightButton = 2;
            var position = new Vector2(400, 300);
            var horizontalMotion = new Vector2(10, 0);
            var startRotation = editing.transform.rotation;
            var updateCamera = typeof(CameraController).GetMethod(
                "Update",
                BindingFlags.Instance | BindingFlags.NonPublic);

            var workaround = new GameObject("Windows mouse workaround").AddComponent<WindowsHighPollingRateWorkaround>();
            var readerWindow = new System.IntPtr(1);
            var playerWindow = new System.IntPtr(2);
            workaround.ReconcileMouseRegistration(
                readerWindow,
                readerWindow,
                WindowsHighPollingRateWorkaround.NoLegacyMouseMessages);
            InputSystem.onEvent += workaround.IgnoreNativeMouseState;
            try
            {
                WindowsHighPollingRateWorkaround.ApplyMouseState(
                    VirtualMouse,
                    position,
                    Vector2.zero,
                    Vector2.zero,
                    rightButton,
                    swapButtons: false);
                updateCamera.Invoke(editing, null);
                Assert.That(input.Camera.HoldtoMoveCamera.IsPressed(), Is.True);
                Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.Locked));

                QueueMouseMotion();
                Assert.That(VirtualMouse.delta.ReadValue(), Is.EqualTo(Vector2.zero),
                    "The workaround should suppress native snapshots while its reader owns the registration.");

                // Model Unity replacing the reader's Win32 registration while the drag is held.
                workaround.ReconcileMouseRegistration(readerWindow, playerWindow, 0);
                for (var frame = 0; frame < 10; frame++)
                {
                    QueueMouseMotion();
                    updateCamera.Invoke(editing, null);
                }

                Assert.That(input.Camera.HoldtoMoveCamera.IsPressed(), Is.True);
                Assert.That(
                    Quaternion.Angle(startRotation, editing.transform.rotation),
                    Is.GreaterThan(0.1f),
                    "Unity's mouse motion should rotate the camera without another focus change.");
            }
            finally
            {
                InputSystem.onEvent -= workaround.IgnoreNativeMouseState;
                ReleaseVirtualButton(VirtualMouse.rightButton);
                Object.DestroyImmediate(workaround.gameObject);
            }

            void QueueMouseMotion()
            {
                InputSystem.QueueStateEvent(VirtualMouse, new MouseState
                {
                    position = position,
                    delta = horizontalMotion,
                    buttons = rightButton
                });
                InputSystem.Update();
            }
        }
#endif

        // RepeatedLockRequestsPreserveTheOwnersRestorePosition covers the idempotency contract the owner
        // fix must keep: a second lock request while already locked must not overwrite the saved restore
        // position, and a non-owner's requests must neither steal nor clear the lock.
        [Test]
        public void RepeatedLockRequestsPreserveTheOwnersRestorePosition()
        {
            var editing = cameras.CameraControllers[0];
            var playing = cameras.CameraControllers[1];
            var original = new Vector2(123, 234);

            SetVirtualControl(VirtualMouse.position, original);
            playing.SetLockState(true);
            SetVirtualControl(VirtualMouse.position, new Vector2(456, 345));
            playing.SetLockState(true);
            editing.SetLockState(true);
            playing.SetLockState(false);
            Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.None));
            Assert.That(cursor.Warps, Is.EqualTo(new[] { original }));
            editing.SetLockState(false);
            Assert.That(cursor.Warps.Count, Is.EqualTo(1));
        }

        [Test]
        public void RapidRightDragsRestoreThePointerPositionBeforeEachDrag()
        {
            var editing = cameras.CameraControllers[0];
            var updateCamera = typeof(CameraController).GetMethod(
                "Update",
                BindingFlags.Instance | BindingFlags.NonPublic);
            using var input = new CMInput();
            input.Camera.AddCallbacks(editing);
            input.Camera.Enable();

            var firstPosition = new Vector2(120, 240);
            var secondPosition = new Vector2(180, 240);
            var center = new Vector2(400, 300);
            cursor.DesktopPosition = firstPosition;
            SetVirtualControl(VirtualMouse.position, firstPosition);

            try
            {
                DragAndRelease();

                // The desktop pointer has moved after the warp, but Unity still holds the preceding
                // sample from when the pointer was locked at the center.
                cursor.DesktopPosition = secondPosition;
                Assert.That(VirtualMouse.position.ReadValue(), Is.EqualTo(center));
                DragAndRelease();

                Assert.That(cursor.Warps, Is.EqualTo(new[] { firstPosition, secondPosition }));
            }
            finally
            {
                ReleaseVirtualButton(VirtualMouse.rightButton);
            }

            void DragAndRelease()
            {
                PressVirtualButton(VirtualMouse.rightButton);
                updateCamera.Invoke(editing, null);
                Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.Locked));
                SetVirtualControl(VirtualMouse.position, center);
                ReleaseVirtualButton(VirtualMouse.rightButton);
                updateCamera.Invoke(editing, null);
                Assert.That(cursor.LockState, Is.EqualTo(CursorLockMode.None));
            }
        }

        // DisablingPlayingCursorOwnerReleasesOnlyItsOwnLock covers both halves of the OnDisable release:
        // disabling the owner must release the global lock exactly once, while disabling the other
        // (still-lockless) controller must leave the owner's lock and saved restore position untouched.
        [TestCase(false)]
        [TestCase(true)]
        public void DisablingPlayingCursorOwnerReleasesOnlyItsOwnLock(bool disableOwner)
        {
            var editing = cameras.CameraControllers[0];
            var playing = cameras.CameraControllers[1];
            var position = new Vector2(456, 345);

            SetVirtualControl(VirtualMouse.position, position);
            playing.SetLockState(true);

            var disabled = disableOwner ? playing : editing;
            var wasEnabled = disabled.enabled;
            try
            {
                disabled.enabled = false;
                Assert.That(cursor.LockState, Is.EqualTo(disableOwner ? CursorLockMode.None : CursorLockMode.Locked));
                Assert.That(cursor.Warps.Count, Is.EqualTo(disableOwner ? 1 : 0));
                if (disableOwner)
                    Assert.That(cursor.Warps[0], Is.EqualTo(position));
            }
            finally
            {
                disabled.enabled = wasEnabled;
            }
        }

        // Resume/pause fires AudioTimeSyncController.OnPlayToggled; invoking the production subscriber
        // keeps the regression on the real OnPlayToggle path without requiring a playing audio clock.
        private void TogglePlayingCursor(bool playing) => typeof(UIMode)
            .GetMethod("OnPlayToggle", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(uiMode, new object[] { playing });

        private sealed class RecordingCursor : CameraController.ICursorState
        {
            private readonly Mouse mouse;

            public RecordingCursor(Mouse mouse) => this.mouse = mouse;

            public CursorLockMode LockState { get; set; }
            public Vector2? DesktopPosition { get; set; }
            public readonly List<Vector2> Warps = new();

            public Vector2? GetPosition() => DesktopPosition ?? mouse.position.ReadValue();
            public void Warp(Vector2 position) => Warps.Add(position);
        }
    }

    public abstract class PreviewWorkflowTestBase : InputTestBase
    {
        private bool previousAnimations;

        [SetUp]
        public void CapturePreviewSettings()
        {
            previousAnimations = Settings.Instance.Animations;
        }

        [UnityTearDown]
        public IEnumerator RestorePreviewWorkflow()
        {
            var uiMode = Object.FindAnyObjectByType<UIMode>();
            if (uiMode != null)
            {
                uiMode.SetUIMode(UIModeType.Normal, false);
            }

            var cameras = Object.FindAnyObjectByType<CameraManager>();
            if (cameras != null)
            {
                cameras.SelectCamera(CameraType.Editing);
            }

            Settings.Instance.Animations = previousAnimations;
            yield break;
        }
    }
}
