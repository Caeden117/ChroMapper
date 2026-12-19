using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Windows high-polling-rate workaround adapted from lorddesu's state-repair follow-up:
// https://discussions.unity.com/t/performance-degradation-while-using-mouse-with-high-polling-rate-any-known-engine-version-without-the-problem/1508487/28
// Legacy-input analysis by Peter "Durante" Thoman (PH3):
// https://ph3at.github.io/posts/Windows-Input/
//
// RIDEV_NOLEGACY suppresses Windows' legacy mouse-message generation. The mouse registration
// targets WindowsRawMouseReader's message thread, which collects actual wheel and relative-motion
// reports instead of assuming Unity's pointer-message backend still supplies those fields.
//
// Suppressing legacy messages also removes mouse-position/button updates needed by the UI,
// so registration must be paired with complete mouse-state delivery. It runs before dynamic input
// processing. Native mouse snapshots are ignored only during suppression, so they cannot cancel
// a held button or overwrite the collected motion/wheel data. Normal registration is restored
// outside the client area and on focus loss so Windows handles window controls and activation.
// Mouse consumers must use the new Input System. Legacy UnityEngine.Input mouse reads, including
// those in plugins, do not receive this replacement state.
// Polling button levels cannot recover a press/release pair completed between input updates.
// Registration is process-local and does not change Windows mouse settings. 
// Windows standalone builds activate this automatically. Editor builds do not.
// Never install this in the Editor, where it can disable the Editor's own input.
//
// Unity 6000.3.29f1 includes a mitigation for high-polling-rate FPS drops in Windows players (UUM-147395).
// After upgrading, verify playback with a 1000 Hz or higher mouse before removing this workaround.
// https://issuetracker.unity.com/issues/23505/windows-player-framerate-drops-significantly-when-moving-the-mouse-cursor-with-high-polling-rate
//
// !!!!!! NOTE THAT YOU CAN STILL REPRODUCE THE FRAME DROPS BY CLICKING OUT TO ANOTHER APPLICATION, 
// AND THEN MOVING YOUR MOUSE AROUND OVER THE CM WINDOW WHILE CM DOES NOT HAVE WINDOW FOCUS.
// This is because we use normal input while not in focus to avoid CM receiving raw input meant for other applications.
public sealed class WindowsHighPollingRateWorkaround : MonoBehaviour
{
    private const int LeftButtonMask = 1 << (int)MouseButton.Left;
    private const int RightButtonMask = 1 << (int)MouseButton.Right;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    internal const uint NoLegacyMouseMessages = 0x30;
    private const int SwapButtonMetric = 23;
    private static readonly int DeviceSize = Marshal.SizeOf<RawInputDevice>();
    private static readonly RawInputDevice DefaultMouseRegistration = new() { UsagePage = 0x01, Usage = 0x02 };

