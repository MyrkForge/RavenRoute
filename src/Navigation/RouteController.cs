using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using ValheimModShared;

namespace RavenRoute.Navigation
{
    /// <summary>
    /// Core navigation state machine for RavenRoute.
    /// Manages the FIFO waypoint queue, world/character session lifecycle,
    /// horizontal (X, Z) arrival auto-advance, and grave priority / death pin cleanup.
    /// </summary>
    public sealed class RouteController : IDisposable
    {
        private const float GraveMatchRadius = 18.0f;

        private readonly RouteStorage _storage;
        private readonly DiagnosticLogger _logger;
        private readonly ConfigEntry<bool> _savePerCharacter;
        private readonly ConfigEntry<float> _arrivalRadius;
        private readonly ConfigEntry<bool> _autoGravePriority;
        private readonly ConfigEntry<bool> _removeDeathPinOnRetrieval;
        private readonly ConfigEntry<bool> _removeDeathPinOnEmptyDeath;
        private readonly ConfigEntry<int> _maxWaypoints;

        private readonly List<Waypoint> _queue = new List<Waypoint>();

        // Cached reflection handle for private Minimap.m_pins field.
        private bool _minimapPinsProbed;
        private FieldInfo? _minimapPinsField;

        private bool _sessionLoaded;
        private long _activeWorldUid;
        private string _activeCharacterName = string.Empty;
        private bool _disposed;

        /// <summary>
        /// Fired whenever waypoints are loaded, added, reordered, popped, or cleared.
        /// Segment 3 HUD and Large Map panel will subscribe to this event.
        /// </summary>
        public event Action? RouteChanged;

        /// <summary>
        /// Fired when the player enters ArrivalRadius of index 0 and the stop is popped.
        /// </summary>
        public event Action<Waypoint>? WaypointArrived;

        public IReadOnlyList<Waypoint> Queue => _queue;
        public int Count => _queue.Count;
        public Waypoint? ActiveTarget => _queue.Count > 0 ? _queue[0] : null;
        public bool IsSessionLoaded => _sessionLoaded;

        public RouteController(
            RouteStorage storage,
            DiagnosticLogger logger,
            ConfigEntry<bool> savePerCharacter,
            ConfigEntry<float> arrivalRadius,
            ConfigEntry<bool> autoGravePriority,
            ConfigEntry<bool> removeDeathPinOnRetrieval,
            ConfigEntry<bool> removeDeathPinOnEmptyDeath,
            ConfigEntry<int> maxWaypoints)
        {
            _storage = storage;
            _logger = logger;
            _savePerCharacter = savePerCharacter;
            _arrivalRadius = arrivalRadius;
            _autoGravePriority = autoGravePriority;
            _removeDeathPinOnRetrieval = removeDeathPinOnRetrieval;
            _removeDeathPinOnEmptyDeath = removeDeathPinOnEmptyDeath;
            _maxWaypoints = maxWaypoints;

            _savePerCharacter.SettingChanged += OnStorageScopeChanged;
        }

        /// <summary>
        /// Called once per frame from Plugin.Update() while the mod is enabled.
        /// Handles world join/leave transitions and horizontal arrival checks.
        /// </summary>
        public void Tick()
        {
            Player? localPlayer = Player.m_localPlayer;
            ZNet? znet = ZNet.instance;

            if (localPlayer == null || znet == null)
            {
                if (_sessionLoaded)
                {
                    UnloadSession();
                }

                return;
            }

            long worldUid = znet.GetWorldUID();
            if (worldUid == 0)
            {
                return;
            }

            string characterName = ResolveCharacterName(localPlayer);
            if (!_sessionLoaded || worldUid != _activeWorldUid ||
                !string.Equals(characterName, _activeCharacterName, StringComparison.Ordinal))
            {
                LoadSession(worldUid, characterName);
            }

            // Never auto-advance while dead (prevents immediately popping a newly added grave stop).
            if (_queue.Count == 0 || localPlayer.IsDead())
            {
                return;
            }

            CheckArrival(localPlayer.transform.position);
        }

        /// <summary>
        /// Invoked when the local player dies without a tombstone spawning.
        /// Removes the vanilla death pin near deathPos if RemoveDeathPinOnEmptyDeath is enabled.
        /// </summary>
        public void HandleDeathWithoutTombstone(Vector3 deathPos)
        {
            if (!_removeDeathPinOnEmptyDeath.Value)
            {
                _logger.Debug("[Route] Player died without tombstone, but RemoveDeathPinOnEmptyDeath is disabled.");
                return;
            }

            TryRemoveNearestDeathPin(deathPos);
        }

        /// <summary>
        /// Replaces the entire queue with a single active target.
        /// </summary>
        public void SetTarget(Vector3 worldPos, string? name = null)
        {
            var wp = new Waypoint(worldPos.x, worldPos.z, name, isGrave: false);
            _queue.Clear();
            _queue.Add(wp);

            _logger.Info($"[Route] SetTarget -> {wp} (Queue size: {_queue.Count})");
            PersistAndNotify();
        }

