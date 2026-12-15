using System;
using System.Collections.Generic;
using RavenRoute.Navigation;
using UnityEngine;
using ValheimModShared;

namespace RavenRoute.UI
{
    /// <summary>
    /// Maintains custom raven-head map pins on Valheim's Minimap for every queued Waypoint
    /// using the shared InPlacePinManager keyed by stable Waypoint.Id.
    /// Decodes a 30x15 Unicode Braille silhouette (60x60 dots) into centered 64x64 sprites
    /// (Gold = active #1, White = queued, Coral-Red = grave) with Save=false and Animate=false.
    /// </summary>
    public sealed class RavenMapPinManager : IDisposable
    {
        private static RavenMapPinManager? _activeInstance;

        private static readonly string[] BrailleSilhouette =
        {
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⠿⠿⠿⠿⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⡿⠋⠀⠀⢠⣴⡄⠈⠻⢿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⠛⠁⠀⠈⠀⠀⠀⠀⠀⠉⠁⠀⠀⣀⣀⣀⣉⣻⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⠁⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⢀⣶⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⡇⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⢸⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⢠⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⣼⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⠀⣼⣿⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⡇⠀⠀⠀⠀⠀⠀⠀⠀⢠⣾⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⣷⠀⠀⠀⠀⠀⠀⣠⣄⠘⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⠃⠀⠀⠀⠀⠀⠀⠹⠛⣀⡉⠙⢿⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⡏⠀⠀⠀⠀⠀⠀⠀⠀⢿⣿⣿⣿⣮⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⠀⠀⠀⠀⠀⠀⠀⠀⠀⠸⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣇⡀⠀⠀⠀⠀⠀⠀⠀⠀⠀⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿",
            "⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣶⣶⣦⣤⣴⣶⣶⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿⣿"
        };

        private readonly RouteController _routeController;
        private readonly DiagnosticLogger _logger;
        private readonly InPlacePinManager<string> _pinManager;
        private readonly HashSet<string> _activeKeys = new HashSet<string>(StringComparer.Ordinal);

        private Minimap? _lastMinimap;
        private Texture2D? _activeTex;
        private Texture2D? _queuedTex;
        private Texture2D? _graveTex;
        private Sprite? _activeSprite;
        private Sprite? _queuedSprite;
        private Sprite? _graveSprite;

        private bool _dirty = true;
        private bool _disposed;

        public RavenMapPinManager(RouteController routeController, DiagnosticLogger logger)
        {
            _routeController = routeController;
            _logger = logger;
            _pinManager = new InPlacePinManager<string>(
                comparer: StringComparer.Ordinal,
                positionEpsilon: 0.05f,
                onPinsMutated: MapFocusInputPatch.RefreshMinimapPins);

            _activeInstance = this;
            _routeController.RouteChanged += OnRouteChanged;
        }

        public static bool IsManagedPin(Minimap.PinData pin)
        {
            return _activeInstance != null && _activeInstance._pinManager.OwnsPin(pin);
        }

        public void Tick()
        {
            if (_disposed)
            {
                return;
            }

            Minimap? minimap = Minimap.instance;
            if (minimap == null)
            {
                _lastMinimap = null;
                return;
            }

            if (!ReferenceEquals(minimap, _lastMinimap))
            {
                _lastMinimap = minimap;
                _dirty = true;
            }

            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            SyncPins();
        }

        public void ClearAllPins()
        {
            if (_pinManager.Clear())
            {
                _dirty = true;
            }
        }