    internal interface IPlatform
    {
        bool IsApplicationFocused { get; }
        FullScreenMode FullScreenMode { get; }
        Vector2Int ScreenSize { get; }
        CursorLockMode CursorLockState { get; }
        IntPtr ReaderWindow { get; }
        IntPtr GetActiveWindow();
        IntPtr GetForegroundWindow();
        bool IsWindowMinimized(IntPtr window);
        bool TryGetRegisteredMouseDevice(out IntPtr targetWindow, out uint flags);
        bool RegisterMouseDevice(IntPtr targetWindow, uint flags, out int error);
        bool TryGetClientCursor(IntPtr window, out Vector2Int position, out Vector2Int clientSize);
        int ReadPhysicalButtons();
        bool AreButtonsSwapped();
        void TakeRawMouse(out int x, out int y, out int wheelX, out int wheelY);
        void ResetArrowCursor();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr TargetWindow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private sealed class NativePlatform : IPlatform
    {
        private readonly WindowsRawMouseReader rawMouse;
        private readonly IntPtr arrowCursor;
        private readonly RawInputDevice[] devices = new RawInputDevice[1];

        public NativePlatform(WindowsRawMouseReader rawMouse, IntPtr arrowCursor)
        {
            this.rawMouse = rawMouse;
            this.arrowCursor = arrowCursor;
        }

        public bool IsApplicationFocused => Application.isFocused;
        public FullScreenMode FullScreenMode => Screen.fullScreenMode;
        public Vector2Int ScreenSize => new(Screen.width, Screen.height);
        public CursorLockMode CursorLockState => Cursor.lockState;
        public IntPtr ReaderWindow => rawMouse.Window;
        public IntPtr GetActiveWindow() => WindowsHighPollingRateWorkaround.GetActiveWindow();
        public IntPtr GetForegroundWindow() => WindowsHighPollingRateWorkaround.GetForegroundWindow();
        public bool IsWindowMinimized(IntPtr window) => IsIconic(window);

        public bool TryGetRegisteredMouseDevice(out IntPtr targetWindow, out uint flags)
        {
            targetWindow = IntPtr.Zero;
            flags = 0;
            uint count = 0;
            if (GetRegisteredRawInputDevices(null, ref count, DeviceSize) == uint.MaxValue)
                return false;

            var registered = new RawInputDevice[count];
            if (GetRegisteredRawInputDevices(registered, ref count, DeviceSize) == uint.MaxValue)
                return false;

            foreach (var device in registered)
            {
                if (device.UsagePage == DefaultMouseRegistration.UsagePage && device.Usage == DefaultMouseRegistration.Usage)
                {
                    targetWindow = device.TargetWindow;
                    flags = device.Flags;
                    break;
                }
            }

            return true;
        }

        public bool RegisterMouseDevice(IntPtr targetWindow, uint flags, out int error)
        {
            devices[0] = new RawInputDevice
            {
                UsagePage = DefaultMouseRegistration.UsagePage,
                Usage = DefaultMouseRegistration.Usage,
                Flags = flags,
                TargetWindow = targetWindow
            };
            if (RegisterRawInputDevices(devices, 1, DeviceSize))
            {
                error = 0;
                return true;
            }

            error = Marshal.GetLastWin32Error();
            return false;
        }

        public bool TryGetClientCursor(IntPtr window, out Vector2Int position, out Vector2Int clientSize)
        {
            position = Vector2Int.zero;
            clientSize = Vector2Int.zero;
            if (!GetCursorPos(out var point)
                || !ScreenToClient(window, ref point)
                || !GetClientRect(window, out var clientRect)
                || clientRect.Right <= 0 || clientRect.Bottom <= 0)
            {
                return false;
            }

            position = new Vector2Int(point.X, point.Y);
            clientSize = new Vector2Int(clientRect.Right, clientRect.Bottom);
            return true;
        }

        public int ReadPhysicalButtons() => (IsPressed(0x01) ? LeftButtonMask : 0)
            | (IsPressed(0x02) ? RightButtonMask : 0)
            | (IsPressed(0x04) ? 4 : 0)
            | (IsPressed(0x06) ? 8 : 0)
            | (IsPressed(0x05) ? 16 : 0);

        public bool AreButtonsSwapped() => GetSystemMetrics(SwapButtonMetric) != 0;

        public void TakeRawMouse(out int x, out int y, out int wheelX, out int wheelY) =>
            rawMouse.Take(out x, out y, out wheelX, out wheelY);

        public void ResetArrowCursor() => SetCursor(arrowCursor);
    }

    private IntPtr playerWindow;
    private FullScreenMode windowMode;
    private bool suppressingLegacy;
    private bool swapButtons;
    private WindowsRawMouseReader rawMouse;
    private float wheelScale;
    private RawInputDevice normalRegistration = DefaultMouseRegistration;
    private CursorLockMode previousCursorLock;
    private IPlatform platform;

    internal bool IsSuppressingLegacy => suppressingLegacy;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Initialize()
    {
        new GameObject("Windows high polling rate workaround")
            .AddComponent<WindowsHighPollingRateWorkaround>();
    }

    private void Awake()
    {
        DontDestroyOnLoad(gameObject);
        rawMouse = new WindowsRawMouseReader();
        try
        {
            rawMouse.Start();
        }
        catch (Exception error)
        {
            Debug.LogError($"[WindowsMousePolling] Raw mouse receiver failed: {error}");
            rawMouse.Dispose();
            rawMouse = null;
            return;
        }

        platform = new NativePlatform(rawMouse, LoadCursor(IntPtr.Zero, new IntPtr(32512)));
        wheelScale = InputSystem.settings.scrollDeltaBehavior == InputSettings.ScrollDeltaBehavior.UniformAcrossAllPlatforms
            ? 1f / 120f
            : 1f;
        HandleFocusChanged(platform.IsApplicationFocused);
    }

    private void OnApplicationFocus(bool hasFocus) => HandleFocusChanged(hasFocus);

    private void OnDestroy()
    {
        TearDown();
        rawMouse?.Dispose();
    }
#endif

