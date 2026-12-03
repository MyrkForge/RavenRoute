using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using RavenRoute.Navigation;
using UnityEngine;
using UnityEngine.UI;
using ValheimModShared;

namespace RavenRoute.UI
{
    /// <summary>
    /// Bundles all [Audio], [HUD.Layout], and [HUD.Colors] ConfigEntry references for RavenHudRenderer.
    /// </summary>
    public sealed class RavenHudConfig
    {
        // [Audio]
        public ConfigEntry<bool> PlayArrivalSound { get; set; } = null!;
        public ConfigEntry<float> ArrivalSoundVolume { get; set; } = null!;

        // [HUD.Layout]
        public ConfigEntry<bool> ShowHud { get; set; } = null!;
        public ConfigEntry<bool> ShowPointer { get; set; } = null!;
        public ConfigEntry<bool> ShowDistance { get; set; } = null!;
        public ConfigEntry<bool> ShowDestinationName { get; set; } = null!;
        public ConfigEntry<bool> ShowWaypointIcon { get; set; } = null!;
        public ConfigEntry<int> UpcomingStopsCount { get; set; } = null!;
        public ConfigEntry<float> HudPositionX { get; set; } = null!;
        public ConfigEntry<float> HudPositionY { get; set; } = null!;
        public ConfigEntry<float> HudScale { get; set; } = null!;
        public ConfigEntry<int> PointerSize { get; set; } = null!;
        public ConfigEntry<int> PrimaryFontSize { get; set; } = null!;
        public ConfigEntry<int> QueueFontSize { get; set; } = null!;
        public ConfigEntry<int> RowSpacing { get; set; } = null!;
        public ConfigEntry<int> ColumnSpacing { get; set; } = null!;

        // [HUD.Colors]
        public ConfigEntry<string> PointerFillColor { get; set; } = null!;
        public ConfigEntry<string> PointerOutlineColor { get; set; } = null!;
        public ConfigEntry<string> PrimaryTextColor { get; set; } = null!;
        public ConfigEntry<string> QueueTextColor { get; set; } = null!;
        public ConfigEntry<bool> ShowHudBackdrop { get; set; } = null!;
        public ConfigEntry<string> BackdropColor { get; set; } = null!;
    }

    /// <summary>
    /// Renders RavenRoute's gameplay-only in-world HUD:
    ///   1. Swept dual-layer raven-wingtip directional pointer rotated relative to GameCamera.
    ///   2. Parallel active destination row: [Optional Icon] [Distance] [Destination Name].
    ///   3. Up to 5 upcoming queued stops stacked cleanly below.
    ///   4. Optional translucent backdrop panel and subtle procedural arrival audio cue.
    /// </summary>
    public sealed class RavenHudRenderer : IDisposable
    {
        private const int MaxUpcomingRows = 5;
        private const int PointerTextureSize = 128;
        private const float RotationSmoothingSpeed = 14f;

        private static readonly Color DefaultWhite = Color.white;
        private static readonly Color DefaultGold = new Color(0.898f, 0.722f, 0.294f, 1f);
        private static readonly Color DefaultQueueText = new Color(1f, 1f, 1f, 0.8f);
        private static readonly Color DefaultBackdrop = new Color(0.078f, 0.067f, 0.055f, 0.7f);
        private static readonly Color GraveAccentColor = new Color(0.95f, 0.45f, 0.35f, 1f);

        private readonly RouteController _routeController;
        private readonly RavenHudConfig _cfg;
        private readonly DiagnosticLogger _logger;
        private readonly List<(ConfigEntryBase Entry, EventHandler Handler)> _watchedConfigs = new List<(ConfigEntryBase, EventHandler)>();

        // Root UI objects
        private Canvas? _canvas;
        private GameObject? _rootBlock;
        private RectTransform? _rootRect;
        private VerticalLayoutGroup? _rootLayout;
        private Image? _backdropImage;
        private Texture2D? _backdropTexture;
        private Sprite? _backdropSprite;

        // Pointer row
        private RawImage? _pointerImage;
        private LayoutElement? _pointerLayout;
        private Texture2D? _pointerTexture;

        // Active destination row
        private GameObject? _activeRowObj;
        private HorizontalLayoutGroup? _activeRowLayout;
        private RawImage? _waypointIconImage;
        private LayoutElement? _waypointIconLayout;
        private Texture2D? _waypointIconTexture;
        private Text? _activeDistanceText;
        private Text? _activeNameText;