        /// <summary>
        /// Appends a new non-grave destination to the end of the FIFO queue up to MaxWaypoints (capped at 10).
        /// Grave waypoints and manual JSON file edits can exceed this limit.
        /// </summary>
        public void AppendStop(Vector3 worldPos, string? name = null)
        {
            int cap = _maxWaypoints != null ? Mathf.Clamp(_maxWaypoints.Value, 1, 10) : 10;
            int userWaypointCount = CountUserWaypoints();
            if (userWaypointCount >= cap)
            {
                _logger.Info($"[Route] Max user waypoints ({cap}) reached; ignoring new stop at ({worldPos.x:F1}, {worldPos.z:F1}).");
                return;
            }

            var wp = new Waypoint(worldPos.x, worldPos.z, name, isGrave: false);
            _queue.Add(wp);

            _logger.Info($"[Route] AppendStop #{_queue.Count - 1} -> {wp} (Queue size: {_queue.Count}, user stops: {userWaypointCount + 1}/{cap})");
            PersistAndNotify();
        }

        private int CountUserWaypoints()
        {
            int count = 0;
            for (int i = 0; i < _queue.Count; i++)
            {
                if (!_queue[i].IsGrave)
                {
                    count++;
                }
            }
            return count;
        }

        /// <summary>
        /// Removes the stop at the given zero-based index.
        /// </summary>
        public bool RemoveAt(int index)
        {
            if (index < 0 || index >= _queue.Count)
            {
                return false;
            }

            Waypoint removed = _queue[index];
            _queue.RemoveAt(index);

            _logger.Info($"[Route] Removed stop #{index} -> {removed} (Remaining: {_queue.Count})");
            PersistAndNotify();
            return true;
        }

        /// <summary>
        /// Moves the stop at the given index to index 0 (making it the immediate active target).
        /// </summary>
        public bool JumpTo(int index)
        {
            if (index <= 0 || index >= _queue.Count)
            {
                return false;
            }

            Waypoint chosen = _queue[index];
            _queue.RemoveAt(index);
            _queue.Insert(0, chosen);

            _logger.Info($"[Route] JumpTo -> {chosen} is now active target #0.");
            PersistAndNotify();
            return true;
        }

        /// <summary>
        /// Swaps a stop one slot earlier in the queue.
        /// </summary>
        public bool MoveUp(int index)
        {
            if (index <= 0 || index >= _queue.Count)
            {
                return false;
            }

            (_queue[index - 1], _queue[index]) = (_queue[index], _queue[index - 1]);
            _logger.Debug($"[Route] Moved stop #{index} up to #{index - 1}.");
            PersistAndNotify();
            return true;
        }

        /// <summary>
        /// Swaps a stop one slot later in the queue.
        /// </summary>
        public bool MoveDown(int index)
        {
            if (index < 0 || index >= _queue.Count - 1)
            {
                return false;
            }

            (_queue[index + 1], _queue[index]) = (_queue[index], _queue[index + 1]);
            _logger.Debug($"[Route] Moved stop #{index} down to #{index + 1}.");
            PersistAndNotify();
            return true;
        }

        /// <summary>
        /// Clears every stop from the queue.
        /// </summary>
        public void Clear()
        {
            if (_queue.Count == 0)
            {
                return;
            }

            int previousCount = _queue.Count;
            _queue.Clear();

            _logger.Info($"[Route] Cleared queue ({previousCount} stop(s) removed).");
            PersistAndNotify();
        }

        /// <summary>
        /// Invoked from Harmony patch on Player.OnDeath for the local player.
        /// Inserts the tombstone coordinate at index 0 ahead of all existing stops.
        /// </summary>
        public void HandleLocalPlayerDeath(Vector3 deathPos)
        {
            if (!_autoGravePriority.Value)
            {
                _logger.Debug("[Route] Local player died, but AutoGravePriority is disabled.");
                return;
            }

            var grave = new Waypoint(deathPos.x, deathPos.z, name: "Grave", isGrave: true);
            _queue.Insert(0, grave);

            _logger.Info($"[Route] AutoGravePriority inserted {grave} at index 0 (Queue size: {_queue.Count}).");
            PersistAndNotify();
        }

        /// <summary>
        /// Invoked from Harmony patch on TombStone.OnTakeAllSuccess when the local player loots their grave.
        /// Removes any matching grave waypoint still in the queue and optionally clears Valheim's skull pin.
        /// </summary>
        public void HandleOwnTombstoneRetrieved(Vector3 tombstonePos)
        {
            bool queueModified = false;

            // Remove the closest matching grave waypoint if it wasn't already auto-popped on approach.
            int matchIndex = -1;
            float bestDist = GraveMatchRadius;
            for (int i = 0; i < _queue.Count; i++)
            {
                if (!_queue[i].IsGrave)
                {
                    continue;
                }

                float dist = _queue[i].HorizontalDistanceTo(tombstonePos);
                if (dist <= bestDist)
                {
                    bestDist = dist;
                    matchIndex = i;
                }
            }

            if (matchIndex >= 0)
            {
                Waypoint removed = _queue[matchIndex];
                _queue.RemoveAt(matchIndex);
                queueModified = true;
                _logger.Info($"[Route] Grave retrieved -> cleared {removed} (Remaining: {_queue.Count}).");
            }

            if (queueModified)
            {
                PersistAndNotify();
            }

            if (_removeDeathPinOnRetrieval.Value)
            {
                TryRemoveNearestDeathPin(tombstonePos);
            }
        }