        private void SyncPins()
        {
            EnsureRavenSprites();

            if (_activeSprite == null || _queuedSprite == null || _graveSprite == null)
            {
                return;
            }

            IReadOnlyList<Waypoint> queue = _routeController.Queue;
            _activeKeys.Clear();
            for (int i = 0; i < queue.Count; i++)
            {
                _activeKeys.Add(queue[i].Id);
            }

            // 1. Remove only pins whose waypoints are no longer in the queue.
            bool mutated = _pinManager.RetainOnly(_activeKeys, notify: false);

            // 2. Add new pins or update existing pins in place (position, label, active/queued/grave icon).
            for (int i = 0; i < queue.Count; i++)
            {
                Waypoint wp = queue[i];
                var spec = new PinSpec
                {
                    WorldPos = new Vector3(wp.X, 0f, wp.Z),
                    Name = $"{i + 1}. {wp.DisplayName}",
                    PinType = Minimap.PinType.Icon3,
                    Icon = wp.IsGrave
                        ? _graveSprite
                        : (i == 0 ? _activeSprite : _queuedSprite),
                    Animate = false,
                    IsChecked = false,
                    Save = false
                };

                mutated |= _pinManager.Upsert(wp.Id, spec, notify: false);
            }

            if (mutated)
            {
                _pinManager.NotifyMutated();
                _logger.Debug($"[MapPins] Synced {_pinManager.Count} raven map pin(s) in place.");
            }
        }

        private void EnsureRavenSprites()
        {
            if (_activeSprite != null)
            {
                return;
            }

            var outline = new Color32(18, 15, 13, 255);

            (_activeTex, _activeSprite) = CreateBrailleRavenSprite(
                fill: new Color32(247, 208, 96, 255),   // Viking gold (active target #1)
                outline: outline);

            (_queuedTex, _queuedSprite) = CreateBrailleRavenSprite(
                fill: new Color32(245, 242, 235, 255),  // Crisp white (queued stops)
                outline: outline);

            (_graveTex, _graveSprite) = CreateBrailleRavenSprite(
                fill: new Color32(255, 107, 87, 255),   // Coral-red (grave stops)
                outline: outline);
        }

