using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using RavenRoute.UI;
using ValheimModShared;

namespace RavenRoute.Input
{
    /// <summary>
    /// Large-Map-only dual-input controller.
    /// Polls configured KBM and Gamepad chords strictly while Valheim's Large Map is open,
    /// validates mouse clicks against the Large Map rect, resolves world (X, Z) coordinates
    /// plus nearby map pin labels, and coordinates vanilla ping suppression.
    /// </summary>
    public sealed class LargeMapInputController : IDisposable
    {
        private static readonly string[] DiagnosticZInputButtons =
        {
            "JoyButtonA", "JoyButtonB", "JoyButtonX", "JoyButtonY",
            "JoyLBumper", "JoyRBumper", "JoyLTrigger", "JoyRTrigger",
            "JoyTabLeft", "JoyTabRight", "JoyAltKeys",
            "JoyDPadUp", "JoyDPadDown", "JoyDPadLeft", "JoyDPadRight",
            "JoyLStick", "JoyRStick", "JoyBack", "JoyStart", "JoyMap"
        };

        private static readonly KeyCode[] DiagnosticKeyCodes =
        {
            KeyCode.Mouse0, KeyCode.Mouse1, KeyCode.Mouse2, KeyCode.Mouse3, KeyCode.Mouse4,
            KeyCode.Tab, KeyCode.Delete, KeyCode.Backspace, KeyCode.Return, KeyCode.Space,
            KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftControl, KeyCode.RightControl,
            KeyCode.LeftAlt, KeyCode.RightAlt,
            KeyCode.N, KeyCode.B, KeyCode.P, KeyCode.M, KeyCode.R, KeyCode.F,
            KeyCode.JoystickButton0, KeyCode.JoystickButton1, KeyCode.JoystickButton2, KeyCode.JoystickButton3,
            KeyCode.JoystickButton4, KeyCode.JoystickButton5, KeyCode.JoystickButton6, KeyCode.JoystickButton7,
            KeyCode.JoystickButton8, KeyCode.JoystickButton9, KeyCode.JoystickButton10, KeyCode.JoystickButton11
        };

        private readonly DiagnosticLogger _logger;
        private readonly ConfigEntry<bool> _logRawMapInputs;
        private readonly DualInputBinding _addWaypointBinding;
        private readonly DualInputBinding _focusPanelBinding;

        private bool _reflectionProbed;
        private MethodInfo? _screenToWorldMethod;
        private FieldInfo? _gamepadCrosshairField;
        private FieldInfo? _mapImageLargeField;
        private FieldInfo? _pinsField;
        private FieldInfo? _largeZoomField;

        private bool _wasLargeMapOpen;
        private bool? _lastGamepadActive;
        private int _lastAddWaypointFrame = -1;
        private bool _disposed;

        /// <summary>
        /// Fired when AddWaypoint triggers in Large Map mode.
        /// Parameters: resolved world coordinate (snapped to matched pin if found) and optional pin name.
        /// </summary>
        public event Action<Vector3, string?>? AddWaypointRequested;
        public event Action? FocusPanelRequested;

        private Func<bool>? _isPanelFocused;
        private Func<Vector3, bool>? _isPointOverPanel;

        public DualInputBinding AddWaypointBinding => _addWaypointBinding;
        public DualInputBinding FocusPanelBinding => _focusPanelBinding;

        public void AttachPanelGuard(Func<bool> isPanelFocused, Func<Vector3, bool> isPointOverPanel)
        {
            _isPanelFocused = isPanelFocused;
            _isPointOverPanel = isPointOverPanel;
        }

        public LargeMapInputController(
            DiagnosticLogger logger,
            ConfigEntry<bool> logRawMapInputs,
            DualInputBinding addWaypointBinding,
            DualInputBinding focusPanelBinding)
        {
            _logger = logger;
            _logRawMapInputs = logRawMapInputs;
            _addWaypointBinding = addWaypointBinding;
            _focusPanelBinding = focusPanelBinding;
        }