        // Pre-allocated pool for upcoming stops (zero per-frame allocations)
        private readonly UpcomingRow[] _upcomingRows = new UpcomingRow[MaxUpcomingRows];

        // Arrival sound
        private AudioSource? _audioSource;
        private AudioClip? _arrivalClip;

        // Runtime animation & dirty tracking
        private float _currentArrowAngle;
        private bool _hasArrowAngle;
        private bool _styleDirty = true;
        private bool _pointerTextureDirty = true;
        private bool _routeDirty = true;
        private bool _lastVisibleState;
        private string _lastHideReason = string.Empty;
        private int _lastActiveDistMeters = int.MinValue;
        private string _lastActiveLabel = string.Empty;
        private bool _disposed;

        private sealed class UpcomingRow
        {
            public GameObject Root = null!;
            public HorizontalLayoutGroup Layout = null!;
            public Text DistanceText = null!;
            public Text NameText = null!;
            public int LastDistMeters = int.MinValue;
            public string LastLabel = string.Empty;
        }

        public RavenHudRenderer(
            RouteController routeController,
            RavenHudConfig config,
            DiagnosticLogger logger)
        {
            _routeController = routeController;
            _cfg = config;
            _logger = logger;

            _routeController.RouteChanged += OnRouteChanged;
            _routeController.WaypointArrived += OnWaypointArrived;

            SubscribeConfigListeners();
        }

        /// <summary>
        /// Called once per frame from Plugin.Update() when the mod is enabled.
        /// </summary>
        public void Tick()
        {
            if (!_cfg.ShowHud.Value)
            {
                SetHudVisible(false, "ShowHud=false");
                return;
            }

            Player? localPlayer = Player.m_localPlayer;
            Waypoint? activeTarget = _routeController.ActiveTarget;

            if (localPlayer == null || activeTarget == null)
            {
                SetHudVisible(false, localPlayer == null ? "NoLocalPlayer" : "EmptyQueue");
                _hasArrowAngle = false;
                return;
            }

            if (IsAnyMenuOrOverlayBlocking(localPlayer, out string blockReason))
            {
                SetHudVisible(false, blockReason);
                return;
            }

            EnsureUiBuilt();

            if (_pointerTextureDirty)
            {
                RebuildPointerTexture();
            }

            if (_styleDirty)
            {
                ApplyLayoutAndColors();
            }

            SetHudVisible(true, string.Empty);

            Vector3 playerPos = localPlayer.transform.position;
            UpdatePointerRotation(playerPos, activeTarget);
            UpdateRows(playerPos);
        }

        /// <summary>
        /// Hides the HUD immediately when the master Enabled toggle is turned off.
        /// </summary>
        public void ForceHide()
        {
            SetHudVisible(false, "ModDisabled");
        }

        private void EnsureUiBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            Font? uiFont = UiComponents.ResolveUiFont(out string fontName);
            _logger.Debug($"[HUD] Building overlay canvas | Font='{fontName}'");

            // Non-interactive overlay canvas so mouse clicks always pass through to the game.
            _canvas = UiComponents.CreateOverlayCanvas("RavenRoute_HudCanvas", sortingOrder: 50, interactive: false);

            _audioSource = _canvas.gameObject.AddComponent<AudioSource>();
            _audioSource.playOnAwake = false;
            _audioSource.spatialBlend = 0f;

            // Single-block container anchored by (HudPositionX, HudPositionY)
            _rootBlock = new GameObject("RavenRoute_HudBlock", typeof(RectTransform));
            _rootBlock.transform.SetParent(_canvas.transform, worldPositionStays: false);
            _rootRect = _rootBlock.GetComponent<RectTransform>();

            _backdropTexture = UiComponents.CreateRoundedRectTexture(32, 8);
            _backdropSprite = Sprite.Create(
                _backdropTexture,
                new Rect(0, 0, _backdropTexture.width, _backdropTexture.height),
                                            new Vector2(0.5f, 0.5f),
                                            pixelsPerUnit: 100f,
                                            extrude: 0,
                                            meshType: SpriteMeshType.FullRect,
                                            border: new Vector4(8f, 8f, 8f, 8f));

