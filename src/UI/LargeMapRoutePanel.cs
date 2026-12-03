using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using RavenRoute.Input;
using RavenRoute.Navigation;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using ValheimModShared;

namespace RavenRoute.UI
{
    public sealed class LargeMapRoutePanelConfig
    {
        // [MapPanel]
        public ConfigEntry<bool> ShowRoutePanel { get; set; } = null!;
        public ConfigEntry<bool> ShowMapKeyGuides { get; set; } = null!;
        public ConfigEntry<string> PanelSide { get; set; } = null!;
        public ConfigEntry<float> PanelScale { get; set; } = null!;

        // Shared Large Map bindings (used for dynamic bottom-of-map hints)
        public DualInputBinding AddWaypointBinding { get; set; } = null!;
        public DualInputBinding FocusPanelBinding { get; set; } = null!;

        // [Controls.RoutePanel] (active only while panel is focused)
        public DualInputBinding NavigateUpBinding { get; set; } = null!;
        public DualInputBinding NavigateDownBinding { get; set; } = null!;
        public DualInputBinding JumpToStopBinding { get; set; } = null!;
        public DualInputBinding MoveUpBinding { get; set; } = null!;
        public DualInputBinding MoveDownBinding { get; set; } = null!;
        public DualInputBinding RemoveStopBinding { get; set; } = null!;
        public DualInputBinding ClearRouteBinding { get; set; } = null!;
        public DualInputBinding UnfocusPanelBinding { get; set; } = null!;
    }

    /// <summary>
    /// Collapsible Large-Map route drawer that leaves Valheim's Large Map untouched:
    ///   - Collapsed: Slim name-only list sized to sit inside the side margin on any resolution.
    ///   - Expanded: Full controls (live distances, ▲/▼/X per row, header Clear) layered above the map.
    ///   - Mouse/Keyboard: Click [»]/[«] to expand/collapse; all controls work without focus mode.
    ///   - Gamepad: FocusPanel (default R3) expands + focuses; Unfocus (R3/B) unfocuses + collapses.
    /// </summary>
    public sealed class LargeMapRoutePanel : IDisposable
    {
        private const float MinCollapsedWidth = 136f;
        private const float DefaultCollapsedWidth = 172f;
        private const float ExpandedWidth = 318f;
        private const float EdgeMargin = 10f;
        private const float PanelMaxHeight = 460f;
        private const float DoubleClickWindowSeconds = 0.35f;

        private static readonly Color PanelBgColor = new Color(0.08f, 0.07f, 0.06f, 0.90f);
        private static readonly Color BorderUnfocusedColor = new Color(0.38f, 0.31f, 0.22f, 0.85f);
        private static readonly Color BorderFocusedColor = new Color(0.90f, 0.72f, 0.29f, 1.00f);
        private static readonly Color GoldColor = new Color(0.90f, 0.72f, 0.29f, 1.00f);
        private static readonly Color GraveColor = new Color(0.95f, 0.45f, 0.35f, 1.00f);
        private static readonly Color RowEvenColor = new Color(0.14f, 0.12f, 0.10f, 0.74f);
        private static readonly Color RowOddColor = new Color(0.11f, 0.09f, 0.08f, 0.74f);
        private static readonly Color RowSelectedColor = new Color(0.36f, 0.28f, 0.14f, 0.92f);
        private static readonly Color RowHoverColor = new Color(0.24f, 0.20f, 0.14f, 0.85f);
        private static readonly Color ToggleBtnNormal = new Color(0.30f, 0.24f, 0.14f, 0.95f);
        private static readonly Color ToggleBtnHover = new Color(0.46f, 0.36f, 0.20f, 1.00f);
        private static readonly Color ToggleBtnPressed = new Color(0.60f, 0.47f, 0.24f, 1.00f);
        private static readonly Color ActionBtnNormal = new Color(0.22f, 0.19f, 0.15f, 0.92f);
        private static readonly Color ActionBtnHover = new Color(0.36f, 0.30f, 0.21f, 1.00f);
        private static readonly Color ActionBtnPressed = new Color(0.50f, 0.40f, 0.24f, 1.00f);
        private static readonly Color ActionBtnDisabled = new Color(0.15f, 0.13f, 0.11f, 0.40f);
        private static readonly Color DangerBtnNormal = new Color(0.45f, 0.15f, 0.13f, 0.92f);
        private static readonly Color DangerBtnHover = new Color(0.65f, 0.20f, 0.17f, 1.00f);
        private static readonly Color DangerBtnPressed = new Color(0.78f, 0.25f, 0.20f, 1.00f);

        private readonly RouteController _routeController;
        private readonly LargeMapRoutePanelConfig _cfg;
        private readonly DiagnosticLogger _logger;
        private readonly List<(ConfigEntryBase Entry, EventHandler Handler)> _watchedConfigs = new List<(ConfigEntryBase, EventHandler)>();
        private readonly DualInputBinding[] _allBindings;

        private Canvas? _canvas;
        private Font? _uiFont;
        private Texture2D? _roundedTex;
        private Sprite? _roundedSprite;

        private GameObject? _panelRoot;
        private RectTransform? _panelRect;
        private Image? _panelBorderImage;
        private Text? _headerTitleText;
        private Text? _focusBadgeText;
        private Button? _clearButton;
        private Button? _drawerToggleButton;
        private Text? _drawerToggleLabel;
        private ScrollRect? _scrollRect;
        private RectTransform? _listContentRect;
        private Text? _emptyStateText;
        private PromptGuideBar? _promptBar;

        private readonly List<RowView> _rowViews = new List<RowView>();

