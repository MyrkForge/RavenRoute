using System;
using System.Reflection;
using HarmonyLib;
using ValheimModShared;

namespace RavenRoute.Navigation
{
    /// <summary>
    /// Harmony patches that feed local player tombstone creation, empty-death pin cleanup,
    /// and tombstone retrieval events into RouteController.
    /// </summary>
    internal static class GravePatches
    {
        private static RouteController? _routeController;
        private static DiagnosticLogger? _logger;
        private static Func<bool>? _isModEnabled;

        private static bool _tombstoneProbed;
        private static MethodInfo? _tombstoneIsOwnerMethod;
        private static bool _tombstoneSpawnedDuringDeath;

        public static void Bind(RouteController routeController, DiagnosticLogger logger, Func<bool> isModEnabled)
        {
            _routeController = routeController;
            _logger = logger;
            _isModEnabled = isModEnabled;
        }

        public static void Unbind()
        {
            _routeController = null;
            _logger = null;
            _isModEnabled = null;
            _tombstoneSpawnedDuringDeath = false;
        }

        [HarmonyPatch(typeof(Player), "OnDeath")]
        private static class PlayerOnDeathPatch
        {
            private static void Prefix(Player __instance, out bool __state)
            {
                __state = false;
                if (_routeController == null || _isModEnabled == null || !_isModEnabled())
                {
                    return;
                }

                if (__instance != null && __instance == Player.m_localPlayer)
                {
                    _tombstoneSpawnedDuringDeath = false;
                    __state = true;
                }
            }

            private static void Postfix(Player __instance, bool __state)
            {
                if (!__state || _routeController == null || __instance == null)
                {
                    return;
                }

                // If OnDeath finished without TombStone.Setup firing for the local player,
                // no tombstone spawned (empty inventory or Keep Inventory world modifier).
                if (!_tombstoneSpawnedDuringDeath)
                {
                    _logger?.Debug("[GravePatches] Local player died without spawning a tombstone.");
                    _routeController.HandleDeathWithoutTombstone(__instance.transform.position);
                }

                _tombstoneSpawnedDuringDeath = false;
            }
        }

        [HarmonyPatch(typeof(TombStone), nameof(TombStone.Setup))]
        private static class TombStoneSetupPatch
        {
            private static void Postfix(TombStone __instance)
            {
                if (_routeController == null || _isModEnabled == null || !_isModEnabled() || __instance == null)
                {
                    return;
                }

                // Setup() writes the owner UID into the tombstone's ZDO before this Postfix runs,
                // so IsOwner() accurately filters to the local player's own tombstone in multiplayer.
                if (!IsLocalPlayersTombstone(__instance, fallbackWhenMissing: false))
                {
                    return;
                }

                _tombstoneSpawnedDuringDeath = true;
                _routeController.HandleLocalPlayerDeath(__instance.transform.position);
            }
        }

        [HarmonyPatch(typeof(TombStone), "OnTakeAllSuccess")]
        private static class TombStoneOnTakeAllSuccessPatch
        {
            private static void Postfix(TombStone __instance)
            {
                if (_routeController == null || _isModEnabled == null || !_isModEnabled() || __instance == null)
                {
                    return;
                }

                if (!IsLocalPlayersTombstone(__instance, fallbackWhenMissing: true))
                {
                    return;
                }

                _routeController.HandleOwnTombstoneRetrieved(__instance.transform.position);
            }
        }

        private static bool IsLocalPlayersTombstone(TombStone tombStone, bool fallbackWhenMissing)
        {
            if (!_tombstoneProbed)
            {
                _tombstoneProbed = true;
                _tombstoneIsOwnerMethod = AccessTools.Method(typeof(TombStone), "IsOwner", Type.EmptyTypes);
                _logger?.Debug($"TombStone reflection probe | IsOwner={(_tombstoneIsOwnerMethod != null ? "FOUND" : "MISSING")}");
            }

            if (_tombstoneIsOwnerMethod != null)
            {
                try
                {
                    object? result = _tombstoneIsOwnerMethod.Invoke(tombStone, null);
                    if (result is bool isOwner)
                    {
                        return isOwner;
                    }
                }
                catch (Exception ex)
                {
                    _logger?.Warn($"TombStone.IsOwner() invocation failed: {ex.Message}");
                }
            }

            return fallbackWhenMissing;
        }
    }
}
