using System;
using System.Collections.Generic;
using NUnit.Framework;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace Tests.Editor
{
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    public class WindowsMouseFocusTest : InputTestBase
    {
        private const int LeftButtonMask = 1 << (int)MouseButton.Left;

        private WindowsHighPollingRateWorkaround workaround;

        private sealed class FakePlatform : WindowsHighPollingRateWorkaround.IPlatform
        {
            public bool IsApplicationFocused { get; set; }
            public FullScreenMode FullScreenMode { get; set; } = FullScreenMode.Windowed;
            public Vector2Int ScreenSize { get; set; } = new(1280, 720);
            public CursorLockMode CursorLockState { get; set; } = CursorLockMode.None;
            public IntPtr ReaderWindow { get; set; } = new(3003);
            public IntPtr ActiveWindow { get; set; }
            public IntPtr ForegroundWindow { get; set; }
            public bool IsMinimized { get; set; }
            public IntPtr RegisteredTargetWindow { get; set; }
            public uint RegisteredFlags { get; set; }
            public Vector2Int ClientCursorPosition { get; set; } = new(200, 150);
            public Vector2Int ClientSize { get; set; } = new(1280, 720);
            public int PhysicalButtons { get; set; }
            public bool ButtonsSwapped { get; set; }
            public List<(IntPtr TargetWindow, uint Flags)> RegisterCalls { get; } = new();

            public IntPtr GetActiveWindow() => ActiveWindow;

            public IntPtr GetForegroundWindow() => ForegroundWindow;

            public bool IsWindowMinimized(IntPtr window) => IsMinimized;

            public bool TryGetRegisteredMouseDevice(out IntPtr targetWindow, out uint flags)
            {
                targetWindow = RegisteredTargetWindow;
                flags = RegisteredFlags;
                return true;
            }

            public bool RegisterMouseDevice(IntPtr targetWindow, uint flags, out int error)
            {
                RegisterCalls.Add((targetWindow, flags));
                RegisteredTargetWindow = targetWindow;
                RegisteredFlags = flags;
                error = 0;
                return true;
            }

            public bool TryGetClientCursor(IntPtr window, out Vector2Int position, out Vector2Int clientSize)
            {
                position = ClientCursorPosition;
                clientSize = ClientSize;
                return clientSize.x > 0 && clientSize.y > 0;
            }

            public int ReadPhysicalButtons() => PhysicalButtons;

            public bool AreButtonsSwapped() => ButtonsSwapped;

            public void TakeRawMouse(out int x, out int y, out int wheelX, out int wheelY)
            {
                x = 0;
                y = 0;
                wheelX = 0;
                wheelY = 0;
            }

            public void ResetArrowCursor()
            {
            }
        }

        [TearDown]
        public void RestoreInputRuntime()
        {
            if (workaround != null)
            {
                workaround.TearDown();
                UnityEngine.Object.DestroyImmediate(workaround.gameObject);
                workaround = null;
            }

            TearDownVirtualInput();
        }

        [Test]
        public void StartupFocusLossBeforeHookDoesNotInjectBackgroundClicks()
        {
            InitializeVirtualInput(includeKeyboard: false);
            using var uiInput = new DefaultInputActions();
            using var editorInput = new CMInput();
            uiInput.UI.Click.Enable();
            editorInput.PlacementControllers.PlaceObject.Enable();

            var playerWindow = new IntPtr(1001);
            var discordWindow = new IntPtr(2002);
            var platform = new FakePlatform
            {
                IsApplicationFocused = true,
                ActiveWindow = playerWindow,
                ForegroundWindow = discordWindow,
                ClientCursorPosition = new Vector2Int(200, 150),
                ClientSize = new Vector2Int(1280, 720)
            };
            workaround = new GameObject("workaround").AddComponent<WindowsHighPollingRateWorkaround>();
            workaround.InitializeForTest(platform);

            platform.PhysicalButtons = 0;
            InputSystem.Update();
            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.False);
            Assert.That(platform.RegisterCalls, Is.Empty);
            Assert.That(VirtualMouse.leftButton.isPressed, Is.False);
            Assert.That(uiInput.UI.Click.ReadValue<float>(), Is.EqualTo(0f));
            Assert.That(editorInput.PlacementControllers.PlaceObject.IsPressed(), Is.False);

            platform.ForegroundWindow = playerWindow;
            platform.ActiveWindow = playerWindow;
            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.False);

            platform.PhysicalButtons = 0;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.True);
            Assert.That(platform.RegisteredTargetWindow, Is.EqualTo(platform.ReaderWindow));
            Assert.That(platform.RegisteredFlags, Is.EqualTo(WindowsHighPollingRateWorkaround.NoLegacyMouseMessages));

            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(VirtualMouse.leftButton.isPressed, Is.True);
            Assert.That(editorInput.PlacementControllers.PlaceObject.IsPressed(), Is.True);
        }

        [Test]
        public void LosingForegroundWithoutFocusCallbackRestoresRegistrationAndStopsInput()
        {
            InitializeVirtualInput(includeKeyboard: false);
            using var uiInput = new DefaultInputActions();
            using var editorInput = new CMInput();
            uiInput.UI.Click.Enable();
            editorInput.PlacementControllers.PlaceObject.Enable();

            var playerWindow = new IntPtr(1001);
            var discordWindow = new IntPtr(2002);
            var platform = new FakePlatform
            {
                IsApplicationFocused = true,
                ActiveWindow = playerWindow,
                ForegroundWindow = playerWindow,
                RegisteredTargetWindow = playerWindow,
                RegisteredFlags = 0,
                ClientCursorPosition = new Vector2Int(200, 150),
                ClientSize = new Vector2Int(1280, 720)
            };
            workaround = new GameObject("workaround").AddComponent<WindowsHighPollingRateWorkaround>();
            workaround.InitializeForTest(platform);

            platform.PhysicalButtons = 0;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.True);

            platform.ForegroundWindow = discordWindow;
            platform.ActiveWindow = IntPtr.Zero;
            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.False);
            Assert.That(platform.RegisteredTargetWindow, Is.EqualTo(playerWindow));
            Assert.That(platform.RegisteredFlags, Is.EqualTo(0u));
            Assert.That(VirtualMouse.leftButton.isPressed, Is.False);
            Assert.That(editorInput.PlacementControllers.PlaceObject.IsPressed(), Is.False);
        }

        [Test]
        public void ApplicationFocusFalseWhileSubscribedRestoresRegistrationAndStopsInput()
        {
            InitializeVirtualInput(includeKeyboard: false);
            using var uiInput = new DefaultInputActions();
            using var editorInput = new CMInput();
            uiInput.UI.Click.Enable();
            editorInput.PlacementControllers.PlaceObject.Enable();

            var playerWindow = new IntPtr(1001);
            var platform = new FakePlatform
            {
                IsApplicationFocused = true,
                ActiveWindow = playerWindow,
                ForegroundWindow = playerWindow,
                RegisteredTargetWindow = playerWindow,
                RegisteredFlags = 0,
                ClientCursorPosition = new Vector2Int(200, 150),
                ClientSize = new Vector2Int(1280, 720)
            };
            workaround = new GameObject("workaround").AddComponent<WindowsHighPollingRateWorkaround>();
            workaround.InitializeForTest(platform);

            platform.PhysicalButtons = 0;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.True);

            platform.IsApplicationFocused = false;
            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.False);
            Assert.That(platform.RegisteredTargetWindow, Is.EqualTo(playerWindow));
            Assert.That(platform.RegisteredFlags, Is.EqualTo(0u));
            Assert.That(VirtualMouse.leftButton.isPressed, Is.False);
        }

        [Test]
        public void MinimizedPlayerWindowRestoresRegistrationAndStopsInput()
        {
            InitializeVirtualInput(includeKeyboard: false);
            using var uiInput = new DefaultInputActions();
            using var editorInput = new CMInput();
            uiInput.UI.Click.Enable();
            editorInput.PlacementControllers.PlaceObject.Enable();

            var playerWindow = new IntPtr(1001);
            var platform = new FakePlatform
            {
                IsApplicationFocused = true,
                ActiveWindow = playerWindow,
                ForegroundWindow = playerWindow,
                RegisteredTargetWindow = playerWindow,
                RegisteredFlags = 0,
                ClientCursorPosition = new Vector2Int(200, 150),
                ClientSize = new Vector2Int(1280, 720)
            };
            workaround = new GameObject("workaround").AddComponent<WindowsHighPollingRateWorkaround>();
            workaround.InitializeForTest(platform);

            platform.PhysicalButtons = 0;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.True);

            platform.IsMinimized = true;
            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.False);
            Assert.That(platform.RegisteredTargetWindow, Is.EqualTo(playerWindow));
            Assert.That(platform.RegisteredFlags, Is.EqualTo(0u));
            Assert.That(VirtualMouse.leftButton.isPressed, Is.False);
        }

        [Test]
        public void StartupWithNoActiveWindowRecoversWhenUserFocusesWindow()
        {
            InitializeVirtualInput(includeKeyboard: false);
            using var uiInput = new DefaultInputActions();
            using var editorInput = new CMInput();
            uiInput.UI.Click.Enable();
            editorInput.PlacementControllers.PlaceObject.Enable();

            var playerWindow = new IntPtr(1001);
            var discordWindow = new IntPtr(2002);
            var platform = new FakePlatform
            {
                IsApplicationFocused = true,
                ActiveWindow = IntPtr.Zero,
                ForegroundWindow = discordWindow,
                ClientCursorPosition = new Vector2Int(200, 150),
                ClientSize = new Vector2Int(1280, 720)
            };
            workaround = new GameObject("workaround").AddComponent<WindowsHighPollingRateWorkaround>();
            workaround.InitializeForTest(platform);

            platform.PhysicalButtons = 0;
            InputSystem.Update();
            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.False);
            Assert.That(platform.RegisterCalls, Is.Empty);
            Assert.That(VirtualMouse.leftButton.isPressed, Is.False);

            platform.ActiveWindow = playerWindow;
            platform.ForegroundWindow = playerWindow;
            platform.PhysicalButtons = 0;
            InputSystem.Update();

            Assert.That(workaround.IsSuppressingLegacy, Is.True);
            Assert.That(platform.RegisteredTargetWindow, Is.EqualTo(platform.ReaderWindow));
            Assert.That(platform.RegisteredFlags, Is.EqualTo(WindowsHighPollingRateWorkaround.NoLegacyMouseMessages));

            platform.PhysicalButtons = LeftButtonMask;
            InputSystem.Update();

            Assert.That(VirtualMouse.leftButton.isPressed, Is.True);
        }
    }
#endif
}