        // Read-only probe of Valheim's Large Map bounds and Canvas sorting order (never modifies the map).
        private bool _mapImageProbed;
        private FieldInfo? _mapImageLargeField;
        private readonly Vector3[] _mapWorldCorners = new Vector3[4];
        private int _lastScreenWidth;
        private int _lastScreenHeight;
        private bool _loggedLayoutMetrics;

        private bool _isMapOpen;
        private bool _isExpanded;
        private bool _isFocused;
        private bool _lastGamepadActive;
        private int _selectedIndex;
        private int _lastProcessedFrame = -1;
        private int _consumedMapCloseFrame = -1;
        private int _lastClickedRow = -1;
        private float _lastRowClickTime = -10f;

        private bool _styleDirty = true;
        private bool _rowsDirty = true;
        private bool _promptsDirty = true;
        private bool _disposed;

        private sealed class RowView
        {
            public GameObject Root = null!;
            public Text? DistanceText;
            public int LastDistMeters = int.MinValue;
        }

        public bool IsFocused =>
            _isMapOpen &&
            _isFocused &&
            Minimap.instance != null &&
            Minimap.IsOpen() &&
            Minimap.instance.m_mode == Minimap.MapMode.Large;

        public LargeMapRoutePanel(
            RouteController routeController,
            LargeMapRoutePanelConfig config,
            DiagnosticLogger logger)
        {
            _routeController = routeController;
            _cfg = config;
            _logger = logger;

            _allBindings = new[]
            {
                _cfg.AddWaypointBinding,
                _cfg.FocusPanelBinding,
                _cfg.NavigateUpBinding,
                _cfg.NavigateDownBinding,
                _cfg.JumpToStopBinding,
                _cfg.MoveUpBinding,
                _cfg.MoveDownBinding,
                _cfg.RemoveStopBinding,
                _cfg.ClearRouteBinding,
                _cfg.UnfocusPanelBinding
            };

            _routeController.RouteChanged += OnRouteChanged;
            SubscribeListeners();
        }

        /// <summary>
        /// Called when FocusPanel (default R3 / JoyRStick) is pressed in Large Map mode.
        /// Focusing automatically expands the drawer; unfocusing collapses it back to names only.
        /// </summary>
        public void ToggleFocus()
        {
            if (!_isMapOpen || !_cfg.ShowRoutePanel.Value)
            {
                return;
            }

            bool nextFocus = !_isFocused;
            SetDrawerState(expanded: nextFocus, focused: nextFocus, reason: "FocusPanelBinding");

            // Eat the R3 press for the rest of the frame so nothing on the map reacts to it.
            MapFocusInputPatch.SuppressThroughFrame(Time.frameCount);
            MapFocusInputPatch.TryResetZInputButton("JoyRStick");
        }

        /// <summary>
        /// True when a mouse position falls over the current collapsed or expanded drawer footprint.
        /// </summary>
        public bool IsScreenPointOverPanel(Vector3 screenPos)
        {
            if (!_isMapOpen || _panelRoot == null || !_panelRoot.activeInHierarchy || _panelRect == null)
            {
                return false;
            }

            return RectTransformUtility.RectangleContainsScreenPoint(_panelRect, screenPos, cam: null);
        }

        public bool HandlePreMinimapUpdate()
        {
            if (Time.frameCount == _lastProcessedFrame)
            {
                return Time.frameCount == _consumedMapCloseFrame;
            }

            _lastProcessedFrame = Time.frameCount;
            TickInternal();
            return Time.frameCount == _consumedMapCloseFrame;
        }

        public void Tick()
        {
            if (Time.frameCount == _lastProcessedFrame)
            {
                return;
            }

            _lastProcessedFrame = Time.frameCount;
            TickInternal();
        }

        public void ForceHide()
        {
            SetDrawerState(expanded: false, focused: false, reason: "ModDisabled");
            _isMapOpen = false;
            if (_panelRoot != null) _panelRoot.SetActive(false);
            _promptBar?.SetVisible(false);
        }

        private void TickInternal()
        {
            Minimap? minimap = Minimap.instance;
            bool largeMapOpen = minimap != null && Minimap.IsOpen() && minimap.m_mode == Minimap.MapMode.Large;

            if (!largeMapOpen)
            {
                if (_isMapOpen)
                {
                    _isMapOpen = false;
                    SetDrawerState(expanded: false, focused: false, reason: "LargeMapClosed");
                    if (_panelRoot != null) _panelRoot.SetActive(false);
                    _promptBar?.SetVisible(false);
                }

                return;
            }

            bool justOpened = !_isMapOpen;
            _isMapOpen = true;

            EnsureUiBuilt();

            bool screenResized = Screen.width != _lastScreenWidth || Screen.height != _lastScreenHeight;
            if (justOpened || screenResized)
            {
                _lastScreenWidth = Screen.width;
                _lastScreenHeight = Screen.height;
                _styleDirty = true;
            }

            bool gamepadActive = ZInput.instance != null && ZInput.IsGamepadActive();
            if (justOpened || gamepadActive != _lastGamepadActive)
            {
                _lastGamepadActive = gamepadActive;
                _promptsDirty = true;
                _rowsDirty = true;
            }

            if (_styleDirty)
            {
                ApplyPanelStyle(minimap!);
            }

            bool showPanel = _cfg.ShowRoutePanel.Value;
            if (_panelRoot != null && _panelRoot.activeSelf != showPanel)
            {
                _panelRoot.SetActive(showPanel);
            }

            if (!showPanel && (_isFocused || _isExpanded))
            {
                SetDrawerState(expanded: false, focused: false, reason: "ShowRoutePanel=false");
            }

            bool showGuides = _cfg.ShowMapKeyGuides.Value;
            _promptBar?.SetVisible(showGuides);

            if (_isFocused && !IsTextEntryActive())
            {
                PollFocusedPanelControls();
            }

            if (_rowsDirty)
            {
                RebuildRows();
            }

            if (_promptsDirty && showGuides)
            {
                RebuildPromptBar();
            }

            if (showPanel && _isExpanded)
            {
                UpdateLiveDistances();
            }

            return;
        }