            _backdropImage = _rootBlock.AddComponent<Image>();
            _backdropImage.sprite = _backdropSprite;
            _backdropImage.type = Image.Type.Sliced;
            _backdropImage.raycastTarget = false;

            _rootLayout = _rootBlock.AddComponent<VerticalLayoutGroup>();
            _rootLayout.childAlignment = TextAnchor.UpperCenter;
            _rootLayout.childControlWidth = true;
            _rootLayout.childControlHeight = true;
            _rootLayout.childForceExpandWidth = false;
            _rootLayout.childForceExpandHeight = false;

            ContentSizeFitter rootFitter = _rootBlock.AddComponent<ContentSizeFitter>();
            rootFitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            rootFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // 1. Procedural Raven Wingtip Pointer
            var pointerGo = new GameObject("WingtipPointer", typeof(RectTransform));
            pointerGo.transform.SetParent(_rootBlock.transform, worldPositionStays: false);
            _pointerImage = pointerGo.AddComponent<RawImage>();
            _pointerImage.raycastTarget = false;
            _pointerLayout = pointerGo.AddComponent<LayoutElement>();

            // 2. Active Destination Row: [Optional Icon] [Distance] [Destination Name]
            _activeRowObj = new GameObject("ActiveDestinationRow", typeof(RectTransform));
            _activeRowObj.transform.SetParent(_rootBlock.transform, worldPositionStays: false);
            _activeRowLayout = _activeRowObj.AddComponent<HorizontalLayoutGroup>();
            _activeRowLayout.childAlignment = TextAnchor.MiddleCenter;
            _activeRowLayout.childControlWidth = true;
            _activeRowLayout.childControlHeight = true;
            _activeRowLayout.childForceExpandWidth = false;
            _activeRowLayout.childForceExpandHeight = false;

            var iconGo = new GameObject("WaypointIcon", typeof(RectTransform));
            iconGo.transform.SetParent(_activeRowObj.transform, worldPositionStays: false);
            _waypointIconTexture = CreateDiamondIconTexture(32);
            _waypointIconImage = iconGo.AddComponent<RawImage>();
            _waypointIconImage.texture = _waypointIconTexture;
            _waypointIconImage.raycastTarget = false;
            _waypointIconLayout = iconGo.AddComponent<LayoutElement>();

            _activeDistanceText = UiComponents.CreateShadowedText(
                _activeRowObj.transform,
                "ActiveDistance",
                uiFont,
                _cfg.PrimaryFontSize.Value,
                DefaultWhite,
                TextAnchor.MiddleRight,
                FontStyle.Bold);

            _activeNameText = UiComponents.CreateShadowedText(
                _activeRowObj.transform,
                "ActiveName",
                uiFont,
                _cfg.PrimaryFontSize.Value,
                DefaultWhite,
                TextAnchor.MiddleLeft,
                FontStyle.Normal);

            // 3. Upcoming Stops Pool (up to 5 stacked rows)
            for (int i = 0; i < MaxUpcomingRows; i++)
            {
                var rowGo = new GameObject($"UpcomingRow_{i}", typeof(RectTransform));
                rowGo.transform.SetParent(_rootBlock.transform, worldPositionStays: false);

                HorizontalLayoutGroup rowLayout = rowGo.AddComponent<HorizontalLayoutGroup>();
                rowLayout.childAlignment = TextAnchor.MiddleCenter;
                rowLayout.childControlWidth = true;
                rowLayout.childControlHeight = true;
                rowLayout.childForceExpandWidth = false;
                rowLayout.childForceExpandHeight = false;

                Text distText = UiComponents.CreateShadowedText(
                    rowGo.transform,
                    "Distance",
                    uiFont,
                    _cfg.QueueFontSize.Value,
                    DefaultQueueText,
                    TextAnchor.MiddleRight);

                Text nameText = UiComponents.CreateShadowedText(
                    rowGo.transform,
                    "Name",
                    uiFont,
                    _cfg.QueueFontSize.Value,
                    DefaultQueueText,
                    TextAnchor.MiddleLeft);

                rowGo.SetActive(false);

                _upcomingRows[i] = new UpcomingRow
                {
                    Root = rowGo,
                    Layout = rowLayout,
                    DistanceText = distText,
                    NameText = nameText
                };
            }

