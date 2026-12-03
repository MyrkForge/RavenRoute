using System;
using HarmonyLib;
using ValheimModShared;

namespace RavenRoute.Input
{
    /// <summary>
    /// Cancels Valheim's map ping (both mouse middle-click and gamepad ping) when the player
    /// uses RavenRoute's AddWaypoint modifier chord in Large Map mode.
    /// Unmodified pings continue working normally.
    /// </summary>
    internal static class MapPingSuppressionPatch
    {
        private static LargeMapInputController? _inputController;
        private static DiagnosticLogger? _logger;
        private static Func<bool>? _isModEnabled;
        private static float _lastSuppressedLogTime = -10f;

        public static void Bind(
            LargeMapInputController inputController,
            DiagnosticLogger logger,
            Func<bool> isModEnabled)
        {
            _inputController = inputController;
            _logger = logger;
            _isModEnabled = isModEnabled;
        }

        public static void Unbind()
        {
            _inputController = null;
            _logger = null;
            _isModEnabled = null;
        }

        [HarmonyPatch(typeof(Chat), nameof(Chat.SendPing))]
        private static class ChatSendPingPatch
        {
            private static bool Prefix()
            {
                if (_inputController == null || _isModEnabled == null || !_isModEnabled())
                {
                    return true;
                }

                if (_inputController.ShouldSuppressMapPing())
                {
                    if (UnityEngine.Time.unscaledTime - _lastSuppressedLogTime >= 1.0f)
                    {
                        _lastSuppressedLogTime = UnityEngine.Time.unscaledTime;
                        _logger?.Debug("[MapInput] Suppressed vanilla map ping (AddWaypoint chord active).");
                    }
                    return false;
                }

                return true;
            }
        }
    }
}