        private void PollFocusedPanelControls()
        {
            MapFocusInputPatch.IsModPolling = true;
            try
            {
                if (_cfg.UnfocusPanelBinding.IsTriggered(out string unfocusScheme, out string unfocusChord))
                {
                    _logger.Debug($"[MapPanel] Unfocus triggered ({unfocusScheme}: '{unfocusChord}').");
                    SetDrawerState(expanded: false, focused: false, reason: "UnfocusBinding");
                    _consumedMapCloseFrame = Time.frameCount;
                    MapFocusInputPatch.SuppressThroughFrame(Time.frameCount);
                    MapFocusInputPatch.TryResetZInputButton("JoyButtonB");
                    return;
                }

                int count = _routeController.Count;
                if (count == 0)
                {
                    return;
                }

                ClampSelectedIndex();

                if (_cfg.ClearRouteBinding.IsTriggered(out string clearScheme, out string clearChord))
                {
                    _logger.Info($"[MapPanel] ClearRoute via {clearScheme} ('{clearChord}').");
                    _routeController.Clear();
                    return;
                }

                if (_cfg.NavigateUpBinding.IsTriggered(out _, out _))
                {
                    if (_selectedIndex > 0)
                    {
                        _selectedIndex--;
                        _rowsDirty = true;
                        ScrollSelectedRowIntoView();
                    }
                    return;
                }

                if (_cfg.NavigateDownBinding.IsTriggered(out _, out _))
                {
                    if (_selectedIndex < count - 1)
                    {
                        _selectedIndex++;
                        _rowsDirty = true;
                        ScrollSelectedRowIntoView();
                    }
                    return;
                }

                if (_cfg.JumpToStopBinding.IsTriggered(out string jumpScheme, out string jumpChord))
                {
                    if (_selectedIndex > 0 && _routeController.JumpTo(_selectedIndex))
                    {
                        _logger.Debug($"[MapPanel] JumpTo index {_selectedIndex} via {jumpScheme} ('{jumpChord}').");
                        _selectedIndex = 0;
                        ScrollSelectedRowIntoView();
                    }
                    return;
                }

                if (_cfg.MoveUpBinding.IsTriggered(out _, out _))
                {
                    if (_selectedIndex > 0 && _routeController.MoveUp(_selectedIndex))
                    {
                        _selectedIndex--;
                        ScrollSelectedRowIntoView();
                    }
                    return;
                }

                if (_cfg.MoveDownBinding.IsTriggered(out _, out _))
                {
                    if (_selectedIndex < count - 1 && _routeController.MoveDown(_selectedIndex))
                    {
                        _selectedIndex++;
                        ScrollSelectedRowIntoView();
                    }
                    return;
                }

                if (_cfg.RemoveStopBinding.IsTriggered(out string delScheme, out string delChord))
                {
                    _logger.Debug($"[MapPanel] RemoveAt index {_selectedIndex} via {delScheme} ('{delChord}').");
                    _routeController.RemoveAt(_selectedIndex);
                    ClampSelectedIndex();
                }
            }
            finally
            {
                MapFocusInputPatch.IsModPolling = false;
            }
        }

        private void ToggleExpandedFromMouse()
        {
            bool nextExpanded = !_isExpanded;
            bool nextFocused = nextExpanded && _isFocused;
            SetDrawerState(expanded: nextExpanded, focused: nextFocused, reason: "DrawerToggleClick");
        }

        private void SetDrawerState(bool expanded, bool focused, string reason)
        {
            if (_isExpanded == expanded && _isFocused == focused)
            {
                return;
            }

            _isExpanded = expanded;
            _isFocused = focused;
            ClampSelectedIndex();
            _styleDirty = true;
            _rowsDirty = true;
            _promptsDirty = true;

            if (_isFocused && EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }

            _logger.Debug(
                $"[MapPanel] Drawer -> {(_isExpanded ? "EXPANDED" : "COLLAPSED")} | Focus={(_isFocused ? "FOCUSED" : "UNFOCUSED")} ({reason}) | SelectedIndex={_selectedIndex}");
        }

        private void EnsureUiBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            _uiFont = UiComponents.ResolveUiFont(out string fontName);
            _logger.Debug($"[MapPanel] Building collapsible drawer overlay canvas | Font='{fontName}'");

            // High sortingOrder guarantees the drawer renders on top of Valheim's Large Map even when expanded.
            _canvas = UiComponents.CreateOverlayCanvas("RavenRoute_MapPanelCanvas", sortingOrder: 500, interactive: true);
            _roundedTex = UiComponents.CreateRoundedRectTexture(32, 8);
            _roundedSprite = UiComponents.CreateSlicedSprite(_roundedTex, 8f);

            _panelRoot = new GameObject("DockedRouteDrawer", typeof(RectTransform));
            _panelRoot.transform.SetParent(_canvas.transform, worldPositionStays: false);
            _panelRect = _panelRoot.GetComponent<RectTransform>();
            _panelRect.sizeDelta = new Vector2(DefaultCollapsedWidth, PanelMaxHeight);