            _rootBlock.SetActive(false);
            _styleDirty = true;
            _pointerTextureDirty = true;
            _routeDirty = true;
        }

        private void ApplyLayoutAndColors()
        {
            _styleDirty = false;
            if (_rootRect == null || _rootLayout == null || _backdropImage == null)
            {
                return;
            }

            // Anchor & pivot share the same normalized coordinates so 0.0 and 1.0 stay cleanly onscreen.
            float posX = Mathf.Clamp01(_cfg.HudPositionX.Value);
            float posY = Mathf.Clamp01(_cfg.HudPositionY.Value);
            var anchor = new Vector2(posX, posY);
            _rootRect.anchorMin = anchor;
            _rootRect.anchorMax = anchor;
            _rootRect.pivot = anchor;
            _rootRect.anchoredPosition = Vector2.zero;

            float scale = Mathf.Clamp(_cfg.HudScale.Value, 0.25f, 3.0f);
            _rootRect.localScale = new Vector3(scale, scale, 1f);

            int rowSpacing = Mathf.Clamp(_cfg.RowSpacing.Value, 0, 40);
            int colSpacing = Mathf.Clamp(_cfg.ColumnSpacing.Value, 0, 48);
            _rootLayout.spacing = rowSpacing;

            bool showBackdrop = _cfg.ShowHudBackdrop.Value;
            _backdropImage.enabled = showBackdrop;
            _backdropImage.color = UiComponents.ParseHexColor(_cfg.BackdropColor.Value, DefaultBackdrop);
            _rootLayout.padding = showBackdrop ? new RectOffset(14, 14, 10, 10) : new RectOffset(0, 0, 0, 0);

            // Pointer sizing & visibility
            if (_pointerImage != null && _pointerLayout != null)
            {
                int pointerSize = Mathf.Clamp(_cfg.PointerSize.Value, 10, 128);
                _pointerLayout.preferredWidth = pointerSize;
                _pointerLayout.preferredHeight = pointerSize;
                _pointerLayout.minWidth = pointerSize;
                _pointerLayout.minHeight = pointerSize;
                _pointerImage.gameObject.SetActive(_cfg.ShowPointer.Value);
            }

            // Active destination row
            Color primaryColor = UiComponents.ParseHexColor(_cfg.PrimaryTextColor.Value, DefaultWhite);
            int primarySize = Mathf.Clamp(_cfg.PrimaryFontSize.Value, 8, 48);

            if (_activeRowLayout != null)
            {
                _activeRowLayout.spacing = colSpacing;
            }

            if (_waypointIconImage != null && _waypointIconLayout != null)
            {
                float iconSize = Mathf.Max(10f, primarySize * 0.9f);
                _waypointIconLayout.preferredWidth = iconSize;
                _waypointIconLayout.preferredHeight = iconSize;
                _waypointIconLayout.minWidth = iconSize;
                _waypointIconLayout.minHeight = iconSize;
                _waypointIconImage.gameObject.SetActive(_cfg.ShowWaypointIcon.Value);
            }

            if (_activeDistanceText != null)
            {
                _activeDistanceText.fontSize = primarySize;
                _activeDistanceText.color = primaryColor;
                _activeDistanceText.gameObject.SetActive(_cfg.ShowDistance.Value);
            }

            if (_activeNameText != null)
            {
                _activeNameText.fontSize = primarySize;
                _activeNameText.color = primaryColor;
                _activeNameText.gameObject.SetActive(_cfg.ShowDestinationName.Value);
            }

            if (_activeRowObj != null)
            {
                bool anyActivePart = _cfg.ShowDistance.Value || _cfg.ShowDestinationName.Value || _cfg.ShowWaypointIcon.Value;
                _activeRowObj.SetActive(anyActivePart);
            }

            // Upcoming stops styling
            Color queueColor = UiComponents.ParseHexColor(_cfg.QueueTextColor.Value, DefaultQueueText);
            int queueSize = Mathf.Clamp(_cfg.QueueFontSize.Value, 8, 36);

            for (int i = 0; i < MaxUpcomingRows; i++)
            {
                UpcomingRow row = _upcomingRows[i];
                row.Layout.spacing = colSpacing;
                row.DistanceText.fontSize = queueSize;
                row.DistanceText.color = queueColor;
                row.DistanceText.gameObject.SetActive(_cfg.ShowDistance.Value);

                row.NameText.fontSize = queueSize;
                row.NameText.color = queueColor;
                row.NameText.gameObject.SetActive(_cfg.ShowDestinationName.Value);
            }

            _routeDirty = true;
        }