    internal void InitializeForTest(IPlatform testPlatform, float testWheelScale = 1f)
    {
        platform = testPlatform;
        wheelScale = testWheelScale;
        HandleFocusChanged(platform.IsApplicationFocused);
    }

    internal void HandleFocusChanged(bool hasFocus)
    {
        InputSystem.onBeforeUpdate -= InjectMouseState;
        InputSystem.onEvent -= IgnoreNativeMouseState;
        if (platform == null)
            return;

        if (!hasFocus)
        {
            playerWindow = IntPtr.Zero;
            RestoreRegistration("focus lost");
            return;
        }

        RefreshPlayerWindow(platform.FullScreenMode);

        // Leave the activation click in normal Windows input until its release is delivered.
        InputSystem.onBeforeUpdate += InjectMouseState;
        InputSystem.onEvent += IgnoreNativeMouseState;
    }

    internal void TearDown()
    {
        InputSystem.onBeforeUpdate -= InjectMouseState;
        InputSystem.onEvent -= IgnoreNativeMouseState;
        playerWindow = IntPtr.Zero;
        RestoreRegistration("shutdown");
    }

    private bool RefreshPlayerWindow(FullScreenMode currentMode) => RefreshPlayerWindow(
        currentMode,
        platform.GetForegroundWindow());

    private bool RefreshPlayerWindow(FullScreenMode currentMode, IntPtr foregroundWindow)
    {
        var activeWindow = platform.GetActiveWindow();
        if (activeWindow == IntPtr.Zero
            || activeWindow != foregroundWindow
            || platform.IsWindowMinimized(activeWindow))
        {
            playerWindow = IntPtr.Zero;
            RestoreRegistration("window not foreground");
            return false;
        }

        playerWindow = activeWindow;
        windowMode = currentMode;
        RefreshMouseRegistration();
        return true;
    }

    private void RefreshMouseRegistration()
    {
        if (!platform.TryGetRegisteredMouseDevice(out var targetWindow, out var flags))
            return;

        ReconcileMouseRegistration(platform.ReaderWindow, targetWindow, flags);
    }

    internal void ReconcileMouseRegistration(IntPtr readerWindow, IntPtr targetWindow, uint flags)
    {
        suppressingLegacy = targetWindow == readerWindow && flags == NoLegacyMouseMessages;
        if (suppressingLegacy)
            return;

        normalRegistration.TargetWindow = targetWindow;
        normalRegistration.Flags = flags;
    }

    private void RestoreRegistration(string reason)
    {
        if (!suppressingLegacy || platform == null)
            return;

        if (platform.RegisterMouseDevice(normalRegistration.TargetWindow, normalRegistration.Flags, out var error))
        {
            suppressingLegacy = false;
        }
        else
        {
            Debug.LogWarning($"[WindowsMousePolling] Could not restore mouse registration: reason={reason}, error={error}.");
        }
    }

    private bool ApplyRegistration(string reason)
    {
        if (!platform.RegisterMouseDevice(platform.ReaderWindow, NoLegacyMouseMessages, out var error))
        {
            Debug.LogWarning($"[WindowsMousePolling] RIDEV_NOLEGACY registration failed: reason={reason}, error={error}.");
            return false;
        }

        // GetAsyncKeyState reports physical buttons. Refresh Windows' mapping each time suppression starts.
        swapButtons = platform.AreButtonsSwapped();
        suppressingLegacy = true;
        platform.TakeRawMouse(out _, out _, out _, out _);
        platform.ResetArrowCursor();
        previousCursorLock = platform.CursorLockState;
        return true;
    }