            _panelBorderImage = _panelRoot.AddComponent<Image>();
            _panelBorderImage.sprite = _roundedSprite;
            _panelBorderImage.type = Image.Type.Sliced;
            _panelBorderImage.color = BorderUnfocusedColor;
            _panelBorderImage.raycastTarget = true;

            var innerGo = new GameObject("InnerBackdrop", typeof(RectTransform));
            innerGo.transform.SetParent(_panelRoot.transform, worldPositionStays: false);
            RectTransform innerRect = innerGo.GetComponent<RectTransform>();
            innerRect.anchorMin = Vector2.zero;
            innerRect.anchorMax = Vector2.one;
            innerRect.offsetMin = new Vector2(2f, 2f);
            innerRect.offsetMax = new Vector2(-2f, -2f);

            Image innerBg = innerGo.AddComponent<Image>();
            innerBg.sprite = _roundedSprite;
            innerBg.type = Image.Type.Sliced;
            innerBg.color = PanelBgColor;
            innerBg.raycastTarget = true;

            VerticalLayoutGroup panelLayout = innerGo.AddComponent<VerticalLayoutGroup>();
            panelLayout.padding = new RectOffset(8, 8, 8, 8);
            panelLayout.spacing = 6f;
            panelLayout.childControlWidth = true;
            panelLayout.childControlHeight = true;
            panelLayout.childForceExpandWidth = true;
            panelLayout.childForceExpandHeight = false;

            // Header bar: [Title] [ACTIVE?] [Clear?] [» / «]
            var headerGo = new GameObject("Header", typeof(RectTransform));
            headerGo.transform.SetParent(innerGo.transform, worldPositionStays: false);
            LayoutElement headerLayoutEl = headerGo.AddComponent<LayoutElement>();
            headerLayoutEl.minHeight = 26f;
            headerLayoutEl.preferredHeight = 26f;

            HorizontalLayoutGroup headerLayout = headerGo.AddComponent<HorizontalLayoutGroup>();
            headerLayout.spacing = 5f;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = false;

            _headerTitleText = UiComponents.CreateShadowedText(headerGo.transform, "Title", _uiFont, 13, GoldColor, TextAnchor.MiddleLeft, FontStyle.Bold);
            LayoutElement titleFlex = _headerTitleText.gameObject.AddComponent<LayoutElement>();
            titleFlex.flexibleWidth = 1f;

            _focusBadgeText = UiComponents.CreateShadowedText(headerGo.transform, "FocusBadge", _uiFont, 10, GoldColor, TextAnchor.MiddleRight, FontStyle.Bold);
            _focusBadgeText.text = "[ACTIVE]";
            _focusBadgeText.gameObject.SetActive(false);

            _clearButton = UiComponents.CreateActionButton(
                headerGo.transform,
                "ClearAllButton",
                _uiFont,
                "Clear",
                fontSize: 11,
                width: 46f,
                height: 22f,
                backgroundSprite: _roundedSprite,
                normalColor: DangerBtnNormal,
                highlightColor: DangerBtnHover,
                pressedColor: DangerBtnPressed,
                disabledColor: ActionBtnDisabled,
                textColor: Color.white,
                onClick: () =>
                {
                    _logger.Info("[MapPanel] Clear button clicked.");
                    _routeController.Clear();
                });

            _drawerToggleButton = UiComponents.CreateActionButton(
                headerGo.transform,
                "DrawerToggleButton",
                _uiFont,
                "»",
                fontSize: 13,
                width: 24f,
                height: 22f,
                backgroundSprite: _roundedSprite,
                normalColor: ToggleBtnNormal,
                highlightColor: ToggleBtnHover,
                pressedColor: ToggleBtnPressed,
                disabledColor: ActionBtnDisabled,
                textColor: GoldColor,
                onClick: ToggleExpandedFromMouse);
            _drawerToggleLabel = _drawerToggleButton.GetComponentInChildren<Text>();

            var dividerGo = new GameObject("Divider", typeof(RectTransform));
            dividerGo.transform.SetParent(innerGo.transform, worldPositionStays: false);
            LayoutElement dividerEl = dividerGo.AddComponent<LayoutElement>();
            dividerEl.minHeight = 1f;
            dividerEl.preferredHeight = 1f;
            Image dividerImg = dividerGo.AddComponent<Image>();
            dividerImg.color = new Color(0.90f, 0.72f, 0.29f, 0.35f);
            dividerImg.raycastTarget = false;

            var scrollGo = new GameObject("ScrollViewport", typeof(RectTransform));
            scrollGo.transform.SetParent(innerGo.transform, worldPositionStays: false);
            LayoutElement scrollEl = scrollGo.AddComponent<LayoutElement>();
            scrollEl.flexibleHeight = 1f;
            scrollEl.minHeight = 80f;

            Image scrollBg = scrollGo.AddComponent<Image>();
            scrollBg.color = new Color(0f, 0f, 0f, 0.01f);
            scrollBg.raycastTarget = true;

            scrollGo.AddComponent<RectMask2D>();

            var contentGo = new GameObject("RowContent", typeof(RectTransform));
            contentGo.transform.SetParent(scrollGo.transform, worldPositionStays: false);
            _listContentRect = contentGo.GetComponent<RectTransform>();
            _listContentRect.anchorMin = new Vector2(0f, 1f);
            _listContentRect.anchorMax = new Vector2(1f, 1f);
            _listContentRect.pivot = new Vector2(0.5f, 1f);
            _listContentRect.anchoredPosition = Vector2.zero;
            _listContentRect.sizeDelta = Vector2.zero;