        private void CheckArrival(Vector3 playerPos)
        {
            Waypoint active = _queue[0];
            float distance = active.HorizontalDistanceTo(playerPos);
            float threshold = Mathf.Max(1.0f, _arrivalRadius.Value);

            if (distance > threshold)
            {
                return;
            }

            _queue.RemoveAt(0);

            string nextSummary = _queue.Count > 0 ? $"Next -> {_queue[0]}" : "Queue complete.";
            _logger.Info($"[Route] Arrived at {active} (dist={distance:F1}m <= {threshold:F1}m). {nextSummary}");

            PersistAndNotify();
            WaypointArrived?.Invoke(active);
        }

        private void LoadSession(long worldUid, string characterName)
        {
            _activeWorldUid = worldUid;
            _activeCharacterName = characterName;
            _sessionLoaded = true;

            _queue.Clear();
            List<Waypoint> loaded = _storage.Load(worldUid, characterName, out string filePath);
            _queue.AddRange(loaded);

            _logger.Debug($"[Route] Session active | WorldUID={worldUid} | Character='{characterName}' | File='{filePath}'");
            LogQueueSnapshot();
            RouteChanged?.Invoke();
        }

        private void UnloadSession()
        {
            _logger.Debug($"[Route] Session unloaded (WorldUID={_activeWorldUid}, Character='{_activeCharacterName}').");
            _sessionLoaded = false;
            _activeWorldUid = 0;
            _activeCharacterName = string.Empty;
            _queue.Clear();
            RouteChanged?.Invoke();
        }

        private void OnStorageScopeChanged(object? sender, EventArgs e)
        {
            if (_sessionLoaded)
            {
                _logger.Info($"[Route] SaveRoutePerCharacter changed to {_savePerCharacter.Value}. Reloading route file...");
                LoadSession(_activeWorldUid, _activeCharacterName);
            }
        }

        private void PersistAndNotify()
        {
            if (_sessionLoaded)
            {
                _storage.Save(_activeWorldUid, _activeCharacterName, _queue);
            }

            LogQueueSnapshot();
            RouteChanged?.Invoke();
        }

        private void LogQueueSnapshot()
        {
            if (!_logger.IsDebugEnabled)
            {
                return;
            }

            if (_queue.Count == 0)
            {
                _logger.Debug("[Route] Queue snapshot: <empty>");
                return;
            }

            var parts = new string[_queue.Count];
            for (int i = 0; i < _queue.Count; i++)
            {
                parts[i] = $"[{i}] {_queue[i]}";
            }

            _logger.Debug($"[Route] Queue snapshot ({_queue.Count}): {string.Join(" -> ", parts)}");
        }

        private void TryRemoveNearestDeathPin(Vector3 tombstonePos)
        {
            Minimap? minimap = Minimap.instance;
            if (minimap == null)
            {
                return;
            }

            if (!_minimapPinsProbed)
            {
                _minimapPinsProbed = true;
                _minimapPinsField = AccessTools.Field(typeof(Minimap), "m_pins");
                _logger.Debug($"Minimap pins reflection probe | m_pins={(_minimapPinsField != null ? "FOUND" : "MISSING")}");
            }

            if (_minimapPinsField == null)
            {
                return;
            }

            if (_minimapPinsField.GetValue(minimap) is not List<Minimap.PinData> pins)
            {
                return;
            }

            Minimap.PinData? nearestDeathPin = null;
            float bestDistSq = GraveMatchRadius * GraveMatchRadius;

            for (int i = 0; i < pins.Count; i++)
            {
                Minimap.PinData pin = pins[i];
                if (pin.m_type != Minimap.PinType.Death)
                {
                    continue;
                }

                float dx = pin.m_pos.x - tombstonePos.x;
                float dz = pin.m_pos.z - tombstonePos.z;
                float distSq = dx * dx + dz * dz;
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    nearestDeathPin = pin;
                }
            }

            if (nearestDeathPin != null)
            {
                minimap.RemovePin(nearestDeathPin);
                _logger.Info($"[Route] Removed vanilla death pin at ({nearestDeathPin.m_pos.x:F1}, {nearestDeathPin.m_pos.z:F1}).");
            }
            else
            {
                _logger.Debug("[Route] No matching vanilla death pin found near retrieved tombstone.");
            }
        }

        private static string ResolveCharacterName(Player localPlayer)
        {
            string name = localPlayer.GetPlayerName();
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }

            string? profileName = Game.instance?.GetPlayerProfile()?.GetName();
            return profileName != null && !string.IsNullOrWhiteSpace(profileName) ? profileName : "Viking";
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _savePerCharacter.SettingChanged -= OnStorageScopeChanged;
            _disposed = true;
        }
    }
}
