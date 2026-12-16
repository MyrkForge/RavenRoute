using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using RavenRoute.Input;
using RavenRoute.Navigation;
using RavenRoute.UI;
using UnityEngine;
using ValheimModShared;

namespace RavenRoute
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "myrkforge.ravenroute";
        public const string PluginName = "RavenRoute";
        public const string PluginVersion = "1.0.4";

        private Harmony? _harmony;
        private DiagnosticLogger? _diagnosticLogger;
        private RouteStorage? _routeStorage;
        private RouteController? _routeController;
        private LargeMapInputController? _mapInputController;
        private RavenHudRenderer? _hudRenderer;
        private ConfigFileReloader? _configReloader;
        private DualInputBinding? _toggleHudBinding;
        private LargeMapRoutePanel? _routePanel;
        private readonly System.Collections.Generic.List<DualInputBinding> _panelBindings = new System.Collections.Generic.List<DualInputBinding>();
        private RavenMapPinManager? _mapPinManager;

        // [MapPanel]
        private ConfigEntry<bool>? _showRoutePanel;
        private ConfigEntry<bool>? _showMapKeyGuides;
        private ConfigEntry<string>? _panelSide;
        private ConfigEntry<float>? _panelScale;

        // [Controls.RoutePanel]
        private ConfigEntry<string>? _navUpKbm;
        private ConfigEntry<string>? _navUpGamepad;
        private ConfigEntry<string>? _navDownKbm;
        private ConfigEntry<string>? _navDownGamepad;
        private ConfigEntry<string>? _jumpStopKbm;
        private ConfigEntry<string>? _jumpStopGamepad;
        private ConfigEntry<string>? _moveUpKbm;
        private ConfigEntry<string>? _moveUpGamepad;
        private ConfigEntry<string>? _moveDownKbm;
        private ConfigEntry<string>? _moveDownGamepad;
        private ConfigEntry<string>? _removeStopKbm;
        private ConfigEntry<string>? _removeStopGamepad;
        private ConfigEntry<string>? _clearRouteKbm;
        private ConfigEntry<string>? _clearRouteGamepad;
        private ConfigEntry<string>? _unfocusPanelKbm;
        private ConfigEntry<string>? _unfocusPanelGamepad;

        // [Controls.HUD]
        private ConfigEntry<string>? _toggleHudKbm;
        private ConfigEntry<string>? _toggleHudGamepad;

        // [General]
        private ConfigEntry<bool>? _enabled;
        private ConfigEntry<bool>? _saveRoutePerCharacter;

        // [Navigation]
        private ConfigEntry<float>? _arrivalRadius;
        private ConfigEntry<bool>? _autoGravePriority;
        private ConfigEntry<bool>? _removeDeathPinOnRetrieval;
        private ConfigEntry<bool>? _removeDeathPinOnEmptyDeath;
        private ConfigEntry<int>? _maxWaypoints;

        // [Diagnostics]
        private ConfigEntry<bool>? _debugLogging;
        private ConfigEntry<bool>? _writeDebugLogFile;
        private ConfigEntry<bool>? _logRawMapInputs;

        // [Controls.LargeMap]
        private ConfigEntry<string>? _addWaypointKbm;
        private ConfigEntry<string>? _addWaypointGamepad;
        private ConfigEntry<string>? _focusPanelKbm;
        private ConfigEntry<string>? _focusPanelGamepad;

        // [Audio], [HUD.Layout], [HUD.Colors]
        private RavenHudConfig? _hudConfig;

        private void Awake()
        {
            bool migratedConfig = FileConfigIO.TryMigrateBepInExConfig(
                            Config,
                            new[] { "com.ravenroute.valheim.cfg"},
                            out string? migratedFromPath,
                            out string? migrationError);

            BindConfig();

            _diagnosticLogger = new DiagnosticLogger(
                Logger,
                modFolderName: PluginName,
                logFileName: "ravenroute-debug.log",
                debugEnabled: _debugLogging!,
                fileLoggingEnabled: _writeDebugLogFile!);

            if (migratedConfig && migratedFromPath != null)
            {
                _diagnosticLogger.Info(
                    $"[Config] Migrated legacy config '{System.IO.Path.GetFileName(migratedFromPath)}' -> '{System.IO.Path.GetFileName(Config.ConfigFilePath)}'.");
            }
            else if (migrationError != null)
            {
                _diagnosticLogger.Warn($"[Config] Failed migrating legacy config: {migrationError}");
            }

            _diagnosticLogger.Info($"{PluginName} v{PluginVersion} initializing (Segment 3: In-World Wingtip HUD).");
            _diagnosticLogger.Debug($"Diagnostic file path: {_diagnosticLogger.LogFilePath}");

            _configReloader = new ConfigFileReloader(Config, _diagnosticLogger);

            _routeStorage = new RouteStorage(
                modFolderName: PluginName,
                savePerCharacter: _saveRoutePerCharacter!,
                logger: _diagnosticLogger);

            _routeController = new RouteController(
                storage: _routeStorage,
                logger: _diagnosticLogger,
                savePerCharacter: _saveRoutePerCharacter!,
                arrivalRadius: _arrivalRadius!,
                autoGravePriority: _autoGravePriority!,
                removeDeathPinOnRetrieval: _removeDeathPinOnRetrieval!,
                removeDeathPinOnEmptyDeath: _removeDeathPinOnEmptyDeath!,
                maxWaypoints: _maxWaypoints!);

            GravePatches.Bind(_routeController, _diagnosticLogger, () => _enabled != null && _enabled.Value);

            var addWaypointBinding = new DualInputBinding("AddWaypoint", _addWaypointKbm!, _addWaypointGamepad!, _diagnosticLogger);
            var focusPanelBinding = new DualInputBinding("FocusPanel", _focusPanelKbm!, _focusPanelGamepad!, _diagnosticLogger);

            _mapInputController = new LargeMapInputController(
                _diagnosticLogger,
                _logRawMapInputs!,
                addWaypointBinding,
                focusPanelBinding);

            _mapInputController.AddWaypointRequested += OnAddWaypointRequested;

            MapPingSuppressionPatch.Bind(_mapInputController, _diagnosticLogger, () => _enabled != null && _enabled.Value);

            try
            {
                _harmony = new Harmony(PluginGuid);
                _harmony.PatchAll(typeof(Plugin).Assembly);
                MapFocusInputPatch.Apply(_harmony, _diagnosticLogger);
                _diagnosticLogger.Debug("Harmony patches applied cleanly.");
            }
            catch (System.Exception ex)
            {
                _diagnosticLogger.Error("Failed applying Harmony patches!", ex);
            }

            _hudRenderer = new RavenHudRenderer(_routeController, _hudConfig!, _diagnosticLogger);

            _toggleHudBinding = new DualInputBinding("ToggleHud", _toggleHudKbm!, _toggleHudGamepad!, _diagnosticLogger);

            var navUpBinding = TrackPanelBinding(new DualInputBinding("PanelNavigateUp", _navUpKbm!, _navUpGamepad!, _diagnosticLogger));
            var navDownBinding = TrackPanelBinding(new DualInputBinding("PanelNavigateDown", _navDownKbm!, _navDownGamepad!, _diagnosticLogger));
            var jumpStopBinding = TrackPanelBinding(new DualInputBinding("PanelJumpToStop", _jumpStopKbm!, _jumpStopGamepad!, _diagnosticLogger));
            var moveUpBinding = TrackPanelBinding(new DualInputBinding("PanelMoveUp", _moveUpKbm!, _moveUpGamepad!, _diagnosticLogger));
            var moveDownBinding = TrackPanelBinding(new DualInputBinding("PanelMoveDown", _moveDownKbm!, _moveDownGamepad!, _diagnosticLogger));
            var removeStopBinding = TrackPanelBinding(new DualInputBinding("PanelRemoveStop", _removeStopKbm!, _removeStopGamepad!, _diagnosticLogger));
            var clearRouteBinding = TrackPanelBinding(new DualInputBinding("PanelClearRoute", _clearRouteKbm!, _clearRouteGamepad!, _diagnosticLogger));
            var unfocusPanelBinding = TrackPanelBinding(new DualInputBinding("PanelUnfocus", _unfocusPanelKbm!, _unfocusPanelGamepad!, _diagnosticLogger));

            var panelConfig = new LargeMapRoutePanelConfig
            {
                ShowRoutePanel = _showRoutePanel!,
                ShowMapKeyGuides = _showMapKeyGuides!,
                PanelSide = _panelSide!,
                PanelScale = _panelScale!,
                AddWaypointBinding = _mapInputController.AddWaypointBinding,
                FocusPanelBinding = _mapInputController.FocusPanelBinding,
                NavigateUpBinding = navUpBinding,
                NavigateDownBinding = navDownBinding,
                JumpToStopBinding = jumpStopBinding,
                MoveUpBinding = moveUpBinding,
                MoveDownBinding = moveDownBinding,
                RemoveStopBinding = removeStopBinding,
                ClearRouteBinding = clearRouteBinding,
                UnfocusPanelBinding = unfocusPanelBinding
            };

            _routePanel = new LargeMapRoutePanel(_routeController, panelConfig, _diagnosticLogger);
            _mapPinManager = new RavenMapPinManager(_routeController, _diagnosticLogger);
            _mapInputController.FocusPanelRequested += OnFocusPanelRequested;
            _mapInputController.AttachPanelGuard(
                isPanelFocused: () => _routePanel != null && _routePanel.IsFocused,
                                                 isPointOverPanel: pos => _routePanel != null && _routePanel.IsScreenPointOverPanel(pos));

            MapFocusInputPatch.Bind(
                shouldBlockMapInput: () => _enabled != null && _enabled.Value && _routePanel != null && _routePanel.IsFocused,
                                    onBeforeMinimapUpdate: () => _enabled != null && _enabled.Value && _routePanel != null && _routePanel.HandlePreMinimapUpdate());

            _diagnosticLogger.Info($"{PluginName} v{PluginVersion} ready.");
        }

        private void Update()
        {
            _configReloader?.Tick();

            if (_enabled == null || !_enabled.Value)
            {
                _hudRenderer?.ForceHide();
                _routePanel?.ForceHide();
                _mapPinManager?.ClearAllPins();
                return;
            }

            _routeController?.Tick();
            _mapInputController?.Tick();
            PollHudToggleBinding();
            _hudRenderer?.Tick();
            _routePanel?.Tick();
            _mapPinManager?.Tick();
        }

        private DualInputBinding TrackPanelBinding(DualInputBinding binding)
        {
            _panelBindings.Add(binding);
            return binding;
        }

        private void OnFocusPanelRequested()
        {
            _routePanel?.ToggleFocus();
        }

        private void OnDestroy()
        {
            _toggleHudBinding?.Dispose();
            _toggleHudBinding = null;

            _hudRenderer?.Dispose();
            _hudRenderer = null;

            MapPingSuppressionPatch.Unbind();
            _configReloader = null;

            MapFocusInputPatch.Unbind();
            if (_mapInputController != null)
            {
                _mapInputController.AddWaypointRequested -= OnAddWaypointRequested;
                _mapInputController.Dispose();
                _mapInputController = null;
            }

            _routePanel?.Dispose();
            _routePanel = null;

            for (int i = 0; i < _panelBindings.Count; i++)
            {
                _panelBindings[i].Dispose();
            }
            _panelBindings.Clear();

            GravePatches.Unbind();
            _mapPinManager?.Dispose(); _mapPinManager = null;

            _routeController?.Dispose();
            _routeController = null;
            _routeStorage = null;

            _diagnosticLogger?.Info($"{PluginName} shutting down.");
            _diagnosticLogger?.Dispose();
            _diagnosticLogger = null;

            _harmony?.UnpatchSelf();
            _harmony = null;
        }

        private void OnAddWaypointRequested(Vector3 worldPos, string? pinName)
        {
            _routeController?.AppendStop(worldPos, pinName);
        }

        private void PollHudToggleBinding()
        {
            if (_toggleHudBinding == null || _hudConfig == null || IsGlobalTextInputActive())
            {
                return;
            }

            if (_toggleHudBinding.IsTriggered(out string scheme, out string chord))
            {
                bool nextState = !_hudConfig.ShowHud.Value;
                _hudConfig.ShowHud.Value = nextState;
                _configReloader?.SyncWriteTime();
                _diagnosticLogger?.Info($"[HUD] Toggled ShowHud -> {nextState} | Scheme={scheme} | Chord='{chord}'");
            }
        }

        private static bool IsGlobalTextInputActive()
        {
            if (TextInput.IsVisible() || Minimap.InTextInput() || Console.IsVisible())
            {
                return true;
            }

            return Chat.instance != null && Chat.instance.IsChatDialogWindowVisible();
        }

        private void BindConfig()
        {
            // [General]
            _enabled = Config.Bind(
                "General",
                "Enabled",
                true,
                "Master toggle for RavenRoute.");

            _saveRoutePerCharacter = Config.Bind(
                "General",
                "SaveRoutePerCharacter",
                true,
                "Save queues per world + character (true) or shared per world only (false).");

            // [Navigation]
            _arrivalRadius = Config.Bind(
                "Navigation",
                "ArrivalRadius",
                10.0f,
                new ConfigDescription(
                    "Horizontal distance in meters (X, Z) required to auto-advance to the next stop.",
                                      new AcceptableValueRange<float>(1.0f, 100.0f)));

            _maxWaypoints = Config.Bind(
                "Navigation",
                "MaxWaypoints",
                10,
                new ConfigDescription(
                    "Maximum number of user-added waypoints allowed in the queue (1 - 10). Grave waypoints and manual JSON edits can exceed this limit.",
                                      new AcceptableValueRange<int>(1, 10)));

            _autoGravePriority = Config.Bind(
                "Navigation",
                "AutoGravePriority",
                true,
                "Automatically insert tombstone location at index 0 upon death.");

            _removeDeathPinOnRetrieval = Config.Bind(
                "Navigation",
                "RemoveDeathPinOnRetrieval",
                true,
                "Remove the vanilla death skull pin when your grave is looted/retrieved.");

            _removeDeathPinOnEmptyDeath = Config.Bind(
                "Navigation",
                "RemoveDeathPinOnEmptyDeath",
                true,
                "Remove the vanilla death skull pin when you die and no tombstone is created.");

            // [Controls.HUD]
            _toggleHudKbm = Config.Bind(
                "Controls.HUD",
                "ToggleHudKeyboardMouse",
                "None",
                "Optional Keyboard/Mouse key or chord to toggle RavenRoute's HUD visibility (e.g. 'LeftAlt + H'). Set to 'None' to disable.");

            _toggleHudGamepad = Config.Bind(
                "Controls.HUD",
                "ToggleHudGamepad",
                "None",
                "Optional Gamepad button or chord to toggle RavenRoute's HUD visibility (e.g. 'JoyLTrigger + JoyDPadDown'). Set to 'None' to disable.");

            // [MapPanel]
            _showRoutePanel = Config.Bind(
                "MapPanel",
                "ShowRoutePanel",
                true,
                "Display the docked RavenRoute queue panel while the Large Map is open.");

            _showMapKeyGuides = Config.Bind(
                "MapPanel",
                "ShowMapKeyGuides",
                true,
                "Display dynamic control hints at the bottom of the Large Map.");

            _panelSide = Config.Bind(
                "MapPanel",
                "PanelSide",
                "Left",
                new ConfigDescription(
                    "Which side of the Large Map to dock the route panel.",
                    new AcceptableValueList<string>("Left", "Right")));

            _panelScale = Config.Bind(
                "MapPanel",
                "PanelScale",
                1.0f,
                new ConfigDescription(
                    "Scale multiplier for the docked Large Map route panel and bottom guide bar.",
                    new AcceptableValueRange<float>(0.6f, 1.8f)));

            // [Controls.RoutePanel]
            _navUpKbm = Config.Bind("Controls.RoutePanel", "NavigateUpKeyboardMouse", "UpArrow", "Select previous stop while the route panel is focused.");
            _navUpGamepad = Config.Bind("Controls.RoutePanel", "NavigateUpGamepad", "JoyDPadUp", "Select previous stop on gamepad while focused.");

            _navDownKbm = Config.Bind("Controls.RoutePanel", "NavigateDownKeyboardMouse", "DownArrow", "Select next stop while the route panel is focused.");
            _navDownGamepad = Config.Bind("Controls.RoutePanel", "NavigateDownGamepad", "JoyDPadDown", "Select next stop on gamepad while focused.");

            _jumpStopKbm = Config.Bind("Controls.RoutePanel", "JumpToStopKeyboardMouse", "Return", "Promote selected stop to active target #0 while focused.");
            _jumpStopGamepad = Config.Bind("Controls.RoutePanel", "JumpToStopGamepad", "JoyButtonA", "Promote selected stop to active target #0 on gamepad while focused.");

            _moveUpKbm = Config.Bind("Controls.RoutePanel", "MoveUpKeyboardMouse", "LeftArrow", "Move selected stop one slot earlier while focused.");
            _moveUpGamepad = Config.Bind("Controls.RoutePanel", "MoveUpGamepad", "JoyDPadLeft", "Move selected stop one slot earlier on gamepad while focused.");

            _moveDownKbm = Config.Bind("Controls.RoutePanel", "MoveDownKeyboardMouse", "RightArrow", "Move selected stop one slot later while focused.");
            _moveDownGamepad = Config.Bind("Controls.RoutePanel", "MoveDownGamepad", "JoyDPadRight", "Move selected stop one slot later on gamepad while focused.");

            _removeStopKbm = Config.Bind("Controls.RoutePanel", "RemoveStopKeyboardMouse", "Delete", "Delete selected stop while focused.");
            _removeStopGamepad = Config.Bind("Controls.RoutePanel", "RemoveStopGamepad", "JoyButtonX", "Delete selected stop on gamepad while focused.");

            _clearRouteKbm = Config.Bind("Controls.RoutePanel", "ClearRouteKeyboardMouse", "LeftShift + Delete", "Clear all stops while focused.");
            _clearRouteGamepad = Config.Bind("Controls.RoutePanel", "ClearRouteGamepad", "JoyButtonY", "Clear all stops on gamepad while focused.");

            _unfocusPanelKbm = Config.Bind("Controls.RoutePanel", "UnfocusPanelKeyboardMouse", "Escape", "Exit panel focus back to the Large Map without closing the map.");
            _unfocusPanelGamepad = Config.Bind("Controls.RoutePanel", "UnfocusPanelGamepad", "JoyButtonB", "Exit panel focus on gamepad without closing the map.");

            // [Audio], [HUD.Layout], [HUD.Colors]
            _hudConfig = new RavenHudConfig
            {
                PlayArrivalSound = Config.Bind(
                    "Audio",
                    "PlayArrivalSound",
                    false,
                    "Play a subtle audio cue when reaching a waypoint."),

                    ArrivalSoundVolume = Config.Bind(
                        "Audio",
                        "ArrivalSoundVolume",
                        0.5f,
                        new ConfigDescription(
                            "Volume multiplier (0.0 - 1.0) for the arrival cue.",
                                              new AcceptableValueRange<float>(0.0f, 1.0f))),

                                              ShowHud = Config.Bind(
                                                  "HUD.Layout",
                                                  "ShowHud",
                                                  true,
                                                  "Show the in-world directional pointer and queue when no menus are open."),

                                                  ShowPointer = Config.Bind(
                                                      "HUD.Layout",
                                                      "ShowPointer",
                                                      true,
                                                      "Toggle the raven wingtip directional pointer."),

                                                      ShowDistance = Config.Bind(
                                                          "HUD.Layout",
                                                          "ShowDistance",
                                                          true,
                                                          "Toggle live meter distance readout on the active target and upcoming stops."),

                                                          ShowDestinationName = Config.Bind(
                                                              "HUD.Layout",
                                                              "ShowDestinationName",
                                                              true,
                                                              "Toggle destination label on the active target and upcoming stops."),

                                                              ShowWaypointIcon = Config.Bind(
                                                                  "HUD.Layout",
                                                                  "ShowWaypointIcon",
                                                                  false,
                                                                  "Optional toggle to display a small waypoint icon next to the active destination."),

                                                                  UpcomingStopsCount = Config.Bind(
                                                                      "HUD.Layout",
                                                                      "UpcomingStopsCount",
                                                                      3,
                                                                      new ConfigDescription(
                                                                          "Number of upcoming stops (0 - 5) displayed beneath the active target.",
                                                                                            new AcceptableValueRange<int>(0, 5))),

                                                                                            HudPositionX = Config.Bind(
                                                                                                "HUD.Layout",
                                                                                                "HudPositionX",
                                                                                                0.5f,
                                                                                                new ConfigDescription(
                                                                                                    "Horizontal screen position (0.0 left - 1.0 right) for the entire HUD block.",
                                                                                                                      new AcceptableValueRange<float>(0.0f, 1.0f))),

                                                                                                                      HudPositionY = Config.Bind(
                                                                                                                          "HUD.Layout",
                                                                                                                          "HudPositionY",
                                                                                                                          0.90f,
                                                                                                                          new ConfigDescription(
                                                                                                                              "Vertical screen position (0.0 bottom - 1.0 top) for the entire HUD block.",
                                                                                                                                                new AcceptableValueRange<float>(0.0f, 1.0f))),

                                                                                                                                                HudScale = Config.Bind(
                                                                                                                                                    "HUD.Layout",
                                                                                                                                                    "HudScale",
                                                                                                                                                    1.0f,
                                                                                                                                                    new ConfigDescription(
                                                                                                                                                        "Global scale multiplier for the HUD block.",
                                                                                                                                                        new AcceptableValueRange<float>(0.5f, 2.5f))),

                                                                                                                                                        PointerSize = Config.Bind(
                                                                                                                                                            "HUD.Layout",
                                                                                                                                                            "PointerSize",
                                                                                                                                                            26,
                                                                                                                                                            new ConfigDescription(
                                                                                                                                                                "Size in pixels of the raven wingtip pointer.",
                                                                                                                                                                new AcceptableValueRange<int>(12, 96))),

                                                                                                                                                                PrimaryFontSize = Config.Bind(
                                                                                                                                                                    "HUD.Layout",
                                                                                                                                                                    "PrimaryFontSize",
                                                                                                                                                                    14,
                                                                                                                                                                    new ConfigDescription(
                                                                                                                                                                        "Font size in points for the active distance and destination row.",
                                                                                                                                                                        new AcceptableValueRange<int>(8, 36))),

                                                                                                                                                                        QueueFontSize = Config.Bind(
                                                                                                                                                                            "HUD.Layout",
                                                                                                                                                                            "QueueFontSize",
                                                                                                                                                                            12,
                                                                                                                                                                            new ConfigDescription(
                                                                                                                                                                                "Font size in points for the upcoming queued stops.",
                                                                                                                                                                                new AcceptableValueRange<int>(8, 28))),

                                                                                                                                                                                RowSpacing = Config.Bind(
                                                                                                                                                                                    "HUD.Layout",
                                                                                                                                                                                    "RowSpacing",
                                                                                                                                                                                    4,
                                                                                                                                                                                    new ConfigDescription(
                                                                                                                                                                                        "Vertical pixel spacing between pointer, active row, and queued rows.",
                                                                                                                                                                                        new AcceptableValueRange<int>(0, 24))),

                                                                                                                                                                                        ColumnSpacing = Config.Bind(
                                                                                                                                                                                            "HUD.Layout",
                                                                                                                                                                                            "ColumnSpacing",
                                                                                                                                                                                            8,
                                                                                                                                                                                            new ConfigDescription(
                                                                                                                                                                                                "Horizontal pixel spacing between distance and destination name.",
                                                                                                                                                                                                new AcceptableValueRange<int>(0, 32))),

                                                                                                                                                                                                PointerFillColor = Config.Bind(
                                                                                                                                                                                                    "HUD.Colors",
                                                                                                                                                                                                    "PointerFillColor",
                                                                                                                                                                                                    "#FFFFFFFF",
                                                                                                                                                                                                    "Hex RGBA color for the wingtip pointer interior (default: White)."),

                                                                                                                                                                                                    PointerOutlineColor = Config.Bind(
                                                                                                                                                                                                        "HUD.Colors",
                                                                                                                                                                                                        "PointerOutlineColor",
                                                                                                                                                                                                        "#E5B84BFF",
                                                                                                                                                                                                        "Hex RGBA color for the wingtip pointer border (default: Valheim Gold)."),

                                                                                                                                                                                                        PrimaryTextColor = Config.Bind(
                                                                                                                                                                                                            "HUD.Colors",
                                                                                                                                                                                                            "PrimaryTextColor",
                                                                                                                                                                                                            "#FFFFFFFF",
                                                                                                                                                                                                            "Hex RGBA color for the active target text."),

                                                                                                                                                                                                            QueueTextColor = Config.Bind(
                                                                                                                                                                                                                "HUD.Colors",
                                                                                                                                                                                                                "QueueTextColor",
                                                                                                                                                                                                                "#FFFFFFCC",
                                                                                                                                                                                                                "Hex RGBA color for the upcoming stops list."),

                                                                                                                                                                                                                ShowHudBackdrop = Config.Bind(
                                                                                                                                                                                                                    "HUD.Colors",
                                                                                                                                                                                                                    "ShowHudBackdrop",
                                                                                                                                                                                                                    false,
                                                                                                                                                                                                                    "Draw a translucent background panel behind the HUD stack."),

                                                                                                                                                                                                                    BackdropColor = Config.Bind(
                                                                                                                                                                                                                        "HUD.Colors",
                                                                                                                                                                                                                        "BackdropColor",
                                                                                                                                                                                                                        "#14110EB3",
                                                                                                                                                                                                                        "Hex RGBA color and transparency for the optional HUD backdrop.")
            };

            // [Diagnostics]
            _debugLogging = Config.Bind(
                "Diagnostics",
                "DebugLogging",
                false,
                "Emit verbose diagnostic events (Large Map transitions, reflection probes, queue snapshots, HUD visibility).");

            _writeDebugLogFile = Config.Bind(
                "Diagnostics",
                "WriteDebugLogFile",
                false,
                "Mirror RavenRoute log lines to BepInEx/config/RavenRoute/ravenroute-debug.log.");

            _logRawMapInputs = Config.Bind(
                "Diagnostics",
                "LogRawMapInputs",
                false,
                "Diagnostic probe: log raw ZInput gamepad buttons and KeyCode presses while the Large Map is open.");

            // [Controls.LargeMap]
            _addWaypointKbm = Config.Bind(
                "Controls.LargeMap",
                "AddWaypointKeyboardMouse",
                "LeftShift + Mouse2",
                "Keyboard/Mouse chord in Large Map mode to add cursor coordinate to the waypoint queue. Use 'None' to disable.");

            _addWaypointGamepad = Config.Bind(
                "Controls.LargeMap",
                "AddWaypointGamepad",
                "JoyLStick + JoyButtonX",
                "Gamepad chord in Large Map mode to add cursor coordinate to the waypoint queue. Supports ZInput names or Unity KeyCode.");

            _focusPanelKbm = Config.Bind(
                "Controls.LargeMap",
                "FocusPanelKeyboardMouse",
                "None",
                "Optional Keyboard/Mouse binding to focus the route panel for keyboard navigation. Mouse clicks on ▲/▼/X/Clear always work without focusing.");

            _focusPanelGamepad = Config.Bind(
                "Controls.LargeMap",
                "FocusPanelGamepad",
                "JoyRStick",
                "Gamepad binding in Large Map mode to toggle focus on the docked route panel (default: R3 / JoyRStick).");
        }
    }
}