            VerticalLayoutGroup contentLayout = contentGo.AddComponent<VerticalLayoutGroup>();
            contentLayout.spacing = 4f;
            contentLayout.padding = new RectOffset(0, 0, 2, 2);
            contentLayout.childControlWidth = true;
            contentLayout.childControlHeight = true;
            contentLayout.childForceExpandWidth = true;
            contentLayout.childForceExpandHeight = false;

            ContentSizeFitter contentFitter = contentGo.AddComponent<ContentSizeFitter>();
            contentFitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            contentFitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _scrollRect = scrollGo.AddComponent<ScrollRect>();
            _scrollRect.content = _listContentRect;
            _scrollRect.viewport = scrollGo.GetComponent<RectTransform>();
            _scrollRect.horizontal = false;
            _scrollRect.vertical = true;
            _scrollRect.movementType = ScrollRect.MovementType.Clamped;
            _scrollRect.scrollSensitivity = 28f;

            _emptyStateText = UiComponents.CreateShadowedText(
                scrollGo.transform,
                "EmptyStateText",
                _uiFont,
                12,
                new Color(1f, 1f, 1f, 0.65f),
                                                              TextAnchor.MiddleCenter,
                                                              FontStyle.Italic,
                                                              HorizontalWrapMode.Wrap);
            RectTransform emptyRect = _emptyStateText.rectTransform;
            emptyRect.anchorMin = Vector2.zero;
            emptyRect.anchorMax = Vector2.one;
            emptyRect.offsetMin = new Vector2(8f, 8f);
            emptyRect.offsetMax = new Vector2(-8f, -8f);

            _promptBar = new PromptGuideBar(_canvas.transform, "RavenRoute_MapPromptBar", _uiFont, _roundedSprite, bottomOffsetPixels: 18f);

            _panelRoot.SetActive(false);
            _promptBar.SetVisible(false);

            _styleDirty = true;
            _rowsDirty = true;
            _promptsDirty = true;
        }

        private void ApplyPanelStyle(Minimap minimap)
        {
            _styleDirty = false;
            if (_panelRect == null || _panelBorderImage == null)
            {
                return;
            }

            bool dockRight = string.Equals(_cfg.PanelSide.Value?.Trim(), "Right", StringComparison.OrdinalIgnoreCase);
            float scale = Mathf.Clamp(_cfg.PanelScale.Value, 0.6f, 1.8f);
            float targetHeight = Mathf.Clamp((Screen.height - 140f) / scale, 240f, PanelMaxHeight);

            float collapsedWidth = DefaultCollapsedWidth;
            if (TryMeasureLargeMapScreenBounds(minimap, out float mapLeftX, out float mapRightX, out int mapCanvasOrder))
            {
                // Keep our overlay strictly above Valheim's Large Map canvas regardless of its sortingOrder.
                if (_canvas != null)
                {
                    int desiredOrder = Mathf.Max(500, mapCanvasOrder + 50);
                    if (_canvas.sortingOrder != desiredOrder)
                    {
                        _canvas.sortingOrder = desiredOrder;
                    }
                }

                // Auto-fit collapsed strip into the side margin without touching or overlapping the map.
                float gutter = dockRight ? (Screen.width - mapRightX) : mapLeftX;
                float availableUnscaled = (gutter - (EdgeMargin * 2f)) / scale;
                collapsedWidth = Mathf.Clamp(availableUnscaled, MinCollapsedWidth, DefaultCollapsedWidth);

                if (!_loggedLayoutMetrics)
                {
                    _loggedLayoutMetrics = true;
                    _logger.Debug(
                        $"[MapPanel] Drawer layout | Screen={Screen.width}x{Screen.height} | MapX=({mapLeftX:F0}..{mapRightX:F0}) | Gutter={gutter:F0}px | CollapsedW={collapsedWidth:F0}px | ExpandedW={ExpandedWidth:F0}px | MapOrder={mapCanvasOrder} | DrawerOrder={_canvas?.sortingOrder}");
                }
            }

            float targetWidth = _isExpanded ? ExpandedWidth : collapsedWidth;
            _panelRect.sizeDelta = new Vector2(targetWidth, targetHeight);

            if (dockRight)
            {
                _panelRect.anchorMin = new Vector2(1f, 0.5f);
                _panelRect.anchorMax = new Vector2(1f, 0.5f);
                _panelRect.pivot = new Vector2(1f, 0.5f);
                _panelRect.anchoredPosition = new Vector2(-EdgeMargin, 10f);
            }
            else
            {
                _panelRect.anchorMin = new Vector2(0f, 0.5f);
                _panelRect.anchorMax = new Vector2(0f, 0.5f);
                _panelRect.pivot = new Vector2(0f, 0.5f);
                _panelRect.anchoredPosition = new Vector2(EdgeMargin, 10f);
            }

            _panelRect.localScale = new Vector3(scale, scale, 1f);
            _promptBar?.SetScale(scale);

            _panelBorderImage.color = _isFocused ? BorderFocusedColor : BorderUnfocusedColor;

            if (_focusBadgeText != null)
            {
                _focusBadgeText.gameObject.SetActive(_isExpanded && _isFocused);
            }

            if (_clearButton != null)
            {
                _clearButton.gameObject.SetActive(_isExpanded);
            }

            if (_drawerToggleLabel != null)
            {
                // Point inward when collapsed (expand), outward when expanded (collapse).
                _drawerToggleLabel.text = dockRight
                ? (_isExpanded ? "»" : "«")
                : (_isExpanded ? "«" : "»");
            }
        }

