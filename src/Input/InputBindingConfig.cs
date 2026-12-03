using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using ValheimModShared;

namespace RavenRoute.Input
{
    /// <summary>
    /// Represents one atomic input token inside a chord:
    /// either a UnityEngine.KeyCode (keyboard, mouse, or JoystickButton*)
    /// or a Valheim ZInput logical button name (e.g. JoyLTrigger, JoyButtonA).
    /// </summary>
    public readonly struct BindingToken
    {
        public bool IsZInput { get; }
        public KeyCode Key { get; }
        public string ZInputName { get; }
        public string DisplayName { get; }

        public BindingToken(KeyCode key)
        {
            IsZInput = false;
            Key = key;
            ZInputName = string.Empty;
            DisplayName = key.ToString();
        }

        public BindingToken(string zInputName)
        {
            IsZInput = true;
            Key = KeyCode.None;
            ZInputName = zInputName;
            DisplayName = zInputName;
        }

        /// <summary>
        /// True while the token is currently held down (used for chord modifiers).
        /// </summary>
        public bool IsHeld()
        {
            if (IsZInput)
            {
                return SafeZInputButton(ZInputName, downOnly: false);
            }

            return UnityEngine.Input.GetKey(Key);
        }

        /// <summary>
        /// True only on the single frame the token transitions from up to down (used for the chord trigger).
        /// </summary>
        public bool IsDown()
        {
            if (IsZInput)
            {
                return SafeZInputButton(ZInputName, downOnly: true);
            }

            return UnityEngine.Input.GetKeyDown(Key);
        }

        private static bool SafeZInputButton(string name, bool downOnly)
        {
            if (ZInput.instance == null || string.IsNullOrEmpty(name))
            {
                return false;
            }

            try
            {
                return downOnly ? ZInput.GetButtonDown(name) : ZInput.GetButton(name);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Ordered input chord: zero or more held modifiers followed by one edge-triggered button/key.
    /// Example: "LeftShift + Mouse2" requires LeftShift held while Mouse2 is pressed.
    /// </summary>
    public sealed class InputChord
    {
        private static readonly char[] SplitSeparator = new[] { '+' };

        public static readonly InputChord Empty = new InputChord(Array.Empty<BindingToken>(), default, false, "None", "Unbound");

        public BindingToken[] Modifiers { get; }
        public BindingToken Trigger { get; }
        public bool IsBound { get; }
        public string DisplayText { get; }
        public string DiagnosticBreakdown { get; }

        private InputChord(
            BindingToken[] modifiers,
            BindingToken trigger,
            bool isBound,
            string displayText,
            string diagnosticBreakdown)
        {
            Modifiers = modifiers;
            Trigger = trigger;
            IsBound = isBound;
            DisplayText = displayText;
            DiagnosticBreakdown = diagnosticBreakdown;
        }

        /// <summary>
        /// Parses a '+'-separated binding string. Empty or "None" returns an unbound chord cleanly.
        /// Resolution order per token:
        /// 1. Explicit "ZInput:ButtonName" prefix -> forced ZInput logical button.
        /// 2. Valid non-numeric UnityEngine.KeyCode -> Unity legacy Input token.
        /// 3. Fallback -> Valheim ZInput logical button name (e.g. JoyLTrigger, JoyButtonX).
        /// </summary>
        public static InputChord Parse(string? rawValue, out string? note)
        {
            note = null;

            if (rawValue == null || string.IsNullOrWhiteSpace(rawValue))
            {
                return Empty;
            }

            string trimmed = rawValue.Trim();
            if (string.Equals(trimmed, "None", StringComparison.OrdinalIgnoreCase))
            {
                return Empty;
            }

            string[] parts = trimmed.Split(SplitSeparator, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                return Empty;
            }

            var tokens = new List<BindingToken>(parts.Length);
            var displayParts = new List<string>(parts.Length);
            var debugParts = new List<string>(parts.Length);

            for (int i = 0; i < parts.Length; i++)
            {
                string tokenText = parts[i].Trim();
                if (tokenText.Length == 0)
                {
                    continue;
                }

                // Allow explicit ZInput prefix if a user ever wants to disambiguate a token.
                if (tokenText.StartsWith("ZInput:", StringComparison.OrdinalIgnoreCase))
                {
                    string zName = tokenText.Substring("ZInput:".Length).Trim();
                    if (zName.Length == 0)
                    {
                        note = $"Ignored empty ZInput token in '{rawValue}'.";
                        continue;
                    }

                    tokens.Add(new BindingToken(zName));
                    displayParts.Add(zName);
                    debugParts.Add($"ZInput({zName})");
                    continue;
                }

                // Guard against numeric-only strings ("0", "42") matching arbitrary KeyCode integers.
                bool isPureNumber = int.TryParse(tokenText, out _);
                if (!isPureNumber && Enum.TryParse(tokenText, ignoreCase: true, out KeyCode parsedKey) && parsedKey != KeyCode.None)
                {
                    tokens.Add(new BindingToken(parsedKey));
                    displayParts.Add(parsedKey.ToString());
                    debugParts.Add($"KeyCode({parsedKey})");
                }
                else
                {
                    tokens.Add(new BindingToken(tokenText));
                    displayParts.Add(tokenText);
                    debugParts.Add($"ZInput({tokenText})");
                }
            }

            if (tokens.Count == 0)
            {
                note = $"Binding '{rawValue}' contained no usable tokens and was treated as unbound.";
                return Empty;
            }

            int modifierCount = tokens.Count - 1;
            var modifiers = modifierCount > 0 ? new BindingToken[modifierCount] : Array.Empty<BindingToken>();
            for (int i = 0; i < modifierCount; i++)
            {
                modifiers[i] = tokens[i];
            }

            BindingToken trigger = tokens[tokens.Count - 1];
            string display = string.Join(" + ", displayParts);
            string breakdown = string.Join(" + ", debugParts);

            return new InputChord(modifiers, trigger, true, display, breakdown);
        }

        /// <summary>
        /// Returns true on the exact frame the trigger is pressed while every modifier is held.
        /// </summary>
        public bool IsTriggered()
        {
            if (!IsBound)
            {
                return false;
            }

            for (int i = 0; i < Modifiers.Length; i++)
            {
                if (!Modifiers[i].IsHeld())
                {
                    return false;
                }
            }

            return Trigger.IsDown();
        }

        /// <summary>
        /// True when a modifier chord currently has all modifiers held, or a single-button
        /// binding is pressed this frame. Allows Harmony prefixes to cancel overlapping vanilla
        /// map actions (such as pings) regardless of Unity Update() execution order.
        /// </summary>
        public bool IsSuppressingVanillaAction()
        {
            if (!IsBound)
            {
                return false;
            }

            if (Modifiers.Length > 0)
            {
                for (int i = 0; i < Modifiers.Length; i++)
                {
                    if (!Modifiers[i].IsHeld())
                    {
                        return false;
                    }
                }

                return true;
            }

            return Trigger.IsDown();
        }

        /// <summary>
        /// Formats the chord into concise, player-friendly HUD/map prompt labels
        /// (e.g., "LeftShift + Mouse2" -> "LShift + MMB", "JoyLTrigger + JoyButtonA" -> "LT + A").
        /// </summary>
        public string FormatFriendly()
        {
            if (!IsBound)
            {
                return string.Empty;
            }

            var parts = new string[Modifiers.Length + 1];
            for (int i = 0; i < Modifiers.Length; i++)
            {
                parts[i] = FormatTokenFriendly(Modifiers[i].DisplayName);
            }

            parts[Modifiers.Length] = FormatTokenFriendly(Trigger.DisplayName);
            return string.Join(" + ", parts);
        }

        private static string FormatTokenFriendly(string raw)
        {
            switch (raw)
            {
                case "LeftShift": return "LShift";
                case "RightShift": return "RShift";
                case "LeftControl": return "LCtrl";
                case "RightControl": return "RCtrl";
                case "LeftAlt": return "LAlt";
                case "RightAlt": return "RAlt";
                case "Mouse0": return "LMB";
                case "Mouse1": return "RMB";
                case "Mouse2": return "MMB";
                case "Mouse3": return "Mouse4";
                case "Mouse4": return "Mouse5";
                case "Return": return "Enter";
                case "Escape": return "Esc";
                case "Delete": return "Del";
                case "Backspace": return "Bksp";
                case "UpArrow": return "↑";
                case "DownArrow": return "↓";
                case "LeftArrow": return "←";
                case "RightArrow": return "→";
                case "JoyButtonA":
                case "JoystickButton0": return "A";
                case "JoyButtonB":
                case "JoystickButton1": return "B";
                case "JoyButtonX":
                case "JoystickButton2": return "X";
                case "JoyButtonY":
                case "JoystickButton3": return "Y";
                case "JoyLBumper":
                case "JoyTabLeft":
                case "JoystickButton4": return "LB";
                case "JoyRBumper":
                case "JoyTabRight":
                case "JoystickButton5": return "RB";
                case "JoyLTrigger":
                case "JoyAltKeys": return "LT";
                case "JoyRTrigger": return "RT";
                case "JoyDPadUp": return "D-Pad ↑";
                case "JoyDPadDown": return "D-Pad ↓";
                case "JoyDPadLeft": return "D-Pad ←";
                case "JoyDPadRight": return "D-Pad →";
                case "JoyLStick": return "LS";
                case "JoyRStick": return "RS";
                case "JoyBack": return "Back";
                case "JoyStart": return "Start";
                default: return raw;
            }
        }
    }

    /// <summary>
    /// Pairs a Keyboard/Mouse ConfigEntry with a Gamepad ConfigEntry for a single mod action
    /// and re-parses automatically when either config entry changes at runtime.
    /// </summary>
    public sealed class DualInputBinding : IDisposable
    {
        private readonly ConfigEntry<string> _kbmEntry;
        private readonly ConfigEntry<string> _gamepadEntry;
        private readonly DiagnosticLogger _logger;
        private bool _disposed;

        public string ActionName { get; }
        public InputChord KeyboardMouseChord { get; private set; } = InputChord.Empty;
        public InputChord GamepadChord { get; private set; } = InputChord.Empty;

        public DualInputBinding(
            string actionName,
            ConfigEntry<string> kbmEntry,
            ConfigEntry<string> gamepadEntry,
            DiagnosticLogger logger)
        {
            ActionName = actionName;
            _kbmEntry = kbmEntry;
            _gamepadEntry = gamepadEntry;
            _logger = logger;

            _kbmEntry.SettingChanged += OnConfigChanged;
            _gamepadEntry.SettingChanged += OnConfigChanged;

            RebuildChords(logSummary: true);
        }

        /// <summary>
        /// Evaluates both KBM and Gamepad chords so hybrid setups (e.g., Steam Deck trackpad + buttons)
        /// work seamlessly without waiting for Valheim's active-device flag to flip.
        /// </summary>
        public bool IsTriggered(out string matchedScheme, out string matchedChord)
        {
            if (KeyboardMouseChord.IsTriggered())
            {
                matchedScheme = "KeyboardMouse";
                matchedChord = KeyboardMouseChord.DisplayText;
                return true;
            }

            if (GamepadChord.IsTriggered())
            {
                matchedScheme = "Gamepad";
                matchedChord = GamepadChord.DisplayText;
                return true;
            }

            matchedScheme = string.Empty;
            matchedChord = string.Empty;
            return false;
        }

        public bool IsSuppressingVanillaAction()
        {
            return KeyboardMouseChord.IsSuppressingVanillaAction() || GamepadChord.IsSuppressingVanillaAction();
        }

        /// <summary>
        /// Raised whenever either the KBM or Gamepad ConfigEntry changes so UI guides refresh live.
        /// </summary>
        public event Action? BindingChanged;

        /// <summary>
        /// Returns a clean prompt label for the currently active input device.
        /// </summary>
        public string GetFriendlyHint(bool preferGamepad)
        {
            InputChord primary = preferGamepad ? GamepadChord : KeyboardMouseChord;
            if (primary.IsBound)
            {
                return primary.FormatFriendly();
            }

            InputChord fallback = preferGamepad ? KeyboardMouseChord : GamepadChord;
            return fallback.IsBound ? fallback.FormatFriendly() : string.Empty;
        }

        private void OnConfigChanged(object? sender, EventArgs e)
        {
            RebuildChords(logSummary: true);
        }

        private void RebuildChords(bool logSummary)
        {
            KeyboardMouseChord = InputChord.Parse(_kbmEntry.Value, out string? kbmNote);
            GamepadChord = InputChord.Parse(_gamepadEntry.Value, out string? padNote);

            if (!string.IsNullOrEmpty(kbmNote))
            {
                _logger.Warn($"[{ActionName} KBM] {kbmNote}");
            }

            if (!string.IsNullOrEmpty(padNote))
            {
                _logger.Warn($"[{ActionName} Gamepad] {padNote}");
            }

            if (logSummary)
            {
                _logger.Debug(
                    $"Binding '{ActionName}' ready | KBM=[{KeyboardMouseChord.DiagnosticBreakdown}] | Gamepad=[{GamepadChord.DiagnosticBreakdown}]");
            }

            BindingChanged?.Invoke();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _kbmEntry.SettingChanged -= OnConfigChanged;
            _gamepadEntry.SettingChanged -= OnConfigChanged;
            _disposed = true;
        }
    }
}