        private static (Texture2D Tex, Sprite Sprite) CreateBrailleRavenSprite(Color32 fill, Color32 outline)
        {
            int charRows = BrailleSilhouette.Length;
            int charCols = 0;
            for (int r = 0; r < charRows; r++)
            {
                if (BrailleSilhouette[r].Length > charCols)
                {
                    charCols = BrailleSilhouette[r].Length;
                }
            }

            int srcW = charCols * 2;
            int srcH = charRows * 4;
            var dotSet = new bool[srcW * srcH];

            // 1. Decode each Braille cell (2x4 dots) into top-down coordinates.
            for (int r = 0; r < charRows; r++)
            {
                string line = BrailleSilhouette[r];
                for (int c = 0; c < charCols; c++)
                {
                    int bits = 0xFF;
                    if (c < line.Length)
                    {
                        char ch = line[c];
                        if (ch >= '\u2800' && ch <= '\u28FF')
                        {
                            bits = ch - '\u2800';
                        }
                    }

                    int bx = c * 2;
                    int by = r * 4;

                    dotSet[(by + 0) * srcW + (bx + 0)] = (bits & 0x01) != 0;
                    dotSet[(by + 1) * srcW + (bx + 0)] = (bits & 0x02) != 0;
                    dotSet[(by + 2) * srcW + (bx + 0)] = (bits & 0x04) != 0;
                    dotSet[(by + 3) * srcW + (bx + 0)] = (bits & 0x40) != 0;

                    dotSet[(by + 0) * srcW + (bx + 1)] = (bits & 0x08) != 0;
                    dotSet[(by + 1) * srcW + (bx + 1)] = (bits & 0x10) != 0;
                    dotSet[(by + 2) * srcW + (bx + 1)] = (bits & 0x20) != 0;
                    dotSet[(by + 3) * srcW + (bx + 1)] = (bits & 0x80) != 0;
                }
            }

            // 2. Flood-fill exterior set dots from the outer border to separate background from enclosed cutouts (eye/feathers).
            var isBackground = new bool[srcW * srcH];
            var queue = new int[srcW * srcH];
            int head = 0;
            int tail = 0;

            void TrySeed(int x, int y)
            {
                int idx = y * srcW + x;
                if (dotSet[idx] && !isBackground[idx])
                {
                    isBackground[idx] = true;
                    queue[tail++] = idx;
                }
            }

            for (int x = 0; x < srcW; x++)
            {
                TrySeed(x, 0);
                TrySeed(x, srcH - 1);
            }
            for (int y = 0; y < srcH; y++)
            {
                TrySeed(0, y);
                TrySeed(srcW - 1, y);
            }

            while (head < tail)
            {
                int idx = queue[head++];
                int x = idx % srcW;
                int y = idx / srcW;

                if (x > 0) TrySeed(x - 1, y);
                if (x < srcW - 1) TrySeed(x + 1, y);
                if (y > 0) TrySeed(x, y - 1);
                if (y < srcH - 1) TrySeed(x, y + 1);
            }

            // 3. Measure tight bounds of the foreground silhouette so it centers cleanly in 64x64.
            int minX = srcW;
            int minY = srcH;
            int maxX = -1;
            int maxY = -1;

            for (int y = 0; y < srcH; y++)
            {
                for (int x = 0; x < srcW; x++)
                {
                    if (!isBackground[y * srcW + x])
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            const int texSize = 64;
            int cropW = maxX >= minX ? (maxX - minX + 1) : 1;
            int cropH = maxY >= minY ? (maxY - minY + 1) : 1;
            int offsetX = (texSize - cropW) / 2 - minX;
            int offsetY = (texSize - cropH) / 2 - minY;

            // 0 = transparent, 1 = silhouette fill, 2 = dark outline / enclosed detail
            var kind = new byte[texSize * texSize];

            for (int sy = minY; sy <= maxY; sy++)
            {
                int dy = sy + offsetY;
                if (dy < 0 || dy >= texSize) continue;

                for (int sx = minX; sx <= maxX; sx++)
                {
                    int dx = sx + offsetX;
                    if (dx < 0 || dx >= texSize) continue;

                    int srcIdx = sy * srcW + sx;
                    if (isBackground[srcIdx]) continue;

                    kind[dy * texSize + dx] = dotSet[srcIdx] ? (byte)2 : (byte)1;
                }
            }

            // 4. Add a 2px circular dark outline outside the silhouette for crisp contrast over every biome.
            for (int y = 0; y < texSize; y++)
            {
                for (int x = 0; x < texSize; x++)
                {
                    int idx = y * texSize + x;
                    if (kind[idx] != 0) continue;

                    bool nearFill = false;
                    for (int oy = -2; oy <= 2 && !nearFill; oy++)
                    {
                        int ny = y + oy;
                        if (ny < 0 || ny >= texSize) continue;

                        for (int ox = -2; ox <= 2; ox++)
                        {
                            if (ox * ox + oy * oy > 4) continue;
                            int nx = x + ox;
                            if (nx < 0 || nx >= texSize) continue;

                            if (kind[ny * texSize + nx] == 1)
                            {
                                nearFill = true;
                                break;
                            }
                        }
                    }

                    if (nearFill)
                    {
                        kind[idx] = 2;
                    }
                }
            }

            // 5. Write pixels with Y flipped for Unity's bottom-up Texture2D layout.
            var tex = new Texture2D(texSize, texSize, TextureFormat.RGBA32, mipChain: false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color32[texSize * texSize];
            var clear = new Color32(0, 0, 0, 0);

            for (int y = 0; y < texSize; y++)
            {
                int unityY = (texSize - 1) - y;
                for (int x = 0; x < texSize; x++)
                {
                    byte k = kind[y * texSize + x];
                    pixels[unityY * texSize + x] = k == 1 ? fill : (k == 2 ? outline : clear);
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);

            Sprite sprite = Sprite.Create(
                tex,
                new Rect(0, 0, texSize, texSize),
                new Vector2(0.5f, 0.5f),
                pixelsPerUnit: texSize);

            return (tex, sprite);
        }

        private void OnRouteChanged()
        {
            _dirty = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _routeController.RouteChanged -= OnRouteChanged;
            _pinManager.Dispose();

            if (ReferenceEquals(_activeInstance, this))
            {
                _activeInstance = null;
            }

            DestroyAsset(ref _activeSprite);
            DestroyAsset(ref _queuedSprite);
            DestroyAsset(ref _graveSprite);
            DestroyAsset(ref _activeTex);
            DestroyAsset(ref _queuedTex);
            DestroyAsset(ref _graveTex);

            _disposed = true;
        }

        private static void DestroyAsset<T>(ref T? asset) where T : UnityEngine.Object
        {
            if (asset != null)
            {
                UnityEngine.Object.Destroy(asset);
                asset = null;
            }
        }
    }
}