        private bool TryMeasureLargeMapScreenBounds(Minimap minimap, out float mapLeftX, out float mapRightX, out int mapCanvasOrder)
        {
            mapLeftX = 0f;
            mapRightX = Screen.width;
            mapCanvasOrder = 0;

            if (!_mapImageProbed)
            {
                _mapImageProbed = true;
                _mapImageLargeField = AccessTools.Field(typeof(Minimap), "m_mapImageLarge");
            }

            if (_mapImageLargeField?.GetValue(minimap) is not RawImage mapImage || mapImage == null)
            {
                return false;
            }

            Canvas? mapCanvas = mapImage.canvas;
            if (mapCanvas != null)
            {
                mapCanvasOrder = mapCanvas.overrideSorting
                ? mapCanvas.sortingOrder
                : mapCanvas.rootCanvas.sortingOrder;
            }

            Camera? cam = (mapCanvas != null && mapCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
            ? mapCanvas.worldCamera
            : null;

            mapImage.rectTransform.GetWorldCorners(_mapWorldCorners);
            Vector2 bottomLeft = RectTransformUtility.WorldToScreenPoint(cam, _mapWorldCorners[0]);
            Vector2 topRight = RectTransformUtility.WorldToScreenPoint(cam, _mapWorldCorners[2]);

            mapLeftX = bottomLeft.x;
            mapRightX = topRight.x;
            return mapRightX > mapLeftX;
        }

        private void RebuildRows()
        {
            _rowsDirty = false;
            if (_listContentRect == null || _headerTitleText == null || _clearButton == null || _emptyStateText == null)
            {
                return;
            }

            ClearRowObjects();

            IReadOnlyList<Waypoint> queue = _routeController.Queue;
            int count = queue.Count;
            ClampSelectedIndex();

            _headerTitleText.text = _isExpanded ? $"RAVENROUTE ({count})" : $"ROUTES ({count})";
            _clearButton.interactable = count > 0;

            bool isEmpty = count == 0;
            _emptyStateText.gameObject.SetActive(isEmpty);
            if (isEmpty)
            {
                string addHint = _cfg.AddWaypointBinding.GetFriendlyHint(_lastGamepadActive);
                _emptyStateText.text = _isExpanded
                ? (string.IsNullOrEmpty(addHint)
                ? "No waypoints queued."
                : $"No waypoints queued.\nPress [{addHint}] on the map to add stops.")
                : "No stops";
                return;
            }

            int maxNameChars = _isExpanded ? 18 : 13;

            for (int i = 0; i < count; i++)
            {
                int rowIndex = i;
                Waypoint wp = queue[i];
                bool isActiveTarget = i == 0;
                bool isSelected = _isFocused && i == _selectedIndex;

                var rowGo = new GameObject($"WaypointRow_{i}", typeof(RectTransform));
                rowGo.transform.SetParent(_listContentRect, worldPositionStays: false);

                LayoutElement rowLayoutEl = rowGo.AddComponent<LayoutElement>();
                rowLayoutEl.minHeight = _isExpanded ? 30f : 26f;
                rowLayoutEl.preferredHeight = _isExpanded ? 30f : 26f;

                Image rowBg = rowGo.AddComponent<Image>();
                rowBg.sprite = _roundedSprite;
                rowBg.type = Image.Type.Sliced;
                rowBg.color = Color.white;
                rowBg.raycastTarget = true;

                Button rowSelectBtn = rowGo.AddComponent<Button>();
                rowSelectBtn.targetGraphic = rowBg;
                rowSelectBtn.navigation = new UnityEngine.UI.Navigation { mode = UnityEngine.UI.Navigation.Mode.None };
                Color baseRowColor = isSelected ? RowSelectedColor : (i % 2 == 0 ? RowEvenColor : RowOddColor);
                ColorBlock rowColors = rowSelectBtn.colors;
                rowColors.normalColor = baseRowColor;
                rowColors.highlightedColor = isSelected ? RowSelectedColor : RowHoverColor;
                rowColors.pressedColor = RowSelectedColor;
                rowColors.selectedColor = RowSelectedColor;
                rowColors.fadeDuration = 0.05f;
                rowSelectBtn.colors = rowColors;
                rowSelectBtn.onClick.AddListener(() => OnRowClicked(rowIndex));

                HorizontalLayoutGroup rowLayout = rowGo.AddComponent<HorizontalLayoutGroup>();
                rowLayout.padding = new RectOffset(6, 5, 2, 2);
                rowLayout.spacing = 4f;
                rowLayout.childAlignment = TextAnchor.MiddleLeft;
                rowLayout.childControlWidth = true;
                rowLayout.childControlHeight = true;
                rowLayout.childForceExpandWidth = false;
                rowLayout.childForceExpandHeight = false;

                // Index / active arrow marker (shown in both collapsed and expanded states)
                Color indexColor = wp.IsGrave ? GraveColor : (isActiveTarget ? GoldColor : new Color(1f, 1f, 1f, 0.7f));
                Text indexText = UiComponents.CreateShadowedText(rowGo.transform, "Index", _uiFont, 11, indexColor, TextAnchor.MiddleCenter, FontStyle.Bold);
                indexText.text = isActiveTarget ? "▸" : $"{i + 1}.";
                LayoutElement idxEl = indexText.gameObject.AddComponent<LayoutElement>();
                idxEl.minWidth = 18f;
                idxEl.preferredWidth = 18f;

                // Waypoint name (shown in both collapsed and expanded states)
                Color nameColor = wp.IsGrave ? GraveColor : (isActiveTarget ? GoldColor : Color.white);
                Text nameText = UiComponents.CreateShadowedText(
                    rowGo.transform,
                    "Name",
                    _uiFont,
                    12,
                    nameColor,
                    TextAnchor.MiddleLeft,
                    isActiveTarget ? FontStyle.Bold : FontStyle.Normal,
                    HorizontalWrapMode.Wrap);
                nameText.text = TruncateLabel(wp.DisplayName, maxNameChars);
                LayoutElement nameEl = nameText.gameObject.AddComponent<LayoutElement>();
                nameEl.flexibleWidth = 1f;
                nameEl.minWidth = 52f;

                Text? distText = null;

                // Expanded-only controls: live distance + [▲] [▼] [X]
                if (_isExpanded)
                {
                    distText = UiComponents.CreateShadowedText(rowGo.transform, "Distance", _uiFont, 11, new Color(0.88f, 0.88f, 0.88f, 0.9f), TextAnchor.MiddleRight);
                    distText.text = "--m";
                    LayoutElement distEl = distText.gameObject.AddComponent<LayoutElement>();
                    distEl.minWidth = 42f;
                    distEl.preferredWidth = 42f;

                    Button upBtn = UiComponents.CreateActionButton(
                        rowGo.transform,
                        "MoveUp",
                        _uiFont,
                        "▲",
                        fontSize: 9,
                        width: 20f,
                        height: 20f,
                        backgroundSprite: _roundedSprite,
                        normalColor: ActionBtnNormal,
                        highlightColor: ActionBtnHover,
                        pressedColor: ActionBtnPressed,
                        disabledColor: ActionBtnDisabled,
                        textColor: Color.white,
                        onClick: () =>
                        {
                            if (_routeController.MoveUp(rowIndex))
                            {
                                _selectedIndex = Mathf.Max(0, rowIndex - 1);
                            }
                        });
                    upBtn.interactable = i > 0;

                    Button downBtn = UiComponents.CreateActionButton(
                        rowGo.transform,
                        "MoveDown",
                        _uiFont,
                        "▼",
                        fontSize: 9,
                        width: 20f,
                        height: 20f,
                        backgroundSprite: _roundedSprite,
                        normalColor: ActionBtnNormal,
                        highlightColor: ActionBtnHover,
                        pressedColor: ActionBtnPressed,
                        disabledColor: ActionBtnDisabled,
                        textColor: Color.white,
                        onClick: () =>
                        {
                            if (_routeController.MoveDown(rowIndex))
                            {
                                _selectedIndex = Mathf.Min(_routeController.Count - 1, rowIndex + 1);
                            }
                        });
                    downBtn.interactable = i < count - 1;

                    UiComponents.CreateActionButton(
                        rowGo.transform,
                        "Delete",
                        _uiFont,
                        "X",
                        fontSize: 10,
                        width: 20f,
                        height: 20f,
                        backgroundSprite: _roundedSprite,
                        normalColor: DangerBtnNormal,
                        highlightColor: DangerBtnHover,
                        pressedColor: DangerBtnPressed,
                        disabledColor: ActionBtnDisabled,
                        textColor: Color.white,
                        onClick: () =>
                        {
                            _logger.Debug($"[MapPanel] Row X clicked for stop #{rowIndex}.");
                            _routeController.RemoveAt(rowIndex);
                        });
                }

                _rowViews.Add(new RowView
                {
                    Root = rowGo,
                    DistanceText = distText
                });
            }

            if (_isExpanded)
            {
                UpdateLiveDistances();
            }
        }

        private void OnRowClicked(int rowIndex)
        {
            float now = Time.unscaledTime;
            bool isDoubleClick = rowIndex == _lastClickedRow && (now - _lastRowClickTime) <= DoubleClickWindowSeconds;
            _lastClickedRow = rowIndex;
            _lastRowClickTime = now;

            if (isDoubleClick && rowIndex > 0)
            {
                _logger.Debug($"[MapPanel] Row #{rowIndex} double-clicked -> JumpTo active target.");
                _routeController.JumpTo(rowIndex);
                _selectedIndex = 0;
                return;
            }

            _selectedIndex = rowIndex;
            _rowsDirty = true;
        }

        private void UpdateLiveDistances()
        {
            Player? localPlayer = Player.m_localPlayer;
            if (localPlayer == null)
            {
                return;
            }

            Vector3 playerPos = localPlayer.transform.position;
            IReadOnlyList<Waypoint> queue = _routeController.Queue;
            int count = Mathf.Min(queue.Count, _rowViews.Count);

            for (int i = 0; i < count; i++)
            {
                RowView view = _rowViews[i];
                if (view.DistanceText == null)
                {
                    continue;
                }

                int dist = Mathf.RoundToInt(queue[i].HorizontalDistanceTo(playerPos));
                if (dist != view.LastDistMeters)
                {
                    view.LastDistMeters = dist;
                    view.DistanceText.text = $"{dist}m";
                }
            }
        }

        private void RebuildPromptBar()
        {
            _promptsDirty = false;
            if (_promptBar == null)
            {
                return;
            }

            var entries = new List<PromptGuideEntry>(6);
            bool pad = _lastGamepadActive;

            if (!_isFocused)
            {
                string addHint = _cfg.AddWaypointBinding.GetFriendlyHint(pad);
                if (!string.IsNullOrEmpty(addHint))
                {
                    entries.Add(new PromptGuideEntry(addHint, "Add Waypoint"));
                }

                if (_cfg.ShowRoutePanel.Value)
                {
                    InputChord activeFocusChord = pad ? _cfg.FocusPanelBinding.GamepadChord : _cfg.FocusPanelBinding.KeyboardMouseChord;
                    if (activeFocusChord.IsBound)
                    {
                        entries.Add(new PromptGuideEntry(activeFocusChord.FormatFriendly(), "Route Drawer"));
                    }
                }
            }
            else
            {
                string upHint = _cfg.NavigateUpBinding.GetFriendlyHint(pad);
                string downHint = _cfg.NavigateDownBinding.GetFriendlyHint(pad);
                if (!string.IsNullOrEmpty(upHint) || !string.IsNullOrEmpty(downHint))
                {
                    entries.Add(new PromptGuideEntry($"{upHint}/{downHint}".Trim('/'), "Select"));
                }

                string jumpHint = _cfg.JumpToStopBinding.GetFriendlyHint(pad);
                if (!string.IsNullOrEmpty(jumpHint))
                {
                    entries.Add(new PromptGuideEntry(jumpHint, "Set Active"));
                }

                string moveUpHint = _cfg.MoveUpBinding.GetFriendlyHint(pad);
                string moveDownHint = _cfg.MoveDownBinding.GetFriendlyHint(pad);
                if (!string.IsNullOrEmpty(moveUpHint) || !string.IsNullOrEmpty(moveDownHint))
                {
                    entries.Add(new PromptGuideEntry($"{moveUpHint}/{moveDownHint}".Trim('/'), "Reorder"));
                }

                string delHint = _cfg.RemoveStopBinding.GetFriendlyHint(pad);
                if (!string.IsNullOrEmpty(delHint))
                {
                    entries.Add(new PromptGuideEntry(delHint, "Remove"));
                }

                string clearHint = _cfg.ClearRouteBinding.GetFriendlyHint(pad);
                if (!string.IsNullOrEmpty(clearHint))
                {
                    entries.Add(new PromptGuideEntry(clearHint, "Clear"));
                }
            }

            _promptBar.SetEntries(entries);
        }

        private void ScrollSelectedRowIntoView()
        {
            if (_scrollRect == null || _routeController.Count <= 1)
            {
                return;
            }

            float normalized = 1f - ((float)_selectedIndex / (_routeController.Count - 1));
            _scrollRect.verticalNormalizedPosition = Mathf.Clamp01(normalized);
        }

        private void ClampSelectedIndex()
        {
            int count = _routeController.Count;
            if (count <= 0)
            {
                _selectedIndex = 0;
            }
            else if (_selectedIndex >= count)
            {
                _selectedIndex = count - 1;
            }
            else if (_selectedIndex < 0)
            {
                _selectedIndex = 0;
            }
        }

        private void ClearRowObjects()
        {
            for (int i = 0; i < _rowViews.Count; i++)
            {
                if (_rowViews[i].Root != null)
                {
                    UnityEngine.Object.Destroy(_rowViews[i].Root);
                }
            }

            _rowViews.Clear();
        }

        private static string TruncateLabel(string text, int maxChars)
        {
            if (text.Length <= maxChars)
            {
                return text;
            }

            return text.Substring(0, maxChars - 1) + "…";
        }

        private static bool IsTextEntryActive()
        {
            if (Minimap.InTextInput() || Console.IsVisible())
            {
                return true;
            }

            return Chat.instance != null && Chat.instance.IsChatDialogWindowVisible();
        }

        private void OnRouteChanged()
        {
            ClampSelectedIndex();
            _rowsDirty = true;
        }

        private void SubscribeListeners()
        {
            WatchConfig(_cfg.ShowRoutePanel);
            WatchConfig(_cfg.ShowMapKeyGuides);
            WatchConfig(_cfg.PanelSide);
            WatchConfig(_cfg.PanelScale);

            for (int i = 0; i < _allBindings.Length; i++)
            {
                _allBindings[i].BindingChanged += OnBindingChanged;
            }
        }

        private void WatchConfig<T>(ConfigEntry<T> entry)
        {
            EventHandler handler = OnStyleConfigChanged;
            entry.SettingChanged += handler;
            _watchedConfigs.Add((entry, handler));
        }

        private void OnStyleConfigChanged(object? sender, EventArgs e)
        {
            _styleDirty = true;
            _promptsDirty = true;
        }

        private void OnBindingChanged()
        {
            _promptsDirty = true;
            _rowsDirty = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _routeController.RouteChanged -= OnRouteChanged;

            for (int i = 0; i < _watchedConfigs.Count; i++)
            {
                (ConfigEntryBase entry, EventHandler handler) = _watchedConfigs[i];
                switch (entry)
                {
                    case ConfigEntry<bool> b: b.SettingChanged -= handler; break;
                    case ConfigEntry<float> f: f.SettingChanged -= handler; break;
                    case ConfigEntry<string> s: s.SettingChanged -= handler; break;
                }
            }
            _watchedConfigs.Clear();

            for (int i = 0; i < _allBindings.Length; i++)
            {
                _allBindings[i].BindingChanged -= OnBindingChanged;
            }

            ClearRowObjects();

            if (_canvas != null)
            {
                UnityEngine.Object.Destroy(_canvas.gameObject);
                _canvas = null;
            }

            if (_roundedSprite != null)
            {
                UnityEngine.Object.Destroy(_roundedSprite);
                _roundedSprite = null;
            }

            if (_roundedTex != null)
            {
                UnityEngine.Object.Destroy(_roundedTex);
                _roundedTex = null;
            }

            _disposed = true;
        }
    }
}
