using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using SFS.UI;
using SFS.World;
using UnityEngine;
using ModLoader;
using ModLoader.Helpers;
using SFS.UI.ModGUI;
using Type = SFS.UI.ModGUI.Type;
using Button = SFS.UI.ModGUI.Button;

namespace SFSFlightProgram
{
    public enum AppLanguage
    {
        Indonesian = 0,
        English = 1
    }

    public static class Localization
    {
        const string PrefKey = "SFSFlightProgram_Language";
        public static AppLanguage Current { get; private set; } = AppLanguage.Indonesian;

        static Localization()
        {
            Load();
        }

        public static void Load()
        {
            int saved = PlayerPrefs.GetInt(PrefKey, 0);
            Current = saved == 1 ? AppLanguage.English : AppLanguage.Indonesian;
        }

        public static void Toggle()
        {
            Current = Current == AppLanguage.Indonesian ? AppLanguage.English : AppLanguage.Indonesian;
            PlayerPrefs.SetInt(PrefKey, (int)Current);
            PlayerPrefs.Save();
        }

        public static string T(string id, string en)
        {
            return Current == AppLanguage.Indonesian ? id : en;
        }
    }

    internal static class CompatLog
    {
        static readonly Dictionary<string, float> nextLogTimeByKey = new Dictionary<string, float>();

        public static void ErrorThrottled(string key, string context, Exception ex, float cooldownSeconds = 10f)
        {
            try
            {
                float now = Time.unscaledTime;
                if (!string.IsNullOrEmpty(key) &&
                    nextLogTimeByKey.TryGetValue(key, out float nextTime) &&
                    now < nextTime)
                {
                    return;
                }
                if (!string.IsNullOrEmpty(key))
                    nextLogTimeByKey[key] = now + Math.Max(0.5f, cooldownSeconds);

                Debug.LogError($"[SFSFlightProgram] {context}: {ex}");
            }
            catch { }
        }

        public static void WarnThrottled(string key, string message, float cooldownSeconds = 10f)
        {
            try
            {
                float now = Time.unscaledTime;
                if (!string.IsNullOrEmpty(key) &&
                    nextLogTimeByKey.TryGetValue(key, out float nextTime) &&
                    now < nextTime)
                {
                    return;
                }
                if (!string.IsNullOrEmpty(key))
                    nextLogTimeByKey[key] = now + Math.Max(0.5f, cooldownSeconds);

                Debug.LogWarning($"[SFSFlightProgram] {message}");
            }
            catch { }
        }

        public static void Info(string message)
        {
            try
            {
                Debug.Log($"[SFSFlightProgram] {message}");
            }
            catch { }
        }
    }

    public static class MouseInputHelper
    {
        static PropertyInfo mousePosProp;
        static PropertyInfo mouseScrollProp;
        static MethodInfo getMouseBtnDown;
        static MethodInfo getMouseBtn;
        static MethodInfo getMouseBtnUp;
        static MethodInfo getAxisMethod;

        static Func<Vector3> getMousePositionFn;
        static Func<Vector2> getMouseScrollDeltaFn;
        static Func<string, float> getAxisFn;
        static Func<int, bool> getMouseBtnDownFn;
        static Func<int, bool> getMouseBtnFn;
        static Func<int, bool> getMouseBtnUpFn;
        static PropertyInfo touchCountProp;
        static MethodInfo getTouchMethod;
        static PropertyInfo touchPhaseProp;
        static PropertyInfo touchPosProp;
        static bool initialized;

        static void Init()
        {
            if (initialized) return;
            initialized = true;

            System.Type inputType = AccessTools.TypeByName("UnityEngine.Input");
            if (inputType != null)
            {
                mousePosProp = AccessTools.Property(inputType, "mousePosition");
                mouseScrollProp = AccessTools.Property(inputType, "mouseScrollDelta");
                getMouseBtnDown = AccessTools.Method(inputType, "GetMouseButtonDown", new[] { typeof(int) });
                getMouseBtn = AccessTools.Method(inputType, "GetMouseButton", new[] { typeof(int) });
                getMouseBtnUp = AccessTools.Method(inputType, "GetMouseButtonUp", new[] { typeof(int) });
                getAxisMethod = AccessTools.Method(inputType, "GetAxis", new[] { typeof(string) });
                touchCountProp = AccessTools.Property(inputType, "touchCount");
                getTouchMethod = AccessTools.Method(inputType, "GetTouch", new[] { typeof(int) });
            }
            System.Type touchType = AccessTools.TypeByName("UnityEngine.Touch");
            if (touchType != null)
            {
                touchPhaseProp = AccessTools.Property(touchType, "phase");
                touchPosProp = AccessTools.Property(touchType, "position");
            }
            if (inputType != null)
            {
                try
                {
                    MethodInfo posGet = mousePosProp?.GetGetMethod(true);
                    if (posGet != null)
                        getMousePositionFn = (Func<Vector3>)Delegate.CreateDelegate(typeof(Func<Vector3>), posGet);
                }
                catch { }

                try
                {
                    MethodInfo scrollGet = mouseScrollProp?.GetGetMethod(true);
                    if (scrollGet != null)
                        getMouseScrollDeltaFn = (Func<Vector2>)Delegate.CreateDelegate(typeof(Func<Vector2>), scrollGet);
                }
                catch { }

                try
                {
                    if (getAxisMethod != null)
                        getAxisFn = (Func<string, float>)Delegate.CreateDelegate(typeof(Func<string, float>), getAxisMethod);
                }
                catch { }

                try
                {
                    if (getMouseBtnDown != null)
                        getMouseBtnDownFn = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), getMouseBtnDown);
                }
                catch { }

                try
                {
                    if (getMouseBtn != null)
                        getMouseBtnFn = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), getMouseBtn);
                }
                catch { }

                try
                {
                    if (getMouseBtnUp != null)
                        getMouseBtnUpFn = (Func<int, bool>)Delegate.CreateDelegate(typeof(Func<int, bool>), getMouseBtnUp);
                }
                catch { }
            }
        }

        public static int GetTouchCount()
        {
            Init();
            if (touchCountProp == null)
                return 0;
            try
            {
                return (int)touchCountProp.GetValue(null, null);
            }
            catch { return 0; }
        }

        static bool TryGetPrimaryTouch(out int phaseInt, out Vector2 pos)
        {
            phaseInt = -1;
            pos = Vector2.zero;
            if (!PlatformCompat.IsMobile || touchCountProp == null || getTouchMethod == null ||
                touchPhaseProp == null || touchPosProp == null)
            {
                return false;
            }
            try
            {
                int cnt = (int)touchCountProp.GetValue(null, null);
                if (cnt != 1) return false;
                object tObj = getTouchMethod.Invoke(null, new object[] { 0 });
                if (tObj == null) return false;
                phaseInt = Convert.ToInt32(touchPhaseProp.GetValue(tObj, null));
                pos = (Vector2)touchPosProp.GetValue(tObj, null);
                return true;
            }
            catch { return false; }
        }

        public static Vector2 MousePosition
        {
            get
            {
                Init();
                if (TryGetPrimaryTouch(out _, out Vector2 touchPos))
                    return touchPos;
                if (getMousePositionFn != null)
                {
                    Vector3 v = getMousePositionFn();
                    return new Vector2(v.x, v.y);
                }
                if (mousePosProp == null) return Vector2.zero;
                Vector3 fallback = (Vector3)mousePosProp.GetValue(null, null);
                return new Vector2(fallback.x, fallback.y);
            }
        }

        public static float GetMouseScrollY()
        {
            Init();
            try
            {
                if (getMouseScrollDeltaFn != null)
                {
                    Vector2 delta = getMouseScrollDeltaFn();
                    if (Mathf.Abs(delta.y) > 0.001f)
                        return delta.y;
                }
                else if (mouseScrollProp != null)
                {
                    Vector2 delta = (Vector2)mouseScrollProp.GetValue(null, null);
                    if (Mathf.Abs(delta.y) > 0.001f)
                        return delta.y;
                }

                if (getAxisFn != null)
                {
                    float axis = getAxisFn("Mouse ScrollWheel");
                    if (Mathf.Abs(axis) > 0.001f)
                        return axis * 10f;
                }
                else if (getAxisMethod != null)
                {
                    float axis = (float)getAxisMethod.Invoke(null, new object[] { "Mouse ScrollWheel" });
                    if (Mathf.Abs(axis) > 0.001f)
                        return axis * 10f;
                }
            }
            catch { }
            return 0f;
        }

        public static bool GetMouseDown(int btn = 0)
        {
            Init();
            if (btn == 0 && TryGetPrimaryTouch(out int phaseInt, out _) && phaseInt == 0)
                return true;
            if (getMouseBtnDownFn != null) return getMouseBtnDownFn(btn);
            return getMouseBtnDown != null && (bool)getMouseBtnDown.Invoke(null, new object[] { btn });
        }

        public static bool GetMouseHeld(int btn = 0)
        {
            Init();
            if (btn == 0 && TryGetPrimaryTouch(out int phaseInt, out _) && (phaseInt == 0 || phaseInt == 1 || phaseInt == 2))
                return true;
            if (getMouseBtnFn != null) return getMouseBtnFn(btn);
            return getMouseBtn != null && (bool)getMouseBtn.Invoke(null, new object[] { btn });
        }

        public static bool GetMouseUp(int btn = 0)
        {
            Init();
            if (btn == 0 && TryGetPrimaryTouch(out int phaseInt, out _) && (phaseInt == 3 || phaseInt == 4))
                return true;
            if (getMouseBtnUpFn != null) return getMouseBtnUpFn(btn);
            return getMouseBtnUp != null && (bool)getMouseBtnUp.Invoke(null, new object[] { btn });
        }
    }

    public class PartTargetSignature
    {
        public string PartName;
        public float RelX;
        public float RelY;
        public Component BuildPartRef;
    }

    public enum CommandType
    {
        SetThrottle,
        SmoothThrottle,
        WaitSeconds,
        ActivateStage,
        ActivateParts,
        LockPitch,
        SmoothPitchByAltitude,
        LockPrograde,
        LockRetrograde,
        UnlockSteering,
        AutoLandLandmark,
        SetRcsState,
        RcsThrust,
        WaitAltitudeAbove,
        WaitAltitudeBelow,
        WaitApoapsisAbove,
        WaitPeriapsisAbove,
        WaitReachApoapsis,
        WaitReachPeriapsis,
        MakeOrbit,
        WhenFuelBelow,
        WhenStageFuelBelow,
        IfFuelBelow,
        WhenAltitudeAbove,
        WhenAltitudeBelow,
        WhenApoapsisAbove,
        WhenPeriapsisAbove,
        WhenReachApoapsis,
        WhenReachPeriapsis,
        WaitSeparation,
        WhenSeparation,
        AutoSeparation,
        SuperHeavyCatch,
        StarshipCatch,
        MechazillaTowerLink,
        WaitLaunchWindow,
        TransferToOrbit,
        CaptureOrbit,
        RendezvousTarget,
        AutoDockPort,
        UndockBackAway
    }

    public enum AutoLandMode
    {
        Normal = 0,
        StarshipBellyflop = 1
    }

    public class FlightCommand
    {
        public CommandType Type;
        public float Value;
        public float Value2;
        public float Value3;
        public float Value4;
        public string TextParam = "";
        public List<PartTargetSignature> TargetParts;

        public List<FlightCommand> SubCommands = new List<FlightCommand>();
        public bool IsExpanded = true;

        public AutoLandMode GetAutoLandMode()
        {
            return Mathf.RoundToInt(Value2) == (int)AutoLandMode.StarshipBellyflop
                ? AutoLandMode.StarshipBellyflop
                : AutoLandMode.Normal;
        }

        public bool IsLogicBlock =>
            Type == CommandType.WhenFuelBelow ||
            Type == CommandType.WhenStageFuelBelow ||
            Type == CommandType.IfFuelBelow ||
            Type == CommandType.WhenAltitudeAbove ||
            Type == CommandType.WhenAltitudeBelow ||
            Type == CommandType.WhenApoapsisAbove ||
            Type == CommandType.WhenPeriapsisAbove ||
            Type == CommandType.WhenReachApoapsis ||
            Type == CommandType.WhenReachPeriapsis ||
            Type == CommandType.WhenSeparation ||
            Type == CommandType.AutoSeparation;

        public FlightCommand(
            CommandType type,
            float value = 0f,
            List<PartTargetSignature> targetParts = null,
            float value2 = 0f,
            float value3 = 0f,
            float value4 = 0f,
            string textParam = "")
        {
            Type = type;
            Value = value;
            Value2 = value2;
            Value3 = value3;
            Value4 = value4;
            TextParam = textParam ?? "";
            TargetParts = targetParts;
        }

        public ModIconId GetCategoryIconId()
        {
            switch (Type)
            {
                case CommandType.SetThrottle:
                case CommandType.SmoothThrottle:
                    return ModIconId.Throttle;
                case CommandType.WaitSeconds:
                    return ModIconId.Clock;
                case CommandType.ActivateStage:
                case CommandType.ActivateParts:
                case CommandType.AutoSeparation:
                case CommandType.WaitSeparation:
                case CommandType.WhenSeparation:
                    return ModIconId.StageSep;
                case CommandType.SmoothPitchByAltitude:
                    return ModIconId.SmoothPitch;
                case CommandType.LockPitch:
                case CommandType.LockPrograde:
                case CommandType.LockRetrograde:
                case CommandType.UnlockSteering:
                    return ModIconId.Pitch;
                case CommandType.AutoLandLandmark:
                    return GetAutoLandMode() == AutoLandMode.StarshipBellyflop
                        ? ModIconId.Bellyflop
                        : ModIconId.LandingTarget;
                case CommandType.SetRcsState:
                case CommandType.RcsThrust:
                    return ModIconId.Rcs;
                case CommandType.WaitAltitudeAbove:
                case CommandType.WaitAltitudeBelow:
                case CommandType.WhenAltitudeAbove:
                case CommandType.WhenAltitudeBelow:
                    return ModIconId.Altitude;
                case CommandType.WaitApoapsisAbove:
                case CommandType.WaitPeriapsisAbove:
                case CommandType.WaitReachApoapsis:
                case CommandType.WaitReachPeriapsis:
                case CommandType.MakeOrbit:
                case CommandType.WhenApoapsisAbove:
                case CommandType.WhenPeriapsisAbove:
                case CommandType.WhenReachApoapsis:
                case CommandType.WhenReachPeriapsis:
                    return ModIconId.Orbit;
                case CommandType.WhenFuelBelow:
                case CommandType.WhenStageFuelBelow:
                case CommandType.IfFuelBelow:
                    return ModIconId.Fuel;
                case CommandType.SuperHeavyCatch:
                case CommandType.StarshipCatch:
                case CommandType.MechazillaTowerLink:
                    return ModIconId.Catch;
                case CommandType.WaitLaunchWindow:
                case CommandType.TransferToOrbit:
                case CommandType.CaptureOrbit:
                    return ModIconId.Transfer;
                case CommandType.RendezvousTarget:
                case CommandType.AutoDockPort:
                case CommandType.UndockBackAway:
                    return ModIconId.Docking;
                default:
                    return ModIconId.Monitor;
            }
        }

        public string GetDisplayText()
        {
            switch (Type)
            {
                case CommandType.SetThrottle:
                    return $"Throttle -> {(int)(Value * 100)}%";
                case CommandType.SmoothThrottle:
                    return Localization.T(
                        $"Smooth Throttle -> {Value:0.#}% ({Value2:0.##} dtk)",
                        $"Smooth Throttle -> {Value:0.#}% ({Value2:0.##} s)");
                case CommandType.WaitSeconds:
                    return Localization.T(
                        $"Wait {Value:0.##} detik",
                        $"Wait {Value:0.##} sec");
                case CommandType.ActivateStage:
                    return "Activate Next Stage";
                case CommandType.ActivateParts:
                    return FormatPartsSummary();
                case CommandType.LockPitch:
                    string sign = Value > 0 ? "+" : "";
                    return Localization.T(
                        $"Pitch -> {sign}{Value:0.#}°",
                        $"Pitch -> {sign}{Value:0.#}°");
                case CommandType.SmoothPitchByAltitude:
                    string s1 = Value3 > 0 ? "+" : "";
                    string s2 = Value4 > 0 ? "+" : "";
                    return $"Pitch {FormatAltShort(Value)} -> {FormatAltShort(Value2)}: {s1}{Value3:0.#}° -> {s2}{Value4:0.#}°";
                case CommandType.LockPrograde:
                    return "Lock Prograde";
                case CommandType.LockRetrograde:
                    return "Lock Retrograde";
                case CommandType.UnlockSteering:
                    return "Unlock Steering";
                case CommandType.AutoLandLandmark:
                    string lm = string.IsNullOrWhiteSpace(TextParam) ? "Launchpad" : TextParam.Trim();
                    float td = Value > 0.1f ? Value : 2.5f;
                    string modePrefix = GetAutoLandMode() == AutoLandMode.StarshipBellyflop ? "Bellyflop Land" : "Auto Land";
                    return $"{modePrefix}: {lm} ({td:0.#} m/s)";
                case CommandType.SetRcsState:
                    return Value >= 0.5f ? "RCS -> ON" : "RCS -> OFF";
                case CommandType.RcsThrust:
                    string rcsDir = FormatRcsDirectionLabel(TextParam);
                    return Localization.T($"RCS {rcsDir} {Value:0.##} dtk", $"RCS {rcsDir} {Value:0.##} s");
                case CommandType.WaitAltitudeAbove:
                    return Localization.T($"Tunggu Alt di Atas {Value:0} m", $"Wait Alt Above {Value:0} m");
                case CommandType.WaitAltitudeBelow:
                    return Localization.T($"Tunggu Alt di Bawah {Value:0} m", $"Wait Alt Below {Value:0} m");
                case CommandType.WaitApoapsisAbove:
                    return Localization.T($"Tunggu Ap di Atas {Value:0} m", $"Wait Ap Above {Value:0} m");
                case CommandType.WaitPeriapsisAbove:
                    return Localization.T($"Tunggu Pe di Atas {Value:0} m", $"Wait Pe Above {Value:0} m");
                case CommandType.WaitReachApoapsis:
                    return Localization.T("Tunggu Apoapsis", "Wait for Apoapsis");
                case CommandType.WaitReachPeriapsis:
                    return Localization.T("Tunggu Periapsis", "Wait for Periapsis");
                case CommandType.MakeOrbit:
                    if (Value >= 0.5f)
                    {
                        string peStr = SfsReflectionHelper.FormatMeters(Value2);
                        return Localization.T(
                            $"Orbit ke Pe {peStr}",
                            $"Orbit to Pe {peStr}");
                    }
                    return Localization.T(
                        "Stabilkan Orbit",
                        "Circularize Orbit");
                case CommandType.WhenFuelBelow:
                    return Localization.T(
                        $"Saat Total Fuel di Bawah {Value:0.#}% ({SubCommands.Count})",
                        $"When Total Fuel Below {Value:0.#}% ({SubCommands.Count})");
                case CommandType.WhenStageFuelBelow:
                    return Localization.T(
                        $"Saat Stage Fuel di Bawah {Value:0.#}% ({SubCommands.Count})",
                        $"When Stage Fuel Below {Value:0.#}% ({SubCommands.Count})");
                case CommandType.IfFuelBelow:
                    return Localization.T(
                        $"Tunggu Total Fuel di Bawah {Value:0.#}% ({SubCommands.Count})",
                        $"Wait Total Fuel Below {Value:0.#}% ({SubCommands.Count})");
                case CommandType.WhenAltitudeAbove:
                    return Localization.T(
                        $"Saat Alt di Atas {Value:0} m ({SubCommands.Count})",
                        $"When Alt Above {Value:0} m ({SubCommands.Count})");
                case CommandType.WhenAltitudeBelow:
                    return Localization.T(
                        $"Saat Alt di Bawah {Value:0} m ({SubCommands.Count})",
                        $"When Alt Below {Value:0} m ({SubCommands.Count})");
                case CommandType.WhenApoapsisAbove:
                    return Localization.T(
                        $"Saat Ap di Atas {Value:0} m ({SubCommands.Count})",
                        $"When Ap Above {Value:0} m ({SubCommands.Count})");
                case CommandType.WhenPeriapsisAbove:
                    return Localization.T(
                        $"Saat Pe di Atas {Value:0} m ({SubCommands.Count})",
                        $"When Pe Above {Value:0} m ({SubCommands.Count})");
                case CommandType.WhenReachApoapsis:
                    return Localization.T(
                        $"Saat di Apoapsis ({SubCommands.Count})",
                        $"When at Apoapsis ({SubCommands.Count})");
                case CommandType.WhenReachPeriapsis:
                    return Localization.T(
                        $"Saat di Periapsis ({SubCommands.Count})",
                        $"When at Periapsis ({SubCommands.Count})");
                case CommandType.WaitSeparation:
                    return Localization.T("Tunggu Terpisah", "Wait for Separation");
                case CommandType.WhenSeparation:
                    return Localization.T(
                        $"Saat Terpisah ({SubCommands.Count})",
                        $"When Separated ({SubCommands.Count})");
                case CommandType.AutoSeparation:
                    return (SubCommands != null && SubCommands.Count > 0)
                        ? $"Auto Separation ({SubCommands.Count})"
                        : "Auto Separation";
                case CommandType.SuperHeavyCatch:
                {
                    bool isPad = Mathf.RoundToInt(Value4) != 0;
                    string tgt = isPad ? $"Pad @{Value:0.#}m" : (Value >= 0f ? $"Mechazilla Y+{Value:0.#}m" : $"Mechazilla Y{Value:0.#}m");
                    string offX = Mathf.Abs(Value2) > 0.05f ? $" X:{Value2:+0.#;-0.#}m" : "";
                    float spd = Value3 > 0.1f ? Value3 : 1.0f;
                    return $"Booster Catch: {tgt}{offX} ({spd:0.#} m/s)";
                }
                case CommandType.StarshipCatch:
                {
                    bool isPad = Mathf.RoundToInt(Value4) != 0;
                    string tgt = isPad ? $"Pad @{Value:0.#}m" : (Value >= 0f ? $"Mechazilla Y+{Value:0.#}m" : $"Mechazilla Y{Value:0.#}m");
                    string offX = Mathf.Abs(Value2) > 0.05f ? $" X:{Value2:+0.#;-0.#}m" : "";
                    float spd = Value3 > 0.1f ? Value3 : 1.0f;
                    return $"Starship Catch: {tgt}{offX} ({spd:0.#} m/s)";
                }
                case CommandType.MechazillaTowerLink:
                {
                    int armsCount = TargetParts != null ? TargetParts.Count : 0;
                    int act = Mathf.RoundToInt(Value3);
                    string actTxt = act == 1 ? "Stage" : (act == 2 ? "Anchor" : $"Arms({armsCount})");
                    return $"Mechazilla: {actTxt} X:{Value2:0.#} Y:{Value:0.#}";
                }
                case CommandType.WaitLaunchWindow:
                {
                    string tgt = string.IsNullOrWhiteSpace(TextParam) ? "?" : TextParam.Trim();
                    string lead = Value > 0.1f ? $" (T-{Value:0}s)" : "";
                    return $"Wait Window: {tgt}{lead}";
                }
                case CommandType.TransferToOrbit:
                {
                    string tgt = string.IsNullOrWhiteSpace(TextParam) ? "?" : TextParam.Trim();
                    string altTxt = Value > 100f ? FormatAltShort(Value) : "Auto Safe";
                    return $"Transfer -> {tgt} ({altTxt})";
                }
                case CommandType.CaptureOrbit:
                {
                    string altTxt = Value > 100f ? FormatAltShort(Value) : "Auto Safe";
                    return $"Capture Orbit ({altTxt})";
                }
                case CommandType.RendezvousTarget:
                {
                    string tgt = string.IsNullOrWhiteSpace(TextParam) ? "Auto Nearest" : TextParam.Trim();
                    float holdM = Value > 5f ? Value : 25f;
                    return $"Rendezvous: {tgt} ({holdM.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} m)";
                }
                case CommandType.AutoDockPort:
                {
                    string tgt = string.IsNullOrWhiteSpace(TextParam) ? "Auto Nearest" : TextParam.Trim();
                    return $"Auto Dock: {tgt}";
                }
                case CommandType.UndockBackAway:
                {
                    float sepM = Value > 2f ? Value : 25f;
                    return $"Undock & Back Away ({sepM.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} m)";
                }
                default:
                    return Localization.T("Blok", "Block");
            }
        }

        static string FormatRcsDirectionLabel(string dirCode)
        {
            string code = (dirCode ?? "").Trim().ToUpperInvariant();
            switch (code)
            {
                case "W": return Localization.T("Maju (W)", "Forward (W)");
                case "S": return Localization.T("Mundur (S)", "Backward (S)");
                case "A": return Localization.T("Kiri (A)", "Left (A)");
                case "D": return Localization.T("Kanan (D)", "Right (D)");
                default: return string.IsNullOrEmpty(code) ? "S" : code;
            }
        }

        static string FormatAltShort(float m)
        {
            if (Mathf.Abs(m) >= 1000f)
                return (m / 1000f).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " km";
            return m.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m";
        }

        public string GetShortTitle()
        {
            switch (Type)
            {
                case CommandType.WhenFuelBelow: return Localization.T($"Total Fuel < {Value:0.#}%", $"When Total Fuel Below {Value:0.#}%");
                case CommandType.WhenStageFuelBelow: return Localization.T($"Stage Fuel < {Value:0.#}%", $"When Stage Fuel Below {Value:0.#}%");
                case CommandType.IfFuelBelow: return Localization.T($"Tunggu Fuel < {Value:0.#}%", $"Wait Total Fuel Below {Value:0.#}%");
                case CommandType.WhenAltitudeAbove: return Localization.T($"Alt > {Value:0} m", $"When Alt Above {Value:0} m");
                case CommandType.WhenAltitudeBelow: return Localization.T($"Alt < {Value:0} m", $"When Alt Below {Value:0} m");
                case CommandType.WhenApoapsisAbove: return Localization.T($"Ap > {Value:0} m", $"When Ap Above {Value:0} m");
                case CommandType.WhenPeriapsisAbove: return Localization.T($"Pe > {Value:0} m", $"When Pe Above {Value:0} m");
                case CommandType.WhenReachApoapsis: return Localization.T("Saat di Apoapsis", "When at Apoapsis");
                case CommandType.WhenReachPeriapsis: return Localization.T("Saat di Periapsis", "When at Periapsis");
                case CommandType.WhenSeparation: return Localization.T("Saat Terpisah", "When Separated");
                case CommandType.AutoSeparation: return "Auto Separation";
                default: return GetDisplayText();
            }
        }

        string FormatPartsSummary()
        {
            if (TargetParts == null || TargetParts.Count == 0)
                return Localization.T("Activate Parts (Kosong)", "Activate Parts (Empty)");

            string firstRaw = TargetParts[0] != null ? (TargetParts[0].PartName ?? "") : "";
            string firstName = firstRaw.Replace("(Clone)", "").Trim();
            if (string.IsNullOrEmpty(firstName)) firstName = "Part";
            if (TargetParts.Count == 1)
                return $"Activate {firstName}";

            bool allSame = true;
            for (int i = 1; i < TargetParts.Count; i++)
            {
                string curRaw = TargetParts[i] != null ? (TargetParts[i].PartName ?? "") : "";
                if (!string.Equals(curRaw.Replace("(Clone)", "").Trim(), firstName, StringComparison.OrdinalIgnoreCase))
                {
                    allSame = false;
                    break;
                }
            }

            if (allSame)
                return $"Activate {TargetParts.Count}x {firstName}";

            return Localization.T(
                $"Activate {TargetParts.Count} Part ({firstName}...)",
                $"Activate {TargetParts.Count} Parts ({firstName}...)");
        }
    }

    public class CommandGroup
    {
        public string Name;
        public bool IsExpanded = true;
        public List<FlightCommand> Commands = new List<FlightCommand>();

        public CommandGroup(string name)
        {
            Name = name;
        }
    }

    public static class ProgramStorage
    {
        public static string CurrentProgramName = "Example";
        public static List<CommandGroup> Groups = new List<CommandGroup>();

        public static void EnsureDefaultGroup()
        {
            if (Groups.Count == 0)
                Groups.Add(new CommandGroup("Launch"));
        }

        public static int GetTotalCommandCount()
        {
            if (Groups == null) return 0;
            int count = 0;
            foreach (var g in Groups)
            {
                if (g == null || g.Commands == null) continue;
                foreach (var c in g.Commands)
                {
                    if (c == null) continue;
                    count++;
                    if (c.SubCommands != null)
                        count += c.SubCommands.Count;
                }
            }
            return count;
        }
    }

    public static class ProgramSaveManager
    {
        static string cachedSaveDirectory;

        public static string SaveDirectory
        {
            get
            {
                if (string.IsNullOrEmpty(cachedSaveDirectory))
                {
                    string dir = Path.Combine(Application.persistentDataPath, "SFSFlightPrograms");
                    if (!Directory.Exists(dir))
                        Directory.CreateDirectory(dir);
                    cachedSaveDirectory = dir;
                }
                return cachedSaveDirectory;
            }
        }

        public static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Program_1";
            string cleaned = raw.Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
                cleaned = cleaned.Replace(c, '_');
            return string.IsNullOrWhiteSpace(cleaned) ? "Program_1" : cleaned;
        }

        public static List<string> GetSavedProgramNames()
        {
            List<string> names = new List<string>();
            try
            {
                string[] files = Directory.GetFiles(SaveDirectory, "*.xml");
                Array.Sort(files, (a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
                foreach (string f in files)
                {
                    string stem = Path.GetFileNameWithoutExtension(f);
                    if (string.Equals(stem, "_LastBuildLinks", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(stem, "SFSFlightProgram_Links", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    names.Add(stem);
                }
            }
            catch { }
            return names;
        }

        public static bool SaveProgram(string rawName, out string savedName)
        {
            savedName = SanitizeFileName(rawName);
            try
            {
                XElement root = new XElement("FlightProgram", new XAttribute("version", "0.9.10"));
                foreach (var grp in ProgramStorage.Groups)
                {
                    XElement grpEl = new XElement("Group",
                        new XAttribute("name", grp.Name ?? "Group"),
                        new XAttribute("expanded", grp.IsExpanded));

                    foreach (var cmd in grp.Commands)
                        grpEl.Add(SerializeCommand(cmd));

                    root.Add(grpEl);
                }

                string path = Path.Combine(SaveDirectory, savedName + ".xml");
                new XDocument(root).Save(path);
                ProgramStorage.CurrentProgramName = savedName;
                return true;
            }
            catch
            {
                return false;
            }
        }

        static XElement SerializeCommand(FlightCommand cmd)
        {
            XElement el = new XElement("Command",
                new XAttribute("type", cmd.Type.ToString()),
                new XAttribute("value", cmd.Value.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("expanded", cmd.IsExpanded));

            if (Mathf.Abs(cmd.Value2) > 0.0001f)
                el.Add(new XAttribute("value2", cmd.Value2.ToString(CultureInfo.InvariantCulture)));
            if (Mathf.Abs(cmd.Value3) > 0.0001f)
                el.Add(new XAttribute("value3", cmd.Value3.ToString(CultureInfo.InvariantCulture)));
            if (Mathf.Abs(cmd.Value4) > 0.0001f)
                el.Add(new XAttribute("value4", cmd.Value4.ToString(CultureInfo.InvariantCulture)));
            if (!string.IsNullOrEmpty(cmd.TextParam))
                el.Add(new XAttribute("text", cmd.TextParam));

            if (cmd.TargetParts != null && cmd.TargetParts.Count > 0)
            {
                XElement partsEl = new XElement("Parts");
                foreach (var p in cmd.TargetParts)
                {
                    partsEl.Add(new XElement("Part",
                        new XAttribute("name", p.PartName ?? ""),
                        new XAttribute("relX", p.RelX.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("relY", p.RelY.ToString(CultureInfo.InvariantCulture))));
                }
                el.Add(partsEl);
            }

            if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
            {
                XElement subsEl = new XElement("SubCommands");
                foreach (var sub in cmd.SubCommands)
                    subsEl.Add(SerializeCommand(sub));
                el.Add(subsEl);
            }

            return el;
        }

        public static bool TryLoadProgramGroups(string programName, out List<CommandGroup> loadedGroups)
        {
            loadedGroups = null;
            try
            {
                string path = Path.Combine(SaveDirectory, SanitizeFileName(programName) + ".xml");
                if (!File.Exists(path)) return false;

                XDocument doc = XDocument.Load(path);
                XElement root = doc.Root;
                if (root == null) return false;

                List<CommandGroup> parsed = new List<CommandGroup>();
                foreach (XElement grpEl in root.Elements("Group"))
                {
                    string gName = (string)grpEl.Attribute("name") ?? "Group";
                    bool gExpanded = bool.TryParse((string)grpEl.Attribute("expanded"), out bool exp) ? exp : true;
                    CommandGroup grp = new CommandGroup(gName) { IsExpanded = gExpanded };

                    foreach (XElement cmdEl in grpEl.Elements("Command"))
                    {
                        FlightCommand cmd = DeserializeCommand(cmdEl);
                        if (cmd != null) grp.Commands.Add(cmd);
                    }
                    parsed.Add(grp);
                }

                loadedGroups = parsed;
                return true;
            }
            catch
            {
                loadedGroups = null;
                return false;
            }
        }

        public static bool LoadProgram(string programName)
        {
            if (!TryLoadProgramGroups(programName, out List<CommandGroup> loadedGroups) || loadedGroups == null)
                return false;

            ProgramStorage.Groups = loadedGroups;
            ProgramStorage.EnsureDefaultGroup();
            ProgramStorage.CurrentProgramName = SanitizeFileName(programName);
            RebindBuildPartReferences();
            return true;
        }

        static FlightCommand DeserializeCommand(XElement el)
        {
            string typeStr = (string)el.Attribute("type");
            if (!Enum.TryParse(typeStr, out CommandType cType))
                return null;

            float val = 0f, val2 = 0f, val3 = 0f, val4 = 0f;
            float.TryParse((string)el.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out val);
            float.TryParse((string)el.Attribute("value2"), NumberStyles.Float, CultureInfo.InvariantCulture, out val2);
            float.TryParse((string)el.Attribute("value3"), NumberStyles.Float, CultureInfo.InvariantCulture, out val3);
            float.TryParse((string)el.Attribute("value4"), NumberStyles.Float, CultureInfo.InvariantCulture, out val4);
            string textParam = (string)el.Attribute("text") ?? "";
            bool expanded = bool.TryParse((string)el.Attribute("expanded"), out bool exp) ? exp : true;

            List<PartTargetSignature> parts = null;
            XElement partsEl = el.Element("Parts");
            if (partsEl != null)
            {
                parts = new List<PartTargetSignature>();
                foreach (XElement pEl in partsEl.Elements("Part"))
                {
                    float rx = 0f, ry = 0f;
                    float.TryParse((string)pEl.Attribute("relX"), NumberStyles.Float, CultureInfo.InvariantCulture, out rx);
                    float.TryParse((string)pEl.Attribute("relY"), NumberStyles.Float, CultureInfo.InvariantCulture, out ry);
                    parts.Add(new PartTargetSignature
                    {
                        PartName = (string)pEl.Attribute("name") ?? "",
                        RelX = rx,
                        RelY = ry
                    });
                }
            }

            FlightCommand cmd = new FlightCommand(cType, val, parts, val2, val3, val4, textParam) { IsExpanded = expanded };

            XElement subsEl = el.Element("SubCommands");
            if (subsEl != null)
            {
                foreach (XElement subEl in subsEl.Elements("Command"))
                {
                    FlightCommand sub = DeserializeCommand(subEl);
                    if (sub != null) cmd.SubCommands.Add(sub);
                }
            }

            return cmd;
        }

        public static bool DeleteProgram(string programName)
        {
            try
            {
                string path = Path.Combine(SaveDirectory, SanitizeFileName(programName) + ".xml");
                if (File.Exists(path))
                {
                    File.Delete(path);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public const string PersistentLinksFileName = "_LastBuildLinks.xml";
        public const string BlueprintLinksFileName = "SFSFlightProgram_Links.xml";

        public static string PersistentLinksFilePath => Path.Combine(SaveDirectory, PersistentLinksFileName);

        public static bool SaveLinksToFile(string filePath, List<ProbeProgramLink> links)
        {
            if (string.IsNullOrEmpty(filePath)) return false;
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                XElement root = new XElement("ProbeLinks", new XAttribute("version", "1"));
                if (links != null)
                {
                    for (int i = 0; i < links.Count; i++)
                    {
                        ProbeProgramLink link = links[i];
                        if (link == null) continue;

                        string linkId = string.IsNullOrEmpty(link.LinkId)
                            ? Guid.NewGuid().ToString("N")
                            : link.LinkId;

                        XElement linkEl = new XElement("Link",
                            new XAttribute("linkId", linkId),
                            new XAttribute("partName", link.PartName ?? ""),
                            new XAttribute("relX", link.RelX.ToString(CultureInfo.InvariantCulture)),
                            new XAttribute("relY", link.RelY.ToString(CultureInfo.InvariantCulture)),
                            new XAttribute("programName", link.ProgramName ?? ""),
                            new XAttribute("startTrigger", link.StartTrigger.ToString()));

                        XElement groupsEl = new XElement("Groups");
                        if (link.ProgramGroups != null)
                        {
                            for (int g = 0; g < link.ProgramGroups.Count; g++)
                            {
                                CommandGroup grp = link.ProgramGroups[g];
                                if (grp == null) continue;

                                XElement grpEl = new XElement("Group",
                                    new XAttribute("name", grp.Name ?? "Group"),
                                    new XAttribute("expanded", grp.IsExpanded));

                                if (grp.Commands != null)
                                {
                                    for (int c = 0; c < grp.Commands.Count; c++)
                                    {
                                        FlightCommand cmd = grp.Commands[c];
                                        if (cmd != null)
                                            grpEl.Add(SerializeCommand(cmd));
                                    }
                                }

                                groupsEl.Add(grpEl);
                            }
                        }

                        linkEl.Add(groupsEl);
                        root.Add(linkEl);
                    }
                }

                new XDocument(root).Save(filePath);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static List<ProbeProgramLink> LoadLinksFromFile(string filePath)
        {
            List<ProbeProgramLink> loaded = new List<ProbeProgramLink>();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return loaded;

            try
            {
                XDocument doc = XDocument.Load(filePath);
                XElement root = doc.Root;
                if (root == null) return loaded;

                foreach (XElement linkEl in root.Elements("Link"))
                {
                    string linkId = (string)linkEl.Attribute("linkId");
                    if (string.IsNullOrEmpty(linkId))
                        linkId = Guid.NewGuid().ToString("N");

                    string partName = (string)linkEl.Attribute("partName") ?? "";
                    float relX = 0f;
                    float relY = 0f;
                    float.TryParse((string)linkEl.Attribute("relX"), NumberStyles.Float, CultureInfo.InvariantCulture, out relX);
                    float.TryParse((string)linkEl.Attribute("relY"), NumberStyles.Float, CultureInfo.InvariantCulture, out relY);
                    string programName = (string)linkEl.Attribute("programName") ?? "";
                    string triggerStr = (string)linkEl.Attribute("startTrigger");
                    ProbeStartTrigger startTrigger = ProbeStartTrigger.OnLaunch;
                    if (!string.IsNullOrEmpty(triggerStr) &&
                        Enum.TryParse(triggerStr, true, out ProbeStartTrigger parsedTrigger))
                    {
                        startTrigger = parsedTrigger;
                    }

                    List<CommandGroup> parsedGroups = new List<CommandGroup>();
                    XElement groupsEl = linkEl.Element("Groups");
                    if (groupsEl != null)
                    {
                        foreach (XElement grpEl in groupsEl.Elements("Group"))
                        {
                            string gName = (string)grpEl.Attribute("name") ?? "Group";
                            bool gExpanded = bool.TryParse((string)grpEl.Attribute("expanded"), out bool exp) ? exp : true;
                            CommandGroup grp = new CommandGroup(gName) { IsExpanded = gExpanded };

                            foreach (XElement cmdEl in grpEl.Elements("Command"))
                            {
                                FlightCommand cmd = DeserializeCommand(cmdEl);
                                if (cmd != null) grp.Commands.Add(cmd);
                            }

                            parsedGroups.Add(grp);
                        }
                    }

                    if (ProbeLinkManager.CountCommands(parsedGroups) == 0 && !string.IsNullOrWhiteSpace(programName))
                    {
                        if (TryLoadProgramGroups(programName, out List<CommandGroup> fallbackGroups) && fallbackGroups != null)
                            parsedGroups = fallbackGroups;
                    }

                    loaded.Add(new ProbeProgramLink
                    {
                        LinkId = linkId,
                        PartName = partName,
                        RelX = relX,
                        RelY = relY,
                        ProgramName = programName,
                        ProgramGroups = parsedGroups,
                        StartTrigger = startTrigger,
                        BuildPartRef = null
                    });
                }
            }
            catch
            {
                return new List<ProbeProgramLink>();
            }

            return loaded;
        }

        public static void RebindBuildPartReferences()
        {
            try
            {
                List<Component> buildParts = SfsReflectionHelper.GetAllBuildParts();
                if (buildParts.Count == 0) return;

                float minX = float.MaxValue, minY = float.MaxValue;
                foreach (var p in buildParts)
                {
                    if (p == null) continue;
                    Vector3 pos = p.transform.localPosition;
                    if (pos.x < minX) minX = pos.x;
                    if (pos.y < minY) minY = pos.y;
                }

                if (minX == float.MaxValue) return;

                foreach (var grp in ProgramStorage.Groups)
                    RebindCommandList(grp.Commands, buildParts, minX, minY);
            }
            catch { }
        }

        static void RebindCommandList(List<FlightCommand> cmds, List<Component> buildParts, float minX, float minY)
        {
            if (cmds == null || buildParts == null) return;
            foreach (var cmd in cmds)
            {
                if (cmd == null) continue;
                if (cmd.TargetParts != null)
                {
                    foreach (var sig in cmd.TargetParts)
                    {
                        if (sig == null) continue;
                        try
                        {
                            string sigNorm = (sig.PartName ?? "").Replace("(Clone)", "").Trim();
                            if (string.IsNullOrEmpty(sigNorm))
                            {
                                sig.BuildPartRef = null;
                                continue;
                            }

                            Component best = null;
                            float bestDist = 0.6f;
                            foreach (var bp in buildParts)
                            {
                                try
                                {
                                    if (bp == null || bp.transform == null) continue;
                                    string bpNorm = (bp.name ?? "").Replace("(Clone)", "").Trim();
                                    if (!string.Equals(bpNorm, sigNorm, StringComparison.OrdinalIgnoreCase)) continue;
                                    Vector3 pos = bp.transform.localPosition;
                                    float dx = (pos.x - minX) - sig.RelX;
                                    float dy = (pos.y - minY) - sig.RelY;
                                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                                    if (!float.IsNaN(dist) && !float.IsInfinity(dist) && dist < bestDist)
                                    {
                                        bestDist = dist;
                                        best = bp;
                                    }
                                }
                                catch { continue; }
                            }
                            sig.BuildPartRef = best;
                        }
                        catch { continue; }
                    }
                }
                if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
                    RebindCommandList(cmd.SubCommands, buildParts, minX, minY);
            }
        }
    }

    public static class SfsReflectionHelper
    {
        public struct LandmarkInfo
        {
            public string Name;
            public double AngleRadians;
        }

        public static object GetMember(object obj, string name)
        {
            if (obj == null) return null;
            System.Type t = obj.GetType();
            var f = AccessTools.Field(t, name);
            if (f != null) return f.GetValue(obj);
            var p = AccessTools.Property(t, name);
            if (p != null) return p.GetValue(obj, null);
            return null;
        }

        public static bool TryReadDouble(object raw, out double result)
        {
            result = 0;
            if (raw == null) return false;
            if (raw is double d) { result = d; return true; }
            if (raw is float f) { result = f; return true; }
            if (raw is int i) { result = i; return true; }

            object inner = GetMember(raw, "Value");
            if (inner != null && inner != raw)
                return TryReadDouble(inner, out result);

            return false;
        }

        public static bool TryReadBool(object raw, out bool result)
        {
            result = false;
            if (raw == null) return false;
            if (raw is bool b) { result = b; return true; }

            object inner = GetMember(raw, "Value");
            if (inner != null && inner != raw)
                return TryReadBool(inner, out result);

            return false;
        }

        public static string FormatMeters(double meters)
        {
            if (double.IsInfinity(meters) || double.IsNaN(meters))
                return "Escape";
            double abs = Math.Abs(meters);
            if (abs >= 10000.0)
                return (meters / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km";
            if (abs >= 1000.0)
                return (meters / 1000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " km";
            return meters.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " m";
        }

        public static double WrapAngleRadians(double rad)
        {
            while (rad > Math.PI) rad -= 2.0 * Math.PI;
            while (rad < -Math.PI) rad += 2.0 * Math.PI;
            return rad;
        }

        public static string GetPlanetName(SFS.WorldBase.Planet planet)
        {
            if (planet == null) return "";
            try
            {
                if (!string.IsNullOrEmpty(planet.codeName))
                    return planet.codeName;
                if (planet.DisplayName != null)
                {
                    string disp = (string)planet.DisplayName;
                    if (!string.IsNullOrEmpty(disp))
                        return disp;
                }
                return planet.ToString() ?? "";
            }
            catch
            {
                return "";
            }
        }

        public static double GetPlanetGravityAtRadius(SFS.WorldBase.Planet planet, double r, double planetRadius)
        {
            if (planet == null) return 9.8;
            try
            {
                if (!double.IsNaN(r) && !double.IsInfinity(r) && r > 0.0)
                {
                    double gAtR = planet.GetGravity(r);
                    if (!double.IsNaN(gAtR) && !double.IsInfinity(gAtR) && gAtR > 0.0)
                        return gAtR;
                }

                if (planet.data != null && planet.data.basics != null)
                {
                    double baseGrav = planet.data.basics.gravity;
                    if (!double.IsNaN(baseGrav) && !double.IsInfinity(baseGrav) && baseGrav > 0.0)
                    {
                        double safeR = !double.IsNaN(r) && !double.IsInfinity(r) ? Math.Max(1.0, r) : 1.0;
                        double safePr = !double.IsNaN(planetRadius) && !double.IsInfinity(planetRadius) && planetRadius > 0.0 ? planetRadius : safeR;
                        double ratio = safePr / safeR;
                        double gScaled = baseGrav * ratio * ratio;
                        if (!double.IsNaN(gScaled) && !double.IsInfinity(gScaled) && gScaled > 0.0)
                            return gScaled;
                    }
                }
            }
            catch { }
            return 9.8;
        }

        public static bool PlanetHasWater(SFS.WorldBase.Planet planet)
        {
            try
            {
                return planet != null && planet.data != null && planet.data.hasWater;
            }
            catch
            {
                return false;
            }
        }

        public static double GetTerrainHeightAtAngle(SFS.WorldBase.Planet planet, double angleRadians)
        {
            if (planet == null || double.IsNaN(angleRadians) || double.IsInfinity(angleRadians))
                return 0.0;
            try
            {
                if (planet.data == null || planet.data.terrain == null)
                    return 0.0;
                bool hasWater = PlanetHasWater(planet);
                double h = planet.GetTerrainHeightAtAngle(angleRadians, hasWater);
                if (!double.IsNaN(h) && !double.IsInfinity(h))
                    return hasWater ? Math.Max(0.0, h) : h;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("PlanetTerrainHeight", "GetTerrainHeightAtAngle error", ex);
            }
            return 0.0;
        }

        public static double GetTerrainSlopeDegrees(SFS.WorldBase.Planet planet, Double2 globalPos, Double2 localUp)
        {
            if (planet == null) return 0.0;
            try
            {
                if (planet.data == null || planet.data.terrain == null)
                    return 0.0;
                Double2 n = planet.GetTerrainNormal(globalPos);
                double nMag = n.magnitude;
                double uMag = localUp.magnitude;
                if (!double.IsNaN(nMag) && !double.IsInfinity(nMag) &&
                    !double.IsNaN(uMag) && !double.IsInfinity(uMag) &&
                    nMag > 1e-6 && uMag > 1e-6)
                {
                    double cosA = Math.Max(-1.0, Math.Min(1.0, (n.x * localUp.x + n.y * localUp.y) / (nMag * uMag)));
                    double deg = Math.Acos(cosA) * (180.0 / Math.PI);
                    if (!double.IsNaN(deg) && !double.IsInfinity(deg))
                        return Math.Max(0.0, Math.Min(35.0, deg));
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("PlanetTerrainSlope", "GetTerrainSlopeDegrees error", ex);
            }
            return 0.0;
        }

        static double ComputeLandmarkCenterDegrees(SFS.World.Maps.LandmarkData ld)
        {
            if (ld == null) return 0.0;
            double start = ld.startAngle;
            double end = ld.endAngle;
            if (double.IsNaN(start) || double.IsNaN(end) || double.IsInfinity(start) || double.IsInfinity(end))
            {
                double c = ld.Center;
                return (!double.IsNaN(c) && !double.IsInfinity(c)) ? c : 0.0;
            }

            double span = end - start;
            if (span < 0.0) span += 360.0;
            double mid = start + span * 0.5;
            while (mid >= 360.0) mid -= 360.0;
            while (mid < 0.0) mid += 360.0;
            return (!double.IsNaN(mid) && !double.IsInfinity(mid)) ? mid : 0.0;
        }

        public static void GetPlanetAtmosphereInfo(SFS.WorldBase.Planet planet, out bool hasAtmosphere, out double atmosphereHeight)
        {
            hasAtmosphere = false;
            atmosphereHeight = 0.0;
            if (planet == null || planet.data == null) return;
            try
            {
                if (planet.data.hasAtmospherePhysics && planet.data.atmospherePhysics != null)
                {
                    hasAtmosphere = planet.HasAtmospherePhysics;
                    double atmoH = planet.AtmosphereHeightPhysics;
                    if (!double.IsNaN(atmoH) && !double.IsInfinity(atmoH) && atmoH > 0.0)
                        atmosphereHeight = atmoH;
                    else
                        hasAtmosphere = false;
                }
            }
            catch (Exception ex)
            {
                hasAtmosphere = false;
                atmosphereHeight = 0.0;
                CompatLog.ErrorThrottled("PlanetAtmoInfo", "GetPlanetAtmosphereInfo error", ex);
            }
        }

        public static List<LandmarkInfo> GetPlanetLandmarks(SFS.WorldBase.Planet planet)
        {
            List<LandmarkInfo> list = new List<LandmarkInfo>();
            if (planet == null) return list;

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                if (planet.landmarks != null)
                {
                    for (int i = 0; i < planet.landmarks.Length; i++)
                    {
                        try
                        {
                            var lm = planet.landmarks[i];
                            if (lm == null || lm.data == null) continue;

                            string lmName = "";
                            try
                            {
                                if (lm.displayName != null)
                                    lmName = ((string)lm.displayName ?? "").Trim();
                            }
                            catch { }
                            if (string.IsNullOrEmpty(lmName))
                                lmName = (lm.data.name ?? "").Trim();
                            if (string.IsNullOrEmpty(lmName))
                                lmName = (lm.name ?? "").Trim();

                            double angleRad = ComputeLandmarkCenterDegrees(lm.data) * Math.PI / 180.0;
                            if (!double.IsNaN(angleRad) && !double.IsInfinity(angleRad) &&
                                !string.IsNullOrEmpty(lmName) && seen.Add(lmName))
                            {
                                list.Add(new LandmarkInfo
                                {
                                    Name = lmName,
                                    AngleRadians = angleRad
                                });
                            }
                        }
                        catch { continue; }
                    }
                }

                if (planet.data != null && planet.data.landmarks != null)
                {
                    var dataList = planet.data.landmarks;
                    for (int i = 0; i < dataList.Count; i++)
                    {
                        try
                        {
                            var ld = dataList[i];
                            if (ld == null) continue;
                            string lmName = (ld.name ?? "").Trim();
                            double angleRad = ComputeLandmarkCenterDegrees(ld) * Math.PI / 180.0;
                            if (!double.IsNaN(angleRad) && !double.IsInfinity(angleRad) &&
                                !string.IsNullOrEmpty(lmName) && seen.Add(lmName))
                            {
                                list.Add(new LandmarkInfo
                                {
                                    Name = lmName,
                                    AngleRadians = angleRad
                                });
                            }
                        }
                        catch { continue; }
                    }
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("PlanetLandmarks", "GetPlanetLandmarks error", ex);
            }

            return list;
        }

        public static bool TryResolveLandmark(
            Rocket rocket,
            string queryName,
            double savedLaunchpadAngleRad,
            string savedLaunchPlanetName,
            bool launchpadCaptured,
            out string resolvedName,
            out double targetAngleRad,
            out double targetTerrainHeight)
        {
            resolvedName = "Surface";
            targetAngleRad = Math.PI * 0.5;
            targetTerrainHeight = 0.0;

            if (rocket == null || rocket.location == null) return false;

            Location loc;
            try
            {
                loc = rocket.location.Value;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("ResolveLandmarkLoc", "TryResolveLandmark rocket.location error", ex);
                return false;
            }

            SFS.WorldBase.Planet planet = loc.planet;
            double rocketAngleRad = (!double.IsNaN(loc.position.x) && !double.IsNaN(loc.position.y) &&
                                     !double.IsInfinity(loc.position.x) && !double.IsInfinity(loc.position.y) &&
                                     loc.position.sqrMagnitude > 1e-6)
                ? Math.Atan2(loc.position.y, loc.position.x)
                : Math.PI * 0.5;
            string currentPlanetName = GetPlanetName(planet);
            string q = (queryName ?? "").Trim();

            List<LandmarkInfo> landmarks = GetPlanetLandmarks(planet);

            if (string.IsNullOrEmpty(q) ||
                q.Equals("Launchpad", StringComparison.OrdinalIgnoreCase) ||
                q.Equals("Space Center", StringComparison.OrdinalIgnoreCase) ||
                q.Equals("RTLS", StringComparison.OrdinalIgnoreCase))
            {
                bool hasSpaceCenterPad = false;
                double scPadAngleRad = Math.PI * 0.5;
                double scPadHeight = 0.0;
                try
                {
                    var spaceCenter = SFS.Base.planetLoader != null ? SFS.Base.planetLoader.spaceCenter : null;
                    if (spaceCenter != null && planet != null && spaceCenter.Planet != null && spaceCenter.Planet == planet)
                    {
                        Location padLoc = spaceCenter.LaunchPadLocation;
                        if (!double.IsNaN(padLoc.position.x) && !double.IsNaN(padLoc.position.y) &&
                            !double.IsInfinity(padLoc.position.x) && !double.IsInfinity(padLoc.position.y) &&
                            padLoc.position.sqrMagnitude > 1.0)
                        {
                            scPadAngleRad = Math.Atan2(padLoc.position.y, padLoc.position.x);
                            double rawPadH = (!double.IsNaN(padLoc.Height) && !double.IsInfinity(padLoc.Height)) ? padLoc.Height : 0.0;
                            scPadHeight = Math.Max(Math.Max(0.0, rawPadH), GetTerrainHeightAtAngle(planet, scPadAngleRad));
                            hasSpaceCenterPad = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("SpaceCenterPad", "TryResolveLandmark spaceCenter error", ex);
                }

                bool hasCapturedPad = launchpadCaptured &&
                                      !double.IsNaN(savedLaunchpadAngleRad) &&
                                      !double.IsInfinity(savedLaunchpadAngleRad) &&
                                      !string.IsNullOrEmpty(savedLaunchPlanetName) &&
                                      currentPlanetName.Equals(savedLaunchPlanetName, StringComparison.OrdinalIgnoreCase);
                if (hasCapturedPad)
                {
                    double planetR = (planet != null && !double.IsNaN(planet.Radius) && !double.IsInfinity(planet.Radius) && planet.Radius > 1.0)
                        ? planet.Radius
                        : 315000.0;
                    double arcDist = hasSpaceCenterPad
                        ? Math.Abs(WrapAngleRadians(savedLaunchpadAngleRad - scPadAngleRad)) * planetR
                        : 0.0;
                    if (!hasSpaceCenterPad || arcDist <= 150.0)
                    {
                        resolvedName = "Launchpad";
                        targetAngleRad = savedLaunchpadAngleRad;
                        double terrH = GetTerrainHeightAtAngle(planet, savedLaunchpadAngleRad);
                        targetTerrainHeight = hasSpaceCenterPad ? Math.Max(scPadHeight, terrH) : terrH;
                        return true;
                    }
                }

                if (hasSpaceCenterPad)
                {
                    resolvedName = "Launchpad";
                    targetAngleRad = scPadAngleRad;
                    targetTerrainHeight = scPadHeight;
                    return true;
                }

                foreach (var lm in landmarks)
                {
                    if (string.IsNullOrEmpty(lm.Name)) continue;
                    if (lm.Name.IndexOf("Launchpad", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        lm.Name.IndexOf("Space Center", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        resolvedName = lm.Name;
                        targetAngleRad = lm.AngleRadians;
                        targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                        return true;
                    }
                }

                resolvedName = "Launchpad (90°)";
                targetAngleRad = Math.PI * 0.5;
                targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                return true;
            }

            if (q.Equals("Nearest", StringComparison.OrdinalIgnoreCase) ||
                q.Equals("Terdekat", StringComparison.OrdinalIgnoreCase))
            {
                if (landmarks.Count > 0)
                {
                    LandmarkInfo best = landmarks[0];
                    double bestDiff = double.MaxValue;
                    foreach (var lm in landmarks)
                    {
                        double diff = Math.Abs(WrapAngleRadians(rocketAngleRad - lm.AngleRadians));
                        if (diff < bestDiff)
                        {
                            bestDiff = diff;
                            best = lm;
                        }
                    }
                    resolvedName = string.IsNullOrEmpty(best.Name) ? "Landmark" : best.Name;
                    targetAngleRad = best.AngleRadians;
                    targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                    return true;
                }

                resolvedName = Localization.T("Permukaan Bawah", "Ground Below");
                targetAngleRad = rocketAngleRad;
                targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                return true;
            }

            foreach (var lm in landmarks)
            {
                if (string.IsNullOrEmpty(lm.Name)) continue;
                if (lm.Name.Equals(q, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedName = lm.Name;
                    targetAngleRad = lm.AngleRadians;
                    targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                    return true;
                }
            }

            foreach (var lm in landmarks)
            {
                if (string.IsNullOrEmpty(lm.Name)) continue;
                if (lm.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    resolvedName = lm.Name;
                    targetAngleRad = lm.AngleRadians;
                    targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                    return true;
                }
            }

            string numericRaw = q.Replace("°", "").Replace(',', '.').Trim();
            if (double.TryParse(numericRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double customDeg) &&
                !double.IsNaN(customDeg) && !double.IsInfinity(customDeg))
            {
                resolvedName = $"Angle {customDeg:0.#}°";
                targetAngleRad = customDeg * Math.PI / 180.0;
                targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                return true;
            }

            if (landmarks.Count > 0)
            {
                LandmarkInfo best = landmarks[0];
                double bestDiff = double.MaxValue;
                foreach (var lm in landmarks)
                {
                    double diff = Math.Abs(WrapAngleRadians(rocketAngleRad - lm.AngleRadians));
                    if (diff < bestDiff)
                    {
                        bestDiff = diff;
                        best = lm;
                    }
                }
                resolvedName = string.IsNullOrEmpty(best.Name) ? "Landmark" : best.Name;
                targetAngleRad = best.AngleRadians;
                targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                return true;
            }

            resolvedName = Localization.T("Permukaan", "Surface");
            targetAngleRad = rocketAngleRad;
            targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
            return true;
        }

        public static void ComputeOrbitalElements(
            double rx,
            double ry,
            double vx,
            double vy,
            double r,
            double planetRadius,
            double gAtR,
            out double apoapsis,
            out double periapsis)
        {
            double altitude = r - planetRadius;
            double mu = gAtR * r * r;
            if (mu <= 0.0 || r < 1.0)
            {
                apoapsis = altitude;
                periapsis = altitude;
                return;
            }

            double v2 = vx * vx + vy * vy;
            double h = rx * vy - ry * vx;
            double energy = 0.5 * v2 - mu / r;

            double ex = (vy * h) / mu - (rx / r);
            double ey = (-vx * h) / mu - (ry / r);
            double e = Math.Sqrt(ex * ex + ey * ey);

            if (energy < -1e-9)
            {
                double a = -mu / (2.0 * energy);
                apoapsis = a * (1.0 + e) - planetRadius;
                periapsis = a * (1.0 - e) - planetRadius;
            }
            else
            {
                apoapsis = double.PositiveInfinity;
                double rp = (h * h) / (mu * (1.0 + e));
                periapsis = rp - planetRadius;
            }
        }

        public static void ComputeOrbitalTelemetry(
            Rocket rocket,
            out double altitude,
            out double apoapsis,
            out double periapsis,
            out double radialVelocity)
        {
            altitude = 0;
            apoapsis = 0;
            periapsis = 0;
            radialVelocity = 0;

            if (rocket == null) return;

            try
            {
                Location loc = rocket.location.Value;
                altitude = loc.Height;

                double rx = loc.position.x;
                double ry = loc.position.y;
                double vx = loc.velocity.x;
                double vy = loc.velocity.y;

                double r = Math.Sqrt(rx * rx + ry * ry);
                if (r < 1.0)
                {
                    apoapsis = altitude;
                    periapsis = altitude;
                    return;
                }

                radialVelocity = (rx * vx + ry * vy) / r;

                SFS.WorldBase.Planet planet = loc.planet;
                double planetRadius = r - altitude;
                if (planet != null && planet.Radius > 1.0)
                    planetRadius = planet.Radius;

                double gAtR = GetPlanetGravityAtRadius(planet, r, planetRadius);
                ComputeOrbitalElements(rx, ry, vx, vy, r, planetRadius, gAtR, out apoapsis, out periapsis);
            }
            catch
            {
                apoapsis = altitude;
                periapsis = altitude;
            }
        }

        public static List<Component> GetAllBuildParts()
        {
            List<Component> result = new List<Component>();
            try
            {
                var parts = SFS.Builds.BuildManager.main?.buildGrid?.activeGrid?.partsHolder?.parts;
                if (parts != null)
                {
                    for (int i = 0; i < parts.Count; i++)
                    {
                        if (parts[i] != null)
                            result.Add(parts[i]);
                    }
                }
            }
            catch { }
            return result;
        }

        public static bool HasSelectedBuildParts()
        {
            try
            {
                var selected = SFS.Builds.BuildManager.main?.selector?.selected;
                return selected != null && selected.Count > 0;
            }
            catch { }
            return false;
        }

        public static List<Component> GetCurrentlySelectedBuildParts()
        {
            List<Component> result = new List<Component>();
            try
            {
                var selected = SFS.Builds.BuildManager.main?.selector?.selected;
                if (selected != null)
                {
                    foreach (var item in selected)
                    {
                        if (item != null)
                            result.Add(item);
                    }
                }
            }
            catch { }
            return result;
        }

        public static void ClearBuildSelection()
        {
            try
            {
                SFS.Builds.BuildManager.main?.selector?.DeselectAll();
            }
            catch { }
        }
    }

    public static class ModUiStyleHelper
    {
        public static void SetFixedSize(Transform tr, float width, float height)
        {
            if (tr == null) return;
            RectTransform rt = tr.GetComponent<RectTransform>();
            if (rt != null) rt.sizeDelta = new Vector2(width, height);

            UnityEngine.UI.LayoutElement le = tr.gameObject.GetComponent<UnityEngine.UI.LayoutElement>();
            if (le == null) le = tr.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            le.minWidth = width;
            le.preferredWidth = width;
            le.minHeight = height;
            le.preferredHeight = height;

            UnityEngine.UI.HorizontalOrVerticalLayoutGroup lg = tr.GetComponent<UnityEngine.UI.HorizontalOrVerticalLayoutGroup>();
            if (lg != null)
            {
                lg.childControlWidth = false;
                lg.childControlHeight = false;
                lg.childForceExpandWidth = false;
                lg.childForceExpandHeight = false;
            }
        }

        public static void SetStroke(GameObject go, bool active, Color? customColor = null)
        {
            if (go == null) return;
            UnityEngine.UI.Image img = go.GetComponentInChildren<UnityEngine.UI.Image>(true);
            if (img == null) return;

            Color strokeColor = customColor ?? Color.white;
            UnityEngine.UI.Outline[] outlines = img.GetComponents<UnityEngine.UI.Outline>();
            UnityEngine.UI.Outline strokeMain;
            UnityEngine.UI.Outline strokeFill;

            if (outlines.Length < 2)
            {
                strokeMain = outlines.Length > 0 ? outlines[0] : img.gameObject.AddComponent<UnityEngine.UI.Outline>();
                strokeFill = img.gameObject.AddComponent<UnityEngine.UI.Outline>();

                strokeMain.effectDistance = new Vector2(1.15f, 1.15f);
                strokeMain.useGraphicAlpha = false;

                strokeFill.effectDistance = new Vector2(1.15f, 0f);
                strokeFill.useGraphicAlpha = false;
            }
            else
            {
                strokeMain = outlines[0];
                strokeFill = outlines[1];
            }

            strokeMain.effectColor = strokeColor;
            strokeFill.effectColor = strokeColor;
            strokeMain.enabled = active;
            strokeFill.enabled = active;
        }

        public static bool GetOrCreateButtonOutlines(Button modBtn, out UnityEngine.UI.Outline strokeMain, out UnityEngine.UI.Outline strokeFill)
        {
            strokeMain = null;
            strokeFill = null;
            if (modBtn == null) return false;
            Transform tr = (Transform)modBtn;
            if (tr == null) return false;
            UnityEngine.UI.Image img = tr.GetComponentInChildren<UnityEngine.UI.Image>(true);
            if (img == null) return false;

            UnityEngine.UI.Outline[] outlines = img.GetComponents<UnityEngine.UI.Outline>();
            if (outlines.Length < 2)
            {
                strokeMain = outlines.Length > 0 ? outlines[0] : img.gameObject.AddComponent<UnityEngine.UI.Outline>();
                strokeFill = img.gameObject.AddComponent<UnityEngine.UI.Outline>();

                strokeMain.effectDistance = new Vector2(1.15f, 1.15f);
                strokeMain.useGraphicAlpha = false;

                strokeFill.effectDistance = new Vector2(1.15f, 0f);
                strokeFill.useGraphicAlpha = false;
            }
            else
            {
                strokeMain = outlines[0];
                strokeFill = outlines[1];
            }
            return true;
        }

        public static void SetOutlineState(UnityEngine.UI.Outline strokeMain, UnityEngine.UI.Outline strokeFill, bool active, Color color)
        {
            if (strokeMain != null)
            {
                strokeMain.effectColor = color;
                strokeMain.enabled = active;
            }
            if (strokeFill != null)
            {
                strokeFill.effectColor = color;
                strokeFill.enabled = active;
            }
        }

        public static void SetButtonStroke(Button modBtn, bool active, Color? customColor = null)
        {
            if (modBtn == null) return;
            Transform tr = (Transform)modBtn;
            if (tr == null) return;
            SetStroke(tr.gameObject, active, customColor);
        }

        public static void SetButtonColor(Button modBtn, Color bgColor)
        {
            if (modBtn == null) return;
            Transform tr = (Transform)modBtn;
            if (tr == null) return;
            UnityEngine.UI.Image img = tr.GetComponentInChildren<UnityEngine.UI.Image>(true);
            if (img != null)
                img.color = bgColor;
        }

        static readonly Dictionary<string, Sprite> roundedFillCache = new Dictionary<string, Sprite>();
        static readonly Dictionary<int, Sprite> roundedBorderCache = new Dictionary<int, Sprite>();
        static Sprite circleSpriteCache;
        static readonly PropertyInfo labelTextAlignmentProp = AccessTools.Property(typeof(Label), "TextAlignment");
        static bool buttonPcCacheInitialized;
        static System.Type buttonPcType;
        static FieldInfo buttonPcTextField;
        static MethodInfo buttonPcSetStateMethod;
        static FieldInfo buttonPcIconField;
        static FieldInfo buttonPcOverIconField;
        static FieldInfo buttonPcBackOverField;
        static FieldInfo buttonPcColorField;
        static PropertyInfo buttonPcColorProp;
        static FieldInfo buttonPcOverColorField;
        static PropertyInfo buttonPcOverColorProp;
        static FieldInfo buttonPcOnKeyField;
        static PropertyInfo buttonPcOnKeyProp;

        static void EnsureButtonPcReflected()
        {
            if (buttonPcCacheInitialized) return;
            buttonPcCacheInitialized = true;
            try
            {
                buttonPcType = AccessTools.TypeByName("SFS.UI.ButtonPC");
                if (buttonPcType == null) return;

                buttonPcTextField = AccessTools.Field(buttonPcType, "ButtonText");
                buttonPcSetStateMethod = AccessTools.Method(buttonPcType, "SetState", new System.Type[] { typeof(bool), typeof(float) });
                buttonPcIconField = AccessTools.Field(buttonPcType, "ButtonIcon");
                buttonPcOverIconField = AccessTools.Field(buttonPcType, "ButtonOverIcon");
                buttonPcBackOverField = AccessTools.Field(buttonPcType, "ButtonBackOver");
                buttonPcColorField = AccessTools.Field(buttonPcType, "Color");
                buttonPcColorProp = AccessTools.Property(buttonPcType, "Color");
                buttonPcOverColorField = AccessTools.Field(buttonPcType, "OverColor");
                buttonPcOverColorProp = AccessTools.Property(buttonPcType, "OverColor");
                buttonPcOnKeyField = AccessTools.Field(buttonPcType, "onKey");
                buttonPcOnKeyProp = AccessTools.Property(buttonPcType, "onKey");
            }
            catch { }
        }

        internal static SFS.Variables.Bool_Local GetButtonPcOnKey(Component btn)
        {
            if (btn == null) return null;
            EnsureButtonPcReflected();
            try
            {
                if (buttonPcOnKeyField != null)
                    return buttonPcOnKeyField.GetValue(btn) as SFS.Variables.Bool_Local;
                if (buttonPcOnKeyProp != null)
                    return buttonPcOnKeyProp.GetValue(btn, null) as SFS.Variables.Bool_Local;
            }
            catch { }
            return null;
        }

        static bool tmpPropsInitialized;
        static PropertyInfo tmpEnableAutoSizingProp;
        static PropertyInfo tmpFontSizeMinProp;
        static PropertyInfo tmpFontSizeMaxProp;
        static PropertyInfo tmpFontSizeProp;

        public static Sprite CreateRoundedFillSprite(int radius, Color? bakedColor = null)
        {
            Color col = bakedColor ?? Color.white;
            string key = $"{radius}_{Mathf.RoundToInt(col.r * 255f)}_{Mathf.RoundToInt(col.g * 255f)}_{Mathf.RoundToInt(col.b * 255f)}_{Mathf.RoundToInt(col.a * 255f)}";
            if (roundedFillCache.TryGetValue(key, out Sprite cached) && cached != null)
                return cached;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels = new Color[size * size];
            float hx = (size - 1) * 0.5f;
            float hy = (size - 1) * 0.5f;
            float r = Mathf.Clamp(radius, 1, 20);

            for (int y = 0; y < size; y++)
            {
                float py = Mathf.Abs(y - hy);
                for (int x = 0; x < size; x++)
                {
                    float px = Mathf.Abs(x - hx);
                    float qx = px - (hx - r);
                    float qy = py - (hy - r);
                    float dist = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f))
                               + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
                    float edgeA = Mathf.Clamp01(0.5f - dist);
                    pixels[y * size + x] = new Color(col.r, col.g, col.b, col.a * edgeA);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, true);

            float borderPad = Mathf.Clamp(r + 2f, 4f, 24f);
            Sprite sp = Sprite.Create(
                tex,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(borderPad, borderPad, borderPad, borderPad));
            sp.hideFlags = HideFlags.HideAndDontSave;
            roundedFillCache[key] = sp;
            return sp;
        }

        public static Sprite CreateRoundedBorderSprite(int radius, float thickness = 1.25f)
        {
            if (roundedBorderCache.TryGetValue(radius, out Sprite cached) && cached != null)
                return cached;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels = new Color[size * size];
            float hx = (size - 1) * 0.5f;
            float hy = (size - 1) * 0.5f;
            float r = Mathf.Clamp(radius, 1, 20);

            for (int y = 0; y < size; y++)
            {
                float py = Mathf.Abs(y - hy);
                for (int x = 0; x < size; x++)
                {
                    float px = Mathf.Abs(x - hx);
                    float qx = px - (hx - r);
                    float qy = py - (hy - r);
                    float dist = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f))
                               + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
                    float outerA = Mathf.Clamp01(0.5f - dist);
                    float innerA = Mathf.Clamp01(0.5f - (dist + thickness));
                    float ringA = Mathf.Clamp01(outerA - innerA);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, ringA);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, true);

            float borderPad = Mathf.Clamp(r + 2f, 4f, 24f);
            Sprite sp = Sprite.Create(
                tex,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                100f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(borderPad, borderPad, borderPad, borderPad));
            sp.hideFlags = HideFlags.HideAndDontSave;
            roundedBorderCache[radius] = sp;
            return sp;
        }

        public static Sprite CreateCircleSprite(int size = 24)
        {
            if (circleSpriteCache != null)
                return circleSpriteCache;

            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;

            Color[] pixels = new Color[size * size];
            Vector2 center = new Vector2((size - 1) * 0.5f, (size - 1) * 0.5f);
            float rad = size * 0.5f - 1.5f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dist = Vector2.Distance(new Vector2(x, y), center) - rad;
                    float a = Mathf.Clamp01(0.5f - dist);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, true);

            circleSpriteCache = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
            circleSpriteCache.hideFlags = HideFlags.HideAndDontSave;
            return circleSpriteCache;
        }

        public static void SetLabelAlignment(Label lbl, int tmproAlignmentValue)
        {
            if (lbl == null || labelTextAlignmentProp == null) return;
            try
            {
                object enumVal = Enum.ToObject(labelTextAlignmentProp.PropertyType, tmproAlignmentValue);
                labelTextAlignmentProp.SetValue(lbl, enumVal, null);
            }
            catch { }
        }

        static void StretchFull(RectTransform rt)
        {
            if (rt == null) return;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        public static void ApplySfsSurface(GameObject go, Color fillColor, Color borderColor, int cornerRadius, bool findBackChild = true, float spriteBlend = 0.80f)
        {
            if (go == null) return;

            UnityEngine.UI.Image backImg = null;
            if (findBackChild)
            {
                Transform backTr = go.transform.Find("Back (Game)");
                if (backTr != null)
                    backImg = backTr.GetComponent<UnityEngine.UI.Image>();
            }
            if (backImg == null)
                backImg = go.GetComponent<UnityEngine.UI.Image>() ?? go.GetComponentInChildren<UnityEngine.UI.Image>(true);
            if (backImg == null) return;

            UnityEngine.UI.Outline[] outlines = backImg.GetComponents<UnityEngine.UI.Outline>();
            foreach (var ol in outlines)
            {
                if (ol != null) ol.enabled = false;
            }

            backImg.sprite = CreateRoundedFillSprite(cornerRadius);
            backImg.type = UnityEngine.UI.Image.Type.Sliced;
            backImg.pixelsPerUnitMultiplier = 1f;
            backImg.color = fillColor;

            if (backImg is TranslucentImage.TranslucentImage ti)
                ti.spriteBlending = spriteBlend;

            Transform overlayTr = backImg.transform.Find("HudBorderOverlay");
            UnityEngine.UI.Image borderImg;
            if (overlayTr == null)
            {
                GameObject overlayGo = new GameObject("HudBorderOverlay", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.LayoutElement));
                overlayGo.transform.SetParent(backImg.transform, false);
                overlayTr = overlayGo.transform;
                borderImg = overlayGo.GetComponent<UnityEngine.UI.Image>();
            }
            else
            {
                borderImg = overlayTr.GetComponent<UnityEngine.UI.Image>() ?? overlayTr.gameObject.AddComponent<UnityEngine.UI.Image>();
            }

            StretchFull(overlayTr.GetComponent<RectTransform>());
            UnityEngine.UI.LayoutElement le = overlayTr.GetComponent<UnityEngine.UI.LayoutElement>() ?? overlayTr.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            le.ignoreLayout = true;

            borderImg.sprite = CreateRoundedBorderSprite(cornerRadius);
            borderImg.type = UnityEngine.UI.Image.Type.Sliced;
            borderImg.pixelsPerUnitMultiplier = 1f;
            borderImg.color = borderColor;
            borderImg.raycastTarget = false;
        }

        public static UnityEngine.UI.Image AddLeftAccentBar(GameObject containerGo, Color accentColor, float width = 3f, float leftInset = 4f, float verticalInset = 8f)
        {
            if (containerGo == null) return null;
            Transform hostTr = containerGo.transform.Find("Back (Game)") ?? containerGo.transform;
            Transform accentTr = hostTr.Find("HudLeftAccent");
            UnityEngine.UI.Image accentImg;

            if (accentTr == null)
            {
                GameObject accentGo = new GameObject("HudLeftAccent", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.LayoutElement));
                accentGo.transform.SetParent(hostTr, false);
                accentTr = accentGo.transform;
                accentImg = accentGo.GetComponent<UnityEngine.UI.Image>();
            }
            else
            {
                accentImg = accentTr.GetComponent<UnityEngine.UI.Image>() ?? accentTr.gameObject.AddComponent<UnityEngine.UI.Image>();
            }

            RectTransform rt = accentTr.GetComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.offsetMin = new Vector2(leftInset, verticalInset);
            rt.offsetMax = new Vector2(leftInset + width, -verticalInset);

            UnityEngine.UI.LayoutElement le = accentTr.GetComponent<UnityEngine.UI.LayoutElement>() ?? accentTr.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            le.ignoreLayout = true;

            accentImg.sprite = CreateRoundedFillSprite(2);
            accentImg.type = UnityEngine.UI.Image.Type.Sliced;
            accentImg.pixelsPerUnitMultiplier = 1f;
            accentImg.color = accentColor;
            accentImg.raycastTarget = false;
            return accentImg;
        }

        public static void ApplySfsHudButtonStyle(
            Button modBtn,
            Color normalBg,
            Color hoverBg,
            Color pressBg,
            Color borderColor,
            Color textColor,
            Color hoverTextColor,
            int cornerRadius = 5,
            float fontSize = 14f)
        {
            if (modBtn == null) return;
            Transform tr = (Transform)modBtn;
            if (tr == null) return;

            EnsureButtonPcReflected();
            Component buttonPC = buttonPcType != null ? tr.GetComponent(buttonPcType) : null;
            UnityEngine.UI.Image btnIconImg = buttonPC != null ? buttonPcIconField?.GetValue(buttonPC) as UnityEngine.UI.Image : null;
            UnityEngine.UI.Image btnOverIconImg = buttonPC != null ? buttonPcOverIconField?.GetValue(buttonPC) as UnityEngine.UI.Image : null;
            UnityEngine.UI.Image btnBackOverImg = buttonPC != null ? buttonPcBackOverField?.GetValue(buttonPC) as UnityEngine.UI.Image : null;

            UnityEngine.UI.Outline[] outlines = tr.GetComponentsInChildren<UnityEngine.UI.Outline>(true);
            foreach (var ol in outlines)
            {
                if (ol != null) ol.enabled = false;
            }

            List<UnityEngine.UI.Image> bgCandidates = new List<UnityEngine.UI.Image>();
            UnityEngine.UI.Image[] images = tr.GetComponentsInChildren<UnityEngine.UI.Image>(true);
            foreach (var img in images)
            {
                if (img == null) continue;
                if (img.gameObject.name == "HudBorderOverlay") continue;
                if (buttonPC != null && (img == btnIconImg || img == btnOverIconImg)) continue;

                if (buttonPC != null && img == btnBackOverImg)
                {
                    img.enabled = true;
                    img.sprite = CreateRoundedFillSprite(cornerRadius, hoverBg);
                    img.type = UnityEngine.UI.Image.Type.Sliced;
                    img.pixelsPerUnitMultiplier = 1f;
                    img.color = new Color(1f, 1f, 1f, 0f);
                    if (img is TranslucentImage.TranslucentImage tiOver)
                        tiOver.spriteBlending = 1f;
                    StretchFull(img.rectTransform);
                    continue;
                }

                bgCandidates.Add(img);
            }

            UnityEngine.UI.Image baseBgImg = null;
            foreach (var c in bgCandidates)
            {
                if (c.gameObject == tr.gameObject)
                {
                    baseBgImg = c;
                    break;
                }
            }
            if (baseBgImg == null)
            {
                foreach (var c in bgCandidates)
                {
                    if (c.gameObject.name.IndexOf("Back", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        baseBgImg = c;
                        break;
                    }
                }
            }
            if (baseBgImg == null && bgCandidates.Count > 0)
                baseBgImg = bgCandidates[0];

            foreach (var c in bgCandidates)
            {
                if (c != baseBgImg)
                    c.enabled = false;
            }

            if (baseBgImg != null)
            {
                baseBgImg.enabled = true;
                baseBgImg.sprite = CreateRoundedFillSprite(cornerRadius);
                baseBgImg.type = UnityEngine.UI.Image.Type.Sliced;
                baseBgImg.pixelsPerUnitMultiplier = 1f;
                baseBgImg.color = normalBg;
                if (baseBgImg is TranslucentImage.TranslucentImage tiBg)
                    tiBg.spriteBlending = 0.85f;
                StretchFull(baseBgImg.rectTransform);
            }

            Transform textTr = tr.Find("Text");
            Transform overlayTr = tr.Find("HudBorderOverlay");
            UnityEngine.UI.Image borderImg;
            if (overlayTr == null)
            {
                GameObject overlayGo = new GameObject("HudBorderOverlay", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.LayoutElement));
                overlayGo.transform.SetParent(tr, false);
                overlayTr = overlayGo.transform;
                borderImg = overlayGo.GetComponent<UnityEngine.UI.Image>();
            }
            else
            {
                borderImg = overlayTr.GetComponent<UnityEngine.UI.Image>() ?? overlayTr.gameObject.AddComponent<UnityEngine.UI.Image>();
            }

            if (textTr != null)
                overlayTr.SetSiblingIndex(textTr.GetSiblingIndex());

            StretchFull(overlayTr.GetComponent<RectTransform>());
            UnityEngine.UI.LayoutElement le = overlayTr.GetComponent<UnityEngine.UI.LayoutElement>() ?? overlayTr.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
            le.ignoreLayout = true;

            borderImg.sprite = CreateRoundedBorderSprite(cornerRadius);
            borderImg.type = UnityEngine.UI.Image.Type.Sliced;
            borderImg.pixelsPerUnitMultiplier = 1f;
            borderImg.color = borderColor;
            borderImg.raycastTarget = false;

            modBtn.TextColor = textColor;
            if (buttonPC != null)
            {
                try
                {
                    if (buttonPcColorField != null) buttonPcColorField.SetValue(buttonPC, textColor);
                    else buttonPcColorProp?.SetValue(buttonPC, textColor, null);

                    if (buttonPcOverColorField != null) buttonPcOverColorField.SetValue(buttonPC, hoverTextColor);
                    else buttonPcOverColorProp?.SetValue(buttonPC, hoverTextColor, null);
                }
                catch { }
                try { buttonPcSetStateMethod?.Invoke(buttonPC, new object[] { false, 0f }); } catch { }

                try
                {
                    object tmpObj = buttonPcTextField?.GetValue(buttonPC);
                    if (tmpObj != null)
                    {
                        if (!tmpPropsInitialized)
                        {
                            System.Type tmpType = tmpObj.GetType();
                            tmpEnableAutoSizingProp = AccessTools.Property(tmpType, "enableAutoSizing");
                            tmpFontSizeMinProp = AccessTools.Property(tmpType, "fontSizeMin");
                            tmpFontSizeMaxProp = AccessTools.Property(tmpType, "fontSizeMax");
                            tmpFontSizeProp = AccessTools.Property(tmpType, "fontSize");
                            tmpPropsInitialized = true;
                        }
                        tmpEnableAutoSizingProp?.SetValue(tmpObj, true, null);
                        tmpFontSizeMinProp?.SetValue(tmpObj, 10f, null);
                        tmpFontSizeMaxProp?.SetValue(tmpObj, fontSize, null);
                        tmpFontSizeProp?.SetValue(tmpObj, fontSize, null);
                    }
                }
                catch { }

                SfsHudButtonPressFeedback feedback = tr.GetComponent<SfsHudButtonPressFeedback>() ?? tr.gameObject.AddComponent<SfsHudButtonPressFeedback>();
                feedback.Configure(buttonPC, baseBgImg, normalBg, pressBg);
            }

            if (textTr != null)
            {
                RectTransform textRt = textTr.GetComponent<RectTransform>();
                if (textRt != null && (textRt.anchorMax - textRt.anchorMin).sqrMagnitude > 0.01f)
                {
                    textRt.offsetMin = new Vector2(6f, 2f);
                    textRt.offsetMax = new Vector2(-6f, -2f);
                }
            }
        }
    }

    public class SfsHudButtonPressFeedback : MonoBehaviour
    {
        Component buttonPC;
        UnityEngine.UI.Image targetImage;
        Color normalColor;
        Color pressedColor;
        SFS.Variables.Bool_Local subscribedKey;
        bool subscribed;

        public void Configure(Component btn, UnityEngine.UI.Image bgImg, Color normal, Color pressed)
        {
            Unsubscribe();
            buttonPC = btn;
            targetImage = bgImg;
            normalColor = normal;
            pressedColor = pressed;
            EnsureSubscribed();
            OnKeyStateChanged();
        }

        void Start()
        {
            EnsureSubscribed();
        }

        void OnEnable()
        {
            EnsureSubscribed();
            OnKeyStateChanged();
        }

        void EnsureSubscribed()
        {
            SFS.Variables.Bool_Local currentKey = ModUiStyleHelper.GetButtonPcOnKey(buttonPC);
            if (object.ReferenceEquals(currentKey, null)) return;
            if (subscribed && object.ReferenceEquals(subscribedKey, currentKey)) return;

            Unsubscribe();
            subscribedKey = currentKey;
            subscribedKey.OnChange += OnKeyStateChanged;
            subscribed = true;
        }

        void Unsubscribe()
        {
            if (subscribed && !object.ReferenceEquals(subscribedKey, null))
                subscribedKey.OnChange -= OnKeyStateChanged;
            subscribedKey = null;
            subscribed = false;
        }

        void OnKeyStateChanged()
        {
            if (targetImage == null) return;
            bool isPressed = !object.ReferenceEquals(subscribedKey, null) && subscribedKey.Value;
            targetImage.color = isPressed ? pressedColor : normalColor;
        }

        void OnDisable()
        {
            if (targetImage != null)
                targetImage.color = normalColor;
        }

        void OnDestroy()
        {
            Unsubscribe();
        }
    }

    public class Main : Mod
    {
        public override string ModNameID => "sfs_flight_program";
        public override string DisplayName => "Rayet SFS Flight Program";
        public override string Author => "Rayet";
        public override string MinimumGameVersionNecessary => "1.5.9.8";
        public override string ModVersion => "v1.0.159 Beta";
        public static bool IsRemotePortPicking = false;
        public override string Description => "Using Flightprogram for automation rocket, useful for reusable (WIP, have a lots bug), still working on :D";

        static Harmony patcher;
        static bool harmonyPatched = false;
        static bool sceneHooksRegistered = false;
        static FieldInfo burnMarkBurnField;
        static FieldInfo burnMgrAeroRocketField;
        static FieldInfo burnMgrPartHolderField;
        static FieldInfo aeroRocketRocketField;
        static FieldInfo burnMarkMeshRefsField;
        static FieldInfo burnMeshRefRendererField;
        static FieldInfo burnMeshRefFilterField;

        public override void Early_Load()
        {
            try
            {
                Localization.Load();
                if (!harmonyPatched)
                {
                    patcher = new Harmony("com.arka.sfsflightprogram");
                    PlatformCompat.ApplyHarmonyPatchesSafely(patcher, ApplyModCompatibilityFinalizers);
                    harmonyPatched = true;
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SFSFlightProgram] Early_Load error: {ex}");
            }
        }

        static void ApplyModCompatibilityFinalizers(Harmony harmony)
        {
            if (harmony == null) return;

            try
            {
                System.Type burnMgrType = AccessTools.TypeByName("BurnManager");
                MethodInfo applyBurnMarks = burnMgrType != null ? AccessTools.Method(burnMgrType, "ApplyBurnMarks") : null;
                MethodInfo prefix1 = AccessTools.Method(typeof(Main), nameof(BurnManagerApplyBurnMarksPrefix));
                MethodInfo finalizer1 = AccessTools.Method(typeof(Main), nameof(BurnManagerApplyBurnMarksFinalizer));
                if (burnMgrType != null)
                {
                    burnMgrAeroRocketField = burnMgrType.GetField("aeroRocket", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    burnMgrPartHolderField = burnMgrType.GetField("partHolder", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
                System.Type aeroRocketType = AccessTools.TypeByName("SFS.World.Drag.Aero_Rocket");
                if (aeroRocketType != null)
                    aeroRocketRocketField = aeroRocketType.GetField("rocket", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (applyBurnMarks != null && finalizer1 != null)
                {
                    harmony.Patch(
                        applyBurnMarks,
                        prefix: prefix1 != null ? new HarmonyMethod(prefix1) : null,
                        finalizer: new HarmonyMethod(finalizer1));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SFSFlightProgram] Could not patch BurnManager.ApplyBurnMarks finalizer: {ex}");
            }

            try
            {
                System.Type burnMarkType = AccessTools.TypeByName("SFS.Parts.Modules.BurnMark");
                MethodInfo applyIntensity = burnMarkType != null ? AccessTools.Method(burnMarkType, "ApplyIntensity") : null;
                MethodInfo prefix2 = AccessTools.Method(typeof(Main), nameof(BurnMarkApplyIntensityPrefix));
                MethodInfo finalizer2 = AccessTools.Method(typeof(Main), nameof(BurnMarkApplyIntensityFinalizer));
                if (burnMarkType != null)
                {
                    burnMarkBurnField = burnMarkType.GetField("burn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    burnMarkMeshRefsField = burnMarkType.GetField("meshReferences", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
                System.Type meshRefType = AccessTools.TypeByName("SFS.Parts.Modules.BurnMark+MeshReference");
                if (meshRefType != null)
                {
                    burnMeshRefRendererField = meshRefType.GetField("renderer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    burnMeshRefFilterField = meshRefType.GetField("filter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
                if (applyIntensity != null && finalizer2 != null)
                {
                    harmony.Patch(
                        applyIntensity,
                        prefix: prefix2 != null ? new HarmonyMethod(prefix2) : null,
                        finalizer: new HarmonyMethod(finalizer2));
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SFSFlightProgram] Could not patch BurnMark.ApplyIntensity finalizer: {ex}");
            }

            try
            {
                System.Type burnMarkType = AccessTools.TypeByName("SFS.Parts.Modules.BurnMark");
                if (burnMarkType != null)
                {
                    if (burnMarkBurnField == null)
                        burnMarkBurnField = burnMarkType.GetField("burn", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (burnMarkMeshRefsField == null)
                        burnMarkMeshRefsField = burnMarkType.GetField("meshReferences", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    MethodInfo setBurn = AccessTools.Method(burnMarkType, "SetBurn");
                    MethodInfo prefix3 = AccessTools.Method(typeof(Main), nameof(BurnMarkSetBurnPrefix));
                    MethodInfo finalizer3 = AccessTools.Method(typeof(Main), nameof(BurnMarkSetBurnFinalizer));
                    if (setBurn != null && finalizer3 != null)
                    {
                        harmony.Patch(
                            setBurn,
                            prefix: prefix3 != null ? new HarmonyMethod(prefix3) : null,
                            finalizer: new HarmonyMethod(finalizer3));
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SFSFlightProgram] Could not patch BurnMark.SetBurn finalizer: {ex}");
            }

            try
            {
                System.Type burnSaveType = AccessTools.TypeByName("SFS.Parts.Modules.BurnMark+BurnSave");
                MethodInfo prefix4 = AccessTools.Method(typeof(Main), nameof(BurnSaveCtorPrefix));
                MethodInfo finalizer4 = AccessTools.Method(typeof(Main), nameof(BurnSaveCtorFinalizer));
                if (burnSaveType != null && finalizer4 != null)
                {
                    ConstructorInfo[] ctors = burnSaveType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    for (int i = 0; i < ctors.Length; i++)
                    {
                        if (ctors[i] != null && ctors[i].GetParameters().Length > 0)
                        {
                            harmony.Patch(
                                ctors[i],
                                prefix: prefix4 != null ? new HarmonyMethod(prefix4) : null,
                                finalizer: new HarmonyMethod(finalizer4));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SFSFlightProgram] Could not patch BurnMark+BurnSave..ctor finalizer: {ex}");
            }
        }

        static readonly HashSet<int> brokenBurnManagerIds = new HashSet<int>();
        static bool loggedBurnManagerNreOnce = false;
        static bool loggedBurnSaveCtorNreOnce = false;

        static bool BurnManagerApplyBurnMarksPrefix(object __instance, List<SFS.World.Drag.Surface> topSurfaces)
        {
            try
            {
                if (__instance == null || topSurfaces == null || topSurfaces.Count == 0)
                    return false;

                UnityEngine.Object uObj = __instance as UnityEngine.Object;
                if (__instance is UnityEngine.Object && uObj == null)
                    return false;
                if (uObj != null && brokenBurnManagerIds.Contains(uObj.GetInstanceID()))
                    return false;

                SFS.Parts.PartHolder partHolder = burnMgrPartHolderField != null
                    ? burnMgrPartHolderField.GetValue(__instance) as SFS.Parts.PartHolder
                    : null;
                if (partHolder == null || partHolder.parts == null || partHolder.parts.Count == 0)
                    return false;

                object aeroObj = burnMgrAeroRocketField != null ? burnMgrAeroRocketField.GetValue(__instance) : null;
                if (burnMgrAeroRocketField != null && aeroObj == null)
                    return false;

                Rocket ownerRocket = null;
                if (aeroObj != null && aeroRocketRocketField != null)
                    ownerRocket = aeroRocketRocketField.GetValue(aeroObj) as Rocket;
                if (ownerRocket == null && __instance is Component comp)
                    ownerRocket = comp.GetComponentInParent<Rocket>();
                if (ownerRocket == null)
                    return false;

                if (FlightComputerManager.IsRocketVisuallyCulled(ownerRocket))
                    return false;
                if (MechazillaCatchClamp.IsRocketOrTowerClamped(ownerRocket))
                    return false;

                for (int i = 0; i < topSurfaces.Count; i++)
                {
                    if (topSurfaces[i].owner == null)
                        return false;
                }

                var parts = partHolder.parts;
                for (int i = 0; i < parts.Count; i++)
                {
                    SFS.Parts.Part part = parts[i];
                    if (part == null)
                        return false;
                    if (part.burnMark != null && part.burnMark.burn != null &&
                        (part.burnMark.burn.topSurfaces == null || part.burnMark.burn.bottomSurfaces == null))
                    {
                        return false;
                    }
                    if (part.burnMark != null && burnMarkMeshRefsField != null)
                    {
                        Array meshRefs = burnMarkMeshRefsField.GetValue(part.burnMark) as Array;
                        if (meshRefs == null || meshRefs.Length == 0)
                            return false;
                        for (int m = 0; m < meshRefs.Length; m++)
                        {
                            object mr = meshRefs.GetValue(m);
                            if (mr == null)
                                return false;
                            if (burnMeshRefRendererField != null &&
                                (burnMeshRefRendererField.GetValue(mr) as UnityEngine.Object) == null)
                            {
                                return false;
                            }
                        }
                    }
                }
            }
            catch
            {
                return false;
            }
            return true;
        }

        static bool BurnMarkApplyIntensityPrefix(object __instance)
        {
            try
            {
                if (__instance == null)
                    return false;
                if (burnMarkBurnField != null && burnMarkBurnField.GetValue(__instance) == null)
                    return false;

                Array meshRefs = burnMarkMeshRefsField != null
                    ? burnMarkMeshRefsField.GetValue(__instance) as Array
                    : null;
                if (meshRefs == null || meshRefs.Length == 0)
                    return false;

                for (int i = 0; i < meshRefs.Length; i++)
                {
                    object mr = meshRefs.GetValue(i);
                    if (mr == null)
                        return false;
                    if (burnMeshRefRendererField != null &&
                        (burnMeshRefRendererField.GetValue(mr) as UnityEngine.Object) == null)
                    {
                        return false;
                    }
                }
            }
            catch { }
            return true;
        }

        static bool BurnMarkSetBurnPrefix(object __instance, Transform positionContext, Array topSurfaces_World, Array bottomSurfaces_World)
        {
            try
            {
                if (__instance == null || positionContext == null || topSurfaces_World == null || bottomSurfaces_World == null)
                    return false;

                Array meshRefs = burnMarkMeshRefsField != null
                    ? burnMarkMeshRefsField.GetValue(__instance) as Array
                    : null;
                if (meshRefs != null)
                {
                    if (meshRefs.Length == 0)
                        return false;

                    for (int i = 0; i < meshRefs.Length; i++)
                    {
                        object mr = meshRefs.GetValue(i);
                        if (mr == null)
                            return false;
                        if (burnMeshRefRendererField != null &&
                            (burnMeshRefRendererField.GetValue(mr) as UnityEngine.Object) == null)
                        {
                            return false;
                        }
                        if (burnMeshRefFilterField != null)
                        {
                            MeshFilter mf = burnMeshRefFilterField.GetValue(mr) as MeshFilter;
                            if (mf == null || mf.sharedMesh == null)
                                return false;
                        }
                    }
                }
                else
                {
                    Component comp = __instance as Component;
                    if (comp == null)
                        return false;
                    MeshRenderer[] renderers = comp.GetComponentsInChildren<MeshRenderer>(true);
                    if (renderers == null || renderers.Length == 0)
                        return false;
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        MeshRenderer mr = renderers[i];
                        if (mr == null)
                            return false;
                        MeshFilter mf = mr.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null)
                            return false;
                    }
                }
            }
            catch { }
            return true;
        }

        static Exception BurnManagerApplyBurnMarksFinalizer(object __instance, Exception __exception)
        {
            if (__exception != null)
            {
                if (__instance is UnityEngine.Object uo && uo != null)
                    brokenBurnManagerIds.Add(uo.GetInstanceID());

                if (!loggedBurnManagerNreOnce)
                {
                    loggedBurnManagerNreOnce = true;
                    Debug.LogWarning($"[SFSFlightProgram] Suppressed {__exception.GetType().Name} in BurnManager.ApplyBurnMarks (logged once per session): {__exception.Message}");
                }
                return null;
            }
            return null;
        }

        static Exception BurnMarkApplyIntensityFinalizer(Exception __exception)
        {
            if (__exception is NullReferenceException)
            {
                CompatLog.WarnThrottled(
                    "BurnMark_ApplyIntensity",
                    $"Suppressed NullReferenceException in BurnMark.ApplyIntensity (modded part burn mark compatibility guard): {__exception.Message}",
                    15f);
                return null;
            }
            return __exception;
        }

        static Exception BurnMarkSetBurnFinalizer(object __instance, Exception __exception)
        {
            if (__exception == null)
                return null;

            try
            {
                if (__instance != null && burnMarkBurnField != null)
                    burnMarkBurnField.SetValue(__instance, null);
            }
            catch { }

            CompatLog.WarnThrottled(
                "BurnMark_SetBurn",
                $"Suppressed {__exception.GetType().Name} in BurnMark.SetBurn and cleared invalid burn state (modded part compatibility guard): {__exception.Message}",
                60f);
            return null;
        }

        static bool BurnSaveCtorPrefix(SFS.Parts.Modules.BurnMark.BurnSave __instance, SFS.Parts.Modules.BurnMark.Burn burn)
        {
            if (burn == null || burn.topSurfaces == null || burn.bottomSurfaces == null)
            {
                if (__instance != null)
                {
                    __instance.angle = 0f;
                    __instance.intensity = 0f;
                    __instance.x = 0f;
                    __instance.top = "";
                    __instance.bottom = "";
                }
                return false;
            }
            return true;
        }

        static Exception BurnSaveCtorFinalizer(Exception __exception)
        {
            if (__exception is NullReferenceException)
            {
                if (!loggedBurnSaveCtorNreOnce)
                {
                    loggedBurnSaveCtorNreOnce = true;
                    Debug.LogWarning($"[SFSFlightProgram] Suppressed NullReferenceException in BurnMark+BurnSave..ctor (logged once per session): {__exception.Message}");
                }
                return null;
            }
            return __exception;
        }

        public override void Load()
        {
            if (sceneHooksRegistered) return;
            sceneHooksRegistered = true;

            SceneHelper.OnBuildSceneLoaded += () =>
            {
                try
                {
                    AutoLandWaypointUI.CloseGUI();
                    DockingNavUI.CleanupAll();
                    AutoLandWaypointScanner.ClearCaches();
                    MechazillaCatchCoordinator.ClearAll();
                    MechazillaCatchClamp.ClearAll();
                    BuildEditorUI.ShowGUI();
                    WorkspaceDragController.Instance?.ScheduleBuildLinkRestore();
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[SFSFlightProgram] Build UI Error: {ex}");
                }
            };

            SceneHelper.OnBuildSceneUnloaded += () =>
            {
                try
                {
                    ProbeLinkManager.SyncAllBuildPartPositions();
                    ProbeLinkManager.SavePersistentLinks();
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[SFSFlightProgram] Build Unload Sync Error: {ex}");
                }
            };

            SceneHelper.OnWorldSceneLoaded += () =>
            {
                try
                {
                    IsRemotePortPicking = false;
                    AutoLandWaypointUI.CloseGUI();
                    DockingNavUI.CleanupAll();
                    CleanHudToggleUI.Cleanup();
                    AutoLandWaypointScanner.ClearCaches();
                    MechazillaCatchCoordinator.ClearAll();
                    MechazillaCatchClamp.ClearAll();
                    int grpCount = ProgramStorage.Groups != null ? ProgramStorage.Groups.Count : 0;
                    int cmdCount = ProgramStorage.GetTotalCommandCount();
                    bool hasValidLinks = ProbeLinkManager.HasAnyValidLinks();
                    Debug.Log($"[SFSFlightProgram] OnWorldSceneLoaded ({ModVersion}): {grpCount} group(s), {cmdCount} command(s), {ProbeLinkManager.Links.Count} probe link(s) ready.");

                    if (FlightComputerManager.Instance != null)
                        UnityEngine.Object.Destroy(FlightComputerManager.Instance.gameObject);
                    if (FlightComputer.ActiveInstance != null)
                        UnityEngine.Object.Destroy(FlightComputer.ActiveInstance.gameObject);

                    GameObject mgrObj = new GameObject("SFSFlightComputerManager");
                    mgrObj.AddComponent<FlightComputerManager>();
                    mgrObj.AddComponent<RocketTrackingOverlay>();
                    FlightMonitorUI.ShowGUI(null, startExpanded: hasValidLinks || cmdCount > 0);
                    CleanHudToggleUI.InitializeForWorldScene();
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[SFSFlightProgram] World Launch Error: {ex}");
                }
            };

            SceneHelper.OnWorldSceneUnloaded += () =>
            {
                try { CleanHudToggleUI.Cleanup(); } catch { }
            };
        }
    }
    [HarmonyPatch(typeof(SFS.World.GameManager), "LoadSave", new[] { typeof(SFS.World.WorldSave), typeof(bool), typeof(SFS.I_MsgLogger) })]
    public static class GameManagerLoadSavePatch
    {
        static void Prefix()
        {
            try
            {
                if (FlightComputerManager.Instance != null)
                    FlightComputerManager.Instance.OnBeforeWorldSaveLoad();
                else
                    FlightComputer.ActiveInstance?.OnBeforeWorldSaveLoad();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SFSFlightProgram] LoadSave patch error: {ex}");
            }
        }

        static void Postfix(bool forLaunch)
        {
            try
            {
                if (FlightComputerManager.Instance != null)
                    FlightComputerManager.Instance.OnAfterWorldSaveLoad(forLaunch);
                else
                    FlightComputer.ActiveInstance?.OnAfterWorldSaveLoad(forLaunch);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SFSFlightProgram] LoadSave patch error: {ex}");
            }
        }
    }

    [HarmonyPatch(typeof(SFS.World.ArrowkeysDrawer), "PushDirectionalAxis")]
    public static class ArrowkeysDrawerPushDirectionalAxisPatch
    {
        static bool Prefix()
        {
            try
            {
                Rocket r = SFS.World.PlayerController.main != null && !object.ReferenceEquals(SFS.World.PlayerController.main.player, null)
                    ? (SFS.World.PlayerController.main.player.Value as Rocket)
                    : null;
                if (FlightComputer.TryGetRendezvousRcsWorldCmd(r, out _))
                    return false;
            }
            catch { }
            return true;
        }
    }

    [HarmonyPatch(typeof(SFS.Parts.Modules.RcsModule), "FixedUpdate")]
    public static class RcsModuleFixedUpdatePatch
    {
        static void Prefix(SFS.Parts.Modules.RcsModule __instance)
        {
            try
            {
                Rocket r = __instance != null ? __instance.Rocket : null;
                if (FlightComputer.TryGetRendezvousRcsWorldCmd(r, out Vector2 wCmd))
                    __instance.DirectionalAxis = wCmd;
            }
            catch { }
        }
    }

    public class WorkspaceDragController : MonoBehaviour
    {
        public static WorkspaceDragController Instance;
        Coroutine buildLinkRestoreCo;
        Coroutine postLoadBlueprintRebindCo;

        void Awake() { Instance = this; }
        void OnDisable() { BuildEditorUI.CancelActiveDrag(); }
        void OnApplicationFocus(bool hasFocus) { if (!hasFocus) BuildEditorUI.CancelActiveDrag(); }
        void OnApplicationQuit() { try { ProbeLinkManager.SavePersistentLinks(); } catch { } }
        void OnDestroy() { if (Instance == this) Instance = null; }

        public void ScheduleBuildLinkRestore()
        {
            if (buildLinkRestoreCo != null)
                StopCoroutine(buildLinkRestoreCo);
            buildLinkRestoreCo = StartCoroutine(BuildLinkRestoreRoutine());
        }

        IEnumerator BuildLinkRestoreRoutine()
        {
            yield return null;
            yield return null;
            buildLinkRestoreCo = null;
            try
            {
                ProbeLinkManager.RestoreOrRebindOnBuildSceneReady();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BuildLinkRestore", "BuildLinkRestoreRoutine error", ex);
            }
        }

        public void SchedulePostLoadBlueprintRebind(string blueprintFolderPath)
        {
            if (postLoadBlueprintRebindCo != null)
                StopCoroutine(postLoadBlueprintRebindCo);
            postLoadBlueprintRebindCo = StartCoroutine(PostLoadBlueprintRebindRoutine(blueprintFolderPath));
        }

        IEnumerator PostLoadBlueprintRebindRoutine(string blueprintFolderPath)
        {
            yield return null;
            yield return null;
            postLoadBlueprintRebindCo = null;
            try
            {
                ProbeLinkManager.FinalizePostLoadBlueprintRebind(blueprintFolderPath);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("PostLoadBlueprintRebind", "PostLoadBlueprintRebindRoutine error", ex);
            }
        }

        void Update()
        {
            try
            {
                BuildEditorUI.TickWorkspaceInput();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("WorkspaceDragUpdate", "WorkspaceDragController.Update error", ex);
            }
        }
    }

    public class BuildPartHighlighter : MonoBehaviour
    {
        public static BuildPartHighlighter Instance;

        public bool IsPickingMode = false;
        public bool IsProbePickingMode = false;
        public List<Component> PickedParts = new List<Component>();
        public List<Component> PreviewParts = new List<Component>();

        readonly Dictionary<Component, float> toggleCooldown = new Dictionary<Component, float>();
        readonly List<LineRenderer> strokePool = new List<LineRenderer>();
        readonly List<Renderer> tempRenderers = new List<Renderer>(16);
        Material whiteMat;
        Camera cachedMainCam;
        bool anyStrokeVisible = false;

        void Awake()
        {
            Instance = this;
            Shader shader = Shader.Find("Sprites/Default");
            if (shader != null)
            {
                whiteMat = new Material(shader);
                whiteMat.color = Color.white;
            }
        }

        void OnDestroy()
        {
            if (Instance == this) Instance = null;
            foreach (var lr in strokePool)
            {
                if (lr != null) UnityEngine.Object.Destroy(lr.gameObject);
            }
            strokePool.Clear();
            if (whiteMat != null)
            {
                UnityEngine.Object.Destroy(whiteMat);
                whiteMat = null;
            }
        }

        public void BeginPicking(bool probeMode = false)
        {
            PickedParts.Clear();
            PreviewParts.Clear();
            toggleCooldown.Clear();
            IsProbePickingMode = probeMode;
            IsPickingMode = true;
            SfsReflectionHelper.ClearBuildSelection();
            if (!probeMode)
                BuildEditorUI.UpdatePickerStatus(0, "");
        }

        public void StopPicking()
        {
            IsPickingMode = false;
            IsProbePickingMode = false;
            PickedParts.Clear();
            toggleCooldown.Clear();
            HideAllStrokes();
        }

        public void SetPreviewParts(List<Component> parts)
        {
            PreviewParts.Clear();
            if (parts != null)
            {
                foreach (var p in parts)
                {
                    if (p != null) PreviewParts.Add(p);
                }
            }
        }

        void Update()
        {
            try
            {
                if (!IsPickingMode) return;
                if (!SfsReflectionHelper.HasSelectedBuildParts()) return;

                List<Component> selectedNow = SfsReflectionHelper.GetCurrentlySelectedBuildParts();
                if (selectedNow.Count > 0)
                {
                    if (IsProbePickingMode)
                    {
                        Component clicked = null;
                        for (int i = 0; i < selectedNow.Count; i++)
                        {
                            if (selectedNow[i] != null)
                            {
                                clicked = selectedNow[i];
                                break;
                            }
                        }

                        SfsReflectionHelper.ClearBuildSelection();

                        if (clicked != null)
                        {
                            float now = Time.unscaledTime;
                            if (!toggleCooldown.TryGetValue(clicked, out float until) || now >= until)
                            {
                                toggleCooldown[clicked] = now + 0.35f;
                                SFS.Parts.Part clickedPart = clicked as SFS.Parts.Part;
                                if (ProbeLinkManager.IsControllableProbePart(clickedPart))
                                    BuildEditorUI.CompleteProbeLinkPick(clickedPart);
                                else
                                    BuildEditorUI.OnInvalidProbePicked();
                            }
                        }
                        return;
                    }

                    float nowMulti = Time.unscaledTime;
                    bool changed = false;

                    foreach (var part in selectedNow)
                    {
                        if (part == null) continue;
                        if (toggleCooldown.TryGetValue(part, out float until) && nowMulti < until)
                            continue;

                        toggleCooldown[part] = nowMulti + 0.35f;

                        if (PickedParts.Contains(part))
                            PickedParts.Remove(part);
                        else
                            PickedParts.Add(part);

                        changed = true;
                    }

                    SfsReflectionHelper.ClearBuildSelection();

                    if (changed)
                    {
                        for (int i = PickedParts.Count - 1; i >= 0; i--)
                        {
                            if (PickedParts[i] == null) PickedParts.RemoveAt(i);
                        }
                        string sample = PickedParts.Count > 0 ? (PickedParts[0].name ?? "").Replace("(Clone)", "").Trim() : "";
                        BuildEditorUI.UpdatePickerStatus(PickedParts.Count, sample);
                    }
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BuildHighlighterUpdate", "BuildPartHighlighter.Update error", ex);
            }
        }

        void LateUpdate()
        {
            try
            {
                List<Component> activeTargets = IsPickingMode ? PickedParts : PreviewParts;
                if (activeTargets.Count == 0)
                {
                    if (anyStrokeVisible) HideAllStrokes();
                    return;
                }

                for (int i = activeTargets.Count - 1; i >= 0; i--)
                {
                    if (activeTargets[i] == null) activeTargets.RemoveAt(i);
                }

                if (activeTargets.Count == 0)
                {
                    if (anyStrokeVisible) HideAllStrokes();
                    return;
                }

                if (cachedMainCam == null) cachedMainCam = Camera.main;
                float lineWidth = 0.08f;
                if (cachedMainCam != null && cachedMainCam.orthographic)
                    lineWidth = Mathf.Clamp(cachedMainCam.orthographicSize * 0.012f, 0.04f, 0.25f);

                EnsurePoolSize(activeTargets.Count);

                bool anyVisibleNow = false;
                for (int i = 0; i < strokePool.Count; i++)
                {
                    if (i >= activeTargets.Count)
                    {
                        if (strokePool[i].gameObject.activeSelf)
                            strokePool[i].gameObject.SetActive(false);
                        continue;
                    }

                    Component part = activeTargets[i];
                    if (!TryGetPartWorldBounds(part, out Bounds bounds))
                    {
                        if (strokePool[i].gameObject.activeSelf)
                            strokePool[i].gameObject.SetActive(false);
                        continue;
                    }

                    LineRenderer lr = strokePool[i];
                    if (!lr.gameObject.activeSelf)
                        lr.gameObject.SetActive(true);
                    anyVisibleNow = true;

                    lr.startWidth = lineWidth;
                    lr.endWidth = lineWidth;

                    float pad = lineWidth * 0.6f;
                    float minX = bounds.min.x - pad;
                    float maxX = bounds.max.x + pad;
                    float minY = bounds.min.y - pad;
                    float maxY = bounds.max.y + pad;
                    float z = -5f;

                    lr.positionCount = 4;
                    lr.SetPosition(0, new Vector3(minX, minY, z));
                    lr.SetPosition(1, new Vector3(maxX, minY, z));
                    lr.SetPosition(2, new Vector3(maxX, maxY, z));
                    lr.SetPosition(3, new Vector3(minX, maxY, z));
                }

                anyStrokeVisible = anyVisibleNow;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BuildHighlighterLateUpdate", "BuildPartHighlighter.LateUpdate error", ex);
            }
        }

        void EnsurePoolSize(int needed)
        {
            while (strokePool.Count < needed)
            {
                GameObject go = new GameObject($"PartWhiteStroke_{strokePool.Count}");
                LineRenderer lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.loop = true;
                lr.sortingOrder = 5000;
                lr.startColor = Color.white;
                lr.endColor = Color.white;
                if (whiteMat != null) lr.material = whiteMat;
                strokePool.Add(lr);
            }
        }

        void HideAllStrokes()
        {
            foreach (var lr in strokePool)
            {
                if (lr != null && lr.gameObject.activeSelf)
                    lr.gameObject.SetActive(false);
            }
            anyStrokeVisible = false;
        }

        bool TryGetPartWorldBounds(Component part, out Bounds combined)
        {
            combined = new Bounds();
            if (part == null) return false;

            bool hasBounds = false;
            tempRenderers.Clear();
            part.GetComponentsInChildren<Renderer>(false, tempRenderers);
            for (int i = 0; i < tempRenderers.Count; i++)
            {
                Renderer r = tempRenderers[i];
                if (r == null || r is LineRenderer) continue;
                if (!hasBounds)
                {
                    combined = r.bounds;
                    hasBounds = true;
                }
                else
                {
                    combined.Encapsulate(r.bounds);
                }
            }
            tempRenderers.Clear();

            if (!hasBounds)
            {
                combined = new Bounds(part.transform.position, new Vector3(1f, 1f, 0.1f));
                hasBounds = true;
            }

            return hasBounds;
        }
    }

    public class BuildEditorUI
    {
        enum RowKind
        {
            Group,
            Command,
            SubCommand
        }

        struct VisualRow
        {
            public RowKind Kind;
            public int GroupIndex;
            public int CommandIndex;
            public int SubCommandIndex;
        }

        enum DropPosition
        {
            None,
            Before,
            Inside,
            After
        }

        class RenderedRowEntry
        {
            public VisualRow Row;
            public RectTransform RowRect;
            public RectTransform HandleRect;
            public RectTransform HitRect;
            public Button MainButton;
            public UnityEngine.UI.Outline StrokeMain;
            public UnityEngine.UI.Outline StrokeFill;
            public string PreviewText;
            public bool WasSelected;
        }

        static GameObject miniHolder;
        static GameObject studioHolder;
        static GameObject pickerHolder;
        static GameObject partProgramPickerHolder;
        static SFS.Parts.Part partPickerTargetPart;
        static int partPickerSaveScrollOffset = 0;
        static readonly int PartProgramPickerWindowID = Builder.GetRandomID();
        const int PartPickerMaxVisibleSaves = 5;
        static Window studioWindow;
        static RectTransform studioWindowRect;
        static RectTransform workspaceBoxRect;
        static RectTransform blocksListRect;
        static RectTransform savedFilesBoxRect;
        static RectTransform dropIndicatorRect;
        static UnityEngine.UI.Image dropIndicatorImg;
        static Camera cachedUiCam;
        static bool uiCamResolved;

        static readonly Vector3[] tempCorners = new Vector3[4];
        static readonly List<VisualRow> visualRowsBuffer = new List<VisualRow>(64);

        static readonly int MiniWindowID = Builder.GetRandomID();
        static readonly int StudioWindowID = Builder.GetRandomID();
        static readonly int PickerWindowID = Builder.GetRandomID();

        static Label miniStatusLabel;
        static Label studioStatusLabel;
        static Label activeTargetLabel;
        static Label scrollInfoLabel;
        static Label pickerInfoLabel;
        static Label pickerStatusLabel;
        static Button pickerConfirmBtn;
        static Button pickerResetBtn;
        static Button topLinkProbeBtn;

        static Box dragGhostBox;
        static Label dragGhostLabel;

        static Button[] categoryButtons = new Button[13];
        static Box enginePanel;
        static Box pitchPanel;
        static Box smoothPitchPanel;
        static Box autoLandPanel;
        static Box starshipPanel;
        static Box rcsPanel;
        static Box sensorPanel;
        static Box stagePanel;
        static Box waitPanel;
        static Box logicPanel;
        static Box saveLoadPanel;
        static Box transferPanel;
        static Box dockingPanel;
        static int activeCategoryIndex = 0;

        static TextInput customThrottleInput;
        static TextInput smoothThrottleTargetInput;
        static TextInput smoothThrottleDurationInput;
        static TextInput customPitchInput;
        static TextInput smoothAltStartInput;
        static TextInput smoothAltEndInput;
        static TextInput smoothPitchStartInput;
        static TextInput smoothPitchEndInput;
        static TextInput landmarkNameInput;
        static TextInput touchdownSpeedInput;
        static AutoLandMode selectedAutoLandMode = AutoLandMode.Normal;
        static Button autoLandModeToggleBtn;
        static int catchTargetMode = 0;
        static Button catchTargetModeBtn;
        static Label catchHeightLabel;
        static TextInput catchHeightOrYInput;
        static TextInput catchOffsetXInput;
        static TextInput catchDescentSpeedInput;
        static int mechazillaTriggerAction = 0;
        static Button mechazillaTriggerBtn;
        static Button mechazillaPickArmsBtn;
        static TextInput mechazillaOffsetXInput;
        static TextInput mechazillaOffsetYInput;
        static TextInput mechazillaBoxRadiusInput;
        static readonly List<PartTargetSignature> mechazillaPickedArms = new List<PartTargetSignature>();
        static bool isPickingMechazillaArms = false;
        static TextInput rcsDurationInput;
        static TextInput customAltitudeInput;
        static TextInput makeOrbitPeInput;
        static Button transferPlanetBtn;
        static Label transferPlanetSpecLabel;
        static TextInput transferLeadSecInput;
        static TextInput transferTargetAltInput;
        static TextInput dockTargetNameInput;
        static TextInput dockDistMetersInput;
        static readonly List<SFS.WorldBase.Planet> transferBodies = new List<SFS.WorldBase.Planet>();
        static int transferSelectedBodyIndex = 0;
        static TextInput customWaitInput;
        static TextInput customLogicValueInput;
        static TextInput newGroupNameInput;
        static TextInput saveProgramNameInput;

        static Container savedFilesListContainer;
        static List<GameObject> spawnedSaveRows = new List<GameObject>();
        static int saveListScrollOffset = 0;
        static int cachedSavedProgramCount = 0;
        const int MaxVisibleSaves = 3;

        static Container probeLinksListContainer;
        static RectTransform probeLinksBoxRect;
        static Label probeLinksHeaderLabel;
        static List<GameObject> spawnedProbeLinkRows = new List<GameObject>();
        static int probeLinkScrollOffset = 0;
        const int MaxVisibleProbeLinks = 3;

        static Container blocksListContainer;
        static List<GameObject> spawnedRows = new List<GameObject>();
        static List<RenderedRowEntry> renderedEntries = new List<RenderedRowEntry>();

        static int selectedGroupIndex = 0;
        static int selectedCommandIndex = -1;
        static int selectedSubCommandIndex = -1;
        static int scrollOffset = 0;
        const int MaxVisibleRows = 10;

        static bool isDragging = false;
        static bool hasPendingDrag = false;
        static VisualRow pendingDragRow;
        static string pendingDragPreview = "";
        static Vector2 dragStartMousePos;
        static float activeDragThreshold = 8f;
        static VisualRow draggedSourceRow;
        static string draggedPreviewText = "";
        static bool hasValidDropTarget = false;
        static VisualRow dropTargetRow;
        static int dropTargetRenderedIndex = -1;
        static DropPosition dropTargetPos = DropPosition.None;
        static bool dropAppendToEndOfWorkspace = false;
        static int lastHighlightedRowIndex = -1;
        static int lastSourceDimmedRowIndex = -1;
        static float ignoreClickUntil = 0f;
        static int ignoreClickUntilFrame = -1;
        static float scrollCooldownUntil = 0f;
        static float dragEdgeScrollCooldown = 0f;
        static readonly Color DropHighlightColor = new Color(0.25f, 0.92f, 1f, 1f);
        static readonly Color SourceDragHighlightColor = new Color(1f, 0.78f, 0.25f, 0.95f);

        public static void ShowGUI()
        {
            ProgramStorage.EnsureDefaultGroup();
            ProgramSaveManager.RebindBuildPartReferences();
            ProbeLinkManager.RebindBuildPartReferences();
            selectedGroupIndex = Mathf.Clamp(selectedGroupIndex, 0, ProgramStorage.Groups.Count - 1);
            selectedCommandIndex = -1;
            selectedSubCommandIndex = -1;
            scrollOffset = 0;
            saveListScrollOffset = 0;
            probeLinkScrollOffset = 0;

            ClearStaleUiReferences();

            if (BuildPartHighlighter.Instance == null)
            {
                GameObject hlObj = new GameObject("SFSBuildPartHighlighter");
                hlObj.AddComponent<BuildPartHighlighter>();
            }

            if (WorkspaceDragController.Instance == null)
            {
                GameObject dragObj = new GameObject("SFSWorkspaceDragController");
                dragObj.AddComponent<WorkspaceDragController>();
            }

            RebuildAllWindows(startExpanded: false);
        }

        static void ClearStaleUiReferences()
        {
            miniStatusLabel = null;
            studioStatusLabel = null;
            activeTargetLabel = null;
            scrollInfoLabel = null;
            pickerInfoLabel = null;
            pickerStatusLabel = null;
            pickerConfirmBtn = null;
            pickerResetBtn = null;
            topLinkProbeBtn = null;
            dragGhostBox = null;
            dragGhostLabel = null;
            studioWindow = null;
            studioWindowRect = null;
            workspaceBoxRect = null;
            blocksListRect = null;
            savedFilesBoxRect = null;
            probeLinksBoxRect = null;
            dropIndicatorRect = null;
            dropIndicatorImg = null;
            cachedUiCam = null;
            uiCamResolved = false;
            enginePanel = null;
            smoothThrottleTargetInput = null;
            smoothThrottleDurationInput = null;
            pitchPanel = null;
            smoothPitchPanel = null;
            autoLandPanel = null;
            autoLandModeToggleBtn = null;
            starshipPanel = null;
            catchTargetModeBtn = null;
            catchHeightLabel = null;
            catchHeightOrYInput = null;
            catchOffsetXInput = null;
            catchDescentSpeedInput = null;
            mechazillaTriggerBtn = null;
            mechazillaPickArmsBtn = null;
            mechazillaOffsetXInput = null;
            mechazillaOffsetYInput = null;
            mechazillaBoxRadiusInput = null;
            isPickingMechazillaArms = false;
            rcsPanel = null;
            rcsDurationInput = null;
            sensorPanel = null;
            makeOrbitPeInput = null;
            stagePanel = null;
            waitPanel = null;
            logicPanel = null;
            saveLoadPanel = null;
            savedFilesListContainer = null;
            probeLinksListContainer = null;
            probeLinksHeaderLabel = null;
            blocksListContainer = null;
            spawnedRows.Clear();
            spawnedSaveRows.Clear();
            spawnedProbeLinkRows.Clear();
            renderedEntries.Clear();
            isDragging = false;
            hasPendingDrag = false;
            hasValidDropTarget = false;
            dropTargetRenderedIndex = -1;
            dropTargetPos = DropPosition.None;
            dropAppendToEndOfWorkspace = false;
            lastHighlightedRowIndex = -1;
            lastSourceDimmedRowIndex = -1;
        }

        public static void CancelActiveDrag()
        {
            if (!isDragging && !hasPendingDrag) return;
            ResetDragState();
            RefreshWorkspace();
        }

        static void ResetDragState()
        {
            isDragging = false;
            hasPendingDrag = false;
            hasValidDropTarget = false;
            dropTargetRenderedIndex = -1;
            dropTargetPos = DropPosition.None;
            dropAppendToEndOfWorkspace = false;
            lastHighlightedRowIndex = -1;
            lastSourceDimmedRowIndex = -1;
            SetStudioWindowDraggable(true);

            if (dragGhostBox != null)
            {
                Transform ghostTr = (Transform)dragGhostBox;
                if (ghostTr != null && ghostTr.gameObject != null)
                    ghostTr.gameObject.SetActive(false);
            }

            if (dropIndicatorRect != null && dropIndicatorRect.gameObject != null)
                dropIndicatorRect.gameObject.SetActive(false);
        }

        static void RebuildAllWindows(bool startExpanded)
        {
            if (miniHolder != null) UnityEngine.Object.Destroy(miniHolder);
            if (studioHolder != null) UnityEngine.Object.Destroy(studioHolder);
            if (pickerHolder != null) UnityEngine.Object.Destroy(pickerHolder);
            if (partProgramPickerHolder != null) UnityEngine.Object.Destroy(partProgramPickerHolder);

            miniHolder = null;
            studioHolder = null;
            pickerHolder = null;
            partProgramPickerHolder = null;
            partPickerTargetPart = null;
            ClearStaleUiReferences();

            BuildMiniWindow();
            BuildStudioWindow();
            BuildPickerWindow();

            if (startExpanded)
                SetModeStudio();
            else
                SetModeMini();

            SelectCategory(activeCategoryIndex);
            RefreshWorkspace();
            RefreshSavedFilesList();
            RefreshProbeLinksList();
        }

        static void ToggleLanguage(bool keepStudioOpen)
        {
            Localization.Toggle();
            RebuildAllWindows(keepStudioOpen);
            MsgDrawer.main.Log(Localization.T("Bahasa: Indonesia", "Language: English"));
        }

        static void SetStudioWindowDraggable(bool enabled)
        {
            if (studioWindow != null)
                studioWindow.Draggable = enabled;
        }

        static Camera GetUiCamera(GameObject root)
        {
            if (root == null) return null;
            if (uiCamResolved && root == studioHolder)
                return cachedUiCam;

            System.Type canvasType = AccessTools.TypeByName("UnityEngine.Canvas");
            if (canvasType == null) return null;

            Component canvas = root.GetComponentInParent(canvasType) ?? root.GetComponentInChildren(canvasType, true);
            if (canvas == null) return null;

            Camera resolved = null;
            object modeObj = SfsReflectionHelper.GetMember(canvas, "renderMode");
            if (modeObj == null || modeObj.ToString() != "ScreenSpaceOverlay")
            {
                Camera worldCam = SfsReflectionHelper.GetMember(canvas, "worldCamera") as Camera;
                resolved = worldCam ?? Camera.main;
            }

            if (root == studioHolder)
            {
                cachedUiCam = resolved;
                uiCamResolved = true;
            }
            return resolved;
        }

        static void GetRectScreenBounds(RectTransform rt, Camera uiCam, out float minX, out float maxX, out float minY, out float maxY)
        {
            rt.GetWorldCorners(tempCorners);
            Vector3 bl = uiCam != null ? uiCam.WorldToScreenPoint(tempCorners[0]) : tempCorners[0];
            Vector3 tr = uiCam != null ? uiCam.WorldToScreenPoint(tempCorners[2]) : tempCorners[2];
            minX = Mathf.Min(bl.x, tr.x);
            maxX = Mathf.Max(bl.x, tr.x);
            minY = Mathf.Min(bl.y, tr.y);
            maxY = Mathf.Max(bl.y, tr.y);
        }

        static bool IsScreenPointInsideRect(RectTransform rt, Vector2 screenPos, Camera uiCam)
        {
            if (rt == null) return false;
            GetRectScreenBounds(rt, uiCam, out float minX, out float maxX, out float minY, out float maxY);
            return screenPos.x >= minX && screenPos.x <= maxX &&
                   screenPos.y >= minY && screenPos.y <= maxY;
        }

        static void PositionRectAtScreenPos(RectTransform rt, Vector2 screenPos, Camera uiCam)
        {
            if (rt == null) return;
            if (uiCam == null)
            {
                rt.position = new Vector3(screenPos.x, screenPos.y, rt.position.z);
            }
            else
            {
                Vector3 refPos = studioWindowRect != null ? studioWindowRect.position : rt.position;
                float planeDist = Vector3.Dot(refPos - uiCam.transform.position, uiCam.transform.forward);
                Vector3 worldPos = uiCam.ScreenToWorldPoint(new Vector3(screenPos.x, screenPos.y, planeDist));
                rt.position = worldPos;
            }
        }

        static void PositionGhostAtScreenPos(Vector2 screenPos, Camera uiCam)
        {
            if (dragGhostBox == null) return;
            Transform ghostTr = (Transform)dragGhostBox;
            if (ghostTr == null) return;
            RectTransform ghostRt = ghostTr.GetComponent<RectTransform>();
            PositionRectAtScreenPos(ghostRt, screenPos + new Vector2(18f, -24f), uiCam);
        }

        static bool RowsEqual(VisualRow a, VisualRow b)
        {
            return a.Kind == b.Kind &&
                   a.GroupIndex == b.GroupIndex &&
                   a.CommandIndex == b.CommandIndex &&
                   a.SubCommandIndex == b.SubCommandIndex;
        }

        static bool IsValidRow(VisualRow r)
        {
            if (r.GroupIndex < 0 || r.GroupIndex >= ProgramStorage.Groups.Count)
                return false;
            if (r.Kind == RowKind.Group)
                return true;

            var cmds = ProgramStorage.Groups[r.GroupIndex].Commands;
            if (r.CommandIndex < 0 || r.CommandIndex >= cmds.Count)
                return false;
            if (r.Kind == RowKind.Command)
                return true;

            var subs = cmds[r.CommandIndex].SubCommands;
            return subs != null && r.SubCommandIndex >= 0 && r.SubCommandIndex < subs.Count;
        }

        static bool ShouldIgnoreClick()
        {
            return isDragging || Time.frameCount <= ignoreClickUntilFrame || Time.unscaledTime < ignoreClickUntil;
        }

        public static void TickWorkspaceInput()
        {
            if (studioHolder == null || !studioHolder.activeInHierarchy)
            {
                if (isDragging || hasPendingDrag) ResetDragState();
                return;
            }

            Vector2 mousePos = MouseInputHelper.MousePosition;
            Camera uiCam = GetUiCamera(studioHolder);

            if ((isDragging || hasPendingDrag) &&
                (MouseInputHelper.GetMouseDown(1) || (PlatformCompat.IsMobile && MouseInputHelper.GetTouchCount() >= 2)))
            {
                CancelActiveDrag();
                return;
            }

            float scrollY = MouseInputHelper.GetMouseScrollY();
            if (Mathf.Abs(scrollY) > 0.05f && Time.unscaledTime >= scrollCooldownUntil)
            {
                if (workspaceBoxRect != null && IsScreenPointInsideRect(workspaceBoxRect, mousePos, uiCam))
                {
                    scrollCooldownUntil = Time.unscaledTime + 0.04f;
                    int prevOffset = scrollOffset;
                    if (scrollY > 0f) ScrollUp();
                    else ScrollDown();
                    if (isDragging && scrollOffset != prevOffset)
                    {
                        lastHighlightedRowIndex = -1;
                        lastSourceDimmedRowIndex = -1;
                        dropTargetRenderedIndex = -1;
                        dropTargetPos = DropPosition.None;
                        UpdateRowDrag(mousePos, uiCam);
                    }
                }
                else if (!isDragging && activeCategoryIndex == 9 && probeLinksBoxRect != null &&
                         IsScreenPointInsideRect(probeLinksBoxRect, mousePos, uiCam))
                {
                    scrollCooldownUntil = Time.unscaledTime + 0.04f;
                    if (scrollY > 0f) ScrollProbeLinksUp();
                    else ScrollProbeLinksDown();
                }
                else if (!isDragging && activeCategoryIndex == 9 && savedFilesBoxRect != null &&
                         IsScreenPointInsideRect(savedFilesBoxRect, mousePos, uiCam))
                {
                    scrollCooldownUntil = Time.unscaledTime + 0.04f;
                    if (scrollY > 0f) ScrollSavesUp();
                    else ScrollSavesDown();
                }
            }

            if (renderedEntries.Count == 0)
            {
                if (isDragging || hasPendingDrag) ResetDragState();
                return;
            }

            if (MouseInputHelper.GetMouseDown(0))
            {
                ignoreClickUntil = 0f;
                ignoreClickUntilFrame = -1;
                hasPendingDrag = false;

                for (int i = 0; i < renderedEntries.Count; i++)
                {
                    var entry = renderedEntries[i];
                    if (IsScreenPointInsideRect(entry.HandleRect, mousePos, uiCam))
                    {
                        hasPendingDrag = true;
                        pendingDragRow = entry.Row;
                        pendingDragPreview = entry.PreviewText;
                        dragStartMousePos = mousePos;
                        activeDragThreshold = PlatformCompat.IsMobile ? 4f : 2f;
                        SetStudioWindowDraggable(false);
                        break;
                    }
                    if (IsScreenPointInsideRect(entry.HitRect, mousePos, uiCam))
                    {
                        hasPendingDrag = true;
                        pendingDragRow = entry.Row;
                        pendingDragPreview = entry.PreviewText;
                        dragStartMousePos = mousePos;
                        activeDragThreshold = PlatformCompat.IsMobile ? 12f : 8f;
                        SetStudioWindowDraggable(false);
                        break;
                    }
                }
            }

            if (MouseInputHelper.GetMouseHeld(0))
            {
                if (!isDragging && hasPendingDrag)
                {
                    if (Vector2.Distance(mousePos, dragStartMousePos) >= activeDragThreshold)
                        BeginRowDrag(pendingDragRow, pendingDragPreview, mousePos, uiCam);
                }

                if (isDragging)
                    UpdateRowDrag(mousePos, uiCam);
            }

            if (MouseInputHelper.GetMouseUp(0) || (!MouseInputHelper.GetMouseHeld(0) && (isDragging || hasPendingDrag)))
            {
                if (isDragging)
                {
                    EndRowDrag();
                }
                else if (hasPendingDrag)
                {
                    hasPendingDrag = false;
                    SetStudioWindowDraggable(true);
                }
            }
        }

        static void BeginRowDrag(VisualRow sourceRow, string previewText, Vector2 mousePos, Camera uiCam)
        {
            if (!IsValidRow(sourceRow))
            {
                hasPendingDrag = false;
                SetStudioWindowDraggable(true);
                return;
            }

            isDragging = true;
            hasPendingDrag = false;
            draggedSourceRow = sourceRow;
            draggedPreviewText = previewText ?? "";
            hasValidDropTarget = false;
            dropTargetRenderedIndex = -1;
            dropTargetPos = DropPosition.None;
            dropAppendToEndOfWorkspace = false;
            lastHighlightedRowIndex = -1;
            lastSourceDimmedRowIndex = -1;
            ignoreClickUntil = Time.unscaledTime + 0.5f;
            SetStudioWindowDraggable(false);

            if (dragGhostBox != null)
            {
                Transform ghostTr = (Transform)dragGhostBox;
                if (ghostTr != null)
                {
                    ghostTr.gameObject.SetActive(true);
                    ghostTr.SetAsLastSibling();
                    if (dragGhostLabel != null)
                        dragGhostLabel.Text = draggedPreviewText;
                    PositionGhostAtScreenPos(mousePos, uiCam);
                }
            }

            UpdateRowDrag(mousePos, uiCam);
        }

        static void UpdateRowDrag(Vector2 mousePos, Camera uiCam)
        {
            if (!IsValidRow(draggedSourceRow))
            {
                CancelActiveDrag();
                return;
            }

            ignoreClickUntil = Time.unscaledTime + 0.35f;
            PositionGhostAtScreenPos(mousePos, uiCam);

            RectTransform edgeRect = blocksListRect != null ? blocksListRect : workspaceBoxRect;
            if (edgeRect != null && Time.unscaledTime >= dragEdgeScrollCooldown)
            {
                GetRectScreenBounds(edgeRect, uiCam, out _, out _, out float listMinY, out float listMaxY);
                var allRows = BuildVisualRows();
                int maxScroll = Mathf.Max(0, allRows.Count - MaxVisibleRows);

                if (mousePos.y < listMinY + 26f && scrollOffset < maxScroll)
                {
                    dragEdgeScrollCooldown = Time.unscaledTime + 0.20f;
                    scrollOffset++;
                    RefreshWorkspace();
                    lastHighlightedRowIndex = -1;
                    lastSourceDimmedRowIndex = -1;
                    dropTargetRenderedIndex = -1;
                    dropTargetPos = DropPosition.None;
                }
                else if (mousePos.y > listMaxY - 26f && scrollOffset > 0)
                {
                    dragEdgeScrollCooldown = Time.unscaledTime + 0.20f;
                    scrollOffset--;
                    RefreshWorkspace();
                    lastHighlightedRowIndex = -1;
                    lastSourceDimmedRowIndex = -1;
                    dropTargetRenderedIndex = -1;
                    dropTargetPos = DropPosition.None;
                }
            }

            bool insideWorkspace = false;
            if (workspaceBoxRect != null)
            {
                GetRectScreenBounds(workspaceBoxRect, uiCam, out float wsMinX, out float wsMaxX, out float wsMinY, out float wsMaxY);
                insideWorkspace = mousePos.x >= wsMinX - 45f && mousePos.x <= wsMaxX + 45f &&
                                  mousePos.y >= wsMinY - 35f && mousePos.y <= wsMaxY + 35f;
            }

            bool nextValid = false;
            int nextRenderedIdx = -1;
            VisualRow nextTargetRow = default(VisualRow);
            DropPosition nextPos = DropPosition.None;
            bool nextAppendEnd = false;

            if (insideWorkspace && renderedEntries.Count > 0)
            {
                var allRows = BuildVisualRows();
                bool atBottomOfList = (scrollOffset + renderedEntries.Count >= allRows.Count);
                RectTransform lastRt = renderedEntries[renderedEntries.Count - 1].RowRect;

                if (atBottomOfList && lastRt != null)
                {
                    GetRectScreenBounds(lastRt, uiCam, out _, out _, out float lastMinY, out _);
                    if (mousePos.y < lastMinY - 4f)
                    {
                        if (draggedSourceRow.Kind == RowKind.Group)
                        {
                            int lastGroupIdx = ProgramStorage.Groups.Count - 1;
                            if (draggedSourceRow.GroupIndex != lastGroupIdx)
                            {
                                nextValid = true;
                                nextRenderedIdx = renderedEntries.Count - 1;
                                nextTargetRow = new VisualRow { Kind = RowKind.Group, GroupIndex = lastGroupIdx, CommandIndex = -1, SubCommandIndex = -1 };
                                nextPos = DropPosition.After;
                            }
                        }
                        else
                        {
                            nextValid = true;
                            nextAppendEnd = true;
                            nextRenderedIdx = renderedEntries.Count - 1;
                            nextPos = DropPosition.After;
                        }
                    }
                }

                if (!nextValid && !nextAppendEnd)
                {
                    int bestIdx = -1;
                    float bestDist = float.MaxValue;
                    float chosenMinY = 0f, chosenMaxY = 0f;

                    for (int i = 0; i < renderedEntries.Count; i++)
                    {
                        RectTransform rt = renderedEntries[i].RowRect;
                        if (rt == null) continue;
                        GetRectScreenBounds(rt, uiCam, out _, out _, out float rMinY, out float rMaxY);
                        if (mousePos.y >= rMinY && mousePos.y <= rMaxY)
                        {
                            bestIdx = i;
                            chosenMinY = rMinY;
                            chosenMaxY = rMaxY;
                            break;
                        }
                        float centerY = (rMinY + rMaxY) * 0.5f;
                        float dist = Mathf.Abs(mousePos.y - centerY);
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            bestIdx = i;
                            chosenMinY = rMinY;
                            chosenMaxY = rMaxY;
                        }
                    }

                    if (bestIdx >= 0)
                    {
                        float t = Mathf.Clamp01((mousePos.y - chosenMinY) / Mathf.Max(1f, chosenMaxY - chosenMinY));
                        VisualRow targetRow = renderedEntries[bestIdx].Row;
                        DropPosition computed = ComputeDropPosition(draggedSourceRow, targetRow, t);
                        if (computed != DropPosition.None)
                        {
                            nextValid = true;
                            nextRenderedIdx = bestIdx;
                            nextTargetRow = targetRow;
                            nextPos = computed;
                        }
                    }
                }
            }

            bool changed = nextValid != hasValidDropTarget ||
                           nextRenderedIdx != dropTargetRenderedIndex ||
                           nextPos != dropTargetPos ||
                           nextAppendEnd != dropAppendToEndOfWorkspace ||
                           !RowsEqual(nextTargetRow, dropTargetRow);

            hasValidDropTarget = nextValid;
            dropTargetRenderedIndex = nextRenderedIdx;
            dropTargetRow = nextTargetRow;
            dropTargetPos = nextPos;
            dropAppendToEndOfWorkspace = nextAppendEnd;

            if (changed || lastHighlightedRowIndex == -1)
                UpdateDragVisuals(uiCam, insideWorkspace);
        }

        static DropPosition ComputeDropPosition(VisualRow src, VisualRow dst, float normalizedY)
        {
            if (!IsValidRow(src) || !IsValidRow(dst))
                return DropPosition.None;

            if (src.Kind == RowKind.Group)
            {
                if (dst.GroupIndex == src.GroupIndex)
                    return DropPosition.None;
                if (dst.Kind == RowKind.Group)
                    return normalizedY >= 0.5f ? DropPosition.Before : DropPosition.After;
                return dst.GroupIndex > src.GroupIndex ? DropPosition.After : DropPosition.Before;
            }

            FlightCommand srcCmd = src.Kind == RowKind.Command
                ? ProgramStorage.Groups[src.GroupIndex].Commands[src.CommandIndex]
                : ProgramStorage.Groups[src.GroupIndex].Commands[src.CommandIndex].SubCommands[src.SubCommandIndex];

            if (srcCmd.IsLogicBlock)
            {
                if (RowsEqual(src, dst))
                    return DropPosition.None;
                if (dst.Kind == RowKind.SubCommand &&
                    dst.GroupIndex == src.GroupIndex &&
                    dst.CommandIndex == src.CommandIndex)
                    return DropPosition.None;

                if (dst.Kind == RowKind.Group)
                    return DropPosition.Inside;
                if (dst.Kind == RowKind.Command)
                    return normalizedY >= 0.5f ? DropPosition.Before : DropPosition.After;
                return DropPosition.After;
            }

            if (RowsEqual(src, dst))
                return DropPosition.None;

            if (dst.Kind == RowKind.Group)
                return DropPosition.Inside;

            if (dst.Kind == RowKind.Command)
            {
                FlightCommand dstCmd = ProgramStorage.Groups[dst.GroupIndex].Commands[dst.CommandIndex];
                if (dstCmd.IsLogicBlock)
                {
                    if (normalizedY >= 0.72f)
                        return DropPosition.Before;
                    if (normalizedY <= 0.28f && (!dstCmd.IsExpanded || dstCmd.SubCommands.Count == 0))
                        return DropPosition.After;
                    return DropPosition.Inside;
                }
                return normalizedY >= 0.5f ? DropPosition.Before : DropPosition.After;
            }

            return normalizedY >= 0.5f ? DropPosition.Before : DropPosition.After;
        }

        static int FindRenderedIndexForRow(VisualRow target)
        {
            for (int i = 0; i < renderedEntries.Count; i++)
            {
                if (RowsEqual(renderedEntries[i].Row, target))
                    return i;
            }
            return -1;
        }

        static void EndRowDrag()
        {
            VisualRow src = draggedSourceRow;
            VisualRow dst = dropTargetRow;
            DropPosition pos = dropTargetPos;
            bool valid = hasValidDropTarget;
            bool appendEnd = dropAppendToEndOfWorkspace;

            ignoreClickUntilFrame = Time.frameCount + 1;
            ignoreClickUntil = Time.unscaledTime + 0.08f;
            ResetDragState();

            if (valid)
                PerformRowMove(src, dst, pos, appendEnd);

            RefreshWorkspace();
        }

        static void UpdateDragVisuals(Camera uiCam, bool insideWorkspace)
        {
            int srcVisibleIdx = FindRenderedIndexForRow(draggedSourceRow);

            if (lastSourceDimmedRowIndex >= 0 && lastSourceDimmedRowIndex < renderedEntries.Count && lastSourceDimmedRowIndex != srcVisibleIdx)
            {
                var prevSrc = renderedEntries[lastSourceDimmedRowIndex];
                ModUiStyleHelper.SetOutlineState(prevSrc.StrokeMain, prevSrc.StrokeFill, prevSrc.WasSelected, Color.white);
            }
            if (lastHighlightedRowIndex >= 0 && lastHighlightedRowIndex < renderedEntries.Count && lastHighlightedRowIndex != srcVisibleIdx)
            {
                var prevDst = renderedEntries[lastHighlightedRowIndex];
                ModUiStyleHelper.SetOutlineState(prevDst.StrokeMain, prevDst.StrokeFill, prevDst.WasSelected, Color.white);
            }

            if (srcVisibleIdx >= 0 && srcVisibleIdx < renderedEntries.Count)
            {
                var srcEntry = renderedEntries[srcVisibleIdx];
                ModUiStyleHelper.SetOutlineState(srcEntry.StrokeMain, srcEntry.StrokeFill, true, SourceDragHighlightColor);
            }
            lastSourceDimmedRowIndex = srcVisibleIdx;

            int newHighlightIdx = -1;
            if (hasValidDropTarget && dropTargetPos == DropPosition.Inside &&
                dropTargetRenderedIndex >= 0 && dropTargetRenderedIndex < renderedEntries.Count &&
                dropTargetRenderedIndex != srcVisibleIdx)
            {
                newHighlightIdx = dropTargetRenderedIndex;
                var dstEntry = renderedEntries[newHighlightIdx];
                ModUiStyleHelper.SetOutlineState(dstEntry.StrokeMain, dstEntry.StrokeFill, true, DropHighlightColor);
            }
            lastHighlightedRowIndex = newHighlightIdx;

            if (dropIndicatorRect != null)
            {
                bool showLine = hasValidDropTarget &&
                                (dropAppendToEndOfWorkspace || dropTargetPos == DropPosition.Before || dropTargetPos == DropPosition.After) &&
                                dropTargetRenderedIndex >= 0 && dropTargetRenderedIndex < renderedEntries.Count &&
                                renderedEntries[dropTargetRenderedIndex].RowRect != null;

                if (showLine)
                {
                    var targetEntry = renderedEntries[dropTargetRenderedIndex];
                    GetRectScreenBounds(targetEntry.RowRect, uiCam, out float rMinX, out float rMaxX, out float rMinY, out float rMaxY);
                    bool indentSub = !dropAppendToEndOfWorkspace && targetEntry.Row.Kind == RowKind.SubCommand;

                    float lineY = (dropAppendToEndOfWorkspace || dropTargetPos == DropPosition.After)
                        ? rMinY - 2f
                        : rMaxY + 2f;
                    float centerX = (rMinX + rMaxX) * 0.5f + (indentSub ? 12f : 0f);

                    dropIndicatorRect.sizeDelta = new Vector2(indentSub ? 420f : 444f, 3.5f);
                    dropIndicatorRect.gameObject.SetActive(true);
                    PositionRectAtScreenPos(dropIndicatorRect, new Vector2(centerX, lineY), uiCam);
                    dropIndicatorRect.SetAsLastSibling();
                }
                else
                {
                    dropIndicatorRect.gameObject.SetActive(false);
                }
            }

            if (dragGhostBox != null)
            {
                Transform ghostTr = (Transform)dragGhostBox;
                if (ghostTr != null && ghostTr.gameObject.activeSelf)
                    ghostTr.SetAsLastSibling();
            }

            if (activeTargetLabel == null) return;

            if (!insideWorkspace)
            {
                activeTargetLabel.Text = Localization.T(
                    "Lepas di luar kanvas / klik kanan untuk batal",
                    "Release outside / right-click to cancel");
                return;
            }

            if (!hasValidDropTarget)
            {
                activeTargetLabel.Text = Localization.T(
                    "Geser ke posisi target lalu lepas!",
                    "Drag to target position and release!");
                return;
            }

            if (dropAppendToEndOfWorkspace)
            {
                string lastG = ProgramStorage.Groups[ProgramStorage.Groups.Count - 1].Name;
                activeTargetLabel.Text = Localization.T(
                    $"Drop into {lastG} (end)",
                    $"Drop into {lastG} (end)");
                return;
            }

            if (dropTargetRow.Kind == RowKind.Group)
            {
                string gName = ProgramStorage.Groups[dropTargetRow.GroupIndex].Name;
                if (dropTargetPos == DropPosition.Inside)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Drop into {gName}",
                        $"Drop into {gName}");
                }
                else if (dropTargetPos == DropPosition.Before)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Drop before {gName}",
                        $"Drop before {gName}");
                }
                else
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Drop after {gName}",
                        $"Drop after {gName}");
                }
            }
            else if (dropTargetRow.Kind == RowKind.Command)
            {
                var cmd = ProgramStorage.Groups[dropTargetRow.GroupIndex].Commands[dropTargetRow.CommandIndex];
                if (dropTargetPos == DropPosition.Inside && cmd.IsLogicBlock)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Nest inside {cmd.GetShortTitle()}",
                        $"Nest inside {cmd.GetShortTitle()}");
                }
                else if (dropTargetPos == DropPosition.Before)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Drop before slot {dropTargetRow.CommandIndex + 1}",
                        $"Drop before slot {dropTargetRow.CommandIndex + 1}");
                }
                else
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Drop after slot {dropTargetRow.CommandIndex + 1}",
                        $"Drop after slot {dropTargetRow.CommandIndex + 1}");
                }
            }
            else if (dropTargetRow.Kind == RowKind.SubCommand)
            {
                if (dropTargetPos == DropPosition.Before)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Drop before sub-block {dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}",
                        $"Drop before sub-block {dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}");
                }
                else
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Drop after sub-block {dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}",
                        $"Drop after sub-block {dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}");
                }
            }
        }

        static void InsertCommandRelative(List<FlightCommand> srcList, List<FlightCommand> dstList, FlightCommand moved, int dstIndex, DropPosition pos)
        {
            int targetIndex = (pos == DropPosition.After) ? dstIndex + 1 : dstIndex;
            if (srcList == dstList)
            {
                int oldIdx = srcList.IndexOf(moved);
                if (oldIdx < 0) return;
                if (oldIdx < targetIndex) targetIndex--;
                if (oldIdx == targetIndex) return;
                srcList.RemoveAt(oldIdx);
                srcList.Insert(Mathf.Clamp(targetIndex, 0, srcList.Count), moved);
            }
            else
            {
                srcList.Remove(moved);
                dstList.Insert(Mathf.Clamp(targetIndex, 0, dstList.Count), moved);
            }
        }

        static void PerformRowMove(VisualRow src, VisualRow dst, DropPosition pos, bool appendToEnd)
        {
            if (!IsValidRow(src)) return;

            if (src.Kind == RowKind.Group)
            {
                if (dst.GroupIndex < 0 || dst.GroupIndex >= ProgramStorage.Groups.Count) return;
                int srcG = src.GroupIndex;
                int targetIdx = (pos == DropPosition.After) ? dst.GroupIndex + 1 : dst.GroupIndex;
                if (srcG < targetIdx) targetIdx--;
                targetIdx = Mathf.Clamp(targetIdx, 0, ProgramStorage.Groups.Count - 1);
                if (srcG == targetIdx) return;

                CommandGroup movedGroup = ProgramStorage.Groups[srcG];
                ProgramStorage.Groups.RemoveAt(srcG);
                ProgramStorage.Groups.Insert(targetIdx, movedGroup);

                selectedGroupIndex = targetIdx;
                selectedCommandIndex = -1;
                selectedSubCommandIndex = -1;
                ScrollToRow(FindVisualRowIndex(RowKind.Group, selectedGroupIndex, -1, -1));
                return;
            }

            List<FlightCommand> srcList = src.Kind == RowKind.Command
                ? ProgramStorage.Groups[src.GroupIndex].Commands
                : ProgramStorage.Groups[src.GroupIndex].Commands[src.CommandIndex].SubCommands;
            int srcIdx = src.Kind == RowKind.Command ? src.CommandIndex : src.SubCommandIndex;
            if (srcList == null || srcIdx < 0 || srcIdx >= srcList.Count) return;
            FlightCommand moved = srcList[srcIdx];
            if (moved == null) return;

            if (appendToEnd)
            {
                int lastGroupIdx = ProgramStorage.Groups.Count - 1;
                CommandGroup lastGroup = ProgramStorage.Groups[lastGroupIdx];
                lastGroup.IsExpanded = true;
                srcList.Remove(moved);
                lastGroup.Commands.Add(moved);
                SelectMovedCommand(moved);
                ScrollToRow(FindVisualRowIndex(RowKind.Command, selectedGroupIndex, selectedCommandIndex, selectedSubCommandIndex));
                return;
            }

            if (!IsValidRow(dst)) return;

            CommandGroup dstGroup = ProgramStorage.Groups[dst.GroupIndex];
            FlightCommand dstCmd = (dst.CommandIndex >= 0 && dst.CommandIndex < dstGroup.Commands.Count)
                ? dstGroup.Commands[dst.CommandIndex] : null;
            FlightCommand dstSub = (dstCmd != null && dst.SubCommandIndex >= 0 && dst.SubCommandIndex < dstCmd.SubCommands.Count)
                ? dstCmd.SubCommands[dst.SubCommandIndex] : null;

            if (moved == dstCmd || moved == dstSub) return;

            if (moved.IsLogicBlock)
            {
                if (dst.Kind == RowKind.Group)
                {
                    dstGroup.IsExpanded = true;
                    InsertCommandRelative(srcList, dstGroup.Commands, moved, 0, DropPosition.Before);
                }
                else if (dstCmd != null)
                {
                    int dstCmdIdx = dstGroup.Commands.IndexOf(dstCmd);
                    if (dstCmdIdx < 0) return;
                    DropPosition effectivePos = dst.Kind == RowKind.SubCommand ? DropPosition.After : pos;
                    InsertCommandRelative(srcList, dstGroup.Commands, moved, dstCmdIdx, effectivePos);
                }
            }
            else
            {
                if (dst.Kind == RowKind.Group)
                {
                    dstGroup.IsExpanded = true;
                    InsertCommandRelative(srcList, dstGroup.Commands, moved, 0, DropPosition.Before);
                }
                else if (dst.Kind == RowKind.Command && dstCmd != null)
                {
                    if (dstCmd.IsLogicBlock && pos == DropPosition.Inside)
                    {
                        srcList.Remove(moved);
                        dstCmd.IsExpanded = true;
                        dstCmd.SubCommands.Add(moved);
                    }
                    else
                    {
                        int dstCmdIdx = dstGroup.Commands.IndexOf(dstCmd);
                        if (dstCmdIdx < 0) return;
                        InsertCommandRelative(srcList, dstGroup.Commands, moved, dstCmdIdx, pos);
                    }
                }
                else if (dst.Kind == RowKind.SubCommand && dstCmd != null && dstSub != null)
                {
                    int dstSubIdx = dstCmd.SubCommands.IndexOf(dstSub);
                    if (dstSubIdx < 0) return;
                    dstCmd.IsExpanded = true;
                    InsertCommandRelative(srcList, dstCmd.SubCommands, moved, dstSubIdx, pos);
                }
            }

            SelectMovedCommand(moved);
            RowKind finalKind = selectedSubCommandIndex >= 0 ? RowKind.SubCommand : RowKind.Command;
            ScrollToRow(FindVisualRowIndex(finalKind, selectedGroupIndex, selectedCommandIndex, selectedSubCommandIndex));
        }

        static void SelectMovedCommand(FlightCommand target)
        {
            for (int g = 0; g < ProgramStorage.Groups.Count; g++)
            {
                var cmds = ProgramStorage.Groups[g].Commands;
                for (int c = 0; c < cmds.Count; c++)
                {
                    if (cmds[c] == target)
                    {
                        selectedGroupIndex = g;
                        selectedCommandIndex = c;
                        selectedSubCommandIndex = -1;
                        return;
                    }

                    var subs = cmds[c].SubCommands;
                    for (int s = 0; s < subs.Count; s++)
                    {
                        if (subs[s] == target)
                        {
                            selectedGroupIndex = g;
                            selectedCommandIndex = c;
                            selectedSubCommandIndex = s;
                            return;
                        }
                    }
                }
            }
        }

        static void BuildMiniWindow()
        {
            miniHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightProgramMini");
            Window miniWin = Builder.CreateWindow(miniHolder.transform, MiniWindowID, 295, 190, -350, 260, true, true, 0.95f, "Flight Program");
            miniWin.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(8, 8, 8, 8));
            PlatformCompat.ApplyMobileWindowLayout(miniHolder, miniWin, 295f, 190f, dockTopRight: false, reserveBottomControls: true);

            miniStatusLabel = Builder.CreateLabel(miniWin, 265, 28, 0, 0, "");
            Builder.CreateButton(miniWin, 265, 44, 0, 0, SetModeStudio,
                Localization.T("Buka Editor", "Open Editor"));
            Builder.CreateButton(miniWin, 265, 36, 0, 0, () => ToggleLanguage(false),
                Localization.T("Bahasa: Indonesia (ID)", "Language: English (EN)"));
        }

        static void BuildPickerWindow()
        {
            pickerHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightProgramPartPicker");
            Window pickerWin = Builder.CreateWindow(pickerHolder.transform, PickerWindowID, 395, 215, -320, 250, true, true, 0.96f,
                Localization.T("Pilih Part di Roket", "Pick Rocket Parts"));
            pickerWin.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(10, 10, 10, 10));
            PlatformCompat.ApplyMobileWindowLayout(pickerHolder, pickerWin, 395f, 215f, dockTopRight: false, reserveBottomControls: true);

            pickerInfoLabel = Builder.CreateLabel(pickerWin, 365, 46, 0, 0,
                Localization.T("Klik mesin/separator di roket.\nStroke putih = part terpilih.",
                               "Click engines/separators on rocket.\nWhite stroke = selected part."));
            pickerStatusLabel = Builder.CreateLabel(pickerWin, 365, 28, 0, 0,
                Localization.T("Terpilih: 0 part", "Selected: 0 parts"));

            Container pickerBtns = Builder.CreateContainer(pickerWin);
            pickerBtns.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 8);
            ModUiStyleHelper.SetFixedSize((Transform)pickerBtns, 368, 44);

            pickerConfirmBtn = Builder.CreateButton(pickerBtns, 184, 42, 0, 0, ConfirmPickedParts,
                Localization.T("Simpan ke Program", "Save to Program"));
            pickerResetBtn = Builder.CreateButton(pickerBtns, 84, 42, 0, 0, ResetPickedParts, "Reset");
            Builder.CreateButton(pickerBtns, 84, 42, 0, 0, CancelPickedParts,
                Localization.T("Batal", "Cancel"));
        }

        static float cachedNativeButtonFontSize = -1f;
        static System.Type cachedTmpBaseType;
        static PropertyInfo cachedTmpFontSizeProp;
        static PropertyInfo cachedTmpFontSizeMaxProp;
        static PropertyInfo cachedTmpAutoSizeProp;

        static float GetNativeButtonFontSize(Button btn)
        {
            if (cachedNativeButtonFontSize > 1f)
                return cachedNativeButtonFontSize;
            if (btn == null || (Transform)btn == null)
                return 22f;
            try
            {
                if (cachedTmpBaseType == null)
                {
                    cachedTmpBaseType = AccessTools.TypeByName("TMPro.TMP_Text");
                    if (cachedTmpBaseType != null)
                    {
                        cachedTmpFontSizeProp = AccessTools.Property(cachedTmpBaseType, "fontSize");
                        cachedTmpFontSizeMaxProp = AccessTools.Property(cachedTmpBaseType, "fontSizeMax");
                        cachedTmpAutoSizeProp = AccessTools.Property(cachedTmpBaseType, "enableAutoSizing");
                    }
                }
                if (cachedTmpBaseType != null)
                {
                    Component tmp = ((Transform)btn).gameObject.GetComponentInChildren(cachedTmpBaseType, true);
                    if (tmp != null)
                    {
                        bool autoSize = cachedTmpAutoSizeProp != null && (bool)cachedTmpAutoSizeProp.GetValue(tmp, null);
                        float maxSz = cachedTmpFontSizeMaxProp != null ? Convert.ToSingle(cachedTmpFontSizeMaxProp.GetValue(tmp, null)) : 0f;
                        float curSz = cachedTmpFontSizeProp != null ? Convert.ToSingle(cachedTmpFontSizeProp.GetValue(tmp, null)) : 0f;
                        float resolved = (autoSize && maxSz > 1f) ? maxSz : (curSz > 1f ? curSz : maxSz);
                        if (resolved > 1f)
                        {
                            cachedNativeButtonFontSize = resolved;
                            return cachedNativeButtonFontSize;
                        }
                    }
                }
            }
            catch { }
            return 22f;
        }

        static Button CreatePaletteButton(Transform parent, float w, float h, Action onClick, string label, bool formatIcons = false)
        {
            Button btn = Builder.CreateButton(parent, (int)w, (int)h, 0, 0, onClick, label);
            if (formatIcons)
                btn.Text = ModIconLibrary.FormatRichTextIcons(btn.Text, btn);
            return btn;
        }

        static Button CreateIconOnlyButton(Transform parent, float w, float h, Action onClick, ModIconId iconId, float iconSize, Color tint)
        {
            Button btn = Builder.CreateButton(parent, (int)w, (int)h, 0, 0, onClick, "");
            ModIconLibrary.AttachIconToButton(btn, iconId, iconSize, 0f, 0f, 0f, true, tint);
            return btn;
        }

        static void BuildStudioWindow()
        {
            studioHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightProgramStudio");
            Window studioWin = Builder.CreateWindow(studioHolder.transform, StudioWindowID, 1060, 670, 0, 0, true, true, 0.96f, "Flight Program");
            studioWin.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(10, 10, 10, 10));
            PlatformCompat.ApplyMobileWindowLayout(studioHolder, studioWin, 1060f, 670f, dockTopRight: false, reserveBottomControls: false);
            studioWindow = studioWin;
            studioWindowRect = ((Transform)studioWin).GetComponent<RectTransform>();

            Color uiIconTint = new Color(0.94f, 0.96f, 1f, 0.95f);

            Container topBar = Builder.CreateContainer(studioWin);
            topBar.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)topBar, 1036, 40);

            Builder.CreateButton(topBar, 124, 36, 0, 0, SetModeMini,
                Localization.T("Perkecil", "Minimize"));

            Button langBtn = Builder.CreateButton(topBar, 114, 36, 0, 0, () => ToggleLanguage(true),
                Localization.T("Bahasa: ID", "Lang: EN"));
            ModUiStyleHelper.SetButtonStroke(langBtn, true);

            studioStatusLabel = Builder.CreateLabel(topBar, 256, 36, 0, 0, "");

            topLinkProbeBtn = Builder.CreateButton(topBar, 164, 36, 0, 0, StartProbePickerMode,
                Localization.T("Link Probe", "Link Probe"));
            ModUiStyleHelper.SetButtonStroke(topLinkProbeBtn, true);

            Builder.CreateButton(topBar, 172, 36, 0, 0, RemoveLastCommandInTarget,
                Localization.T("Hapus Terakhir", "Undo Last"));
            Builder.CreateButton(topBar, 166, 36, 0, 0, ClearAll,
                Localization.T("Reset Semua", "Clear All"));

            Container mainBody = Builder.CreateContainer(studioWin);
            mainBody.CreateLayoutGroup(Type.Horizontal, TextAnchor.UpperCenter, 10);
            ModUiStyleHelper.SetFixedSize((Transform)mainBody, 1036, 520);

            Box sidebarBox = Builder.CreateBox(mainBody, 196, 515, 0, 0, 0.35f);
            sidebarBox.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 3, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)sidebarBox, 196, 515);

            Builder.CreateLabel(sidebarBox, 176, 22, 0, 0, Localization.T("KATEGORI", "CATEGORIES"));
            categoryButtons[0] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(0), Localization.T("Mesin", "Engines"));
            categoryButtons[1] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(1), Localization.T("Kendali Pitch", "Pitch Control"));
            categoryButtons[2] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(2), "Smooth Pitch");
            categoryButtons[3] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(3), "Autopilot");
            categoryButtons[10] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(10), "Starship");
            categoryButtons[11] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(11), Localization.T("Transfer", "Transfer"));
            categoryButtons[12] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(12), "Docking");
            categoryButtons[4] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(4), "RCS (WASD)");
            categoryButtons[5] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(5), Localization.T("Alt & Orbit", "Alt & Orbit"));
            categoryButtons[6] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(6), Localization.T("Stage & Part", "Stage & Parts"));
            categoryButtons[7] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(7), Localization.T("Waktu", "Time"));
            categoryButtons[8] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(8), Localization.T("Logika", "Logic"));
            categoryButtons[9] = Builder.CreateButton(sidebarBox, 176, 30, 0, 0, () => SelectCategory(9), "Save & Load");

            float nativeBtnFont = GetNativeButtonFontSize(categoryButtons[0]);
            float catMinFont = Mathf.Max(14f, nativeBtnFont - 4f);
            Color catIconTint = new Color(0.92f, 0.94f, 0.98f, 0.92f);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[0], ModIconId.Throttle, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[1], ModIconId.Pitch, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[2], ModIconId.SmoothPitch, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[3], ModIconId.LandingTarget, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[10], ModIconId.Catch, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[11], ModIconId.Transfer, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[12], ModIconId.Docking, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[4], ModIconId.Rcs, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[5], ModIconId.Orbit, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[6], ModIconId.StageSep, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[7], ModIconId.Clock, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[8], ModIconId.Logic, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);
            ModIconLibrary.AttachLeftIconToButton(categoryButtons[9], ModIconId.SaveLoad, 18f, 8f, 7f, 6f, catIconTint, catMinFont, nativeBtnFont);

            Container paletteHolder = Builder.CreateContainer(mainBody);
            paletteHolder.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 0);
            ModUiStyleHelper.SetFixedSize((Transform)paletteHolder, 326, 515);

            enginePanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            enginePanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 5, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)enginePanel, 326, 515);
            Builder.CreateLabel(enginePanel, 304, 24, 0, 0, Localization.T("BLOK MESIN", "ENGINE BLOCKS"));
            CreatePaletteButton(enginePanel, 304, 32, () => AddCommand(CommandType.SetThrottle, 1f), "Throttle 100%");
            CreatePaletteButton(enginePanel, 304, 32, () => AddCommand(CommandType.SetThrottle, 0.5f), "Throttle 50%");
            CreatePaletteButton(enginePanel, 304, 32, () => AddCommand(CommandType.SetThrottle, 0f), "Throttle 0%");
            Builder.CreateLabel(enginePanel, 304, 20, 0, 0, Localization.T("Throttle (%):", "Throttle (%):"));
            customThrottleInput = Builder.CreateTextInput(enginePanel, 304, 32, 0, 0, "80");
            CreatePaletteButton(enginePanel, 304, 32, AddCustomThrottle, Localization.T("Atur Throttle", "Set Throttle"));
            Builder.CreateLabel(enginePanel, 304, 22, 0, 0, "SMOOTH THROTTLE");
            Container stRow1 = Builder.CreateContainer(enginePanel);
            stRow1.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)stRow1, 304, 32);
            Builder.CreateLabel(stRow1, 144, 30, 0, 0, "Target (%):");
            smoothThrottleTargetInput = Builder.CreateTextInput(stRow1, 154, 32, 0, 0, "0");
            Container stRow2 = Builder.CreateContainer(enginePanel);
            stRow2.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)stRow2, 304, 32);
            Builder.CreateLabel(stRow2, 144, 30, 0, 0, Localization.T("Durasi (dtk):", "Duration (s):"));
            smoothThrottleDurationInput = Builder.CreateTextInput(stRow2, 154, 32, 0, 0, "2");
            CreatePaletteButton(enginePanel, 304, 34, AddCustomSmoothThrottle, Localization.T("Tambah Smooth Throttle", "Add Smooth Throttle"));
            CreatePaletteButton(enginePanel, 304, 32,
                () => AddCommand(CommandType.SmoothThrottle, 0f, null, 2f), "Smooth 100% -> 0% (2s)", formatIcons: true);
            CreatePaletteButton(enginePanel, 304, 32,
                () => AddCommand(CommandType.SmoothThrottle, 50f, null, 1.5f), "Smooth 100% -> 50% (1.5s)", formatIcons: true);

            pitchPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            pitchPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)pitchPanel, 326, 515);
            Builder.CreateLabel(pitchPanel, 304, 26, 0, 0, Localization.T("KENDALI PITCH", "PITCH CONTROL"));
            CreatePaletteButton(pitchPanel, 304, 36, () => AddCommand(CommandType.LockPitch, 0f), Localization.T("Pitch 0° (Tegak)", "Pitch 0° (Vertical)"));
            CreatePaletteButton(pitchPanel, 304, 36, () => AddCommand(CommandType.LockPitch, 30f), Localization.T("Pitch +30° (Kanan)", "Pitch +30° (Right)"));
            CreatePaletteButton(pitchPanel, 304, 36, () => AddCommand(CommandType.LockPitch, -75f), "Pitch -75° (Boostback)");
            CreatePaletteButton(pitchPanel, 304, 36, () => AddCommand(CommandType.LockRetrograde), "Lock Retrograde");
            CreatePaletteButton(pitchPanel, 304, 36, () => AddCommand(CommandType.LockPrograde), "Lock Prograde");
            Builder.CreateLabel(pitchPanel, 304, 22, 0, 0, Localization.T("Sudut (-180 s/d 180):", "Angle (-180 to 180):"));
            customPitchInput = Builder.CreateTextInput(pitchPanel, 304, 36, 0, 0, "45");
            CreatePaletteButton(pitchPanel, 304, 36, AddCustomPitch, Localization.T("Kunci Sudut Pitch", "Lock Pitch Angle"));
            CreatePaletteButton(pitchPanel, 304, 34, () => AddCommand(CommandType.UnlockSteering), Localization.T("Lepas Kendali", "Unlock Steering"));

            smoothPitchPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            smoothPitchPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)smoothPitchPanel, 326, 515);
            Builder.CreateLabel(smoothPitchPanel, 304, 24, 0, 0, "SMOOTH PITCH");
            Builder.CreateLabel(smoothPitchPanel, 304, 34, 0, 0,
                Localization.T("Sudut bergerak halus sesuai\nketinggian (Gravity Turn).",
                               "Smoothly glides pitch over\naltitude range (Gravity Turn)."));

            Container spRow1 = Builder.CreateContainer(smoothPitchPanel);
            spRow1.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow1, 304, 36);
            Builder.CreateLabel(spRow1, 138, 32, 0, 0, Localization.T("Alt Awal (m):", "Start Alt (m):"));
            smoothAltStartInput = Builder.CreateTextInput(spRow1, 160, 34, 0, 0, "1000");

            Container spRow2 = Builder.CreateContainer(smoothPitchPanel);
            spRow2.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow2, 304, 36);
            Builder.CreateLabel(spRow2, 138, 32, 0, 0, Localization.T("Alt Akhir (m):", "End Alt (m):"));
            smoothAltEndInput = Builder.CreateTextInput(spRow2, 160, 34, 0, 0, "25000");

            Container spRow3 = Builder.CreateContainer(smoothPitchPanel);
            spRow3.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow3, 304, 36);
            Builder.CreateLabel(spRow3, 138, 32, 0, 0, Localization.T("Pitch Awal (°):", "Start Pitch (°):"));
            smoothPitchStartInput = Builder.CreateTextInput(spRow3, 160, 34, 0, 0, "0");

            Container spRow4 = Builder.CreateContainer(smoothPitchPanel);
            spRow4.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow4, 304, 36);
            Builder.CreateLabel(spRow4, 138, 32, 0, 0, Localization.T("Pitch Akhir (°):", "End Pitch (°):"));
            smoothPitchEndInput = Builder.CreateTextInput(spRow4, 160, 34, 0, 0, "75");

            Button addSmoothBtn = CreatePaletteButton(smoothPitchPanel, 304, 40, AddCustomSmoothPitch,
                Localization.T("Tambah Smooth Pitch", "Add Smooth Pitch"));
            ModUiStyleHelper.SetButtonStroke(addSmoothBtn, true);

            Builder.CreateLabel(smoothPitchPanel, 304, 22, 0, 0, Localization.T("Preset Cepat:", "Quick Presets:"));
            CreatePaletteButton(smoothPitchPanel, 304, 36,
                () => AddCommand(CommandType.SmoothPitchByAltitude, 1000f, null, 25000f, 0f, 75f),
                "Turn 1-25 km (0° -> 75°)", formatIcons: true);
            CreatePaletteButton(smoothPitchPanel, 304, 36,
                () => AddCommand(CommandType.SmoothPitchByAltitude, 2000f, null, 30000f, 0f, 65f),
                "Heavy 2-30 km (0° -> 65°)", formatIcons: true);
            CreatePaletteButton(smoothPitchPanel, 304, 36,
                () => AddCommand(CommandType.SmoothPitchByAltitude, 25000f, null, 35000f, 75f, 90f),
                "Orbit 25-35 km (75° -> 90°)", formatIcons: true);

            autoLandPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            autoLandPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 7, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)autoLandPanel, 326, 515);
            Builder.CreateLabel(autoLandPanel, 304, 26, 0, 0, "AUTO-LAND LANDMARK");
            Builder.CreateLabel(autoLandPanel, 304, 38, 0, 0,
                Localization.T("Auto-target landmark planet &\nmendarat mulus.",
                               "Auto-targets planet landmark &\nlands smoothly."));

            autoLandModeToggleBtn = CreatePaletteButton(autoLandPanel, 304, 36,
                ToggleAutoLandMode, GetAutoLandModeButtonText());
            ModUiStyleHelper.SetButtonStroke(autoLandModeToggleBtn, true);

            CreatePaletteButton(autoLandPanel, 304, 36,
                () => AddCommand(CommandType.AutoLandLandmark, 2.5f, null, (float)selectedAutoLandMode, 0f, 0f, "Launchpad"),
                Localization.T("Mendarat di Launchpad", "Land at Launchpad (RTLS)"));
            CreatePaletteButton(autoLandPanel, 304, 36,
                () => AddCommand(CommandType.AutoLandLandmark, 2.5f, null, (float)selectedAutoLandMode, 0f, 0f, "Nearest"),
                Localization.T("Mendarat di Terdekat", "Land at Nearest Landmark"));

            Builder.CreateLabel(autoLandPanel, 304, 22, 0, 0,
                Localization.T("Nama Landmark (atau Sudut °):", "Landmark Name (or Angle °):"));
            landmarkNameInput = Builder.CreateTextInput(autoLandPanel, 304, 36, 0, 0, "Sea of Tranquility");

            Container tdRow = Builder.CreateContainer(autoLandPanel);
            tdRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)tdRow, 304, 36);
            Builder.CreateLabel(tdRow, 160, 32, 0, 0, Localization.T("Speed Sentuh (m/s):", "Touchdown (m/s):"));
            touchdownSpeedInput = Builder.CreateTextInput(tdRow, 138, 34, 0, 0, "2.5");

            Button addLandBtn = CreatePaletteButton(autoLandPanel, 304, 40, AddCustomAutoLand,
                Localization.T("Tambah Auto-Land", "Add Auto-Land"));
            ModUiStyleHelper.SetButtonStroke(addLandBtn, true);

            Builder.CreateLabel(autoLandPanel, 304, 54, 0, 0,
                Localization.T("Contoh: Launchpad, Nearest,\nTycho, Tranquility, Olympus.\n(Aktifkan mesin landing dulu)",
                               "Examples: Launchpad, Nearest,\nTycho, Tranquility, Olympus.\n(Ensure landing engines are on)"));

            starshipPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            starshipPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)starshipPanel, 326, 515);

            Builder.CreateLabel(starshipPanel, 304, 22, 0, 0, "STARSHIP & MECHAZILLA");
            catchTargetModeBtn = CreatePaletteButton(starshipPanel, 304, 32,
                ToggleCatchTargetMode, GetCatchTargetModeButtonText());
            ModUiStyleHelper.SetButtonStroke(catchTargetModeBtn, true);

            Container catchYRow = Builder.CreateContainer(starshipPanel);
            catchYRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)catchYRow, 304, 32);
            catchHeightLabel = Builder.CreateLabel(catchYRow, 160, 28, 0, 0, GetCatchHeightLabelText());
            catchHeightOrYInput = Builder.CreateTextInput(catchYRow, 138, 30, 0, 0, catchTargetMode == 0 ? "0" : "35");

            Container catchXSpdRow = Builder.CreateContainer(starshipPanel);
            catchXSpdRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)catchXSpdRow, 304, 32);
            Builder.CreateLabel(catchXSpdRow, 74, 28, 0, 0, "Calib X:");
            catchOffsetXInput = Builder.CreateTextInput(catchXSpdRow, 66, 30, 0, 0, "0");
            Builder.CreateLabel(catchXSpdRow, 52, 28, 0, 0, "Spd:");
            catchDescentSpeedInput = Builder.CreateTextInput(catchXSpdRow, 94, 30, 0, 0, "1.0");

            Button addShCatchBtn = CreatePaletteButton(starshipPanel, 304, 34,
                AddSuperHeavyCatchCommand, "Super Heavy Catch");
            ModUiStyleHelper.SetButtonStroke(addShCatchBtn, true);

            Button addSsCatchBtn = CreatePaletteButton(starshipPanel, 304, 34,
                AddStarshipCatchCommand, "Starship Catch");
            ModUiStyleHelper.SetButtonStroke(addSsCatchBtn, true);

            Builder.CreateLabel(starshipPanel, 304, 22, 0, 0, "MECHAZILLA TOWER LINK");
            mechazillaPickArmsBtn = CreatePaletteButton(starshipPanel, 304, 34,
                StartMechazillaArmsPicker, GetMechazillaPickArmsButtonText());
            ModUiStyleHelper.SetButtonStroke(mechazillaPickArmsBtn, mechazillaPickedArms.Count > 0);

            Container armOffRow = Builder.CreateContainer(starshipPanel);
            armOffRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)armOffRow, 304, 32);
            Builder.CreateLabel(armOffRow, 60, 28, 0, 0, "Arm X:");
            mechazillaOffsetXInput = Builder.CreateTextInput(armOffRow, 82, 30, 0, 0, "0");
            Builder.CreateLabel(armOffRow, 60, 28, 0, 0, "Arm Y:");
            mechazillaOffsetYInput = Builder.CreateTextInput(armOffRow, 82, 30, 0, 0, "0");

            Container armRadRow = Builder.CreateContainer(starshipPanel);
            armRadRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)armRadRow, 304, 32);
            Builder.CreateLabel(armRadRow, 160, 28, 0, 0, Localization.T("Box Catch (m):", "Catch Radius (m):"));
            mechazillaBoxRadiusInput = Builder.CreateTextInput(armRadRow, 138, 30, 0, 0, "2.5");

            mechazillaTriggerBtn = CreatePaletteButton(starshipPanel, 304, 32,
                ToggleMechazillaTriggerAction, GetMechazillaTriggerButtonText());
            ModUiStyleHelper.SetButtonStroke(mechazillaTriggerBtn, true);

            Button addTowerBtn = CreatePaletteButton(starshipPanel, 304, 34,
                AddMechazillaTowerCommand, "Add Mechazilla Tower");
            ModUiStyleHelper.SetButtonStroke(addTowerBtn, true);

            rcsPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            rcsPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)rcsPanel, 326, 515);
            Builder.CreateLabel(rcsPanel, 304, 24, 0, 0, Localization.T("RCS WASD OTOMATIS", "AUTO RCS (WASD)"));
            Builder.CreateLabel(rcsPanel, 304, 46, 0, 0,
                Localization.T("Kalibrasi otomatis arah roket.\nEngine mati saat RCS dorong,\nlalu nyala lagi setelah selesai.",
                               "Auto-calibrates to rocket axes.\nEngine cuts off during RCS push,\nthen re-ignites when finished."));

            Container rcsToggleRow = Builder.CreateContainer(rcsPanel);
            rcsToggleRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)rcsToggleRow, 304, 36);
            CreatePaletteButton(rcsToggleRow, 149, 34, () => AddCommand(CommandType.SetRcsState, 1f), "RCS ON");
            CreatePaletteButton(rcsToggleRow, 149, 34, () => AddCommand(CommandType.SetRcsState, 0f), "RCS OFF");

            Container rcsDurRow = Builder.CreateContainer(rcsPanel);
            rcsDurRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)rcsDurRow, 304, 36);
            Builder.CreateLabel(rcsDurRow, 154, 32, 0, 0, Localization.T("Durasi RCS (dtk):", "RCS Time (sec):"));
            rcsDurationInput = Builder.CreateTextInput(rcsDurRow, 144, 34, 0, 0, "2");

            Container rcsTopRow = Builder.CreateContainer(rcsPanel);
            rcsTopRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)rcsTopRow, 304, 38);
            Button rcsWBtn = CreatePaletteButton(rcsTopRow, 174, 36, () => AddCustomRcsThrust("W"),
                Localization.T("W Maju", "W Forward"));
            ModUiStyleHelper.SetButtonStroke(rcsWBtn, true);

            Container rcsBottomRow = Builder.CreateContainer(rcsPanel);
            rcsBottomRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)rcsBottomRow, 304, 38);
            Button rcsABtn = CreatePaletteButton(rcsBottomRow, 97, 36, () => AddCustomRcsThrust("A"),
                Localization.T("A Kiri", "A Left"));
            Button rcsSBtn = CreatePaletteButton(rcsBottomRow, 97, 36, () => AddCustomRcsThrust("S"),
                Localization.T("S Mundur", "S Back"));
            Button rcsDBtn = CreatePaletteButton(rcsBottomRow, 97, 36, () => AddCustomRcsThrust("D"),
                Localization.T("D Kanan", "D Right"));
            ModUiStyleHelper.SetButtonStroke(rcsABtn, true);
            ModUiStyleHelper.SetButtonStroke(rcsSBtn, true);
            ModUiStyleHelper.SetButtonStroke(rcsDBtn, true);

            Builder.CreateLabel(rcsPanel, 304, 22, 0, 0, Localization.T("Preset Cepat:", "Quick Presets:"));
            CreatePaletteButton(rcsPanel, 304, 34,
                () => AddCommand(CommandType.RcsThrust, 2f, null, 0f, 0f, 0f, "S"),
                Localization.T("S Mundur 2 dtk", "S Back 2s"));
            CreatePaletteButton(rcsPanel, 304, 34,
                () => AddCommand(CommandType.RcsThrust, 2f, null, 0f, 0f, 0f, "W"),
                Localization.T("W Maju 2 dtk", "W Forward 2s"));
            CreatePaletteButton(rcsPanel, 304, 34,
                () => AddCommand(CommandType.RcsThrust, 1.5f, null, 0f, 0f, 0f, "A"),
                Localization.T("A Kiri 1.5 dtk", "A Left 1.5s"));
            CreatePaletteButton(rcsPanel, 304, 34,
                () => AddCommand(CommandType.RcsThrust, 1.5f, null, 0f, 0f, 0f, "D"),
                Localization.T("D Kanan 1.5 dtk", "D Right 1.5s"));

            sensorPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            sensorPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)sensorPanel, 326, 515);
            Builder.CreateLabel(sensorPanel, 304, 20, 0, 0, Localization.T("SENSOR & ORBIT (WAIT)", "ALTITUDE & ORBIT (WAIT)"));
            CreatePaletteButton(sensorPanel, 304, 30, () => AddCommand(CommandType.WaitReachApoapsis),
                Localization.T("Tunggu Apoapsis", "Wait for Apoapsis"));
            CreatePaletteButton(sensorPanel, 304, 30, () => AddCommand(CommandType.WaitReachPeriapsis),
                Localization.T("Tunggu Periapsis", "Wait for Periapsis"));
            CreatePaletteButton(sensorPanel, 304, 30, () => AddCommand(CommandType.WaitSeparation),
                Localization.T("Tunggu Terpisah", "Wait for Separation"));
            Builder.CreateLabel(sensorPanel, 304, 18, 0, 0, Localization.T("Target Ketinggian (meter):", "Target Altitude (meters):"));
            customAltitudeInput = Builder.CreateTextInput(sensorPanel, 304, 30, 0, 0, "35000");
            CreatePaletteButton(sensorPanel, 304, 30, () => AddCustomOrbitWait(CommandType.WaitAltitudeAbove),
                Localization.T("Tunggu Alt di Atas", "Wait Altitude Above"));
            CreatePaletteButton(sensorPanel, 304, 30, () => AddCustomOrbitWait(CommandType.WaitAltitudeBelow),
                Localization.T("Tunggu Alt di Bawah", "Wait Altitude Below"));
            CreatePaletteButton(sensorPanel, 304, 30, () => AddCustomOrbitWait(CommandType.WaitApoapsisAbove),
                Localization.T("Tunggu Ap di Atas", "Wait Apoapsis Above"));
            CreatePaletteButton(sensorPanel, 304, 30, () => AddCustomOrbitWait(CommandType.WaitPeriapsisAbove),
                Localization.T("Tunggu Pe di Atas", "Wait Periapsis Above"));
            Builder.CreateLabel(sensorPanel, 304, 20, 0, 0, Localization.T("BUAT ORBIT (OTOMATIS)", "MAKE ORBIT (AUTO)"));
            CreatePaletteButton(sensorPanel, 304, 32,
                () => AddCommand(CommandType.MakeOrbit, 0f, null, 0f),
                Localization.T("Stabilkan Orbit", "Circularize Orbit"));
            Container moRow = Builder.CreateContainer(sensorPanel);
            moRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)moRow, 304, 30);
            Builder.CreateLabel(moRow, 142, 28, 0, 0, Localization.T("Target Pe (m):", "Target Pe (m):"));
            makeOrbitPeInput = Builder.CreateTextInput(moRow, 156, 30, 0, 0, "50000");
            CreatePaletteButton(sensorPanel, 304, 32, AddCustomMakeOrbit,
                Localization.T("Orbit ke Target Pe", "Orbit to Target Pe"));

            stagePanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            stagePanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(10, 10, 12, 12));
            ModUiStyleHelper.SetFixedSize((Transform)stagePanel, 326, 515);
            Builder.CreateLabel(stagePanel, 304, 28, 0, 0, Localization.T("BLOK STAGE & PART", "STAGE & PART BLOCKS"));
            Button pickBtn = CreatePaletteButton(stagePanel, 304, 50, StartPartPickerMode,
                Localization.T("Pilih Part", "Pick Parts"));
            ModUiStyleHelper.SetButtonStroke(pickBtn, true);
            Builder.CreateLabel(stagePanel, 304, 68, 0, 0,
                Localization.T("Klik mesin/separator di\nroket (muncul stroke\nputih) untuk aktifkan.",
                               "Click engines/separators\non rocket (white stroke)\nto activate them."));
            CreatePaletteButton(stagePanel, 304, 42, () => AddCommand(CommandType.ActivateStage), "Activate Next Stage");
            Button autoSepBtn = CreatePaletteButton(stagePanel, 304, 44, AddCustomAutoSeparation,
                "Auto Separation");
            ModUiStyleHelper.SetButtonStroke(autoSepBtn, true, new Color(0.95f, 0.72f, 0.28f, 0.90f));
            CreatePaletteButton(stagePanel, 304, 42, AddLaunchCombo, "Launch (Stage & 100%)");

            waitPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            waitPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 7, new RectOffset(10, 10, 12, 12));
            ModUiStyleHelper.SetFixedSize((Transform)waitPanel, 326, 515);
            Builder.CreateLabel(waitPanel, 304, 28, 0, 0, Localization.T("BLOK WAKTU", "TIME BLOCKS"));
            CreatePaletteButton(waitPanel, 304, 40, () => AddCommand(CommandType.WaitSeconds, 1f), Localization.T("Tunggu 1 Detik", "Wait 1 Second"));
            CreatePaletteButton(waitPanel, 304, 40, () => AddCommand(CommandType.WaitSeconds, 3f), Localization.T("Tunggu 3 Detik", "Wait 3 Seconds"));
            CreatePaletteButton(waitPanel, 304, 40, () => AddCommand(CommandType.WaitSeconds, 5f), Localization.T("Tunggu 5 Detik", "Wait 5 Seconds"));
            Builder.CreateLabel(waitPanel, 304, 24, 0, 0, Localization.T("Durasi (Detik):", "Custom Seconds:"));
            customWaitInput = Builder.CreateTextInput(waitPanel, 304, 38, 0, 0, "2.5");
            CreatePaletteButton(waitPanel, 304, 40, AddCustomWait, Localization.T("Tambah Wait", "Add Wait"));

            logicPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            logicPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)logicPanel, 326, 515);
            Builder.CreateLabel(logicPanel, 304, 22, 0, 0, Localization.T("LOGIKA (WADAH SUB-BLOK)", "LOGIC (SUB-BLOCK CONTAINER)"));
            Builder.CreateLabel(logicPanel, 304, 20, 0, 0, Localization.T("Nilai (% Fuel atau Meter):", "Value (% Fuel or Meters):"));
            customLogicValueInput = Builder.CreateTextInput(logicPanel, 304, 32, 0, 0, "15");

            CreatePaletteButton(logicPanel, 304, 32, () => AddCustomLogicBlock(CommandType.WhenStageFuelBelow, true),
                Localization.T("Saat Stage Fuel di Bawah", "When Stage Fuel Below"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCustomLogicBlock(CommandType.WhenFuelBelow, true),
                Localization.T("Saat Total Fuel di Bawah", "When Total Fuel Below"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCustomLogicBlock(CommandType.WhenAltitudeAbove, false),
                Localization.T("Saat Alt di Atas", "When Altitude Above"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCustomLogicBlock(CommandType.WhenAltitudeBelow, false),
                Localization.T("Saat Alt di Bawah", "When Altitude Below"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCustomLogicBlock(CommandType.WhenApoapsisAbove, false),
                Localization.T("Saat Apoapsis di Atas", "When Apoapsis Above"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCustomLogicBlock(CommandType.WhenPeriapsisAbove, false),
                Localization.T("Saat Periapsis di Atas", "When Periapsis Above"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCommand(CommandType.WhenReachApoapsis),
                Localization.T("Saat di Apoapsis", "When at Apoapsis"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCommand(CommandType.WhenReachPeriapsis),
                Localization.T("Saat di Periapsis", "When at Periapsis"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCommand(CommandType.WhenSeparation),
                Localization.T("Saat Terpisah", "When Separated"));
            CreatePaletteButton(logicPanel, 304, 32, () => AddCustomLogicBlock(CommandType.IfFuelBelow, true),
                Localization.T("Tunggu Fuel di Bawah", "Wait Total Fuel Below"));

            saveLoadPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            saveLoadPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)saveLoadPanel, 326, 515);
            savedFilesBoxRect = ((Transform)saveLoadPanel).GetComponent<RectTransform>();
            Builder.CreateLabel(saveLoadPanel, 304, 20, 0, 0, Localization.T("SIMPAN & MUAT PROGRAM", "SAVE & LOAD PROGRAM"));
            saveProgramNameInput = Builder.CreateTextInput(saveLoadPanel, 304, 30, 0, 0, ProgramStorage.CurrentProgramName);

            Button saveBtn = CreatePaletteButton(saveLoadPanel, 304, 32, SaveCurrentProgram,
                Localization.T("Simpan Program", "Save Program"));
            ModUiStyleHelper.SetButtonStroke(saveBtn, true);

            Container savedHeader = Builder.CreateContainer(saveLoadPanel);
            savedHeader.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)savedHeader, 304, 26);
            Builder.CreateLabel(savedHeader, 212, 24, 0, 0, Localization.T("Daftar Tersimpan:", "Saved Programs:"));
            CreateIconOnlyButton(savedHeader, 40, 24, ScrollSavesUp, ModIconId.ChevronUp, 15f, uiIconTint);
            CreateIconOnlyButton(savedHeader, 40, 24, ScrollSavesDown, ModIconId.ChevronDown, 15f, uiIconTint);

            savedFilesListContainer = Builder.CreateContainer(saveLoadPanel);
            savedFilesListContainer.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4);
            ModUiStyleHelper.SetFixedSize((Transform)savedFilesListContainer, 304, 108);

            Button linkProbeBtn = CreatePaletteButton(saveLoadPanel, 304, 34, StartProbePickerMode,
                Localization.T("Link Program ke Probe", "Link Program to Probe"));
            ModUiStyleHelper.SetButtonStroke(linkProbeBtn, true);

            Container probeLinksHeader = Builder.CreateContainer(saveLoadPanel);
            probeLinksHeader.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)probeLinksHeader, 304, 26);
            probeLinksHeaderLabel = Builder.CreateLabel(probeLinksHeader, 212, 24, 0, 0,
                Localization.T("Probe Ter-Link (0):", "Linked Probes (0):"));
            CreateIconOnlyButton(probeLinksHeader, 40, 24, ScrollProbeLinksUp, ModIconId.ChevronUp, 15f, uiIconTint);
            CreateIconOnlyButton(probeLinksHeader, 40, 24, ScrollProbeLinksDown, ModIconId.ChevronDown, 15f, uiIconTint);

            probeLinksListContainer = Builder.CreateContainer(saveLoadPanel);
            probeLinksListContainer.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4);
            ModUiStyleHelper.SetFixedSize((Transform)probeLinksListContainer, 304, 178);
            probeLinksBoxRect = ((Transform)probeLinksListContainer).GetComponent<RectTransform>();

            transferPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            transferPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 5, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)transferPanel, 326, 515);
            Builder.CreateLabel(transferPanel, 304, 22, 0, 0, Localization.T("TRANSFER & ORBIT", "TRANSFER & ORBIT"));

            Container planetSelRow = Builder.CreateContainer(transferPanel);
            planetSelRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)planetSelRow, 304, 34);
            CreateIconOnlyButton(planetSelRow, 40, 32, () => CycleTransferBody(-1), ModIconId.ChevronLeft, 17f, uiIconTint);
            transferPlanetBtn = CreatePaletteButton(planetSelRow, 212, 32, () => RefreshTransferBodySelection(true), "-");
            ModUiStyleHelper.SetButtonStroke(transferPlanetBtn, true);
            CreateIconOnlyButton(planetSelRow, 40, 32, () => CycleTransferBody(1), ModIconId.ChevronRight, 17f, uiIconTint);

            transferPlanetSpecLabel = Builder.CreateLabel(transferPanel, 304, 40, 0, 0, "-");
            transferPlanetSpecLabel.FontSize = 11.5f;
            transferPlanetSpecLabel.AutoFontResize = true;

            Container leadRow = Builder.CreateContainer(transferPanel);
            leadRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)leadRow, 304, 30);
            Builder.CreateLabel(leadRow, 154, 28, 0, 0, Localization.T("Window Lead (s):", "Window Lead (s):"));
            transferLeadSecInput = Builder.CreateTextInput(leadRow, 144, 30, 0, 0, "120");
            CreatePaletteButton(transferPanel, 304, 34, AddCustomWaitLaunchWindow,
                Localization.T("Wait Launch Window", "Wait Launch Window"));

            Container trAltRow = Builder.CreateContainer(transferPanel);
            trAltRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)trAltRow, 304, 30);
            Builder.CreateLabel(trAltRow, 154, 28, 0, 0, Localization.T("Orbit Alt (0=Auto):", "Orbit Alt (0=Auto):"));
            transferTargetAltInput = Builder.CreateTextInput(trAltRow, 144, 30, 0, 0, "0");

            Button addTransferBtn = CreatePaletteButton(transferPanel, 304, 38, AddCustomTransferToOrbit,
                Localization.T("Transfer to Orbit", "Transfer to Orbit"));
            ModUiStyleHelper.SetButtonStroke(addTransferBtn, true);

            CreatePaletteButton(transferPanel, 304, 34, () => AddCommand(CommandType.CaptureOrbit, 0f),
                Localization.T("Capture Orbit (Auto Safe)", "Capture Orbit (Auto Safe)"));
            CreatePaletteButton(transferPanel, 304, 34, AddCustomCaptureOrbit,
                Localization.T("Capture Orbit (Target Alt)", "Capture Orbit (Target Alt)"));

            RefreshTransferBodySelection(true);

            dockingPanel = Builder.CreateBox(paletteHolder, 326, 515, 0, 0, 0.25f);
            dockingPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)dockingPanel, 326, 515);
            Builder.CreateLabel(dockingPanel, 304, 24, 0, 0, "RENDEZVOUS & DOCKING");
            Builder.CreateLabel(dockingPanel, 304, 20, 0, 0, Localization.T("Target (kosong = terdekat):", "Target (empty = nearest):"));
            dockTargetNameInput = Builder.CreateTextInput(dockingPanel, 304, 32, 0, 0, "");
            Container dockDistRow = Builder.CreateContainer(dockingPanel);
            dockDistRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)dockDistRow, 304, 32);
            Builder.CreateLabel(dockDistRow, 154, 28, 0, 0, Localization.T("Hold / Back (m):", "Hold / Back (m):"));
            dockDistMetersInput = Builder.CreateTextInput(dockDistRow, 144, 32, 0, 0, "25");
            Button addRdvBtn = CreatePaletteButton(dockingPanel, 304, 38, AddCustomRendezvousTarget,
                Localization.T("Rendezvous Target", "Rendezvous Target"));
            ModUiStyleHelper.SetButtonStroke(addRdvBtn, true);
            Button addDockBtn = CreatePaletteButton(dockingPanel, 304, 38, AddCustomAutoDockPort,
                Localization.T("Auto-Dock to Port", "Auto-Dock to Port"));
            ModUiStyleHelper.SetButtonStroke(addDockBtn, true);
            CreatePaletteButton(dockingPanel, 304, 36, AddCustomUndockBackAway,
                Localization.T("Undock & Back Away", "Undock & Back Away"));

            Box workspaceBox = Builder.CreateBox(mainBody, 494, 515, 0, 0, 0.20f);
            workspaceBox.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 5, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)workspaceBox, 494, 515);
            workspaceBoxRect = ((Transform)workspaceBox).GetComponent<RectTransform>();

            Container groupToolbar = Builder.CreateContainer(workspaceBox);
            groupToolbar.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)groupToolbar, 474, 36);

            newGroupNameInput = Builder.CreateTextInput(groupToolbar, 234, 34, 0, 0, "Boostback");
            Button addGroupBtn = Builder.CreateButton(groupToolbar, 126, 34, 0, 0, CreateNewGroup, Localization.T("Grup", "Group"));
            ModIconLibrary.AttachIconToButton(addGroupBtn, ModIconId.Plus, 16f, 10f, 5f, 10f, false, uiIconTint, Mathf.Max(14f, nativeBtnFont - 3f), nativeBtnFont);
            CreateIconOnlyButton(groupToolbar, 48, 34, ScrollUp, ModIconId.ChevronUp, 18f, uiIconTint);
            CreateIconOnlyButton(groupToolbar, 48, 34, ScrollDown, ModIconId.ChevronDown, 18f, uiIconTint);

            Container statusRow = Builder.CreateContainer(workspaceBox);
            statusRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)statusRow, 474, 22);
            activeTargetLabel = Builder.CreateLabel(statusRow, 328, 22, 0, 0, "");
            scrollInfoLabel = Builder.CreateLabel(statusRow, 140, 22, 0, 0, "");

            blocksListContainer = Builder.CreateContainer(workspaceBox);
            blocksListContainer.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4);
            ModUiStyleHelper.SetFixedSize((Transform)blocksListContainer, 474, 420);
            blocksListRect = ((Transform)blocksListContainer).GetComponent<RectTransform>();

            GameObject dropLineGo = new GameObject("DropIndicatorLine", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.LayoutElement));
            dropLineGo.transform.SetParent(studioWindowRect, false);
            dropIndicatorRect = dropLineGo.GetComponent<RectTransform>();
            dropIndicatorRect.pivot = new Vector2(0.5f, 0.5f);
            dropIndicatorRect.sizeDelta = new Vector2(458f, 3.5f);
            dropIndicatorImg = dropLineGo.GetComponent<UnityEngine.UI.Image>();
            dropIndicatorImg.color = DropHighlightColor;
            dropIndicatorImg.raycastTarget = false;
            UnityEngine.UI.LayoutElement dropLe = dropLineGo.GetComponent<UnityEngine.UI.LayoutElement>();
            dropLe.ignoreLayout = true;
            dropLineGo.SetActive(false);

            dragGhostBox = Builder.CreateBox(studioWin, 380, 38, 0, 0, 0.85f);
            dragGhostBox.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 4);
            dragGhostLabel = Builder.CreateLabel(dragGhostBox, 364, 32, 0, 0, "");

            GameObject ghostGo = ((Transform)dragGhostBox).gameObject;
            UnityEngine.UI.LayoutElement ghostLe = ghostGo.GetComponent<UnityEngine.UI.LayoutElement>();
            if (ghostLe == null) ghostLe = ghostGo.AddComponent<UnityEngine.UI.LayoutElement>();
            ghostLe.ignoreLayout = true;

            ModUiStyleHelper.SetStroke(ghostGo, true, DropHighlightColor);
            foreach (var graphic in ghostGo.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
                graphic.raycastTarget = false;

            ghostGo.SetActive(false);
        }        static void SaveCurrentProgram()
        {
            string rawName = saveProgramNameInput != null ? saveProgramNameInput.Text : ProgramStorage.CurrentProgramName;
            if (ProgramSaveManager.SaveProgram(rawName, out string savedName))
            {
                if (saveProgramNameInput != null) saveProgramNameInput.Text = savedName;
                RefreshSavedFilesList();
                MsgDrawer.main.Log(Localization.T($"Tersimpan: {savedName}", $"Saved: {savedName}"));
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Gagal menyimpan program!", "Failed to save program!"));
            }
        }

        static void LoadSavedProgram(string name)
        {
            if (ProgramSaveManager.LoadProgram(name))
            {
                if (saveProgramNameInput != null) saveProgramNameInput.Text = name;
                selectedGroupIndex = 0;
                selectedCommandIndex = -1;
                selectedSubCommandIndex = -1;
                scrollOffset = 0;
                RefreshWorkspace();
                RefreshSavedFilesList();
                MsgDrawer.main.Log(Localization.T($"Dimuat: {name}", $"Loaded: {name}"));
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Gagal memuat file!", "Failed to load file!"));
            }
        }

        static void DeleteSavedProgram(string name)
        {
            if (ProgramSaveManager.DeleteProgram(name))
            {
                RefreshSavedFilesList();
                MsgDrawer.main.Log(Localization.T($"Dihapus: {name}", $"Deleted: {name}"));
            }
        }

        static void ScrollSavesUp()
        {
            if (saveListScrollOffset > 0)
            {
                saveListScrollOffset--;
                RefreshSavedFilesList();
            }
        }

        static void ScrollSavesDown()
        {
            if (saveListScrollOffset < cachedSavedProgramCount - MaxVisibleSaves)
            {
                saveListScrollOffset++;
                RefreshSavedFilesList();
            }
        }

        static void RefreshSavedFilesList()
        {
            if (savedFilesListContainer == null || (Transform)savedFilesListContainer == null) return;
            foreach (var go in spawnedSaveRows)
            {
                if (go != null)
                {
                    go.SetActive(false);
                    go.transform.SetParent(null, false);
                    UnityEngine.Object.Destroy(go);
                }
            }
            spawnedSaveRows.Clear();

            List<string> saved = ProgramSaveManager.GetSavedProgramNames();
            cachedSavedProgramCount = saved.Count;
            if (saved.Count == 0)
            {
                Label emptyLbl = Builder.CreateLabel(savedFilesListContainer, 294, 60, 0, 0,
                    Localization.T("Belum ada file tersimpan.", "No saved programs yet."));
                spawnedSaveRows.Add(((Transform)emptyLbl).gameObject);
                return;
            }

            int maxOffset = Mathf.Max(0, saved.Count - MaxVisibleSaves);
            saveListScrollOffset = Mathf.Clamp(saveListScrollOffset, 0, maxOffset);
            int end = Mathf.Min(saved.Count, saveListScrollOffset + MaxVisibleSaves);
            Color delTint = new Color(0.94f, 0.96f, 1f, 0.92f);

            for (int i = saveListScrollOffset; i < end; i++)
            {
                string fileName = saved[i];
                Container row = Builder.CreateContainer(savedFilesListContainer);
                row.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
                ModUiStyleHelper.SetFixedSize((Transform)row, 300, 32);

                Button loadBtn = CreatePaletteButton(row, 254, 30, () => LoadSavedProgram(fileName), fileName);
                if (fileName == ProgramStorage.CurrentProgramName)
                    ModUiStyleHelper.SetButtonStroke(loadBtn, true);

                CreateIconOnlyButton(row, 36, 30, () => DeleteSavedProgram(fileName), ModIconId.Close, 15f, delTint);
                spawnedSaveRows.Add(((Transform)row).gameObject);
            }

            RectTransform rt = ((Transform)savedFilesListContainer).GetComponent<RectTransform>();
            if (rt != null) UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
        }

        static void SetModeMini()
        {
            ResetDragState();
            if (miniHolder != null) miniHolder.SetActive(true);
            if (studioHolder != null) studioHolder.SetActive(false);
            if (pickerHolder != null) pickerHolder.SetActive(false);
            if (BuildPartHighlighter.Instance != null)
                BuildPartHighlighter.Instance.SetPreviewParts(null);
        }

        static void SetModeStudio()
        {
            ResetDragState();
            if (miniHolder != null) miniHolder.SetActive(false);
            if (studioHolder != null) studioHolder.SetActive(true);
            if (pickerHolder != null) pickerHolder.SetActive(false);
            RefreshWorkspace();
            RefreshSavedFilesList();
            RefreshProbeLinksList();
        }

        static void StartPartPickerMode()
        {
            ResetDragState();
            if (miniHolder != null) miniHolder.SetActive(false);
            if (studioHolder != null) studioHolder.SetActive(false);
            if (pickerHolder != null) pickerHolder.SetActive(true);

            if (pickerInfoLabel != null && (Transform)pickerInfoLabel != null)
            {
                pickerInfoLabel.Text = Localization.T(
                    "Klik mesin/separator di roket.\nStroke putih = part terpilih.",
                    "Click engines/separators on rocket.\nWhite stroke = selected part.");
            }
            if (pickerConfirmBtn != null && (Transform)pickerConfirmBtn != null)
                ((Transform)pickerConfirmBtn).gameObject.SetActive(true);
            if (pickerResetBtn != null && (Transform)pickerResetBtn != null)
                ((Transform)pickerResetBtn).gameObject.SetActive(true);

            if (BuildPartHighlighter.Instance != null)
                BuildPartHighlighter.Instance.BeginPicking(false);
        }

        static void StartProbePickerMode()
        {
            if (ProgramStorage.GetTotalCommandCount() <= 0)
            {
                MsgDrawer.main.Log(Localization.T(
                    "Buat minimal 1 blok program dulu sebelum link ke Probe!",
                    "Add at least 1 command block before linking to a Probe!"));
                return;
            }

            ResetDragState();
            if (miniHolder != null) miniHolder.SetActive(false);
            if (studioHolder != null) studioHolder.SetActive(false);
            if (pickerHolder != null) pickerHolder.SetActive(true);

            if (pickerInfoLabel != null && (Transform)pickerInfoLabel != null)
            {
                pickerInfoLabel.Text = Localization.T(
                    "Klik 1 Probe / Capsule di roket\nuntuk di-link ke program aktif saat ini.",
                    "Click 1 Probe / Capsule on rocket\nto link to the active editor program.");
            }
            if (pickerStatusLabel != null && (Transform)pickerStatusLabel != null)
            {
                pickerStatusLabel.Text = Localization.T(
                    "Menunggu pilihan Probe / Capsule...",
                    "Waiting for Probe / Capsule click...");
            }
            if (pickerConfirmBtn != null && (Transform)pickerConfirmBtn != null)
                ((Transform)pickerConfirmBtn).gameObject.SetActive(false);
            if (pickerResetBtn != null && (Transform)pickerResetBtn != null)
                ((Transform)pickerResetBtn).gameObject.SetActive(false);

            if (BuildPartHighlighter.Instance != null)
                BuildPartHighlighter.Instance.BeginPicking(true);
        }

        public static void OnInvalidProbePicked()
        {
            string msg = Localization.T(
                "Pilih part Probe / Capsule yang memiliki kontrol!",
                "Select a Probe / Capsule part with control!");
            if (pickerStatusLabel != null && (Transform)pickerStatusLabel != null)
                pickerStatusLabel.Text = msg;
            MsgDrawer.main.Log(msg);
        }

        public static void CompleteProbeLinkPick(SFS.Parts.Part clickedPart)
        {
            if (clickedPart == null)
            {
                OnInvalidProbePicked();
                return;
            }

            List<Component> allBuildParts = SfsReflectionHelper.GetAllBuildParts();
            float minX = float.MaxValue;
            float minY = float.MaxValue;
            foreach (var p in allBuildParts)
            {
                if (p == null) continue;
                Vector3 pos = p.transform.localPosition;
                if (pos.x < minX) minX = pos.x;
                if (pos.y < minY) minY = pos.y;
            }
            if (minX == float.MaxValue) { minX = 0f; minY = 0f; }

            Vector3 clickedPos = clickedPart.transform.localPosition;
            float relX = clickedPos.x - minX;
            float relY = clickedPos.y - minY;

            string rawName = saveProgramNameInput != null ? saveProgramNameInput.Text : ProgramStorage.CurrentProgramName;
            string progName = !string.IsNullOrWhiteSpace(rawName)
                ? rawName.Trim()
                : (!string.IsNullOrWhiteSpace(ProgramStorage.CurrentProgramName)
                    ? ProgramStorage.CurrentProgramName.Trim()
                    : $"Program #{ProbeLinkManager.Links.Count + 1}");

            ProbeProgramLink savedLink = ProbeLinkManager.SetLinkForBuildPart(
                clickedPart,
                progName,
                ProgramStorage.Groups);

            if (BuildPartHighlighter.Instance != null)
                BuildPartHighlighter.Instance.StopPicking();

            SetModeStudio();
            SelectCategory(9);
            HighlightProbePart(savedLink.BuildPartRef);

            MsgDrawer.main.Log(Localization.T(
                $"Probe '{savedLink.PartName}' di-link ke '{savedLink.ProgramName}' ({ProbeLinkManager.GetStartTriggerShortTag(savedLink.StartTrigger)})!",
                $"Linked '{savedLink.ProgramName}' to '{savedLink.PartName}' ({ProbeLinkManager.GetStartTriggerShortTag(savedLink.StartTrigger)})!"));
        }

        static void HighlightProbePart(SFS.Parts.Part probePart)
        {
            if (BuildPartHighlighter.Instance == null || BuildPartHighlighter.Instance.IsPickingMode)
                return;

            if (probePart != null)
                BuildPartHighlighter.Instance.SetPreviewParts(new List<Component> { probePart });
            else
                BuildPartHighlighter.Instance.SetPreviewParts(null);
        }

        static void ScrollProbeLinksUp()
        {
            if (probeLinkScrollOffset > 0)
            {
                probeLinkScrollOffset--;
                RefreshProbeLinksList();
            }
        }

        static void ScrollProbeLinksDown()
        {
            if (probeLinkScrollOffset < ProbeLinkManager.Links.Count - MaxVisibleProbeLinks)
            {
                probeLinkScrollOffset++;
                RefreshProbeLinksList();
            }
        }

        static void ToggleProbeLinkStartMode(string linkId)
        {
            ProbeStartTrigger? next = ProbeLinkManager.CycleStartTriggerById(linkId);
            if (!next.HasValue) return;

            for (int i = 0; i < ProbeLinkManager.Links.Count; i++)
            {
                ProbeProgramLink link = ProbeLinkManager.Links[i];
                if (link != null && link.LinkId == linkId)
                {
                    HighlightProbePart(link.BuildPartRef);
                    break;
                }
            }
            RefreshProbeLinksList();
        }

        public static void RefreshProbeLinksUiIfOpen()
        {
            RefreshProbeLinksList();
            RefreshWorkspace();
        }

        public static void OpenPartProgramPicker(SFS.Parts.Part targetPart)
        {
            if (targetPart == null || !ProbeLinkManager.IsControllableProbePart(targetPart))
            {
                MsgDrawer.main?.Log(Localization.T(
                    "Pilih part Probe / Capsule yang memiliki kontrol!",
                    "Select a Probe / Capsule part with control!"));
                return;
            }

            partPickerTargetPart = targetPart;
            partPickerSaveScrollOffset = 0;
            RebuildPartProgramPickerPopup();
        }

        public static void ClosePartProgramPicker()
        {
            if (partProgramPickerHolder != null)
            {
                UnityEngine.Object.Destroy(partProgramPickerHolder);
                partProgramPickerHolder = null;
            }
            partPickerTargetPart = null;
        }

        static void RebuildPartProgramPickerPopup()
        {
            if (partProgramPickerHolder != null)
            {
                UnityEngine.Object.Destroy(partProgramPickerHolder);
                partProgramPickerHolder = null;
            }

            if (partPickerTargetPart == null)
                return;

            SFS.Parts.Part targetPart = partPickerTargetPart;
            ProbeProgramLink existingLink = ProbeLinkManager.GetLinkForBuildPart(targetPart);
            bool hasLink = existingLink != null;
            string partTitle = ProbeLinkManager.NormalizePartName(targetPart.name);
            string linkSummary = hasLink
                ? $"{existingLink.ProgramName} ({ProbeLinkManager.GetStartTriggerShortTag(existingLink.StartTrigger)})"
                : Localization.T("Belum di-link", "None");

            int windowHeight = hasLink ? 470 : 395;
            partProgramPickerHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightProgramPartPickerPopup");
            Window win = Builder.CreateWindow(
                partProgramPickerHolder.transform,
                PartProgramPickerWindowID,
                360,
                windowHeight,
                0,
                0,
                true,
                true,
                0.97f,
                Localization.T("Pilih Program Probe", "Select Probe Program"));
            win.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            PlatformCompat.ApplyMobileWindowLayout(partProgramPickerHolder, win, 360f, windowHeight, dockTopRight: false, reserveBottomControls: false);

            Label targetLbl = Builder.CreateLabel(win, 336, 26, 0, 0, $"{partTitle}: {TrimDisplayText(linkSummary, 24)}");
            targetLbl.Color = Color.white;
            targetLbl.FontSize = 13.5f;
            targetLbl.AutoFontResize = true;

            Button useEditorBtn = Builder.CreateButton(
                win,
                336,
                36,
                0,
                0,
                () => AssignEditorProgramToPart(targetPart),
                Localization.T("Pakai Program Ini", "Use Current Program"));
            ModUiStyleHelper.SetButtonStroke(useEditorBtn, true);

            Container savedHdr = Builder.CreateContainer(win);
            savedHdr.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)savedHdr, 336, 28);
            Builder.CreateLabel(savedHdr, 238, 24, 0, 0,
                Localization.T("Atau Pilih File Tersimpan:", "Or Pick Saved Program:"));
            Color pickerIconTint = new Color(0.94f, 0.96f, 1f, 0.95f);
            CreateIconOnlyButton(savedHdr, 42, 26, () =>
            {
                if (partPickerSaveScrollOffset > 0)
                {
                    partPickerSaveScrollOffset--;
                    RebuildPartProgramPickerPopup();
                }
            }, ModIconId.ChevronUp, 15f, pickerIconTint);
            CreateIconOnlyButton(savedHdr, 42, 26, () =>
            {
                List<string> all = ProgramSaveManager.GetSavedProgramNames();
                if (partPickerSaveScrollOffset < all.Count - PartPickerMaxVisibleSaves)
                {
                    partPickerSaveScrollOffset++;
                    RebuildPartProgramPickerPopup();
                }
            }, ModIconId.ChevronDown, 15f, pickerIconTint);

            Box listBox = Builder.CreateBox(win, 336, 178, 0, 0, 0.22f);
            listBox.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4, new RectOffset(6, 6, 6, 6));
            ModUiStyleHelper.SetFixedSize((Transform)listBox, 336, 178);

            List<string> savedNames = ProgramSaveManager.GetSavedProgramNames();
            if (savedNames.Count == 0)
            {
                Builder.CreateLabel(listBox, 320, 48, 0, 0,
                    Localization.T("Belum ada file program tersimpan.", "No saved program files yet."));
            }
            else
            {
                int maxOff = Mathf.Max(0, savedNames.Count - PartPickerMaxVisibleSaves);
                partPickerSaveScrollOffset = Mathf.Clamp(partPickerSaveScrollOffset, 0, maxOff);
                int end = Mathf.Min(savedNames.Count, partPickerSaveScrollOffset + PartPickerMaxVisibleSaves);

                for (int i = partPickerSaveScrollOffset; i < end; i++)
                {
                    string fileName = savedNames[i];
                    Button fileBtn = Builder.CreateButton(listBox, 320, 30, 0, 0, () => AssignSavedFileToPart(targetPart, fileName), fileName);
                    if (hasLink && string.Equals(existingLink.ProgramName, fileName, StringComparison.OrdinalIgnoreCase))
                        ModUiStyleHelper.SetButtonStroke(fileBtn, true);
                }
            }

            if (hasLink)
            {
                Builder.CreateButton(
                    win,
                    336,
                    32,
                    0,
                    0,
                    () => LoadLinkedPartProgramToEditor(targetPart),
                    Localization.T("Muat ke Editor", "Load to Editor"));

                Builder.CreateButton(
                    win,
                    336,
                    32,
                    0,
                    0,
                    () => UnlinkProgramFromPart(targetPart),
                    Localization.T("Hapus Link", "Unlink Program"));
            }

            Builder.CreateButton(
                win,
                336,
                32,
                0,
                0,
                ClosePartProgramPicker,
                Localization.T("Tutup", "Close"));
        }

        static void AssignEditorProgramToPart(SFS.Parts.Part targetPart)
        {
            if (targetPart == null) return;
            if (ProgramStorage.GetTotalCommandCount() <= 0)
            {
                MsgDrawer.main?.Log(Localization.T(
                    "Program editor masih kosong! Tambahkan blok dulu.",
                    "Editor program is empty! Add command blocks first."));
                return;
            }

            bool hadLink = ProbeLinkManager.GetLinkForBuildPart(targetPart) != null;
            string rawName = saveProgramNameInput != null ? saveProgramNameInput.Text : ProgramStorage.CurrentProgramName;
            string progName = !string.IsNullOrWhiteSpace(rawName)
                ? rawName.Trim()
                : (!string.IsNullOrWhiteSpace(ProgramStorage.CurrentProgramName)
                    ? ProgramStorage.CurrentProgramName.Trim()
                    : $"Program #{ProbeLinkManager.Links.Count + 1}");

            ProbeProgramLink saved = ProbeLinkManager.SetLinkForBuildPart(targetPart, progName, ProgramStorage.Groups);
            ClosePartProgramPicker();
            PartMenuLinkPatch.RefreshOpenPartMenu(targetPart, !hadLink);
            RefreshProbeLinksList();
            RefreshWorkspace();

            if (saved != null)
            {
                MsgDrawer.main?.Log(Localization.T(
                    $"Linked '{saved.ProgramName}' -> '{saved.PartName}' ({ProbeLinkManager.GetStartTriggerShortTag(saved.StartTrigger)})",
                    $"Linked '{saved.ProgramName}' -> '{saved.PartName}' ({ProbeLinkManager.GetStartTriggerShortTag(saved.StartTrigger)})"));
            }
        }

        static void AssignSavedFileToPart(SFS.Parts.Part targetPart, string fileName)
        {
            if (targetPart == null || string.IsNullOrEmpty(fileName)) return;

            if (!ProgramSaveManager.TryLoadProgramGroups(fileName, out List<CommandGroup> groups) ||
                groups == null ||
                ProbeLinkManager.CountCommands(groups) <= 0)
            {
                MsgDrawer.main?.Log(Localization.T(
                    $"Gagal memuat atau program '{fileName}' kosong!",
                    $"Failed to load or program '{fileName}' is empty!"));
                return;
            }

            bool hadLink = ProbeLinkManager.GetLinkForBuildPart(targetPart) != null;
            ProbeProgramLink saved = ProbeLinkManager.SetLinkForBuildPart(targetPart, fileName, groups);
            ClosePartProgramPicker();
            PartMenuLinkPatch.RefreshOpenPartMenu(targetPart, !hadLink);
            RefreshProbeLinksList();
            RefreshWorkspace();

            if (saved != null)
            {
                MsgDrawer.main?.Log(Localization.T(
                    $"Linked '{saved.ProgramName}' -> '{saved.PartName}' ({ProbeLinkManager.GetStartTriggerShortTag(saved.StartTrigger)})",
                    $"Linked '{saved.ProgramName}' -> '{saved.PartName}' ({ProbeLinkManager.GetStartTriggerShortTag(saved.StartTrigger)})"));
            }
        }

        static void LoadLinkedPartProgramToEditor(SFS.Parts.Part targetPart)
        {
            ProbeProgramLink link = ProbeLinkManager.GetLinkForBuildPart(targetPart);
            if (link == null) return;

            ProgramStorage.Groups = ProbeLinkManager.DeepCloneGroups(link.ProgramGroups);
            ProgramStorage.EnsureDefaultGroup();
            ProgramStorage.CurrentProgramName = string.IsNullOrWhiteSpace(link.ProgramName) ? "Program" : link.ProgramName;
            ProgramSaveManager.RebindBuildPartReferences();

            if (saveProgramNameInput != null)
                saveProgramNameInput.Text = ProgramStorage.CurrentProgramName;

            selectedGroupIndex = 0;
            selectedCommandIndex = -1;
            selectedSubCommandIndex = -1;
            scrollOffset = 0;

            ClosePartProgramPicker();
            RefreshWorkspace();
            RefreshSavedFilesList();
            RefreshProbeLinksList();
            MsgDrawer.main?.Log(Localization.T(
                $"Dimuat ke editor: {ProgramStorage.CurrentProgramName}",
                $"Loaded into editor: {ProgramStorage.CurrentProgramName}"));
        }

        static void UnlinkProgramFromPart(SFS.Parts.Part targetPart)
        {
            if (targetPart == null) return;
            if (ProbeLinkManager.RemoveLinkForBuildPart(targetPart))
            {
                ClosePartProgramPicker();
                PartMenuLinkPatch.RefreshOpenPartMenu(targetPart, true);
                RefreshProbeLinksList();
                RefreshWorkspace();
                MsgDrawer.main?.Log(Localization.T("Link Probe dihapus.", "Probe link removed."));
            }
            else
            {
                ClosePartProgramPicker();
            }
        }

        static void LoadProgramFromProbeLink(string linkId)
        {
            for (int i = 0; i < ProbeLinkManager.Links.Count; i++)
            {
                ProbeProgramLink link = ProbeLinkManager.Links[i];
                if (link == null || link.LinkId != linkId) continue;

                ProgramStorage.Groups = ProbeLinkManager.DeepCloneGroups(link.ProgramGroups);
                ProgramStorage.EnsureDefaultGroup();
                ProgramStorage.CurrentProgramName = string.IsNullOrWhiteSpace(link.ProgramName) ? "Program" : link.ProgramName;
                ProgramSaveManager.RebindBuildPartReferences();

                if (saveProgramNameInput != null)
                    saveProgramNameInput.Text = ProgramStorage.CurrentProgramName;

                selectedGroupIndex = 0;
                selectedCommandIndex = -1;
                selectedSubCommandIndex = -1;
                scrollOffset = 0;

                RefreshWorkspace();
                RefreshSavedFilesList();
                HighlightProbePart(link.BuildPartRef);
                MsgDrawer.main.Log(Localization.T(
                    $"Dimuat dari Probe: {link.ProgramName}",
                    $"Loaded from Probe: {link.ProgramName}"));
                break;
            }
        }

        static void RemoveProbeLink(string linkId)
        {
            if (ProbeLinkManager.RemoveLink(linkId))
            {
                if (BuildPartHighlighter.Instance != null && !BuildPartHighlighter.Instance.IsPickingMode)
                    BuildPartHighlighter.Instance.SetPreviewParts(null);
                RefreshProbeLinksList();
                RefreshWorkspace();
                MsgDrawer.main.Log(Localization.T("Link Probe dihapus.", "Probe link removed."));
            }
        }

        static string TrimDisplayText(string raw, int maxLen)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            return raw.Length <= maxLen ? raw : raw.Substring(0, maxLen - 2) + "..";
        }

        static void RefreshProbeLinksList()
        {
            ProbeLinkManager.RebindBuildPartReferences();

            int linkCount = ProbeLinkManager.Links.Count;
            if (probeLinksHeaderLabel != null && (Transform)probeLinksHeaderLabel != null)
            {
                probeLinksHeaderLabel.Text = Localization.T(
                    $"Probe Ter-Link ({linkCount}):",
                    $"Linked Probes ({linkCount}):");
            }

            if (topLinkProbeBtn != null)
            {
                topLinkProbeBtn.Text = linkCount > 0
                    ? $"Link Probe ({linkCount})"
                    : Localization.T("Link Probe", "Link Probe");
            }

            if (probeLinksListContainer == null || (Transform)probeLinksListContainer == null)
                return;

            foreach (var go in spawnedProbeLinkRows)
            {
                if (go != null)
                {
                    go.SetActive(false);
                    go.transform.SetParent(null, false);
                    UnityEngine.Object.Destroy(go);
                }
            }
            spawnedProbeLinkRows.Clear();

            if (linkCount == 0)
            {
                Label emptyLbl = Builder.CreateLabel(probeLinksListContainer, 294, 48, 0, 0,
                    Localization.T(
                        "Belum ada Probe di-link.\n(Mode default memakai editor)",
                        "No Probe linked.\n(Default mode uses editor)"));
                spawnedProbeLinkRows.Add(((Transform)emptyLbl).gameObject);
                return;
            }

            int maxOffset = Mathf.Max(0, linkCount - MaxVisibleProbeLinks);
            probeLinkScrollOffset = Mathf.Clamp(probeLinkScrollOffset, 0, maxOffset);
            int end = Mathf.Min(linkCount, probeLinkScrollOffset + MaxVisibleProbeLinks);
            Color removeTint = new Color(0.94f, 0.96f, 1f, 0.92f);

            for (int i = probeLinkScrollOffset; i < end; i++)
            {
                ProbeProgramLink link = ProbeLinkManager.Links[i];
                if (link == null) continue;

                string linkId = link.LinkId;
                SFS.Parts.Part partRef = link.BuildPartRef;

                Box card = Builder.CreateBox(probeLinksListContainer, 300, 56, 0, 0, 0.22f);
                card.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 2, new RectOffset(4, 4, 2, 2));
                ModUiStyleHelper.SetFixedSize((Transform)card, 300, 56);

                string shortProbe = TrimDisplayText(ProbeLinkManager.NormalizePartName(link.PartName), 14);
                string shortProg = TrimDisplayText(link.ProgramName, 16);
                string title = $"{i + 1}. {shortProbe}: {shortProg}";
                CreatePaletteButton(card, 292, 24, () => HighlightProbePart(partRef), title);

                Container btnRow = Builder.CreateContainer(card);
                btnRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
                ModUiStyleHelper.SetFixedSize((Transform)btnRow, 292, 24);

                string modeLabel = ProbeLinkManager.GetStartTriggerShortTag(link.StartTrigger);
                Button modeBtn = CreatePaletteButton(btnRow, 130, 24, () => ToggleProbeLinkStartMode(linkId), modeLabel);
                if (link.StartTrigger != ProbeStartTrigger.OnLaunch)
                    ModUiStyleHelper.SetButtonStroke(modeBtn, true);

                CreatePaletteButton(btnRow, 106, 24, () => LoadProgramFromProbeLink(linkId), "Load");
                CreateIconOnlyButton(btnRow, 44, 24, () => RemoveProbeLink(linkId), ModIconId.Close, 14f, removeTint);

                spawnedProbeLinkRows.Add(((Transform)card).gameObject);
            }

            RectTransform rt = ((Transform)probeLinksListContainer).GetComponent<RectTransform>();
            if (rt != null) UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
        }

        public static void UpdatePickerStatus(int count, string firstPartName)
        {
            if (pickerStatusLabel == null || (Transform)pickerStatusLabel == null) return;
            if (count == 0)
                pickerStatusLabel.Text = Localization.T("Terpilih: 0 part", "Selected: 0 parts");
            else if (count == 1)
                pickerStatusLabel.Text = Localization.T($"Terpilih: 1 part ({firstPartName})", $"Selected: 1 part ({firstPartName})");
            else
                pickerStatusLabel.Text = Localization.T($"Terpilih: {count} part ({firstPartName}...)", $"Selected: {count} parts ({firstPartName}...)");
        }

        static void ResetPickedParts()
        {
            if (BuildPartHighlighter.Instance != null)
                BuildPartHighlighter.Instance.BeginPicking(false);
        }

        static void CancelPickedParts()
        {
            isPickingMechazillaArms = false;
            if (BuildPartHighlighter.Instance != null)
                BuildPartHighlighter.Instance.StopPicking();
            SetModeStudio();
        }

        static void ConfirmPickedParts()
        {
            if (BuildPartHighlighter.Instance == null || BuildPartHighlighter.Instance.PickedParts.Count == 0)
            {
                MsgDrawer.main.Log(Localization.T("Klik minimal 1 part di roket dulu!", "Click at least 1 rocket part first!"));
                return;
            }

            List<Component> allBuildParts = SfsReflectionHelper.GetAllBuildParts();
            float minX = float.MaxValue, minY = float.MaxValue;

            foreach (var p in allBuildParts)
            {
                if (p == null) continue;
                Vector3 pos = p.transform.localPosition;
                if (pos.x < minX) minX = pos.x;
                if (pos.y < minY) minY = pos.y;
            }

            if (minX == float.MaxValue) { minX = 0f; minY = 0f; }

            List<PartTargetSignature> signatures = new List<PartTargetSignature>();
            foreach (var picked in BuildPartHighlighter.Instance.PickedParts)
            {
                if (picked == null) continue;
                Vector3 pos = picked.transform.localPosition;
                signatures.Add(new PartTargetSignature
                {
                    PartName = picked.name,
                    RelX = pos.x - minX,
                    RelY = pos.y - minY,
                    BuildPartRef = picked
                });
            }

            BuildPartHighlighter.Instance.StopPicking();

            if (isPickingMechazillaArms)
            {
                isPickingMechazillaArms = false;
                mechazillaPickedArms.Clear();
                mechazillaPickedArms.AddRange(signatures);
                SetModeStudio();
                SelectCategory(10);
                if (mechazillaPickArmsBtn != null)
                {
                    mechazillaPickArmsBtn.Text = GetMechazillaPickArmsButtonText();
                    ModUiStyleHelper.SetButtonStroke(mechazillaPickArmsBtn, mechazillaPickedArms.Count > 0);
                }
                MsgDrawer.main.Log(Localization.T(
                    $"Lengan Mechazilla: {mechazillaPickedArms.Count} part dipilih!",
                    ($"Mechazilla Arms: {mechazillaPickedArms.Count} " + (mechazillaPickedArms.Count == 1 ? "part" : "parts") + " selected!")));
                return;
            }

            SetModeStudio();

            if (signatures.Count > 0)
            {
                AddCommand(CommandType.ActivateParts, 0f, signatures);
                MsgDrawer.main.Log(Localization.T(
                    $"{signatures.Count} part ditambahkan ke program!",
                    ($"{signatures.Count} " + (signatures.Count == 1 ? "part" : "parts") + " added to program!")));
            }
        }

        static void SelectCategory(int index)
        {
            activeCategoryIndex = Mathf.Clamp(index, 0, 12);
            if (enginePanel != null) ((Transform)enginePanel).gameObject.SetActive(activeCategoryIndex == 0);
            if (pitchPanel != null) ((Transform)pitchPanel).gameObject.SetActive(activeCategoryIndex == 1);
            if (smoothPitchPanel != null) ((Transform)smoothPitchPanel).gameObject.SetActive(activeCategoryIndex == 2);
            if (autoLandPanel != null) ((Transform)autoLandPanel).gameObject.SetActive(activeCategoryIndex == 3);
            if (rcsPanel != null) ((Transform)rcsPanel).gameObject.SetActive(activeCategoryIndex == 4);
            if (sensorPanel != null) ((Transform)sensorPanel).gameObject.SetActive(activeCategoryIndex == 5);
            if (stagePanel != null) ((Transform)stagePanel).gameObject.SetActive(activeCategoryIndex == 6);
            if (waitPanel != null) ((Transform)waitPanel).gameObject.SetActive(activeCategoryIndex == 7);
            if (logicPanel != null) ((Transform)logicPanel).gameObject.SetActive(activeCategoryIndex == 8);
            if (saveLoadPanel != null) ((Transform)saveLoadPanel).gameObject.SetActive(activeCategoryIndex == 9);
            if (starshipPanel != null) ((Transform)starshipPanel).gameObject.SetActive(activeCategoryIndex == 10);
            if (transferPanel != null) ((Transform)transferPanel).gameObject.SetActive(activeCategoryIndex == 11);
            if (dockingPanel != null) ((Transform)dockingPanel).gameObject.SetActive(activeCategoryIndex == 12);

            for (int i = 0; i < categoryButtons.Length; i++)
            {
                if (categoryButtons[i] != null)
                    ModUiStyleHelper.SetButtonStroke(categoryButtons[i], i == activeCategoryIndex);
            }

            if (activeCategoryIndex == 9)
            {
                RefreshSavedFilesList();
                RefreshProbeLinksList();
            }
            else if (activeCategoryIndex == 11)
            {
                RefreshTransferBodySelection(false);
            }
        }

        static FlightCommand GetActiveLogicTarget()
        {
            if (selectedGroupIndex < 0 || selectedGroupIndex >= ProgramStorage.Groups.Count)
                return null;
            var grp = ProgramStorage.Groups[selectedGroupIndex];
            if (selectedCommandIndex >= 0 && selectedCommandIndex < grp.Commands.Count)
            {
                var cmd = grp.Commands[selectedCommandIndex];
                if (cmd.IsLogicBlock) return cmd;
            }
            return null;
        }

        static void CreateNewGroup()
        {
            string name = newGroupNameInput != null ? newGroupNameInput.Text.Trim() : "";
            if (string.IsNullOrEmpty(name))
                name = $"Group {ProgramStorage.Groups.Count + 1}";

            ProgramStorage.Groups.Add(new CommandGroup(name));
            selectedGroupIndex = ProgramStorage.Groups.Count - 1;
            selectedCommandIndex = -1;
            selectedSubCommandIndex = -1;

            if (newGroupNameInput != null)
                newGroupNameInput.Text = ProgramStorage.Groups.Count == 2 ? "Landing" : $"Phase {ProgramStorage.Groups.Count + 1}";

            ScrollToRow(FindVisualRowIndex(RowKind.Group, selectedGroupIndex, -1, -1));
            RefreshWorkspace();
        }

        static void SelectGroup(int groupIdx)
        {
            if (ShouldIgnoreClick()) return;
            selectedGroupIndex = Mathf.Clamp(groupIdx, 0, ProgramStorage.Groups.Count - 1);
            selectedCommandIndex = -1;
            selectedSubCommandIndex = -1;
            RefreshWorkspace();
        }

        static void ToggleGroupExpand(int groupIdx)
        {
            if (ShouldIgnoreClick()) return;
            if (groupIdx >= 0 && groupIdx < ProgramStorage.Groups.Count)
            {
                var grp = ProgramStorage.Groups[groupIdx];
                grp.IsExpanded = !grp.IsExpanded;

                if (grp.IsExpanded && grp.Commands.Count > 0)
                {
                    int lastCmdRow = FindVisualRowIndex(RowKind.Command, groupIdx, grp.Commands.Count - 1, -1);
                    ScrollToRow(lastCmdRow);
                }
                RefreshWorkspace();
            }
        }

        static void DeleteGroup(int groupIdx)
        {
            if (ShouldIgnoreClick()) return;
            if (groupIdx >= 0 && groupIdx < ProgramStorage.Groups.Count)
            {
                ProgramStorage.Groups.RemoveAt(groupIdx);
                ProgramStorage.EnsureDefaultGroup();
                selectedGroupIndex = Mathf.Clamp(selectedGroupIndex, 0, ProgramStorage.Groups.Count - 1);
                selectedCommandIndex = -1;
                selectedSubCommandIndex = -1;
                RefreshWorkspace();
            }
        }

        static void SelectBlock(int groupIdx, int cmdIdx)
        {
            if (ShouldIgnoreClick()) return;
            selectedGroupIndex = Mathf.Clamp(groupIdx, 0, ProgramStorage.Groups.Count - 1);
            selectedCommandIndex = cmdIdx;
            selectedSubCommandIndex = -1;

            var cmds = ProgramStorage.Groups[selectedGroupIndex].Commands;
            if (cmdIdx >= 0 && cmdIdx < cmds.Count && cmds[cmdIdx].IsLogicBlock && cmds[cmdIdx].IsExpanded && cmds[cmdIdx].SubCommands.Count > 0)
            {
                int lastSubRow = FindVisualRowIndex(RowKind.SubCommand, selectedGroupIndex, cmdIdx, cmds[cmdIdx].SubCommands.Count - 1);
                ScrollToRow(lastSubRow);
            }

            RefreshWorkspace();
        }

        static void ToggleLogicExpand(int groupIdx, int cmdIdx)
        {
            if (ShouldIgnoreClick()) return;
            if (groupIdx >= 0 && groupIdx < ProgramStorage.Groups.Count)
            {
                var cmds = ProgramStorage.Groups[groupIdx].Commands;
                if (cmdIdx >= 0 && cmdIdx < cmds.Count)
                {
                    cmds[cmdIdx].IsExpanded = !cmds[cmdIdx].IsExpanded;

                    if (cmds[cmdIdx].IsExpanded && cmds[cmdIdx].SubCommands.Count > 0)
                    {
                        int lastSubRow = FindVisualRowIndex(RowKind.SubCommand, groupIdx, cmdIdx, cmds[cmdIdx].SubCommands.Count - 1);
                        ScrollToRow(lastSubRow);
                    }
                    RefreshWorkspace();
                }
            }
        }

        static void DeleteBlock(int groupIdx, int cmdIdx)
        {
            if (ShouldIgnoreClick()) return;
            if (groupIdx >= 0 && groupIdx < ProgramStorage.Groups.Count)
            {
                var cmds = ProgramStorage.Groups[groupIdx].Commands;
                if (cmdIdx >= 0 && cmdIdx < cmds.Count)
                {
                    cmds.RemoveAt(cmdIdx);
                    if (selectedGroupIndex == groupIdx && selectedCommandIndex == cmdIdx)
                    {
                        selectedCommandIndex = -1;
                        selectedSubCommandIndex = -1;
                    }
                    else if (selectedGroupIndex == groupIdx && selectedCommandIndex > cmdIdx)
                    {
                        selectedCommandIndex--;
                    }
                    RefreshWorkspace();
                }
            }
        }

        static void SelectSubBlock(int groupIdx, int cmdIdx, int subIdx)
        {
            if (ShouldIgnoreClick()) return;
            selectedGroupIndex = Mathf.Clamp(groupIdx, 0, ProgramStorage.Groups.Count - 1);
            selectedCommandIndex = cmdIdx;
            selectedSubCommandIndex = subIdx;
            RefreshWorkspace();
        }

        static void DeleteSubBlock(int groupIdx, int cmdIdx, int subIdx)
        {
            if (ShouldIgnoreClick()) return;
            if (groupIdx >= 0 && groupIdx < ProgramStorage.Groups.Count)
            {
                var cmds = ProgramStorage.Groups[groupIdx].Commands;
                if (cmdIdx >= 0 && cmdIdx < cmds.Count)
                {
                    var subs = cmds[cmdIdx].SubCommands;
                    if (subIdx >= 0 && subIdx < subs.Count)
                    {
                        subs.RemoveAt(subIdx);
                        if (selectedGroupIndex == groupIdx && selectedCommandIndex == cmdIdx && selectedSubCommandIndex == subIdx)
                            selectedSubCommandIndex = -1;
                        else if (selectedGroupIndex == groupIdx && selectedCommandIndex == cmdIdx && selectedSubCommandIndex > subIdx)
                            selectedSubCommandIndex--;
                        RefreshWorkspace();
                    }
                }
            }
        }

        static void AddCommand(
            CommandType type,
            float value = 0f,
            List<PartTargetSignature> targetParts = null,
            float value2 = 0f,
            float value3 = 0f,
            float value4 = 0f,
            string textParam = "")
        {
            ProgramStorage.EnsureDefaultGroup();
            selectedGroupIndex = Mathf.Clamp(selectedGroupIndex, 0, ProgramStorage.Groups.Count - 1);

            CommandGroup targetGroup = ProgramStorage.Groups[selectedGroupIndex];
            targetGroup.IsExpanded = true;

            FlightCommand newCmd = new FlightCommand(type, value, targetParts, value2, value3, value4, textParam);
            FlightCommand activeLogic = GetActiveLogicTarget();

            if (activeLogic != null && !newCmd.IsLogicBlock)
            {
                activeLogic.IsExpanded = true;
                activeLogic.SubCommands.Add(newCmd);
                selectedSubCommandIndex = activeLogic.SubCommands.Count - 1;
                ScrollToRow(FindVisualRowIndex(RowKind.SubCommand, selectedGroupIndex, selectedCommandIndex, selectedSubCommandIndex));
            }
            else
            {
                targetGroup.Commands.Add(newCmd);
                selectedCommandIndex = targetGroup.Commands.Count - 1;
                selectedSubCommandIndex = -1;
                ScrollToRow(FindVisualRowIndex(RowKind.Command, selectedGroupIndex, selectedCommandIndex, -1));
            }

            RefreshWorkspace();
        }

        static void AddLaunchCombo()
        {
            AddCommand(CommandType.SetThrottle, 1f);
            AddCommand(CommandType.ActivateStage);
        }

        static void AddCustomAutoSeparation()
        {
            ProgramStorage.EnsureDefaultGroup();
            selectedGroupIndex = Mathf.Clamp(selectedGroupIndex, 0, ProgramStorage.Groups.Count - 1);

            CommandGroup targetGroup = ProgramStorage.Groups[selectedGroupIndex];
            targetGroup.IsExpanded = true;

            FlightCommand newCmd = new FlightCommand(CommandType.AutoSeparation)
            {
                IsExpanded = true,
                SubCommands = new List<FlightCommand>()
            };
            targetGroup.Commands.Add(newCmd);
            selectedCommandIndex = targetGroup.Commands.Count - 1;
            selectedSubCommandIndex = -1;
            ScrollToRow(FindVisualRowIndex(RowKind.Command, selectedGroupIndex, selectedCommandIndex, -1));
            RefreshWorkspace();
        }

        static void AddCustomThrottle()
        {
            string raw = customThrottleInput.Text.Replace(',', '.').Trim();
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float percent))
            {
                percent = Mathf.Clamp(percent, 0f, 100f);
                AddCommand(CommandType.SetThrottle, percent / 100f);
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Masukkan angka 0 sampai 100!", "Enter a number between 0 and 100!"));
            }
        }

        static void AddCustomSmoothThrottle()
        {
            string rawTarget = smoothThrottleTargetInput != null ? smoothThrottleTargetInput.Text.Replace(',', '.').Trim() : "0";
            string rawDur = smoothThrottleDurationInput != null ? smoothThrottleDurationInput.Text.Replace(',', '.').Trim() : "2";
            bool okTarget = float.TryParse(rawTarget, NumberStyles.Float, CultureInfo.InvariantCulture, out float targetPct);
            bool okDur = float.TryParse(rawDur, NumberStyles.Float, CultureInfo.InvariantCulture, out float durationSec);
            if (okTarget && okDur && durationSec >= 0f)
            {
                AddCommand(CommandType.SmoothThrottle, Mathf.Clamp(targetPct, 0f, 100f), null, Mathf.Max(0f, durationSec));
            }
            else
            {
                MsgDrawer.main.Log(Localization.T(
                    "Masukkan target 0-100 dan durasi >= 0 detik!",
                    "Enter target 0-100 and duration >= 0 seconds!"));
            }
        }

        static void AddCustomPitch()
        {
            string raw = customPitchInput.Text.Replace(',', '.').Trim();
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float angle))
            {
                angle = Mathf.Clamp(angle, -180f, 180f);
                AddCommand(CommandType.LockPitch, angle);
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Masukkan sudut -180 sampai 180!", "Enter an angle between -180 and 180!"));
            }
        }

        static void AddCustomSmoothPitch()
        {
            bool ok1 = float.TryParse(smoothAltStartInput.Text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float altStart);
            bool ok2 = float.TryParse(smoothAltEndInput.Text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float altEnd);
            bool ok3 = float.TryParse(smoothPitchStartInput.Text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float pitchStart);
            bool ok4 = float.TryParse(smoothPitchEndInput.Text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float pitchEnd);

            if (!ok1 || !ok2 || !ok3 || !ok4)
            {
                MsgDrawer.main.Log(Localization.T("Semua kolom Smooth Pitch harus berupa angka!", "All Smooth Pitch fields must be numbers!"));
                return;
            }

            if (Mathf.Abs(altEnd - altStart) < 1f)
            {
                MsgDrawer.main.Log(Localization.T("Alt X dan Alt X2 tidak boleh sama!", "Start Alt and End Alt must differ!"));
                return;
            }

            altStart = Mathf.Max(0f, altStart);
            altEnd = Mathf.Max(0f, altEnd);
            pitchStart = Mathf.Clamp(pitchStart, -180f, 180f);
            pitchEnd = Mathf.Clamp(pitchEnd, -180f, 180f);

            AddCommand(CommandType.SmoothPitchByAltitude, altStart, null, altEnd, pitchStart, pitchEnd);
        }

        static string GetAutoLandModeButtonText()
        {
            return selectedAutoLandMode == AutoLandMode.StarshipBellyflop
                ? Localization.T("Mode: Starship (Bellyflop)", "Mode: Starship (Bellyflop)")
                : Localization.T("Mode: Normal (Booster)", "Mode: Normal (Booster)");
        }

        static void ToggleAutoLandMode()
        {
            selectedAutoLandMode = selectedAutoLandMode == AutoLandMode.Normal
                ? AutoLandMode.StarshipBellyflop
                : AutoLandMode.Normal;
            if (autoLandModeToggleBtn != null)
                autoLandModeToggleBtn.Text = GetAutoLandModeButtonText();
        }

        static void AddCustomAutoLand()
        {
            string lm = landmarkNameInput != null ? landmarkNameInput.Text.Trim() : "Launchpad";
            if (string.IsNullOrEmpty(lm)) lm = "Launchpad";

            float tdSpeed = 2.5f;
            if (touchdownSpeedInput != null)
            {
                string rawTd = touchdownSpeedInput.Text.Replace(',', '.').Trim();
                if (float.TryParse(rawTd, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
                    tdSpeed = Mathf.Clamp(parsed, 0.5f, 12f);
            }

            AddCommand(CommandType.AutoLandLandmark, tdSpeed, null, (float)selectedAutoLandMode, 0f, 0f, lm);
        }

        static string GetCatchTargetModeButtonText()
        {
            return catchTargetMode == 0
                ? Localization.T("Target: Mechazilla Auto/Link", "Target: Mechazilla Auto/Link")
                : Localization.T("Target: Manual Pad Alt", "Target: Manual Pad Alt");
        }

        static string GetCatchHeightLabelText()
        {
            return catchTargetMode == 0
                ? Localization.T("Calib Y (m):", "Calib Y (m):")
                : Localization.T("Tinggi Catch (m):", "Catch Alt (m):");
        }

        static void ToggleCatchTargetMode()
        {
            catchTargetMode = catchTargetMode == 0 ? 1 : 0;
            if (catchTargetModeBtn != null)
                catchTargetModeBtn.Text = GetCatchTargetModeButtonText();
            if (catchHeightLabel != null && (Transform)catchHeightLabel != null)
                catchHeightLabel.Text = GetCatchHeightLabelText();
            if (catchHeightOrYInput != null)
            {
                string cur = (catchHeightOrYInput.Text ?? "").Trim();
                if (catchTargetMode == 1 && (cur == "0" || string.IsNullOrEmpty(cur)))
                    catchHeightOrYInput.Text = "35";
                else if (catchTargetMode == 0 && cur == "35")
                    catchHeightOrYInput.Text = "0";
            }
        }

        static string GetMechazillaPickArmsButtonText()
        {
            string partWord = mechazillaPickedArms.Count == 1 ? "Part" : "Parts";
            return Localization.T(
                $"Pilih Part Lengan ({mechazillaPickedArms.Count})",
                $"Pick Arm {partWord} ({mechazillaPickedArms.Count})");
        }

        static string GetMechazillaTriggerButtonText()
        {
            switch (mechazillaTriggerAction)
            {
                case 1:
                    return Localization.T("Aksi Tangkap: Next Stage", "Catch Action: Next Stage");
                case 2:
                    return Localization.T("Aksi Tangkap: Anchor Only", "Catch Action: Anchor Only");
                default:
                    return Localization.T("Aksi Tangkap: Toggle Arms", "Catch Action: Toggle Arms");
            }
        }

        static void ToggleMechazillaTriggerAction()
        {
            mechazillaTriggerAction = (mechazillaTriggerAction + 1) % 3;
            if (mechazillaTriggerBtn != null)
                mechazillaTriggerBtn.Text = GetMechazillaTriggerButtonText();
        }

        static void StartMechazillaArmsPicker()
        {
            isPickingMechazillaArms = true;
            StartPartPickerMode();
            if (pickerInfoLabel != null && (Transform)pickerInfoLabel != null)
            {
                pickerInfoLabel.Text = Localization.T(
                    "Klik part lengan / chopstick Mechazilla.\n(Opsional, klik Simpan setelah selesai)",
                    "Click Mechazilla arm / chopstick parts.\n(Optional, click Save when done)");
            }
        }

        static float ParseFloatInputOrDefault(TextInput input, float defaultVal)
        {
            if (input == null) return defaultVal;
            string raw = (input.Text ?? "").Replace(',', '.').Trim();
            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
                ? parsed
                : defaultVal;
        }

        static void AddCatchCommand(CommandType type)
        {
            float defaultY = catchTargetMode == 0 ? 0f : 35f;
            float heightOrY = ParseFloatInputOrDefault(catchHeightOrYInput, defaultY);
            float offsetX = Mathf.Clamp(ParseFloatInputOrDefault(catchOffsetXInput, 0f), -50f, 50f);
            float descSpd = Mathf.Clamp(ParseFloatInputOrDefault(catchDescentSpeedInput, 1.0f), 0.4f, 3.0f);
            string label = catchTargetMode == 0 ? "Mechazilla" : "Launchpad";
            AddCommand(type, heightOrY, null, offsetX, descSpd, (float)catchTargetMode, label);
        }

        static void AddSuperHeavyCatchCommand()
        {
            AddCatchCommand(CommandType.SuperHeavyCatch);
        }

        static void AddStarshipCatchCommand()
        {
            AddCatchCommand(CommandType.StarshipCatch);
        }

        static void AddMechazillaTowerCommand()
        {
            float offX = Mathf.Clamp(ParseFloatInputOrDefault(mechazillaOffsetXInput, 0f), -50f, 50f);
            float offY = Mathf.Clamp(ParseFloatInputOrDefault(mechazillaOffsetYInput, 0f), -50f, 50f);
            float boxR = Mathf.Clamp(ParseFloatInputOrDefault(mechazillaBoxRadiusInput, 2.5f), 0.5f, 15f);

            List<PartTargetSignature> armSigs = null;
            if (mechazillaPickedArms.Count > 0)
            {
                armSigs = new List<PartTargetSignature>(mechazillaPickedArms.Count);
                for (int i = 0; i < mechazillaPickedArms.Count; i++)
                {
                    PartTargetSignature src = mechazillaPickedArms[i];
                    if (src == null) continue;
                    armSigs.Add(new PartTargetSignature
                    {
                        PartName = src.PartName,
                        RelX = src.RelX,
                        RelY = src.RelY,
                        BuildPartRef = src.BuildPartRef
                    });
                }
            }

            AddCommand(CommandType.MechazillaTowerLink, offY, armSigs, offX, (float)mechazillaTriggerAction, boxR, "MechazillaTower");
        }

        static void AddCustomRcsThrust(string dirCode)
        {
            string raw = rcsDurationInput != null ? rcsDurationInput.Text.Replace(',', '.').Trim() : "2";
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) && seconds > 0f)
            {
                AddCommand(CommandType.RcsThrust, seconds, null, 0f, 0f, 0f, dirCode);
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Masukkan durasi RCS lebih dari 0 detik!", "Enter RCS duration greater than 0 seconds!"));
            }
        }

        static void AddCustomOrbitWait(CommandType waitType)
        {
            string raw = customAltitudeInput.Text.Replace(',', '.').Trim();
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float alt) && alt >= 0f)
            {
                AddCommand(waitType, alt);
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Masukkan ketinggian dalam meter!", "Enter altitude in meters!"));
            }
        }

        static void AddCustomMakeOrbit()
        {
            string raw = makeOrbitPeInput != null ? makeOrbitPeInput.Text.Replace(',', '.').Trim() : "50000";
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float targetPe) && targetPe >= 0f)
            {
                AddCommand(CommandType.MakeOrbit, 1f, null, targetPe);
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Masukkan target Periapsis >= 0 meter!", "Enter target Periapsis >= 0 meters!"));
            }
        }

        static void RefreshTransferBodySelection(bool forceRescan)
        {
            if (forceRescan || transferBodies.Count == 0)
            {
                string prevCode = (transferSelectedBodyIndex >= 0 && transferSelectedBodyIndex < transferBodies.Count && transferBodies[transferSelectedBodyIndex] != null)
                    ? transferBodies[transferSelectedBodyIndex].codeName
                    : "";
                transferBodies.Clear();
                transferBodies.AddRange(InterplanetaryMath.GetAllSolarSystemBodies());

                int restoredIdx = -1;
                if (!string.IsNullOrEmpty(prevCode))
                {
                    for (int i = 0; i < transferBodies.Count; i++)
                    {
                        if (transferBodies[i] != null && string.Equals(transferBodies[i].codeName, prevCode, StringComparison.OrdinalIgnoreCase))
                        {
                            restoredIdx = i;
                            break;
                        }
                    }
                }
                transferSelectedBodyIndex = restoredIdx >= 0 ? restoredIdx : 0;
            }

            if (transferBodies.Count == 0)
            {
                if (transferPlanetBtn != null) transferPlanetBtn.Text = Localization.T("(Kosong)", "(Empty)");
                if (transferPlanetSpecLabel != null && (Transform)transferPlanetSpecLabel != null)
                    transferPlanetSpecLabel.Text = Localization.T("PlanetLoader belum siap", "PlanetLoader not ready");
                return;
            }

            transferSelectedBodyIndex = ((transferSelectedBodyIndex % transferBodies.Count) + transferBodies.Count) % transferBodies.Count;
            SFS.WorldBase.Planet body = transferBodies[transferSelectedBodyIndex];
            if (body == null) return;

            string bodyName = InterplanetaryMath.GetBodyDisplayName(body);
            string parentName = body.parentBody != null ? InterplanetaryMath.GetBodyDisplayName(body.parentBody) : "Root";
            if (transferPlanetBtn != null)
                transferPlanetBtn.Text = bodyName;

            if (transferPlanetSpecLabel != null && (Transform)transferPlanetSpecLabel != null)
            {
                SfsReflectionHelper.GetPlanetAtmosphereInfo(body, out bool hasAtmo, out double atmoH);
                string rTxt = SfsReflectionHelper.FormatMeters(body.Radius);
                string soiTxt = (!double.IsNaN(body.SOI) && !double.IsInfinity(body.SOI) && body.SOI > 0.0)
                    ? SfsReflectionHelper.FormatMeters(body.SOI)
                    : "INF";
                string atmoTxt = hasAtmo ? SfsReflectionHelper.FormatMeters(atmoH) : "None";
                transferPlanetSpecLabel.Text = $"Parent: {parentName}   R: {rTxt}\nSOI: {soiTxt}   Atmo: {atmoTxt}";
            }
        }

        static void CycleTransferBody(int delta)
        {
            if (transferBodies.Count == 0)
                RefreshTransferBodySelection(true);
            if (transferBodies.Count == 0)
                return;

            transferSelectedBodyIndex = ((transferSelectedBodyIndex + delta) % transferBodies.Count + transferBodies.Count) % transferBodies.Count;
            RefreshTransferBodySelection(false);
        }

        static string GetSelectedTransferBodyKey()
        {
            if (transferBodies.Count == 0)
                RefreshTransferBodySelection(true);
            if (transferSelectedBodyIndex >= 0 && transferSelectedBodyIndex < transferBodies.Count && transferBodies[transferSelectedBodyIndex] != null)
            {
                var b = transferBodies[transferSelectedBodyIndex];
                return !string.IsNullOrEmpty(b.codeName) ? b.codeName : InterplanetaryMath.GetBodyDisplayName(b);
            }
            return "";
        }

        static void AddCustomWaitLaunchWindow()
        {
            string bodyKey = GetSelectedTransferBodyKey();
            if (string.IsNullOrEmpty(bodyKey))
            {
                MsgDrawer.main.Log(Localization.T("Pilih planet/bulan tujuan dulu!", "Select target planet/moon first!"));
                return;
            }

            float leadSec = 120f;
            if (transferLeadSecInput != null &&
                float.TryParse(transferLeadSecInput.Text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                leadSec = Mathf.Max(0f, parsed);
            }
            AddCommand(CommandType.WaitLaunchWindow, leadSec, null, 0f, 0f, 0f, bodyKey);
        }

        static void AddCustomTransferToOrbit()
        {
            string bodyKey = GetSelectedTransferBodyKey();
            if (string.IsNullOrEmpty(bodyKey))
            {
                MsgDrawer.main.Log(Localization.T("Pilih planet/bulan tujuan dulu!", "Select target planet/moon first!"));
                return;
            }

            float targetAlt = 0f;
            if (transferTargetAltInput != null &&
                float.TryParse(transferTargetAltInput.Text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                targetAlt = Mathf.Max(0f, parsed);
            }
            AddCommand(CommandType.TransferToOrbit, targetAlt, null, 0f, 0f, 0f, bodyKey);
        }

        static void AddCustomCaptureOrbit()
        {
            float targetAlt = 0f;
            if (transferTargetAltInput != null &&
                float.TryParse(transferTargetAltInput.Text.Replace(',', '.').Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed))
            {
                targetAlt = Mathf.Max(0f, parsed);
            }
            AddCommand(CommandType.CaptureOrbit, targetAlt);
        }

        static float ParseDockDistMeters(float fallback)
        {
            if (dockDistMetersInput != null &&
                float.TryParse(dockDistMetersInput.Text.Replace(",", ".").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) &&
                v >= 5f)
            {
                return v;
            }
            return fallback;
        }

        static void AddCustomRendezvousTarget()
        {
            string tgt = dockTargetNameInput != null ? dockTargetNameInput.Text.Trim() : "";
            AddCommand(CommandType.RendezvousTarget, ParseDockDistMeters(25f), null, 0f, 0f, 0f, tgt);
        }

        static void AddCustomAutoDockPort()
        {
            string tgt = dockTargetNameInput != null ? dockTargetNameInput.Text.Trim() : "";
            AddCommand(CommandType.AutoDockPort, 0f, null, 0f, 0f, 0f, tgt);
        }

        static void AddCustomUndockBackAway()
        {
            AddCommand(CommandType.UndockBackAway, ParseDockDistMeters(25f));
        }

        static void AddCustomWait()
        {
            string raw = customWaitInput.Text.Replace(',', '.').Trim();
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds) && seconds > 0f)
            {
                AddCommand(CommandType.WaitSeconds, seconds);
            }
            else
            {
                MsgDrawer.main.Log(Localization.T("Masukkan angka detik lebih dari 0!", "Enter seconds greater than 0!"));
            }
        }

        static void AddCustomLogicBlock(CommandType logicType, bool isPercent)
        {
            string raw = customLogicValueInput.Text.Replace(',', '.').Trim();
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float val))
            {
                if (isPercent) val = Mathf.Clamp(val, 0f, 100f);
                else val = Mathf.Max(0f, val);
                AddCommand(logicType, val);
            }
            else
            {
                MsgDrawer.main.Log(isPercent
                    ? Localization.T("Masukkan persen 0 sampai 100!", "Enter percent 0 to 100!")
                    : Localization.T("Masukkan ketinggian dalam meter!", "Enter altitude in meters!"));
            }
        }

        static void RemoveLastCommandInTarget()
        {
            ProgramStorage.EnsureDefaultGroup();
            selectedGroupIndex = Mathf.Clamp(selectedGroupIndex, 0, ProgramStorage.Groups.Count - 1);

            FlightCommand activeLogic = GetActiveLogicTarget();
            if (activeLogic != null && activeLogic.SubCommands.Count > 0)
            {
                activeLogic.SubCommands.RemoveAt(activeLogic.SubCommands.Count - 1);
                selectedSubCommandIndex = activeLogic.SubCommands.Count - 1;
                RefreshWorkspace();
                return;
            }

            var cmds = ProgramStorage.Groups[selectedGroupIndex].Commands;
            if (cmds.Count > 0)
            {
                cmds.RemoveAt(cmds.Count - 1);
                selectedCommandIndex = cmds.Count - 1;
                selectedSubCommandIndex = -1;
                RefreshWorkspace();
            }
        }

        static void ClearAll()
        {
            ProgramStorage.Groups.Clear();
            ProgramStorage.EnsureDefaultGroup();
            selectedGroupIndex = 0;
            selectedCommandIndex = -1;
            selectedSubCommandIndex = -1;
            scrollOffset = 0;
            RefreshWorkspace();
        }

        static List<VisualRow> BuildVisualRows()
        {
            visualRowsBuffer.Clear();
            for (int g = 0; g < ProgramStorage.Groups.Count; g++)
            {
                visualRowsBuffer.Add(new VisualRow { Kind = RowKind.Group, GroupIndex = g, CommandIndex = -1, SubCommandIndex = -1 });
                if (ProgramStorage.Groups[g].IsExpanded)
                {
                    var cmds = ProgramStorage.Groups[g].Commands;
                    for (int c = 0; c < cmds.Count; c++)
                    {
                        visualRowsBuffer.Add(new VisualRow { Kind = RowKind.Command, GroupIndex = g, CommandIndex = c, SubCommandIndex = -1 });

                        if (cmds[c].IsLogicBlock && cmds[c].IsExpanded)
                        {
                            for (int s = 0; s < cmds[c].SubCommands.Count; s++)
                                visualRowsBuffer.Add(new VisualRow { Kind = RowKind.SubCommand, GroupIndex = g, CommandIndex = c, SubCommandIndex = s });
                        }
                    }
                }
            }
            return visualRowsBuffer;
        }

        static int FindVisualRowIndex(RowKind kind, int gIdx, int cIdx, int sIdx)
        {
            var rows = BuildVisualRows();
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Kind == kind &&
                    rows[i].GroupIndex == gIdx &&
                    rows[i].CommandIndex == cIdx &&
                    rows[i].SubCommandIndex == sIdx)
                    return i;
            }
            return Mathf.Max(0, rows.Count - 1);
        }

        static void ScrollToRow(int rowIndex)
        {
            if (rowIndex < scrollOffset) scrollOffset = rowIndex;
            else if (rowIndex >= scrollOffset + MaxVisibleRows) scrollOffset = rowIndex - MaxVisibleRows + 1;
        }

        static void ScrollUp()
        {
            if (scrollOffset > 0) { scrollOffset--; RefreshWorkspace(); }
        }

        static void ScrollDown()
        {
            int totalRows = BuildVisualRows().Count;
            if (scrollOffset < totalRows - MaxVisibleRows) { scrollOffset++; RefreshWorkspace(); }
        }

        static void UpdateSelectedPartPreview()
        {
            if (BuildPartHighlighter.Instance == null || BuildPartHighlighter.Instance.IsPickingMode)
                return;

            List<Component> preview = new List<Component>();
            if (selectedGroupIndex >= 0 && selectedGroupIndex < ProgramStorage.Groups.Count)
            {
                var grp = ProgramStorage.Groups[selectedGroupIndex];
                if (selectedCommandIndex >= 0 && selectedCommandIndex < grp.Commands.Count)
                {
                    FlightCommand cmd = grp.Commands[selectedCommandIndex];
                    if (selectedSubCommandIndex >= 0 && selectedSubCommandIndex < cmd.SubCommands.Count)
                        cmd = cmd.SubCommands[selectedSubCommandIndex];

                    if ((cmd.Type == CommandType.ActivateParts || cmd.Type == CommandType.MechazillaTowerLink) && cmd.TargetParts != null)
                    {
                        foreach (var sig in cmd.TargetParts)
                        {
                            if (sig.BuildPartRef != null)
                                preview.Add(sig.BuildPartRef);
                        }
                    }
                }
            }

            BuildPartHighlighter.Instance.SetPreviewParts(preview);
        }

        static void RefreshWorkspace()
        {
            if (blocksListContainer == null || (Transform)blocksListContainer == null) return;

            foreach (GameObject obj in spawnedRows)
            {
                if (obj != null)
                {
                    obj.SetActive(false);
                    obj.transform.SetParent(null, false);
                    UnityEngine.Object.Destroy(obj);
                }
            }
            spawnedRows.Clear();
            renderedEntries.Clear();

            ProgramStorage.EnsureDefaultGroup();
            selectedGroupIndex = Mathf.Clamp(selectedGroupIndex, 0, ProgramStorage.Groups.Count - 1);

            int totalCommands = ProgramStorage.GetTotalCommandCount();
            int totalGroups = ProgramStorage.Groups.Count;
            int linkedCount = ProbeLinkManager.Links.Count;

            string blkWord = totalCommands == 1 ? "Block" : "Blocks";
            string grpWord = totalGroups == 1 ? "Group" : "Groups";
            string lnkWord = linkedCount == 1 ? "Link" : "Links";
            string probeWord = linkedCount == 1 ? "Probe" : "Probes";

            if (miniStatusLabel != null && (Transform)miniStatusLabel != null)
            {
                miniStatusLabel.Text = linkedCount > 0
                    ? Localization.T(
                        $"{totalCommands} Blok   {linkedCount} Probe",
                        $"{totalCommands} {blkWord}   {linkedCount} {probeWord}")
                    : Localization.T(
                        $"{totalCommands} Blok   {totalGroups} Grup",
                        $"{totalCommands} {blkWord}   {totalGroups} {grpWord}");
            }

            if (studioStatusLabel != null && (Transform)studioStatusLabel != null)
            {
                studioStatusLabel.Text = linkedCount > 0
                    ? Localization.T(
                        $"{totalCommands} Blok   {linkedCount} Link",
                        $"{totalCommands} {blkWord}   {linkedCount} {lnkWord}")
                    : Localization.T(
                        $"{totalCommands} Blok   {totalGroups} Grup",
                        $"{totalCommands} {blkWord}   {totalGroups} {grpWord}");
            }

            if (topLinkProbeBtn != null)
            {
                topLinkProbeBtn.Text = linkedCount > 0
                    ? $"Link Probe ({linkedCount})"
                    : Localization.T("Link Probe", "Link Probe");
            }

            FlightCommand activeLogic = GetActiveLogicTarget();
            if (activeTargetLabel != null && (Transform)activeTargetLabel != null)
            {
                if (activeLogic != null)
                    activeTargetLabel.Text = ModIconLibrary.FormatRichTextIcons(
                        Localization.T(
                            $"Sub-Target: {activeLogic.GetShortTitle()}",
                            $"Sub-Target: {activeLogic.GetShortTitle()}"),
                        activeTargetLabel);
                else
                    activeTargetLabel.Text = Localization.T(
                        $"Target Group: {ProgramStorage.Groups[selectedGroupIndex].Name}",
                        $"Target Group: {ProgramStorage.Groups[selectedGroupIndex].Name}");
            }

            List<VisualRow> rows = BuildVisualRows();
            int maxOffset = Mathf.Max(0, rows.Count - MaxVisibleRows);
            scrollOffset = Mathf.Clamp(scrollOffset, 0, maxOffset);

            int end = Mathf.Min(rows.Count, scrollOffset + MaxVisibleRows);

            if (scrollInfoLabel != null && (Transform)scrollInfoLabel != null)
            {
                if (rows.Count > MaxVisibleRows)
                {
                    scrollInfoLabel.Text = $"{scrollOffset + 1}-{end} of {rows.Count}";
                }
                else
                {
                    string rowWord = rows.Count == 1 ? "row" : "rows";
                    scrollInfoLabel.Text = Localization.T($"{rows.Count} baris", $"{rows.Count} {rowWord}");
                }
            }

            Color rowIconTint = new Color(0.92f, 0.94f, 0.98f, 0.92f);

            for (int i = scrollOffset; i < end; i++)
            {
                VisualRow row = rows[i];

                if (row.Kind == RowKind.Group)
                {
                    int gIdx = row.GroupIndex;
                    CommandGroup grp = ProgramStorage.Groups[gIdx];
                    bool isSelectedGroup = (gIdx == selectedGroupIndex && activeLogic == null);

                    Container rowContainer = Builder.CreateContainer(blocksListContainer);
                    rowContainer.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 5);
                    ModUiStyleHelper.SetFixedSize((Transform)rowContainer, 474, 36);

                    string grpTitle = $"{grp.Name} ({grp.Commands.Count})";

                    Button dragBtn = CreateIconOnlyButton(rowContainer, 30, 34, () => { }, ModIconId.DragHandle, 18f, rowIconTint);
                    ModIconId expandIcon = grp.IsExpanded ? ModIconId.ChevronDown : ModIconId.ChevronRight;
                    CreateIconOnlyButton(rowContainer, 30, 34, () => ToggleGroupExpand(gIdx), expandIcon, 17f, rowIconTint);

                    Button grpBtn = Builder.CreateButton(rowContainer, 360, 34, 0, 0, () => SelectGroup(gIdx), grpTitle);
                    ModUiStyleHelper.GetOrCreateButtonOutlines(grpBtn, out UnityEngine.UI.Outline sMain, out UnityEngine.UI.Outline sFill);
                    ModUiStyleHelper.SetOutlineState(sMain, sFill, isSelectedGroup, Color.white);

                    CreateIconOnlyButton(rowContainer, 34, 34, () => DeleteGroup(gIdx), ModIconId.Close, 16f, rowIconTint);

                    GameObject rowGo = ((Transform)rowContainer).gameObject;
                    spawnedRows.Add(rowGo);
                    renderedEntries.Add(new RenderedRowEntry
                    {
                        Row = row,
                        RowRect = rowGo.GetComponent<RectTransform>(),
                        HandleRect = ((Transform)dragBtn).GetComponent<RectTransform>(),
                        HitRect = ((Transform)grpBtn).GetComponent<RectTransform>(),
                        MainButton = grpBtn,
                        StrokeMain = sMain,
                        StrokeFill = sFill,
                        PreviewText = grpTitle,
                        WasSelected = isSelectedGroup
                    });
                }
                else if (row.Kind == RowKind.Command)
                {
                    int gIdx = row.GroupIndex;
                    int cIdx = row.CommandIndex;
                    FlightCommand cmd = ProgramStorage.Groups[gIdx].Commands[cIdx];
                    bool isSelectedBlock = cmd.IsLogicBlock
                        ? (gIdx == selectedGroupIndex && cIdx == selectedCommandIndex)
                        : (gIdx == selectedGroupIndex && cIdx == selectedCommandIndex && selectedSubCommandIndex == -1);

                    Container rowContainer = Builder.CreateContainer(blocksListContainer);
                    rowContainer.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 5);
                    ModUiStyleHelper.SetFixedSize((Transform)rowContainer, 474, 35);

                    string cmdRawLabel = $"{cIdx + 1}. {cmd.GetDisplayText()}";
                    Button cmdBtn;
                    Button dragBtn;

                    if (cmd.IsLogicBlock)
                    {
                        Builder.CreateLabel(rowContainer, 14, 33, 0, 0, "");
                        dragBtn = CreateIconOnlyButton(rowContainer, 28, 33, () => { }, ModIconId.DragHandle, 17f, rowIconTint);
                        ModIconId expandIcon = cmd.IsExpanded ? ModIconId.ChevronDown : ModIconId.ChevronRight;
                        CreateIconOnlyButton(rowContainer, 28, 33, () => ToggleLogicExpand(gIdx, cIdx), expandIcon, 16f, rowIconTint);

                        cmdBtn = Builder.CreateButton(rowContainer, 346, 33, 0, 0, () => SelectBlock(gIdx, cIdx), cmdRawLabel);
                        CreateIconOnlyButton(rowContainer, 34, 33, () => DeleteBlock(gIdx, cIdx), ModIconId.Close, 16f, rowIconTint);
                    }
                    else
                    {
                        Builder.CreateLabel(rowContainer, 14, 33, 0, 0, "");
                        dragBtn = CreateIconOnlyButton(rowContainer, 28, 33, () => { }, ModIconId.DragHandle, 17f, rowIconTint);

                        cmdBtn = Builder.CreateButton(rowContainer, 379, 33, 0, 0, () => SelectBlock(gIdx, cIdx), cmdRawLabel);
                        CreateIconOnlyButton(rowContainer, 34, 33, () => DeleteBlock(gIdx, cIdx), ModIconId.Close, 16f, rowIconTint);
                    }

                    float cmdNativeFont = GetNativeButtonFontSize(cmdBtn);
                    ModIconLibrary.AttachLeftIconToButton(
                        cmdBtn, cmd.GetCategoryIconId(), 18f, 8f, 6f, 6f,
                        new Color(0.94f, 0.96f, 1f, 0.95f), Mathf.Max(13f, cmdNativeFont - 5f), cmdNativeFont);
                    string cmdFormattedLabel = ModIconLibrary.FormatRichTextIcons(cmdRawLabel, cmdBtn);
                    cmdBtn.Text = cmdFormattedLabel;

                    ModUiStyleHelper.GetOrCreateButtonOutlines(cmdBtn, out UnityEngine.UI.Outline sMain, out UnityEngine.UI.Outline sFill);
                    Color cmdOutlineColor = cmd.Type == CommandType.AutoSeparation
                        ? new Color(0.95f, 0.72f, 0.28f, 1f)
                        : Color.white;
                    ModUiStyleHelper.SetOutlineState(sMain, sFill, isSelectedBlock, cmdOutlineColor);

                    GameObject rowGo = ((Transform)rowContainer).gameObject;
                    spawnedRows.Add(rowGo);
                    renderedEntries.Add(new RenderedRowEntry
                    {
                        Row = row,
                        RowRect = rowGo.GetComponent<RectTransform>(),
                        HandleRect = ((Transform)dragBtn).GetComponent<RectTransform>(),
                        HitRect = ((Transform)cmdBtn).GetComponent<RectTransform>(),
                        MainButton = cmdBtn,
                        StrokeMain = sMain,
                        StrokeFill = sFill,
                        PreviewText = cmdFormattedLabel,
                        WasSelected = isSelectedBlock
                    });
                }
                else if (row.Kind == RowKind.SubCommand)
                {
                    int gIdx = row.GroupIndex;
                    int cIdx = row.CommandIndex;
                    int sIdx = row.SubCommandIndex;
                    FlightCommand subCmd = ProgramStorage.Groups[gIdx].Commands[cIdx].SubCommands[sIdx];
                    bool isSelectedSub = (gIdx == selectedGroupIndex && cIdx == selectedCommandIndex && sIdx == selectedSubCommandIndex);

                    Container rowContainer = Builder.CreateContainer(blocksListContainer);
                    rowContainer.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 5);
                    ModUiStyleHelper.SetFixedSize((Transform)rowContainer, 474, 33);

                    Builder.CreateLabel(rowContainer, 28, 31, 0, 0, "");
                    Button dragBtn = CreateIconOnlyButton(rowContainer, 28, 31, () => { }, ModIconId.DragHandle, 16f, rowIconTint);

                    string subRawLabel = $"{cIdx + 1}.{sIdx + 1} {subCmd.GetDisplayText()}";
                    Button subBtn = Builder.CreateButton(rowContainer, 365, 31, 0, 0, () => SelectSubBlock(gIdx, cIdx, sIdx), subRawLabel);
                    float subNativeFont = GetNativeButtonFontSize(subBtn);
                    ModIconLibrary.AttachLeftIconToButton(
                        subBtn, subCmd.GetCategoryIconId(), 17f, 8f, 6f, 6f,
                        new Color(0.90f, 0.93f, 0.98f, 0.92f), Mathf.Max(12.5f, subNativeFont - 5f), subNativeFont);
                    string subLabel = ModIconLibrary.FormatRichTextIcons(subRawLabel, subBtn);
                    subBtn.Text = subLabel;

                    ModUiStyleHelper.GetOrCreateButtonOutlines(subBtn, out UnityEngine.UI.Outline sMain, out UnityEngine.UI.Outline sFill);
                    ModUiStyleHelper.SetOutlineState(sMain, sFill, isSelectedSub, Color.white);

                    CreateIconOnlyButton(rowContainer, 34, 31, () => DeleteSubBlock(gIdx, cIdx, sIdx), ModIconId.Close, 15f, rowIconTint);

                    GameObject rowGo = ((Transform)rowContainer).gameObject;
                    spawnedRows.Add(rowGo);
                    renderedEntries.Add(new RenderedRowEntry
                    {
                        Row = row,
                        RowRect = rowGo.GetComponent<RectTransform>(),
                        HandleRect = ((Transform)dragBtn).GetComponent<RectTransform>(),
                        HitRect = ((Transform)subBtn).GetComponent<RectTransform>(),
                        MainButton = subBtn,
                        StrokeMain = sMain,
                        StrokeFill = sFill,
                        PreviewText = subLabel,
                        WasSelected = isSelectedSub
                    });
                }
            }

            RectTransform listRt = ((Transform)blocksListContainer).GetComponent<RectTransform>();
            if (listRt != null)
                UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(listRt);

            UpdateSelectedPartPreview();
        }
    }

    public class FlightMonitorUI
    {
        static GameObject miniHolder;
        static GameObject fullHolder;

        static readonly int MiniWinID = Builder.GetRandomID();
        static readonly int FullWinID = Builder.GetRandomID();

        static Label miniRunningLabel;
        static Label statusBadgeLabel;
        static Button releaseCatchButton;
        static Button fullFtsButton;
        static Button miniFtsButton;
        static Button miniWpButton;
        static Button miniDockButton;
        static Button miniTrkButton;
        static Button fullTrkButton;
        static Label wpBarLabel;
        static Button wpBarButton;
        static Button dockBarButton;
        static Label telemetryLabel;
        static Label phaseLabel;
        static Label runningNowLabel;
        static Label runningDetailLabel;
        static Label[] upcomingLabels = new Label[6];
        static UnityEngine.UI.Image miniRunningIcon;
        static UnityEngine.UI.Image statusBadgeIcon;
        static UnityEngine.UI.Image wpBarIcon;
        static UnityEngine.UI.Image phaseHeaderIcon;
        static UnityEngine.UI.Image runningNowIcon;
        static UnityEngine.UI.Image[] upcomingIcons = new UnityEngine.UI.Image[6];

        static FlightComputer boundComputer;

        static bool ftsArmed = false;
        static float ftsArmExpireUnscaledTime = -999f;
        static Rocket ftsArmedRocket = null;
        const float FtsArmTimeoutSec = 4.0f;

        static string lastHeaderStatus;
        static string lastTelemetry;
        static string lastPhase;
        static string lastRunningNow;
        static string lastRunningDetail;
        static string lastMiniRunning;
        static string lastWpBarText;
        static int lastWpVisualState = -1;
        static ModIconId? lastStatusBadgeIconId;
        static ModIconId? lastWpBarIconId;
        static ModIconId? lastPhaseHeaderIconId;
        static ModIconId? lastMiniRunningIconId;
        static ModIconId? lastRunningNowIconId;
        static readonly ModIconId?[] lastUpcomingIconIds = new ModIconId?[6];
        static readonly bool[] lastUpcomingIconVisible = new bool[6];
        static readonly string[] lastUpcoming = new string[6];
        static FlightComputer.MonitorStatusState? lastStatusState;

        static readonly Color NativeTextPrimary = Color.white;
        static readonly Color NativeTextSoft = new Color(0.88f, 0.90f, 0.94f, 1f);
        static readonly Color NativeTextSecondary = new Color(0.64f, 0.68f, 0.74f, 1f);
        static readonly Color NativeIconStandby = new Color(1f, 1f, 1f, 0.90f);

        static void SetButtonState(Button btn, Color fg, float alpha)
        {
            if (btn == null || (Transform)btn == null) return;
            btn.TextColor = fg;
            ModIconLibrary.SetAttachedIconColor(btn, fg);
            GameObject go = ((Transform)btn).gameObject;
            CanvasGroup cg = go.GetComponent<CanvasGroup>();
            if (cg == null) cg = go.AddComponent<CanvasGroup>();
            cg.alpha = Mathf.Clamp(alpha, 0.25f, 1f);
        }

        static ModIconId GetStatusIconId(FlightComputer fc)
        {
            if (fc == null) return ModIconId.Monitor;
            if (fc.isExecutingRendezvous) return ModIconId.Docking;
            if (fc.StatusState == FlightComputer.MonitorStatusState.Aborted) return ModIconId.Stop;
            if (fc.StatusState == FlightComputer.MonitorStatusState.Hold) return ModIconId.Pause;
            if (fc.StatusState == FlightComputer.MonitorStatusState.Running)
                return fc.IsAutoLandActive ? ModIconId.LandingTarget : ModIconId.Play;
            return ModIconId.Monitor;
        }

        static void AddHairlineDivider(Window win, float width)
        {
            GameObject div = new GameObject("Divider");
            div.transform.SetParent((Transform)win, false);
            UnityEngine.UI.Image img = div.AddComponent<UnityEngine.UI.Image>();
            img.color = new Color(1f, 1f, 1f, 0.08f);
            img.raycastTarget = false;
            ModUiStyleHelper.SetFixedSize(div.transform, width, 1f);
        }

        static string FormatMonitorBadge(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "Standby";
            switch (raw.Trim().ToUpperInvariant())
            {
                case "STANDBY": return "Standby";
                case "RUNNING": return "Running";
                case "HOLD": return "Hold";
                case "DONE": return "Done";
                case "ABORTED": return "Aborted";
                case "DIHENTIKAN": return "Aborted";
                case "ARMED": return "Armed";
                case "LOST": return "Lost";
                case "HANCUR": return "Lost";
                case "AUTO-DOCK": return "Auto Dock";
                case "RDV HOLD": return "Hold";
                case "DOCKED": return "Docked";
                case "FTS": return "FTS";
                case "FTS TERMINATED": return "FTS";
                case "STARTING...": return "Starting";
                case "SIAP...": return "Siap";
                default: return raw;
            }
        }

        static string CleanMonitorRunningText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "-";
            string s = raw.Trim();
            if (s.StartsWith("► ")) s = s.Substring(2).TrimStart();
            else if (s.StartsWith("►")) s = s.Substring(1).TrimStart();
            if (s.StartsWith("[", StringComparison.Ordinal))
            {
                int closeIdx = s.IndexOf(']');
                if (closeIdx > 1 && closeIdx <= 18)
                {
                    string stripped = s.Substring(closeIdx + 1).TrimStart();
                    if (!string.IsNullOrEmpty(stripped))
                        s = stripped;
                }
            }
            if (s.EndsWith(" (Manual)", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 9).TrimEnd();
            if (string.Equals(s, "FTS TERMINATED", StringComparison.OrdinalIgnoreCase))
                return "FTS terminated";
            return s;
        }

        static void ResetDisplayCache()
        {
            lastHeaderStatus = null;
            lastTelemetry = null;
            lastPhase = null;
            lastRunningNow = null;
            lastRunningDetail = null;
            lastMiniRunning = null;
            lastWpBarText = null;
            lastWpVisualState = -1;
            lastStatusBadgeIconId = null;
            lastWpBarIconId = null;
            lastPhaseHeaderIconId = null;
            lastMiniRunningIconId = null;
            lastRunningNowIconId = null;
            lastStatusState = null;
            for (int i = 0; i < lastUpcoming.Length; i++)
            {
                lastUpcoming[i] = null;
                lastUpcomingIconIds[i] = null;
                lastUpcomingIconVisible[i] = false;
            }
        }

        public static bool IsBoundTo(FlightComputer fc)
        {
            return boundComputer != null && boundComputer == fc;
        }

        public static void ShowGUI(FlightComputer computer, bool startExpanded = true)
        {
            try
            {
                AutoLandWaypointUI.CloseGUI();
                DockingNavUI.CloseGUI();
                if (miniHolder != null) UnityEngine.Object.Destroy(miniHolder);
                if (fullHolder != null) UnityEngine.Object.Destroy(fullHolder);

                miniHolder = null;
                fullHolder = null;
                statusBadgeLabel = null;
                releaseCatchButton = null;
                fullFtsButton = null;
                miniFtsButton = null;
                miniWpButton = null;
                miniDockButton = null;
                miniTrkButton = null;
                fullTrkButton = null;
                wpBarLabel = null;
                wpBarButton = null;
                dockBarButton = null;
                miniRunningIcon = null;
                statusBadgeIcon = null;
                wpBarIcon = null;
                phaseHeaderIcon = null;
                runningNowIcon = null;
                for (int i = 0; i < upcomingIcons.Length; i++)
                    upcomingIcons[i] = null;
                ftsArmed = false;
                ftsArmExpireUnscaledTime = -999f;
                ftsArmedRocket = null;
                boundComputer = computer;
                ResetDisplayCache();

                BuildMiniMonitor();
                BuildFullMonitor();

                SetExpanded(startExpanded);
                RefreshDisplay();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FlightMonitorUI_ShowGUI", "FlightMonitorUI.ShowGUI error", ex);
            }
        }

        static void BuildMiniMonitor()
        {
            miniHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightMonitorMini");
            Window miniWin = Builder.CreateWindow(miniHolder.transform, MiniWinID, 496, 154, -340, 260, true, true, 0.92f, "Flight Monitor");
            miniWin.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(12, 12, 8, 12));
            PlatformCompat.ApplyMobileWindowLayout(miniHolder, miniWin, 496f, 154f, dockTopRight: false, reserveBottomControls: true);

            miniRunningLabel = Builder.CreateLabel(miniWin, 472, 32, 0, 0, "");
            miniRunningLabel.Color = NativeTextPrimary;
            miniRunningLabel.FontSize = 16f;
            miniRunningLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(miniRunningLabel, 513);
            miniRunningIcon = ModIconLibrary.AttachIconToLabel(miniRunningLabel, ModIconId.Monitor, 28f, 0f, 8f, NativeIconStandby);

            Container miniBtnRow = Builder.CreateContainer(miniWin);
            miniBtnRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 4);
            ModUiStyleHelper.SetFixedSize((Transform)miniBtnRow, 472, 38);

            Button miniOpenBtn = Builder.CreateButton(miniBtnRow, 78, 38, 0, 0, () => SetExpanded(true),
                Localization.T("Buka", "Open"));
            ModIconLibrary.AttachIconToButton(miniOpenBtn, ModIconId.ChevronDown, 22f, 6f, 5f, 6f, false, NativeTextSoft, 9f, 13.5f);

            miniWpButton = Builder.CreateButton(miniBtnRow, 71, 38, 0, 0, () => AutoLandWaypointUI.ToggleGUI(), "Pad");
            ModIconLibrary.AttachIconToButton(miniWpButton, ModIconId.LandingTarget, 22f, 6f, 5f, 6f, false, NativeTextSoft, 9f, 13.5f);

            miniDockButton = Builder.CreateButton(miniBtnRow, 76, 38, 0, 0, () => DockingNavUI.ToggleGUI(), "Dock");
            ModIconLibrary.AttachIconToButton(miniDockButton, ModIconId.Docking, 22f, 6f, 5f, 6f, false, NativeTextSoft, 9f, 13.5f);

            Button miniCamBtn = Builder.CreateButton(miniBtnRow, 73, 38, 0, 0, () => DualCamWindow.ToggleUserVisibility(), "Cam");
            ModIconLibrary.AttachIconToButton(miniCamBtn, ModIconId.Camera, 22f, 6f, 5f, 6f, false, NativeTextSoft, 9f, 13.5f);

            miniTrkButton = Builder.CreateButton(miniBtnRow, 83, 38, 0, 0, OnTrkClicked, "Track");
            ModIconLibrary.AttachIconToButton(miniTrkButton, ModIconId.Track, 22f, 6f, 5f, 6f, false, NativeTextSoft, 9f, 13.5f);

            miniFtsButton = Builder.CreateButton(miniBtnRow, 71, 38, 0, 0, OnFtsClicked, "FTS");
            ModIconLibrary.AttachIconToButton(miniFtsButton, ModIconId.Fts, 22f, 6f, 5f, 6f, false, NativeTextSoft, 8.5f, 13.5f);

            ApplyFtsButtonVisual(miniFtsButton, false);
            UpdateTrkButtonVisual();
        }

        static void BuildFullMonitor()
        {
            fullHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightMonitorFull");
            Window win = Builder.CreateWindow(fullHolder.transform, FullWinID, 496, 624, -330, 120, true, true, 0.92f,
                Localization.T("Monitor", "Flight Monitor"));
            win.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(12, 12, 8, 14));
            PlatformCompat.ApplyMobileWindowLayout(fullHolder, win, 496f, 624f, dockTopRight: false, reserveBottomControls: true);

            Container navRow = Builder.CreateContainer(win);
            navRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)navRow, 472, 38);

            Button hideBtn = Builder.CreateButton(navRow, 90, 38, 0, 0, () => SetExpanded(false),
                Localization.T("Tutup", "Hide"));
            ModIconLibrary.AttachIconToButton(hideBtn, ModIconId.ChevronUp, 21f, 8f, 6f, 8f, false, NativeTextSoft, 9.5f, 14f);

            Button camBtn = Builder.CreateButton(navRow, 84, 38, 0, 0, () => DualCamWindow.ToggleUserVisibility(), "Cam");
            ModIconLibrary.AttachIconToButton(camBtn, ModIconId.Camera, 21f, 8f, 6f, 8f, false, NativeTextSoft, 9.5f, 14f);

            fullTrkButton = Builder.CreateButton(navRow, 96, 38, 0, 0, OnTrkClicked, "Track");
            ModIconLibrary.AttachIconToButton(fullTrkButton, ModIconId.Track, 21f, 8f, 6f, 8f, false, NativeTextSoft, 9.5f, 14f);

            wpBarButton = Builder.CreateButton(navRow, 84, 38, 0, 0, () => AutoLandWaypointUI.ToggleGUI(), "Pad");
            ModIconLibrary.AttachIconToButton(wpBarButton, ModIconId.LandingTarget, 21f, 8f, 6f, 8f, false, NativeTextSoft, 9.5f, 14f);

            dockBarButton = Builder.CreateButton(navRow, 94, 38, 0, 0, () => DockingNavUI.ToggleGUI(), "Dock");
            ModIconLibrary.AttachIconToButton(dockBarButton, ModIconId.Docking, 21f, 8f, 6f, 8f, false, NativeTextSoft, 9.5f, 14f);

            Container ctrlRow = Builder.CreateContainer(win);
            ctrlRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)ctrlRow, 472, 38);

            statusBadgeLabel = Builder.CreateLabel(ctrlRow, 136, 34, 0, 0, "Standby");
            statusBadgeLabel.Color = NativeTextSoft;
            statusBadgeLabel.FontSize = 15f;
            statusBadgeLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(statusBadgeLabel, 513);
            statusBadgeIcon = ModIconLibrary.AttachIconToLabel(statusBadgeLabel, ModIconId.Monitor, 25f, 0f, 8f, NativeIconStandby);

            Button restartBtn = Builder.CreateButton(ctrlRow, 108, 38, 0, 0, OnRestartClicked,
                Localization.T("Ulangi", "Restart"));
            ModIconLibrary.AttachIconToButton(restartBtn, ModIconId.Refresh, 21f, 8f, 6f, 8f, false, NativeTextSoft, 9.5f, 14f);

            Button abortBtn = Builder.CreateButton(ctrlRow, 100, 38, 0, 0, OnStopClicked,
                Localization.T("Stop", "Abort"));
            ModIconLibrary.AttachIconToButton(abortBtn, ModIconId.Stop, 20f, 8f, 6f, 8f, false, NativeTextSoft, 9.5f, 14f);

            fullFtsButton = Builder.CreateButton(ctrlRow, 110, 38, 0, 0, OnFtsClicked, "FTS");
            ModIconLibrary.AttachIconToButton(fullFtsButton, ModIconId.Fts, 21f, 8f, 6f, 8f, false, NativeTextSoft, 9f, 14f);

            ApplyFtsButtonVisual(fullFtsButton, false);
            UpdateTrkButtonVisual();

            AddHairlineDivider(win, 472);

            telemetryLabel = Builder.CreateLabel(win, 472, 42, 0, 0, "Alt 0 m   Ap 0 m   Pe 0 m\nFuel 100%   Stage 100%");
            telemetryLabel.Color = NativeTextSoft;
            telemetryLabel.FontSize = 13.5f;
            telemetryLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(telemetryLabel, 514);

            AddHairlineDivider(win, 472);

            wpBarLabel = Builder.CreateLabel(win, 472, 24, 0, 0, Localization.T("Target: Launchpad", "Target: Launchpad"));
            wpBarLabel.Color = NativeTextSecondary;
            wpBarLabel.FontSize = 12.5f;
            wpBarLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(wpBarLabel, 513);
            wpBarIcon = ModIconLibrary.AttachIconToLabel(wpBarLabel, ModIconId.LandingTarget, 18f, 0f, 7f, NativeTextSecondary);

            AddHairlineDivider(win, 472);

            phaseLabel = Builder.CreateLabel(win, 472, 24, 0, 0, Localization.T("Aktif", "Active"));
            phaseLabel.Color = NativeTextSecondary;
            phaseLabel.FontSize = 12f;
            phaseLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(phaseLabel, 513);
            phaseHeaderIcon = ModIconLibrary.AttachIconToLabel(phaseLabel, ModIconId.Monitor, 18f, 0f, 7f, NativeTextSecondary);

            runningNowLabel = Builder.CreateLabel(win, 472, 28, 0, 0, "-");
            runningNowLabel.Color = NativeTextPrimary;
            runningNowLabel.FontSize = 15.5f;
            runningNowLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(runningNowLabel, 513);
            runningNowIcon = ModIconLibrary.AttachIconToLabel(runningNowLabel, ModIconId.Monitor, 20f, 0f, 7f, NativeTextPrimary);

            runningDetailLabel = Builder.CreateLabel(win, 472, 22, 0, 0, "");
            runningDetailLabel.Color = NativeTextSecondary;
            runningDetailLabel.FontSize = 13f;
            runningDetailLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(runningDetailLabel, 513);

            releaseCatchButton = Builder.CreateButton(win, 472, 38, 0, 0, OnReleaseCatchClicked,
                Localization.T("Lepas Jepitan", "Release Catch"));
            ModIconLibrary.AttachIconToButton(releaseCatchButton, ModIconId.ReleaseClamp, 22f, 12f, 7f, 12f, false, NativeTextPrimary, 11f, 15f);
            ((Transform)releaseCatchButton).gameObject.SetActive(false);

            AddHairlineDivider(win, 472);

            Label queueHeader = Builder.CreateLabel(win, 472, 24, 0, 0, Localization.T("Berikutnya", "Next"));
            queueHeader.Color = NativeTextSecondary;
            queueHeader.FontSize = 12f;
            queueHeader.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(queueHeader, 513);
            ModIconLibrary.AttachIconToLabel(queueHeader, ModIconId.Queue, 18f, 0f, 7f, NativeTextSecondary);

            for (int i = 0; i < upcomingLabels.Length; i++)
            {
                upcomingLabels[i] = Builder.CreateLabel(win, 472, 24, 0, 0, "");
                upcomingLabels[i].Color = NativeTextSoft;
                upcomingLabels[i].FontSize = 13.5f;
                upcomingLabels[i].AutoFontResize = true;
                ModUiStyleHelper.SetLabelAlignment(upcomingLabels[i], 513);
                upcomingIcons[i] = ModIconLibrary.AttachIconToLabel(upcomingLabels[i], ModIconId.Queue, 16f, 0f, 7f, NativeTextSoft);
                ModIconLibrary.SetLabelIconVisible(upcomingLabels[i], upcomingIcons[i], false, 23f);
            }
        }

        static void ApplyFtsButtonVisual(Button btn, bool armed)
        {
            if (btn == null || (Transform)btn == null)
                return;
            btn.Text = armed ? (btn == miniFtsButton ? "Confirm" : "Confirm FTS") : "FTS";
            SetButtonState(btn, armed ? NativeTextPrimary : NativeTextSoft, armed ? 1.0f : 0.88f);
        }

        static void UpdateFtsButtonState(Rocket activePlayerRocket)
        {
            if (ftsArmed)
            {
                if (activePlayerRocket == null ||
                    ftsArmedRocket != activePlayerRocket ||
                    Time.unscaledTime >= ftsArmExpireUnscaledTime)
                {
                    ftsArmed = false;
                    ftsArmedRocket = null;
                    ftsArmExpireUnscaledTime = -999f;
                }
            }

            bool hasActiveRocket = activePlayerRocket != null;
            bool armedNow = ftsArmed && hasActiveRocket;

            if (fullFtsButton != null && (Transform)fullFtsButton != null)
            {
                GameObject go = ((Transform)fullFtsButton).gameObject;
                if (go != null && go.activeSelf != hasActiveRocket)
                    go.SetActive(hasActiveRocket);
                if (hasActiveRocket)
                    ApplyFtsButtonVisual(fullFtsButton, armedNow);
            }

            if (miniFtsButton != null && (Transform)miniFtsButton != null)
            {
                GameObject go = ((Transform)miniFtsButton).gameObject;
                if (go != null && go.activeSelf != hasActiveRocket)
                    go.SetActive(hasActiveRocket);
                if (hasActiveRocket)
                    ApplyFtsButtonVisual(miniFtsButton, armedNow);
            }
        }

        static void OnTrkClicked()
        {
            RocketTrackingOverlay.ToggleEnabled();
            UpdateTrkButtonVisual();
        }

        static void UpdateTrkButtonVisual()
        {
            bool enabled = RocketTrackingOverlay.TrackingEnabled;
            Color fg = enabled ? NativeTextPrimary : NativeTextSecondary;
            float alpha = enabled ? 1.0f : 0.78f;
            if (miniTrkButton != null && (Transform)miniTrkButton != null)
                SetButtonState(miniTrkButton, fg, alpha);
            if (fullTrkButton != null && (Transform)fullTrkButton != null)
                SetButtonState(fullTrkButton, fg, alpha);
        }

        static void OnFtsClicked()
        {
            try
            {
                Rocket active = FlightComputer.GetActivePlayerRocket();
                if (active == null)
                {
                    ftsArmed = false;
                    ftsArmedRocket = null;
                    ftsArmExpireUnscaledTime = -999f;
                    UpdateFtsButtonState(null);
                    return;
                }

                if (!ftsArmed || ftsArmedRocket != active || Time.unscaledTime >= ftsArmExpireUnscaledTime)
                {
                    ftsArmed = true;
                    ftsArmedRocket = active;
                    ftsArmExpireUnscaledTime = Time.unscaledTime + FtsArmTimeoutSec;
                    string rName = !string.IsNullOrEmpty(active.rocketName)
                        ? active.rocketName
                        : (!string.IsNullOrEmpty(active.name) ? active.name : "Rocket");
                    MsgDrawer.main?.Log(Localization.T(
                        $"FTS siaga ({rName}) - klik CONFIRM FTS dalam 4 dtk",
                        $"FTS armed ({rName}) - click CONFIRM FTS within 4s"));
                    UpdateFtsButtonState(active);
                    return;
                }

                ftsArmed = false;
                ftsArmedRocket = null;
                ftsArmExpireUnscaledTime = -999f;
                UpdateFtsButtonState(null);
                FlightTerminationSystem.TriggerFlightTerminationSystem(active);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FlightMonitorUI_OnFtsClicked", "FlightMonitorUI.OnFtsClicked error", ex);
            }
        }

        static void SetExpanded(bool expanded)
        {
            try
            {
                if (miniHolder != null) miniHolder.SetActive(!expanded);
                if (fullHolder != null) fullHolder.SetActive(expanded);
                RefreshDisplay();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FlightMonitorUI_SetExpanded", "FlightMonitorUI.SetExpanded error", ex);
            }
        }

        static void OnRestartClicked()
        {
            try
            {
                if (FlightComputerManager.Instance != null)
                {
                    Rocket activePlayer = FlightComputer.GetActivePlayerRocket();
                    FlightComputer resolved = FlightComputerManager.GetComputerForRocket(activePlayer);
                    if (resolved != boundComputer)
                    {
                        boundComputer = resolved;
                        ResetDisplayCache();
                        if (boundComputer != null)
                            boundComputer.UpdateLiveTelemetry();
                    }
                }

                if (boundComputer != null)
                {
                    boundComputer.RestartProgram();
                    RefreshDisplay();
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FlightMonitorUI_OnRestartClicked", "FlightMonitorUI.OnRestartClicked error", ex);
            }
        }

        static bool TryFindVisibleClampedInstance(Rocket activePlayerRocket, out MechazillaCatchClamp activeClamp)
        {
            activeClamp = null;
            Rocket monitoredRocket = boundComputer != null ? boundComputer.GetControlledRocket() : null;
            if (monitoredRocket != null && MechazillaCatchClamp.TryGetActiveClamp(monitoredRocket, out activeClamp))
                return true;
            if (activePlayerRocket != null && MechazillaCatchClamp.TryGetActiveClamp(activePlayerRocket, out activeClamp))
                return true;
            return false;
        }

        static void UpdateWaypointBarDisplay()
        {
            string displayText;
            int visState = 0;
            bool dockActive = boundComputer != null && boundComputer.isExecutingRendezvous;
            if (dockActive)
            {
                displayText = $"Dock {boundComputer.GetShortDockPhaseTag()}   {SfsReflectionHelper.FormatMeters(boundComputer.dockDistM)}";
                visState = 1;
            }
            else if (AutoLandWaypointUI.TryGetTransientBlockBanner(out string blockedBanner))
            {
                displayText = blockedBanner;
                visState = 3;
            }
            else if (boundComputer != null && boundComputer.ActiveLandingWaypoint != null)
            {
                LandingWaypoint wp = boundComputer.ActiveLandingWaypoint;
                WaypointFeasibilityReport rep = boundComputer.ActiveWaypointFeasibility;
                if (rep.Level == WaypointFeasibilityLevel.Blocked)
                {
                    displayText = $"Alert: {wp.DisplayName} · {rep.LocalizedReason}";
                    visState = 3;
                }
                else if (rep.Level == WaypointFeasibilityLevel.Warning)
                {
                    displayText = $"Warn: {wp.DisplayName} · {rep.LocalizedReason}";
                    visState = 2;
                }
                else
                {
                    displayText = $"Pad: {wp.DisplayName}";
                    visState = 1;
                }
            }
            else if (boundComputer != null && boundComputer.IsAutoLandActive)
            {
                string tgt = boundComputer.ActiveLandingTargetDisplayName;
                displayText = string.IsNullOrEmpty(tgt) ? "Target: Launchpad" : $"Auto: {tgt}";
                visState = 1;
            }
            else
            {
                displayText = Localization.T("Target: Launchpad", "Target: Launchpad");
                visState = 0;
            }

            if (visState != lastWpVisualState)
            {
                lastWpVisualState = visState;
                Color labelCol = visState == 1 ? NativeTextPrimary : (visState >= 2 ? NativeTextSoft : NativeTextSecondary);

                if (wpBarLabel != null && (Transform)wpBarLabel != null)
                    wpBarLabel.Color = labelCol;
                if (wpBarButton != null)
                    SetButtonState(wpBarButton, visState >= 1 ? NativeTextPrimary : NativeTextSoft, visState == 1 ? 1.0f : (visState >= 2 ? 0.78f : 0.88f));
                if (miniWpButton != null)
                {
                    SetButtonState(miniWpButton, visState >= 1 ? NativeTextPrimary : NativeTextSoft, visState == 1 ? 1.0f : (visState >= 2 ? 0.78f : 0.88f));
                    miniWpButton.Text = visState == 3 ? "Pad !" : "Pad";
                }
            }

            ModIconId desiredWpIcon = dockActive ? ModIconId.Docking : ModIconId.LandingTarget;
            Color desiredWpCol = visState == 1 ? NativeTextPrimary : (visState >= 2 ? NativeTextSoft : NativeTextSecondary);
            if (wpBarIcon != null && (!lastWpBarIconId.HasValue || lastWpBarIconId.Value != desiredWpIcon || wpBarIcon.color != desiredWpCol))
            {
                lastWpBarIconId = desiredWpIcon;
                ModIconLibrary.SetIcon(wpBarIcon, desiredWpIcon, desiredWpCol);
            }

            if (wpBarLabel != null && (Transform)wpBarLabel != null && !string.Equals(displayText, lastWpBarText, StringComparison.Ordinal))
            {
                lastWpBarText = displayText;
                wpBarLabel.Text = displayText;
            }

            if (dockBarButton != null)
                SetButtonState(dockBarButton, dockActive ? NativeTextPrimary : NativeTextSoft, dockActive ? 1.0f : 0.88f);
            if (miniDockButton != null)
                SetButtonState(miniDockButton, dockActive ? NativeTextPrimary : NativeTextSoft, dockActive ? 1.0f : 0.88f);
        }

        static void UpdateReleaseCatchButtonVisibility(Rocket activePlayerRocket)
        {
            if (releaseCatchButton == null || (Transform)releaseCatchButton == null)
                return;

            bool show = TryFindVisibleClampedInstance(activePlayerRocket, out _);
            GameObject go = ((Transform)releaseCatchButton).gameObject;
            if (go != null && go.activeSelf != show)
                go.SetActive(show);
        }

        static void OnReleaseCatchClicked()
        {
            try
            {
                Rocket activePlayer = FlightComputer.GetActivePlayerRocket();
                if (TryFindVisibleClampedInstance(activePlayer, out MechazillaCatchClamp clamp) && clamp != null)
                {
                    clamp.ReleaseClamp();
                    MsgDrawer.main?.Log(Localization.T(
                        "Mechazilla: Jepitan dilepas!",
                        "Mechazilla: Catch clamp released!"));
                    RefreshDisplay();
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FlightMonitorUI_OnReleaseCatchClicked", "FlightMonitorUI.OnReleaseCatchClicked error", ex);
            }
        }

        static void OnStopClicked()
        {
            try
            {
                if (FlightComputerManager.Instance != null)
                {
                    Rocket activePlayer = FlightComputer.GetActivePlayerRocket();
                    FlightComputer resolved = FlightComputerManager.GetComputerForRocket(activePlayer);
                    if (resolved != boundComputer)
                    {
                        boundComputer = resolved;
                        ResetDisplayCache();
                        if (boundComputer != null)
                            boundComputer.UpdateLiveTelemetry();
                    }
                }

                if (boundComputer != null)
                {
                    boundComputer.AbortProgram();
                    RefreshDisplay();
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FlightMonitorUI_OnStopClicked", "FlightMonitorUI.OnStopClicked error", ex);
            }
        }

        public static void RefreshDisplay()
        {
            try
            {
                Rocket activePlayerRocket = FlightComputer.GetActivePlayerRocket();
                if (FlightComputerManager.Instance != null)
                {
                    FlightComputer resolved = FlightComputerManager.GetComputerForRocket(activePlayerRocket);
                    if (resolved != boundComputer)
                    {
                        boundComputer = resolved;
                        ResetDisplayCache();
                        if (boundComputer != null)
                            boundComputer.UpdateLiveTelemetry();
                    }
                }

                bool miniVisible = miniHolder != null && miniHolder.activeSelf;
                bool fullVisible = fullHolder != null && fullHolder.activeSelf;
                if (!miniVisible && !fullVisible) return;

                UpdateFtsButtonState(activePlayerRocket);
                UpdateWaypointBarDisplay();

                FlightComputerManager.GetComputerCounts(out int activeCount, out int armedCount);
                string countSummary = armedCount > 0
                    ? $"{activeCount} Linked ({armedCount} Armed)"
                    : $"{activeCount} Linked";

                if (boundComputer == null)
                {
                    string standbyRunning = Localization.T("Siaga", "Standby");

                    if (miniVisible && miniRunningLabel != null && (Transform)miniRunningLabel != null)
                    {
                        if (miniRunningIcon != null && (!lastMiniRunningIconId.HasValue || lastMiniRunningIconId.Value != ModIconId.Monitor || miniRunningIcon.color != NativeIconStandby))
                        {
                            lastMiniRunningIconId = ModIconId.Monitor;
                            ModIconLibrary.SetIcon(miniRunningIcon, ModIconId.Monitor, NativeIconStandby);
                        }
                        if (!string.Equals(standbyRunning, lastMiniRunning, StringComparison.Ordinal))
                        {
                            lastMiniRunning = standbyRunning;
                            miniRunningLabel.Text = standbyRunning;
                        }
                    }

                    if (!fullVisible) return;

                    if (!lastStatusState.HasValue || lastStatusState.Value != FlightComputer.MonitorStatusState.Standby)
                    {
                        lastStatusState = FlightComputer.MonitorStatusState.Standby;
                        if (statusBadgeLabel != null)
                            statusBadgeLabel.Color = NativeTextSoft;
                    }
                    if (statusBadgeIcon != null && (!lastStatusBadgeIconId.HasValue || lastStatusBadgeIconId.Value != ModIconId.Monitor || statusBadgeIcon.color != NativeIconStandby))
                    {
                        lastStatusBadgeIconId = ModIconId.Monitor;
                        ModIconLibrary.SetIcon(statusBadgeIcon, ModIconId.Monitor, NativeIconStandby);
                    }
                    if (phaseHeaderIcon != null && (!lastPhaseHeaderIconId.HasValue || lastPhaseHeaderIconId.Value != ModIconId.Monitor))
                    {
                        lastPhaseHeaderIconId = ModIconId.Monitor;
                        ModIconLibrary.SetIcon(phaseHeaderIcon, ModIconId.Monitor, NativeTextSecondary);
                    }

                    if (statusBadgeLabel != null)
                    {
                        string badge = activeCount > 0 ? $"Standby ({activeCount})" : "Standby";
                        if (!string.Equals(badge, lastHeaderStatus, StringComparison.Ordinal))
                        {
                            lastHeaderStatus = badge;
                            statusBadgeLabel.Text = badge;
                        }
                    }

                    if (telemetryLabel != null && (Transform)telemetryLabel != null)
                    {
                        string telem;
                        if (activePlayerRocket != null)
                        {
                            SfsReflectionHelper.ComputeOrbitalTelemetry(activePlayerRocket, out double alt, out double ap, out double pe, out _);
                            float totalFuel = FlightComputer.GetRocketFuelPercentStatic(activePlayerRocket, false);
                            float stageFuel = FlightComputer.GetRocketFuelPercentStatic(activePlayerRocket, true);
                            string tfStr = totalFuel.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                            string sfStr = stageFuel.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                            telem = $"Alt {SfsReflectionHelper.FormatMeters(alt)}   Ap {SfsReflectionHelper.FormatMeters(ap)}   Pe {SfsReflectionHelper.FormatMeters(pe)}\n" +
                                    $"Fuel {tfStr}%   Stage {sfStr}%";
                        }
                        else
                        {
                            telem = "Alt --   Ap --   Pe --\nFuel --   Stage --";
                        }

                        if (!string.Equals(telem, lastTelemetry, StringComparison.Ordinal))
                        {
                            lastTelemetry = telem;
                            telemetryLabel.Text = telem;
                        }
                    }

                    if (phaseLabel != null && (Transform)phaseLabel != null)
                    {
                        string phaseText = activeCount > 0
                            ? $"{Localization.T("Aktif", "Active")}  ·  {countSummary}"
                            : Localization.T("Aktif", "Active");
                        if (!string.Equals(phaseText, lastPhase, StringComparison.Ordinal))
                        {
                            lastPhase = phaseText;
                            phaseLabel.Text = phaseText;
                        }
                    }

                    if (runningNowIcon != null && (!lastRunningNowIconId.HasValue || lastRunningNowIconId.Value != ModIconId.Monitor || runningNowIcon.color != NativeIconStandby))
                    {
                        lastRunningNowIconId = ModIconId.Monitor;
                        ModIconLibrary.SetIcon(runningNowIcon, ModIconId.Monitor, NativeIconStandby);
                        ModIconLibrary.SetLabelIconVisible(runningNowLabel, runningNowIcon, true, 27f);
                    }

                    if (runningNowLabel != null && (Transform)runningNowLabel != null)
                    {
                        if (!string.Equals(standbyRunning, lastRunningNow, StringComparison.Ordinal))
                        {
                            lastRunningNow = standbyRunning;
                            runningNowLabel.Text = ModIconLibrary.FormatRichTextIcons(standbyRunning, runningNowLabel);
                        }
                    }

                    if (runningDetailLabel != null && (Transform)runningDetailLabel != null)
                    {
                        string detail = activeCount > 0
                            ? Localization.T(
                                $"{activeCount} program roket lain aktif di background",
                                $"{activeCount} background program(s) active")
                            : "";
                        if (!string.Equals(detail, lastRunningDetail, StringComparison.Ordinal))
                        {
                            lastRunningDetail = detail;
                            runningDetailLabel.Text = ModIconLibrary.FormatRichTextIcons(detail, runningDetailLabel);
                        }
                    }

                    for (int i = 0; i < upcomingLabels.Length; i++)
                    {
                        if (upcomingLabels[i] == null || (Transform)upcomingLabels[i] == null) continue;
                        if (lastUpcomingIconVisible[i])
                        {
                            lastUpcomingIconVisible[i] = false;
                            ModIconLibrary.SetLabelIconVisible(upcomingLabels[i], upcomingIcons[i], false, 23f);
                        }
                        string nextText = i == 0
                            ? Localization.T("Kosong", "None")
                            : "";
                        Color nextColor = i == 0 ? NativeTextSecondary : NativeTextPrimary;

                        if (!string.Equals(nextText, lastUpcoming[i], StringComparison.Ordinal))
                        {
                            lastUpcoming[i] = nextText;
                            upcomingLabels[i].Color = nextColor;
                            upcomingLabels[i].Text = nextText;
                        }
                    }

                    UpdateReleaseCatchButtonVisibility(activePlayerRocket);
                    return;
                }

                ModIconId activeIconId = GetStatusIconId(boundComputer);
                ModIconId runningCmdIconId = boundComputer.StatusState == FlightComputer.MonitorStatusState.Running
                    ? (boundComputer.CurrentRunningIconId ?? ModIconLibrary.InferCategoryIconFromText(boundComputer.CurrentRunningText))
                    : activeIconId;
                Color badgeTextColorNow = boundComputer.StatusState == FlightComputer.MonitorStatusState.Aborted
                    ? NativeTextSecondary
                    : NativeTextPrimary;

                if (miniVisible && miniRunningLabel != null && (Transform)miniRunningLabel != null)
                {
                    if (miniRunningIcon != null && (!lastMiniRunningIconId.HasValue || lastMiniRunningIconId.Value != runningCmdIconId || miniRunningIcon.color != NativeIconStandby))
                    {
                        lastMiniRunningIconId = runningCmdIconId;
                        ModIconLibrary.SetIcon(miniRunningIcon, runningCmdIconId, NativeIconStandby);
                    }
                    string prefix = (activeCount > 1 && !string.IsNullOrEmpty(boundComputer.LinkedProgramName))
                        ? $"{boundComputer.LinkedProgramName} · "
                        : "";
                    string runningClean = prefix + CleanMonitorRunningText(boundComputer.CurrentRunningText);
                    if (!string.Equals(runningClean, lastMiniRunning, StringComparison.Ordinal))
                    {
                        lastMiniRunning = runningClean;
                        miniRunningLabel.Text = ModIconLibrary.FormatRichTextIcons(runningClean, miniRunningLabel);
                    }
                }

                if (!fullVisible) return;

                if (!lastStatusState.HasValue || lastStatusState.Value != boundComputer.StatusState)
                {
                    lastStatusState = boundComputer.StatusState;

                    if (statusBadgeLabel != null)
                        statusBadgeLabel.Color = badgeTextColorNow;
                }
                if (statusBadgeIcon != null && (!lastStatusBadgeIconId.HasValue || lastStatusBadgeIconId.Value != activeIconId || statusBadgeIcon.color != badgeTextColorNow))
                {
                    lastStatusBadgeIconId = activeIconId;
                    ModIconLibrary.SetIcon(statusBadgeIcon, activeIconId, badgeTextColorNow);
                }
                if (phaseHeaderIcon != null && (!lastPhaseHeaderIconId.HasValue || lastPhaseHeaderIconId.Value != activeIconId || phaseHeaderIcon.color != NativeTextSecondary))
                {
                    lastPhaseHeaderIconId = activeIconId;
                    ModIconLibrary.SetIcon(phaseHeaderIcon, activeIconId, NativeTextSecondary);
                }

                if (statusBadgeLabel != null)
                {
                    string badge = FormatMonitorBadge(boundComputer.StatusBadge);
                    if (!string.Equals(badge, lastHeaderStatus, StringComparison.Ordinal))
                    {
                        lastHeaderStatus = badge;
                        statusBadgeLabel.Text = badge;
                    }
                }

                if (telemetryLabel != null && (Transform)telemetryLabel != null)
                {
                    string telem = boundComputer.TelemetrySummary ?? "";
                    if (!string.Equals(telem, lastTelemetry, StringComparison.Ordinal))
                    {
                        lastTelemetry = telem;
                        telemetryLabel.Text = telem;
                    }
                }

                if (phaseLabel != null && (Transform)phaseLabel != null)
                {
                    string phase = boundComputer.CurrentPhaseName ?? "";
                    string progTag = !string.IsNullOrEmpty(boundComputer.LinkedProgramName)
                        ? $"{boundComputer.LinkedProgramName}"
                        : "";
                    string sub = (!string.IsNullOrEmpty(progTag) && !string.IsNullOrEmpty(phase))
                        ? $"{progTag} · {phase}"
                        : (progTag + phase);
                    string linkedSuffix = activeCount > 1 ? $" ({countSummary})" : "";
                    string activeTitle = Localization.T("Aktif", "Active");
                    string formattedPhase = string.IsNullOrEmpty(sub)
                        ? activeTitle + linkedSuffix
                        : $"{activeTitle}  ·  {sub}{linkedSuffix}";
                    if (!string.Equals(formattedPhase, lastPhase, StringComparison.Ordinal))
                    {
                        lastPhase = formattedPhase;
                        phaseLabel.Text = formattedPhase;
                    }
                }

                if (runningNowIcon != null && (!lastRunningNowIconId.HasValue || lastRunningNowIconId.Value != runningCmdIconId || runningNowIcon.color != NativeTextPrimary))
                {
                    lastRunningNowIconId = runningCmdIconId;
                    ModIconLibrary.SetIcon(runningNowIcon, runningCmdIconId, NativeTextPrimary);
                    ModIconLibrary.SetLabelIconVisible(runningNowLabel, runningNowIcon, true, 27f);
                }

                if (runningNowLabel != null && (Transform)runningNowLabel != null)
                {
                    string runningClean = CleanMonitorRunningText(boundComputer.CurrentRunningText);
                    if (!string.Equals(runningClean, lastRunningNow, StringComparison.Ordinal))
                    {
                        lastRunningNow = runningClean;
                        runningNowLabel.Text = ModIconLibrary.FormatRichTextIcons(runningClean, runningNowLabel);
                    }
                }

                if (runningDetailLabel != null && (Transform)runningDetailLabel != null)
                {
                    string detail = boundComputer.CurrentDetailText ?? "";
                    if (!string.Equals(detail, lastRunningDetail, StringComparison.Ordinal))
                    {
                        lastRunningDetail = detail;
                        runningDetailLabel.Text = ModIconLibrary.FormatRichTextIcons(detail, runningDetailLabel);
                    }
                }

                List<string> queue = boundComputer.UpcomingQueue;
                List<ModIconId> queueIcons = boundComputer.UpcomingQueueIcons;
                int qCount = queue != null ? queue.Count : 0;
                for (int i = 0; i < upcomingLabels.Length; i++)
                {
                    if (upcomingLabels[i] == null || (Transform)upcomingLabels[i] == null) continue;
                    string nextText;
                    Color nextColor;
                    if (i < qCount)
                    {
                        nextColor = NativeTextPrimary;
                        nextText = $"{i + 1}. {queue[i]}";
                        ModIconId itemIcon = (queueIcons != null && i < queueIcons.Count)
                            ? queueIcons[i]
                            : ModIconLibrary.InferCategoryIconFromText(queue[i]);
                        if (!lastUpcomingIconVisible[i] || !lastUpcomingIconIds[i].HasValue || lastUpcomingIconIds[i].Value != itemIcon || (upcomingIcons[i] != null && upcomingIcons[i].color != nextColor))
                        {
                            lastUpcomingIconVisible[i] = true;
                            lastUpcomingIconIds[i] = itemIcon;
                            ModIconLibrary.SetIcon(upcomingIcons[i], itemIcon, nextColor);
                            ModIconLibrary.SetLabelIconVisible(upcomingLabels[i], upcomingIcons[i], true, 23f);
                        }
                    }
                    else if (i == 0)
                    {
                        nextColor = NativeTextSecondary;
                        nextText = Localization.T("Kosong", "None");
                        if (lastUpcomingIconVisible[i])
                        {
                            lastUpcomingIconVisible[i] = false;
                            ModIconLibrary.SetLabelIconVisible(upcomingLabels[i], upcomingIcons[i], false, 23f);
                        }
                    }
                    else
                    {
                        nextColor = NativeTextPrimary;
                        nextText = "";
                        if (lastUpcomingIconVisible[i])
                        {
                            lastUpcomingIconVisible[i] = false;
                            ModIconLibrary.SetLabelIconVisible(upcomingLabels[i], upcomingIcons[i], false, 23f);
                        }
                    }

                    if (!string.Equals(nextText, lastUpcoming[i], StringComparison.Ordinal))
                    {
                        lastUpcoming[i] = nextText;
                        upcomingLabels[i].Color = nextColor;
                        upcomingLabels[i].Text = i < qCount
                            ? ModIconLibrary.FormatRichTextIcons(nextText, upcomingLabels[i])
                            : nextText;
                    }
                }

                UpdateReleaseCatchButtonVisibility(activePlayerRocket);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FlightMonitorUI_RefreshDisplay", "FlightMonitorUI.RefreshDisplay error", ex);
            }
        }
    }

    public partial class FlightComputer : MonoBehaviour
    {
        public enum MonitorStatusState
        {
            Standby,
            Armed,
            Running,
            Hold,
            Completed,
            Aborted
        }
        enum SteeringMode
        {
            Manual,
            FixedPitch,
            SmoothPitchAlt,
            Prograde,
            Retrograde
        }

        public static class AutoLandTuning
        {
            public const double NominalBurnThrottle = 0.76;
            public const double LowTwrMaxNominalThrottle = 0.86;
            public const double BurnIgnitionSafetyMargin = 1.12;
            public const double IgnitionAltitudeBufferMeters = 18.0;
            public const double IgnitionResponseSeconds = 0.45;
            public const double MaxHoverslamDecelG = 2.5;
            public const float DefaultTouchdownSpeed = 2.0f;
            public const float MinTouchdownSpeed = 1.0f;
            public const float MaxTouchdownSpeed = 3.0f;
            public const double FlareAltitudeMeters = 4.0;
            public const double TerminalPhaseAltitude = 15.0;
            public const double StrictVerticalAltitude = 15.0;
            public const double ZemTransitionMinAltitude = 40.0;
            public const double ZemHighAltThreshold = 150.0;
            public const double ZemMaxRangeMeters = 2500.0;
            public const float ZemLowAltTiltDeg = 10.0f;
            public const float TransitionHighTiltDeg = 8.0f;
            public const float TransitionLowTiltDeg = 1.5f;
            public const double BoostbackMinSafeAltitude = 1200.0;
            public const float BoostbackMinFuelReservePct = 4.5f;
            public const float BoostbackMaxFuelReservePct = 10.0f;
            public const int MaxMidCourseCorrections = 2;
            public const double MidCourseTriggerErrorMeters = 280.0;
            public const float PostBoostbackSettleSec = 6.0f;
            public const float BoostbackAlignToleranceDeg = 15.0f;
            public const double BoostbackDvRampSpeed = 35.0;
            public const double BoostbackStopDv = 2.0;
            public const double BoostbackStopErrorMeters = 15.0;
            public const float BoostbackEmergencyEntrySpeed = 340.0f;
            public const float BoostbackEmergencyEntryVv = -35.0f;
            public const double EntryPreAlignAtmoBufferMeters = 8000.0;
            public const double EntryMinDescentSpeed = 8.0;
            public const double EntryExitAscentVv = -2.0;
            public const double EntryMinAtmoDensity = 1e-6;
            public const float EntryAeroTempStartC = 280.0f;
            public const float EntryAeroTempStopC = 160.0f;
            public const float EntryLookaheadTempStartC = 300.0f;
            public const float EntryLookaheadTempStopC = 175.0f;
            public const float EntryPartTempTriggerC = 200.0f;
            public const float EntryPartTempStopC = 140.0f;
            public const float EntryPartHeatRatioTrigger = 0.38f;
            public const float EntryPartHeatRatioStop = 0.24f;
            public const float EntryPureRetroTempC = 260.0f;
            public const double EntryMinStartSpeed = 340.0;
            public const double EntryMinDynPressureStart = 4.0;
            public const double EntryExitSpeedHysteresis = 55.0;
            public const float EntryBurnMinDurationSec = 1.8f;
            public const float EntryBurnCooldownSec = 7.0f;
            public const int MaxEntryBurnReignitions = 2;
            public const float EntryBurnLogDebounceSec = 3.0f;
            public const float EntryBurnMaxPitchTrimDeg = 9.0f;
            public const double EntryBurnTrimGainDegPerMeter = 0.025;
            public const float EntryBurnAlignToleranceDeg = 12.0f;
            public const float AeroTrimMaxDeg = 16.0f;
            public const double GlideErrKp = 0.032;
            public const double GlideErrKd = 0.14;
            public const float HoverslamMaxTiltDeg = 25.0f;
            public const float MaxHorizontalTiltDeg = 25.0f;
            public const double LegDeployTimeToImpact = 4.5;
            public const double LegDeployMinAlt = 120.0;
            public const double LegDeployMaxAlt = 220.0;
            public const double LegDeployExtensionMarginMeters = 2.8;
            public const double ThrottleKp = 0.95;
            public const double ThrottleKd = 0.06;
            public const float ThrottleSlewPerSec = 5.5f;
            public const double HorizVelKp = 1.05;
            public const double HorizVelKd = 0.24;
            public const float PitchSlewDegPerSec = 45.0f;
            public const double TouchdownAglThreshold = 0.6;
            public const double TouchdownMaxVertSpeed = 3.2;
            public const float TouchdownSettleMaxSeconds = 1.0f;
            public const double TipOverCutoffAltitude = 3.5;
            public const float TipOverCutoffTiltDeg = 60.0f;
            public const double LowTwrWarningThreshold = 1.20;
            public const double LandingFuelReserveSafetyFactor = 1.30;
            public const double ReferenceTwr = 2.2;
            public const double ReferenceRocketHeight = 18.0;
            public const double ReferenceAspectRatio = 3.5;
            public const double DragScaleMin = 0.35;
            public const double DragScaleMax = 1.45;
            public const double BellyflopDragScaleMin = 0.55;
            public const double BellyflopDragScaleMax = 1.85;
            public const double DragCalibMinModelAccel = 0.60;
            public const double DragCalibFilterTauSec = 2.8;
            public const float DragCalibMaxAoADeg = 6.0f;
            public const float DragCalibMaxAngVelDegSec = 5.0f;
            public const float MinTipOverCutoffTiltDeg = 38.0f;
            public const float MaxTipOverCutoffTiltDeg = 68.0f;
            public const double LegHighSpeedAtmoHoldMs = 180.0;
            public const float BellyflopEmergencyHeatRatio = 0.78f;
            public const float BellyflopEmergencyHeatRatioStop = 0.62f;
            public const float BellyflopEmergencyPartTempC = 650.0f;
            public const float BellyflopGlideMaxTrimDeg = 28.0f;
            public const double BellyflopGlideErrKp = 0.0085;
            public const double BellyflopGlideErrKd = 0.045;
            public const float BellyflopCalibMaxOffBroadsideDeg = 20.0f;
            public const double BellyflopMinFlipTimeSec = 3.0;
            public const double BellyflopMaxFlipTimeSec = 9.0;
            public const double BellyflopFlipNominalThrottle = 0.75;
            public const double BellyflopFlipAltitudeMargin = 35.0;
            public const float BellyflopFlipGimbalAssistThrottle = 0.25f;
            public const float BellyflopFlipHandoverTiltDeg = 15.0f;
            public const float BellyflopFlipMaxRetroTiltDeg = 10.0f;
        }

        enum LandingPhase
        {
            BoostbackBurn = 0,
            Coast = 1,
            EntryBurn = 2,
            Glide = 3,
            BellyflopGlide = 4,
            BellyflopFlip = 5,
            LandingBurn = 6,
            TerminalAlignment = 7,
            TouchdownSettle = 8,
            OrbitalDeorbit = 9,
            BellyflopCoast = 10
        }

        SteeringMode currentSteering = SteeringMode.Manual;
        float targetFixedPitch = 0f;

        float smoothStartAlt = 0f;
        float smoothEndAlt = 25000f;
        float smoothStartPitch = 0f;
        float smoothEndPitch = 75f;

        double launchpadAngleRad = Math.PI * 0.5;
        double launchpadSurfaceHeight = 0.0;
        string launchPlanetName = "";
        bool launchpadCaptured = false;

        Dictionary<FlightCommand, List<Component>> resolvedPartTargets = new Dictionary<FlightCommand, List<Component>>();
        Coroutine programRoutine;

        bool rcsThrustActive = false;
        Vector2 rcsLocalDir = Vector2.zero;
        float rcsCalibratedAngleOffsetDeg = 0f;
        bool rcsAttitudeHoldActive = false;
        float rcsHoldPitchDeg = 0f;
        bool autoLandBurnActive = false;
        bool autoLandHighAuthSteering = false;
        float currentTurnOutput = 0f;

        static readonly SFS.MsgNone silentRcsLogger = new SFS.MsgNone();
        Rocket cachedRcsCheckRocket;
        int cachedRcsPartCount = -1;
        SFS.Parts.Modules.RcsModule[] cachedRcsModules;
        float nextRcsCheckTime = 0f;
        bool cachedHasUsableRcs = false;

        Rocket cachedLandRocket;
        int cachedLandPartCount = -1;
        SFS.Parts.Modules.EngineModule[] cachedEngines;
        SFS.Parts.Modules.BoosterModule[] cachedBoosters;
        UnityEngine.Collider2D[] cachedColliders;
        SFS.World.Drag.HeatModuleBase[] cachedHeatModules;
        SFS.Parts.Modules.ParachuteModule[] cachedParachutes;
        readonly List<SFS.Parts.Part> cachedLegParts = new List<SFS.Parts.Part>();
        readonly List<SFS.Parts.Modules.MoveModule> cachedLegModules = new List<SFS.Parts.Modules.MoveModule>();
        readonly List<double> cachedLegModuleMargins = new List<double>();
        double cachedMaxLegExtensionMargin = AutoLandTuning.LegDeployExtensionMarginMeters;
        double cachedLegAnimDurationSec = 3.0;
        double cachedRocketHeight = 18.0;
        double cachedBaseWidth = 4.0;
        double cachedAspectRatio = 3.5;
        double cachedBaseTorque = 0.0;
        double cachedRcsTorquePotential = 0.0;
        double cachedTailDragArea = 2.2;
        double cachedBellyDragArea = 6.0;
        int cachedHeatShieldSide = 0;
        bool cachedLegsFullyDeployedForDrag = false;
        readonly List<Vector2> tempPolyPoints = new List<Vector2>(32);
        readonly List<SFS.Parts.Modules.ResourceModule> tempDirectResourceModules = new List<SFS.Parts.Modules.ResourceModule>(16);
        readonly HashSet<SFS.Parts.Modules.ResourceModule> tempSeenResourceModules = new HashSet<SFS.Parts.Modules.ResourceModule>();
        static readonly PropertyInfo rocketOnSurfaceProp = AccessTools.Property(typeof(Rocket), "IsOnSurface");
        static readonly Func<Rocket, bool> rocketIsOnSurfaceFn = CreateIsOnSurfaceDelegate();
        static int flameTriggerLayerIndex = int.MinValue;
        static int flameHeatLegacyIndex = int.MinValue;

        static Func<Rocket, bool> CreateIsOnSurfaceDelegate()
        {
            try
            {
                MethodInfo getter = rocketOnSurfaceProp?.GetGetMethod(true);
                if (getter != null)
                    return (Func<Rocket, bool>)Delegate.CreateDelegate(typeof(Func<Rocket, bool>), getter);
            }
            catch { }
            return null;
        }
        static readonly MethodInfo stagingDrawerUseStageMethod = AccessTools.Method(typeof(StagingDrawer), "UseStage", new[] { typeof(Stage) });
        static readonly MethodInfo stagingDrawerUseFirstMethod = AccessTools.Method(typeof(StagingDrawer), "UseFirstStage");
        static readonly MethodInfo stageDirectUseMethod = AccessTools.Method(typeof(Stage), "UseStage", new[] { typeof(Rocket) });

        bool autoLandActive = false;
        bool landCompleted = false;
        bool landIsCatchMode = false;
        bool landCatchIsStarship = false;
        bool landCatchUseTowerLink = true;
        double landCatchHeightParam = 35.0;
        double landCatchOffsetX = 0.0;
        float landCatchDescentSpeed = 1.0f;
        float landCatchCaptureStableTimer = 0f;
        bool landCatchSignalSent = false;
        Rocket landCatchLinkedTowerRocket = null;
        double landCatchBaseAngleRad = Math.PI * 0.5;
        double landCatchBaseTerrainHeight = 0.0;
        bool isRunningMechazillaTowerLink = false;
        LandingPhase landPhase = LandingPhase.Coast;
        bool landPhaseInitialized = false;
        AutoLandMode landRequestedMode = AutoLandMode.Normal;
        AutoLandMode landEffectiveMode = AutoLandMode.Normal;
        bool landVacuumFallbackLogged = false;
        int landBellySign = 1;
        bool landBellySignLocked = false;
        string landResolvedName = "Surface";
        double landTargetAngleRad = Math.PI * 0.5;
        double landTargetTerrainHeight = 0.0;
        float landTouchdownSpeed = AutoLandTuning.DefaultTouchdownSpeed;
        double landBoostbackInitialSign = 1.0;
        bool landBoostbackStarted = false;
        double landBoostbackSolvedVh = 0.0;
        bool landBoostbackHasSolvedVh = false;
        float landPrevMaxPartTemp = 0f;
        float landFilteredPartTempRate = 0f;
        bool landPartTempSeeded = false;
        float landSettleTimer = 0f;
        bool landBurnPitchInit = false;
        bool landLegsDeployed = false;
        bool landHasLegs = false;
        bool landWarnedLowTwr = false;
        bool landWarnedNoThrust = false;
        float landSmoothedThrottle = 0f;
        double landPrevVertVelErr = 0.0;
        double landFilteredVertErrDot = 0.0;
        bool landVertDerivSeeded = false;
        double landPrevVh = 0.0;
        double landFilteredVhDot = 0.0;
        bool landDerivInitialized = false;
        double landPrevPredErr = 0.0;
        double landFilteredPredErrDot = 0.0;
        bool landPredErrDerivSeeded = false;
        bool landHasPassedApoapsis = false;
        float landEntryBurnElapsed = 0f;
        float landEntryBurnCooldownTimer = 0f;
        int landEntryBurnCount = 0;
        bool landThermalGuardLatched = false;
        float landThermalGuardCooldownTimer = 0f;
        bool landBurnEngineLatched = true;
        int landMccCount = 0;
        float landPostBoostbackTimer = 0f;
        float landLastEntryLogTime = -999f;
        double landDragScaleFactor = 1.0;
        Double2 landPrevVelD = Double2.zero;
        bool landPrevVelSeeded = false;
        float landUnpoweredAtmoTimer = 0f;
        float landObservedTurnRateDeg = 14.0f;
        float landObservedAngAccelDeg = 16.0f;
        float landPrevAngVel = 0f;
        bool landAngVelSeeded = false;
        int landPrevActiveEngineCount = -1;
        double landPrevActiveThrust = 0.0;

        public static FlightComputer ActiveInstance { get; private set; }

        public bool IsProbeLinked { get; private set; }
        public SFS.Parts.Part BoundProbePart { get; private set; }
        public string LinkedProgramName { get; private set; } = "";
        public ProbeStartTrigger StartTrigger { get; private set; } = ProbeStartTrigger.OnLaunch;
        public bool IsArmedWaiting { get; private set; }
        public bool HasFinishedProgram { get; private set; }
        public bool IsRunning { get; private set; }
        public bool IsPrimaryComputer { get; private set; }
        public bool IsAutoLandCompleted => landCompleted;
        public bool IsAutoLandActive => autoLandActive && !landCompleted;
        public bool IsCatchModeActive => autoLandActive && landIsCatchMode && !landCompleted;
        public bool IsMechazillaTowerActive => isRunningMechazillaTowerLink;
        public Rocket LinkedCatchTowerRocket => landCatchLinkedTowerRocket;
        public string AutoLandPhaseShortName => autoLandActive ? landPhase.ToString() : (IsArmedWaiting ? "ARMED" : (HasFinishedProgram ? "DONE" : (CurrentPhaseName ?? "-")));
        public double LastPadErrorMeters => landLastPadErrMeters;
        internal bool RemoteTouchdownCompleted => remoteTouchdownLocked;

        FlightComputer primaryComputer;
        SFS.Parts.Part masterProbePart;
        List<CommandGroup> instanceProgramGroups = new List<CommandGroup>();
        Rocket boundRocket;
        Rocket initialRootRocket;
        int initialPartCount;
        List<SFS.Parts.Part> siblingLinkedProbes = new List<SFS.Parts.Part>();
        readonly HashSet<SFS.Parts.Part> siblingsAwaitingInitialDock = new HashSet<SFS.Parts.Part>();
        bool awaitingInitialStackDock = false;
        float probeLinkInitUnscaledTime = -999f;
        bool isManagedInitialized = false;
        bool hadInitialBoundProbe = false;
        bool hasSeparatedFromInitialStack = false;
        int separationEventCounter = 0;
        int lastConsumedSeparationCounter = 0;
        int lastSeparationEventFrame = -1;
        float lastFairingSplitTime = -999f;
        bool remoteTouchdownLocked = false;
        bool isWaitingForAttitudeAlign = false;
        bool isExecutingOrbitBurn = false;
        bool isExecutingInterplanetary = false;
        bool isSmoothThrottling = false;
        bool isPassiveOrbitWaiting = false;
        bool wasUnloadedBackgroundRails = false;

        int programRunGeneration = 0;
        double lastObservedWorldTime = double.NaN;
        Rocket lastObservedPlayerRocket;
        bool hasCompletedInitialLaunchObservation = false;
        int lastRevertHandledFrame = -1;

        bool wasInTimewarp = false;
        bool landCoastWarpDropped = false;
        bool landGlideAoARecovery = false;
        bool landAutoEnabledRcs = false;
        bool landDeorbitBurnActive = false;
        bool landPassiveOrbitLocked = false;
        double landPassiveOrbitEnergy = 0.0;
        double landPassiveOrbitAngMom = 0.0;
        double landLastWatchPe = double.NaN;
        float landLastWatchLogTime = -999f;
        bool landBellyDeorbitDone = false;
        bool landAbortedByFailure = false;
        bool landBallisticCacheValid = false;
        float landLastBallisticTime = -999f;
        LandingPhase landLastBallisticPhase = LandingPhase.Coast;
        bool landCachedImpactHits = true;
        double landCachedImpactAngleRad = 0.0;
        double landCachedImpactTravelArcRad = 0.0;
        double landCachedPredErr = 0.0;
        double landCachedTimeToImpact = 30.0;
        double landCachedLowestOffset = 3.0;
        float landLastLowestOffsetTime = -999f;
        float landLastPredGameTime = -999f;
        bool landBbSolveCacheValid = false;
        double landCachedBbDvH = 0.0;
        double landCachedBbDvV = 0.0;
        float landLastBbSolveTime = -999f;
        double landCachedBurnTriggerAlt = 0.0;
        float landLastBurnTriggerTime = -999f;
        bool landLoggedMid5km = false;
        bool landLoggedMid1km = false;
        double landLastPadErrMeters = 0.0;

        public MonitorStatusState StatusState = MonitorStatusState.Standby;
        public string StatusBadge = "STANDBY";
        public string TelemetrySummary = "";
        public string CurrentPhaseName = "-";
        public string CurrentRunningText = "-";
        public string CurrentDetailText = "";
        public List<string> UpcomingQueue = new List<string>();
        public ModIconId? CurrentRunningIconId = null;
        public List<ModIconId> UpcomingQueueIcons = new List<ModIconId>();

        float uiRefreshTimer = 0f;
        float nextDetailTextTime = 0f;

        bool CanUpdateDetailText(bool force = false)
        {
            if (force || Time.unscaledTime >= nextDetailTextTime)
            {
                nextDetailTextTime = Time.unscaledTime + 0.12f;
                return true;
            }
            return false;
        }

        static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static bool IsFinite(Vector2 v) => IsFinite(v.x) && IsFinite(v.y);
        static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);
        static string NormalizePartName(string raw) => string.IsNullOrEmpty(raw) ? "" : raw.Replace("(Clone)", "").Trim();

        public static Rocket GetActivePlayerRocket()
        {
            try
            {
                if (PlayerController.main == null || object.ReferenceEquals(PlayerController.main.player, null))
                    return null;
                return PlayerController.main.player.Value as Rocket;
            }
            catch
            {
                return null;
            }
        }

        public static bool IsPlayerFocusedRocket(Rocket r)
        {
            return r != null && r == GetActivePlayerRocket();
        }

        internal bool IsRemoteBeyondTerrainCollider(Rocket rocket, double minDistanceMeters = 2500.0)
        {
            if (rocket == null || IsPlayerFocusedRocket(rocket)) return false;
            if (WorldView.main == null) return false;
            Location viewLoc = WorldView.main.ViewLocation;
            Location rLoc = rocket.location != null ? rocket.location.Value : default;
            if (rLoc.planet != null && viewLoc.planet != null && rLoc.planet != viewLoc.planet)
                return true;
            Double2 rPos = (rocket.physics != null && rocket.physics.PhysicsMode && rocket.rb2d != null)
                ? WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass)
                : rLoc.position;
            return (rPos - viewLoc.position).sqrMagnitude > minDistanceMeters * minDistanceMeters;
        }

        internal static Rocket ResolveRocketForPartStatic(SFS.Parts.Part part) => ResolveRocketForPart(part);

        static Rocket ResolveRocketForPart(SFS.Parts.Part part)
        {
            if (part == null) return null;
            try
            {
                Rocket parentRocket = part.GetComponentInParent<Rocket>(true);
                if (parentRocket != null)
                    return parentRocket;

                Rocket propRocket = part.Rocket;
                if (propRocket != null)
                    return propRocket;

                if (GameManager.main != null && GameManager.main.rockets != null)
                {
                    var rockets = GameManager.main.rockets;
                    for (int i = 0; i < rockets.Count; i++)
                    {
                        Rocket r = rockets[i];
                        if (r != null && r.partHolder != null && r.partHolder.parts != null &&
                            r.partHolder.parts.Contains(part))
                        {
                            return r;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        public Rocket GetControlledRocket()
        {
            try
            {
                if (BoundProbePart != null)
                {
                    Rocket owner = ResolveRocketForPart(BoundProbePart);
                    if (owner != null)
                    {
                        boundRocket = owner;
                        return owner;
                    }
                    return null;
                }

                if (IsProbeLinked || hadInitialBoundProbe)
                    return null;

                if (boundRocket != null)
                {
                    if (GameManager.main == null || GameManager.main.rockets == null || GameManager.main.rockets.Contains(boundRocket))
                        return boundRocket;
                    return null;
                }

                return isManagedInitialized ? null : GetActivePlayerRocket();
            }
            catch
            {
                return null;
            }
        }

        bool HasControlAuthorityForSelf(Rocket rocket)
        {
            if (rocket == null || IsArmedWaiting || !IsRunning)
                return false;
            if (FlightComputerManager.Instance != null)
                return FlightComputerManager.HasControlAuthority(this, rocket);
            return true;
        }

        public static double GetCurrentWorldTimeStatic()
        {
            return SFS.World.WorldTime.main != null ? SFS.World.WorldTime.main.worldTime : 0.0;
        }

        internal static bool IsRocketStationaryOnSurfaceStatic(Rocket rocket)
        {
            if (rocket == null) return false;
            try
            {
                bool onSurface = IsRocketOnSurface(rocket) || rocket.floating;
                if (!onSurface) return false;

                double speed;
                if (rocket.physics != null && rocket.physics.PhysicsMode && rocket.rb2d != null)
                    speed = rocket.rb2d.linearVelocity.magnitude;
                else if (rocket.location != null && !object.ReferenceEquals(rocket.location.velocity, null))
                    speed = rocket.location.velocity.Value.magnitude;
                else
                    speed = 0.0;

                return IsFinite(speed) && speed < 0.5;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsRocketRestingNearLaunchpadStatic(Rocket rocket, double maxSpeed = 1.5)
        {
            if (rocket == null) return false;
            try
            {
                bool onSurface = IsRocketOnSurface(rocket);
                if (!onSurface) return false;

                Location loc = rocket.location.Value;
                SFS.WorldBase.Planet planet = loc.planet;
                Double2 pos = loc.position;
                Double2 vel = loc.velocity;

                if (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null && rocket.rb2d != null)
                {
                    pos = WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass);
                    vel = WorldView.ToGlobalVelocity(rocket.rb2d.linearVelocity);
                }

                if (vel.magnitude >= maxSpeed)
                    return false;

                var spaceCenter = SFS.Base.planetLoader != null ? SFS.Base.planetLoader.spaceCenter : null;
                if (spaceCenter != null && planet != null && spaceCenter.Planet != null && spaceCenter.Planet == planet)
                {
                    Location padLoc = spaceCenter.LaunchPadLocation;
                    if (IsFinite(padLoc.position.x) && IsFinite(padLoc.position.y) && padLoc.position.sqrMagnitude > 1.0)
                    {
                        double padAng = Math.Atan2(padLoc.position.y, padLoc.position.x);
                        double rAng = Math.Atan2(pos.y, pos.x);
                        double pR = IsFinite(planet.Radius) ? Math.Max(1.0, planet.Radius) : 314970.0;
                        double dist = Math.Abs(SfsReflectionHelper.WrapAngleRadians(rAng - padAng)) * pR;
                        return dist <= 350.0;
                    }
                }

                double rMag = pos.magnitude;
                double surfH = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(pos.y, pos.x));
                double agl = planet != null
                    ? (rMag - Math.Max(1.0, planet.Radius) - surfH)
                    : rocket.location.Value.Height;
                return agl < 15.0;
            }
            catch
            {
                return false;
            }
        }

        void SafeMsgLog(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            try
            {
                string formatted = (FlightComputerManager.ActiveComputerCount > 1 && !string.IsNullOrEmpty(LinkedProgramName))
                    ? $"[{LinkedProgramName}] {msg}"
                    : msg;
                if (MsgDrawer.main != null)
                    MsgDrawer.main.Log(formatted);
            }
            catch { }
        }

        public void InitializeProbeLinked(
            SFS.Parts.Part matchedProbe,
            List<CommandGroup> groups,
            string programName,
            ProbeStartTrigger trigger,
            bool isPrimary,
            FlightComputer primaryComp,
            SFS.Parts.Part masterProbe,
            Rocket rootRocket,
            int partCountAtLaunch,
            List<SFS.Parts.Part> siblings)
        {
            IsProbeLinked = true;
            BoundProbePart = matchedProbe;
            hadInitialBoundProbe = matchedProbe != null;
            LinkedProgramName = programName ?? "";
            StartTrigger = trigger;
            IsPrimaryComputer = isPrimary;
            primaryComputer = primaryComp;
            masterProbePart = masterProbe;
            IsArmedWaiting = false;
            HasFinishedProgram = false;
            IsRunning = false;
            remoteTouchdownLocked = false;
            instanceProgramGroups = groups ?? new List<CommandGroup>();
            initialRootRocket = rootRocket;
            boundRocket = rootRocket;
            initialPartCount = partCountAtLaunch;
            siblingLinkedProbes = siblings ?? new List<SFS.Parts.Part>();
            siblingsAwaitingInitialDock.Clear();
            probeLinkInitUnscaledTime = Time.unscaledTime;
            awaitingInitialStackDock = false;
            if (StartTrigger == ProbeStartTrigger.OnSeparation && masterProbePart != null && rootRocket != null)
            {
                Rocket masterR = ResolveRocketForPart(masterProbePart);
                if (masterR != null && masterR != rootRocket)
                    awaitingInitialStackDock = true;
            }
            for (int i = 0; i < siblingLinkedProbes.Count; i++)
            {
                SFS.Parts.Part sib = siblingLinkedProbes[i];
                if (sib == null) continue;
                Rocket sibR = ResolveRocketForPart(sib);
                if (sibR != null && sibR != rootRocket)
                    siblingsAwaitingInitialDock.Add(sib);
            }
            hasSeparatedFromInitialStack = false;
            separationEventCounter = 0;
            lastConsumedSeparationCounter = 0;
            lastSeparationEventFrame = -1;
            lastFairingSplitTime = -999f;
            isManagedInitialized = true;

            lastObservedWorldTime = GetCurrentWorldTime();
            lastObservedPlayerRocket = rootRocket;
            if (rootRocket != null)
                hasCompletedInitialLaunchObservation = true;

            RestartProgram();
        }

        public void UpdateSiblingLinkedProbes(List<SFS.Parts.Part> siblings)
        {
            siblingLinkedProbes = siblings ?? new List<SFS.Parts.Part>();
            if (hasSeparatedFromInitialStack)
                return;

            Rocket cur = GetControlledRocket();
            if (cur == null) return;
            bool nearPad = IsRocketRestingNearLaunchpadStatic(cur, 2.5) || (Time.unscaledTime - probeLinkInitUnscaledTime) <= 4.5f;
            for (int i = 0; i < siblingLinkedProbes.Count; i++)
            {
                SFS.Parts.Part sib = siblingLinkedProbes[i];
                if (sib == null) continue;
                Rocket sibR = ResolveRocketForPart(sib);
                if (sibR == cur)
                    siblingsAwaitingInitialDock.Remove(sib);
                else if (sibR != null && nearPad)
                    siblingsAwaitingInitialDock.Add(sib);
            }
        }

        void SyncInitialDockingBaseline()
        {
            if (hasSeparatedFromInitialStack || BoundProbePart == null)
                return;

            Rocket owner = ResolveRocketForPart(BoundProbePart);
            if (owner == null)
                return;

            int ownerParts = (owner.partHolder != null && owner.partHolder.parts != null)
                ? owner.partHolder.parts.Count
                : 0;

            if (IsArmedWaiting && StartTrigger == ProbeStartTrigger.OnSeparation)
            {
                Rocket masterR = masterProbePart != null ? ResolveRocketForPart(masterProbePart) : null;
                bool dockedWithMaster = masterR != null && masterR == owner;
                bool grewViaDocking = owner != boundRocket && ownerParts > initialPartCount;
                if (owner != boundRocket && (dockedWithMaster || grewViaDocking || awaitingInitialStackDock))
                {
                    boundRocket = owner;
                    initialRootRocket = owner;
                    if (ownerParts > initialPartCount)
                        initialPartCount = ownerParts;
                    if (dockedWithMaster)
                        awaitingInitialStackDock = false;
                }
                else if (owner == boundRocket && ownerParts > initialPartCount)
                {
                    initialPartCount = ownerParts;
                }

                if (awaitingInitialStackDock && dockedWithMaster)
                    awaitingInitialStackDock = false;
            }
            else if (owner == boundRocket && ownerParts > initialPartCount)
            {
                initialPartCount = ownerParts;
            }

            if (siblingsAwaitingInitialDock.Count > 0)
            {
                List<SFS.Parts.Part> dockedNow = null;
                foreach (SFS.Parts.Part sib in siblingsAwaitingInitialDock)
                {
                    if (sib == null || ResolveRocketForPart(sib) == owner)
                    {
                        if (dockedNow == null) dockedNow = new List<SFS.Parts.Part>();
                        dockedNow.Add(sib);
                    }
                }
                if (dockedNow != null)
                {
                    for (int i = 0; i < dockedNow.Count; i++)
                        siblingsAwaitingInitialDock.Remove(dockedNow[i]);
                }
            }
        }

        public void InitializeLegacyDefault(
            Rocket rootRocket,
            SFS.Parts.Part firstProbe,
            List<CommandGroup> groups,
            string programName)
        {
            IsProbeLinked = false;
            BoundProbePart = firstProbe;
            hadInitialBoundProbe = firstProbe != null;
            LinkedProgramName = programName ?? "";
            StartTrigger = ProbeStartTrigger.OnLaunch;
            IsPrimaryComputer = true;
            primaryComputer = null;
            masterProbePart = null;
            IsArmedWaiting = false;
            HasFinishedProgram = false;
            IsRunning = false;
            remoteTouchdownLocked = false;
            instanceProgramGroups = groups ?? new List<CommandGroup>();
            initialRootRocket = rootRocket;
            boundRocket = rootRocket;
            initialPartCount = (rootRocket != null && rootRocket.partHolder != null && rootRocket.partHolder.parts != null)
                ? rootRocket.partHolder.parts.Count
                : 0;
            siblingLinkedProbes = new List<SFS.Parts.Part>();
            hasSeparatedFromInitialStack = false;
            separationEventCounter = 0;
            lastConsumedSeparationCounter = 0;
            lastSeparationEventFrame = -1;
            lastFairingSplitTime = -999f;
            isManagedInitialized = true;

            lastObservedWorldTime = GetCurrentWorldTime();
            lastObservedPlayerRocket = rootRocket;
            if (rootRocket != null)
                hasCompletedInitialLaunchObservation = true;

            RestartProgram();
        }

        public void ShutdownCleanly()
        {
            isRunningMechazillaTowerLink = false;
            MechazillaCatchCoordinator.UnregisterTower(this);
            Rocket controlled = GetControlledRocket();
            Rocket safeRocket = (!IsArmedWaiting && HasControlAuthorityForSelf(controlled)) ? controlled : null;
            ResetAllFlightState(safeRocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);
            IsRunning = false;
            HasFinishedProgram = true;
        }

        public bool NeedsRealtimePhysics()
        {
            if (IsArmedWaiting || !IsRunning) return false;
            if (StatusState != MonitorStatusState.Running && StatusState != MonitorStatusState.Hold) return false;

            Rocket rocket = GetControlledRocket();
            if (rocket == null || !HasControlAuthorityForSelf(rocket)) return false;

            if (isRunningMechazillaTowerLink)
            {
                return MechazillaCatchCoordinator.TryGetTowerState(this, out MechazillaCatchCoordinator.TowerAnchorState ts) &&
                       ts.CatchRequested;
            }

            if (autoLandActive && !landCompleted)
            {
                if (landEffectiveMode == AutoLandMode.StarshipBellyflop)
                {
                    if (landPhase == LandingPhase.BellyflopFlip ||
                        landPhase == LandingPhase.LandingBurn ||
                        landPhase == LandingPhase.TerminalAlignment ||
                        landPhase == LandingPhase.TouchdownSettle ||
                        landDeorbitAlignActive ||
                        landDeorbitBurnActive ||
                        autoLandBurnActive)
                    {
                        return true;
                    }
                }
                else
                {
                    if (landPhase == LandingPhase.BoostbackBurn ||
                        landPhase == LandingPhase.EntryBurn ||
                        landPhase == LandingPhase.LandingBurn ||
                        landPhase == LandingPhase.TerminalAlignment ||
                        landPhase == LandingPhase.TouchdownSettle ||
                        autoLandBurnActive)
                    {
                        return true;
                    }

                    if (landPhase == LandingPhase.Coast ||
                        landPhase == LandingPhase.Glide)
                    {
                        try
                        {
                            Location loc = rocket.location != null ? rocket.location.Value : default(Location);
                            Double2 pos = (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null && rocket.rb2d != null)
                                ? WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass)
                                : loc.position;
                            Double2 vel = (rocket.physics != null && rocket.physics.PhysicsMode && WorldView.main != null && rocket.rb2d != null)
                                ? WorldView.ToGlobalVelocity(rocket.rb2d.linearVelocity)
                                : loc.velocity;
                            double rMag = pos.magnitude;
                            if (rMag > 1.0)
                            {
                                double planetRadius = loc.planet != null
                                    ? Math.Max(1.0, loc.planet.Radius)
                                    : Math.Max(1.0, rMag - loc.Height);
                                double altSeaLevel = rMag - planetRadius;
                                SfsReflectionHelper.GetPlanetAtmosphereInfo(loc.planet, out _, out double atmoHeight);
                                double gAtR = loc.planet != null
                                    ? loc.planet.GetGravity(rMag)
                                    : SfsReflectionHelper.GetPlanetGravityAtRadius(null, rMag, planetRadius);
                                if (double.IsNaN(gAtR) || double.IsInfinity(gAtR) || gAtR <= 0.01) gAtR = 9.8;
                                SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, rMag, planetRadius, gAtR, out _, out double pe);
                                if (pe < atmoHeight + 5000.0 || altSeaLevel < atmoHeight + 120000.0)
                                    return true;
                            }
                        }
                        catch { }
                    }
                }
            }

            if (rcsThrustActive || isSmoothThrottling || isExecutingOrbitBurn || (isExecutingInterplanetary && !isPassiveOrbitWaiting) || isWaitingForAttitudeAlign || (isExecutingRendezvous && !IsRendezvousPassiveOrbitCoast()))
                return true;

            if (rocket.throttle != null && rocket.throttle.throttleOn.Value && rocket.throttle.throttlePercent.Value > 0.01f)
                return true;

            return false;
        }

        public bool NeedsBackgroundPhysicsKeepAliveForSelf()
        {
            if (HasFinishedProgram || RemoteTouchdownCompleted || (!IsRunning && !IsArmedWaiting))
                return false;

            Rocket r = GetControlledRocket();
            if (r == null)
                return false;

            if (IsPlayerFocusedRocket(r))
                return true;

            if (isRunningMechazillaTowerLink)
                return MechazillaCatchCoordinator.IsTowerNeededInPhysics(r);

            Location loc = r.location != null ? r.location.Value : default(Location);
            Double2 pos = (r.physics != null && r.physics.PhysicsMode && WorldView.main != null && r.rb2d != null)
                ? WorldView.ToGlobalPosition(r.rb2d.worldCenterOfMass)
                : loc.position;
            double rMag = pos.magnitude;
            if (rMag < 1.0)
                return true;

            double planetRadius = loc.planet != null
                ? Math.Max(1.0, loc.planet.Radius)
                : Math.Max(1.0, rMag - loc.Height);
            double altSeaLevel = rMag - planetRadius;

            SfsReflectionHelper.GetPlanetAtmosphereInfo(loc.planet, out bool hasAtmo, out double atmoHeight);
            double twHeight = 0.0;
            try
            {
                if (loc.planet != null && loc.planet.data != null && loc.planet.data.basics != null)
                    twHeight = Math.Max(0.0, loc.planet.data.basics.timewarpHeight);
            }
            catch { }

            double safeVacuumAlt = Math.Max(twHeight, hasAtmo ? Math.Max(0.0, atmoHeight) : 0.0) + 1500.0;
            bool throttleOff = r.throttle == null ||
                                !r.throttle.throttleOn.Value ||
                                r.throttle.throttlePercent.Value <= 0.005f;
            bool inSafeVacuum = altSeaLevel > safeVacuumAlt &&
                                throttleOff &&
                                !rcsThrustActive &&
                                (!isExecutingRendezvous || IsRendezvousPassiveOrbitCoast()) &&
                                !isSmoothThrottling &&
                                !isExecutingOrbitBurn &&
                                (!isExecutingInterplanetary || isPassiveOrbitWaiting);

            if (inSafeVacuum)
            {
                if (IsRendezvousPassiveOrbitCoast())
                    return false;
                if (IsArmedWaiting)
                    return false;

                if (autoLandActive && !landCompleted && landPhaseInitialized)
                {
                    if (landEffectiveMode == AutoLandMode.StarshipBellyflop)
                    {
                        if (landPhase == LandingPhase.OrbitalDeorbit &&
                            !landDeorbitAlignActive &&
                            !landDeorbitBurnActive &&
                            landLastStarshipProbeTime > -900f)
                        {
                            return false;
                        }
                        if (landPhase == LandingPhase.BellyflopCoast &&
                            altSeaLevel > GetStarshipReentryAlignAlt(hasAtmo, atmoHeight) + 1000.0)
                        {
                            return false;
                        }
                    }
                    else if (landEffectiveMode == AutoLandMode.Normal &&
                             landPhase == LandingPhase.Coast &&
                             !NeedsRealtimePhysics() &&
                             altSeaLevel > safeVacuumAlt + 2000.0)
                    {
                        return false;
                    }
                }

                if (!autoLandActive &&
                    !isWaitingForAttitudeAlign &&
                    ((throttleOff && !isExecutingOrbitBurn && currentSteering == SteeringMode.Manual) || isPassiveOrbitWaiting))
                {
                    return false;
                }
            }

            return true;
        }

        bool HasAnySiblingSeparated(Rocket curRocket)
        {
            if (curRocket == null || siblingLinkedProbes == null) return false;
            for (int i = 0; i < siblingLinkedProbes.Count; i++)
            {
                SFS.Parts.Part sib = siblingLinkedProbes[i];
                if (sib == null) continue;
                Rocket sibRocket = ResolveRocketForPart(sib);
                if (sibRocket == curRocket)
                {
                    siblingsAwaitingInitialDock.Remove(sib);
                    continue;
                }
                if (siblingsAwaitingInitialDock.Contains(sib))
                    continue;
                if (sibRocket != null && sibRocket != curRocket)
                    return true;
            }
            return false;
        }

        bool HasAnySiblingStillAttached(Rocket curRocket)
        {
            if (curRocket == null || siblingLinkedProbes == null) return false;
            for (int i = 0; i < siblingLinkedProbes.Count; i++)
            {
                SFS.Parts.Part sib = siblingLinkedProbes[i];
                if (sib != null && ResolveRocketForPart(sib) == curRocket)
                    return true;
            }
            return false;
        }

        internal bool WasInvolvedWithRocketOrSeparated(Rocket sourceRocket)
        {
            if (sourceRocket == null) return false;
            if (initialRootRocket == sourceRocket || boundRocket == sourceRocket)
                return true;

            Rocket curRocket = GetControlledRocket();
            if (curRocket == sourceRocket)
                return true;

            if (masterProbePart != null)
            {
                Rocket masterR = ResolveRocketForPart(masterProbePart);
                if (masterR == sourceRocket || (curRocket != null && masterR != null && masterR != curRocket))
                    return true;
            }

            if (siblingLinkedProbes != null)
            {
                for (int i = 0; i < siblingLinkedProbes.Count; i++)
                {
                    SFS.Parts.Part sib = siblingLinkedProbes[i];
                    if (sib == null) continue;
                    Rocket sibR = ResolveRocketForPart(sib);
                    if (sibR == sourceRocket || (curRocket != null && sibR != null && sibR != curRocket))
                        return true;
                }
            }

            return false;
        }

        public void MarkPureFairingSplitDetected()
        {
            lastFairingSplitTime = Time.unscaledTime;
        }

        bool WasRecentPureFairingSplit()
        {
            return (Time.unscaledTime - lastFairingSplitTime) < 1.5f;
        }

        public void RefreshSeparationStatus(Rocket curRocket = null)
        {
            if (hasSeparatedFromInitialStack) return;
            SyncInitialDockingBaseline();
            if (curRocket == null) curRocket = GetControlledRocket();
            if (curRocket == null) return;
            if (awaitingInitialStackDock) return;

            if (HasSeparatedFromMaster(curRocket) ||
                (!object.ReferenceEquals(initialRootRocket, null) && curRocket != initialRootRocket) ||
                (masterProbePart == null && HasAnySiblingSeparated(curRocket)))
            {
                hasSeparatedFromInitialStack = true;
                if (separationEventCounter == 0)
                    separationEventCounter = 1;
            }
        }

        public void MarkSeparationEventDetected(bool isFairingSplit = false, bool isRocketSplit = false)
        {
            Rocket curRocket = GetControlledRocket();
            if (curRocket == null) return;

            bool masterStillSame = masterProbePart != null && ResolveRocketForPart(masterProbePart) == curRocket;
            bool anySiblingSeparated = HasAnySiblingSeparated(curRocket);

            if (isFairingSplit && !anySiblingSeparated && (masterProbePart == null || masterStillSame))
            {
                lastFairingSplitTime = Time.unscaledTime;
                return;
            }

            if (IsArmedWaiting && StartTrigger == ProbeStartTrigger.OnSeparation && masterStillSame)
                return;

            if (lastSeparationEventFrame != Time.frameCount)
            {
                separationEventCounter++;
                lastSeparationEventFrame = Time.frameCount;
            }

            int curPartCount = (curRocket.partHolder != null && curRocket.partHolder.parts != null)
                ? curRocket.partHolder.parts.Count
                : -1;

            if (HasSeparatedFromMaster(curRocket) ||
                (!object.ReferenceEquals(initialRootRocket, null) && curRocket != initialRootRocket) ||
                anySiblingSeparated ||
                isRocketSplit ||
                (initialPartCount > 0 && curPartCount >= 0 && curPartCount < initialPartCount))
            {
                hasSeparatedFromInitialStack = true;
            }
        }

        bool HasSeparatedFromMaster(Rocket curRocket)
        {
            if (curRocket == null) return false;
            SyncInitialDockingBaseline();

            if (masterProbePart != null)
            {
                Rocket masterRocket = ResolveRocketForPart(masterProbePart);
                if (masterRocket == curRocket)
                {
                    awaitingInitialStackDock = false;
                    return false;
                }
                if (awaitingInitialStackDock)
                {
                    if (separationEventCounter > 0)
                    {
                        awaitingInitialStackDock = false;
                        return true;
                    }
                    bool stillNearPad = IsRocketRestingNearLaunchpadStatic(curRocket, 3.0) ||
                                        (Time.unscaledTime - probeLinkInitUnscaledTime) < 4.5f;
                    if (stillNearPad)
                        return false;
                    awaitingInitialStackDock = false;
                }
                return masterRocket != curRocket;
            }

            if (!object.ReferenceEquals(initialRootRocket, null) && curRocket != initialRootRocket)
                return true;

            if (siblingLinkedProbes != null && siblingLinkedProbes.Count > 0)
            {
                if (HasAnySiblingSeparated(curRocket))
                    return true;
                if (HasAnySiblingStillAttached(curRocket))
                    return false;
            }

            if (initialPartCount > 0 && curRocket.partHolder != null && curRocket.partHolder.parts != null &&
                curRocket.partHolder.parts.Count < initialPartCount)
            {
                return true;
            }

            return false;
        }

        void AbortDueToLostRocket()
        {
            ResetAllFlightState(null, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);
            IsArmedWaiting = false;
            IsRunning = false;
            HasFinishedProgram = true;
            StatusState = MonitorStatusState.Aborted;
            StatusBadge = Localization.T("HANCUR", "LOST");
            CurrentRunningText = Localization.T("Roket terhubung hancur / hilang", "Bound rocket destroyed / lost");
            CurrentDetailText = "";
            UpcomingQueue.Clear();
            if (FlightMonitorUI.IsBoundTo(this))
                FlightMonitorUI.RefreshDisplay();
        }

        void Awake()
        {
            if (ActiveInstance == null)
                ActiveInstance = this;
        }

        void Start()
        {
            try
            {
                if (isManagedInitialized)
                    return;

                instanceProgramGroups = ProbeLinkManager.DeepCloneGroups(ProgramStorage.Groups);
                LinkedProgramName = ProgramStorage.CurrentProgramName ?? "";
                hasSeparatedFromInitialStack = false;
                separationEventCounter = 0;
                lastConsumedSeparationCounter = 0;
                lastSeparationEventFrame = -1;
                lastFairingSplitTime = -999f;
                lastObservedWorldTime = GetCurrentWorldTime();
                lastObservedPlayerRocket = GetActivePlayerRocket();
                if (lastObservedPlayerRocket != null)
                    hasCompletedInitialLaunchObservation = true;
                RestartProgram();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_Start", "FlightComputer.Start error", ex);
            }
        }

        static double GetCurrentWorldTime()
        {
            return SFS.World.WorldTime.main != null ? SFS.World.WorldTime.main.worldTime : 0.0;
        }

        bool HasRunBeenInvalidated(int runGen, ref double lastWt)
        {
            if (runGen != programRunGeneration)
                return true;
            double wt = GetCurrentWorldTime();
            if (!double.IsNaN(lastWt) && wt < lastWt - 0.05)
                return true;
            lastWt = wt;
            return false;
        }

        bool IsRocketRestingNearLaunchpad(Rocket rocket, double maxSpeed = 1.5)
        {
            if (rocket == null) return false;
            try
            {
                bool onSurface = IsRocketOnSurface(rocket);
                if (!onSurface) return false;

                SFS.WorldBase.Planet planet;
                Double2 pos;
                Double2 vel;
                if (!TryGetLivePlanetaryKinematics(rocket, out planet, out pos, out vel, out _, out _))
                {
                    Location loc = rocket.location.Value;
                    planet = loc.planet;
                    pos = loc.position;
                    vel = loc.velocity;
                }

                if (vel.magnitude >= maxSpeed)
                    return false;

                var spaceCenter = SFS.Base.planetLoader != null ? SFS.Base.planetLoader.spaceCenter : null;
                if (spaceCenter != null && planet != null && spaceCenter.Planet != null && spaceCenter.Planet == planet)
                {
                    Location padLoc = spaceCenter.LaunchPadLocation;
                    if (IsFinite(padLoc.position.x) && IsFinite(padLoc.position.y) && padLoc.position.sqrMagnitude > 1.0)
                    {
                        double padAng = Math.Atan2(padLoc.position.y, padLoc.position.x);
                        double rAng = Math.Atan2(pos.y, pos.x);
                        double pR = IsFinite(planet.Radius) ? Math.Max(1.0, planet.Radius) : 314970.0;
                        double dist = Math.Abs(SfsReflectionHelper.WrapAngleRadians(rAng - padAng)) * pR;
                        return dist <= 350.0;
                    }
                }

                double rMag = pos.magnitude;
                double surfH = SfsReflectionHelper.GetTerrainHeightAtAngle(planet, Math.Atan2(pos.y, pos.x));
                double agl = planet != null
                    ? (rMag - Math.Max(1.0, planet.Radius) - surfH)
                    : rocket.location.Value.Height;
                return agl < 15.0;
            }
            catch
            {
                return false;
            }
        }

        void ResetAllFlightState(Rocket rocket, bool resetLaunchpadCapture, bool zeroThrottleAndRcs)
        {
            programRunGeneration++;
            if (programRoutine != null) StopCoroutine(programRoutine);
            StopAllCoroutines();
            programRoutine = null;

            IsArmedWaiting = false;
            IsRunning = false;
            HasFinishedProgram = false;
            remoteTouchdownLocked = false;
            isWaitingForAttitudeAlign = false;
            isExecutingOrbitBurn = false;
            isExecutingInterplanetary = false;
            isSmoothThrottling = false;
            isPassiveOrbitWaiting = false;
            wasUnloadedBackgroundRails = false;

            currentSteering = SteeringMode.Manual;
            targetFixedPitch = 0f;
            isRunningMechazillaTowerLink = false;
            MechazillaCatchCoordinator.UnregisterTower(this);
            autoLandActive = false;
            autoLandBurnActive = false;
            autoLandHighAuthSteering = false;
            currentTurnOutput = 0f;
            rcsThrustActive = false;
            rcsAttitudeHoldActive = false;
            rcsLocalDir = Vector2.zero;
            rcsCalibratedAngleOffsetDeg = 0f;
            rcsHoldPitchDeg = 0f;
            wasInTimewarp = false;

            ResetAutoLandState();
            ResetRendezvousExecutionState();

            cachedRcsCheckRocket = null;
            cachedRcsPartCount = 0;
            cachedRcsModules = null;
            nextRcsCheckTime = 0f;
            cachedHasUsableRcs = false;
            uiRefreshTimer = 0f;
            nextDetailTextTime = 0f;
            resolvedPartTargets.Clear();

            if (resetLaunchpadCapture)
            {
                launchpadCaptured = false;
                launchpadAngleRad = 0.0;
                launchpadSurfaceHeight = 0.0;
                launchPlanetName = "";
            }

            try
            {
                if (IsOnRailsTimewarp() && SFS.World.WorldTime.main != null)
                {
                    if (FlightComputerManager.ShouldClampTimewarpToPhysics3x())
                    {
                        DualFlightTimewarpPatch.SyncPhysicsWarpIndex(SFS.World.WorldTime.main, 3.0);
                        SFS.World.WorldTime.main.SetState(3.0, true, false);
                    }
                    else
                    {
                        SFS.World.WorldTime.main.StopTimewarp(false);
                    }
                }
            }
            catch { }

            if (rocket != null)
            {
                if (zeroThrottleAndRcs && rocket.throttle != null)
                {
                    rocket.throttle.throttleOn.Value = false;
                    rocket.throttle.throttlePercent.Value = 0f;
                }

                if (rocket.arrowkeys != null)
                {
                    rocket.arrowkeys.turnAxis.Value = 0f;
                    if (zeroThrottleAndRcs)
                        rocket.arrowkeys.rcs.Value = false;
                }

                ClearRcsThrustOutput(rocket);

                if (rocket.rb2d != null && IsRocketOnSurface(rocket))
                {
                    double spd = TryGetLivePlanetaryKinematics(rocket, out _, out _, out Double2 vD, out _, out _)
                        ? vD.magnitude
                        : rocket.rb2d.linearVelocity.magnitude;
                    if (spd < 1.0)
                        rocket.rb2d.angularVelocity = 0f;
                }
            }
        }

        public void OnBeforeWorldSaveLoad()
        {
            try
            {
                if (!hasCompletedInitialLaunchObservation)
                    return;
                ResetAllFlightState(null, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_BeforeLoadSave", "FlightComputer.OnBeforeWorldSaveLoad error", ex);
            }
        }

        public void OnAfterWorldSaveLoad(bool forLaunch)
        {
            try
            {
                Rocket currentRocket = GetActivePlayerRocket();
                double wt = GetCurrentWorldTime();
                if (!hasCompletedInitialLaunchObservation)
                {
                    lastObservedWorldTime = wt;
                    lastObservedPlayerRocket = currentRocket;
                    if (currentRocket != null)
                        hasCompletedInitialLaunchObservation = true;
                    return;
                }

                lastObservedWorldTime = wt;
                lastObservedPlayerRocket = currentRocket;
                HandleRevertOrQuickload(currentRocket, forLaunch);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_AfterLoadSave", "FlightComputer.OnAfterWorldSaveLoad error", ex);
            }
        }

        void HandleRevertOrQuickload(Rocket rocket, bool isForLaunchHint)
        {
            if (Time.frameCount == lastRevertHandledFrame)
                return;
            lastRevertHandledFrame = Time.frameCount;

            bool isRevertToLaunch = isForLaunchHint || IsRocketRestingNearLaunchpad(rocket, 1.5);
            if (isRevertToLaunch)
            {
                RestartProgram();
            }
            else
            {
                ResetAllFlightState(rocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);
                StatusState = MonitorStatusState.Standby;
                StatusBadge = "STANDBY";
                CurrentPhaseName = Localization.T("Standby", "Standby");
                CurrentRunningText = Localization.T("Revert terdeteksi (Standby)", "Revert detected (Standby)");
                CurrentDetailText = "";
                UpcomingQueue.Clear();
                FlightMonitorUI.RefreshDisplay();
                MsgDrawer.main.Log(Localization.T(
                    "Revert terdeteksi -> Program direset (Standby).",
                    "Revert detected -> Program reset (Standby)."));
            }
        }

        bool CheckForRevertOrQuickload()
        {
            double curWt = GetCurrentWorldTime();
            Rocket curRocket = GetActivePlayerRocket();

            if (double.IsNaN(lastObservedWorldTime))
            {
                lastObservedWorldTime = curWt;
                if (curRocket != null)
                {
                    lastObservedPlayerRocket = curRocket;
                    hasCompletedInitialLaunchObservation = true;
                }
                return false;
            }

            bool timeJumpedBack = curWt < lastObservedWorldTime - 0.05;
            bool prevDestroyed = !object.ReferenceEquals(lastObservedPlayerRocket, null) && lastObservedPlayerRocket == null;
            bool replacedFreshOnPad = curRocket != null &&
                                      !object.ReferenceEquals(curRocket, lastObservedPlayerRocket) &&
                                      prevDestroyed &&
                                      IsRocketRestingNearLaunchpad(curRocket, 1.5);

            lastObservedWorldTime = curWt;
            if (curRocket != null)
            {
                lastObservedPlayerRocket = curRocket;
                hasCompletedInitialLaunchObservation = true;
            }

            if (timeJumpedBack || replacedFreshOnPad)
            {
                HandleRevertOrQuickload(curRocket, replacedFreshOnPad && !timeJumpedBack);
                return true;
            }

            return false;
        }

        void ResetAutoLandState()
        {
            autoLandActive = false;
            autoLandBurnActive = false;
            autoLandHighAuthSteering = false;
            landCompleted = false;
            landIsCatchMode = false;
            landCatchIsStarship = false;
            landCatchUseTowerLink = true;
            landCatchHeightParam = 35.0;
            landCatchOffsetX = 0.0;
            landCatchDescentSpeed = 1.0f;
            landCatchCaptureStableTimer = 0f;
            landCatchSignalSent = false;
            landCatchLinkedTowerRocket = null;
            bellyTrimIntegralDeg = 0.0;
            smoothedBellyTrimDeg = 0.0;
            landPhase = LandingPhase.Coast;
            landPhaseInitialized = false;
            landRequestedMode = AutoLandMode.Normal;
            landEffectiveMode = AutoLandMode.Normal;
            landVacuumFallbackLogged = false;
            landBellySign = 1;
            landBellySignLocked = false;
            landBoostbackInitialSign = 1.0;
            landBoostbackStarted = false;
            landBoostbackSolvedVh = 0.0;
            landBoostbackHasSolvedVh = false;
            landPrevMaxPartTemp = 0f;
            landFilteredPartTempRate = 0f;
            landPartTempSeeded = false;
            landSettleTimer = 0f;
            ResetPhysicalContactTracking();
            landBurnPitchInit = false;
            landLegsDeployed = false;
            landHasLegs = false;
            landWarnedLowTwr = false;
            landWarnedNoThrust = false;
            landSmoothedThrottle = 0f;
            landPrevVertVelErr = 0.0;
            landFilteredVertErrDot = 0.0;
            landVertDerivSeeded = false;
            landPrevVh = 0.0;
            landFilteredVhDot = 0.0;
            landDerivInitialized = false;
            landPrevPredErr = 0.0;
            landFilteredPredErrDot = 0.0;
            landPredErrDerivSeeded = false;
            landHasPassedApoapsis = false;
            landEntryBurnElapsed = 0f;
            landEntryBurnCooldownTimer = 0f;
            landEntryBurnCount = 0;
            landThermalGuardLatched = false;
            landThermalGuardCooldownTimer = 0f;
            landBurnEngineLatched = true;
            landMccCount = 0;
            landPostBoostbackTimer = 0f;
            landLastEntryLogTime = -999f;
            landDragScaleFactor = 1.0;
            landPrevVelD = Double2.zero;
            landPrevVelSeeded = false;
            landUnpoweredAtmoTimer = 0f;
            landObservedTurnRateDeg = 14.0f;
            landObservedAngAccelDeg = 16.0f;
            landPrevAngVel = 0f;
            landAngVelSeeded = false;
            landPrevActiveEngineCount = -1;
            landPrevActiveThrust = 0.0;
            cachedLandRocket = null;
            cachedLandPartCount = -1;
            cachedEngines = null;
            cachedBoosters = null;
            cachedColliders = null;
            cachedHeatModules = null;
            cachedParachutes = null;
            cachedLegParts.Clear();
            cachedLegModules.Clear();
            cachedLegModuleMargins.Clear();
            cachedMaxLegExtensionMargin = AutoLandTuning.LegDeployExtensionMarginMeters;
            cachedLegAnimDurationSec = 3.0;
            cachedRocketHeight = 18.0;
            cachedBaseWidth = 4.0;
            cachedAspectRatio = 3.5;
            cachedBaseTorque = 0.0;
            cachedRcsTorquePotential = 0.0;
            cachedTailDragArea = 2.2;
            cachedBellyDragArea = 6.0;
            cachedHeatShieldSide = 0;
            cachedLegsFullyDeployedForDrag = false;
            landCoastWarpDropped = false;
            landGlideAoARecovery = false;
            landAutoEnabledRcs = false;
            landDeorbitBurnActive = false;
            landDeorbitAlignActive = false;
            landPassiveOrbitLocked = false;
            landPassiveOrbitEnergy = 0.0;
            landPassiveOrbitAngMom = 0.0;
            landLastWatchPe = double.NaN;
            landLastWatchLogTime = -999f;
            landLoggedMid5km = false;
            landLoggedMid1km = false;
            landAutoOrbitalWarpActive = false;
            landBellyDeorbitDone = false;
            landAbortedByFailure = false;
            landStarshipAlignStartRad = 1.55;
            landStarshipMinSafeArc = 0.55;
            landStarshipProbeValid = false;
            landLastFlipTriggerAlt = 1500.0;
            landFlipElapsed = 0f;
            landFlipGimbalAssistLatched = false;
            landBallisticCacheValid = false;
            landLastBallisticTime = -999f;
            landLastBallisticPhase = LandingPhase.Coast;
            landCachedImpactHits = true;
            landCachedImpactAngleRad = 0.0;
            landCachedImpactTravelArcRad = 0.0;
            landCachedPredErr = 0.0;
            landCachedTimeToImpact = 30.0;
            landCachedLowestOffset = 3.0;
            landLastLowestOffsetTime = -999f;
            landLastPredGameTime = -999f;
            landBbSolveCacheValid = false;
            landCachedBbDvH = 0.0;
            landCachedBbDvV = 0.0;
            landLastBbSolveTime = -999f;
            landCachedBurnTriggerAlt = 0.0;
            landLastBurnTriggerTime = -999f;
            landLastPadErrMeters = 0.0;
            wasUnloadedBackgroundRails = false;
            nextDetailTextTime = 0f;
        }

        void OnDestroy()
        {
            try
            {
                isRunningMechazillaTowerLink = false;
                MechazillaCatchCoordinator.UnregisterTower(this);
                if (ActiveInstance == this)
                    ActiveInstance = null;
                Rocket controlled = GetControlledRocket();
                Rocket rocket = (!IsArmedWaiting && HasControlAuthorityForSelf(controlled)) ? controlled : null;
                ResetAllFlightState(rocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);
                IsRunning = false;
                HasFinishedProgram = true;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_OnDestroy", "FlightComputer.OnDestroy error", ex);
            }
        }

        internal static bool TryGetRendezvousRcsWorldCmd(Rocket r, out Vector2 wCmd)
        {
            wCmd = Vector2.zero;
            if (r == null) return false;
            FlightComputer fc = FlightComputerManager.GetComputerForRocket(r) ??
                (ActiveInstance != null && ActiveInstance.GetControlledRocket() == r ? ActiveInstance : null);
            if (fc == null || !fc.isExecutingRendezvous || !fc.rcsTranslationOverrideActive)
                return false;

            wCmd = new Vector2(fc.rcsCmdHoriz, fc.rcsCmdVert);
            if (wCmd.sqrMagnitude > 0.0001f && wCmd.sqrMagnitude < 0.25f)
                wCmd = wCmd.normalized;
            return true;
        }

        static void WriteRendezvousRcsAxes(Rocket r, Vector2 wCmd)
        {
            if (r == null) return;
            if (r.arrowkeys != null)
            {
                r.arrowkeys.rawArrowkeysAxis.Value = wCmd;
                r.arrowkeys.horizontalAxis.Value = new Vector2(wCmd.x, 0f);
                r.arrowkeys.verticalAxis.Value = new Vector2(0f, wCmd.y);
            }
            if (!object.ReferenceEquals(r.output_DirectionalAxis, null))
                r.output_DirectionalAxis.Value = wCmd;
        }

        void ClearRcsThrustOutput(Rocket rocket)
        {
            rcsThrustActive = false;
            rcsLocalDir = Vector2.zero;
            rcsCalibratedAngleOffsetDeg = 0f;
            rcsAttitudeHoldActive = false;

            if (rocket != null && HasControlAuthorityForSelf(rocket))
            {
                if (rocket.arrowkeys != null)
                {
                    rocket.arrowkeys.horizontalAxis.Value = Vector2.zero;
                    rocket.arrowkeys.verticalAxis.Value = Vector2.zero;
                    rocket.arrowkeys.rawArrowkeysAxis.Value = Vector2.zero;
                }

                if (!object.ReferenceEquals(rocket.output_DirectionalAxis, null))
                    rocket.output_DirectionalAxis.Value = Vector2.zero;
            }
        }

        public void RestartProgram()
        {
            try
            {
                Rocket rocket = GetControlledRocket();
                bool needSepWait = StartTrigger == ProbeStartTrigger.OnSeparation && !HasSeparatedFromMaster(rocket);
                bool needPrimaryWait = StartTrigger == ProbeStartTrigger.OnPrimaryComplete &&
                                       primaryComputer != null &&
                                       !primaryComputer.HasFinishedProgram;
                bool needArmedWait = needSepWait || needPrimaryWait;
                bool hasAuth = !needArmedWait && rocket != null &&
                               (FlightComputerManager.Instance == null ||
                                (IsPrimaryComputer && !HasSeparatedFromMaster(rocket)) ||
                                HasSeparatedFromMaster(rocket));

                ResetAllFlightState(hasAuth ? rocket : null, resetLaunchpadCapture: !launchpadCaptured, zeroThrottleAndRcs: hasAuth);
                if (rocket != null && rocket == initialRootRocket && !HasSeparatedFromMaster(rocket) && !HasAnySiblingSeparated(rocket))
                {
                    hasSeparatedFromInitialStack = false;
                    separationEventCounter = 0;
                    lastConsumedSeparationCounter = 0;
                    lastSeparationEventFrame = -1;
                    lastFairingSplitTime = -999f;
                }
                IsArmedWaiting = needArmedWait;
                IsRunning = !needArmedWait;
                HasFinishedProgram = false;

                lastObservedWorldTime = GetCurrentWorldTime();
                if (rocket != null)
                {
                    lastObservedPlayerRocket = rocket;
                    hasCompletedInitialLaunchObservation = true;
                }
                StatusState = needArmedWait ? MonitorStatusState.Armed : MonitorStatusState.Standby;
                StatusBadge = needArmedWait
                    ? "Armed"
                    : Localization.T("Siap", "Starting");
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();
                programRoutine = StartCoroutine(ExecuteProgram());
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_RestartProgram", "FlightComputer.RestartProgram error", ex);
            }
        }

        static bool IsTimewarpActive()
        {
            var wt = SFS.World.WorldTime.main;
            return wt != null && (wt.timewarpSpeed > 1.01 || !wt.realtimePhysics.Value);
        }

        IEnumerator DropTimewarpOnceAndYield()
        {
            if (IsOnRailsTimewarp() && SFS.World.WorldTime.main != null)
            {
                if (FlightComputerManager.ShouldClampTimewarpToPhysics3x())
                {
                    DualFlightTimewarpPatch.SyncPhysicsWarpIndex(SFS.World.WorldTime.main, 3.0);
                    SFS.World.WorldTime.main.SetState(3.0, true, false);
                }
                else
                {
                    SFS.World.WorldTime.main.StopTimewarp(false);
                }
                yield return null;
                landDerivInitialized = false;
                landVertDerivSeeded = false;
                landPredErrDerivSeeded = false;
                landPrevVelSeeded = false;
                landUnpoweredAtmoTimer = 0f;
                landAngVelSeeded = false;
            }
        }

        void Update()
        {
            try
            {
                if (FlightComputerManager.Instance == null && CheckForRevertOrQuickload())
                    return;

                if (Main.IsRemotePortPicking)
                    return;

                if (IsArmedWaiting)
                {
                    SyncInitialDockingBaseline();
                    RefreshSeparationStatus(null);
                    uiRefreshTimer += Time.unscaledDeltaTime;
                    if (uiRefreshTimer >= 0.15f)
                    {
                        uiRefreshTimer = 0f;
                        if (FlightMonitorUI.IsBoundTo(this))
                            UpdateLiveTelemetry();
                    }
                    return;
                }

                Rocket controlledRocket = GetControlledRocket();
                RefreshSeparationStatus(controlledRocket);
                if (isManagedInitialized && controlledRocket == null &&
                    StatusState != MonitorStatusState.Aborted && StatusState != MonitorStatusState.Completed)
                {
                    AbortDueToLostRocket();
                    return;
                }

                if (controlledRocket != null && activeLandingWaypoint != null && !autoLandActive && !landCompleted)
                    RefreshActiveWaypointTargetAndWatchdog(controlledRocket);

                if (autoLandActive && controlledRocket != null && HasControlAuthorityForSelf(controlledRocket))
                {
                    bool unloaded = controlledRocket.rb2d == null ||
                                    (controlledRocket.physics != null && !controlledRocket.physics.PhysicsMode);
                    if (unloaded)
                    {
                        if (!IsPlayerFocusedRocket(controlledRocket))
                            StepUnloadedBackgroundAutoLandWatchdog(controlledRocket);
                    }
                    else
                    {
                        if (wasUnloadedBackgroundRails)
                            OnReloadedFromBackgroundRails(controlledRocket);
                        EnforceAutoLandTimewarpGuard(controlledRocket);
                        StepAutoLandUpdate(controlledRocket);
                    }
                }

                if (controlledRocket != null &&
                    isExecutingRendezvous &&
                    rcsTranslationOverrideActive &&
                    HasControlAuthorityForSelf(controlledRocket) &&
                    TryGetRendezvousRcsWorldCmd(controlledRocket, out Vector2 updRcsCmd))
                {
                    WriteRendezvousRcsAxes(controlledRocket, updRcsCmd);
                }

                uiRefreshTimer += Time.unscaledDeltaTime;
                if (uiRefreshTimer >= 0.15f)
                {
                    uiRefreshTimer = 0f;
                    if (FlightMonitorUI.IsBoundTo(this))
                        UpdateLiveTelemetry();
                    if (FlightComputerManager.Instance == null)
                        FlightMonitorUI.RefreshDisplay();
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_Update", "FlightComputer.Update error", ex);
            }
        }

        void LateUpdate()
        {
            try
            {
                if (FlightComputerManager.Instance == null && CheckForRevertOrQuickload())
                    return;

                if (IsArmedWaiting) return;

                if (autoLandActive)
                {
                    Rocket controlledRocket = GetControlledRocket();
                    if (controlledRocket != null && HasControlAuthorityForSelf(controlledRocket))
                    {
                        bool unloaded = controlledRocket.rb2d == null ||
                                        (controlledRocket.physics != null && !controlledRocket.physics.PhysicsMode);
                        if (!unloaded)
                            EnforceAutoLandTimewarpGuard(controlledRocket);
                    }
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_LateUpdate", "FlightComputer.LateUpdate error", ex);
            }
        }

        public void AbortProgram()
        {
            try
            {
                Rocket controlled = GetControlledRocket();
                Rocket rocket = (!IsArmedWaiting && HasControlAuthorityForSelf(controlled)) ? controlled : null;
                ResetAllFlightState(rocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: false);
                IsArmedWaiting = false;
                IsRunning = false;
                HasFinishedProgram = true;

                StatusState = MonitorStatusState.Aborted;
                StatusBadge = Localization.T("Dihentikan", "Aborted");
                CurrentRunningText = Localization.T("Program dihentikan", "Program aborted");
                CurrentDetailText = "";
                UpcomingQueue.Clear();
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();
                SafeMsgLog(Localization.T("Flight Program dihentikan!", "Flight Program aborted!"));
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_AbortProgram", "FlightComputer.AbortProgram error", ex);
            }
        }

        public void AbortForFts(Rocket targetRocket)
        {
            try
            {
                ResetAllFlightState(targetRocket, resetLaunchpadCapture: false, zeroThrottleAndRcs: true);
                IsArmedWaiting = false;
                IsRunning = false;
                HasFinishedProgram = true;

                StatusState = MonitorStatusState.Aborted;
                StatusBadge = "FTS";
                CurrentRunningText = "FTS TERMINATED";
                CurrentDetailText = "";
                UpcomingQueue.Clear();
                if (FlightMonitorUI.IsBoundTo(this))
                    FlightMonitorUI.RefreshDisplay();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_AbortForFts", "FlightComputer.AbortForFts error", ex);
            }
        }

        public void UpdateLiveTelemetry()
        {
            Rocket rocket = GetControlledRocket();
            if (rocket == null) return;

            SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out double alt, out double ap, out double pe, out _);
            float totalFuel = GetRocketFuelPercent(rocket, false);
            float stageFuel = GetRocketFuelPercent(rocket, true);

            string tfStr = totalFuel.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            string sfStr = stageFuel.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
            TelemetrySummary = $"Alt {SfsReflectionHelper.FormatMeters(alt)}   Ap {SfsReflectionHelper.FormatMeters(ap)}   Pe {SfsReflectionHelper.FormatMeters(pe)}\n" +
                               $"Fuel {tfStr}%   Stage {sfStr}%";
        }

        static Vector2 ComputeEngineWorldForce(SFS.Parts.Modules.EngineModule m, float throttle)
        {
            if (m == null || m.transform == null || !IsFinite(throttle)) return Vector2.zero;
            try
            {
                float thrustVal = m.thrust != null ? m.thrust.Value : 0f;
                Vector2 localDir = m.thrustNormal != null ? m.thrustNormal.Value : Vector2.up;
                if (!IsFinite(thrustVal) || !IsFinite(localDir) || thrustVal <= 0.001f || localDir.sqrMagnitude < 1e-6f)
                    return Vector2.zero;

                Vector2 rawForce = localDir * (thrustVal * 9.8f * throttle);
                bool allowCheats = SFS.Base.worldBase != null && SFS.Base.worldBase.AllowsCheats;
                Vector2 wf = allowCheats
                    ? (Vector2)m.transform.TransformVector(rawForce)
                    : Transform_Utility.TransformVectorUnscaled(m.transform, rawForce);
                return IsFinite(wf) ? wf : Vector2.zero;
            }
            catch
            {
                return Vector2.zero;
            }
        }

        Vector2 GetRocketThrustAxis(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null)
                return Vector2.up;

            Vector2 activeThrustSum = Vector2.zero;
            Vector2 allThrustSum = Vector2.zero;

            try
            {
                SFS.Parts.Modules.EngineModule[] engines = (rocket == cachedLandRocket && cachedEngines != null)
                    ? cachedEngines
                    : rocket.partHolder.GetModules<SFS.Parts.Modules.EngineModule>();
                if (engines != null)
                {
                    for (int i = 0; i < engines.Length; i++)
                    {
                        try
                        {
                            SFS.Parts.Modules.EngineModule em = engines[i];
                            if (em == null || em.gameObject == null || em.transform == null || !em.gameObject.activeInHierarchy) continue;

                            Vector2 wf = ComputeEngineWorldForce(em, 1f);
                            if (!IsFinite(wf) || wf.sqrMagnitude < 1e-6f) continue;

                            allThrustSum += wf;
                            if (em.engineOn != null && em.engineOn.Value)
                                activeThrustSum += wf;
                        }
                        catch { continue; }
                    }
                }
            }
            catch { }

            if (activeThrustSum.sqrMagnitude > 1e-4f)
                return activeThrustSum.normalized;
            if (allThrustSum.sqrMagnitude > 1e-4f)
                return allThrustSum.normalized;

            try
            {
                if (rocket.partHolder.transform != null)
                {
                    Vector2 partUp = ((Vector2)rocket.partHolder.transform.up).normalized;
                    if (IsFinite(partUp) && partUp.sqrMagnitude > 1e-4f) return partUp;
                }
            }
            catch { }
            return Vector2.up;
        }

        bool TryGetLivePlanetaryKinematics(
            Rocket rocket,
            out SFS.WorldBase.Planet planet,
            out Double2 pos,
            out Double2 vel,
            out Double2 upD,
            out Double2 rightD)
        {
            planet = null;
            pos = Double2.zero;
            vel = Double2.zero;
            upD = Double2.up;
            rightD = Double2.right;

            if (rocket == null) return false;

            Location loc = rocket.location.Value;
            planet = loc.planet;

            bool livePhysics = !IsOnRailsTimewarp() &&
                               rocket.physics != null &&
                               rocket.physics.PhysicsMode &&
                               WorldView.main != null &&
                               rocket.rb2d != null;
            if (livePhysics)
            {
                pos = WorldView.ToGlobalPosition(rocket.rb2d.worldCenterOfMass);
                vel = WorldView.ToGlobalVelocity(rocket.rb2d.linearVelocity);
            }
            else
            {
                pos = loc.position;
                vel = loc.velocity;
            }

            double r = pos.magnitude;
            if (r < 1.0) return false;

            upD = new Double2(pos.x / r, pos.y / r);
            rightD = new Double2(upD.y, -upD.x);
            return true;
        }

        bool TryComputeDesiredPitch(Rocket rocket, out float currentPitch, out float desiredPitch)
        {
            currentPitch = 0f;
            desiredPitch = 0f;
            if (rocket == null || rocket.partHolder == null) return false;

            if (!TryGetLivePlanetaryKinematics(rocket, out _, out _, out Double2 velD, out Double2 upD, out _))
                return false;

            Vector2 localUp = upD.ToVector2;
            Vector2 rocketThrustUp = GetRocketThrustAxis(rocket);
            currentPitch = Vector2.SignedAngle(rocketThrustUp, localUp);
            Vector2 vel = velD.ToVector2;

            if (currentSteering == SteeringMode.FixedPitch)
            {
                desiredPitch = targetFixedPitch;
            }
            else if (currentSteering == SteeringMode.SmoothPitchAlt)
            {
                float span = smoothEndAlt - smoothStartAlt;
                float heightNow = (float)rocket.location.Value.Height;
                float t = Mathf.Abs(span) < 0.01f
                    ? 1f
                    : Mathf.Clamp01((heightNow - smoothStartAlt) / span);
                desiredPitch = Mathf.SmoothStep(smoothStartPitch, smoothEndPitch, t);
            }
            else if (currentSteering == SteeringMode.Prograde)
            {
                desiredPitch = vel.sqrMagnitude > 1f ? Vector2.SignedAngle(vel.normalized, localUp) : 0f;
            }
            else if (currentSteering == SteeringMode.Retrograde)
            {
                desiredPitch = vel.sqrMagnitude > 1f ? Vector2.SignedAngle(-vel.normalized, localUp) : 0f;
            }
            else if (rcsAttitudeHoldActive)
            {
                desiredPitch = rcsHoldPitchDeg;
            }
            else
            {
                return false;
            }

            return true;
        }

        bool TryGetAttitudeStatus(Rocket rocket, out float angleError, out float pitchRate)
        {
            angleError = 0f;
            pitchRate = 0f;
            if (rocket == null || rocket.rb2d == null) return false;
            if (!TryComputeDesiredPitch(rocket, out float currentPitch, out float desiredPitch))
                return false;

            angleError = Mathf.DeltaAngle(currentPitch, desiredPitch);
            pitchRate = -rocket.rb2d.angularVelocity;
            return true;
        }

        bool HasUsableRcs(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null)
                return false;

            int partCount = rocket.partHolder.parts != null ? rocket.partHolder.parts.Count : -1;
            bool sameTopology = rocket == cachedRcsCheckRocket && partCount == cachedRcsPartCount && cachedRcsModules != null;
            if (sameTopology && Time.fixedTime < nextRcsCheckTime)
                return cachedHasUsableRcs;

            if (!sameTopology)
            {
                try
                {
                    cachedRcsModules = rocket.partHolder.GetModules<SFS.Parts.Modules.RcsModule>();
                }
                catch
                {
                    cachedRcsModules = null;
                }
                cachedRcsCheckRocket = rocket;
                cachedRcsPartCount = partCount;
            }

            bool found = false;
            if (cachedRcsModules != null)
            {
                for (int i = 0; i < cachedRcsModules.Length; i++)
                {
                    try
                    {
                        SFS.Parts.Modules.RcsModule m = cachedRcsModules[i];
                        if (m == null || m.gameObject == null || !m.gameObject.activeInHierarchy) continue;
                        if (m.thrusters == null || m.thrusters.Count == 0) continue;

                        bool canFlow = m.source == null || m.source.CanFlow(silentRcsLogger);
                        if (canFlow)
                        {
                            found = true;
                            break;
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }
            }

            nextRcsCheckTime = Time.fixedTime + 0.25f;
            cachedHasUsableRcs = found;
            return found;
        }

        void FixedUpdate()
        {
            try
            {
                if (FlightComputerManager.Instance == null && CheckForRevertOrQuickload()) return;
                if (IsArmedWaiting || !IsRunning) return;
                if (currentSteering == SteeringMode.Manual && !rcsThrustActive && !autoLandActive && !isExecutingRendezvous) return;
                Rocket rocket = GetControlledRocket();
                if (rocket == null || !HasControlAuthorityForSelf(rocket)) return;
                if (rocket.rb2d == null || rocket.partHolder == null || rocket.arrowkeys == null) return;

                if (autoLandActive)
                    EnforceAutoLandTimewarpGuard(rocket);

                bool onRails = (SFS.World.WorldTime.main != null && !SFS.World.WorldTime.main.realtimePhysics.Value) ||
                               (rocket.physics != null && !rocket.physics.PhysicsMode);
                if (onRails)
                {
                    wasInTimewarp = true;
                    return;
                }

                if (wasInTimewarp)
                {
                    wasInTimewarp = false;
                    landDerivInitialized = false;
                    landVertDerivSeeded = false;
                    landPredErrDerivSeeded = false;
                }

                if (rocket.partHolder.transform == null) return;
                Vector2 rocketUp = ((Vector2)rocket.partHolder.transform.up).normalized;
                if (rocketUp.sqrMagnitude < 0.0001f) return;

                if (rcsThrustActive)
                {
                    Vector2 rocketRight = new Vector2(rocketUp.y, -rocketUp.x);
                    Vector2 worldDir = rocketRight * rcsLocalDir.x + rocketUp * rcsLocalDir.y;
                    if (worldDir.sqrMagnitude > 0.0001f)
                    {
                        worldDir.Normalize();
                        if (Mathf.Abs(rcsCalibratedAngleOffsetDeg) > 0.01f)
                            worldDir = RotateVector2(worldDir, rcsCalibratedAngleOffsetDeg * Mathf.Deg2Rad);
                    }
                    else
                    {
                        worldDir = Vector2.zero;
                    }

                    rocket.arrowkeys.rawArrowkeysAxis.Value = rcsLocalDir;
                    rocket.arrowkeys.horizontalAxis.Value = new Vector2(worldDir.x, 0f);
                    rocket.arrowkeys.verticalAxis.Value = new Vector2(0f, worldDir.y);
                    if (!object.ReferenceEquals(rocket.output_DirectionalAxis, null))
                        rocket.output_DirectionalAxis.Value = worldDir;
                }
                else if (isExecutingRendezvous && rcsTranslationOverrideActive &&
                         TryGetRendezvousRcsWorldCmd(rocket, out Vector2 wCmd))
                {
                    WriteRendezvousRcsAxes(rocket, wCmd);
                }

                if (autoLandActive)
                    StepAutoLandPhysics(rocket);

                if (currentSteering == SteeringMode.Manual && !rcsAttitudeHoldActive)
                    return;

                if (!TryComputeDesiredPitch(rocket, out float currentPitch, out float desiredPitch))
                    return;

                float angleError = Mathf.DeltaAngle(currentPitch, desiredPitch);
                float pitchRate = -rocket.rb2d.angularVelocity;
                bool rcsAssistActive = rocket.arrowkeys.rcs.Value && HasUsableRcs(rocket);
                bool terminalUpright = autoLandActive &&
                                       (landPhase == LandingPhase.TerminalAlignment || landPhase == LandingPhase.TouchdownSettle);
                bool isStarshipMode = autoLandActive && landEffectiveMode == AutoLandMode.StarshipBellyflop;

                if (isStarshipMode && landIsCatchMode && landCatchIsStarship)
                {
                    currentTurnOutput = ComputeStarshipCatchTurnOutput(rocket, currentPitch, desiredPitch, pitchRate, rcsAssistActive, terminalUpright);
                }
                else if (isStarshipMode)
                {
                    bool bellyFlipAuth = landPhase == LandingPhase.BellyflopFlip;
                    bool bellyGlideAuth = landPhase == LandingPhase.BellyflopGlide ||
                                          landPhase == LandingPhase.BellyflopCoast ||
                                          landPhase == LandingPhase.Coast;
                    bool highAuth = autoLandBurnActive || autoLandHighAuthSteering || terminalUpright || bellyFlipAuth;

                    if (rcsAssistActive)
                    {
                        float angleDeadzone = terminalUpright ? 0.15f : (highAuth ? 0.6f : 1.25f);
                        float rateDeadzone = terminalUpright ? 0.15f : (highAuth ? 0.5f : 0.75f);
                        float rcsRateTolerance = terminalUpright ? 0.35f : (highAuth ? 0.85f : 1.25f);
                        float maxTurnRate = bellyFlipAuth
                            ? Mathf.Lerp(14f, 45f, Mathf.Clamp01(Mathf.Abs(angleError) / 25f))
                            : (bellyGlideAuth
                                ? 20f
                                : (highAuth ? 26f : 12.0f));
                        float angleGain = bellyFlipAuth
                            ? 1.95f
                            : (bellyGlideAuth
                                ? 1.15f
                                : (terminalUpright ? 1.80f : (highAuth ? 1.40f : 0.65f)));
                        float rateGain = bellyFlipAuth ? 0.30f : (bellyGlideAuth ? 0.24f : (terminalUpright ? 0.22f : (highAuth ? 0.14f : 0.10f)));
                        float rcsSilentHoldCap = terminalUpright ? 0.04f : 0.08f;

                        if (Mathf.Abs(angleError) < angleDeadzone && Mathf.Abs(pitchRate) < rateDeadzone)
                        {
                            currentTurnOutput = 0f;
                        }
                        else
                        {
                            float desiredPitchRate = Mathf.Clamp(angleError * angleGain, -maxTurnRate, maxTurnRate);
                            float rateError = desiredPitchRate - pitchRate;

                            if ((Mathf.Abs(angleError) <= angleDeadzone * 1.4f && Mathf.Abs(pitchRate) <= rateDeadzone * 1.4f) ||
                                Math.Abs(rateError) <= rcsRateTolerance)
                            {
                                currentTurnOutput = Mathf.Clamp(rateError * 0.045f, -rcsSilentHoldCap, rcsSilentHoldCap);
                            }
                            else if (!terminalUpright && Mathf.Abs(rocket.rb2d.angularVelocity) < 2.15f)
                            {
                                currentTurnOutput = Mathf.Sign(rateError) * 0.98f;
                            }
                            else
                            {
                                float mag = Mathf.Clamp(Mathf.Abs(rateError) * rateGain, terminalUpright ? 0.08f : 0.18f, 1.0f);
                                currentTurnOutput = Mathf.Sign(rateError) * mag;
                            }
                        }
                    }
                    else
                    {
                        float maxTurnRate = 8.5f;
                        float maxAuth = 0.55f;
                        float angleGain = 0.35f;
                        float rateGain = 0.045f;
                        float slewRate = 2.2f;

                        if (bellyFlipAuth)
                        {
                            maxTurnRate = Mathf.Lerp(14f, 45f, Mathf.Clamp01(Mathf.Abs(angleError) / 25f));
                            maxAuth = 1.0f;
                            angleGain = 1.95f;
                            rateGain = 0.30f;
                            slewRate = 22.0f;
                        }
                        else if (bellyGlideAuth)
                        {
                            maxTurnRate = 20f;
                            maxAuth = 1.0f;
                            angleGain = 1.15f;
                            rateGain = 0.24f;
                            slewRate = 12.0f;
                        }
                        else if (terminalUpright)
                        {
                            maxTurnRate = 24f;
                            maxAuth = 1.0f;
                            angleGain = 1.80f;
                            rateGain = 0.22f;
                            slewRate = 14.0f;
                        }
                        else if (highAuth)
                        {
                            maxTurnRate = 28f;
                            maxAuth = 1.0f;
                            angleGain = 1.40f;
                            rateGain = 0.13f;
                            slewRate = 10.0f;
                        }

                        float rawTurnOutput;
                        float deadTol = terminalUpright ? 0.15f : 0.25f;

                        if (Mathf.Abs(angleError) < deadTol && Mathf.Abs(pitchRate) < deadTol)
                        {
                            rawTurnOutput = 0f;
                        }
                        else
                        {
                            float desiredPitchRate = Mathf.Clamp(angleError * angleGain, -maxTurnRate, maxTurnRate);
                            float rateError = desiredPitchRate - pitchRate;
                            rawTurnOutput = Mathf.Clamp(rateError * rateGain, -maxAuth, maxAuth);
                        }

                        currentTurnOutput = Mathf.MoveTowards(currentTurnOutput, rawTurnOutput, slewRate * Time.fixedDeltaTime);
                    }
                }
                else
                {
                    ComputeLiveRotationalCapabilities(rocket, rcsAssistActive, out double wheelAlphaDeg, out double maxAlphaDeg);
                    float eTheta = angleError;
                    float omegaActual = pitchRate;
                    float omegaMax = terminalUpright
                        ? 12.0f
                        : (autoLandActive
                            ? 18.0f
                            : (currentSteering == SteeringMode.SmoothPitchAlt ? 7.5f : 12.0f));

                    double alphaBrake = Math.Max(0.8, 0.55 * maxAlphaDeg);
                    const double linThreshDeg = 6.0;
                    double omegaAtLin = Math.Min((double)omegaMax, Math.Sqrt(2.0 * alphaBrake * linThreshDeg));
                    double kpLin = omegaAtLin / linThreshDeg;
                    double absErr = Math.Abs((double)eTheta);
                    double omegaTarget = absErr < linThreshDeg
                        ? kpLin * eTheta
                        : Math.Sign(eTheta) * Math.Min((double)omegaMax, Math.Sqrt(2.0 * alphaBrake * absErr));
                    double omegaErr = omegaTarget - omegaActual;

                    float deadAng = terminalUpright ? 0.15f : 0.25f;
                    float deadRate = terminalUpright ? 0.20f : 0.30f;

                    if (absErr < deadAng && Math.Abs(omegaActual) < deadRate)
                    {
                        currentTurnOutput = 0f;
                    }
                    else
                    {
                        double tauRate = Math.Max(3.0 * Time.fixedDeltaTime, 0.09);
                        double fullRateStep = Math.Max(2.0, maxAlphaDeg * tauRate);
                        float uCmd = Mathf.Clamp((float)(omegaErr / fullRateStep), -1.0f, 1.0f);

                        if (rcsAssistActive)
                        {
                            bool approachingTooFast = (omegaActual * eTheta > 0f) && (Math.Abs(omegaActual) > Math.Abs(omegaTarget) + 1.0);
                            if (absErr < 4.5 && Math.Abs(omegaActual) < 3.2 && Math.Abs(omegaErr) < 2.0 && !approachingTooFast && wheelAlphaDeg > 0.35)
                            {
                                double wheelStep = Math.Max(0.8, wheelAlphaDeg * 0.10);
                                uCmd = Mathf.Clamp((float)(omegaErr / wheelStep), -0.09f, 0.09f);
                            }
                            else if (approachingTooFast)
                            {
                                float minBrake = absErr < 10.0 ? 0.22f : 0.16f;
                                if (Mathf.Abs(uCmd) < minBrake)
                                    uCmd = Mathf.Sign((float)omegaErr) * minBrake;
                            }
                            else if (!terminalUpright && absErr >= 8.0 && Math.Abs(omegaActual) < 1.9 && (omegaErr * eTheta > 0.0) && wheelAlphaDeg < 6.0)
                            {
                                uCmd = Mathf.Sign((float)omegaErr) * 0.96f;
                            }
                            currentTurnOutput = uCmd;
                        }
                        else
                        {
                            float maxAuth = (autoLandActive || terminalUpright)
                                ? 1.0f
                                : (currentSteering == SteeringMode.SmoothPitchAlt ? 0.55f : 0.75f);
                            float targetOut = Mathf.Clamp(uCmd, -maxAuth, maxAuth);
                            float slew = (autoLandActive || terminalUpright) ? 18.0f : 6.0f;
                            currentTurnOutput = Mathf.MoveTowards(currentTurnOutput, targetOut, slew * Time.fixedDeltaTime);
                        }
                    }
                }

                rocket.arrowkeys.turnAxis.Value = currentTurnOutput;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("FC_FixedUpdate", "FlightComputer.FixedUpdate error", ex);
            }
        }

        static Vector2 ParseRcsDirection(string dirCode)
        {
            string code = (dirCode ?? "").Trim().ToUpperInvariant();
            float x = 0f;
            float y = 0f;

            if (code.IndexOf('A') >= 0) x -= 1f;
            if (code.IndexOf('D') >= 0) x += 1f;
            if (code.IndexOf('W') >= 0) y += 1f;
            if (code.IndexOf('S') >= 0) y -= 1f;

            if (Mathf.Approximately(x, 0f) && Mathf.Approximately(y, 0f))
                y = -1f;

            Vector2 dir = new Vector2(x, y);
            if (dir.sqrMagnitude > 1f)
                dir.Normalize();

            return dir;
        }

        static Vector2 RotateVector2(Vector2 v, float radians)
        {
            float c = Mathf.Cos(radians);
            float s = Mathf.Sin(radians);
            return new Vector2(c * v.x - s * v.y, s * v.x + c * v.y);
        }

        static string GetRcsDirShortLabel(string dirCode)
        {
            string code = (dirCode ?? "").Trim().ToUpperInvariant();
            switch (code)
            {
                case "W": return Localization.T("Maju (W)", "Forward (W)");
                case "S": return Localization.T("Mundur (S)", "Back (S)");
                case "A": return Localization.T("Kiri (A)", "Left (A)");
                case "D": return Localization.T("Kanan (D)", "Right (D)");
                default: return string.IsNullOrEmpty(code) ? "S" : code;
            }
        }

        static readonly SFS.Parts.Modules.RcsModule[] emptyRcsModules = new SFS.Parts.Modules.RcsModule[0];

        SFS.Parts.Modules.RcsModule[] GetRcsModules(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null) return emptyRcsModules;
            try
            {
                return rocket.partHolder.GetModules<SFS.Parts.Modules.RcsModule>() ?? emptyRcsModules;
            }
            catch
            {
                return emptyRcsModules;
            }
        }

        bool CalibrateRcsForDirection(Rocket rocket, Vector2 localDir, out int rcsModuleCount, out int matchedThrusters, out float angleOffsetDeg)
        {
            rcsModuleCount = 0;
            matchedThrusters = 0;
            angleOffsetDeg = 0f;

            if (rocket == null || rocket.partHolder == null || rocket.partHolder.transform == null) return false;

            SFS.Parts.Modules.RcsModule[] rcsModules = GetRcsModules(rocket);
            rcsModuleCount = rcsModules.Length;
            if (rcsModuleCount == 0) return false;

            Vector2 rocketUp = ((Vector2)rocket.partHolder.transform.up).normalized;
            if (!IsFinite(rocketUp) || rocketUp.sqrMagnitude < 0.0001f) rocketUp = Vector2.up;
            Vector2 rocketRight = new Vector2(rocketUp.y, -rocketUp.x);
            Vector2 idealWorldDir = (rocketRight * localDir.x + rocketUp * localDir.y).normalized;
            if (!IsFinite(idealWorldDir) || idealWorldDir.sqrMagnitude < 0.0001f) idealWorldDir = rocketUp;

            float closestAngle = float.MaxValue;
            Vector2 closestWorldDir = idealWorldDir;
            bool hasClosest = false;

            for (int i = 0; i < rcsModules.Length; i++)
            {
                try
                {
                    var m = rcsModules[i];
                    if (m == null || m.transform == null || m.thrusters == null) continue;
                    double thresh = IsFinite(m.directionAngleThreshold) && m.directionAngleThreshold > 1f ? m.directionAngleThreshold : 35.0;

                    for (int t = 0; t < m.thrusters.Count; t++)
                    {
                        try
                        {
                            var th = m.thrusters[t];
                            if (th == null) continue;
                            Vector2 thrustNormal = th.thrustNormal;
                            if (!IsFinite(thrustNormal) || thrustNormal.sqrMagnitude < 0.0001f) continue;

                            Vector3 lossy = m.transform.lossyScale;
                            if (!IsFinite(lossy)) continue;
                            Vector2 unscaled = new Vector2(
                                Mathf.Abs(lossy.x) > 1e-4f ? thrustNormal.x / Mathf.Abs(lossy.x) : thrustNormal.x,
                                Mathf.Abs(lossy.y) > 1e-4f ? thrustNormal.y / Mathf.Abs(lossy.y) : thrustNormal.y);
                            Vector2 tWorldDir = ((Vector2)m.transform.TransformVector(unscaled)).normalized;
                            if (!IsFinite(tWorldDir) || tWorldDir.sqrMagnitude < 0.0001f) continue;

                            float ang = Vector2.Angle(tWorldDir, idealWorldDir);
                            if (!IsFinite(ang)) continue;
                            if (ang <= thresh)
                                matchedThrusters++;

                            if (ang < closestAngle)
                            {
                                closestAngle = ang;
                                closestWorldDir = tWorldDir;
                                hasClosest = true;
                            }
                        }
                        catch { continue; }
                    }
                }
                catch { continue; }
            }

            if (matchedThrusters == 0 && hasClosest && closestAngle <= 65f)
            {
                float signed = Vector2.SignedAngle(idealWorldDir, closestWorldDir);
                if (IsFinite(signed))
                {
                    angleOffsetDeg = signed;
                    matchedThrusters = 1;
                }
            }

            return true;
        }

        IEnumerator ExecuteRcsThrust(string dirCode, float duration)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            Rocket rocket = GetControlledRocket();
            if (rocket == null || rocket.arrowkeys == null || rocket.throttle == null)
                yield break;

            duration = Mathf.Max(0.05f, duration);
            Vector2 localDir = ParseRcsDirection(dirCode);
            string dirLabel = GetRcsDirShortLabel(dirCode);

            bool prevThrottleOn = rocket.throttle.throttleOn.Value;
            float prevThrottlePercent = rocket.throttle.throttlePercent.Value;
            bool prevRcsOn = rocket.arrowkeys.rcs.Value;

            bool hasRcs = CalibrateRcsForDirection(rocket, localDir, out _, out int matchedThrusters, out float angleOffsetDeg);
            if (!hasRcs)
            {
                SafeMsgLog(Localization.T(
                    "Roket tidak punya RCS! Blok dilewati.",
                    "Rocket has no RCS! Skipping block."));
                yield break;
            }

            if (HasControlAuthorityForSelf(rocket))
            {
                rocket.throttle.throttleOn.Value = false;

                if (!rocket.arrowkeys.rcs.Value)
                    rocket.arrowkeys.rcs.Value = true;
            }

            if (currentSteering == SteeringMode.Manual && rocket.partHolder != null)
            {
                Location loc = rocket.location.Value;
                Vector2 localUp = ((Vector2)loc.position).normalized;
                Vector2 rocketUp = ((Vector2)rocket.partHolder.transform.up).normalized;
                if (localUp.sqrMagnitude > 0.0001f && rocketUp.sqrMagnitude > 0.0001f)
                {
                    rcsHoldPitchDeg = Vector2.SignedAngle(rocketUp, localUp);
                    rcsAttitudeHoldActive = true;
                }
            }
            else
            {
                rcsAttitudeHoldActive = false;
            }

            rcsLocalDir = localDir;
            rcsCalibratedAngleOffsetDeg = angleOffsetDeg;
            rcsThrustActive = true;

            if (matchedThrusters > 0)
            {
                SafeMsgLog(Localization.T(
                    $"RCS {dirLabel} ({duration:0.##} dtk) | Kalibrasi: {matchedThrusters} nozzle | Engine OFF",
                    $"RCS {dirLabel} ({duration:0.##} s) | Calibrated: {matchedThrusters} nozzle(s) | Engine OFF"));
            }
            else
            {
                SafeMsgLog(Localization.T(
                    $"RCS {dirLabel} ({duration:0.##} dtk) | Peringatan: nozzle arah ini tidak terdeteksi | Engine OFF",
                    $"RCS {dirLabel} ({duration:0.##} s) | Warning: no nozzle aligned | Engine OFF"));
            }

            float remaining = duration;
            bool firstFrame = true;
            while (remaining > 0f && rocket != null)
            {
                if (HasControlAuthorityForSelf(rocket) && rocket.throttle != null && rocket.throttle.throttleOn.Value)
                    rocket.throttle.throttleOn.Value = false;

                if (!firstFrame && (rocket.arrowkeys == null || !rocket.arrowkeys.rcs.Value))
                {
                    SafeMsgLog(Localization.T(
                        "RCS mati (bahan bakar habis / dimatikan)!",
                        "RCS shut off (out of fuel / toggled off)!"));
                    break;
                }

                if (CanUpdateDetailText())
                {
                    CurrentDetailText = Localization.T(
                        $"RCS {dirLabel} | Sisa: {remaining:0.0} dtk | Engine: OFF",
                        $"RCS {dirLabel} | Left: {remaining:0.0} s | Engine: OFF");
                }

                firstFrame = false;
                yield return null;
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                    yield break;
                remaining -= Time.deltaTime;
                rocket = GetControlledRocket();
            }

            if (HasRunBeenInvalidated(runGen, ref lastWt))
                yield break;

            bool wasAttitudeHold = rcsAttitudeHoldActive;
            ClearRcsThrustOutput(rocket);

            if (rocket != null && HasControlAuthorityForSelf(rocket))
            {
                if (wasAttitudeHold && currentSteering == SteeringMode.Manual && rocket.arrowkeys != null)
                    rocket.arrowkeys.turnAxis.Value = 0f;

                if (!prevRcsOn && rocket.arrowkeys != null)
                    rocket.arrowkeys.rcs.Value = false;

                if (rocket.throttle != null && (prevThrottleOn || prevThrottlePercent > 0.01f))
                {
                    rocket.throttle.throttlePercent.Value = prevThrottlePercent > 0.01f ? prevThrottlePercent : 1f;
                    rocket.throttle.throttleOn.Value = true;
                    SafeMsgLog(Localization.T("RCS selesai -> Engine ON", "RCS done -> Engine ON"));
                }
            }
        }

        void BuildUpcomingQueue(int gIdx, int cIdx, int sIdx, bool currentlyOnLogicHeader)
        {
            UpcomingQueue.Clear();
            UpcomingQueueIcons.Clear();
            CurrentRunningIconId = null;
            const int maxItems = 6;
            if (instanceProgramGroups == null) return;

            if (gIdx >= 0 && gIdx < instanceProgramGroups.Count)
            {
                var curGrp = instanceProgramGroups[gIdx];
                if (curGrp != null && curGrp.Commands != null && cIdx >= 0 && cIdx < curGrp.Commands.Count)
                {
                    var curCmd = curGrp.Commands[cIdx];
                    if (curCmd != null)
                    {
                        if (!currentlyOnLogicHeader && sIdx >= 0 && curCmd.SubCommands != null &&
                            sIdx < curCmd.SubCommands.Count && curCmd.SubCommands[sIdx] != null)
                        {
                            CurrentRunningIconId = curCmd.SubCommands[sIdx].GetCategoryIconId();
                        }
                        else
                        {
                            CurrentRunningIconId = curCmd.GetCategoryIconId();
                        }
                    }
                }
            }

            int startG = Mathf.Max(0, gIdx);
            for (int g = startG; g < instanceProgramGroups.Count && UpcomingQueue.Count < maxItems; g++)
            {
                var grp = instanceProgramGroups[g];
                if (grp == null || grp.Commands == null) continue;
                int startC = (g == gIdx) ? Mathf.Max(0, cIdx) : 0;

                for (int c = startC; c < grp.Commands.Count && UpcomingQueue.Count < maxItems; c++)
                {
                    var cmd = grp.Commands[c];
                    if (cmd == null) continue;

                    if (g == gIdx && c == cIdx)
                    {
                        if (currentlyOnLogicHeader && cmd.IsLogicBlock && cmd.SubCommands != null)
                        {
                            for (int s = 0; s < cmd.SubCommands.Count && UpcomingQueue.Count < maxItems; s++)
                            {
                                var sub = cmd.SubCommands[s];
                                if (sub == null) continue;
                                UpcomingQueue.Add($"· {sub.GetDisplayText()}");
                                UpcomingQueueIcons.Add(sub.GetCategoryIconId());
                            }
                        }
                        else if (sIdx >= 0 && cmd.IsLogicBlock && cmd.SubCommands != null)
                        {
                            for (int s = sIdx + 1; s < cmd.SubCommands.Count && UpcomingQueue.Count < maxItems; s++)
                            {
                                var sub = cmd.SubCommands[s];
                                if (sub == null) continue;
                                UpcomingQueue.Add($"· {sub.GetDisplayText()}");
                                UpcomingQueueIcons.Add(sub.GetCategoryIconId());
                            }
                        }
                        continue;
                    }

                    string nextLabel = (instanceProgramGroups.Count > 1 && g != gIdx)
                        ? $"{grp.Name} · {cmd.GetDisplayText()}"
                        : cmd.GetDisplayText();
                    UpcomingQueue.Add(nextLabel);
                    UpcomingQueueIcons.Add(cmd.GetCategoryIconId());
                    if (cmd.IsLogicBlock && cmd.SubCommands != null)
                    {
                        for (int s = 0; s < cmd.SubCommands.Count && UpcomingQueue.Count < maxItems; s++)
                        {
                            var sub = cmd.SubCommands[s];
                            if (sub == null) continue;
                            UpcomingQueue.Add($"  · {sub.GetDisplayText()}");
                            UpcomingQueueIcons.Add(sub.GetCategoryIconId());
                        }
                    }
                }
            }
        }

        void RefreshLandingComponentCache(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null)
            {
                cachedLandRocket = null;
                cachedLandPartCount = -1;
                cachedEngines = null;
                cachedBoosters = null;
                cachedColliders = null;
                cachedHeatModules = null;
                cachedParachutes = null;
                cachedLegParts.Clear();
                cachedLegModules.Clear();
                cachedLegModuleMargins.Clear();
                cachedMaxLegExtensionMargin = AutoLandTuning.LegDeployExtensionMarginMeters;
                cachedLegAnimDurationSec = 3.0;
                cachedRocketHeight = 18.0;
                cachedBaseWidth = 4.0;
                cachedAspectRatio = 3.5;
                cachedBaseTorque = 0.0;
                cachedRcsTorquePotential = 0.0;
                cachedTailDragArea = 2.2;
                cachedLegsFullyDeployedForDrag = false;
                return;
            }

            if (flameTriggerLayerIndex == int.MinValue)
                flameTriggerLayerIndex = LayerMask.NameToLayer("Flame Trigger");
            if (flameHeatLegacyIndex == int.MinValue)
                flameHeatLegacyIndex = LayerMask.NameToLayer("Flame Heat");

            int partCount = rocket.partHolder.parts != null ? rocket.partHolder.parts.Count : -1;
            if (rocket == cachedLandRocket && partCount == cachedLandPartCount && cachedEngines != null && cachedColliders != null)
                return;

            cachedLandRocket = rocket;
            cachedLandPartCount = partCount;
            try { cachedEngines = rocket.partHolder.GetModules<SFS.Parts.Modules.EngineModule>(); }
            catch (Exception ex) { cachedEngines = null; CompatLog.ErrorThrottled("CacheEngines", "GetModules<EngineModule> error", ex); }
            try { cachedBoosters = rocket.partHolder.GetModules<SFS.Parts.Modules.BoosterModule>(); }
            catch (Exception ex) { cachedBoosters = null; CompatLog.ErrorThrottled("CacheBoosters", "GetModules<BoosterModule> error", ex); }
            try { cachedColliders = rocket.partHolder.GetComponentsInChildren<UnityEngine.Collider2D>(true); }
            catch (Exception ex) { cachedColliders = null; CompatLog.ErrorThrottled("CacheColliders", "GetComponentsInChildren<Collider2D> error", ex); }
            try { cachedHeatModules = rocket.partHolder.GetModules<SFS.World.Drag.HeatModuleBase>(); }
            catch (Exception ex) { cachedHeatModules = null; CompatLog.ErrorThrottled("CacheHeat", "GetModules<HeatModuleBase> error", ex); }
            try { cachedParachutes = rocket.partHolder.GetModules<SFS.Parts.Modules.ParachuteModule>(); }
            catch (Exception ex) { cachedParachutes = null; CompatLog.ErrorThrottled("CacheChutes", "GetModules<ParachuteModule> error", ex); }
            cachedLegParts.Clear();
            cachedLegModules.Clear();
            cachedLegModuleMargins.Clear();
            cachedMaxLegExtensionMargin = 0.0;
            cachedLegAnimDurationSec = 0.0;

            Vector2 axisForCache = GetRocketThrustAxis(rocket);

            var parts = rocket.partHolder.parts;
            if (parts != null)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    try
                    {
                        SFS.Parts.Part part = parts[i];
                        if (part == null || part.transform == null) continue;
                        if (!IsLandingLegPart(part)) continue;

                        cachedLegParts.Add(part);

                        double rawScale = ((Vector2)part.transform.TransformVector(Vector2.down)).magnitude;
                        double axialScale = IsFinite(rawScale) ? Math.Max(0.2, Math.Min(10.0, rawScale)) : 1.0;
                        double legColSpan = MeasureCollidersSpanAlongAxis(part.GetComponentsInChildren<UnityEngine.Collider2D>(true), axisForCache);
                        if (!IsFinite(legColSpan)) legColSpan = 0.0;
                        double partMargin = Math.Max(0.35, Math.Min(25.0,
                            Math.Max(AutoLandTuning.LegDeployExtensionMarginMeters * axialScale, legColSpan * 0.55)));

                        SFS.Parts.Modules.ToggleModule[] toggles = part.GetComponentsInChildren<SFS.Parts.Modules.ToggleModule>(true);
                        if (toggles != null)
                        {
                            for (int t = 0; t < toggles.Length; t++)
                            {
                                try
                                {
                                    SFS.Parts.Modules.ToggleModule tm = toggles[t];
                                    if (tm != null && tm.state != null && !cachedLegModules.Contains(tm.state))
                                    {
                                        cachedLegModules.Add(tm.state);
                                        cachedLegModuleMargins.Add(partMargin);
                                        cachedMaxLegExtensionMargin = Math.Max(cachedMaxLegExtensionMargin, partMargin);
                                        if (IsFinite(tm.state.animationTime) && tm.state.animationTime > 0.1f)
                                            cachedLegAnimDurationSec = Math.Max(cachedLegAnimDurationSec, tm.state.animationTime);
                                    }
                                }
                                catch { continue; }
                            }
                        }

                        SFS.Parts.Modules.MoveModule[] partMoves = part.GetModules<SFS.Parts.Modules.MoveModule>();
                        if (partMoves != null)
                        {
                            for (int m = 0; m < partMoves.Length; m++)
                            {
                                try
                                {
                                    if (partMoves[m] != null && !cachedLegModules.Contains(partMoves[m]))
                                    {
                                        cachedLegModules.Add(partMoves[m]);
                                        cachedLegModuleMargins.Add(partMargin);
                                        cachedMaxLegExtensionMargin = Math.Max(cachedMaxLegExtensionMargin, partMargin);
                                        if (IsFinite(partMoves[m].animationTime) && partMoves[m].animationTime > 0.1f)
                                            cachedLegAnimDurationSec = Math.Max(cachedLegAnimDurationSec, partMoves[m].animationTime);
                                    }
                                }
                                catch { continue; }
                            }
                        }

                        SFS.Parts.Modules.MoveModule[] childMoves = part.GetComponentsInChildren<SFS.Parts.Modules.MoveModule>(true);
                        if (childMoves != null)
                        {
                            for (int m = 0; m < childMoves.Length; m++)
                            {
                                try
                                {
                                    if (childMoves[m] != null && !cachedLegModules.Contains(childMoves[m]))
                                    {
                                        cachedLegModules.Add(childMoves[m]);
                                        cachedLegModuleMargins.Add(partMargin);
                                        cachedMaxLegExtensionMargin = Math.Max(cachedMaxLegExtensionMargin, partMargin);
                                        if (IsFinite(childMoves[m].animationTime) && childMoves[m].animationTime > 0.1f)
                                            cachedLegAnimDurationSec = Math.Max(cachedLegAnimDurationSec, childMoves[m].animationTime);
                                    }
                                }
                                catch { continue; }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        CompatLog.ErrorThrottled("CachePart", "RefreshLandingComponentCache part error", ex);
                        continue;
                    }
                }
            }

            if (!IsFinite(cachedMaxLegExtensionMargin) || cachedMaxLegExtensionMargin <= 0.01)
                cachedMaxLegExtensionMargin = AutoLandTuning.LegDeployExtensionMarginMeters;
            cachedLegAnimDurationSec = (!IsFinite(cachedLegAnimDurationSec) || cachedLegAnimDurationSec <= 0.1)
                ? 3.0
                : Math.Max(1.0, Math.Min(12.0, cachedLegAnimDurationSec));

            ComputeRocketGeometryAndTorque(rocket);
            double tailDrag = ComputeSfsDragAreaForFlowDir(rocket, -axisForCache);
            cachedTailDragArea = (IsFinite(tailDrag) && tailDrag > 0.05) ? tailDrag : 2.2;
            Vector2 perpForCache = new Vector2(axisForCache.y, -axisForCache.x);
            Vector2 bellyFlowDir = cachedHeatShieldSide < 0 ? -perpForCache : perpForCache;
            double bellyDrag = ComputeSfsDragAreaForFlowDir(rocket, bellyFlowDir);
            cachedBellyDragArea = (IsFinite(bellyDrag) && bellyDrag > 0.05)
                ? Math.Max(cachedTailDragArea, bellyDrag)
                : Math.Max(cachedTailDragArea, 6.0);
            cachedLegsFullyDeployedForDrag = false;
            landHasLegs = cachedLegParts.Count > 0 || cachedLegModules.Count > 0;
        }

        double MeasureCollidersSpanAlongAxis(UnityEngine.Collider2D[] colliders, Vector2 axis)
        {
            if (colliders == null || colliders.Length == 0) return 0.0;
            Vector2 dir = axis.sqrMagnitude > 1e-4f ? axis.normalized : Vector2.up;
            float minProj = 0f;
            float maxProj = 0f;
            bool found = false;

            for (int c = 0; c < colliders.Length; c++)
            {
                try
                {
                    UnityEngine.Collider2D col = colliders[c];
                    if (col == null || col.gameObject == null || col.transform == null ||
                        !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger || IsEngineHeatCollider(col))
                        continue;

                    if (col is UnityEngine.PolygonCollider2D poly)
                    {
                        for (int p = 0; p < poly.pathCount; p++)
                        {
                            tempPolyPoints.Clear();
                            poly.GetPath(p, tempPolyPoints);
                            for (int i = 0; i < tempPolyPoints.Count; i++)
                                UpdateMinMaxProj((Vector2)poly.transform.TransformPoint(tempPolyPoints[i]), dir, ref minProj, ref maxProj, ref found);
                        }
                    }
                    else if (col is UnityEngine.BoxCollider2D box)
                    {
                        Vector2 off = box.offset;
                        Vector2 half = box.size * 0.5f;
                        for (int sx = -1; sx <= 1; sx += 2)
                            for (int sy = -1; sy <= 1; sy += 2)
                                UpdateMinMaxProj((Vector2)box.transform.TransformPoint(new Vector2(off.x + sx * half.x, off.y + sy * half.y)), dir, ref minProj, ref maxProj, ref found);
                    }
                    else if (col is UnityEngine.CircleCollider2D circle)
                    {
                        Vector2 center = (Vector2)circle.transform.TransformPoint(circle.offset);
                        Vector3 lossy = circle.transform.lossyScale;
                        float scaledRadius = circle.radius * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y));
                        float cp = Vector2.Dot(center, dir);
                        if (IsFinite(cp) && IsFinite(scaledRadius))
                        {
                            if (!found || cp - scaledRadius < minProj) minProj = cp - scaledRadius;
                            if (!found || cp + scaledRadius > maxProj) maxProj = cp + scaledRadius;
                            found = true;
                        }
                    }
                    else
                    {
                        Bounds b = col.bounds;
                        UpdateMinMaxProj(new Vector2(b.min.x, b.min.y), dir, ref minProj, ref maxProj, ref found);
                        UpdateMinMaxProj(new Vector2(b.max.x, b.min.y), dir, ref minProj, ref maxProj, ref found);
                        UpdateMinMaxProj(new Vector2(b.min.x, b.max.y), dir, ref minProj, ref maxProj, ref found);
                        UpdateMinMaxProj(new Vector2(b.max.x, b.max.y), dir, ref minProj, ref maxProj, ref found);
                    }
                }
                catch { continue; }
            }

            double span = found ? Math.Max(0.0, maxProj - minProj) : 0.0;
            return IsFinite(span) ? span : 0.0;
        }

        static void UpdateMinMaxProj(Vector2 wp, Vector2 dir, ref float minP, ref float maxP, ref bool found)
        {
            if (!IsFinite(wp)) return;
            float proj = Vector2.Dot(wp, dir);
            if (!IsFinite(proj)) return;
            if (!found || proj < minP) minP = proj;
            if (!found || proj > maxP) maxP = proj;
            found = true;
        }

        static void AccumulateBottomPerp(Vector2 wp, Vector2 axis, Vector2 perp, float bottomCut, ref float minP, ref float maxP, ref bool found)
        {
            if (!IsFinite(wp)) return;
            if (Vector2.Dot(wp, axis) <= bottomCut)
            {
                float p = Vector2.Dot(wp, perp);
                if (!IsFinite(p)) return;
                if (!found || p < minP) minP = p;
                if (!found || p > maxP) maxP = p;
                found = true;
            }
        }

        void ComputeRocketGeometryAndTorque(Rocket rocket)
        {
            cachedRocketHeight = 18.0;
            cachedBaseWidth = 4.0;
            cachedAspectRatio = 3.5;
            cachedBaseTorque = 0.0;
            cachedRcsTorquePotential = 0.0;
            if (rocket == null || rocket.partHolder == null)
                return;

            try
            {
                if (cachedColliders != null && cachedColliders.Length > 0)
                {
                    Vector2 axis = GetRocketThrustAxis(rocket);
                    Vector2 perp = new Vector2(axis.y, -axis.x);
                    float minAxis = 0f, maxAxis = 0f, minPerp = 0f, maxPerp = 0f;
                    bool foundAxis = false, foundPerp = false;

                    for (int c = 0; c < cachedColliders.Length; c++)
                    {
                        try
                        {
                            UnityEngine.Collider2D col = cachedColliders[c];
                            if (col == null || col.gameObject == null || col.transform == null ||
                                !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger || IsEngineHeatCollider(col))
                                continue;

                            if (col is UnityEngine.PolygonCollider2D poly)
                            {
                                for (int p = 0; p < poly.pathCount; p++)
                                {
                                    tempPolyPoints.Clear();
                                    poly.GetPath(p, tempPolyPoints);
                                    for (int i = 0; i < tempPolyPoints.Count; i++)
                                    {
                                        Vector2 wp = (Vector2)poly.transform.TransformPoint(tempPolyPoints[i]);
                                        UpdateMinMaxProj(wp, axis, ref minAxis, ref maxAxis, ref foundAxis);
                                        UpdateMinMaxProj(wp, perp, ref minPerp, ref maxPerp, ref foundPerp);
                                    }
                                }
                            }
                            else if (col is UnityEngine.BoxCollider2D box)
                            {
                                Vector2 off = box.offset;
                                Vector2 half = box.size * 0.5f;
                                for (int sx = -1; sx <= 1; sx += 2)
                                {
                                    for (int sy = -1; sy <= 1; sy += 2)
                                    {
                                        Vector2 wp = (Vector2)box.transform.TransformPoint(new Vector2(off.x + sx * half.x, off.y + sy * half.y));
                                        UpdateMinMaxProj(wp, axis, ref minAxis, ref maxAxis, ref foundAxis);
                                        UpdateMinMaxProj(wp, perp, ref minPerp, ref maxPerp, ref foundPerp);
                                    }
                                }
                            }
                            else if (col is UnityEngine.CircleCollider2D circle)
                            {
                                Vector2 center = (Vector2)circle.transform.TransformPoint(circle.offset);
                                Vector3 lossy = circle.transform.lossyScale;
                                float sr = circle.radius * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y));
                                float ca = Vector2.Dot(center, axis);
                                float cp = Vector2.Dot(center, perp);
                                if (IsFinite(sr) && IsFinite(ca) && IsFinite(cp))
                                {
                                    if (!foundAxis || ca - sr < minAxis) minAxis = ca - sr;
                                    if (!foundAxis || ca + sr > maxAxis) maxAxis = ca + sr;
                                    if (!foundPerp || cp - sr < minPerp) minPerp = cp - sr;
                                    if (!foundPerp || cp + sr > maxPerp) maxPerp = cp + sr;
                                    foundAxis = true;
                                    foundPerp = true;
                                }
                            }
                            else
                            {
                                Bounds b = col.bounds;
                                Vector2[] corners = new[]
                                {
                                    new Vector2(b.min.x, b.min.y), new Vector2(b.max.x, b.min.y),
                                    new Vector2(b.min.x, b.max.y), new Vector2(b.max.x, b.max.y)
                                };
                                for (int i = 0; i < 4; i++)
                                {
                                    UpdateMinMaxProj(corners[i], axis, ref minAxis, ref maxAxis, ref foundAxis);
                                    UpdateMinMaxProj(corners[i], perp, ref minPerp, ref maxPerp, ref foundPerp);
                                }
                            }
                        }
                        catch { continue; }
                    }

                    if (foundAxis && foundPerp)
                    {
                        double rawH = maxAxis - minAxis;
                        cachedRocketHeight = IsFinite(rawH) ? Math.Max(2.0, Math.Min(250.0, rawH)) : 18.0;
                        double overallWidth = IsFinite(maxPerp - minPerp) ? Math.Max(0.8, maxPerp - minPerp) : 4.0;

                        float bottomCut = minAxis + (float)Math.Max(3.5, cachedRocketHeight * 0.20);
                        float minPerpBot = 0f, maxPerpBot = 0f;
                        bool foundBot = false;

                        for (int c = 0; c < cachedColliders.Length; c++)
                        {
                            try
                            {
                                UnityEngine.Collider2D col = cachedColliders[c];
                                if (col == null || col.gameObject == null || col.transform == null ||
                                    !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger || IsEngineHeatCollider(col))
                                    continue;

                                if (col is UnityEngine.PolygonCollider2D poly)
                                {
                                    for (int p = 0; p < poly.pathCount; p++)
                                    {
                                        tempPolyPoints.Clear();
                                        poly.GetPath(p, tempPolyPoints);
                                        for (int i = 0; i < tempPolyPoints.Count; i++)
                                            AccumulateBottomPerp((Vector2)poly.transform.TransformPoint(tempPolyPoints[i]), axis, perp, bottomCut, ref minPerpBot, ref maxPerpBot, ref foundBot);
                                    }
                                }
                                else if (col is UnityEngine.BoxCollider2D box)
                                {
                                    Vector2 off = box.offset;
                                    Vector2 half = box.size * 0.5f;
                                    for (int sx = -1; sx <= 1; sx += 2)
                                        for (int sy = -1; sy <= 1; sy += 2)
                                            AccumulateBottomPerp((Vector2)box.transform.TransformPoint(new Vector2(off.x + sx * half.x, off.y + sy * half.y)), axis, perp, bottomCut, ref minPerpBot, ref maxPerpBot, ref foundBot);
                                }
                                else if (col is UnityEngine.CircleCollider2D circle)
                                {
                                    Vector2 center = (Vector2)circle.transform.TransformPoint(circle.offset);
                                    Vector3 lossy = circle.transform.lossyScale;
                                    float sr = circle.radius * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y));
                                    if (IsFinite(sr) && IsFinite(center) && Vector2.Dot(center, axis) - sr <= bottomCut)
                                    {
                                        float cp = Vector2.Dot(center, perp);
                                        if (IsFinite(cp))
                                        {
                                            if (!foundBot || cp - sr < minPerpBot) minPerpBot = cp - sr;
                                            if (!foundBot || cp + sr > maxPerpBot) maxPerpBot = cp + sr;
                                            foundBot = true;
                                        }
                                    }
                                }
                                else
                                {
                                    Bounds b = col.bounds;
                                    AccumulateBottomPerp(new Vector2(b.min.x, b.min.y), axis, perp, bottomCut, ref minPerpBot, ref maxPerpBot, ref foundBot);
                                    AccumulateBottomPerp(new Vector2(b.max.x, b.min.y), axis, perp, bottomCut, ref minPerpBot, ref maxPerpBot, ref foundBot);
                                    AccumulateBottomPerp(new Vector2(b.min.x, b.max.y), axis, perp, bottomCut, ref minPerpBot, ref maxPerpBot, ref foundBot);
                                    AccumulateBottomPerp(new Vector2(b.max.x, b.max.y), axis, perp, bottomCut, ref minPerpBot, ref maxPerpBot, ref foundBot);
                                }
                            }
                            catch { continue; }
                        }

                        double botSpan = (foundBot && IsFinite(maxPerpBot - minPerpBot)) ? (maxPerpBot - minPerpBot) : overallWidth;
                        if (botSpan < 0.5) botSpan = overallWidth;
                        cachedBaseWidth = IsFinite(botSpan) ? Math.Max(1.0, Math.Min(80.0, botSpan)) : 4.0;
                        double rawAspect = cachedRocketHeight / cachedBaseWidth;
                        cachedAspectRatio = IsFinite(rawAspect) ? Math.Max(0.5, Math.Min(15.0, rawAspect)) : 3.5;
                    }
                }
            }
            catch { }

            try
            {
                SFS.Parts.Modules.TorqueModule[] torqueMods = null;
                try { torqueMods = rocket.partHolder.GetModules<SFS.Parts.Modules.TorqueModule>(); } catch { }
                if (torqueMods != null)
                {
                    for (int i = 0; i < torqueMods.Length; i++)
                    {
                        try
                        {
                            var tm = torqueMods[i];
                            if (tm == null || tm.gameObject == null || !tm.gameObject.activeInHierarchy) continue;
                            bool isOn = tm.enabled == null || tm.enabled.Local || tm.enabled.Value;
                            if (isOn && tm.torque != null && IsFinite(tm.torque.Value))
                                cachedBaseTorque += Math.Max(0f, tm.torque.Value);
                        }
                        catch { continue; }
                    }
                }

                if (rocket.rb2d != null)
                {
                    Vector2 com = rocket.rb2d.worldCenterOfMass;
                    SFS.Parts.Modules.RcsModule[] rcsMods = null;
                    try { rcsMods = rocket.partHolder.GetModules<SFS.Parts.Modules.RcsModule>(); } catch { }
                    if (rcsMods != null && IsFinite(com))
                    {
                        for (int i = 0; i < rcsMods.Length; i++)
                        {
                            try
                            {
                                var rcs = rcsMods[i];
                                if (rcs == null || rcs.gameObject == null || rcs.transform == null || !rcs.gameObject.activeInHierarchy) continue;
                                Vector2 leverVec = (Vector2)rcs.transform.TransformPoint(rcs.thrustPosition) - com;
                                float leverMag = leverVec.magnitude;
                                if (!IsFinite(leverMag) || leverMag < 0.05f) continue;

                                double rcsTorqueSum = 0.0;
                                if (rcs.thrusters != null && rcs.thrusters.Count > 0)
                                {
                                    Vector2 tangentUnit = new Vector2(-leverVec.y / leverMag, leverVec.x / leverMag);
                                    double posSum = 0.0;
                                    double negSum = 0.0;
                                    for (int t = 0; t < rcs.thrusters.Count; t++)
                                    {
                                        try
                                        {
                                            var thr = rcs.thrusters[t];
                                            if (thr == null) continue;
                                            Vector2 wNormal = (Vector2)rcs.transform.TransformVector(thr.thrustNormal);
                                            if (!IsFinite(wNormal)) continue;
                                            double proj = Vector2.Dot(wNormal.sqrMagnitude > 1e-6f ? wNormal.normalized : wNormal, tangentUnit);
                                            if (!IsFinite(proj)) continue;
                                            if (proj > 0.1) posSum += proj;
                                            else if (proj < -0.1) negSum += -proj;
                                        }
                                        catch { continue; }
                                    }
                                    rcsTorqueSum = Math.Max(posSum, negSum);
                                }

                                double bestProj = rcsTorqueSum > 0.05 ? rcsTorqueSum : 0.85;
                                double rcsThrustVal = IsFinite(rcs.thrust) ? Math.Max(0f, rcs.thrust) : 0.0;
                                double addTorque = rcsThrustVal * 9.8 * leverMag * bestProj;
                                if (IsFinite(addTorque))
                                    cachedRcsTorquePotential += addTorque;
                            }
                            catch { continue; }
                        }
                    }

                    if (!landAngVelSeeded)
                    {
                        double rbMass = IsFinite(rocket.rb2d.mass) ? Math.Max(0.05, rocket.rb2d.mass) : 20.0;
                        double effWheel = rbMass > 200.0 ? cachedBaseTorque / Math.Pow(rbMass / 200.0, 0.35) : cachedBaseTorque;
                        double estAlpha = Math.Max(1.5, Math.Min(60.0, (effWheel / rbMass) * Mathf.Rad2Deg));
                        if (IsFinite(estAlpha))
                        {
                            landObservedAngAccelDeg = (float)estAlpha;
                            landObservedTurnRateDeg = Mathf.Clamp((float)Math.Sqrt(estAlpha * 16.0), 3.5f, 22.0f);
                        }
                    }
                }

                cachedHeatShieldSide = 0;
                if (cachedHeatModules != null && rocket.rb2d != null)
                {
                    Vector2 axisH = GetRocketThrustAxis(rocket);
                    Vector2 perpH = new Vector2(axisH.y, -axisH.x);
                    Vector2 comH = rocket.rb2d.worldCenterOfMass;
                    float shieldSideSum = 0f;
                    int sideShieldCount = 0;

                    for (int i = 0; i < cachedHeatModules.Length; i++)
                    {
                        try
                        {
                            var hm = cachedHeatModules[i];
                            if (hm == null || hm.gameObject == null || hm.transform == null ||
                                !hm.gameObject.activeInHierarchy || !hm.IsHeatShield) continue;
                            Vector2 rel = (Vector2)hm.transform.position - comH;
                            float lateralOffset = Vector2.Dot(rel, perpH);
                            float normalSide = Vector2.Dot(-(Vector2)hm.transform.up, perpH);
                            if (IsFinite(lateralOffset) && Mathf.Abs(lateralOffset) > 0.30f)
                            {
                                shieldSideSum += lateralOffset;
                                sideShieldCount++;
                            }
                            else if (IsFinite(normalSide) && Mathf.Abs(normalSide) > 0.50f)
                            {
                                shieldSideSum += normalSide;
                                sideShieldCount++;
                            }
                        }
                        catch { continue; }
                    }

                    if (sideShieldCount > 0 && Mathf.Abs(shieldSideSum) > 0.25f * sideShieldCount)
                        cachedHeatShieldSide = shieldSideSum > 0f ? 1 : -1;
                }
            }
            catch { }

            if (!IsFinite(cachedBaseTorque)) cachedBaseTorque = 0.0;
            if (!IsFinite(cachedRcsTorquePotential)) cachedRcsTorquePotential = 0.0;
        }

        static bool IsAtmosphericDragEnabled()
        {
            try
            {
                return SFS.World.SandboxSettings.main == null ||
                       SFS.World.SandboxSettings.main.settings == null ||
                       !SFS.World.SandboxSettings.main.settings.noAtmosphericDrag;
            }
            catch
            {
                return true;
            }
        }

        double ComputeSfsDragAreaForFlowDir(Rocket rocket, Vector2 flowDir)
        {
            if (rocket == null || rocket.partHolder == null)
                return 2.2;

            try
            {
                Vector2 dir = IsFinite(flowDir) && flowDir.sqrMagnitude > 1e-6f ? flowDir.normalized : Vector2.down;
                float velAngle = Mathf.Atan2(dir.y, dir.x) - Mathf.PI * 0.5f;
                Matrix2x2 worldToLocal = Matrix2x2.Angle(-velAngle);

                List<SFS.World.Drag.Surface> rawSurfaces = SFS.World.Drag.Aero_Rocket.GetDragSurfaces(rocket.partHolder, worldToLocal);
                if (rawSurfaces != null && rawSurfaces.Count > 0)
                {
                    List<SFS.World.Drag.Surface> exposed = SFS.World.Drag.AeroModule.GetExposedSurfaces(rawSurfaces);
                    double dragArea = 0.0;
                    if (exposed != null)
                    {
                        for (int i = 0; i < exposed.Count; i++)
                        {
                            try
                            {
                                Vector2 d = exposed[i].line.end - exposed[i].line.start;
                                if (IsFinite(d.x) && IsFinite(d.y) && d.x >= 0.01f)
                                {
                                    double slopeFactor = d.x / (d.x + Mathf.Abs(d.y));
                                    double add = d.x * slopeFactor;
                                    if (IsFinite(add) && add > 0.0)
                                        dragArea += add;
                                }
                            }
                            catch { continue; }
                        }
                    }

                    if (IsFinite(dragArea) && dragArea > 0.05)
                        return dragArea;
                }
            }
            catch { }

            return ComputeEffectiveDragWidth(rocket, -flowDir);
        }

        double ComputeEffectiveSfsDragFactor(Rocket rocket, bool applyOnlineCalibration = true)
        {
            if (!IsAtmosphericDragEnabled())
                return 0.0;

            bool useBellyArea = landEffectiveMode == AutoLandMode.StarshipBellyflop &&
                                (landPhase == LandingPhase.OrbitalDeorbit ||
                                 landPhase == LandingPhase.BellyflopCoast ||
                                 landPhase == LandingPhase.BellyflopGlide ||
                                 landPhase == LandingPhase.BoostbackBurn ||
                                 landPhase == LandingPhase.Coast);
            double chosenArea = useBellyArea ? cachedBellyDragArea : cachedTailDragArea;
            if (!IsFinite(chosenArea)) chosenArea = useBellyArea ? 6.0 : 2.2;
            double dragFactor = 1.5 * Math.Max(0.25, chosenArea);

            if (cachedParachutes != null)
            {
                for (int i = 0; i < cachedParachutes.Length; i++)
                {
                    try
                    {
                        SFS.Parts.Modules.ParachuteModule pm = cachedParachutes[i];
                        if (pm == null || pm.gameObject == null || !pm.gameObject.activeInHierarchy ||
                            pm.targetState == null || pm.state == null || pm.drag == null)
                            continue;

                        float target = pm.targetState.Value;
                        float st = pm.state.Value;
                        if (IsFinite(target) && IsFinite(st) &&
                            (Mathf.Approximately(target, 1f) || Mathf.Approximately(target, 2f)))
                        {
                            float dVal = pm.drag.Evaluate(st);
                            if (IsFinite(dVal) && dVal > 0f)
                                dragFactor += dVal;
                        }
                    }
                    catch { continue; }
                }
            }

            if (!applyOnlineCalibration)
                return dragFactor;

            bool isStarshipMode = landEffectiveMode == AutoLandMode.StarshipBellyflop;
            double minScale = useBellyArea
                ? AutoLandTuning.BellyflopDragScaleMin
                : (isStarshipMode ? AutoLandTuning.DragScaleMin : 0.20);
            double maxScale = useBellyArea
                ? AutoLandTuning.BellyflopDragScaleMax
                : (isStarshipMode ? AutoLandTuning.DragScaleMax : 8.0);
            double scale = IsFinite(landDragScaleFactor) ? Math.Max(minScale, Math.Min(maxScale, landDragScaleFactor)) : 1.0;
            return dragFactor * scale;
        }

        double ComputeEffectiveDragWidth(Rocket rocket, Vector2 thrustAxis)
        {
            if (rocket == null || cachedColliders == null || cachedColliders.Length == 0)
                return 2.2;

            try
            {
                Vector2 axis = IsFinite(thrustAxis) && thrustAxis.sqrMagnitude > 1e-4f ? thrustAxis.normalized : Vector2.up;
                Vector2 perp = new Vector2(axis.y, -axis.x);
                float minP = 0f;
                float maxP = 0f;
                bool found = false;

                for (int c = 0; c < cachedColliders.Length; c++)
                {
                    try
                    {
                        UnityEngine.Collider2D col = cachedColliders[c];
                        if (col == null || col.gameObject == null || col.transform == null ||
                            !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger)
                            continue;
                        if (IsEngineHeatCollider(col))
                            continue;

                        if (col is UnityEngine.PolygonCollider2D poly)
                        {
                            for (int p = 0; p < poly.pathCount; p++)
                            {
                                tempPolyPoints.Clear();
                                poly.GetPath(p, tempPolyPoints);
                                for (int i = 0; i < tempPolyPoints.Count; i++)
                                {
                                    float proj = Vector2.Dot((Vector2)poly.transform.TransformPoint(tempPolyPoints[i]), perp);
                                    if (!IsFinite(proj)) continue;
                                    if (!found || proj < minP) minP = proj;
                                    if (!found || proj > maxP) maxP = proj;
                                    found = true;
                                }
                            }
                        }
                        else if (col is UnityEngine.BoxCollider2D box)
                        {
                            Vector2 off = box.offset;
                            Vector2 half = box.size * 0.5f;
                            for (int sx = -1; sx <= 1; sx += 2)
                            {
                                for (int sy = -1; sy <= 1; sy += 2)
                                {
                                    float proj = Vector2.Dot((Vector2)box.transform.TransformPoint(new Vector2(off.x + sx * half.x, off.y + sy * half.y)), perp);
                                    if (!IsFinite(proj)) continue;
                                    if (!found || proj < minP) minP = proj;
                                    if (!found || proj > maxP) maxP = proj;
                                    found = true;
                                }
                            }
                        }
                        else
                        {
                            Bounds b = col.bounds;
                            float p0 = Vector2.Dot(new Vector2(b.min.x, b.min.y), perp);
                            float p1 = Vector2.Dot(new Vector2(b.max.x, b.min.y), perp);
                            float p2 = Vector2.Dot(new Vector2(b.min.x, b.max.y), perp);
                            float p3 = Vector2.Dot(new Vector2(b.max.x, b.max.y), perp);
                            if (IsFinite(p0) && IsFinite(p1) && IsFinite(p2) && IsFinite(p3))
                            {
                                float bMin = Mathf.Min(Mathf.Min(p0, p1), Mathf.Min(p2, p3));
                                float bMax = Mathf.Max(Mathf.Max(p0, p1), Mathf.Max(p2, p3));
                                if (!found || bMin < minP) minP = bMin;
                                if (!found || bMax > maxP) maxP = bMax;
                                found = true;
                            }
                        }
                    }
                    catch { continue; }
                }

                if (found && IsFinite(maxP - minP))
                {
                    double rawSpan = Math.Max(0.5, maxP - minP);
                    return Math.Max(1.0, Math.Min(16.0, rawSpan));
                }
            }
            catch { }

            return 2.2;
        }

        void ComputeActiveEnginePhysics(
            Rocket rocket,
            Vector2 thrustAxis,
            out double activeMaxThrustForce,
            out double activeMaxAccel,
            out double activeMaxMassFlow,
            out double effectiveExhaustVel,
            out double liveMass,
            out double availableFuelMass,
            out int activeEngineCount,
            out bool hasDisabledEngines)
        {
            activeMaxThrustForce = 0.0;
            activeMaxAccel = 0.0;
            activeMaxMassFlow = 0.0;
            effectiveExhaustVel = 0.0;
            liveMass = 10.0;
            availableFuelMass = 0.0;
            activeEngineCount = 0;
            hasDisabledEngines = false;

            if (rocket == null || rocket.rb2d == null || rocket.partHolder == null)
                return;

            RefreshLandingComponentCache(rocket);
            if (cachedEngines != null)
            {
                for (int i = 0; i < cachedEngines.Length; i++)
                {
                    if (cachedEngines[i] == null)
                    {
                        cachedLandPartCount = -1;
                        RefreshLandingComponentCache(rocket);
                        break;
                    }
                }
            }

            double rawMass = 0.0;
            try
            {
                if (rocket.mass != null)
                    rawMass = rocket.mass.GetMass();
            }
            catch { rawMass = 0.0; }
            if (!IsFinite(rawMass) || rawMass <= 0.05)
                rawMass = IsFinite(rocket.rb2d.mass) ? rocket.rb2d.mass : 10.0;
            liveMass = IsFinite(rawMass) ? Math.Max(0.05, rawMass) : 10.0;

            bool hasAnyEngines = cachedEngines != null && cachedEngines.Length > 0;
            bool hasAnyBoosters = cachedBoosters != null && cachedBoosters.Length > 0;
            if (!hasAnyEngines && !hasAnyBoosters)
                return;

            bool infiniteFuel = false;
            double ispMult = 1.0;
            try
            {
                if (SFS.World.SandboxSettings.main != null && SFS.World.SandboxSettings.main.settings != null)
                    infiniteFuel = SFS.World.SandboxSettings.main.settings.infiniteFuel;
                if (SFS.Base.worldBase != null && SFS.Base.worldBase.settings != null && SFS.Base.worldBase.settings.difficulty != null)
                {
                    double rawIspMult = SFS.Base.worldBase.settings.difficulty.IspMultiplier;
                    if (IsFinite(rawIspMult) && rawIspMult > 0.05)
                        ispMult = rawIspMult;
                }
            }
            catch { }

            tempSeenResourceModules.Clear();
            double totalForce = 0.0;
            double totalMassFlow = 0.0;
            bool anyEngineWithoutFlowSource = false;

            if (cachedEngines != null)
            {
                for (int i = 0; i < cachedEngines.Length; i++)
                {
                    try
                    {
                        SFS.Parts.Modules.EngineModule m = cachedEngines[i];
                        if (m == null || m.gameObject == null || m.transform == null || !m.gameObject.activeInHierarchy)
                            continue;

                        if (m.engineOn == null || !m.engineOn.Value)
                        {
                            hasDisabledEngines = true;
                            continue;
                        }

                        bool canFlow = true;
                        try
                        {
                            if (m.source != null)
                                canFlow = m.source.CanFlow(silentRcsLogger);
                        }
                        catch
                        {
                            canFlow = false;
                        }
                        if (!canFlow) continue;

                        Vector2 worldForce = ComputeEngineWorldForce(m, 1f);
                        if (!IsFinite(worldForce)) continue;
                        double alignedForce = Vector2.Dot(worldForce, thrustAxis);
                        if (!IsFinite(alignedForce) || alignedForce <= 0.0) continue;

                        totalForce += alignedForce;
                        activeEngineCount++;

                        if (!infiniteFuel)
                        {
                            float thrustVal = m.thrust != null ? m.thrust.Value : 0f;
                            Vector2 localDir = m.thrustNormal != null ? m.thrustNormal.Value : Vector2.up;
                            float scaleMag = (IsFinite(localDir) && localDir.sqrMagnitude > 1e-6f)
                                ? m.transform.TransformVector(localDir).magnitude
                                : 1f;
                            float ispVal = m.ISP != null ? m.ISP.Value : 0f;

                            double engMassFlow = 0.0;
                            if (IsFinite(thrustVal) && thrustVal > 0f &&
                                IsFinite(scaleMag) && scaleMag > 0f &&
                                IsFinite(ispVal) && ispVal > 0f)
                            {
                                double rawFlow = (thrustVal * scaleMag) / Math.Max(1.0, ispVal * ispMult);
                                if (IsFinite(rawFlow) && rawFlow > 0.0)
                                    engMassFlow = rawFlow;
                            }
                            totalMassFlow += engMassFlow;

                            if (m.source != null && m.source.sources != null && m.source.sources.Length > 0)
                            {
                                for (int f = 0; f < m.source.sources.Length; f++)
                                {
                                    try
                                    {
                                        var flow = m.source.sources[f];
                                        if (flow == null || flow.flowType != SFS.Parts.Modules.FlowModule.FlowType.Negative || flow.sources == null)
                                            continue;
                                        for (int s = 0; s < flow.sources.Length; s++)
                                        {
                                            try
                                            {
                                                var rm = flow.sources[s];
                                                if (rm == null) continue;
                                                var targetRm = rm.parent != null ? rm.parent : rm;
                                                if (targetRm == null) continue;
                                                if (tempSeenResourceModules.Add(targetRm))
                                                {
                                                    double resMassPerUnit = 1.0;
                                                    if (targetRm.resourceType != null)
                                                    {
                                                        double rmMass = targetRm.resourceType.resourceMass;
                                                        if (IsFinite(rmMass) && rmMass > 0.0)
                                                            resMassPerUnit = rmMass;
                                                    }
                                                    double resAmt = targetRm.ResourceAmount;
                                                    if (IsFinite(resAmt) && resAmt > 0.0)
                                                        availableFuelMass += resAmt * resMassPerUnit;
                                                }
                                            }
                                            catch { continue; }
                                        }
                                    }
                                    catch { continue; }
                                }
                            }
                            else
                            {
                                anyEngineWithoutFlowSource = true;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        CompatLog.ErrorThrottled("EnginePhys", "ComputeActiveEnginePhysics engine error", ex);
                        continue;
                    }
                }
            }

            if (cachedBoosters != null)
            {
                bool allowCheats = false;
                try { allowCheats = SFS.Base.worldBase != null && SFS.Base.worldBase.AllowsCheats; } catch { }

                for (int i = 0; i < cachedBoosters.Length; i++)
                {
                    try
                    {
                        SFS.Parts.Modules.BoosterModule bm = cachedBoosters[i];
                        if (bm == null || bm.gameObject == null || bm.transform == null || !bm.gameObject.activeInHierarchy)
                            continue;

                        bool primed = bm.boosterPrimed != null && bm.boosterPrimed.Value;
                        bool throttled = bm.throttle_Out != null && IsFinite(bm.throttle_Out.Value) && bm.throttle_Out.Value > 0.01f;
                        float fuelP = (bm.fuelPercent != null && IsFinite(bm.fuelPercent.Value)) ? bm.fuelPercent.Value : 1f;
                        if ((!primed && !throttled) || fuelP <= 0.0001f)
                            continue;

                        Vector2 localThrust = bm.thrustVector != null ? bm.thrustVector.Value : Vector2.zero;
                        if (!IsFinite(localThrust) || localThrust.sqrMagnitude < 1e-6f)
                            continue;

                        Vector2 rawForce = localThrust * 9.8f;
                        Vector2 worldForce = allowCheats
                            ? (Vector2)bm.transform.TransformVector(rawForce)
                            : Transform_Utility.TransformVectorUnscaled(bm.transform, rawForce);
                        if (!IsFinite(worldForce)) continue;

                        double alignedForce = Vector2.Dot(worldForce, thrustAxis);
                        if (!IsFinite(alignedForce) || alignedForce <= 0.0) continue;

                        totalForce += alignedForce;
                        activeEngineCount++;

                        if (!infiniteFuel)
                        {
                            float ispVal = bm.ISP != null ? bm.ISP.Value : 0f;
                            if (IsFinite(ispVal) && ispVal > 0f)
                            {
                                double scaleMag = bm.transform.TransformVector(localThrust).magnitude;
                                double bMdot = (IsFinite(scaleMag) && scaleMag > 0.0)
                                    ? scaleMag / Math.Max(1.0, ispVal * ispMult)
                                    : 0.0;
                                if (IsFinite(bMdot) && bMdot > 0.0)
                                    totalMassFlow += bMdot;
                            }

                            if (bm.wetMass != null && IsFinite(bm.wetMass.Value) && bm.wetMass.Value > 0f)
                            {
                                float dryPct = (bm.dryMassPercent != null && IsFinite(bm.dryMassPercent.Value))
                                    ? Mathf.Clamp01(bm.dryMassPercent.Value)
                                    : 0.1f;
                                double bFuel = bm.wetMass.Value * (1.0 - dryPct) * Mathf.Clamp01(fuelP);
                                if (IsFinite(bFuel) && bFuel > 0.0)
                                    availableFuelMass += bFuel;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        CompatLog.ErrorThrottled("BoosterPhys", "ComputeActiveEnginePhysics booster error", ex);
                        continue;
                    }
                }
            }

            if (!infiniteFuel && anyEngineWithoutFlowSource && availableFuelMass <= 0.0 && rocket.resources != null)
            {
                try
                {
                    var groups = rocket.resources.globalGroups != null && rocket.resources.globalGroups.Length > 0
                        ? rocket.resources.globalGroups
                        : rocket.resources.localGroups;
                    if (groups != null)
                    {
                        for (int i = 0; i < groups.Length; i++)
                        {
                            try
                            {
                                var rm = groups[i];
                                if (rm == null) continue;
                                var targetRm = rm.parent != null ? rm.parent : rm;
                                if (targetRm == null) continue;
                                if (tempSeenResourceModules.Add(targetRm))
                                {
                                    double resMassPerUnit = 1.0;
                                    if (targetRm.resourceType != null)
                                    {
                                        double rmMass = targetRm.resourceType.resourceMass;
                                        if (IsFinite(rmMass) && rmMass > 0.0)
                                            resMassPerUnit = rmMass;
                                    }
                                    double resAmt = targetRm.ResourceAmount;
                                    if (IsFinite(resAmt) && resAmt > 0.0)
                                        availableFuelMass += resAmt * resMassPerUnit;
                                }
                            }
                            catch { continue; }
                        }
                    }
                }
                catch { }
            }

            if (IsFinite(totalForce) && totalForce > 0.0)
            {
                activeMaxThrustForce = totalForce;
                double rawAccel = totalForce / liveMass;
                activeMaxAccel = IsFinite(rawAccel) ? Math.Min(250.0, rawAccel) : 0.0;
                activeMaxMassFlow = IsFinite(totalMassFlow) && totalMassFlow > 0.0 ? totalMassFlow : 0.0;
                double rawVe = activeMaxMassFlow > 1e-6 ? (totalForce / activeMaxMassFlow) : 0.0;
                effectiveExhaustVel = IsFinite(rawVe) && rawVe > 0.0 ? rawVe : 0.0;
                if (infiniteFuel)
                    availableFuelMass = Math.Max(0.0, liveMass * 0.5);
                else if (!IsFinite(availableFuelMass) || availableFuelMass < 0.0)
                    availableFuelMass = 0.0;
            }
        }

        static void UpdateMinProj(Vector2 worldPoint, Vector2 comWorld, Vector2 localUp, ref float minProj, ref bool found)
        {
            if (!IsFinite(worldPoint)) return;
            float proj = Vector2.Dot(worldPoint - comWorld, localUp);
            if (!IsFinite(proj)) return;
            if (!found || proj < minProj)
            {
                minProj = proj;
                found = true;
            }
        }

        double GetLandingLegExtensionReserve(double trueAglEstimate)
        {
            if (!landHasLegs) return 0.0;

            double reserve = 0.0;
            for (int i = 0; i < cachedLegModules.Count; i++)
            {
                try
                {
                    SFS.Parts.Modules.MoveModule mm = cachedLegModules[i];
                    if (mm == null || mm.targetTime == null || mm.time == null) continue;
                    if (IsFinite(mm.targetTime.Value) && IsFinite(mm.time.Value) && mm.targetTime.Value >= 0.5f)
                    {
                        float prog = Mathf.Clamp01(mm.time.Value);
                        if (prog < 0.98f)
                        {
                            double legMargin = i < cachedLegModuleMargins.Count
                                ? cachedLegModuleMargins[i]
                                : cachedMaxLegExtensionMargin;
                            if (!IsFinite(legMargin)) legMargin = AutoLandTuning.LegDeployExtensionMarginMeters;
                            double rem = (1.0 - prog) * legMargin;
                            if (IsFinite(rem) && rem > reserve) reserve = rem;
                        }
                    }
                }
                catch { continue; }
            }

            if (reserve <= 0.0 && !landLegsDeployed)
                reserve = IsFinite(cachedMaxLegExtensionMargin) ? cachedMaxLegExtensionMargin : AutoLandTuning.LegDeployExtensionMarginMeters;

            return IsFinite(reserve) ? reserve : 0.0;
        }

        bool IsEngineHeatCollider(UnityEngine.Collider2D col)
        {
            if (col == null || col.gameObject == null || col.transform == null) return false;
            try
            {
                int layer = col.gameObject.layer;
                if ((flameTriggerLayerIndex >= 0 && layer == flameTriggerLayerIndex) ||
                    (flameHeatLegacyIndex >= 0 && layer == flameHeatLegacyIndex))
                    return true;

                if (cachedEngines != null)
                {
                    for (int e = 0; e < cachedEngines.Length; e++)
                    {
                        try
                        {
                            SFS.Parts.Modules.EngineModule em = cachedEngines[e];
                            if (em != null && em.heatHolder != null &&
                                (col.gameObject == em.heatHolder || col.transform.IsChildOf(em.heatHolder.transform)))
                                return true;
                        }
                        catch { continue; }
                    }
                }

                string goName = col.gameObject.name;
                return !string.IsNullOrEmpty(goName) &&
                       (goName.IndexOf("Flame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        goName.IndexOf("Heat", StringComparison.OrdinalIgnoreCase) >= 0);
            }
            catch
            {
                return false;
            }
        }

        double ComputeLowestPointOffset(Rocket rocket, Vector2 localUp, double comAboveRef = 9999.0)
        {
            if (rocket == null || rocket.rb2d == null || rocket.partHolder == null)
                return 3.0;

            if (comAboveRef > 2500.0 && landLastLowestOffsetTime > -900f && (Time.unscaledTime - landLastLowestOffsetTime) < 0.50f)
                return landCachedLowestOffset;

            RefreshLandingComponentCache(rocket);
            if (cachedColliders == null || cachedColliders.Length == 0)
                return 3.0;

            try
            {
                Vector2 comWorld = rocket.rb2d.worldCenterOfMass;
                if (!IsFinite(comWorld) || !IsFinite(localUp)) return 3.0;
                float minProj = 0f;
                bool found = false;

                for (int c = 0; c < cachedColliders.Length; c++)
                {
                    try
                    {
                        UnityEngine.Collider2D col = cachedColliders[c];
                        if (col == null || col.gameObject == null || col.transform == null ||
                            !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger)
                            continue;

                        if (IsEngineHeatCollider(col))
                            continue;

                        if (col is UnityEngine.PolygonCollider2D poly)
                        {
                            int pathCount = poly.pathCount;
                            for (int p = 0; p < pathCount; p++)
                            {
                                tempPolyPoints.Clear();
                                poly.GetPath(p, tempPolyPoints);
                                for (int i = 0; i < tempPolyPoints.Count; i++)
                                {
                                    Vector2 wp = (Vector2)poly.transform.TransformPoint(tempPolyPoints[i]);
                                    UpdateMinProj(wp, comWorld, localUp, ref minProj, ref found);
                                }
                            }
                        }
                        else if (col is UnityEngine.BoxCollider2D box)
                        {
                            Vector2 off = box.offset;
                            Vector2 half = box.size * 0.5f;
                            UpdateMinProj((Vector2)box.transform.TransformPoint(new Vector2(off.x - half.x, off.y - half.y)), comWorld, localUp, ref minProj, ref found);
                            UpdateMinProj((Vector2)box.transform.TransformPoint(new Vector2(off.x + half.x, off.y - half.y)), comWorld, localUp, ref minProj, ref found);
                            UpdateMinProj((Vector2)box.transform.TransformPoint(new Vector2(off.x - half.x, off.y + half.y)), comWorld, localUp, ref minProj, ref found);
                            UpdateMinProj((Vector2)box.transform.TransformPoint(new Vector2(off.x + half.x, off.y + half.y)), comWorld, localUp, ref minProj, ref found);
                        }
                        else if (col is UnityEngine.CircleCollider2D circle)
                        {
                            Vector2 center = (Vector2)circle.transform.TransformPoint(circle.offset);
                            Vector3 lossy = circle.transform.lossyScale;
                            float scaledRadius = circle.radius * Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y));
                            float proj = Vector2.Dot(center - comWorld, localUp) - scaledRadius;
                            if (IsFinite(proj) && (!found || proj < minProj))
                            {
                                minProj = proj;
                                found = true;
                            }
                        }
                        else
                        {
                            Bounds b = col.bounds;
                            UpdateMinProj(new Vector2(b.min.x, b.min.y), comWorld, localUp, ref minProj, ref found);
                            UpdateMinProj(new Vector2(b.max.x, b.min.y), comWorld, localUp, ref minProj, ref found);
                            UpdateMinProj(new Vector2(b.min.x, b.max.y), comWorld, localUp, ref minProj, ref found);
                            UpdateMinProj(new Vector2(b.max.x, b.max.y), comWorld, localUp, ref minProj, ref found);
                        }
                    }
                    catch { continue; }
                }

                if (found && IsFinite(minProj))
                {
                    double clampedOffset = Mathf.Clamp(-minProj, 0.5f, 300.0f);
                    double aglEst = Math.Max(0.0, comAboveRef - clampedOffset);
                    double legReserve = GetLandingLegExtensionReserve(aglEst);
                    double totalOff = clampedOffset + legReserve;
                    double result = IsFinite(totalOff) ? totalOff : 3.0;
                    landCachedLowestOffset = result;
                    landLastLowestOffsetTime = Time.unscaledTime;
                    return result;
                }
            }
            catch { }

            return 3.0;
        }

        static bool ContainsLegToken(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("landing leg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("landingleg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("landing_leg", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("landing gear", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("landinggear", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("landing_gear", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("vertical leg", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool ContainsNonLegExclusion(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("parachute", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("solar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("engine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("separator", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("fairing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("wheel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("docking", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("heat shield", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("heatshield", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsLandingLegPart(SFS.Parts.Part part)
        {
            if (part == null) return false;

            string pName = part.name ?? "";
            string dispName = "";
            try
            {
                string partDisplay = part.GetDisplayName();
                if (!string.IsNullOrEmpty(partDisplay))
                    dispName = partDisplay;
                else if (part.displayName != null)
                    dispName = (string)part.displayName.Field ?? "";
            }
            catch { }

            if (ContainsNonLegExclusion(pName) || ContainsNonLegExclusion(dispName))
                return false;

            if (ContainsLegToken(pName) || ContainsLegToken(dispName))
                return true;

            try
            {
                if (SFS.Translations.Loc.main != null)
                {
                    string locLegName = (string)SFS.Translations.Loc.main.Landing_Leg_Name ?? "";
                    if (!string.IsNullOrEmpty(locLegName) &&
                        ((!string.IsNullOrEmpty(dispName) && dispName.Equals(locLegName, StringComparison.OrdinalIgnoreCase)) ||
                         pName.IndexOf(locLegName, StringComparison.OrdinalIgnoreCase) >= 0))
                        return true;

                    string locLegExpanded = (string)SFS.Translations.Loc.main.Landing_Leg_Expanded ?? "";
                    SFS.Parts.Modules.ToggleModule[] toggles = part.GetComponentsInChildren<SFS.Parts.Modules.ToggleModule>(true);
                    if (toggles != null)
                    {
                        for (int i = 0; i < toggles.Length; i++)
                        {
                            try
                            {
                                var tm = toggles[i];
                                if (tm == null || tm.label == null) continue;
                                string labelText = (string)tm.label.Field ?? "";
                                if (!string.IsNullOrEmpty(locLegExpanded) &&
                                    labelText.Equals(locLegExpanded, StringComparison.OrdinalIgnoreCase))
                                    return true;
                                if (ContainsLegToken(labelText))
                                    return true;
                            }
                            catch { continue; }
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        static bool IsLegPartAlreadyDeployed(SFS.Parts.Part part)
        {
            if (part == null) return false;
            bool hasMove = false;

            try
            {
                var toggles = part.GetComponentsInChildren<SFS.Parts.Modules.ToggleModule>(true);
                if (toggles != null)
                {
                    for (int i = 0; i < toggles.Length; i++)
                    {
                        try
                        {
                            var mm = toggles[i] != null ? toggles[i].state : null;
                            if (mm == null || mm.targetTime == null) continue;
                            hasMove = true;
                            if (IsFinite(mm.targetTime.Value) && mm.targetTime.Value < 0.5f)
                                return false;
                        }
                        catch { continue; }
                    }
                }

                var moves = part.GetComponentsInChildren<SFS.Parts.Modules.MoveModule>(true);
                if (moves != null)
                {
                    for (int i = 0; i < moves.Length; i++)
                    {
                        try
                        {
                            var mm = moves[i];
                            if (mm == null || mm.targetTime == null) continue;
                            hasMove = true;
                            if (IsFinite(mm.targetTime.Value) && mm.targetTime.Value < 0.5f)
                                return false;
                        }
                        catch { continue; }
                    }
                }
            }
            catch { return false; }

            return hasMove;
        }

        void DeployLandingLegs(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null)
                return;

            RefreshLandingComponentCache(rocket);
            int newlyDeployed = 0;

            SFS.Parts.UsePartData.SharedData sharedData = new SFS.Parts.UsePartData.SharedData(true);

            for (int i = 0; i < cachedLegParts.Count; i++)
            {
                try
                {
                    SFS.Parts.Part legPart = cachedLegParts[i];
                    if (legPart == null) continue;

                    if (IsLegPartAlreadyDeployed(legPart))
                        continue;

                    try
                    {
                        if (legPart.onPartUsed != null && legPart.onPartUsed.GetPersistentEventCount() > 0)
                        {
                            SFS.Parts.UsePartData useData = new SFS.Parts.UsePartData(sharedData, null);
                            legPart.onPartUsed.Invoke(useData);
                        }
                    }
                    catch { }

                    var moves = legPart.GetComponentsInChildren<SFS.Parts.Modules.MoveModule>(true);
                    if (moves != null)
                    {
                        for (int m = 0; m < moves.Length; m++)
                        {
                            try
                            {
                                SFS.Parts.Modules.MoveModule mm = moves[m];
                                if (mm == null) continue;
                                if (mm.targetTime != null && IsFinite(mm.targetTime.Value) && mm.targetTime.Value < 0.5f)
                                    mm.Activate();
                                mm.enabled = true;
                            }
                            catch { continue; }
                        }
                    }

                    newlyDeployed++;
                }
                catch (Exception ex)
                {
                    CompatLog.ErrorThrottled("DeployLegPart", "DeployLandingLegs part error", ex);
                    continue;
                }
            }

            try
            {
                sharedData.onPostPartsActivation?.Invoke();
            }
            catch { }

            for (int i = 0; i < cachedLegModules.Count; i++)
            {
                try
                {
                    SFS.Parts.Modules.MoveModule mm = cachedLegModules[i];
                    if (mm == null || mm.targetTime == null) continue;

                    if (IsFinite(mm.targetTime.Value) && mm.targetTime.Value < 0.5f)
                    {
                        mm.Activate();
                        mm.enabled = true;
                        newlyDeployed++;
                    }
                    else if (mm.time != null && IsFinite(mm.time.Value) && mm.time.Value < 0.99f)
                    {
                        mm.enabled = true;
                    }
                }
                catch { continue; }
            }

            landHasLegs = cachedLegParts.Count > 0 || cachedLegModules.Count > 0;
            landLegsDeployed = true;

            if (newlyDeployed > 0)
            {
                SafeMsgLog(Localization.T(
                    "Landing leg dibuka!",
                    "Landing legs deployed!"));
            }
        }

        void MaintainLandingLegAnimation(Rocket rocket)
        {
            if (!landLegsDeployed || cachedLegModules.Count == 0) return;

            bool allFinished = true;
            for (int i = 0; i < cachedLegModules.Count; i++)
            {
                try
                {
                    SFS.Parts.Modules.MoveModule mm = cachedLegModules[i];
                    if (mm == null || mm.targetTime == null || mm.time == null) continue;
                    if (IsFinite(mm.targetTime.Value) && IsFinite(mm.time.Value) &&
                        mm.targetTime.Value >= 0.5f && mm.time.Value < 0.99f)
                    {
                        allFinished = false;
                        if (!mm.enabled)
                            mm.enabled = true;
                    }
                }
                catch { continue; }
            }

            if (allFinished && !cachedLegsFullyDeployedForDrag && rocket != null)
            {
                cachedLegsFullyDeployedForDrag = true;
                ComputeRocketGeometryAndTorque(rocket);
                Vector2 axisForDrag = GetRocketThrustAxis(rocket);
                double tailDrag = ComputeSfsDragAreaForFlowDir(rocket, -axisForDrag);
                cachedTailDragArea = (IsFinite(tailDrag) && tailDrag > 0.05) ? tailDrag : 2.2;
                Vector2 perpForDrag = new Vector2(axisForDrag.y, -axisForDrag.x);
                Vector2 bellyFlowDir = cachedHeatShieldSide < 0 ? -perpForDrag : perpForDrag;
                double bellyDrag = ComputeSfsDragAreaForFlowDir(rocket, bellyFlowDir);
                cachedBellyDragArea = (IsFinite(bellyDrag) && bellyDrag > 0.05)
                    ? Math.Max(cachedTailDragArea, bellyDrag)
                    : Math.Max(cachedTailDragArea, 6.0);
                landDragScaleFactor = 1.0 + (landDragScaleFactor - 1.0) * 0.5;
            }
        }

        static bool IsRocketOnSurface(Rocket rocket)
        {
            if (rocket == null) return false;
            if (rocketIsOnSurfaceFn != null)
                return rocketIsOnSurfaceFn(rocket);
            if (rocketOnSurfaceProp == null) return false;
            try
            {
                return (bool)rocketOnSurfaceProp.GetValue(rocket, null);
            }
            catch
            {
                return false;
            }
        }

        IEnumerator WaitForActiveRocket(float maxWaitSeconds = 5f)
        {
            if ((IsProbeLinked || hadInitialBoundProbe) && BoundProbePart == null)
                yield break;

            float elapsed = 0f;
            bool loggedWaitWarn = false;
            bool loggedSingleRocketDiag = false;
            while (GetControlledRocket() == null && elapsed < maxWaitSeconds)
            {
                if ((IsProbeLinked || hadInitialBoundProbe) && BoundProbePart == null)
                    yield break;

                elapsed += Time.unscaledDeltaTime;
                if (elapsed > 1.5f)
                {
                    if (CanUpdateDetailText())
                    {
                        CurrentDetailText = Localization.T("Menunggu roket aktif...", "Waiting for active rocket...");
                        if (FlightMonitorUI.IsBoundTo(this))
                            FlightMonitorUI.RefreshDisplay();
                    }
                    if (!loggedWaitWarn)
                    {
                        loggedWaitWarn = true;
                        Debug.LogWarning("[SFSFlightProgram] Waiting for controlled rocket");
                    }
                }
                if (elapsed > 2.5f && !loggedSingleRocketDiag)
                {
                    loggedSingleRocketDiag = true;
                    try
                    {
                        if (GameManager.main != null && GameManager.main.rockets != null && GameManager.main.rockets.Count == 1)
                        {
                            Rocket candidate = GameManager.main.rockets[0];
                            string rName = candidate != null
                                ? (!string.IsNullOrEmpty(candidate.rocketName) ? candidate.rocketName : candidate.name)
                                : "null";
                            int pCount = (candidate != null && candidate.partHolder != null && candidate.partHolder.parts != null)
                                ? candidate.partHolder.parts.Count
                                : -1;
                            Debug.LogWarning($"[SFSFlightProgram] Diagnostic: GameManager.main.rockets.Count == 1 ('{rName}', {pCount} parts) while controlled rocket is unbound.");
                        }
                    }
                    catch { }
                }
                yield return null;
            }
        }

        IEnumerator ExecuteSmoothPitchByAltitude(float startAlt, float endAlt, float startPitch, float endPitch)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            smoothStartAlt = startAlt;
            smoothEndAlt = endAlt;
            smoothStartPitch = startPitch;
            smoothEndPitch = endPitch;
            currentSteering = SteeringMode.SmoothPitchAlt;

            SafeMsgLog($"Smooth Pitch: {startAlt:0}m->{endAlt:0}m ({startPitch:0.#}°->{endPitch:0.#}°)");

            bool climbing = endAlt >= startAlt;
            bool hasPrevAlt = false;
            double prevAlt = 0.0;
            while (true)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt))
                    yield break;

                Rocket rocket = GetControlledRocket();
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt))
                        yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                }

                double alt = rocket.location.Value.Height;
                if (CanUpdateDetailText())
                {
                    TryComputeDesiredPitch(rocket, out float curPitch, out float desiredPitch);
                    CurrentDetailText = $"Alt: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(endAlt)} | {curPitch:0.#}°->{desiredPitch:0.#}°";
                }

                bool crossed = hasPrevAlt && (climbing ? (prevAlt < endAlt && alt >= endAlt) : (prevAlt > endAlt && alt <= endAlt));
                if (crossed || (climbing ? (alt >= endAlt) : (alt <= endAlt)))
                    break;

                prevAlt = alt;
                hasPrevAlt = true;
                yield return null;
            }

            if (HasRunBeenInvalidated(runGen, ref lastWt))
                yield break;

            targetFixedPitch = endPitch;
            currentSteering = SteeringMode.FixedPitch;
        }

        void SetRocketThrottle(Rocket rocket, float value)
        {
            if (rocket == null || rocket.throttle == null || !HasControlAuthorityForSelf(rocket)) return;
            float clamped = Mathf.Clamp01(value);
            rocket.throttle.throttlePercent.Value = clamped;
            rocket.throttle.throttleOn.Value = clamped > 0.004f;
        }

        void MaybeDeployLandingLegs(
            Rocket rocket,
            double trueAGL,
            double vr,
            double vDown,
            double totalSpeed,
            double g,
            bool hasAtmo,
            double burnTriggerAlt,
            double adaptiveTerminalAlt,
            bool inBurn)
        {
            if (landLegsDeployed || rocket == null) return;
            if (!IsFinite(trueAGL) || !IsFinite(vDown) || !IsFinite(g) || !IsFinite(vr) || !IsFinite(totalSpeed))
                return;

            try
            {
                double denom = inBurn
                    ? Math.Max(1.0, vDown + landTouchdownSpeed)
                    : Math.Max(0.5, vDown);
                double tti = inBurn
                    ? (2.0 * trueAGL) / denom
                    : trueAGL / denom;

                double baseAnimTime = Math.Max(AutoLandTuning.LegDeployTimeToImpact, cachedLegAnimDurationSec + 2.0);
                double heightBonus = Math.Max(0.0, (cachedRocketHeight - AutoLandTuning.ReferenceRocketHeight) * 0.04);
                double lowGravScale = Math.Max(1.0, Math.Min(1.8, Math.Sqrt(9.8 / Math.Max(0.5, g))));
                double adaptiveLegTti = Math.Min(14.0, (baseAnimTime + heightBonus) * lowGravScale);
                double adaptiveLegMinAlt = Math.Max(
                    AutoLandTuning.LegDeployMinAlt,
                    Math.Min(320.0, Math.Max(cachedRocketHeight * 3.5, adaptiveTerminalAlt * 1.6 + cachedRocketHeight * 1.5)));
                double adaptiveLegMaxAlt = Math.Max(
                    AutoLandTuning.LegDeployMaxAlt,
                    Math.Min(480.0, Math.Max(adaptiveLegMinAlt + 60.0, burnTriggerAlt * 0.90)));
                bool holdForFastAtmo = hasAtmo && !inBurn &&
                                       totalSpeed > AutoLandTuning.LegHighSpeedAtmoHoldMs &&
                                       trueAGL > Math.Max(180.0, adaptiveLegMinAlt);

                if (vr < -0.5 && trueAGL <= adaptiveLegMaxAlt && !holdForFastAtmo &&
                    (tti <= adaptiveLegTti || trueAGL <= adaptiveLegMinAlt))
                {
                    DeployLandingLegs(rocket);
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("MaybeDeployLegs", "MaybeDeployLandingLegs error", ex);
            }
        }

        void EnforceAutoLandTimewarpGuard(Rocket rocket)
        {
            if (!autoLandActive || landCompleted || rocket == null || SFS.World.WorldTime.main == null)
                return;

            if (landEffectiveMode == AutoLandMode.StarshipBellyflop)
            {
                StepStarshipTimewarpGuard(rocket, false);
                return;
            }

            if (landPhase == LandingPhase.BoostbackBurn ||
                landPhase == LandingPhase.EntryBurn ||
                landPhase == LandingPhase.LandingBurn ||
                landPhase == LandingPhase.TerminalAlignment ||
                landPhase == LandingPhase.TouchdownSettle)
            {
                var wt = SFS.World.WorldTime.main;
                if (!wt.realtimePhysics.Value || wt.timewarpSpeed > 3.01)
                {
                    try
                    {
                        if (FlightComputerManager.ShouldClampTimewarpToPhysics3x())
                        {
                            DualFlightTimewarpPatch.SyncPhysicsWarpIndex(wt, 3.0);
                            wt.SetState(3.0, true, false);
                        }
                        else
                        {
                            wt.StopTimewarp(false);
                        }
                    }
                    catch { }
                    landDerivInitialized = false;
                    landVertDerivSeeded = false;
                    landPrevVelSeeded = false;
                    landUnpoweredAtmoTimer = 0f;
                }
            }
        }

        void StepUnloadedBackgroundAutoLandWatchdog(Rocket rocket)
        {
            if (rocket == null || !autoLandActive || landCompleted)
                return;

            if (landIsCatchMode)
            {
                if (landCatchIsStarship && landEffectiveMode == AutoLandMode.StarshipBellyflop)
                    StepUnloadedBackgroundStarshipCatchWatchdog(rocket);
                else if (NeedsBackgroundPhysicsKeepAliveForSelf())
                    MultiRocketPhysicsPatch.EnsureLoaderLoaded(rocket);
                return;
            }

            if (landEffectiveMode == AutoLandMode.StarshipBellyflop)
            {
                StepUnloadedBackgroundStarshipWatchdog(rocket);
            }
            else if (NeedsBackgroundPhysicsKeepAliveForSelf())
            {
                MultiRocketPhysicsPatch.EnsureLoaderLoaded(rocket);
            }
        }

        void OnReloadedFromBackgroundRails(Rocket rocket)
        {
            wasUnloadedBackgroundRails = false;
            cachedLandRocket = null;
            cachedLandPartCount = -1;
            cachedRcsCheckRocket = null;
            cachedRcsPartCount = -1;
            landBallisticCacheValid = false;
            landStarshipProbeValid = false;
            landDerivInitialized = false;
            landVertDerivSeeded = false;
            landPredErrDerivSeeded = false;
            if (landEffectiveMode == AutoLandMode.StarshipBellyflop && rocket != null)
                LogStarshipBackgroundRailsState(rocket, true);
        }

        void StepAutoLandUpdate(Rocket rocket)
        {
            if (!autoLandActive || landCompleted || rocket == null)
                return;

            if (landIsCatchMode)
            {
                if (landCatchIsStarship && landEffectiveMode == AutoLandMode.StarshipBellyflop)
                {
                    bool allowStepUp = IsPlayerFocusedRocket(rocket) && !FlightComputerManager.AnyOtherComputerNeedsRealtime(this);
                    StepStarshipCatchTimewarpGuard(rocket, allowStepUp);
                    return;
                }
                StepSuperHeavyCatchUpdate(rocket);
                return;
            }

            if (landEffectiveMode == AutoLandMode.StarshipBellyflop)
            {
                bool allowStepUp = IsPlayerFocusedRocket(rocket) && !FlightComputerManager.AnyOtherComputerNeedsRealtime(this);
                StepStarshipTimewarpGuard(rocket, allowStepUp);
                return;
            }

            StepBoosterAutoLandUpdate(rocket);
        }

        void StepAutoLandPhysics(Rocket rocket)
        {
            if (!autoLandActive || landCompleted || rocket == null)
                return;

            if (landIsCatchMode)
            {
                if (landCatchIsStarship && landEffectiveMode == AutoLandMode.StarshipBellyflop)
                {
                    StepStarshipCatchPhysics(rocket);
                    return;
                }
                StepSuperHeavyCatchPhysics(rocket);
                return;
            }

            if (landEffectiveMode == AutoLandMode.StarshipBellyflop)
            {
                StepStarshipBellyflopPhysics(rocket);
                return;
            }

            StepBoosterAutoLandPhysics(rocket);
        }

        IEnumerator ExecuteAutoLand(string landmarkQuery, float touchdownSpeed, AutoLandMode mode = AutoLandMode.Normal)
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            ResetAutoLandState();
            landRequestedMode = mode;
            landEffectiveMode = mode;

            yield return StartCoroutine(WaitForActiveRocket(5f));
            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
            Rocket rocket = GetControlledRocket();
            if (rocket == null) yield break;

            if (!TryApplyPreselectedOrObjectWaypointOnExecuteAutoLand(rocket, landmarkQuery))
            {
                SfsReflectionHelper.TryResolveLandmark(
                    rocket,
                    landmarkQuery,
                    launchpadAngleRad,
                    launchPlanetName,
                    launchpadCaptured,
                    out landResolvedName,
                    out landTargetAngleRad,
                    out landTargetTerrainHeight);
            }

            SFS.WorldBase.Planet startPlanet = rocket.location != null ? rocket.location.Value.planet : null;
            SfsReflectionHelper.GetPlanetAtmosphereInfo(startPlanet, out bool startHasAtmo, out _);
            if (landRequestedMode == AutoLandMode.StarshipBellyflop && !startHasAtmo && !landVacuumFallbackLogged)
            {
                landEffectiveMode = AutoLandMode.Normal;
                landVacuumFallbackLogged = true;
                SafeMsgLog(Localization.T(
                    "Bellyflop butuh atmosfer -> otomatis pakai Normal Landing.",
                    "Bellyflop needs atmosphere -> auto-switched to Normal Landing."));
            }

            landTouchdownSpeed = touchdownSpeed > 0.1f
                ? Mathf.Clamp(touchdownSpeed, AutoLandTuning.MinTouchdownSpeed, AutoLandTuning.MaxTouchdownSpeed)
                : AutoLandTuning.DefaultTouchdownSpeed;

            RefreshLandingComponentCache(rocket);
            autoLandActive = true;

            string modeTag = landEffectiveMode == AutoLandMode.StarshipBellyflop ? " [Bellyflop]" : "";
            SafeMsgLog(Localization.T(
                $"Auto-Land{modeTag} -> Target: {landResolvedName}",
                $"Auto-Land{modeTag} -> Target: {landResolvedName}"));

            while (autoLandActive)
            {
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null)
                    {
                        if (!landCompleted)
                            ResetAutoLandState();
                        break;
                    }
                }

                yield return null;
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                rocket = GetControlledRocket();
            }
        }

        static readonly List<SFS.Parts.Modules.ResourceModule> staticTempDirectResourceModules = new List<SFS.Parts.Modules.ResourceModule>(16);
        static readonly HashSet<SFS.Parts.Modules.ResourceModule> staticTempSeenResourceModules = new HashSet<SFS.Parts.Modules.ResourceModule>();

        public static float GetRocketFuelPercentStatic(Rocket rocket, bool stageTankOnly)
        {
            return ComputeRocketFuelPercentInternal(rocket, stageTankOnly, staticTempDirectResourceModules, staticTempSeenResourceModules);
        }

        float GetRocketFuelPercent(Rocket rocket, bool stageTankOnly)
        {
            return ComputeRocketFuelPercentInternal(rocket, stageTankOnly, tempDirectResourceModules, tempSeenResourceModules);
        }

        static float ComputeRocketFuelPercentInternal(
            Rocket rocket,
            bool stageTankOnly,
            List<SFS.Parts.Modules.ResourceModule> directBuf,
            HashSet<SFS.Parts.Modules.ResourceModule> seenBuf)
        {
            if (rocket == null) return 0f;

            try
            {
                if (rocket.resources != null)
                {
                    if (!stageTankOnly && TryComputePercentFromModules(rocket.resources.globalGroups, false, out float globalPct))
                        return globalPct;

                    if (TryComputePercentFromModules(rocket.resources.localGroups, stageTankOnly, out float localPct))
                        return localPct;
                }

                if (rocket.partHolder != null)
                {
                    SFS.Parts.Modules.ResourceModule[] modules = null;
                    try { modules = rocket.partHolder.GetModules<SFS.Parts.Modules.ResourceModule>(); } catch { modules = null; }
                    if (modules != null && modules.Length > 0)
                    {
                        directBuf.Clear();
                        seenBuf.Clear();

                        for (int i = 0; i < modules.Length; i++)
                        {
                            try
                            {
                                var m = modules[i];
                                if (m == null) continue;
                                var target = m.parent != null ? m.parent : m;
                                if (target != null && seenBuf.Add(target))
                                    directBuf.Add(target);
                            }
                            catch { continue; }
                        }

                        if (TryComputePercentFromModules(directBuf, stageTankOnly, out float directPct))
                        {
                            directBuf.Clear();
                            seenBuf.Clear();
                            return directPct;
                        }
                        directBuf.Clear();
                        seenBuf.Clear();
                    }

                    SFS.Parts.Modules.BoosterModule[] boosters = null;
                    try { boosters = rocket.partHolder.GetModules<SFS.Parts.Modules.BoosterModule>(); } catch { boosters = null; }
                    if (boosters != null && boosters.Length > 0)
                    {
                        double bMassSum = 0.0;
                        double bCapSum = 0.0;
                        double lowestB = 100.0;
                        bool foundB = false;
                        for (int i = 0; i < boosters.Length; i++)
                        {
                            try
                            {
                                var bm = boosters[i];
                                if (bm == null || bm.fuelPercent == null || !IsFinite(bm.fuelPercent.Value)) continue;
                                float pct01 = Mathf.Clamp01(bm.fuelPercent.Value);
                                double cap = (bm.wetMass != null && IsFinite(bm.wetMass.Value) && bm.wetMass.Value > 0f)
                                    ? bm.wetMass.Value
                                    : 1.0;
                                double rmMult = (bm.resourceType != null && IsFinite(bm.resourceType.resourceMass) && bm.resourceType.resourceMass > 0.0)
                                    ? bm.resourceType.resourceMass
                                    : 1.0;
                                cap *= rmMult;
                                bMassSum += cap * pct01;
                                bCapSum += cap;
                                double p100 = pct01 * 100.0;
                                if (p100 < lowestB) lowestB = p100;
                                foundB = true;
                            }
                            catch { continue; }
                        }
                        if (foundB)
                        {
                            if (stageTankOnly)
                                return Mathf.Clamp((float)lowestB, 0f, 100f);
                            if (bCapSum > 0.0001)
                                return Mathf.Clamp((float)((bMassSum / bCapSum) * 100.0), 0f, 100f);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("GetRocketFuelPercent", "GetRocketFuelPercent error", ex);
            }

            return 0f;
        }

        static bool TryComputePercentFromModules(IList<SFS.Parts.Modules.ResourceModule> modules, bool takeLowestTank, out float percentResult)
        {
            percentResult = 0f;
            if (modules == null || modules.Count == 0) return false;

            double totalAmount = 0;
            double totalCapacity = 0;
            double lowestPercent = 100.0;
            bool foundAny = false;

            for (int i = 0; i < modules.Count; i++)
            {
                try
                {
                    var item = modules[i];
                    if (item == null) continue;
                    if (TryReadResourceModule(item, out double amt, out double cap, out double directPct))
                    {
                        double pct100 = cap > 0.0001 ? (amt / cap) * 100.0 : directPct * 100.0;
                        if (!IsFinite(pct100)) continue;
                        pct100 = Math.Max(0.0, Math.Min(100.0, pct100));

                        double resMassPerUnit = 1.0;
                        if (item.resourceType != null)
                        {
                            double rmMass = item.resourceType.resourceMass;
                            if (IsFinite(rmMass) && rmMass > 0.0)
                                resMassPerUnit = rmMass;
                        }

                        foundAny = true;
                        if (cap > 0.0001 && IsFinite(amt) && IsFinite(cap))
                        {
                            totalAmount += Math.Max(0.0, amt) * resMassPerUnit;
                            totalCapacity += cap * resMassPerUnit;
                        }
                        else if (IsFinite(directPct))
                        {
                            totalAmount += Math.Max(0.0, Math.Min(1.0, directPct)) * resMassPerUnit;
                            totalCapacity += resMassPerUnit;
                        }

                        if (pct100 < lowestPercent)
                            lowestPercent = pct100;
                    }
                }
                catch { continue; }
            }

            if (!foundAny) return false;

            if (takeLowestTank)
            {
                percentResult = IsFinite(lowestPercent) ? Mathf.Clamp((float)lowestPercent, 0f, 100f) : 0f;
                return true;
            }

            if (totalCapacity > 0.0001 && IsFinite(totalAmount) && IsFinite(totalCapacity))
            {
                double res = (totalAmount / totalCapacity) * 100.0;
                percentResult = IsFinite(res) ? Mathf.Clamp((float)res, 0f, 100f) : 0f;
                return true;
            }

            return false;
        }

        static bool TryReadResourceModule(SFS.Parts.Modules.ResourceModule rm, out double amount, out double capacity, out double directPercent01)
        {
            amount = 0;
            capacity = 0;
            directPercent01 = 0;
            if (rm == null) return false;

            try
            {
                bool hasPct = !object.ReferenceEquals(rm.resourcePercent, null) && IsFinite(rm.resourcePercent.Value);
                if (hasPct) directPercent01 = Math.Max(0.0, Math.Min(1.0, rm.resourcePercent.Value));

                capacity = rm.TotalResourceCapacity;
                amount = rm.ResourceAmount;
                bool hasCap = IsFinite(capacity) && capacity > 0.0001;
                bool hasAmt = IsFinite(amount) && amount >= 0.0;

                if (hasCap)
                {
                    if (!hasAmt && hasPct)
                        amount = capacity * directPercent01;
                    return hasAmt || hasPct;
                }

                bool hasWet = !object.ReferenceEquals(rm.wetMass, null) && IsFinite(rm.wetMass.Value) && rm.wetMass.Value > 0.0001;
                if (hasWet && hasPct)
                {
                    double wet = rm.wetMass.Value;
                    bool hasDry = !object.ReferenceEquals(rm.dryMassPercent, null) && IsFinite(rm.dryMassPercent.Value);
                    double usable = hasDry ? wet * Math.Max(0.01, 1.0 - rm.dryMassPercent.Value) : wet;
                    if (IsFinite(usable) && usable > 0.0)
                    {
                        capacity = usable;
                        amount = usable * directPercent01;
                        return true;
                    }
                }

                if (hasPct)
                {
                    capacity = 1.0;
                    amount = directPercent01;
                    return true;
                }
            }
            catch { return false; }

            return false;
        }

        List<Component> GetRocketPartsList(Rocket rocket, out float minX, out float minY)
        {
            minX = float.MaxValue;
            minY = float.MaxValue;
            List<Component> liveParts = new List<Component>();
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return liveParts;

            var parts = rocket.partHolder.parts;
            for (int i = 0; i < parts.Count; i++)
            {
                try
                {
                    var p = parts[i];
                    if (p == null || p.transform == null) continue;
                    liveParts.Add(p);
                    Vector3 pos = p.transform.localPosition;
                    if (IsFinite(pos))
                    {
                        if (pos.x < minX) minX = pos.x;
                        if (pos.y < minY) minY = pos.y;
                    }
                }
                catch { continue; }
            }

            if (minX == float.MaxValue) minX = 0f;
            if (minY == float.MaxValue) minY = 0f;
            return liveParts;
        }

        void MatchCommandParts(FlightCommand cmd, List<Component> liveParts, float minX, float minY)
        {
            if (cmd == null || (cmd.Type != CommandType.ActivateParts && cmd.Type != CommandType.MechazillaTowerLink) || cmd.TargetParts == null || liveParts == null) return;

            List<Component> matched = new List<Component>();
            foreach (var sig in cmd.TargetParts)
            {
                if (sig == null) continue;
                try
                {
                    string sigNorm = NormalizePartName(sig.PartName);
                    if (string.IsNullOrEmpty(sigNorm)) continue;

                    Component bestMatch = null;
                    float bestDist = 0.6f;

                    foreach (var lp in liveParts)
                    {
                        try
                        {
                            if (lp == null || lp.transform == null || matched.Contains(lp)) continue;
                            string lpNorm = NormalizePartName(lp.name);
                            if (!string.Equals(lpNorm, sigNorm, StringComparison.OrdinalIgnoreCase)) continue;

                            Vector3 pos = lp.transform.localPosition;
                            if (!IsFinite(pos)) continue;
                            float dx = (pos.x - minX) - sig.RelX;
                            float dy = (pos.y - minY) - sig.RelY;
                            float dist = Mathf.Sqrt(dx * dx + dy * dy);

                            if (IsFinite(dist) && dist < bestDist)
                            {
                                bestDist = dist;
                                bestMatch = lp;
                            }
                        }
                        catch { continue; }
                    }

                    if (bestMatch != null)
                        matched.Add(bestMatch);
                }
                catch { continue; }
            }

            resolvedPartTargets[cmd] = matched;
        }

        void ResolvePartTargetsOnLaunchpad(Rocket rocket)
        {
            resolvedPartTargets.Clear();
            if (rocket == null || instanceProgramGroups == null) return;
            try
            {
                List<Component> liveParts = GetRocketPartsList(rocket, out float minX, out float minY);
                if (liveParts.Count == 0) return;

                foreach (var grp in instanceProgramGroups)
                {
                    if (grp == null || grp.Commands == null) continue;
                    ResolveCommandListParts(grp.Commands, liveParts, minX, minY);
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("ResolvePartTargets", "ResolvePartTargetsOnLaunchpad error", ex);
            }
        }

        void RevalidateOrResolvePartTargetsAfterSeparation(Rocket rocket)
        {
            if (rocket == null || instanceProgramGroups == null) return;
            try
            {
                List<Component> liveParts = GetRocketPartsList(rocket, out float minX, out float minY);
                if (liveParts.Count == 0) return;

                HashSet<Component> liveSet = new HashSet<Component>(liveParts);
                foreach (var grp in instanceProgramGroups)
                {
                    if (grp == null || grp.Commands == null) continue;
                    RevalidateCommandListParts(grp.Commands, liveParts, liveSet, minX, minY);
                }
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("RevalidatePartTargets", "RevalidateOrResolvePartTargetsAfterSeparation error", ex);
            }
        }

        void RevalidateCommandListParts(
            List<FlightCommand> commands,
            List<Component> liveParts,
            HashSet<Component> liveSet,
            float minX,
            float minY)
        {
            if (commands == null) return;
            for (int i = 0; i < commands.Count; i++)
            {
                FlightCommand cmd = commands[i];
                if (cmd == null) continue;

                if ((cmd.Type == CommandType.ActivateParts || cmd.Type == CommandType.MechazillaTowerLink) && cmd.TargetParts != null && cmd.TargetParts.Count > 0)
                {
                    if (resolvedPartTargets.TryGetValue(cmd, out List<Component> existing) && existing != null)
                    {
                        List<Component> kept = new List<Component>();
                        for (int k = 0; k < existing.Count; k++)
                        {
                            Component c = existing[k];
                            if (c != null && liveSet.Contains(c))
                                kept.Add(c);
                        }

                        if (kept.Count > 0)
                            resolvedPartTargets[cmd] = kept;
                        else
                            MatchCommandParts(cmd, liveParts, minX, minY);
                    }
                    else
                    {
                        MatchCommandParts(cmd, liveParts, minX, minY);
                    }
                }

                if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
                    RevalidateCommandListParts(cmd.SubCommands, liveParts, liveSet, minX, minY);
            }
        }

        void ResolveSingleCommandParts(FlightCommand cmd, Rocket rocket)
        {
            List<Component> liveParts = GetRocketPartsList(rocket, out float minX, out float minY);
            if (liveParts.Count == 0) return;
            MatchCommandParts(cmd, liveParts, minX, minY);
        }

        void ResolveCommandListParts(List<FlightCommand> commands, List<Component> liveParts, float minX, float minY)
        {
            if (commands == null) return;

            foreach (var cmd in commands)
            {
                MatchCommandParts(cmd, liveParts, minX, minY);
                if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
                    ResolveCommandListParts(cmd.SubCommands, liveParts, minX, minY);
            }
        }

        IEnumerator WaitUntilReachApoapsis()
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            isPassiveOrbitWaiting = false;
            try
            {
                Rocket rocket = GetControlledRocket();
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                }

                SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out double alt, out double ap, out double pe, out double vr);

                if (vr <= 0 && !double.IsInfinity(ap) && (ap - alt) > 150.0)
                {
                    bool hasPrevClimb = false;
                    double prevClimbVr = vr;
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                        if (rocket == null)
                        {
                            isPassiveOrbitWaiting = false;
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) yield break;
                        }

                        SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                        isPassiveOrbitWaiting = !double.IsInfinity(ap) && (ap - alt) > 500.0;
                        if (CanUpdateDetailText())
                            CurrentDetailText = Localization.T(
                                $"Menunggu naik ke Ap ({SfsReflectionHelper.FormatMeters(ap)})",
                                $"Waiting to climb to Ap ({SfsReflectionHelper.FormatMeters(ap)})");
                        if (vr > 0.5 || (hasPrevClimb && prevClimbVr <= 0.0 && vr > 0.0)) break;
                        prevClimbVr = vr;
                        hasPrevClimb = true;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                }

                bool hasPrev = false;
                double prevVr = vr;
                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                    if (rocket == null)
                    {
                        isPassiveOrbitWaiting = false;
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket == null) yield break;
                    }

                    SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                    isPassiveOrbitWaiting = !double.IsInfinity(ap) && (ap - alt) > 500.0 && Math.Abs(vr) > 15.0;
                    if (CanUpdateDetailText())
                        CurrentDetailText = Localization.T(
                            $"Menuju Ap: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(ap)}",
                            $"To Ap: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(ap)}");
                    if (vr <= 0.0 || (hasPrev && prevVr > 0.0 && vr <= 0.0)) break;
                    prevVr = vr;
                    hasPrev = true;
                    yield return null;
                    rocket = GetControlledRocket();
                }

                isPassiveOrbitWaiting = false;
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                yield return StartCoroutine(DropTimewarpOnceAndYield());
            }
            finally
            {
                isPassiveOrbitWaiting = false;
            }
        }

        IEnumerator WaitUntilReachPeriapsis()
        {
            int runGen = programRunGeneration;
            double lastWt = GetCurrentWorldTime();
            isPassiveOrbitWaiting = false;
            try
            {
                Rocket rocket = GetControlledRocket();
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                    rocket = GetControlledRocket();
                    if (rocket == null) yield break;
                }

                SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out double alt, out double ap, out double pe, out double vr);

                if (vr >= 0 && (alt - pe) > 150.0)
                {
                    bool hasPrevDesc = false;
                    double prevDescVr = vr;
                    while (true)
                    {
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                        if (rocket == null)
                        {
                            isPassiveOrbitWaiting = false;
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                            rocket = GetControlledRocket();
                            if (rocket == null) yield break;
                        }

                        SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                        isPassiveOrbitWaiting = (alt - pe) > 500.0;
                        if (CanUpdateDetailText())
                            CurrentDetailText = Localization.T(
                                $"Menunggu turun ke Pe ({SfsReflectionHelper.FormatMeters(pe)})",
                                $"Waiting to descend to Pe ({SfsReflectionHelper.FormatMeters(pe)})");
                        if (vr < -0.5 || (hasPrevDesc && prevDescVr >= 0.0 && vr < 0.0)) break;
                        prevDescVr = vr;
                        hasPrevDesc = true;
                        yield return null;
                        rocket = GetControlledRocket();
                    }
                }

                bool hasPrev = false;
                double prevVr = vr;
                while (true)
                {
                    if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;

                    if (rocket == null)
                    {
                        isPassiveOrbitWaiting = false;
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                        rocket = GetControlledRocket();
                        if (rocket == null) yield break;
                    }

                    SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                    isPassiveOrbitWaiting = (alt - pe) > 500.0 && Math.Abs(vr) > 15.0;
                    if (CanUpdateDetailText())
                        CurrentDetailText = Localization.T(
                            $"Menuju Pe: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(pe)}",
                            $"To Pe: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(pe)}");
                    if (vr >= 0.0 || (hasPrev && prevVr < 0.0 && vr >= 0.0)) break;
                    prevVr = vr;
                    hasPrev = true;
                    yield return null;
                    rocket = GetControlledRocket();
                }

                isPassiveOrbitWaiting = false;
                if (HasRunBeenInvalidated(runGen, ref lastWt)) yield break;
                yield return StartCoroutine(DropTimewarpOnceAndYield());
            }
            finally
            {
                isPassiveOrbitWaiting = false;
            }
        }
    }
}