using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using ValheimModShared;

namespace RavenRoute.UI
{
    /// <summary>
    /// Full Focus Isolation (Option B) for RavenRoute's Large Map drawer:
    ///   1. Runs LargeMapRoutePanel's pre-Minimap tick, then skips Minimap.Update() on EVERY frame
    ///      while focused (and on the unfocus frame) to completely freeze map scrolling/panning,
    ///      trigger zooming, D-Pad pin cycling, A/LB/RB pin actions, and B/Esc map close.
    ///   2. Patches UIGamePad.Update() / ButtonPressed() so standalone map UI buttons
    ///      (such as Y "Visible to other players") cannot fire while focused.
    ///   3. Never blocks Minimap.AddPin / RemovePin, and exposes RefreshMinimapPins() so edits
    ///      made inside the focused drawer update raven map pins immediately.
    /// </summary>
    internal static class MapFocusInputPatch
    {
        private static Func<bool>? _shouldBlockMapInput;
        private static Func<bool>? _onBeforeMinimapUpdate;
        private static MethodInfo? _zInputResetButtonMethod;
        private static MethodInfo? _updatePinsMethod;
        private static int _takeInputArgIndex = -1;
        private static int _suppressThroughFrame = -1;

        public static bool IsModPolling { get; set; }

        public static void Bind(Func<bool> shouldBlockMapInput, Func<bool> onBeforeMinimapUpdate)
        {
            _shouldBlockMapInput = shouldBlockMapInput;
            _onBeforeMinimapUpdate = onBeforeMinimapUpdate;
        }

        public static void Unbind()
        {
            _shouldBlockMapInput = null;
            _onBeforeMinimapUpdate = null;
            _suppressThroughFrame = -1;
            IsModPolling = false;
        }

        public static void SuppressThroughFrame(int frame)
        {
            if (frame > _suppressThroughFrame)
            {
                _suppressThroughFrame = frame;
            }
        }

        public static void Apply(Harmony harmony, DiagnosticLogger logger)
        {
            _zInputResetButtonMethod = AccessTools.Method(typeof(ZInput), "ResetButtonStatus", new[] { typeof(string) });
            _updatePinsMethod = AccessTools.Method(typeof(Minimap), "UpdatePins", Type.EmptyTypes);
            logger.Debug($"[MapFocusPatch] Minimap.UpdatePins() = {(_updatePinsMethod != null ? "FOUND" : "MISSING")}");

            // 1. Freeze Minimap.Update() while focused (and on the frame B/R3 exits focus).
            MethodInfo? updateMethod = AccessTools.Method(typeof(Minimap), "Update", Type.EmptyTypes);
            if (updateMethod != null)
            {
                harmony.Patch(
                    updateMethod,
                    prefix: new HarmonyMethod(typeof(MapFocusInputPatch), nameof(MinimapUpdatePrefix)));
                logger.Debug("[MapFocusPatch] Patched Minimap.Update().");
            }
            else
            {
                logger.Warn("[MapFocusPatch] Could not locate Minimap.Update().");
            }

            // 2. Belt-and-suspenders: force takeInput=false if UpdateMap is invoked externally.
            MethodInfo? updateMapMethod = AccessTools.Method(typeof(Minimap), "UpdateMap");
            if (updateMapMethod != null)
            {
                ParameterInfo[] parameters = updateMapMethod.GetParameters();
                _takeInputArgIndex = -1;
                for (int i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].ParameterType == typeof(bool) &&
                        (string.Equals(parameters[i].Name, "takeInput", StringComparison.OrdinalIgnoreCase) || _takeInputArgIndex < 0))
                    {
                        _takeInputArgIndex = i;
                    }
                }

                if (_takeInputArgIndex >= 0)
                {
                    harmony.Patch(
                        updateMapMethod,
                        prefix: new HarmonyMethod(typeof(MapFocusInputPatch), nameof(UpdateMapPrefix)));
                    logger.Debug($"[MapFocusPatch] Patched Minimap.UpdateMap (takeInputIndex={_takeInputArgIndex}).");
                }
            }

            // 3. Block Valheim's UIGamePad button listeners (e.g., Y "Visible to other players").
            Type? uiGamePadType = AccessTools.TypeByName("UIGamePad");
            if (uiGamePadType != null)
            {
                MethodInfo? gpUpdate = AccessTools.Method(uiGamePadType, "Update", Type.EmptyTypes);
                if (gpUpdate != null)
                {
                    harmony.Patch(
                        gpUpdate,
                        prefix: new HarmonyMethod(typeof(MapFocusInputPatch), nameof(BlockVoidWhenFocusedPrefix)));
                    logger.Debug("[MapFocusPatch] Patched UIGamePad.Update().");
                }

                MethodInfo? gpPressed = AccessTools.Method(uiGamePadType, "ButtonPressed", Type.EmptyTypes);
                if (gpPressed != null && gpPressed.ReturnType == typeof(bool))
                {
                    harmony.Patch(
                        gpPressed,
                        prefix: new HarmonyMethod(typeof(MapFocusInputPatch), nameof(BlockBoolWhenFocusedPrefix)));
                    logger.Debug("[MapFocusPatch] Patched UIGamePad.ButtonPressed().");
                }
            }
            else
            {
                logger.Warn("[MapFocusPatch] Could not locate UIGamePad type.");
            }
        }

        public static void RefreshMinimapPins(Minimap? minimap)
        {
            if (minimap == null || _updatePinsMethod == null)
            {
                return;
            }

            try
            {
                _updatePinsMethod.Invoke(minimap, null);
            }
            catch
            {
                // Ignore safely if Minimap is initializing or tearing down.
            }
        }

        public static void TryResetZInputButton(string buttonName)
        {
            if (_zInputResetButtonMethod == null || ZInput.instance == null)
            {
                return;
            }

            try
            {
                _zInputResetButtonMethod.Invoke(null, new object[] { buttonName });
            }
            catch
            {
                // Ignore safely if ZInput does not track that button name.
            }
        }

        private static bool ShouldBlockNow()
        {
            if (IsModPolling)
            {
                return false;
            }

            if (Time.frameCount <= _suppressThroughFrame)
            {
                return true;
            }

            return _shouldBlockMapInput != null && _shouldBlockMapInput();
        }

        private static bool MinimapUpdatePrefix(Minimap __instance)
        {
            bool consumedClose = _onBeforeMinimapUpdate != null && _onBeforeMinimapUpdate();

            if (consumedClose || ShouldBlockNow())
            {
                // Keep our own pin additions/removals visually synced while map input & scrolling stay frozen.
                if (Minimap.IsOpen())
                {
                    RefreshMinimapPins(__instance);
                }

                return false;
            }

            return true;
        }

        private static void UpdateMapPrefix(object[] __args)
        {
            if (!ShouldBlockNow())
            {
                return;
            }

            if (_takeInputArgIndex >= 0 && _takeInputArgIndex < __args.Length)
            {
                __args[_takeInputArgIndex] = false;
            }
        }

        private static bool BlockVoidWhenFocusedPrefix()
        {
            return !ShouldBlockNow();
        }

        private static bool BlockBoolWhenFocusedPrefix(ref bool __result)
        {
            if (!ShouldBlockNow())
            {
                return true;
            }

            __result = false;
            return false;
        }
    }
}