        /// <summary>
        /// Checked from Chat.SendPing Prefix to suppress vanilla pings when AddWaypoint is active.
        /// </summary>
        public bool ShouldSuppressMapPing()
        {
            Minimap? minimap = Minimap.instance;
            if (minimap == null || !Minimap.IsOpen() || minimap.m_mode != Minimap.MapMode.Large)
            {
                return false;
            }

            if (IsTextEntryActive())
            {
                return false;
            }

            if (Time.frameCount == _lastAddWaypointFrame)
            {
                return true;
            }

            if (_isPanelFocused != null && _isPanelFocused())
            {
                return true;
            }

            return _addWaypointBinding.IsSuppressingVanillaAction();
        }

        public void Tick()
        {
            Minimap? minimap = Minimap.instance;
            if (minimap == null)
            {
                ResetMapStateIfNeeded();
                return;
            }

            if (!_reflectionProbed)
            {
                ProbeMinimapReflection();
            }

            bool isLargeMapOpen = Minimap.IsOpen() && minimap.m_mode == Minimap.MapMode.Large;
            if (isLargeMapOpen != _wasLargeMapOpen)
            {
                _wasLargeMapOpen = isLargeMapOpen;
                bool gamepadActive = IsGamepadActiveSafe();
                _lastGamepadActive = gamepadActive;
                _logger.Debug(
                    $"Large Map {(isLargeMapOpen ? "OPENED" : "CLOSED")} | m_mode={minimap.m_mode} | ActiveInput={(gamepadActive ? "Gamepad" : "KeyboardMouse")}");
            }

            if (!isLargeMapOpen)
            {
                return;
            }

            bool currentGamepadActive = IsGamepadActiveSafe();
            if (_lastGamepadActive != currentGamepadActive)
            {
                _lastGamepadActive = currentGamepadActive;
                _logger.Debug($"Large Map input device switched -> {(currentGamepadActive ? "Gamepad" : "KeyboardMouse")}");
            }

            if (IsTextEntryActive())
            {
                return;
            }

            bool panelFocused = _isPanelFocused != null && _isPanelFocused();

            MapFocusInputPatch.IsModPolling = true;
            try
            {
                if (_logRawMapInputs.Value)
                {
                    PollRawInputDiagnostics();
                }

                if (!panelFocused && _addWaypointBinding.IsTriggered(out string addScheme, out string addChord))
                {
                    DispatchAddWaypoint(minimap, _addWaypointBinding.ActionName, addScheme, addChord, currentGamepadActive);
                }

                if (_focusPanelBinding.IsTriggered(out string focusScheme, out string focusChord))
                {
                    _logger.Info($"[MapInput] Action={_focusPanelBinding.ActionName} | Scheme={focusScheme} | Chord='{focusChord}'");
                    FocusPanelRequested?.Invoke();
                }
            }
            finally
            {
                MapFocusInputPatch.IsModPolling = false;
            }
        }

        private void DispatchAddWaypoint(
            Minimap minimap,
            string actionName,
            string matchedScheme,
            string matchedChord,
            bool gamepadActive)
        {
            bool useGamepadCursor = matchedScheme == "Gamepad" || gamepadActive;
            Vector3 screenPos = GetMapCursorScreenPosition(minimap, useGamepadCursor, out string cursorSource);

            if (!useGamepadCursor && !IsScreenPointInsideLargeMap(minimap, screenPos))
            {
                _logger.Debug(
                    $"[MapInput] Ignored {actionName}: mouse ({screenPos.x:F1}, {screenPos.y:F1}) is outside Large Map bounds.");
                return;
            }

            if (!useGamepadCursor && _isPointOverPanel != null && _isPointOverPanel(screenPos))
            {
                _logger.Debug($"[MapInput] Ignored {actionName}: mouse ({screenPos.x:F1}, {screenPos.y:F1}) is over RavenRoute panel.");
                return;
            }

            if (!TryScreenToWorld(minimap, screenPos, out Vector3 worldPos))
            {
                _logger.Warn(
                    $"[MapInput] Action={actionName} | Scheme={matchedScheme} | Chord='{matchedChord}' | World=<ScreenToWorldPoint unavailable>");
                return;
            }

            _lastAddWaypointFrame = Time.frameCount;

            string? pinName = null;
            if (TryFindNearbyPin(minimap, worldPos, out Vector3 pinPos, out string? matchedPinName, out float pinDist))
            {
                worldPos = pinPos;
                pinName = matchedPinName;
                _logger.Debug($"[MapInput] Matched nearby pin '{pinName ?? "<unnamed>"}' (dist={pinDist:F1}m) -> snapped to ({pinPos.x:F1}, {pinPos.z:F1}).");
            }

            _logger.Info(
                $"[MapInput] Action={actionName} | Scheme={matchedScheme} | Chord='{matchedChord}' | Cursor={cursorSource}({screenPos.x:F1}, {screenPos.y:F1}) | World=({worldPos.x:F1}, {worldPos.z:F1}) | Name='{pinName ?? "<coords>"}'");

            if (AddWaypointRequested == null)
            {
                _logger.Warn("[MapInput] AddWaypointRequested has no subscribers.");
                return;
            }

            try
            {
                AddWaypointRequested.Invoke(worldPos, pinName);
            }
            catch (Exception ex)
            {
                _logger.Error("[MapInput] Exception while handling AddWaypointRequested.", ex);
            }
        }