        private void UpdatePointerRotation(Vector3 playerPos, Waypoint target)
        {
            if (_pointerImage == null || !_cfg.ShowPointer.Value)
            {
                return;
            }

            Vector2 camForward = GetHorizontalCameraForward();
            // In Unity's left-handed XZ plane, right = (forward.z, -forward.x).
            Vector2 camRight = new Vector2(camForward.y, -camForward.x);

            float dx = target.X - playerPos.x;
            float dz = target.Z - playerPos.z;
            if (dx * dx + dz * dz < 0.0001f)
            {
                return;
            }

            float localRight = dx * camRight.x + dz * camRight.y;
            float localForward = dx * camForward.x + dz * camForward.y;

            // Positive Z rotation in Unity UI is counter-clockwise, so negate clockwise bearing.
            float targetZAngle = -Mathf.Atan2(localRight, localForward) * Mathf.Rad2Deg;

            if (!_hasArrowAngle)
            {
                _currentArrowAngle = targetZAngle;
                _hasArrowAngle = true;
            }
            else
            {
                float t = 1f - Mathf.Exp(-RotationSmoothingSpeed * Time.unscaledDeltaTime);
                _currentArrowAngle = Mathf.LerpAngle(_currentArrowAngle, targetZAngle, t);
            }

            _pointerImage.rectTransform.localRotation = Quaternion.Euler(0f, 0f, _currentArrowAngle);
        }

        private void UpdateRows(Vector3 playerPos)
        {
            IReadOnlyList<Waypoint> queue = _routeController.Queue;
            if (queue.Count == 0)
            {
                return;
            }

            // Active target (index 0)
            Waypoint active = queue[0];
            int activeDist = Mathf.RoundToInt(active.HorizontalDistanceTo(playerPos));
            string activeLabel = active.DisplayName;

            if (_routeDirty || activeDist != _lastActiveDistMeters)
            {
                _lastActiveDistMeters = activeDist;
                if (_activeDistanceText != null)
                {
                    _activeDistanceText.text = $"{activeDist}m";
                }
            }

            if (_routeDirty || !string.Equals(activeLabel, _lastActiveLabel, StringComparison.Ordinal))
            {
                _lastActiveLabel = activeLabel;
                if (_activeNameText != null)
                {
                    _activeNameText.text = activeLabel;
                }

                if (_waypointIconImage != null)
                {
                    _waypointIconImage.color = active.IsGrave
                    ? GraveAccentColor
                    : UiComponents.ParseHexColor(_cfg.PointerOutlineColor.Value, DefaultGold);
                }
            }

            // Upcoming stops (index 1..N)
            int maxToShow = Mathf.Clamp(_cfg.UpcomingStopsCount.Value, 0, MaxUpcomingRows);
            bool anyTextVisible = _cfg.ShowDistance.Value || _cfg.ShowDestinationName.Value;

            for (int i = 0; i < MaxUpcomingRows; i++)
            {
                UpcomingRow row = _upcomingRows[i];
                int queueIndex = i + 1;
                bool shouldShow = anyTextVisible && i < maxToShow && queueIndex < queue.Count;

                if (row.Root.activeSelf != shouldShow)
                {
                    row.Root.SetActive(shouldShow);
                }

                if (!shouldShow)
                {
                    continue;
                }

                Waypoint wp = queue[queueIndex];
                int dist = Mathf.RoundToInt(wp.HorizontalDistanceTo(playerPos));
                string label = wp.DisplayName;

                if (_routeDirty || dist != row.LastDistMeters)
                {
                    row.LastDistMeters = dist;
                    row.DistanceText.text = $"{dist}m";
                }

                if (_routeDirty || !string.Equals(label, row.LastLabel, StringComparison.Ordinal))
                {
                    row.LastLabel = label;
                    row.NameText.text = label;
                }
            }

            _routeDirty = false;
        }

