using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using ValheimModShared;

namespace RavenRoute.Navigation
{
    /// <summary>
    /// Reads and writes RavenRoute queues to BepInEx/config/RavenRoute/ as pretty-printed JSON.
    /// Never modifies Valheim world saves or character .fch files.
    /// </summary>
    public sealed class RouteStorage
    {
        private readonly string _storageDirectory;
        private readonly ConfigEntry<bool> _savePerCharacter;
        private readonly DiagnosticLogger _logger;

        public RouteStorage(
            string modFolderName,
            ConfigEntry<bool> savePerCharacter,
            DiagnosticLogger logger)
        {
            _storageDirectory = Path.Combine(Paths.ConfigPath, modFolderName);
            _savePerCharacter = savePerCharacter;
            _logger = logger;
        }

        /// <summary>
        /// Resolves the target JSON path:
        ///   SaveRoutePerCharacter = true  -> &lt;WorldUID&gt;_&lt;SanitizedCharacterName&gt;.json
        ///   SaveRoutePerCharacter = false -> &lt;WorldUID&gt;.json
        /// </summary>
        public string ResolveRouteFilePath(long worldUid, string characterName)
        {
            string worldPart = worldUid.ToString(CultureInfo.InvariantCulture);

            if (_savePerCharacter.Value)
            {
                string safeChar = FileConfigIO.SanitizeFileName(characterName, fallback: "character");
                return Path.Combine(_storageDirectory, $"{worldPart}_{safeChar}.json");
            }

            return Path.Combine(_storageDirectory, $"{worldPart}.json");
        }

        /// <summary>
        /// Loads waypoints for the active world/character session.
        /// Returns an empty list if no route file exists yet or if parsing fails.
        /// </summary>
        public List<Waypoint> Load(long worldUid, string characterName, out string filePath)
        {
            filePath = ResolveRouteFilePath(worldUid, characterName);

            if (!File.Exists(filePath))
            {
                _logger.Debug($"No existing route file at '{filePath}'. Starting with an empty queue.");
                return new List<Waypoint>();
            }

            if (!FileConfigIO.TryReadAllText(filePath, out string json, out string? readError))
            {
                _logger.Warn($"Failed reading route file '{filePath}': {readError}");
                return new List<Waypoint>();
            }

            try
            {
                object? parsed = FileConfigIO.ParseJson(json);
                RouteDocument doc = RouteDocument.FromJsonObject(parsed, worldUid, characterName);
                _logger.Info($"Loaded {doc.Waypoints.Count} waypoint(s) from '{Path.GetFileName(filePath)}'.");
                return doc.Waypoints;
            }
            catch (Exception ex)
            {
                _logger.Error($"Malformed JSON in route file '{filePath}'. Starting with an empty queue.", ex);
                return new List<Waypoint>();
            }
        }

        /// <summary>
        /// Atomically saves the current waypoint queue to disk.
        /// </summary>
        public bool Save(long worldUid, string characterName, IReadOnlyList<Waypoint> waypoints)
        {
            string filePath = ResolveRouteFilePath(worldUid, characterName);
            var doc = new RouteDocument
            {
                WorldUid = worldUid,
                CharacterName = characterName,
                Waypoints = new List<Waypoint>(waypoints)
            };

            string json = FileConfigIO.ToPrettyJson(doc.ToJsonObject());
            if (!FileConfigIO.TryWriteAllTextAtomic(filePath, json, out string? writeError))
            {
                _logger.Error($"Failed writing route file '{filePath}': {writeError}");
                return false;
            }

            _logger.Debug($"Saved {waypoints.Count} waypoint(s) to '{Path.GetFileName(filePath)}'.");
            return true;
        }
    }
}