        private void ProbeMinimapReflection()
        {
            _reflectionProbed = true;

            _screenToWorldMethod = AccessTools.Method(typeof(Minimap), "ScreenToWorldPoint", new[] { typeof(Vector3) });
            _gamepadCrosshairField = AccessTools.Field(typeof(Minimap), "m_gamepadCrosshair");
            _mapImageLargeField = AccessTools.Field(typeof(Minimap), "m_mapImageLarge");
            _pinsField = AccessTools.Field(typeof(Minimap), "m_pins");
            _largeZoomField = AccessTools.Field(typeof(Minimap), "m_largeZoom");

            _logger.Debug(
                $"Minimap reflection probe | ScreenToWorldPoint={(_screenToWorldMethod != null ? "FOUND" : "MISSING")} | m_gamepadCrosshair={(_gamepadCrosshairField != null ? "FOUND" : "MISSING")} | m_mapImageLarge={(_mapImageLargeField != null ? "FOUND" : "MISSING")} | m_pins={(_pinsField != null ? "FOUND" : "MISSING")} | m_largeZoom={(_largeZoomField != null ? "FOUND" : "MISSING")}");
        }

        /// <summary>
        /// Checks Valheim's Minimap.m_pins for the closest user/POI pin within the current
        /// zoom-scaled pick radius (matching Valheim's own map pin hit radius).
        /// </summary>
        private bool TryFindNearbyPin(
            Minimap minimap,
            Vector3 worldPos,
            out Vector3 pinPos,
            out string? pinName,
            out float matchedDistance)
        {
            pinPos = worldPos;
            pinName = null;
            matchedDistance = float.MaxValue;

            if (_pinsField == null || _pinsField.GetValue(minimap) is not List<Minimap.PinData> pins)
            {
                return false;
            }

            float largeZoom = 0.25f;
            if (_largeZoomField != null && _largeZoomField.GetValue(minimap) is float z && z > 0.001f)
            {
                largeZoom = z;
            }

            // Matches Valheim's native right-click pin selection radius on the Large Map.
            float searchRadius = Mathf.Clamp(minimap.m_removeRadius * largeZoom * 2f, 15f, 250f);
            float bestDistSq = searchRadius * searchRadius;
            Minimap.PinData? bestPin = null;

            for (int i = 0; i < pins.Count; i++)
            {
                Minimap.PinData pin = pins[i];
                if (IsIgnoredPinType(pin.m_type) || RavenMapPinManager.IsManagedPin(pin))
                {
                    continue;
                }

                float dx = pin.m_pos.x - worldPos.x;
                float dz = pin.m_pos.z - worldPos.z;
                float distSq = dx * dx + dz * dz;
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    bestPin = pin;
                }
            }

            if (bestPin == null)
            {
                return false;
            }

            pinPos = bestPin.m_pos;
            matchedDistance = Mathf.Sqrt(bestDistSq);

            if (!string.IsNullOrWhiteSpace(bestPin.m_name))
            {
                pinName = NormalizePinName(bestPin.m_name);
            }
            else if (bestPin.m_type == Minimap.PinType.Death)
            {
                pinName = "Grave";
            }

            return true;
        }