        private void SetHudVisible(bool visible, string hideReason)
        {
            if (_rootBlock != null && _rootBlock.activeSelf != visible)
            {
                _rootBlock.SetActive(visible);
            }

            if (visible != _lastVisibleState || (!visible && !string.Equals(hideReason, _lastHideReason, StringComparison.Ordinal)))
            {
                _lastVisibleState = visible;
                _lastHideReason = hideReason;
                _logger.Debug(visible ? "[HUD] Shown." : $"[HUD] Hidden ({hideReason}).");
            }
        }

        /// <summary>
        /// Enforces strict gameplay-only visibility by checking every native Valheim UI overlay,
        /// radial menu, text input, map, cutscene, and death state.
        /// </summary>
        private static bool IsAnyMenuOrOverlayBlocking(Player localPlayer, out string reason)
        {
            if (localPlayer.IsDead())
            {
                reason = "PlayerDead";
                return true;
            }

            if (localPlayer.InCutscene())
            {
                reason = "Cutscene";
                return true;
            }

            if (localPlayer.IsTeleporting())
            {
                reason = "Teleporting";
                return true;
            }

            if (Hud.IsUserHidden() ||
                (Hud.instance != null && Hud.instance.m_rootObject != null && !Hud.instance.m_rootObject.activeInHierarchy))
            {
                reason = "HudUserHidden";
                return true;
            }
            if (Minimap.IsOpen())
            {
                reason = "MinimapOpen";
                return true;
            }

            if (InventoryGui.IsVisible())
            {
                reason = "InventoryOpen";
                return true;
            }

            if (Menu.IsVisible())
            {
                reason = "PauseMenuOpen";
                return true;
            }

            if (Hud.IsPieceSelectionVisible())
            {
                reason = "BuildPiecePicker";
                return true;
            }

            if (Hud.InRadial())
            {
                reason = "RadialMenu";
                return true;
            }

            if (StoreGui.IsVisible())
            {
                reason = "TraderGuiOpen";
                return true;
            }

            if (TextInput.IsVisible())
            {
                reason = "TextInputOpen";
                return true;
            }

            if (TextViewer.instance != null && TextViewer.instance.IsVisible())
            {
                reason = "TextViewerOpen";
                return true;
            }

            if (Console.IsVisible())
            {
                reason = "ConsoleOpen";
                return true;
            }

            if (Chat.instance != null && Chat.instance.IsChatDialogWindowVisible())
            {
                reason = "ChatOpen";
                return true;
            }

            reason = string.Empty;
            return false;
        }

        private static Vector2 GetHorizontalCameraForward()
        {
            Transform? camTransform = null;
            if (GameCamera.instance != null)
            {
                camTransform = GameCamera.instance.transform;
            }
            else if (Camera.main != null)
            {
                camTransform = Camera.main.transform;
            }
            else if (Player.m_localPlayer != null)
            {
                camTransform = Player.m_localPlayer.transform;
            }

            if (camTransform == null)
            {
                return Vector2.up;
            }

            Vector3 fwd = camTransform.forward;
            var flat = new Vector2(fwd.x, fwd.z);
            return flat.sqrMagnitude > 0.0001f ? flat.normalized : Vector2.up;
        }

        // =====================================================================
        // Procedural Textures (Raven Wingtip Pointer & Optional Waypoint Icon)
        // =====================================================================

        private void RebuildPointerTexture()
        {
            _pointerTextureDirty = false;
            if (_pointerImage == null)
            {
                return;
            }

            Color fill = UiComponents.ParseHexColor(_cfg.PointerFillColor.Value, DefaultWhite);
            Color outline = UiComponents.ParseHexColor(_cfg.PointerOutlineColor.Value, DefaultGold);

            if (_pointerTexture != null)
            {
                UnityEngine.Object.Destroy(_pointerTexture);
            }

            _pointerTexture = CreateRavenWingtipTexture(PointerTextureSize, fill, outline);
            _pointerImage.texture = _pointerTexture;
        }

        /// <summary>
        /// Generates a crisp anti-aliased swept raven-wingtip chevron pointing straight UP (+Y).
        /// Uses exact Euclidean signed distance across the symmetric wing polygon so the gold
        /// outline stays uniform around the sharp nose and swept wingtips.
        /// </summary>
        private static Texture2D CreateRavenWingtipTexture(int size, Color fillColor, Color outlineColor)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            // Symmetric right-wing triangle vertices in normalized [-1, 1] space
            Vector2 nose = new Vector2(0.00f, 0.76f);
            Vector2 wingTip = new Vector2(0.74f, -0.72f);
            Vector2 innerNotch = new Vector2(0.00f, -0.24f);