    private void InjectMouseState()
    {
        if (InputState.currentUpdateType != InputUpdateType.Dynamic || platform == null)
            return;

        if (!platform.IsApplicationFocused)
        {
            playerWindow = IntPtr.Zero;
            RestoreRegistration("focus lost");
            return;
        }

        // Unity can replace its window and raw-input target when it applies a fullscreen switch,
        // and startup focus loss can leave Application.isFocused true while another app is foreground.
        var currentMode = platform.FullScreenMode;
        var foregroundWindow = platform.GetForegroundWindow();
        if (playerWindow == IntPtr.Zero
            || currentMode != windowMode
            || foregroundWindow != playerWindow
            || platform.IsWindowMinimized(playerWindow))
        {
            if (!RefreshPlayerWindow(currentMode, foregroundWindow))
                return;
        }

        var mouse = Mouse.current;
        if (mouse == null || !platform.TryGetClientCursor(playerWindow, out var point, out var clientSize))
            return;

        var physicalButtons = platform.ReadPhysicalButtons();
        var insideClient = point.x >= 0 && point.y >= 0 && point.x < clientSize.x && point.y < clientSize.y;
        // Changing registration while a button is held can swallow the legacy release and leave
        // Windows' activation/drag state stuck. Switch only between complete clicks.
        if (physicalButtons == 0)
        {
            if (insideClient && !suppressingLegacy)
                ApplyRegistration("client area, buttons released");
            else if (!insideClient)
                RestoreRegistration("outside client area");
        }

        if (!suppressingLegacy)
            return;

        var cursorLock = platform.CursorLockState;
        if (previousCursorLock != cursorLock)
        {
            previousCursorLock = cursorLock;
            if (previousCursorLock == CursorLockMode.None)
                platform.ResetArrowCursor();
        }

        var screenSize = platform.ScreenSize;
        var position = MapClientPosition(
            point,
            clientSize,
            screenSize,
            clientSize != screenSize && currentMode == FullScreenMode.FullScreenWindow);
        platform.TakeRawMouse(out var x, out var y, out var wheelX, out var wheelY);
        ApplyMouseState(
            mouse,
            position,
            new Vector2(x, -y),
            new Vector2(wheelX, wheelY) * wheelScale,
            physicalButtons,
            swapButtons);
    }

    private static bool IsPressed(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    internal static Vector2? GetDesktopCursorPosition() => GetCursorPos(out var point)
        ? new Vector2(point.X, point.Y)
        : null;

    internal static void WarpDesktopCursor(Vector2 position) => SetCursorPos((int)position.x, (int)position.y);

    internal void IgnoreNativeMouseState(InputEventPtr eventPointer, InputDevice device)
    {
        // With suppression active this reader owns the mouse state. Unity's incomplete native
        // snapshots can otherwise release a held button between our updates and cancel UI drags.
        if (suppressingLegacy)
            SuppressMouseStateEvent(eventPointer, device);
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetRegisteredRawInputDevices(
        [Out] RawInputDevice[] devices,
        ref uint deviceCount,
        int deviceSize);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(
        [In] RawInputDevice[] devices,
        uint deviceCount,
        int deviceSize);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetActiveWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr window, ref Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "LoadCursorW", ExactSpelling = true)]
    private static extern IntPtr LoadCursor(IntPtr instance, IntPtr cursorName);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SetCursor(IntPtr cursor);
#endif

    internal static Vector2 MapClientPosition(
        Vector2Int clientPosition,
        Vector2Int clientSize,
        Vector2Int screenSize,
        bool letterboxed)
    {
        var position = new Vector2(clientPosition.x, clientSize.y - 1 - clientPosition.y);
        if (clientSize == screenSize)
            return position;

        var scale = new Vector2(
            (float)screenSize.x / clientSize.x,
            (float)screenSize.y / clientSize.y);
        if (!letterboxed)
            return Vector2.Scale(position, scale);

        // Borderless fullscreen preserves the render aspect ratio and centers it in the client area.
        var uniformScale = Mathf.Max(scale.x, scale.y);
        var letterboxOffset = ((Vector2)clientSize * uniformScale - (Vector2)screenSize) * 0.5f;
        return position * uniformScale - letterboxOffset;
    }

    internal static void SuppressMouseStateEvent(InputEventPtr eventPointer, InputDevice device)
    {
        if (device is Mouse && (eventPointer.IsA<StateEvent>() || eventPointer.IsA<DeltaStateEvent>()))
            eventPointer.handled = true;
    }

    internal static void ApplyMouseState(
        Mouse mouse,
        Vector2 position,
        Vector2 delta,
        Vector2 scroll,
        int physicalButtons,
        bool swapButtons)
    {
        var buttons = physicalButtons;
        if (swapButtons)
        {
            var leftButton = physicalButtons & LeftButtonMask;
            var rightButton = physicalButtons & RightButtonMask;
            buttons = (physicalButtons & ~(LeftButtonMask | RightButtonMask)) | (leftButton << 1) | (rightButton >> 1);
        }

        // Apply once per dynamic update. No queued repair competes with native button snapshots.
        InputState.Change(mouse, new MouseState
        {
            position = position,
            delta = delta,
            scroll = scroll,
            buttons = (ushort)buttons
        });
    }
}