        private static string NormalizePinName(string rawName)
        {
            string trimmed = rawName.Trim();

            // Replace Valheim's internal "$hud_mapday <day>" token with "Day <day>".
            const string mapDayToken = "$hud_mapday";
            if (trimmed.StartsWith(mapDayToken, StringComparison.OrdinalIgnoreCase))
            {
                string remainder = trimmed.Substring(mapDayToken.Length).Trim();
                return remainder.Length > 0 ? $"Day {remainder}" : "Day";
            }

            return trimmed;
        }

        private static bool IsIgnoredPinType(Minimap.PinType pinType)
        {
            return pinType == Minimap.PinType.Ping
            || pinType == Minimap.PinType.Player
            || pinType == Minimap.PinType.RandomEvent
            || pinType == Minimap.PinType.EventArea;
        }

        private bool IsScreenPointInsideLargeMap(Minimap minimap, Vector3 screenPos)
        {
            if (_mapImageLargeField == null)
            {
                return true;
            }

            if (_mapImageLargeField.GetValue(minimap) is not RawImage mapImage || mapImage == null)
            {
                return true;
            }

            RectTransform rect = mapImage.rectTransform;
            Canvas? canvas = mapImage.canvas;
            Camera? uiCamera = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
            ? canvas.worldCamera
            : null;

            return RectTransformUtility.RectangleContainsScreenPoint(rect, screenPos, uiCamera);
        }

        private Vector3 GetMapCursorScreenPosition(Minimap minimap, bool preferGamepadCrosshair, out string source)
        {
            if (preferGamepadCrosshair && _gamepadCrosshairField != null)
            {
                object? rawField = _gamepadCrosshairField.GetValue(minimap);
                if (rawField is RectTransform crosshairRect && crosshairRect != null && crosshairRect.gameObject.activeInHierarchy)
                {
                    source = "GamepadCrosshair";
                    return crosshairRect.position;
                }
            }

            source = "MousePosition";
            return UnityEngine.Input.mousePosition;
        }

        private bool TryScreenToWorld(Minimap minimap, Vector3 screenPos, out Vector3 worldPos)
        {
            worldPos = Vector3.zero;
            if (_screenToWorldMethod == null)
            {
                return false;
            }

            try
            {
                object? result = _screenToWorldMethod.Invoke(minimap, new object[] { screenPos });
                if (result is Vector3 vec)
                {
                    worldPos = vec;
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Exception invoking Minimap.ScreenToWorldPoint(Vector3).", ex);
            }

            return false;
        }

        private static bool IsGamepadActiveSafe()
        {
            return ZInput.instance != null && ZInput.IsGamepadActive();
        }

        private static bool IsTextEntryActive()
        {
            if (Minimap.InTextInput())
            {
                return true;
            }

            if (Console.IsVisible())
            {
                return true;
            }

            if (Chat.instance != null && Chat.instance.IsChatDialogWindowVisible())
            {
                return true;
            }

            return false;
        }

        private void PollRawInputDiagnostics()
        {
            if (ZInput.instance != null)
            {
                for (int i = 0; i < DiagnosticZInputButtons.Length; i++)
                {
                    string btn = DiagnosticZInputButtons[i];
                    try
                    {
                        if (ZInput.GetButtonDown(btn))
                        {
                            _logger.Debug($"[RawProbe] ZInput.GetButtonDown('{btn}') | IsGamepadActive={IsGamepadActiveSafe()}");
                        }
                    }
                    catch
                    {
                        // Ignore unmapped ZInput names safely.
                    }
                }
            }

            for (int i = 0; i < DiagnosticKeyCodes.Length; i++)
            {
                KeyCode key = DiagnosticKeyCodes[i];
                if (UnityEngine.Input.GetKeyDown(key))
                {
                    _logger.Debug($"[RawProbe] Input.GetKeyDown(KeyCode.{key}) | IsGamepadActive={IsGamepadActiveSafe()}");
                }
            }
        }

        private void ResetMapStateIfNeeded()
        {
            if (_wasLargeMapOpen)
            {
                _wasLargeMapOpen = false;
                _lastGamepadActive = null;
                _logger.Debug("Large Map state reset (Minimap.instance became null).");
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _addWaypointBinding.Dispose();
            _focusPanelBinding.Dispose();
            _disposed = true;
        }
    }
}