            // Outward unit normals for the two chevron boundary edges (for ax >= 0)
            Vector2 outerEdge = wingTip - nose;
            Vector2 outerNormal = new Vector2(-outerEdge.y, outerEdge.x).normalized; // points up-right (outside)

            Vector2 innerEdge = wingTip - innerNotch;
            Vector2 innerNormal = new Vector2(innerEdge.y, -innerEdge.x).normalized; // points down-left (outside)

            const float outlineWidth = 0.095f;
            float aa = 2.5f / size;
            var pixels = new Color[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float u = ((x + 0.5f) / size) * 2f - 1f;
                    var p = new Vector2(Mathf.Abs(u), v);

                    float dOuter = Vector2.Dot(p - nose, outerNormal);
                    float dInner = Vector2.Dot(p - innerNotch, innerNormal);
                    bool inside = dOuter <= 0f && dInner <= 0f;

                    float distToEdge = Mathf.Min(
                        DistanceToSegment(p, nose, wingTip),
                                                 DistanceToSegment(p, wingTip, innerNotch));

                    // Signed distance: < 0 inside fill, 0..outlineWidth on border, > outlineWidth outside
                    float sd = inside ? -distToEdge : distToEdge;

                    float fillMask = 1f - SmoothStep(-aa, aa, sd);
                    float totalMask = 1f - SmoothStep(outlineWidth - aa, outlineWidth + aa, sd);

                    if (totalMask <= 0.001f)
                    {
                        pixels[y * size + x] = Color.clear;
                        continue;
                    }

                    Color blended = Color.Lerp(outlineColor, fillColor, fillMask);
                    blended.a *= totalMask;
                    pixels[y * size + x] = blended;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        private static Texture2D CreateDiamondIconTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            float aa = 2.5f / size;
            var pixels = new Color[size * size];

            for (int y = 0; y < size; y++)
            {
                float v = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float u = ((x + 0.5f) / size) * 2f - 1f;
                    float diamondDist = Mathf.Abs(u) + Mathf.Abs(v) - 0.72f;
                    float alpha = 1f - SmoothStep(-aa, aa, diamondDist);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-6f)
            {
                return Vector2.Distance(p, a);
            }

            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            return Vector2.Distance(p, a + ab * t);
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        // =====================================================================
        // Optional Procedural Arrival Chime
        // =====================================================================

        private void OnWaypointArrived(Waypoint arrived)
        {
            if (!_cfg.PlayArrivalSound.Value)
            {
                return;
            }

            EnsureUiBuilt();
            if (_audioSource == null)
            {
                return;
            }

            if (_arrivalClip == null)
            {
                _arrivalClip = CreateArrivalChimeClip();
            }

            float volume = Mathf.Clamp01(_cfg.ArrivalSoundVolume.Value);
            if (volume > 0.001f)
            {
                _audioSource.PlayOneShot(_arrivalClip, volume);
                _logger.Debug($"[HUD] Played arrival chime for {arrived} (vol={volume:F2}).");
            }
        }

        /// <summary>
        /// Synthesizes a subtle, warm two-note fifth chime (D5 -> A5) with soft exponential decay.
        /// </summary>
        private static AudioClip CreateArrivalChimeClip()
        {
            const int sampleRate = 22050;
            const float durationSeconds = 0.36f;
            int sampleCount = Mathf.RoundToInt(sampleRate * durationSeconds);
            float[] samples = new float[sampleCount];

            const float freq1 = 587.33f; // D5
            const float freq2 = 880.00f; // A5
            const float note2Start = 0.09f;

            for (int i = 0; i < sampleCount; i++)
            {
                float t = (float)i / sampleRate;

                float env1 = Mathf.Clamp01(t / 0.01f) * Mathf.Exp(-t * 11f);
                float tone1 = Mathf.Sin(2f * Mathf.PI * freq1 * t) * env1 * 0.28f;

                float tone2 = 0f;
                if (t >= note2Start)
                {
                    float t2 = t - note2Start;
                    float env2 = Mathf.Clamp01(t2 / 0.01f) * Mathf.Exp(-t2 * 10f);
                    tone2 = Mathf.Sin(2f * Mathf.PI * freq2 * t2) * env2 * 0.22f;
                }

                samples[i] = Mathf.Clamp(tone1 + tone2, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create("RavenRoute_ArrivalChime", sampleCount, channels: 1, sampleRate, stream: false);
            var setDataMethod = typeof(AudioClip).GetMethod("SetData", new[] { typeof(float[]), typeof(int) });
            setDataMethod?.Invoke(clip, new object[] { samples, 0 });
            return clip;
        }

        // =====================================================================
        // Event & Config Subscriptions
        // =====================================================================

        private void OnRouteChanged()
        {
            _routeDirty = true;
            if (_routeController.Count == 0)
            {
                _hasArrowAngle = false;
            }
        }

        private void SubscribeConfigListeners()
        {
            WatchStyle(_cfg.ShowHud);
            WatchStyle(_cfg.ShowPointer);
            WatchStyle(_cfg.ShowDistance);
            WatchStyle(_cfg.ShowDestinationName);
            WatchStyle(_cfg.ShowWaypointIcon);
            WatchStyle(_cfg.UpcomingStopsCount);
            WatchStyle(_cfg.HudPositionX);
            WatchStyle(_cfg.HudPositionY);
            WatchStyle(_cfg.HudScale);
            WatchStyle(_cfg.PointerSize);
            WatchStyle(_cfg.PrimaryFontSize);
            WatchStyle(_cfg.QueueFontSize);
            WatchStyle(_cfg.RowSpacing);
            WatchStyle(_cfg.ColumnSpacing);
            WatchStyle(_cfg.PrimaryTextColor);
            WatchStyle(_cfg.QueueTextColor);
            WatchStyle(_cfg.ShowHudBackdrop);
            WatchStyle(_cfg.BackdropColor);

            WatchPointerColor(_cfg.PointerFillColor);
            WatchPointerColor(_cfg.PointerOutlineColor);
        }

        private void WatchStyle<T>(ConfigEntry<T> entry)
        {
            EventHandler handler = OnStyleConfigChanged;
            entry.SettingChanged += handler;
            _watchedConfigs.Add((entry, handler));
        }

        private void WatchPointerColor<T>(ConfigEntry<T> entry)
        {
            EventHandler handler = OnPointerColorConfigChanged;
            entry.SettingChanged += handler;
            _watchedConfigs.Add((entry, handler));
        }

        private void OnStyleConfigChanged(object? sender, EventArgs e)
        {
            _styleDirty = true;
        }

        private void OnPointerColorConfigChanged(object? sender, EventArgs e)
        {
            _pointerTextureDirty = true;
            _styleDirty = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _routeController.RouteChanged -= OnRouteChanged;
            _routeController.WaypointArrived -= OnWaypointArrived;

            for (int i = 0; i < _watchedConfigs.Count; i++)
            {
                (ConfigEntryBase entry, EventHandler handler) = _watchedConfigs[i];
                switch (entry)
                {
                    case ConfigEntry<bool> b: b.SettingChanged -= handler; break;
                    case ConfigEntry<int> n: n.SettingChanged -= handler; break;
                    case ConfigEntry<float> f: f.SettingChanged -= handler; break;
                    case ConfigEntry<string> s: s.SettingChanged -= handler; break;
                }
            }
            _watchedConfigs.Clear();

            if (_canvas != null)
            {
                UnityEngine.Object.Destroy(_canvas.gameObject);
                _canvas = null;
            }

            if (_pointerTexture != null)
            {
                UnityEngine.Object.Destroy(_pointerTexture);
                _pointerTexture = null;
            }

            if (_waypointIconTexture != null)
            {
                UnityEngine.Object.Destroy(_waypointIconTexture);
                _waypointIconTexture = null;
            }

            if (_backdropSprite != null)
            {
                UnityEngine.Object.Destroy(_backdropSprite);
                _backdropSprite = null;
            }

            if (_backdropTexture != null)
            {
                UnityEngine.Object.Destroy(_backdropTexture);
                _backdropTexture = null;
            }

            if (_arrivalClip != null)
            {
                UnityEngine.Object.Destroy(_arrivalClip);
                _arrivalClip = null;
            }

            _disposed = true;
        }
    }
}
