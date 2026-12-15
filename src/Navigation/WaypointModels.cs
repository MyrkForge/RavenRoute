using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace RavenRoute.Navigation
{
    /// <summary>
    /// Immutable-style 2D world coordinate waypoint stored in RavenRoute's FIFO queue.
    /// Valheim uses X (East-West) and Z (North-South) for horizontal navigation.
    /// </summary>
    public sealed class Waypoint
    {
        public string Id { get; }
        public string Name { get; set; }
        public float X { get; set; }
        public float Z { get; set; }
        public bool IsGrave { get; set; }

        public Waypoint(float x, float z, string? name = null, bool isGrave = false, string? id = null)
        {
            Id = string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id!.Trim();
            X = x;
            Z = z;
            Name = name?.Trim() ?? string.Empty;
            IsGrave = isGrave;
        }

        /// <summary>
        /// Returns the user/grave label if present, or a formatted coordinate fallback such as "(124, -482)".
        /// </summary>
        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Name))
                {
                    return Name;
                }

                return IsGrave
                ? $"Grave ({Mathf.RoundToInt(X)}, {Mathf.RoundToInt(Z)})"
                : $"({Mathf.RoundToInt(X)}, {Mathf.RoundToInt(Z)})";
            }
        }

        /// <summary>
        /// Horizontal (X, Z) distance in meters between a world position and this waypoint.
        /// Ignores vertical Y elevation so hills, towers, and ocean depth don't block arrival.
        /// </summary>
        public float HorizontalDistanceTo(Vector3 worldPos)
        {
            float dx = X - worldPos.x;
            float dz = Z - worldPos.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        public Dictionary<string, object?> ToJsonObject()
        {
            return new Dictionary<string, object?>
            {
                ["id"] = Id,
                ["name"] = Name,
                ["x"] = Math.Round(X, 2),
                ["z"] = Math.Round(Z, 2),
                ["isGrave"] = IsGrave
            };
        }

        public static bool TryFromJsonObject(object? raw, out Waypoint? waypoint)
        {
            waypoint = null;
            if (raw is not Dictionary<string, object?> dict)
            {
                return false;
            }

            if (!TryGetFloat(dict, "x", out float x) || !TryGetFloat(dict, "z", out float z))
            {
                return false;
            }

            string? id = dict.TryGetValue("id", out object? rawId) && rawId is string idStr ? idStr : null;
            string name = dict.TryGetValue("name", out object? rawName) && rawName is string s ? s : string.Empty;
            bool isGrave = dict.TryGetValue("isGrave", out object? rawGrave) && rawGrave is bool b && b;

            waypoint = new Waypoint(x, z, name, isGrave, id);
            return true;
        }

        private static bool TryGetFloat(Dictionary<string, object?> dict, string key, out float value)
        {
            value = 0f;
            if (!dict.TryGetValue(key, out object? raw) || raw == null)
            {
                return false;
            }

            if (raw is double d)
            {
                value = (float)d;
                return !float.IsNaN(value) && !float.IsInfinity(value);
            }

            if (raw is float f)
            {
                value = f;
                return !float.IsNaN(value) && !float.IsInfinity(value);
            }

            if (raw is int i)
            {
                value = i;
                return true;
            }

            if (raw is long l)
            {
                value = l;
                return true;
            }

            if (raw is string s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                value = parsed;
                return true;
            }

            return false;
        }

        public override string ToString()
        {
            return $"{DisplayName} @ ({X:F1}, {Z:F1}){(IsGrave ? " [GRAVE]" : string.Empty)}";
        }
    }

    /// <summary>
    /// Root JSON envelope persisted per world (or per world + character).
    /// Includes schema version and metadata to make manual inspection easy.
    /// </summary>
    public sealed class RouteDocument
    {
        public const int CurrentSchemaVersion = 1;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public long WorldUid { get; set; }
        public string CharacterName { get; set; } = string.Empty;
        public List<Waypoint> Waypoints { get; set; } = new List<Waypoint>();

        public Dictionary<string, object?> ToJsonObject()
        {
            var waypointList = new List<object?>(Waypoints.Count);
            for (int i = 0; i < Waypoints.Count; i++)
            {
                waypointList.Add(Waypoints[i].ToJsonObject());
            }

            return new Dictionary<string, object?>
            {
                ["schemaVersion"] = SchemaVersion,
                ["worldUid"] = WorldUid,
                ["characterName"] = CharacterName,
                ["waypoints"] = waypointList
            };
        }

        public static RouteDocument FromJsonObject(object? raw, long fallbackWorldUid, string fallbackCharacterName)
        {
            var doc = new RouteDocument
            {
                WorldUid = fallbackWorldUid,
                CharacterName = fallbackCharacterName
            };

            if (raw is not Dictionary<string, object?> dict)
            {
                return doc;
            }

            if (dict.TryGetValue("schemaVersion", out object? rawVer) && rawVer is double ver)
            {
                doc.SchemaVersion = (int)ver;
            }

            if (dict.TryGetValue("waypoints", out object? rawList) && rawList is List<object?> items)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (Waypoint.TryFromJsonObject(items[i], out Waypoint? wp) && wp != null)
                    {
                        doc.Waypoints.Add(wp);
                    }
                }
            }

            return doc;
        }
    }
}
