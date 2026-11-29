using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using ModLoader;
using ModLoader.Helpers;
using SFS.UI;
using SFS.UI.ModGUI;
using SFS.World;
using UnityEngine;
using Type = SFS.UI.ModGUI.Type;
using Button = SFS.UI.ModGUI.Button;

namespace SFSFlightProgram
{
    // 1. Sistem Bahasa (Bahasa Indonesia & English)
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

    // 2. Pembaca Mouse & Scroll Wheel Langsung (Cached Delegates + Reflection Fallback)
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

        public static Vector2 MousePosition
        {
            get
            {
                Init();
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
            if (getMouseBtnDownFn != null) return getMouseBtnDownFn(btn);
            return getMouseBtnDown != null && (bool)getMouseBtnDown.Invoke(null, new object[] { btn });
        }

        public static bool GetMouseHeld(int btn = 0)
        {
            Init();
            if (getMouseBtnFn != null) return getMouseBtnFn(btn);
            return getMouseBtn != null && (bool)getMouseBtn.Invoke(null, new object[] { btn });
        }

        public static bool GetMouseUp(int btn = 0)
        {
            Init();
            if (getMouseBtnUpFn != null) return getMouseBtnUpFn(btn);
            return getMouseBtnUp != null && (bool)getMouseBtnUp.Invoke(null, new object[] { btn });
        }
    }

    // 3. Data Penanda Part yang Diklik di Build Mode
    public class PartTargetSignature
    {
        public string PartName;
        public float RelX;
        public float RelY;
        public Component BuildPartRef;
    }

    // 4. Jenis Blok Perintah ala Vizzy
    public enum CommandType
    {
        SetThrottle,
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
        WhenFuelBelow,
        WhenStageFuelBelow,
        IfFuelBelow,
        WhenAltitudeAbove,
        WhenAltitudeBelow,
        WhenApoapsisAbove,
        WhenPeriapsisAbove,
        WhenReachApoapsis,
        WhenReachPeriapsis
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

        public bool IsLogicBlock =>
            Type == CommandType.WhenFuelBelow ||
            Type == CommandType.WhenStageFuelBelow ||
            Type == CommandType.IfFuelBelow ||
            Type == CommandType.WhenAltitudeAbove ||
            Type == CommandType.WhenAltitudeBelow ||
            Type == CommandType.WhenApoapsisAbove ||
            Type == CommandType.WhenPeriapsisAbove ||
            Type == CommandType.WhenReachApoapsis ||
            Type == CommandType.WhenReachPeriapsis;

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

        public string GetDisplayText()
        {
            switch (Type)
            {
                case CommandType.SetThrottle:
                    return Localization.T(
                        $"[MESIN] Throttle {(int)(Value * 100)}%",
                        $"[ENGINE] Throttle {(int)(Value * 100)}%");
                case CommandType.WaitSeconds:
                    return Localization.T(
                        $"[WAKTU] Wait {Value:0.##} detik",
                        $"[TIME] Wait {Value:0.##} sec");
                case CommandType.ActivateStage:
                    return "[STAGE] Activate Next Stage";
                case CommandType.ActivateParts:
                    return FormatPartsSummary();
                case CommandType.LockPitch:
                    string sign = Value > 0 ? "+" : "";
                    return Localization.T(
                        $"[PITCH] Lock Sudut {sign}{Value:0.#}°",
                        $"[PITCH] Lock Angle {sign}{Value:0.#}°");
                case CommandType.SmoothPitchByAltitude:
                    string s1 = Value3 > 0 ? "+" : "";
                    string s2 = Value4 > 0 ? "+" : "";
                    return $"[SMOOTH] {FormatAltShort(Value)}->{FormatAltShort(Value2)}: {s1}{Value3:0.#}°->{s2}{Value4:0.#}°";
                case CommandType.LockPrograde:
                    return "[PITCH] Lock Prograde";
                case CommandType.LockRetrograde:
                    return "[PITCH] Lock Retrograde";
                case CommandType.UnlockSteering:
                    return "[PITCH] Unlock (Manual)";
                case CommandType.AutoLandLandmark:
                    string lm = string.IsNullOrWhiteSpace(TextParam) ? "Launchpad" : TextParam.Trim();
                    float td = Value > 0.1f ? Value : 2.5f;
                    return $"[LAND] {lm} ({td:0.#} m/s)";
                case CommandType.SetRcsState:
                    return Value >= 0.5f
                        ? Localization.T("[RCS] Nyalakan RCS (ON)", "[RCS] Turn RCS ON")
                        : Localization.T("[RCS] Matikan RCS (OFF)", "[RCS] Turn RCS OFF");
                case CommandType.RcsThrust:
                    string rcsDir = FormatRcsDirectionLabel(TextParam);
                    return Localization.T($"[RCS] {rcsDir} {Value:0.##} dtk", $"[RCS] {rcsDir} {Value:0.##} s");
                case CommandType.WaitAltitudeAbove:
                    return $"[ORBIT] Wait Alt >= {Value:0} m";
                case CommandType.WaitAltitudeBelow:
                    return $"[ORBIT] Wait Alt <= {Value:0} m";
                case CommandType.WaitApoapsisAbove:
                    return $"[ORBIT] Wait Ap >= {Value:0} m";
                case CommandType.WaitPeriapsisAbove:
                    return $"[ORBIT] Wait Pe >= {Value:0} m";
                case CommandType.WaitReachApoapsis:
                    return Localization.T("[ORBIT] Wait Tiba di Apoapsis", "[ORBIT] Wait Reach Apoapsis");
                case CommandType.WaitReachPeriapsis:
                    return Localization.T("[ORBIT] Wait Tiba di Periapsis", "[ORBIT] Wait Reach Periapsis");
                case CommandType.WhenFuelBelow:
                    return $"[WHEN] Total Fuel <= {Value:0.#}% ({SubCommands.Count} sub)";
                case CommandType.WhenStageFuelBelow:
                    return $"[WHEN] Stage Fuel <= {Value:0.#}% ({SubCommands.Count} sub)";
                case CommandType.IfFuelBelow:
                    return $"[IF] Fuel <= {Value:0.#}% ({SubCommands.Count} sub)";
                case CommandType.WhenAltitudeAbove:
                    return $"[WHEN] Alt >= {Value:0} m ({SubCommands.Count} sub)";
                case CommandType.WhenAltitudeBelow:
                    return $"[WHEN] Alt <= {Value:0} m ({SubCommands.Count} sub)";
                case CommandType.WhenApoapsisAbove:
                    return $"[WHEN] Ap >= {Value:0} m ({SubCommands.Count} sub)";
                case CommandType.WhenPeriapsisAbove:
                    return $"[WHEN] Pe >= {Value:0} m ({SubCommands.Count} sub)";
                case CommandType.WhenReachApoapsis:
                    return Localization.T(
                        $"[WHEN] Tiba di Apoapsis ({SubCommands.Count} sub)",
                        $"[WHEN] At Apoapsis ({SubCommands.Count} sub)");
                case CommandType.WhenReachPeriapsis:
                    return Localization.T(
                        $"[WHEN] Tiba di Periapsis ({SubCommands.Count} sub)",
                        $"[WHEN] At Periapsis ({SubCommands.Count} sub)");
                default:
                    return Localization.T("[BLOK]", "[BLOCK]");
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
                return $"{m / 1000f:0.#}km";
            return $"{m:0}m";
        }

        public string GetShortTitle()
        {
            switch (Type)
            {
                case CommandType.WhenFuelBelow: return $"WHEN Fuel <= {Value:0.#}%";
                case CommandType.WhenStageFuelBelow: return $"WHEN Stage <= {Value:0.#}%";
                case CommandType.IfFuelBelow: return $"IF Fuel <= {Value:0.#}%";
                case CommandType.WhenAltitudeAbove: return $"WHEN Alt >= {Value:0} m";
                case CommandType.WhenAltitudeBelow: return $"WHEN Alt <= {Value:0} m";
                case CommandType.WhenApoapsisAbove: return $"WHEN Ap >= {Value:0} m";
                case CommandType.WhenPeriapsisAbove: return $"WHEN Pe >= {Value:0} m";
                case CommandType.WhenReachApoapsis: return Localization.T("WHEN Tiba di Apoapsis", "WHEN At Apoapsis");
                case CommandType.WhenReachPeriapsis: return Localization.T("WHEN Tiba di Periapsis", "WHEN At Periapsis");
                default: return GetDisplayText();
            }
        }

        string FormatPartsSummary()
        {
            if (TargetParts == null || TargetParts.Count == 0)
                return Localization.T("[STAGE PART] (Kosong)", "[STAGE PART] (Empty)");

            string firstName = TargetParts[0].PartName.Replace("(Clone)", "").Trim();
            if (TargetParts.Count == 1)
                return $"[STAGE PART] {firstName}";

            bool allSame = true;
            for (int i = 1; i < TargetParts.Count; i++)
            {
                if (TargetParts[i].PartName != TargetParts[0].PartName)
                {
                    allSame = false;
                    break;
                }
            }

            if (allSame)
                return $"[STAGE PART] {TargetParts.Count}x {firstName}";

            return Localization.T(
                $"[STAGE PART] {TargetParts.Count} Part ({firstName}...)",
                $"[STAGE PART] {TargetParts.Count} Parts ({firstName}...)");
        }
    }

    // 5. Struktur Group untuk Mengelompokkan Blok Program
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

    // 6. Penyimpanan Program dari Build Mode ke Flight Mode
    public static class ProgramStorage
    {
        public static string CurrentProgramName = "SuperHeavy_Program";
        public static List<CommandGroup> Groups = new List<CommandGroup>();

        public static void EnsureDefaultGroup()
        {
            if (Groups.Count == 0)
                Groups.Add(new CommandGroup("Launch"));
        }

        public static int GetTotalCommandCount()
        {
            int count = 0;
            foreach (var g in Groups)
            {
                foreach (var c in g.Commands)
                {
                    count++;
                    if (c.SubCommands != null)
                        count += c.SubCommands.Count;
                }
            }
            return count;
        }
    }

    // 7. Manajer Save & Load Program ke File XML Permanen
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
                    names.Add(Path.GetFileNameWithoutExtension(f));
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

        public static bool LoadProgram(string programName)
        {
            try
            {
                string path = Path.Combine(SaveDirectory, SanitizeFileName(programName) + ".xml");
                if (!File.Exists(path)) return false;

                XDocument doc = XDocument.Load(path);
                XElement root = doc.Root;
                if (root == null) return false;

                List<CommandGroup> loadedGroups = new List<CommandGroup>();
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
                    loadedGroups.Add(grp);
                }

                ProgramStorage.Groups = loadedGroups;
                ProgramStorage.EnsureDefaultGroup();
                ProgramStorage.CurrentProgramName = SanitizeFileName(programName);
                RebindBuildPartReferences();
                return true;
            }
            catch
            {
                return false;
            }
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
            if (cmds == null) return;
            foreach (var cmd in cmds)
            {
                if (cmd.TargetParts != null)
                {
                    foreach (var sig in cmd.TargetParts)
                    {
                        Component best = null;
                        float bestDist = 0.6f;
                        foreach (var bp in buildParts)
                        {
                            if (bp == null || bp.name != sig.PartName) continue;
                            Vector3 pos = bp.transform.localPosition;
                            float dx = (pos.x - minX) - sig.RelX;
                            float dy = (pos.y - minY) - sig.RelY;
                            float dist = Mathf.Sqrt(dx * dx + dy * dy);
                            if (dist < bestDist)
                            {
                                bestDist = dist;
                                best = bp;
                            }
                        }
                        sig.BuildPartRef = best;
                    }
                }
                if (cmd.SubCommands != null && cmd.SubCommands.Count > 0)
                    RebindCommandList(cmd.SubCommands, buildParts, minX, minY);
            }
        }
    }

    // 8. Helper Kalkulasi Orbit, Landmark Planet & Build Parts (Typed API)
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
            if (abs >= 1000000.0)
                return $"{meters / 1000.0:0.0} km";
            if (abs >= 1000.0)
                return $"{meters / 1000.0:0.00} km";
            return $"{meters:0} m";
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
            if (!string.IsNullOrEmpty(planet.codeName))
                return planet.codeName;
            try
            {
                if (planet.DisplayName != null)
                {
                    string disp = (string)planet.DisplayName;
                    if (!string.IsNullOrEmpty(disp))
                        return disp;
                }
            }
            catch { }
            return planet.ToString();
        }

        public static double GetPlanetGravityAtRadius(SFS.WorldBase.Planet planet, double r, double planetRadius)
        {
            if (planet == null) return 9.8;
            try
            {
                double gAtR = planet.GetGravity(r);
                if (!double.IsNaN(gAtR) && !double.IsInfinity(gAtR) && gAtR > 0.0)
                    return gAtR;

                if (planet.data != null && planet.data.basics != null && planet.data.basics.gravity > 0.0)
                {
                    double ratio = planetRadius / Math.Max(1.0, r);
                    return planet.data.basics.gravity * ratio * ratio;
                }
            }
            catch { }
            return 9.8;
        }

        public static double GetTerrainHeightAtAngle(SFS.WorldBase.Planet planet, double angleRadians)
        {
            if (planet == null) return 0.0;
            try
            {
                double h = planet.GetTerrainHeightAtAngle(angleRadians, true);
                if (!double.IsNaN(h) && !double.IsInfinity(h))
                    return Math.Max(0.0, h);
            }
            catch { }
            return 0.0;
        }

        public static void GetPlanetAtmosphereInfo(SFS.WorldBase.Planet planet, out bool hasAtmosphere, out double atmosphereHeight)
        {
            hasAtmosphere = false;
            atmosphereHeight = 0.0;
            if (planet == null) return;
            try
            {
                hasAtmosphere = planet.HasAtmospherePhysics;
                double atmoH = planet.AtmosphereHeightPhysics;
                if (!double.IsNaN(atmoH) && !double.IsInfinity(atmoH) && atmoH > 0.0)
                    atmosphereHeight = atmoH;
            }
            catch { }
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

                        if (!string.IsNullOrEmpty(lmName) && seen.Add(lmName))
                        {
                            list.Add(new LandmarkInfo
                            {
                                Name = lmName,
                                AngleRadians = lm.data.Center * Math.PI / 180.0
                            });
                        }
                    }
                }

                if (planet.data != null && planet.data.landmarks != null)
                {
                    var dataList = planet.data.landmarks;
                    for (int i = 0; i < dataList.Count; i++)
                    {
                        var ld = dataList[i];
                        if (ld == null) continue;
                        string lmName = (ld.name ?? "").Trim();
                        if (!string.IsNullOrEmpty(lmName) && seen.Add(lmName))
                        {
                            list.Add(new LandmarkInfo
                            {
                                Name = lmName,
                                AngleRadians = ld.Center * Math.PI / 180.0
                            });
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        public static bool TryResolveLandmark(
            Rocket rocket,
            string queryName,
            double savedLaunchpadAngleRad,
            string savedLaunchPlanetName,
            out string resolvedName,
            out double targetAngleRad,
            out double targetTerrainHeight)
        {
            resolvedName = "Surface";
            targetAngleRad = Math.PI * 0.5;
            targetTerrainHeight = 0.0;

            if (rocket == null) return false;

            Location loc = rocket.location.Value;
            SFS.WorldBase.Planet planet = loc.planet;
            double rocketAngleRad = Math.Atan2(loc.position.y, loc.position.x);
            string currentPlanetName = GetPlanetName(planet);
            string q = (queryName ?? "").Trim();

            List<LandmarkInfo> landmarks = GetPlanetLandmarks(planet);

            // 1. Target Launchpad / Space Center (RTLS)
            if (string.IsNullOrEmpty(q) ||
                q.Equals("Launchpad", StringComparison.OrdinalIgnoreCase) ||
                q.Equals("Space Center", StringComparison.OrdinalIgnoreCase) ||
                q.Equals("RTLS", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var spaceCenter = SFS.Base.planetLoader != null ? SFS.Base.planetLoader.spaceCenter : null;
                    if (spaceCenter != null && spaceCenter.Planet == planet)
                    {
                        Location padLoc = spaceCenter.LaunchPadLocation;
                        resolvedName = "Space Center";
                        targetAngleRad = Math.Atan2(padLoc.position.y, padLoc.position.x);
                        targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                        return true;
                    }
                }
                catch { }

                if (!string.IsNullOrEmpty(savedLaunchPlanetName) &&
                    currentPlanetName.Equals(savedLaunchPlanetName, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedName = "Launchpad";
                    targetAngleRad = savedLaunchpadAngleRad;
                    targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                    return true;
                }

                foreach (var lm in landmarks)
                {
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

            // 2. Target Landmark Terdekat di planet saat ini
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
                    resolvedName = best.Name;
                    targetAngleRad = best.AngleRadians;
                    targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                    return true;
                }

                resolvedName = Localization.T("Permukaan Bawah", "Ground Below");
                targetAngleRad = rocketAngleRad;
                targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                return true;
            }

            // 3. Pencarian nama landmark spesifik (exact dulu, lalu partial match)
            foreach (var lm in landmarks)
            {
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
                if (lm.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    resolvedName = lm.Name;
                    targetAngleRad = lm.AngleRadians;
                    targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                    return true;
                }
            }

            // 4. Jika user mengetik sudut angka (misal "90" atau "45"), pakai sebagai sudut planet!
            string numericRaw = q.Replace("°", "").Replace(',', '.').Trim();
            if (double.TryParse(numericRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out double customDeg))
            {
                resolvedName = $"Angle {customDeg:0.#}°";
                targetAngleRad = customDeg * Math.PI / 180.0;
                targetTerrainHeight = GetTerrainHeightAtAngle(planet, targetAngleRad);
                return true;
            }

            // 5. Fallback aman: landmark terdekat jika nama tidak ada di planet ini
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
                resolvedName = best.Name;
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

    // 9. Helper Gaya UI Umum (Anti-Tumpuk & Stroke Putih/Cyan)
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

                strokeMain.effectDistance = new Vector2(2.5f, 2.5f);
                strokeMain.useGraphicAlpha = false;

                strokeFill.effectDistance = new Vector2(2.5f, 0f);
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

                strokeMain.effectDistance = new Vector2(2.5f, 2.5f);
                strokeMain.useGraphicAlpha = false;

                strokeFill.effectDistance = new Vector2(2.5f, 0f);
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

        static readonly Dictionary<string, Sprite> roundedFillCache = new Dictionary<string, Sprite>();
        static readonly Dictionary<int, Sprite> roundedBorderCache = new Dictionary<int, Sprite>();
        static Sprite circleSpriteCache;
        static readonly PropertyInfo labelTextAlignmentProp = AccessTools.Property(typeof(Label), "TextAlignment");
        static readonly FieldInfo buttonPcTextField = AccessTools.Field(typeof(SFS.UI.ButtonPC), "ButtonText");
        static readonly MethodInfo buttonPcSetStateMethod = AccessTools.Method(typeof(SFS.UI.ButtonPC), "SetState", new System.Type[] { typeof(bool), typeof(float) });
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

            SFS.UI.ButtonPC buttonPC = tr.GetComponent<SFS.UI.ButtonPC>();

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
                if (buttonPC != null && (img == buttonPC.ButtonIcon || img == buttonPC.ButtonOverIcon)) continue;

                if (buttonPC != null && img == buttonPC.ButtonBackOver)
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
                buttonPC.Color = textColor;
                buttonPC.OverColor = hoverTextColor;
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
        SFS.UI.ButtonPC buttonPC;
        UnityEngine.UI.Image targetImage;
        Color normalColor;
        Color pressedColor;
        SFS.Variables.Bool_Local subscribedKey;
        bool subscribed;

        public void Configure(SFS.UI.ButtonPC btn, UnityEngine.UI.Image bgImg, Color normal, Color pressed)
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
            SFS.Variables.Bool_Local currentKey = buttonPC != null ? buttonPC.onKey : null;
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

    // 10. Entry Point Utama Mod
    public class Main : Mod
    {
        public override string ModNameID => "sfs_flight_program";
        public override string DisplayName => "Rayet SFS Flight Program";
        public override string Author => "Rayet";
        public override string MinimumGameVersionNecessary => "1.5.9.8";
        public override string ModVersion => "v0.9.10";
        public override string Description => "Using Flightprogram for automation rocket, useful for reusable, still working on";

        static Harmony patcher;

        public override void Early_Load()
        {
            Localization.Load();
            patcher = new Harmony("com.arka.sfsflightprogram");
            patcher.PatchAll();
        }

        public override void Load()
        {
            SceneHelper.OnBuildSceneLoaded += () =>
            {
                try
                {
                    BuildEditorUI.ShowGUI();
                }
                catch (Exception ex)
                {
                    Debug.LogError("[SFSFlightProgram] Build UI Error: " + ex);
                }
            };

            SceneHelper.OnWorldSceneLoaded += () =>
            {
                try
                {
                    if (ProgramStorage.GetTotalCommandCount() > 0)
                    {
                        GameObject computerObj = new GameObject("SFSFlightComputer");
                        FlightComputer fc = computerObj.AddComponent<FlightComputer>();
                        FlightMonitorUI.ShowGUI(fc);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogError("[SFSFlightProgram] World Launch Error: " + ex);
                }
            };
        }
    }

    // 11. Controller Drag-and-Drop & Mouse Wheel Scroll di Build Mode
    public class WorkspaceDragController : MonoBehaviour
    {
        public static WorkspaceDragController Instance;

        void Awake() { Instance = this; }
        void OnDisable() { BuildEditorUI.CancelActiveDrag(); }
        void OnApplicationFocus(bool hasFocus) { if (!hasFocus) BuildEditorUI.CancelActiveDrag(); }
        void OnDestroy() { if (Instance == this) Instance = null; }
        void Update() { BuildEditorUI.TickWorkspaceInput(); }
    }

    // 12. Penggambar Stroke Putih pada Part di Build Mode
    public class BuildPartHighlighter : MonoBehaviour
    {
        public static BuildPartHighlighter Instance;

        public bool IsPickingMode = false;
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

        public void BeginPicking()
        {
            PickedParts.Clear();
            PreviewParts.Clear();
            toggleCooldown.Clear();
            IsPickingMode = true;
            SfsReflectionHelper.ClearBuildSelection();
            BuildEditorUI.UpdatePickerStatus(0, "");
        }

        public void StopPicking()
        {
            IsPickingMode = false;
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
            if (!IsPickingMode) return;
            if (!SfsReflectionHelper.HasSelectedBuildParts()) return;

            List<Component> selectedNow = SfsReflectionHelper.GetCurrentlySelectedBuildParts();
            if (selectedNow.Count > 0)
            {
                float now = Time.unscaledTime;
                bool changed = false;

                foreach (var part in selectedNow)
                {
                    if (part == null) continue;
                    if (toggleCooldown.TryGetValue(part, out float until) && now < until)
                        continue;

                    toggleCooldown[part] = now + 0.35f;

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
                    string sample = PickedParts.Count > 0 ? PickedParts[0].name.Replace("(Clone)", "").Trim() : "";
                    BuildEditorUI.UpdatePickerStatus(PickedParts.Count, sample);
                }
            }
        }

        void LateUpdate()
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

    // 13. Vizzy Studio UI di Build Mode (9 Kategori + Smooth Pitch + Auto-Land Landmark)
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
        static Label pickerStatusLabel;

        static Box dragGhostBox;
        static Label dragGhostLabel;

        static Button[] categoryButtons = new Button[10];
        static Box enginePanel;
        static Box pitchPanel;
        static Box smoothPitchPanel;
        static Box autoLandPanel;
        static Box rcsPanel;
        static Box sensorPanel;
        static Box stagePanel;
        static Box waitPanel;
        static Box logicPanel;
        static Box saveLoadPanel;
        static int activeCategoryIndex = 0;

        static TextInput customThrottleInput;
        static TextInput customPitchInput;
        static TextInput smoothAltStartInput;
        static TextInput smoothAltEndInput;
        static TextInput smoothPitchStartInput;
        static TextInput smoothPitchEndInput;
        static TextInput landmarkNameInput;
        static TextInput touchdownSpeedInput;
        static TextInput rcsDurationInput;
        static TextInput customAltitudeInput;
        static TextInput customWaitInput;
        static TextInput customLogicValueInput;
        static TextInput newGroupNameInput;
        static TextInput saveProgramNameInput;

        static Container savedFilesListContainer;
        static List<GameObject> spawnedSaveRows = new List<GameObject>();
        static int saveListScrollOffset = 0;
        static int cachedSavedProgramCount = 0;
        const int MaxVisibleSaves = 5;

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
            selectedGroupIndex = Mathf.Clamp(selectedGroupIndex, 0, ProgramStorage.Groups.Count - 1);
            selectedCommandIndex = -1;
            selectedSubCommandIndex = -1;
            scrollOffset = 0;
            saveListScrollOffset = 0;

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
            pickerStatusLabel = null;
            dragGhostBox = null;
            dragGhostLabel = null;
            studioWindow = null;
            studioWindowRect = null;
            workspaceBoxRect = null;
            blocksListRect = null;
            savedFilesBoxRect = null;
            dropIndicatorRect = null;
            dropIndicatorImg = null;
            cachedUiCam = null;
            uiCamResolved = false;
            enginePanel = null;
            pitchPanel = null;
            smoothPitchPanel = null;
            autoLandPanel = null;
            rcsPanel = null;
            rcsDurationInput = null;
            sensorPanel = null;
            stagePanel = null;
            waitPanel = null;
            logicPanel = null;
            saveLoadPanel = null;
            savedFilesListContainer = null;
            blocksListContainer = null;
            spawnedRows.Clear();
            spawnedSaveRows.Clear();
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

            miniHolder = null;
            studioHolder = null;
            pickerHolder = null;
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

        // Loop Input Mouse: Scroll Wheel + Drag & Drop
        public static void TickWorkspaceInput()
        {
            if (studioHolder == null || !studioHolder.activeInHierarchy)
            {
                if (isDragging || hasPendingDrag) ResetDragState();
                return;
            }

            Vector2 mousePos = MouseInputHelper.MousePosition;
            Camera uiCam = GetUiCamera(studioHolder);

            if ((isDragging || hasPendingDrag) && MouseInputHelper.GetMouseDown(1))
            {
                CancelActiveDrag();
                return;
            }

            // 1. Scroll Mouse Wheel pada Kanvas Blok (termasuk saat sedang drag!) & Daftar Save/Load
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

            // 2. Deteksi Klik Awal untuk Drag Blok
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
                        activeDragThreshold = 2f;
                        SetStudioWindowDraggable(false);
                        break;
                    }
                    if (IsScreenPointInsideRect(entry.HitRect, mousePos, uiCam))
                    {
                        hasPendingDrag = true;
                        pendingDragRow = entry.Row;
                        pendingDragPreview = entry.PreviewText;
                        dragStartMousePos = mousePos;
                        activeDragThreshold = 8f;
                        SetStudioWindowDraggable(false);
                        break;
                    }
                }
            }

            // 3. Saat Menahan & Menyeret Blok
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

            // 4. Saat Melepas Blok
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
                        dragGhostLabel.Text = $"[=] {draggedPreviewText}";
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

            // Auto-scroll saat kursor mendekati tepi atas/bawah list blok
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
                    $"Lepas -> Akhir Group [{lastG}]",
                    $"Drop -> End of Group [{lastG}]");
                return;
            }

            if (dropTargetRow.Kind == RowKind.Group)
            {
                string gName = ProgramStorage.Groups[dropTargetRow.GroupIndex].Name;
                if (dropTargetPos == DropPosition.Inside)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Masuk Group [{gName}]",
                        $"Drop -> Move into Group [{gName}]");
                }
                else if (dropTargetPos == DropPosition.Before)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Sebelum Group [{gName}]",
                        $"Drop -> Before Group [{gName}]");
                }
                else
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Sesudah Group [{gName}]",
                        $"Drop -> After Group [{gName}]");
                }
            }
            else if (dropTargetRow.Kind == RowKind.Command)
            {
                var cmd = ProgramStorage.Groups[dropTargetRow.GroupIndex].Commands[dropTargetRow.CommandIndex];
                if (dropTargetPos == DropPosition.Inside && cmd.IsLogicBlock)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Jadi Sub-Blok [{cmd.GetShortTitle()}]",
                        $"Drop -> Nest inside [{cmd.GetShortTitle()}]");
                }
                else if (dropTargetPos == DropPosition.Before)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Sebelum baris #{dropTargetRow.CommandIndex + 1}",
                        $"Drop -> Before slot #{dropTargetRow.CommandIndex + 1}");
                }
                else
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Sesudah baris #{dropTargetRow.CommandIndex + 1}",
                        $"Drop -> After slot #{dropTargetRow.CommandIndex + 1}");
                }
            }
            else if (dropTargetRow.Kind == RowKind.SubCommand)
            {
                if (dropTargetPos == DropPosition.Before)
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Sebelum Sub-Blok #{dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}",
                        $"Drop -> Before Sub-Block #{dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}");
                }
                else
                {
                    activeTargetLabel.Text = Localization.T(
                        $"Lepas -> Sesudah Sub-Blok #{dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}",
                        $"Drop -> After Sub-Block #{dropTargetRow.CommandIndex + 1}.{dropTargetRow.SubCommandIndex + 1}");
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

            miniStatusLabel = Builder.CreateLabel(miniWin, 265, 28, 0, 0, "");
            Builder.CreateButton(miniWin, 265, 44, 0, 0, SetModeStudio,
                Localization.T("[+] Buka Vizzy Editor", "[+] Open Vizzy Editor"));
            Builder.CreateButton(miniWin, 265, 36, 0, 0, () => ToggleLanguage(false),
                Localization.T("Bahasa: Indonesia (ID)", "Language: English (EN)"));
        }

        static void BuildPickerWindow()
        {
            pickerHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightProgramPartPicker");
            Window pickerWin = Builder.CreateWindow(pickerHolder.transform, PickerWindowID, 395, 215, -320, 250, true, true, 0.96f,
                Localization.T("Pilih Part di Roket", "Pick Rocket Parts"));
            pickerWin.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(10, 10, 10, 10));

            Builder.CreateLabel(pickerWin, 365, 46, 0, 0,
                Localization.T("Klik mesin/separator di roket.\nStroke putih = part terpilih.",
                               "Click engines/separators on rocket.\nWhite stroke = selected part."));
            pickerStatusLabel = Builder.CreateLabel(pickerWin, 365, 28, 0, 0,
                Localization.T("Terpilih: 0 part", "Selected: 0 parts"));

            Container pickerBtns = Builder.CreateContainer(pickerWin);
            pickerBtns.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 8);
            ModUiStyleHelper.SetFixedSize((Transform)pickerBtns, 368, 44);

            Builder.CreateButton(pickerBtns, 184, 42, 0, 0, ConfirmPickedParts,
                Localization.T("Simpan ke Program", "Save to Program"));
            Builder.CreateButton(pickerBtns, 84, 42, 0, 0, ResetPickedParts, "Reset");
            Builder.CreateButton(pickerBtns, 84, 42, 0, 0, CancelPickedParts,
                Localization.T("Batal", "Cancel"));
        }

        static void BuildStudioWindow()
        {
            studioHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightProgramStudio");
            Window studioWin = Builder.CreateWindow(studioHolder.transform, StudioWindowID, 995, 670, 0, 0, true, true, 0.96f, "Rayet Flight Program ");
            studioWin.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(10, 10, 10, 10));
            studioWindow = studioWin;
            studioWindowRect = ((Transform)studioWin).GetComponent<RectTransform>();

            // --- BAR ATAS ---
            Container topBar = Builder.CreateContainer(studioWin);
            topBar.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 8);
            ModUiStyleHelper.SetFixedSize((Transform)topBar, 965, 40);

            Builder.CreateButton(topBar, 130, 36, 0, 0, SetModeMini,
                Localization.T("[-] Perkecil", "[-] Minimize"));

            Button langBtn = Builder.CreateButton(topBar, 118, 36, 0, 0, () => ToggleLanguage(true),
                Localization.T("Bahasa: ID", "Lang: EN"));
            ModUiStyleHelper.SetButtonStroke(langBtn, true);

            studioStatusLabel = Builder.CreateLabel(topBar, 325, 36, 0, 0, "");

            Builder.CreateButton(topBar, 178, 36, 0, 0, RemoveLastCommandInTarget,
                Localization.T("Hapus Terakhir", "Undo Last"));
            Builder.CreateButton(topBar, 172, 36, 0, 0, ClearAll,
                Localization.T("Reset Semua", "Clear All"));

            // --- AREA UTAMA ---
            Container mainBody = Builder.CreateContainer(studioWin);
            mainBody.CreateLayoutGroup(Type.Horizontal, TextAnchor.UpperCenter, 10);
            ModUiStyleHelper.SetFixedSize((Transform)mainBody, 965, 520);

            // KOLOM 1: Sidebar 10 Kategori
            Box sidebarBox = Builder.CreateBox(mainBody, 175, 515, 0, 0, 0.35f);
            sidebarBox.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 5, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)sidebarBox, 175, 515);

            Builder.CreateLabel(sidebarBox, 155, 24, 0, 0, Localization.T("KATEGORI", "CATEGORIES"));
            categoryButtons[0] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(0), Localization.T("Mesin", "Engines"));
            categoryButtons[1] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(1), Localization.T("Kendali Pitch", "Pitch Control"));
            categoryButtons[2] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(2), "Smooth Pitch");
            categoryButtons[3] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(3), "Auto-Land");
            categoryButtons[4] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(4), "RCS (WASD)");
            categoryButtons[5] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(5), Localization.T("Sensor & Orbit", "Alt & Orbit"));
            categoryButtons[6] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(6), Localization.T("Stage & Part", "Stage & Parts"));
            categoryButtons[7] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(7), Localization.T("Waktu", "Time"));
            categoryButtons[8] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(8), Localization.T("Logika (When)", "Logic (When)"));
            categoryButtons[9] = Builder.CreateButton(sidebarBox, 155, 36, 0, 0, () => SelectCategory(9), "Save / Load");

            // KOLOM 2: Palet Blok
            Container paletteHolder = Builder.CreateContainer(mainBody);
            paletteHolder.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 0);
            ModUiStyleHelper.SetFixedSize((Transform)paletteHolder, 285, 515);

            // Panel 0: Mesin
            enginePanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            enginePanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 7, new RectOffset(10, 10, 12, 12));
            ModUiStyleHelper.SetFixedSize((Transform)enginePanel, 285, 515);
            Builder.CreateLabel(enginePanel, 260, 28, 0, 0, Localization.T("BLOK MESIN", "ENGINE BLOCKS"));
            Builder.CreateButton(enginePanel, 260, 40, 0, 0, () => AddCommand(CommandType.SetThrottle, 1f), "+ Throttle 100%");
            Builder.CreateButton(enginePanel, 260, 40, 0, 0, () => AddCommand(CommandType.SetThrottle, 0.5f), "+ Throttle 50%");
            Builder.CreateButton(enginePanel, 260, 40, 0, 0, () => AddCommand(CommandType.SetThrottle, 0f), "+ Throttle 0%");
            Builder.CreateLabel(enginePanel, 260, 24, 0, 0, "Custom Throttle (0-100):");
            customThrottleInput = Builder.CreateTextInput(enginePanel, 260, 38, 0, 0, "80");
            Builder.CreateButton(enginePanel, 260, 40, 0, 0, AddCustomThrottle, Localization.T("+ Tambah Custom %", "+ Add Custom %"));

            // Panel 1: Kendali Pitch
            pitchPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            pitchPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)pitchPanel, 285, 515);
            Builder.CreateLabel(pitchPanel, 260, 26, 0, 0, Localization.T("AUTOPILOT PITCH", "PITCH AUTOPILOT"));
            Builder.CreateButton(pitchPanel, 260, 36, 0, 0, () => AddCommand(CommandType.LockPitch, 0f), Localization.T("+ Pitch 0° (Tegak)", "+ Pitch 0° (Vertical)"));
            Builder.CreateButton(pitchPanel, 260, 36, 0, 0, () => AddCommand(CommandType.LockPitch, 30f), Localization.T("+ Pitch +30° (Kanan)", "+ Pitch +30° (Right)"));
            Builder.CreateButton(pitchPanel, 260, 36, 0, 0, () => AddCommand(CommandType.LockPitch, -75f), "+ Pitch -75° (Boostback)");
            Builder.CreateButton(pitchPanel, 260, 36, 0, 0, () => AddCommand(CommandType.LockRetrograde), "+ Lock Retrograde");
            Builder.CreateButton(pitchPanel, 260, 36, 0, 0, () => AddCommand(CommandType.LockPrograde), "+ Lock Prograde");
            Builder.CreateLabel(pitchPanel, 260, 22, 0, 0, Localization.T("Custom Sudut (-180 s/d 180):", "Custom Angle (-180 to 180):"));
            customPitchInput = Builder.CreateTextInput(pitchPanel, 260, 36, 0, 0, "45");
            Builder.CreateButton(pitchPanel, 260, 36, 0, 0, AddCustomPitch, Localization.T("+ Tambah Pitch Sudut", "+ Add Pitch Angle"));
            Builder.CreateButton(pitchPanel, 260, 34, 0, 0, () => AddCommand(CommandType.UnlockSteering), "+ Unlock (Manual)");

            // Panel 2: Smooth Pitch (Rentang Ketinggian X -> X2)
            smoothPitchPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            smoothPitchPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)smoothPitchPanel, 285, 515);
            Builder.CreateLabel(smoothPitchPanel, 260, 26, 0, 0, "SMOOTH PITCH (ALT X -> X2)");
            Builder.CreateLabel(smoothPitchPanel, 260, 34, 0, 0,
                Localization.T("Sudut bergerak halus sesuai\nketinggian (Gravity Turn).",
                               "Smoothly glides pitch over\naltitude range (Gravity Turn)."));

            Container spRow1 = Builder.CreateContainer(smoothPitchPanel);
            spRow1.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow1, 260, 36);
            Builder.CreateLabel(spRow1, 118, 32, 0, 0, Localization.T("Alt Awal X (m):", "Start Alt X (m):"));
            smoothAltStartInput = Builder.CreateTextInput(spRow1, 134, 34, 0, 0, "1000");

            Container spRow2 = Builder.CreateContainer(smoothPitchPanel);
            spRow2.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow2, 260, 36);
            Builder.CreateLabel(spRow2, 118, 32, 0, 0, Localization.T("Alt Akhir X2:", "End Alt X2 (m):"));
            smoothAltEndInput = Builder.CreateTextInput(spRow2, 134, 34, 0, 0, "25000");

            Container spRow3 = Builder.CreateContainer(smoothPitchPanel);
            spRow3.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow3, 260, 36);
            Builder.CreateLabel(spRow3, 118, 32, 0, 0, Localization.T("Pitch Awal (°):", "Start Pitch (°):"));
            smoothPitchStartInput = Builder.CreateTextInput(spRow3, 134, 34, 0, 0, "0");

            Container spRow4 = Builder.CreateContainer(smoothPitchPanel);
            spRow4.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)spRow4, 260, 36);
            Builder.CreateLabel(spRow4, 118, 32, 0, 0, Localization.T("Pitch Akhir (°):", "End Pitch (°):"));
            smoothPitchEndInput = Builder.CreateTextInput(spRow4, 134, 34, 0, 0, "75");

            Button addSmoothBtn = Builder.CreateButton(smoothPitchPanel, 260, 40, 0, 0, AddCustomSmoothPitch,
                Localization.T("[+] Tambah Smooth Pitch", "[+] Add Smooth Pitch"));
            ModUiStyleHelper.SetButtonStroke(addSmoothBtn, true);

            Builder.CreateLabel(smoothPitchPanel, 260, 22, 0, 0, Localization.T("Preset Cepat:", "Quick Presets:"));
            Builder.CreateButton(smoothPitchPanel, 260, 36, 0, 0,
                () => AddCommand(CommandType.SmoothPitchByAltitude, 1000f, null, 25000f, 0f, 75f),
                "+ Turn 1-25km (0°->75°)");
            Builder.CreateButton(smoothPitchPanel, 260, 36, 0, 0,
                () => AddCommand(CommandType.SmoothPitchByAltitude, 2000f, null, 30000f, 0f, 65f),
                "+ Heavy 2-30km (0°->65°)");
            Builder.CreateButton(smoothPitchPanel, 260, 36, 0, 0,
                () => AddCommand(CommandType.SmoothPitchByAltitude, 25000f, null, 35000f, 75f, 90f),
                "+ Orbit 25-35km (75°->90°)");

            // Panel 3: Auto-Land Target Landmark Planet
            autoLandPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            autoLandPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 7, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)autoLandPanel, 285, 515);
            Builder.CreateLabel(autoLandPanel, 260, 26, 0, 0, "AUTO-LAND LANDMARK");
            Builder.CreateLabel(autoLandPanel, 260, 44, 0, 0,
                Localization.T("Auto-target landmark planet &\nmendarat mulus (Hoverslam).",
                               "Auto-targets planet landmark &\nlands smoothly (Hoverslam)."));

            Builder.CreateButton(autoLandPanel, 260, 38, 0, 0,
                () => AddCommand(CommandType.AutoLandLandmark, 2.5f, null, 0f, 0f, 0f, "Launchpad"),
                "+ Auto-Land: Launchpad (RTLS)");
            Builder.CreateButton(autoLandPanel, 260, 38, 0, 0,
                () => AddCommand(CommandType.AutoLandLandmark, 2.5f, null, 0f, 0f, 0f, "Nearest"),
                Localization.T("+ Auto-Land: Landmark Terdekat", "+ Auto-Land: Nearest Landmark"));

            Builder.CreateLabel(autoLandPanel, 260, 22, 0, 0,
                Localization.T("Nama Landmark (atau Sudut °):", "Landmark Name (or Angle °):"));
            landmarkNameInput = Builder.CreateTextInput(autoLandPanel, 260, 36, 0, 0, "Sea of Tranquility");

            Container tdRow = Builder.CreateContainer(autoLandPanel);
            tdRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)tdRow, 260, 36);
            Builder.CreateLabel(tdRow, 152, 32, 0, 0, Localization.T("Speed Sentuh (m/s):", "Touchdown (m/s):"));
            touchdownSpeedInput = Builder.CreateTextInput(tdRow, 100, 34, 0, 0, "2.5");

            Button addLandBtn = Builder.CreateButton(autoLandPanel, 260, 42, 0, 0, AddCustomAutoLand,
                Localization.T("[+] Tambah Auto-Land", "[+] Add Auto-Land"));
            ModUiStyleHelper.SetButtonStroke(addLandBtn, true);

            Builder.CreateLabel(autoLandPanel, 260, 56, 0, 0,
                Localization.T("Contoh: Launchpad, Nearest,\nTycho, Tranquility, Olympus.\n(Aktifkan mesin landing dulu!)",
                               "Examples: Launchpad, Nearest,\nTycho, Tranquility, Olympus.\n(Ensure landing engines are on!)"));

            // Panel 4: RCS WASD Otomatis + Kalibrasi
            rcsPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            rcsPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)rcsPanel, 285, 515);
            Builder.CreateLabel(rcsPanel, 260, 24, 0, 0, Localization.T("RCS WASD OTOMATIS", "AUTO RCS (WASD)"));
            Builder.CreateLabel(rcsPanel, 260, 46, 0, 0,
                Localization.T("Kalibrasi otomatis arah roket.\nEngine mati saat RCS dorong,\nlalu nyala lagi setelah selesai.",
                               "Auto-calibrates to rocket axes.\nEngine cuts off during RCS push,\nthen re-ignites when finished."));

            Container rcsToggleRow = Builder.CreateContainer(rcsPanel);
            rcsToggleRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)rcsToggleRow, 260, 36);
            Builder.CreateButton(rcsToggleRow, 127, 34, 0, 0, () => AddCommand(CommandType.SetRcsState, 1f), "+ RCS ON");
            Builder.CreateButton(rcsToggleRow, 127, 34, 0, 0, () => AddCommand(CommandType.SetRcsState, 0f), "+ RCS OFF");

            Container rcsDurRow = Builder.CreateContainer(rcsPanel);
            rcsDurRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)rcsDurRow, 260, 36);
            Builder.CreateLabel(rcsDurRow, 140, 32, 0, 0, Localization.T("Durasi RCS (dtk):", "RCS Time (sec):"));
            rcsDurationInput = Builder.CreateTextInput(rcsDurRow, 112, 34, 0, 0, "2");

            Container rcsTopRow = Builder.CreateContainer(rcsPanel);
            rcsTopRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)rcsTopRow, 260, 38);
            Button rcsWBtn = Builder.CreateButton(rcsTopRow, 160, 36, 0, 0, () => AddCustomRcsThrust("W"),
                Localization.T("[W] Maju", "[W] Forward"));
            ModUiStyleHelper.SetButtonStroke(rcsWBtn, true);

            Container rcsBottomRow = Builder.CreateContainer(rcsPanel);
            rcsBottomRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 5);
            ModUiStyleHelper.SetFixedSize((Transform)rcsBottomRow, 260, 38);
            Button rcsABtn = Builder.CreateButton(rcsBottomRow, 83, 36, 0, 0, () => AddCustomRcsThrust("A"),
                Localization.T("[A] Kiri", "[A] Left"));
            Button rcsSBtn = Builder.CreateButton(rcsBottomRow, 83, 36, 0, 0, () => AddCustomRcsThrust("S"),
                Localization.T("[S] Mundur", "[S] Back"));
            Button rcsDBtn = Builder.CreateButton(rcsBottomRow, 83, 36, 0, 0, () => AddCustomRcsThrust("D"),
                Localization.T("[D] Kanan", "[D] Right"));
            ModUiStyleHelper.SetButtonStroke(rcsABtn, true);
            ModUiStyleHelper.SetButtonStroke(rcsSBtn, true);
            ModUiStyleHelper.SetButtonStroke(rcsDBtn, true);

            Builder.CreateLabel(rcsPanel, 260, 22, 0, 0, Localization.T("Preset Cepat:", "Quick Presets:"));
            Builder.CreateButton(rcsPanel, 260, 34, 0, 0,
                () => AddCommand(CommandType.RcsThrust, 2f, null, 0f, 0f, 0f, "S"),
                Localization.T("+ [S] Mundur 2 dtk", "+ [S] Back 2s"));
            Builder.CreateButton(rcsPanel, 260, 34, 0, 0,
                () => AddCommand(CommandType.RcsThrust, 2f, null, 0f, 0f, 0f, "W"),
                Localization.T("+ [W] Maju 2 dtk", "+ [W] Forward 2s"));
            Builder.CreateButton(rcsPanel, 260, 34, 0, 0,
                () => AddCommand(CommandType.RcsThrust, 1.5f, null, 0f, 0f, 0f, "A"),
                Localization.T("+ [A] Kiri 1.5 dtk", "+ [A] Left 1.5s"));
            Builder.CreateButton(rcsPanel, 260, 34, 0, 0,
                () => AddCommand(CommandType.RcsThrust, 1.5f, null, 0f, 0f, 0f, "D"),
                Localization.T("+ [D] Kanan 1.5 dtk", "+ [D] Right 1.5s"));

            // Panel 5: Sensor Ketinggian & Orbit
            sensorPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            sensorPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)sensorPanel, 285, 515);
            Builder.CreateLabel(sensorPanel, 260, 26, 0, 0, Localization.T("SENSOR & ORBIT (WAIT)", "ALTITUDE & ORBIT (WAIT)"));
            Builder.CreateButton(sensorPanel, 260, 36, 0, 0, () => AddCommand(CommandType.WaitReachApoapsis),
                Localization.T("+ Wait Tiba di Apoapsis", "+ Wait Reach Apoapsis"));
            Builder.CreateButton(sensorPanel, 260, 36, 0, 0, () => AddCommand(CommandType.WaitReachPeriapsis),
                Localization.T("+ Wait Tiba di Periapsis", "+ Wait Reach Periapsis"));
            Builder.CreateLabel(sensorPanel, 260, 22, 0, 0, Localization.T("Target Ketinggian (meter):", "Target Altitude (meters):"));
            customAltitudeInput = Builder.CreateTextInput(sensorPanel, 260, 36, 0, 0, "35000");
            Builder.CreateButton(sensorPanel, 260, 36, 0, 0, () => AddCustomOrbitWait(CommandType.WaitAltitudeAbove), "+ Wait Alt >= Custom m");
            Builder.CreateButton(sensorPanel, 260, 36, 0, 0, () => AddCustomOrbitWait(CommandType.WaitAltitudeBelow), "+ Wait Alt <= Custom m");
            Builder.CreateButton(sensorPanel, 260, 36, 0, 0, () => AddCustomOrbitWait(CommandType.WaitApoapsisAbove), "+ Wait Apoapsis >= Custom m");
            Builder.CreateButton(sensorPanel, 260, 36, 0, 0, () => AddCustomOrbitWait(CommandType.WaitPeriapsisAbove), "+ Wait Periapsis >= Custom m");

            // Panel 5: Stage & Part
            stagePanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            stagePanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(10, 10, 12, 12));
            ModUiStyleHelper.SetFixedSize((Transform)stagePanel, 285, 515);
            Builder.CreateLabel(stagePanel, 260, 28, 0, 0, Localization.T("BLOK STAGE & PART", "STAGE & PART BLOCKS"));
            Button pickBtn = Builder.CreateButton(stagePanel, 260, 50, 0, 0, StartPartPickerMode,
                Localization.T("[+] Pilih Part di Roket", "[+] Pick Rocket Parts"));
            ModUiStyleHelper.SetButtonStroke(pickBtn, true);
            Builder.CreateLabel(stagePanel, 260, 68, 0, 0,
                Localization.T("Klik mesin/separator di\nroket (muncul stroke\nputih) untuk aktifkan.",
                               "Click engines/separators\non rocket (white stroke)\nto activate them."));
            Builder.CreateButton(stagePanel, 260, 42, 0, 0, () => AddCommand(CommandType.ActivateStage), "+ Activate Next Stage");
            Builder.CreateButton(stagePanel, 260, 42, 0, 0, AddLaunchCombo, "+ Launch (Stage+100%)");

            // Panel 6: Waktu
            waitPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            waitPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 7, new RectOffset(10, 10, 12, 12));
            ModUiStyleHelper.SetFixedSize((Transform)waitPanel, 285, 515);
            Builder.CreateLabel(waitPanel, 260, 28, 0, 0, Localization.T("BLOK WAKTU", "TIME BLOCKS"));
            Builder.CreateButton(waitPanel, 260, 40, 0, 0, () => AddCommand(CommandType.WaitSeconds, 1f), Localization.T("+ Wait 1 Detik", "+ Wait 1 Sec"));
            Builder.CreateButton(waitPanel, 260, 40, 0, 0, () => AddCommand(CommandType.WaitSeconds, 3f), Localization.T("+ Wait 3 Detik", "+ Wait 3 Sec"));
            Builder.CreateButton(waitPanel, 260, 40, 0, 0, () => AddCommand(CommandType.WaitSeconds, 5f), Localization.T("+ Wait 5 Detik", "+ Wait 5 Sec"));
            Builder.CreateLabel(waitPanel, 260, 24, 0, 0, Localization.T("Custom Detik:", "Custom Seconds:"));
            customWaitInput = Builder.CreateTextInput(waitPanel, 260, 38, 0, 0, "2.5");
            Builder.CreateButton(waitPanel, 260, 40, 0, 0, AddCustomWait, Localization.T("+ Tambah Wait", "+ Add Wait"));

            // Panel 7: Logika (Wadah Sub-Blok)
            logicPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            logicPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 5, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)logicPanel, 285, 515);
            Builder.CreateLabel(logicPanel, 260, 24, 0, 0, Localization.T("LOGIKA (WADAH SUB-BLOK)", "LOGIC (SUB-BLOCK CONTAINER)"));
            Builder.CreateLabel(logicPanel, 260, 22, 0, 0, Localization.T("Nilai (% Fuel atau Meter):", "Value (% Fuel or Meters):"));
            customLogicValueInput = Builder.CreateTextInput(logicPanel, 260, 34, 0, 0, "15");

            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCustomLogicBlock(CommandType.WhenStageFuelBelow, true), "+ WHEN Stage Fuel <= X%");
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCustomLogicBlock(CommandType.WhenFuelBelow, true), "+ WHEN Total Fuel <= X%");
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCustomLogicBlock(CommandType.WhenAltitudeAbove, false), "+ WHEN Alt >= X m");
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCustomLogicBlock(CommandType.WhenAltitudeBelow, false), "+ WHEN Alt <= X m");
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCustomLogicBlock(CommandType.WhenApoapsisAbove, false), "+ WHEN Apoapsis >= X m");
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCustomLogicBlock(CommandType.WhenPeriapsisAbove, false), "+ WHEN Periapsis >= X m");
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCommand(CommandType.WhenReachApoapsis),
                Localization.T("+ WHEN Tiba di Apoapsis", "+ WHEN At Apoapsis"));
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCommand(CommandType.WhenReachPeriapsis),
                Localization.T("+ WHEN Tiba di Periapsis", "+ WHEN At Periapsis"));
            Builder.CreateButton(logicPanel, 260, 34, 0, 0, () => AddCustomLogicBlock(CommandType.IfFuelBelow, true), "+ IF Fuel <= X% (Wait)");

            // Panel 8: Save / Load Program
            saveLoadPanel = Builder.CreateBox(paletteHolder, 285, 515, 0, 0, 0.25f);
            saveLoadPanel.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6, new RectOffset(10, 10, 10, 10));
            ModUiStyleHelper.SetFixedSize((Transform)saveLoadPanel, 285, 515);
            savedFilesBoxRect = ((Transform)saveLoadPanel).GetComponent<RectTransform>();
            Builder.CreateLabel(saveLoadPanel, 260, 26, 0, 0, Localization.T("SIMPAN & MUAT PROGRAM", "SAVE & LOAD PROGRAM"));
            Builder.CreateLabel(saveLoadPanel, 260, 22, 0, 0, Localization.T("Nama File Program:", "Program File Name:"));
            saveProgramNameInput = Builder.CreateTextInput(saveLoadPanel, 260, 36, 0, 0, ProgramStorage.CurrentProgramName);

            Button saveBtn = Builder.CreateButton(saveLoadPanel, 260, 40, 0, 0, SaveCurrentProgram,
                Localization.T("[+] Simpan Program", "[+] Save Program"));
            ModUiStyleHelper.SetButtonStroke(saveBtn, true);

            Container savedHeader = Builder.CreateContainer(saveLoadPanel);
            savedHeader.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)savedHeader, 260, 32);
            Builder.CreateLabel(savedHeader, 160, 28, 0, 0, Localization.T("Daftar Tersimpan:", "Saved Programs:"));
            Builder.CreateButton(savedHeader, 42, 30, 0, 0, ScrollSavesUp, "^");
            Builder.CreateButton(savedHeader, 42, 30, 0, 0, ScrollSavesDown, "v");

            savedFilesListContainer = Builder.CreateContainer(saveLoadPanel);
            savedFilesListContainer.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)savedFilesListContainer, 260, 260);

            // KOLOM 3: Kanvas Group, Blok & Sub-Blok (Mouse Wheel Scrollable!)
            Box workspaceBox = Builder.CreateBox(mainBody, 480, 515, 0, 0, 0.20f);
            workspaceBox.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 5, new RectOffset(10, 10, 8, 8));
            ModUiStyleHelper.SetFixedSize((Transform)workspaceBox, 480, 515);
            workspaceBoxRect = ((Transform)workspaceBox).GetComponent<RectTransform>();

            Container groupToolbar = Builder.CreateContainer(workspaceBox);
            groupToolbar.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)groupToolbar, 460, 36);

            newGroupNameInput = Builder.CreateTextInput(groupToolbar, 215, 34, 0, 0, "Boostback");
            Builder.CreateButton(groupToolbar, 115, 34, 0, 0, CreateNewGroup, "+ Group");
            Builder.CreateButton(groupToolbar, 48, 34, 0, 0, ScrollUp, "^");
            Builder.CreateButton(groupToolbar, 48, 34, 0, 0, ScrollDown, "v");

            Container statusRow = Builder.CreateContainer(workspaceBox);
            statusRow.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
            ModUiStyleHelper.SetFixedSize((Transform)statusRow, 460, 22);
            activeTargetLabel = Builder.CreateLabel(statusRow, 315, 22, 0, 0, "");
            scrollInfoLabel = Builder.CreateLabel(statusRow, 138, 22, 0, 0, "");

            blocksListContainer = Builder.CreateContainer(workspaceBox);
            blocksListContainer.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 4);
            ModUiStyleHelper.SetFixedSize((Transform)blocksListContainer, 460, 420);
            blocksListRect = ((Transform)blocksListContainer).GetComponent<RectTransform>();

            // Garis indikator posisi sisip blok saat drag
            GameObject dropLineGo = new GameObject("DropIndicatorLine", typeof(RectTransform), typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.LayoutElement));
            dropLineGo.transform.SetParent(studioWindowRect, false);
            dropIndicatorRect = dropLineGo.GetComponent<RectTransform>();
            dropIndicatorRect.pivot = new Vector2(0.5f, 0.5f);
            dropIndicatorRect.sizeDelta = new Vector2(444f, 3.5f);
            dropIndicatorImg = dropLineGo.GetComponent<UnityEngine.UI.Image>();
            dropIndicatorImg.color = DropHighlightColor;
            dropIndicatorImg.raycastTarget = false;
            UnityEngine.UI.LayoutElement dropLe = dropLineGo.GetComponent<UnityEngine.UI.LayoutElement>();
            dropLe.ignoreLayout = true;
            dropLineGo.SetActive(false);

            // Ghost Box melayang mengikuti kursor saat drag
            dragGhostBox = Builder.CreateBox(studioWin, 370, 38, 0, 0, 0.85f);
            dragGhostBox.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 4);
            dragGhostLabel = Builder.CreateLabel(dragGhostBox, 355, 32, 0, 0, "");

            GameObject ghostGo = ((Transform)dragGhostBox).gameObject;
            UnityEngine.UI.LayoutElement ghostLe = ghostGo.GetComponent<UnityEngine.UI.LayoutElement>();
            if (ghostLe == null) ghostLe = ghostGo.AddComponent<UnityEngine.UI.LayoutElement>();
            ghostLe.ignoreLayout = true;

            ModUiStyleHelper.SetStroke(ghostGo, true, DropHighlightColor);
            foreach (var graphic in ghostGo.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
                graphic.raycastTarget = false;

            ghostGo.SetActive(false);
        }

        // --- Aksi Save & Load Program ---
        static void SaveCurrentProgram()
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
                Label emptyLbl = Builder.CreateLabel(savedFilesListContainer, 250, 60, 0, 0,
                    Localization.T("Belum ada file tersimpan.", "No saved programs yet."));
                spawnedSaveRows.Add(((Transform)emptyLbl).gameObject);
                return;
            }

            int maxOffset = Mathf.Max(0, saved.Count - MaxVisibleSaves);
            saveListScrollOffset = Mathf.Clamp(saveListScrollOffset, 0, maxOffset);
            int end = Mathf.Min(saved.Count, saveListScrollOffset + MaxVisibleSaves);

            for (int i = saveListScrollOffset; i < end; i++)
            {
                string fileName = saved[i];
                Container row = Builder.CreateContainer(savedFilesListContainer);
                row.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 6);
                ModUiStyleHelper.SetFixedSize((Transform)row, 256, 38);

                Button loadBtn = Builder.CreateButton(row, 210, 36, 0, 0, () => LoadSavedProgram(fileName), fileName);
                if (fileName == ProgramStorage.CurrentProgramName)
                    ModUiStyleHelper.SetButtonStroke(loadBtn, true);

                Builder.CreateButton(row, 36, 36, 0, 0, () => DeleteSavedProgram(fileName), "X");
                spawnedSaveRows.Add(((Transform)row).gameObject);
            }

            RectTransform rt = ((Transform)savedFilesListContainer).GetComponent<RectTransform>();
            if (rt != null) UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
        }

        // --- Pengaturan Mode Tampilan Jendela ---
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
        }

        static void StartPartPickerMode()
        {
            ResetDragState();
            if (miniHolder != null) miniHolder.SetActive(false);
            if (studioHolder != null) studioHolder.SetActive(false);
            if (pickerHolder != null) pickerHolder.SetActive(true);
            if (BuildPartHighlighter.Instance != null)
                BuildPartHighlighter.Instance.BeginPicking();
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
                BuildPartHighlighter.Instance.BeginPicking();
        }

        static void CancelPickedParts()
        {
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
            SetModeStudio();

            if (signatures.Count > 0)
            {
                AddCommand(CommandType.ActivateParts, 0f, signatures);
                MsgDrawer.main.Log(Localization.T(
                    $"{signatures.Count} part ditambahkan ke program!",
                    $"{signatures.Count} part(s) added to program!"));
            }
        }

        static void SelectCategory(int index)
        {
            activeCategoryIndex = Mathf.Clamp(index, 0, 9);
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

            for (int i = 0; i < categoryButtons.Length; i++)
                ModUiStyleHelper.SetButtonStroke(categoryButtons[i], i == activeCategoryIndex);

            if (activeCategoryIndex == 9)
                RefreshSavedFilesList();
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

            AddCommand(CommandType.AutoLandLandmark, tdSpeed, null, 0f, 0f, 0f, lm);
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

                    if (cmd.Type == CommandType.ActivateParts && cmd.TargetParts != null)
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

            if (miniStatusLabel != null && (Transform)miniStatusLabel != null)
                miniStatusLabel.Text = Localization.T(
                    $"Program: {totalCommands} blok ({totalGroups} group)",
                    $"Program: {totalCommands} blocks ({totalGroups} groups)");

            if (studioStatusLabel != null && (Transform)studioStatusLabel != null)
                studioStatusLabel.Text = Localization.T(
                    $"Total: {totalCommands} blok ({totalGroups} group)",
                    $"Total: {totalCommands} blocks ({totalGroups} groups)");

            FlightCommand activeLogic = GetActiveLogicTarget();
            if (activeTargetLabel != null && (Transform)activeTargetLabel != null)
            {
                if (activeLogic != null)
                    activeTargetLabel.Text = Localization.T(
                        $"Sub-Blok: [{activeLogic.GetShortTitle()}]",
                        $"Sub-Target: [{activeLogic.GetShortTitle()}]");
                else
                    activeTargetLabel.Text = Localization.T(
                        $"Target Group: [{ProgramStorage.Groups[selectedGroupIndex].Name}]",
                        $"Target Group: [{ProgramStorage.Groups[selectedGroupIndex].Name}]");
            }

            List<VisualRow> rows = BuildVisualRows();
            int maxOffset = Mathf.Max(0, rows.Count - MaxVisibleRows);
            scrollOffset = Mathf.Clamp(scrollOffset, 0, maxOffset);

            int end = Mathf.Min(rows.Count, scrollOffset + MaxVisibleRows);

            if (scrollInfoLabel != null && (Transform)scrollInfoLabel != null)
            {
                if (rows.Count > MaxVisibleRows)
                    scrollInfoLabel.Text = $"{scrollOffset + 1}-{end}/{rows.Count} (Scroll)";
                else
                    scrollInfoLabel.Text = $"{rows.Count} {Localization.T("baris", "rows")}";
            }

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
                    ModUiStyleHelper.SetFixedSize((Transform)rowContainer, 455, 36);

                    string grpTitle = Localization.T(
                        $"[GROUP] {grp.Name} ({grp.Commands.Count} blok)",
                        $"[GROUP] {grp.Name} ({grp.Commands.Count} blk)");

                    Button dragBtn = Builder.CreateButton(rowContainer, 28, 34, 0, 0, () => { }, "=");
                    string arrow = grp.IsExpanded ? "v" : ">";
                    Builder.CreateButton(rowContainer, 30, 34, 0, 0, () => ToggleGroupExpand(gIdx), arrow);

                    Button grpBtn = Builder.CreateButton(rowContainer, 340, 34, 0, 0, () => SelectGroup(gIdx), grpTitle);
                    ModUiStyleHelper.GetOrCreateButtonOutlines(grpBtn, out UnityEngine.UI.Outline sMain, out UnityEngine.UI.Outline sFill);
                    ModUiStyleHelper.SetOutlineState(sMain, sFill, isSelectedGroup, Color.white);

                    Builder.CreateButton(rowContainer, 34, 34, 0, 0, () => DeleteGroup(gIdx), "X");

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
                    ModUiStyleHelper.SetFixedSize((Transform)rowContainer, 455, 35);

                    string cmdLabel = $"{cIdx + 1}. {cmd.GetDisplayText()}";
                    Button cmdBtn;
                    Button dragBtn;

                    if (cmd.IsLogicBlock)
                    {
                        Builder.CreateLabel(rowContainer, 14, 33, 0, 0, "└");
                        dragBtn = Builder.CreateButton(rowContainer, 28, 33, 0, 0, () => { }, "=");
                        string arrow = cmd.IsExpanded ? "v" : ">";
                        Builder.CreateButton(rowContainer, 28, 33, 0, 0, () => ToggleLogicExpand(gIdx, cIdx), arrow);

                        cmdBtn = Builder.CreateButton(rowContainer, 324, 33, 0, 0, () => SelectBlock(gIdx, cIdx), cmdLabel);
                        Builder.CreateButton(rowContainer, 34, 33, 0, 0, () => DeleteBlock(gIdx, cIdx), "X");
                    }
                    else
                    {
                        Builder.CreateLabel(rowContainer, 16, 33, 0, 0, "└");
                        dragBtn = Builder.CreateButton(rowContainer, 28, 33, 0, 0, () => { }, "=");

                        cmdBtn = Builder.CreateButton(rowContainer, 355, 33, 0, 0, () => SelectBlock(gIdx, cIdx), cmdLabel);
                        Builder.CreateButton(rowContainer, 34, 33, 0, 0, () => DeleteBlock(gIdx, cIdx), "X");
                    }

                    ModUiStyleHelper.GetOrCreateButtonOutlines(cmdBtn, out UnityEngine.UI.Outline sMain, out UnityEngine.UI.Outline sFill);
                    ModUiStyleHelper.SetOutlineState(sMain, sFill, isSelectedBlock, Color.white);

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
                        PreviewText = cmdLabel,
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
                    ModUiStyleHelper.SetFixedSize((Transform)rowContainer, 455, 33);

                    Builder.CreateLabel(rowContainer, 30, 31, 0, 0, " ↳");
                    Button dragBtn = Builder.CreateButton(rowContainer, 28, 31, 0, 0, () => { }, "=");

                    string subLabel = $"{cIdx + 1}.{sIdx + 1} {subCmd.GetDisplayText()}";
                    Button subBtn = Builder.CreateButton(rowContainer, 341, 31, 0, 0, () => SelectSubBlock(gIdx, cIdx, sIdx), subLabel);
                    ModUiStyleHelper.GetOrCreateButtonOutlines(subBtn, out UnityEngine.UI.Outline sMain, out UnityEngine.UI.Outline sFill);
                    ModUiStyleHelper.SetOutlineState(sMain, sFill, isSelectedSub, Color.white);

                    Builder.CreateButton(rowContainer, 34, 31, 0, 0, () => DeleteSubBlock(gIdx, cIdx, sIdx), "X");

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

    // 14. Jendela Monitor Peluncuran (Sedang Jalan + Akan Berjalan + Telemetri Total & Stage Fuel)
    public class FlightMonitorUI
    {
        static GameObject miniHolder;
        static GameObject fullHolder;

        static readonly int MiniWinID = Builder.GetRandomID();
        static readonly int FullWinID = Builder.GetRandomID();

        static Label miniRunningLabel;
        static Button statusBadgeButton;
        static GameObject runningBoxGo;
        static Label telemetryLabel;
        static Label phaseLabel;
        static Label runningNowLabel;
        static Label runningDetailLabel;
        static Label[] upcomingLabels = new Label[6];

        static FlightComputer boundComputer;

        static string lastHeaderStatus;
        static string lastTelemetry;
        static string lastPhase;
        static string lastRunningNow;
        static string lastRunningDetail;
        static string lastMiniRunning;
        static readonly string[] lastUpcoming = new string[6];
        static FlightComputer.MonitorStatusState? lastStatusState;

        static readonly Color NativeTextPrimary = Color.white;
        static readonly Color NativeTextSecondary = new Color(0.82f, 0.86f, 0.92f, 1f);
        static readonly Color RunningBorderSubtle = new Color(1f, 1f, 1f, 0.45f);
        static readonly Color BadgeActiveStroke = new Color(1f, 1f, 1f, 0.80f);
        static readonly Color StatusTextHold = new Color(0.76f, 0.88f, 1f, 1f);
        static readonly Color StatusTextDone = new Color(0.72f, 0.96f, 0.80f, 1f);
        static readonly Color StatusTextAborted = new Color(1f, 0.72f, 0.72f, 1f);

        public static void ShowGUI(FlightComputer computer)
        {
            if (miniHolder != null) UnityEngine.Object.Destroy(miniHolder);
            if (fullHolder != null) UnityEngine.Object.Destroy(fullHolder);

            miniHolder = null;
            fullHolder = null;
            statusBadgeButton = null;
            runningBoxGo = null;
            boundComputer = computer;
            lastHeaderStatus = null;
            lastTelemetry = null;
            lastPhase = null;
            lastRunningNow = null;
            lastRunningDetail = null;
            lastMiniRunning = null;
            lastStatusState = null;
            for (int i = 0; i < lastUpcoming.Length; i++) lastUpcoming[i] = null;

            BuildMiniMonitor();
            BuildFullMonitor();

            SetExpanded(true);
            RefreshDisplay();
        }

        static void BuildMiniMonitor()
        {
            miniHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightMonitorMini");
            Window miniWin = Builder.CreateWindow(miniHolder.transform, MiniWinID, 320, 156, -340, 260, true, true, 0.95f, "Flight Monitor");
            miniWin.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(10, 10, 8, 10));

            miniRunningLabel = Builder.CreateLabel(miniWin, 296, 34, 0, 0, "...");
            miniRunningLabel.Color = NativeTextPrimary;
            miniRunningLabel.FontSize = 14f;
            miniRunningLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(miniRunningLabel, 513);

            Builder.CreateButton(miniWin, 296, 36, 0, 0, () => SetExpanded(true),
                Localization.T("[+] Buka Monitor Program", "[+] Expand Flight Monitor"));
        }

        static void BuildFullMonitor()
        {
            fullHolder = Builder.CreateHolder(Builder.SceneToAttach.CurrentScene, "FlightMonitorFull");
            Window win = Builder.CreateWindow(fullHolder.transform, FullWinID, 428, 558, -330, 120, true, true, 0.95f,
                Localization.T("Monitor Flight Program", "Flight Program Monitor"));
            win.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperCenter, 8, new RectOffset(12, 12, 8, 14));

            Container topBar = Builder.CreateContainer(win);
            topBar.CreateLayoutGroup(Type.Horizontal, TextAnchor.MiddleCenter, 8);
            ModUiStyleHelper.SetFixedSize((Transform)topBar, 404, 36);

            Builder.CreateButton(topBar, 44, 34, 0, 0, () => SetExpanded(false), "[-]");

            statusBadgeButton = Builder.CreateButton(topBar, 166, 34, 0, 0, () => { }, "STANDBY");

            Builder.CreateButton(topBar, 88, 34, 0, 0, OnRestartClicked,
                Localization.T("Ulangi", "Restart"));

            Builder.CreateButton(topBar, 82, 34, 0, 0, OnStopClicked,
                Localization.T("Stop", "Abort"));

            // Kotak Telemetri Orbit + Fuel (Total & Stage)
            Box telemBox = Builder.CreateBox(win, 404, 58, 0, 0, 0.25f);
            telemBox.CreateLayoutGroup(Type.Vertical, TextAnchor.MiddleCenter, 2, new RectOffset(10, 10, 6, 6));
            ModUiStyleHelper.SetFixedSize((Transform)telemBox, 404, 58);

            telemetryLabel = Builder.CreateLabel(telemBox, 384, 46, 0, 0, "Alt: 0 m | Ap: 0 m\nPe: 0 m | Fuel: 100%");
            telemetryLabel.Color = NativeTextPrimary;
            telemetryLabel.FontSize = 14f;
            telemetryLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(telemetryLabel, 514);

            // Kotak SEDANG BERJALAN (Native ModGUI box dengan opacity lebih tinggi + border tipis)
            Box runningBox = Builder.CreateBox(win, 404, 108, 0, 0, 0.42f);
            runningBox.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperLeft, 3, new RectOffset(12, 12, 8, 10));
            ModUiStyleHelper.SetFixedSize((Transform)runningBox, 404, 108);
            runningBoxGo = ((Transform)runningBox).gameObject;
            ModUiStyleHelper.SetStroke(runningBoxGo, true, RunningBorderSubtle);

            phaseLabel = Builder.CreateLabel(runningBox, 380, 22, 0, 0, Localization.T("SEDANG JALAN", "RUNNING NOW"));
            phaseLabel.Color = NativeTextSecondary;
            phaseLabel.FontSize = 12.5f;
            phaseLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(phaseLabel, 513);

            runningNowLabel = Builder.CreateLabel(runningBox, 380, 34, 0, 0, "-");
            runningNowLabel.Color = NativeTextPrimary;
            runningNowLabel.FontSize = 15.5f;
            runningNowLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(runningNowLabel, 513);

            runningDetailLabel = Builder.CreateLabel(runningBox, 380, 24, 0, 0, "");
            runningDetailLabel.Color = NativeTextSecondary;
            runningDetailLabel.FontSize = 13f;
            runningDetailLabel.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(runningDetailLabel, 513);

            // Kotak AKAN BERJALAN
            Box nextBox = Builder.CreateBox(win, 404, 246, 0, 0, 0.25f);
            nextBox.CreateLayoutGroup(Type.Vertical, TextAnchor.UpperLeft, 4, new RectOffset(12, 12, 10, 14));
            ModUiStyleHelper.SetFixedSize((Transform)nextBox, 404, 246);

            Label queueHeader = Builder.CreateLabel(nextBox, 380, 22, 0, 0, Localization.T("AKAN BERJALAN (ANTREAN):", "UP NEXT (QUEUE):"));
            queueHeader.Color = NativeTextSecondary;
            queueHeader.FontSize = 12.5f;
            queueHeader.AutoFontResize = true;
            ModUiStyleHelper.SetLabelAlignment(queueHeader, 513);

            for (int i = 0; i < upcomingLabels.Length; i++)
            {
                upcomingLabels[i] = Builder.CreateLabel(nextBox, 380, 26, 0, 0, "");
                upcomingLabels[i].Color = NativeTextPrimary;
                upcomingLabels[i].FontSize = 13.5f;
                upcomingLabels[i].AutoFontResize = true;
                ModUiStyleHelper.SetLabelAlignment(upcomingLabels[i], 513);
            }
        }

        static void SetExpanded(bool expanded)
        {
            if (miniHolder != null) miniHolder.SetActive(!expanded);
            if (fullHolder != null) fullHolder.SetActive(expanded);
            RefreshDisplay();
        }

        static void OnRestartClicked()
        {
            if (boundComputer != null)
            {
                boundComputer.RestartProgram();
                RefreshDisplay();
            }
        }

        static void OnStopClicked()
        {
            if (boundComputer != null)
            {
                boundComputer.AbortProgram();
                RefreshDisplay();
            }
        }

        public static void RefreshDisplay()
        {
            if (boundComputer == null) return;
            bool miniVisible = miniHolder != null && miniHolder.activeSelf;
            bool fullVisible = fullHolder != null && fullHolder.activeSelf;
            if (!miniVisible && !fullVisible) return;

            if (miniVisible && miniRunningLabel != null && (Transform)miniRunningLabel != null)
            {
                string runningRaw = boundComputer.CurrentRunningText ?? "";
                if (!string.Equals(runningRaw, lastMiniRunning, StringComparison.Ordinal))
                {
                    lastMiniRunning = runningRaw;
                    miniRunningLabel.Text = $"► {runningRaw}";
                }
            }

            if (!fullVisible) return;

            if (!lastStatusState.HasValue || lastStatusState.Value != boundComputer.StatusState)
            {
                lastStatusState = boundComputer.StatusState;
                Color badgeTextColor = NativeTextPrimary;
                bool badgeStroke = false;
                Color badgeStrokeColor = BadgeActiveStroke;
                bool runningBorder = true;

                switch (boundComputer.StatusState)
                {
                    case FlightComputer.MonitorStatusState.Running:
                        badgeTextColor = NativeTextPrimary;
                        badgeStroke = true;
                        badgeStrokeColor = BadgeActiveStroke;
                        runningBorder = true;
                        break;
                    case FlightComputer.MonitorStatusState.Hold:
                        badgeTextColor = StatusTextHold;
                        badgeStroke = true;
                        badgeStrokeColor = StatusTextHold;
                        runningBorder = true;
                        break;
                    case FlightComputer.MonitorStatusState.Completed:
                        badgeTextColor = StatusTextDone;
                        badgeStroke = false;
                        runningBorder = false;
                        break;
                    case FlightComputer.MonitorStatusState.Aborted:
                        badgeTextColor = StatusTextAborted;
                        badgeStroke = true;
                        badgeStrokeColor = StatusTextAborted;
                        runningBorder = false;
                        break;
                    case FlightComputer.MonitorStatusState.Standby:
                    default:
                        badgeTextColor = NativeTextPrimary;
                        badgeStroke = false;
                        runningBorder = true;
                        break;
                }

                if (statusBadgeButton != null)
                {
                    statusBadgeButton.TextColor = badgeTextColor;
                    ModUiStyleHelper.SetButtonStroke(statusBadgeButton, badgeStroke, badgeStrokeColor);
                }

                if (runningBoxGo != null)
                    ModUiStyleHelper.SetStroke(runningBoxGo, runningBorder, RunningBorderSubtle);
            }

            if (statusBadgeButton != null)
            {
                string badge = boundComputer.StatusBadge ?? "";
                if (!string.Equals(badge, lastHeaderStatus, StringComparison.Ordinal))
                {
                    lastHeaderStatus = badge;
                    statusBadgeButton.Text = badge;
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
                if (!string.Equals(phase, lastPhase, StringComparison.Ordinal))
                {
                    lastPhase = phase;
                    phaseLabel.Text = Localization.T(
                        $"SEDANG JALAN [{phase}]",
                        $"RUNNING NOW [{phase}]");
                }
            }

            if (runningNowLabel != null && (Transform)runningNowLabel != null)
            {
                string runningRaw = boundComputer.CurrentRunningText ?? "";
                if (!string.Equals(runningRaw, lastRunningNow, StringComparison.Ordinal))
                {
                    lastRunningNow = runningRaw;
                    runningNowLabel.Text = $"► {runningRaw}";
                }
            }

            if (runningDetailLabel != null && (Transform)runningDetailLabel != null)
            {
                string detail = boundComputer.CurrentDetailText ?? "";
                if (!string.Equals(detail, lastRunningDetail, StringComparison.Ordinal))
                {
                    lastRunningDetail = detail;
                    runningDetailLabel.Text = detail;
                }
            }

            List<string> queue = boundComputer.UpcomingQueue;
            for (int i = 0; i < upcomingLabels.Length; i++)
            {
                if (upcomingLabels[i] == null || (Transform)upcomingLabels[i] == null) continue;
                string nextText;
                Color nextColor;
                if (i < queue.Count)
                {
                    nextColor = NativeTextPrimary;
                    nextText = $"{i + 1}. {queue[i]}";
                }
                else if (i == 0)
                {
                    nextColor = NativeTextSecondary;
                    nextText = Localization.T("(Tidak ada antrean tersisa)", "(No upcoming blocks)");
                }
                else
                {
                    nextColor = NativeTextPrimary;
                    nextText = "";
                }

                if (!string.Equals(nextText, lastUpcoming[i], StringComparison.Ordinal))
                {
                    lastUpcoming[i] = nextText;
                    upcomingLabels[i].Color = nextColor;
                    upcomingLabels[i].Text = nextText;
                }
            }
        }
    }

    // 15. Otak Eksekutor + Smooth Pitch Autopilot + Landmark Auto-Landing + Monitor Launch
    public class FlightComputer : MonoBehaviour
    {
        public enum MonitorStatusState
        {
            Standby,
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
            public const double NominalBurnThrottle = 0.80;
            public const double LowTwrMaxNominalThrottle = 0.90;
            public const double BurnIgnitionSafetyMargin = 1.08;
            public const double IgnitionAltitudeBufferMeters = 10.0;
            public const double IgnitionResponseSeconds = 0.30;
            public const double MaxHoverslamDecelG = 2.5;
            public const float DefaultTouchdownSpeed = 1.7f;
            public const float MinTouchdownSpeed = 1.2f;
            public const float MaxTouchdownSpeed = 2.0f;
            public const double FlareAltitudeMeters = 3.0;
            public const double TerminalPhaseAltitude = 28.0;
            public const double StrictVerticalAltitude = 25.0;
            public const double LowAltTiltThreshold = 80.0;
            public const float LowAltMaxTiltDeg = 5.0f;
            public const double TargetChaseDisableAltitude = 500.0;
            public const double MinBoostbackAltitude = 3000.0;
            public const float BoostbackAlignToleranceDeg = 18.0f;
            public const double BoostbackStopErrorMeters = 100.0;
            public const float HoverslamMaxTiltDeg = 20.0f;
            public const float MaxHorizontalTiltDeg = 20.0f;
            public const double LegDeployTimeToImpact = 3.8;
            public const double LegDeployMinAlt = 70.0;
            public const double LegDeployMaxAlt = 100.0;
            public const double LegDeployExtensionMarginMeters = 1.5;
            public const double ThrottleKp = 0.95;
            public const double ThrottleKd = 0.06;
            public const float ThrottleSlewPerSec = 5.5f;
            public const double HorizVelKp = 0.95;
            public const double HorizVelKd = 0.20;
            public const float PitchSlewDegPerSec = 45.0f;
            public const double TouchdownAglThreshold = 0.6;
            public const double TouchdownMaxVertSpeed = 1.5;
            public const double TipOverCutoffAltitude = 10.0;
            public const float TipOverCutoffTiltDeg = 55.0f;
            public const double LowTwrWarningThreshold = 1.20;
        }

        enum LandingPhase
        {
            BoostbackBurn = 0,
            BallisticDescent = 1,
            HoverslamBurn = 2,
            TerminalAlignment = 3,
            TouchdownCutoff = 4
        }

        SteeringMode currentSteering = SteeringMode.Manual;
        float targetFixedPitch = 0f;

        // Parameter Smooth Pitch berdasarkan rentang ketinggian
        float smoothStartAlt = 0f;
        float smoothEndAlt = 25000f;
        float smoothStartPitch = 0f;
        float smoothEndPitch = 75f;

        // Koordinat Launchpad saat awal spawn (untuk RTLS yang super akurat)
        double launchpadAngleRad = Math.PI * 0.5;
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
        UnityEngine.Collider2D[] cachedColliders;
        readonly List<SFS.Parts.Modules.MoveModule> cachedLegModules = new List<SFS.Parts.Modules.MoveModule>();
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
        LandingPhase landPhase = LandingPhase.BallisticDescent;
        bool landPhaseInitialized = false;
        string landResolvedName = "Surface";
        double landTargetAngleRad = Math.PI * 0.5;
        double landTargetTerrainHeight = 0.0;
        float landTouchdownSpeed = AutoLandTuning.DefaultTouchdownSpeed;
        double landBoostbackInitialSign = 1.0;
        bool landBoostbackStarted = false;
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

        public MonitorStatusState StatusState = MonitorStatusState.Standby;
        public string StatusBadge = "STANDBY";
        public string TelemetrySummary = "";
        public string CurrentPhaseName = "-";
        public string CurrentRunningText = "-";
        public string CurrentDetailText = "";
        public List<string> UpcomingQueue = new List<string>();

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

        void Start()
        {
            RestartProgram();
        }

        void ResetAutoLandState()
        {
            autoLandActive = false;
            autoLandBurnActive = false;
            autoLandHighAuthSteering = false;
            landCompleted = false;
            landPhase = LandingPhase.BallisticDescent;
            landPhaseInitialized = false;
            landBoostbackInitialSign = 1.0;
            landBoostbackStarted = false;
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
            cachedLandRocket = null;
            cachedLandPartCount = -1;
            cachedEngines = null;
            cachedColliders = null;
            cachedLegModules.Clear();
            nextDetailTextTime = 0f;
        }

        void OnDestroy()
        {
            ResetAutoLandState();
            currentTurnOutput = 0f;
            cachedRcsCheckRocket = null;
            cachedRcsPartCount = -1;
            cachedRcsModules = null;
            nextRcsCheckTime = 0f;
            cachedHasUsableRcs = false;
            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            ClearRcsThrustOutput(rocket);
        }

        void ClearRcsThrustOutput(Rocket rocket)
        {
            rcsThrustActive = false;
            rcsLocalDir = Vector2.zero;
            rcsCalibratedAngleOffsetDeg = 0f;
            rcsAttitudeHoldActive = false;

            if (rocket != null)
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
            if (programRoutine != null)
            {
                StopCoroutine(programRoutine);
                programRoutine = null;
            }

            currentSteering = SteeringMode.Manual;
            ResetAutoLandState();
            currentTurnOutput = 0f;
            cachedRcsCheckRocket = null;
            cachedRcsPartCount = -1;
            cachedRcsModules = null;
            nextRcsCheckTime = 0f;
            cachedHasUsableRcs = false;
            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            ClearRcsThrustOutput(rocket);
            StatusState = MonitorStatusState.Standby;
            StatusBadge = Localization.T("SIAP...", "STARTING...");
            programRoutine = StartCoroutine(ExecuteProgram());
        }

        void Update()
        {
            uiRefreshTimer += Time.unscaledDeltaTime;
            if (uiRefreshTimer >= 0.15f)
            {
                uiRefreshTimer = 0f;
                UpdateLiveTelemetry();
                FlightMonitorUI.RefreshDisplay();
            }
        }

        public void AbortProgram()
        {
            if (programRoutine != null)
            {
                StopCoroutine(programRoutine);
                programRoutine = null;
            }

            currentSteering = SteeringMode.Manual;
            ResetAutoLandState();
            currentTurnOutput = 0f;
            cachedRcsCheckRocket = null;
            cachedRcsPartCount = -1;
            cachedRcsModules = null;
            nextRcsCheckTime = 0f;
            cachedHasUsableRcs = false;
            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            ClearRcsThrustOutput(rocket);
            if (rocket != null && rocket.arrowkeys != null)
                rocket.arrowkeys.turnAxis.Value = 0f;

            StatusState = MonitorStatusState.Aborted;
            StatusBadge = Localization.T("DIHENTIKAN", "ABORTED");
            CurrentRunningText = Localization.T("Program dihentikan (Manual)", "Program aborted (Manual)");
            CurrentDetailText = "";
            UpcomingQueue.Clear();
            MsgDrawer.main.Log(Localization.T("Flight Program dihentikan!", "Flight Program aborted!"));
        }

        void UpdateLiveTelemetry()
        {
            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            if (rocket == null) return;

            SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out double alt, out double ap, out double pe, out _);
            float totalFuel = GetRocketFuelPercent(rocket, false);
            float stageFuel = GetRocketFuelPercent(rocket, true);

            TelemetrySummary = $"Alt: {SfsReflectionHelper.FormatMeters(alt)} | Ap: {SfsReflectionHelper.FormatMeters(ap)}\n" +
                               $"Pe: {SfsReflectionHelper.FormatMeters(pe)} | Fuel: {totalFuel:0.#}% (Stg: {stageFuel:0.#}%)";
        }

        static Vector2 ComputeEngineWorldForce(SFS.Parts.Modules.EngineModule m, float throttle)
        {
            if (m == null) return Vector2.zero;
            float thrustVal = m.thrust != null ? m.thrust.Value : 0f;
            Vector2 localDir = m.thrustNormal != null ? m.thrustNormal.Value : Vector2.up;
            if (thrustVal <= 0.001f || localDir.sqrMagnitude < 1e-6f)
                return Vector2.zero;

            // Sama persis dengan EngineModule.FixedUpdate() SFS:
            // EngineModule.thrust bersatuan ton-gaya, dikali 9.8f untuk menghasilkan percepatan m/s^2 per kg/ton massa
            Vector2 rawForce = localDir * (thrustVal * 9.8f * throttle);
            bool allowCheats = SFS.Base.worldBase != null && SFS.Base.worldBase.AllowsCheats;
            return allowCheats
                ? (Vector2)m.transform.TransformVector(rawForce)
                : Transform_Utility.TransformVectorUnscaled(m.transform, rawForce);
        }

        Vector2 GetRocketThrustAxis(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null)
                return Vector2.up;

            Vector2 activeThrustSum = Vector2.zero;
            Vector2 allThrustSum = Vector2.zero;

            try
            {
                SFS.Parts.Modules.EngineModule[] engines = rocket.partHolder.GetModules<SFS.Parts.Modules.EngineModule>();
                if (engines != null)
                {
                    for (int i = 0; i < engines.Length; i++)
                    {
                        SFS.Parts.Modules.EngineModule em = engines[i];
                        if (em == null || !em.gameObject.activeInHierarchy) continue;

                        Vector2 wf = ComputeEngineWorldForce(em, 1f);
                        if (wf.sqrMagnitude < 1e-6f) continue;

                        allThrustSum += wf;
                        if (em.engineOn != null && em.engineOn.Value)
                            activeThrustSum += wf;
                    }
                }
            }
            catch { }

            if (activeThrustSum.sqrMagnitude > 1e-4f)
                return activeThrustSum.normalized;
            if (allThrustSum.sqrMagnitude > 1e-4f)
                return allThrustSum.normalized;

            Vector2 partUp = ((Vector2)rocket.partHolder.transform.up).normalized;
            return partUp.sqrMagnitude > 1e-4f ? partUp : Vector2.up;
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

            bool livePhysics = rocket.physics != null && rocket.physics.PhysicsMode &&
                               WorldView.main != null && rocket.rb2d != null;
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
            try
            {
                if (cachedRcsModules != null)
                {
                    for (int i = 0; i < cachedRcsModules.Length; i++)
                    {
                        SFS.Parts.Modules.RcsModule m = cachedRcsModules[i];
                        if (m == null || !m.gameObject.activeInHierarchy) continue;
                        if (m.thrusters == null || m.thrusters.Count == 0) continue;

                        bool canFlow = m.source == null || m.source.CanFlow(silentRcsLogger);
                        if (canFlow)
                        {
                            found = true;
                            break;
                        }
                    }
                }
            }
            catch
            {
                found = false;
            }

            nextRcsCheckTime = Time.fixedTime + 0.25f;
            cachedHasUsableRcs = found;
            return found;
        }

        void FixedUpdate()
        {
            if (currentSteering == SteeringMode.Manual && !rcsThrustActive && !autoLandActive) return;
            if (PlayerController.main == null || !(PlayerController.main.player.Value is Rocket rocket)) return;
            if (rocket.rb2d == null || rocket.partHolder == null || rocket.arrowkeys == null) return;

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

            if (autoLandActive)
                StepAutoLandPhysics(rocket);

            if (currentSteering == SteeringMode.Manual && !rcsAttitudeHoldActive)
                return;

            if (!TryComputeDesiredPitch(rocket, out float currentPitch, out float desiredPitch))
                return;

            float angleError = Mathf.DeltaAngle(currentPitch, desiredPitch);
            float pitchRate = -rocket.rb2d.angularVelocity;
            bool rcsAssistActive = rocket.arrowkeys.rcs.Value && HasUsableRcs(rocket);
            bool highAuth = autoLandBurnActive || autoLandHighAuthSteering;

            if (rcsAssistActive)
            {
                float angleDeadzone = highAuth ? 0.6f : 1.25f;
                float rateDeadzone = highAuth ? 0.5f : 0.75f;
                float rcsRateTolerance = highAuth ? 0.85f : 1.25f;
                float maxTurnRate = highAuth
                    ? 26f
                    : (currentSteering == SteeringMode.SmoothPitchAlt ? 8.5f : 12.0f);
                float angleGain = highAuth
                    ? 1.40f
                    : (currentSteering == SteeringMode.SmoothPitchAlt ? 0.50f : 0.65f);
                float rateGain = highAuth ? 0.14f : 0.10f;
                const float rcsSilentHoldCap = 0.08f;

                if (Mathf.Abs(angleError) < 0.25f && Mathf.Abs(pitchRate) < 0.25f)
                {
                    currentTurnOutput = 0f;
                }
                else
                {
                    float desiredPitchRate = Mathf.Clamp(angleError * angleGain, -maxTurnRate, maxTurnRate);
                    float rateError = desiredPitchRate - pitchRate;

                    if ((Mathf.Abs(angleError) <= angleDeadzone && Mathf.Abs(pitchRate) <= rateDeadzone) ||
                        Mathf.Abs(rateError) <= rcsRateTolerance)
                    {
                        currentTurnOutput = Mathf.Clamp(rateError * 0.045f, -rcsSilentHoldCap, rcsSilentHoldCap);
                    }
                    else if (Mathf.Abs(rocket.rb2d.angularVelocity) < 2.15f)
                    {
                        currentTurnOutput = Mathf.Sign(rateError) * 0.98f;
                    }
                    else
                    {
                        float mag = Mathf.Clamp(Mathf.Abs(rateError) * rateGain, 0.18f, 1.0f);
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

                if (highAuth)
                {
                    maxTurnRate = 28f;
                    maxAuth = 1.0f;
                    angleGain = 1.40f;
                    rateGain = 0.13f;
                    slewRate = 10.0f;
                }
                else if (currentSteering == SteeringMode.SmoothPitchAlt)
                {
                    maxTurnRate = 6.5f;
                    maxAuth = 0.50f;
                }

                float rawTurnOutput;

                if (Mathf.Abs(angleError) < 0.25f && Mathf.Abs(pitchRate) < 0.25f)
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

            rocket.arrowkeys.turnAxis.Value = currentTurnOutput;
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
            return rocket.partHolder.GetModules<SFS.Parts.Modules.RcsModule>() ?? emptyRcsModules;
        }

        bool CalibrateRcsForDirection(Rocket rocket, Vector2 localDir, out int rcsModuleCount, out int matchedThrusters, out float angleOffsetDeg)
        {
            rcsModuleCount = 0;
            matchedThrusters = 0;
            angleOffsetDeg = 0f;

            if (rocket == null || rocket.partHolder == null) return false;

            SFS.Parts.Modules.RcsModule[] rcsModules = GetRcsModules(rocket);
            rcsModuleCount = rcsModules.Length;
            if (rcsModuleCount == 0) return false;

            Vector2 rocketUp = ((Vector2)rocket.partHolder.transform.up).normalized;
            if (rocketUp.sqrMagnitude < 0.0001f) rocketUp = Vector2.up;
            Vector2 rocketRight = new Vector2(rocketUp.y, -rocketUp.x);
            Vector2 idealWorldDir = (rocketRight * localDir.x + rocketUp * localDir.y).normalized;

            float closestAngle = float.MaxValue;
            Vector2 closestWorldDir = idealWorldDir;
            bool hasClosest = false;

            for (int i = 0; i < rcsModules.Length; i++)
            {
                var m = rcsModules[i];
                if (m == null || m.thrusters == null) continue;
                double thresh = m.directionAngleThreshold > 1f ? m.directionAngleThreshold : 35.0;

                for (int t = 0; t < m.thrusters.Count; t++)
                {
                    var th = m.thrusters[t];
                    if (th == null) continue;
                    Vector2 thrustNormal = th.thrustNormal;
                    if (thrustNormal.sqrMagnitude < 0.0001f) continue;

                    Vector3 lossy = m.transform.lossyScale;
                    Vector2 unscaled = new Vector2(
                        Mathf.Abs(lossy.x) > 1e-4f ? thrustNormal.x / Mathf.Abs(lossy.x) : thrustNormal.x,
                        Mathf.Abs(lossy.y) > 1e-4f ? thrustNormal.y / Mathf.Abs(lossy.y) : thrustNormal.y);
                    Vector2 tWorldDir = ((Vector2)m.transform.TransformVector(unscaled)).normalized;
                    if (tWorldDir.sqrMagnitude < 0.0001f) continue;

                    float ang = Vector2.Angle(tWorldDir, idealWorldDir);
                    if (ang <= thresh)
                        matchedThrusters++;

                    if (ang < closestAngle)
                    {
                        closestAngle = ang;
                        closestWorldDir = tWorldDir;
                        hasClosest = true;
                    }
                }
            }

            if (matchedThrusters == 0 && hasClosest && closestAngle <= 65f)
            {
                angleOffsetDeg = Vector2.SignedAngle(idealWorldDir, closestWorldDir);
                matchedThrusters = 1;
            }

            return true;
        }

        IEnumerator ExecuteRcsThrust(string dirCode, float duration)
        {
            Rocket rocket = PlayerController.main.player.Value as Rocket;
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
                MsgDrawer.main.Log(Localization.T(
                    "Roket tidak punya RCS! Blok dilewati.",
                    "Rocket has no RCS! Skipping block."));
                yield break;
            }

            // Matikan engine utama secara otomatis sebelum mendorong dengan RCS
            rocket.throttle.throttleOn.Value = false;

            // Nyalakan RCS otomatis jika sebelumnya mati
            if (!rocket.arrowkeys.rcs.Value)
                rocket.arrowkeys.rcs.Value = true;

            // Kunci orientasi saat RCS mendorong jika mode kemudi sedang Manual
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
                MsgDrawer.main.Log(Localization.T(
                    $"RCS {dirLabel} ({duration:0.##} dtk) | Kalibrasi: {matchedThrusters} nozzle | Engine OFF",
                    $"RCS {dirLabel} ({duration:0.##} s) | Calibrated: {matchedThrusters} nozzle(s) | Engine OFF"));
            }
            else
            {
                MsgDrawer.main.Log(Localization.T(
                    $"RCS {dirLabel} ({duration:0.##} dtk) | Peringatan: nozzle arah ini tidak terdeteksi | Engine OFF",
                    $"RCS {dirLabel} ({duration:0.##} s) | Warning: no nozzle aligned | Engine OFF"));
            }

            float remaining = duration;
            bool firstFrame = true;
            while (remaining > 0f && rocket != null)
            {
                if (rocket.throttle != null && rocket.throttle.throttleOn.Value)
                    rocket.throttle.throttleOn.Value = false;

                if (!firstFrame && (rocket.arrowkeys == null || !rocket.arrowkeys.rcs.Value))
                {
                    MsgDrawer.main.Log(Localization.T(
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
                remaining -= Time.deltaTime;
                rocket = PlayerController.main.player.Value as Rocket;
            }

            bool wasAttitudeHold = rcsAttitudeHoldActive;
            ClearRcsThrustOutput(rocket);

            if (rocket != null)
            {
                if (wasAttitudeHold && currentSteering == SteeringMode.Manual && rocket.arrowkeys != null)
                    rocket.arrowkeys.turnAxis.Value = 0f;

                if (!prevRcsOn && rocket.arrowkeys != null)
                    rocket.arrowkeys.rcs.Value = false;

                if (rocket.throttle != null && (prevThrottleOn || prevThrottlePercent > 0.01f))
                {
                    rocket.throttle.throttlePercent.Value = prevThrottlePercent > 0.01f ? prevThrottlePercent : 1f;
                    rocket.throttle.throttleOn.Value = true;
                    MsgDrawer.main.Log(Localization.T("RCS selesai -> Engine ON", "RCS done -> Engine ON"));
                }
            }
        }

        void BuildUpcomingQueue(int gIdx, int cIdx, int sIdx, bool currentlyOnLogicHeader)
        {
            UpcomingQueue.Clear();
            const int maxItems = 6;

            int startG = Mathf.Max(0, gIdx);
            for (int g = startG; g < ProgramStorage.Groups.Count && UpcomingQueue.Count < maxItems; g++)
            {
                var grp = ProgramStorage.Groups[g];
                int startC = (g == gIdx) ? Mathf.Max(0, cIdx) : 0;

                for (int c = startC; c < grp.Commands.Count && UpcomingQueue.Count < maxItems; c++)
                {
                    var cmd = grp.Commands[c];

                    if (g == gIdx && c == cIdx)
                    {
                        if (currentlyOnLogicHeader && cmd.IsLogicBlock)
                        {
                            for (int s = 0; s < cmd.SubCommands.Count && UpcomingQueue.Count < maxItems; s++)
                                UpcomingQueue.Add($"> {cmd.SubCommands[s].GetDisplayText()}");
                        }
                        else if (sIdx >= 0 && cmd.IsLogicBlock)
                        {
                            for (int s = sIdx + 1; s < cmd.SubCommands.Count && UpcomingQueue.Count < maxItems; s++)
                                UpcomingQueue.Add($"> {cmd.SubCommands[s].GetDisplayText()}");
                        }
                        continue;
                    }

                    UpcomingQueue.Add($"[{grp.Name}] {cmd.GetDisplayText()}");
                    if (cmd.IsLogicBlock && cmd.SubCommands != null)
                    {
                        for (int s = 0; s < cmd.SubCommands.Count && UpcomingQueue.Count < maxItems; s++)
                            UpcomingQueue.Add($"  > {cmd.SubCommands[s].GetDisplayText()}");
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
                cachedColliders = null;
                cachedLegModules.Clear();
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
            cachedEngines = rocket.partHolder.GetModules<SFS.Parts.Modules.EngineModule>();
            cachedColliders = rocket.partHolder.GetComponentsInChildren<UnityEngine.Collider2D>(true);
            cachedLegModules.Clear();

            try
            {
                var parts = rocket.partHolder.parts;
                if (parts != null)
                {
                    for (int i = 0; i < parts.Count; i++)
                    {
                        SFS.Parts.Part part = parts[i];
                        if (!IsLandingLegPart(part)) continue;

                        bool foundToggle = false;
                        SFS.Parts.Modules.ToggleModule[] toggles = part.GetComponentsInChildren<SFS.Parts.Modules.ToggleModule>(true);
                        for (int t = 0; t < toggles.Length; t++)
                        {
                            SFS.Parts.Modules.ToggleModule tm = toggles[t];
                            if (tm == null || tm.state == null) continue;
                            foundToggle = true;
                            cachedLegModules.Add(tm.state);
                        }

                        if (!foundToggle)
                        {
                            SFS.Parts.Modules.MoveModule[] moves = part.GetComponentsInChildren<SFS.Parts.Modules.MoveModule>(true);
                            for (int m = 0; m < moves.Length; m++)
                            {
                                if (moves[m] != null)
                                    cachedLegModules.Add(moves[m]);
                            }
                        }
                    }
                }
            }
            catch { }

            landHasLegs = cachedLegModules.Count > 0;
        }

        // Hitung akselerasi maksimum aktual hanya dari EngineModule yang AKTIF (engineOn) & berbahan bakar
        // Penting: JANGAN cek EngineModule.isActiveAndEnabled karena SFS menonaktifkan Behaviour.enabled saat throttle = 0!
        void ComputeActiveEnginePhysics(Rocket rocket, Vector2 thrustAxis, out double activeMaxAccel, out int activeEngineCount, out bool hasDisabledEngines)
        {
            activeMaxAccel = 0.0;
            activeEngineCount = 0;
            hasDisabledEngines = false;

            if (rocket == null || rocket.rb2d == null || rocket.partHolder == null)
                return;

            RefreshLandingComponentCache(rocket);
            if (cachedEngines == null)
                return;

            double totalForce = 0.0;
            for (int i = 0; i < cachedEngines.Length; i++)
            {
                SFS.Parts.Modules.EngineModule m = cachedEngines[i];
                if (m == null || !m.gameObject.activeInHierarchy) continue;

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
                double alignedForce = Vector2.Dot(worldForce, thrustAxis);
                if (alignedForce > 0.0)
                {
                    totalForce += alignedForce;
                    activeEngineCount++;
                }
            }

            double liveMass = rocket.mass != null ? rocket.mass.GetMass() : rocket.rb2d.mass;
            if (liveMass <= 0.05) liveMass = rocket.rb2d.mass;
            liveMass = Math.Max(0.05, liveMass);

            if (totalForce > 0.0)
                activeMaxAccel = Math.Min(250.0, totalForce / liveMass);
        }

        static void UpdateMinProj(Vector2 worldPoint, Vector2 comWorld, Vector2 localUp, ref float minProj, ref bool found)
        {
            float proj = Vector2.Dot(worldPoint - comWorld, localUp);
            if (!found || proj < minProj)
            {
                minProj = proj;
                found = true;
            }
        }

        double GetLandingLegExtensionReserve()
        {
            if (cachedLegModules.Count == 0) return 0.0;

            double reserve = 0.0;
            for (int i = 0; i < cachedLegModules.Count; i++)
            {
                SFS.Parts.Modules.MoveModule mm = cachedLegModules[i];
                if (mm == null || mm.targetTime == null || mm.time == null) continue;
                if (mm.targetTime.Value >= 0.5f)
                {
                    float prog = Mathf.Clamp01(mm.time.Value);
                    if (prog < 0.98f)
                    {
                        double rem = (1.0 - prog) * AutoLandTuning.LegDeployExtensionMarginMeters;
                        if (rem > reserve) reserve = rem;
                    }
                }
            }
            return reserve;
        }

        bool IsEngineHeatCollider(UnityEngine.Collider2D col)
        {
            if (col == null) return false;
            int layer = col.gameObject.layer;
            if ((flameTriggerLayerIndex >= 0 && layer == flameTriggerLayerIndex) ||
                (flameHeatLegacyIndex >= 0 && layer == flameHeatLegacyIndex))
                return true;

            if (cachedEngines != null)
            {
                for (int e = 0; e < cachedEngines.Length; e++)
                {
                    SFS.Parts.Modules.EngineModule em = cachedEngines[e];
                    if (em != null && em.heatHolder != null &&
                        (col.gameObject == em.heatHolder || col.transform.IsChildOf(em.heatHolder.transform)))
                        return true;
                }
            }

            string goName = col.gameObject.name;
            return !string.IsNullOrEmpty(goName) &&
                   (goName.IndexOf("Flame", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    goName.IndexOf("Heat", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // Hitung jarak vertikal dari CoM ke titik fisik solid terbawah (Collider2D asli, bebas flame exhaust & ikuti ekstensi landing leg)
        double ComputeLowestPointOffset(Rocket rocket, Vector2 localUp)
        {
            if (rocket == null || rocket.rb2d == null || rocket.partHolder == null)
                return 3.0;

            RefreshLandingComponentCache(rocket);
            if (cachedColliders == null || cachedColliders.Length == 0)
                return 3.0;

            try
            {
                Vector2 comWorld = rocket.rb2d.worldCenterOfMass;
                float minProj = 0f;
                bool found = false;

                for (int c = 0; c < cachedColliders.Length; c++)
                {
                    UnityEngine.Collider2D col = cachedColliders[c];
                    if (col == null || !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger)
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
                        if (!found || proj < minProj)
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

                if (found)
                {
                    double legReserve = GetLandingLegExtensionReserve();
                    return Mathf.Clamp(-minProj, 0.5f, 120.0f) + legReserve;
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
                   text.IndexOf("landing_gear", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool ContainsNonLegExclusion(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("parachute", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("solar", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("engine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("separator", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("fairing", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsLandingLegPart(SFS.Parts.Part part)
        {
            if (part == null) return false;

            string pName = part.name ?? "";
            string dispName = "";
            try
            {
                if (part.displayName != null)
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
                }
            }
            catch { }

            return false;
        }

        void DeployLandingLegs(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null)
                return;

            RefreshLandingComponentCache(rocket);
            int newlyDeployed = 0;

            try
            {
                for (int i = 0; i < cachedLegModules.Count; i++)
                {
                    SFS.Parts.Modules.MoveModule mm = cachedLegModules[i];
                    if (mm == null || mm.targetTime == null) continue;

                    if (mm.targetTime.Value < 0.5f)
                    {
                        mm.SetTargetTime(1f);
                        mm.enabled = true;
                        newlyDeployed++;
                    }
                    else if (mm.time != null && mm.time.Value < 0.99f)
                    {
                        mm.enabled = true;
                    }
                }
            }
            catch { }

            landHasLegs = cachedLegModules.Count > 0;
            landLegsDeployed = true;

            if (newlyDeployed > 0)
            {
                MsgDrawer.main.Log(Localization.T(
                    "Landing leg dibuka!",
                    "Landing legs deployed!"));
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
            float elapsed = 0f;
            while ((PlayerController.main == null || !(PlayerController.main.player.Value is Rocket)) && elapsed < maxWaitSeconds)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }
        }

        IEnumerator ExecuteSmoothPitchByAltitude(float startAlt, float endAlt, float startPitch, float endPitch)
        {
            smoothStartAlt = startAlt;
            smoothEndAlt = endAlt;
            smoothStartPitch = startPitch;
            smoothEndPitch = endPitch;
            currentSteering = SteeringMode.SmoothPitchAlt;

            MsgDrawer.main.Log($"Smooth Pitch: {startAlt:0}m->{endAlt:0}m ({startPitch:0.#}°->{endPitch:0.#}°)");

            bool climbing = endAlt >= startAlt;
            while (true)
            {
                Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    if (rocket == null) yield break;
                }

                double alt = rocket.location.Value.Height;
                if (CanUpdateDetailText())
                {
                    TryComputeDesiredPitch(rocket, out float curPitch, out float desiredPitch);
                    CurrentDetailText = $"Alt: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(endAlt)} | {curPitch:0.#}°->{desiredPitch:0.#}°";
                }

                if (climbing ? (alt >= endAlt) : (alt <= endAlt))
                    break;

                yield return null;
            }

            targetFixedPitch = endPitch;
            currentSteering = SteeringMode.FixedPitch;
        }

        static void SetRocketThrottle(Rocket rocket, float value)
        {
            if (rocket == null || rocket.throttle == null) return;
            float clamped = Mathf.Clamp01(value);
            rocket.throttle.throttlePercent.Value = clamped;
            rocket.throttle.throttleOn.Value = clamped > 0.004f;
        }

        void MaybeDeployLandingLegs(Rocket rocket, double trueAGL, double vr, double vDown, bool inBurn)
        {
            if (landLegsDeployed) return;

            double denom = inBurn
                ? Math.Max(1.0, vDown + landTouchdownSpeed)
                : Math.Max(0.5, vDown);
            double tti = inBurn
                ? (2.0 * trueAGL) / denom
                : trueAGL / denom;

            if (vr < -0.5 && trueAGL <= AutoLandTuning.LegDeployMaxAlt &&
                (tti <= AutoLandTuning.LegDeployTimeToImpact || trueAGL <= AutoLandTuning.LegDeployMinAlt))
            {
                DeployLandingLegs(rocket);
            }
        }

        float ComputeClosedLoopBurnThrottle(
            double trueAGL,
            double vV,
            double vDown,
            float currentPitch,
            float cmdPitch,
            double g,
            double effectiveMaxAccel,
            double aDesiredCurve,
            float minActiveThrottle,
            float fdt)
        {
            if (effectiveMaxAccel <= 0.01)
            {
                landSmoothedThrottle = 0f;
                return 0f;
            }

            double vTd = landTouchdownSpeed;
            double hEff = Math.Max(0.0, trueAGL - AutoLandTuning.FlareAltitudeMeters);
            double vTarget = -Math.Sqrt(vTd * vTd + 2.0 * aDesiredCurve * hEff);
            double vErr = vTarget - vV;

            if (!landVertDerivSeeded)
            {
                landPrevVertVelErr = vErr;
                landFilteredVertErrDot = 0.0;
                landVertDerivSeeded = true;
            }
            else
            {
                double rawDot = (vErr - landPrevVertVelErr) / fdt;
                landFilteredVertErrDot = landFilteredVertErrDot * 0.80 + rawDot * 0.20;
                landPrevVertVelErr = vErr;
            }

            float rawThrottle;
            double hoverCutoffVv = landPhase == LandingPhase.TerminalAlignment ? 0.10 : 0.15;
            if (vV > hoverCutoffVv && trueAGL > 0.8)
            {
                rawThrottle = 0f;
            }
            else
            {
                double altBlend = Math.Max(0.0, Math.Min(1.0, hEff / 2.5));
                double spdBlend = Math.Max(0.0, Math.Min(1.0, (vDown - vTd) / 2.5));
                double aFf = g + aDesiredCurve * altBlend * spdBlend;
                double auCmd = Math.Max(0.0, aFf + AutoLandTuning.ThrottleKp * vErr + AutoLandTuning.ThrottleKd * landFilteredVertErrDot);
                double cosTilt = Math.Max(0.35, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
                rawThrottle = Mathf.Clamp01((float)((auCmd / cosTilt) / effectiveMaxAccel));

                if (Mathf.Abs(currentPitch) > AutoLandTuning.TipOverCutoffTiltDeg)
                {
                    rawThrottle = 0f;
                }
                else
                {
                    float attErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, cmdPitch));
                    if (attErr > AutoLandTuning.TipOverCutoffTiltDeg)
                    {
                        rawThrottle = 0f;
                    }
                    else if (attErr > 30f)
                    {
                        rawThrottle *= Mathf.Lerp(1f, 0.15f, (attErr - 30f) / 25f);
                    }
                    else if (landPhase == LandingPhase.TerminalAlignment &&
                             auCmd > 0.05 && rawThrottle < minActiveThrottle &&
                             !(trueAGL <= 1.0 && Math.Abs(vV) < 0.8 && vErr <= 0.0))
                    {
                        rawThrottle = minActiveThrottle;
                    }
                }
            }

            landSmoothedThrottle = Mathf.MoveTowards(landSmoothedThrottle, rawThrottle, AutoLandTuning.ThrottleSlewPerSec * fdt);
            return landSmoothedThrottle;
        }

        void CompleteTouchdown(Rocket rocket)
        {
            SetRocketThrottle(rocket, 0f);
            ResetAutoLandState();
            landCompleted = true;
            currentSteering = SteeringMode.Manual;
            currentTurnOutput = 0f;
            if (rocket != null && rocket.arrowkeys != null)
                rocket.arrowkeys.turnAxis.Value = 0f;

            CurrentDetailText = "Touchdown Cutoff | AGL: 0 m";
            MsgDrawer.main.Log(Localization.T(
                $"Mendarat mulus di {landResolvedName}!",
                $"Smooth touchdown at {landResolvedName}!"));
        }

        void AbortAutoLandCutoff(Rocket rocket, string detailText, string logMsg)
        {
            SetRocketThrottle(rocket, 0f);
            ResetAutoLandState();
            landCompleted = true;
            currentSteering = SteeringMode.Manual;
            currentTurnOutput = 0f;
            if (rocket != null && rocket.arrowkeys != null)
                rocket.arrowkeys.turnAxis.Value = 0f;

            CurrentDetailText = detailText;
            if (!string.IsNullOrEmpty(logMsg))
                MsgDrawer.main.Log(logMsg);
        }

        static bool PredictBallisticImpact(
            SFS.WorldBase.Planet planet,
            Double2 startPos,
            Double2 startVel,
            double planetRadius,
            double targetSurfaceHeight,
            double liveMass,
            double dragAreaEstimate,
            bool hasAtmo,
            double atmoHeight,
            out double impactAngleRad,
            out double timeToImpact)
        {
            double px = startPos.x;
            double py = startPos.y;
            double vx = startVel.x;
            double vy = startVel.y;
            double surfaceR = planetRadius + Math.Max(0.0, targetSurfaceHeight);
            double mu = (planet != null && planet.mass > 1.0) ? planet.mass : (9.8 * planetRadius * planetRadius);
            double invMassDrag = (1.5 * 1.15 * dragAreaEstimate) / Math.Max(0.5, liveMass);
            double t = 0.0;

            for (int step = 0; step < 180; step++)
            {
                double r2 = px * px + py * py;
                double r = Math.Sqrt(r2);
                if (r <= surfaceR)
                {
                    impactAngleRad = Math.Atan2(py, px);
                    timeToImpact = t;
                    return true;
                }

                double alt = r - planetRadius;
                double dt = alt < 3000.0 ? 0.5 : (alt < 12000.0 ? 1.0 : 1.5);

                double invR3 = 1.0 / (r2 * r);
                double ax = -mu * px * invR3;
                double ay = -mu * py * invR3;

                if (hasAtmo && alt < atmoHeight && planet != null)
                {
                    double density = planet.GetAtmosphericDensity(Math.Max(0.0, alt));
                    if (density > 1e-9)
                    {
                        double spd = Math.Sqrt(vx * vx + vy * vy);
                        double dragDecel = invMassDrag * density * spd;
                        ax -= dragDecel * vx;
                        ay -= dragDecel * vy;
                    }
                }

                double nvx = vx + ax * dt;
                double nvy = vy + ay * dt;
                double npx = px + 0.5 * (vx + nvx) * dt;
                double npy = py + 0.5 * (vy + nvy) * dt;
                double nr = Math.Sqrt(npx * npx + npy * npy);

                if (nr <= surfaceR)
                {
                    double denom = r - nr;
                    double frac = denom > 1e-6 ? Math.Max(0.0, Math.Min(1.0, (r - surfaceR) / denom)) : 0.5;
                    double ix = px + (npx - px) * frac;
                    double iy = py + (npy - py) * frac;
                    impactAngleRad = Math.Atan2(iy, ix);
                    timeToImpact = t + dt * frac;
                    return true;
                }

                px = npx;
                py = npy;
                vx = nvx;
                vy = nvy;
                t += dt;
            }

            impactAngleRad = Math.Atan2(py, px);
            timeToImpact = t;
            return false;
        }

        // Pengontrol Hoverslam Falcon 9-Style Berbasis Fisika Real-Time di FixedUpdate
        void StepAutoLandPhysics(Rocket rocket)
        {
            if (landCompleted)
            {
                autoLandActive = false;
                return;
            }
            if (rocket == null || rocket.rb2d == null || rocket.partHolder == null || rocket.throttle == null)
                return;

            if (!TryGetLivePlanetaryKinematics(rocket, out SFS.WorldBase.Planet planet, out Double2 pos, out Double2 vel, out Double2 upD, out Double2 rightD))
            {
                ResetAutoLandState();
                return;
            }

            double r = pos.magnitude;
            double planetRadius = planet != null ? Math.Max(1.0, planet.Radius) : Math.Max(1.0, r - rocket.location.Value.Height);
            double g = planet != null
                ? planet.GetGravity(r)
                : SfsReflectionHelper.GetPlanetGravityAtRadius(null, r, planetRadius);
            if (double.IsNaN(g) || double.IsInfinity(g) || g <= 0.01)
                g = 9.8;

            double rocketAngleRad = Math.Atan2(pos.y, pos.x);
            double terrainUnder = planet != null ? planet.GetTerrainHeightAtAngle(rocketAngleRad, true) : 0.0;
            if (double.IsNaN(terrainUnder) || double.IsInfinity(terrainUnder))
                terrainUnder = 0.0;
            double surfaceHeight = Math.Max(terrainUnder, 0.0);
            double targetSurfHeight = Math.Max(landTargetTerrainHeight, 0.0);

            double altSeaLevel = r - planetRadius;
            double comAboveLocalTerrain = altSeaLevel - surfaceHeight;

            double deltaPhi = SfsReflectionHelper.WrapAngleRadians(rocketAngleRad - landTargetAngleRad);
            double signedDistToTarget = deltaPhi * planetRadius;

            double comAboveRef = Math.Abs(signedDistToTarget) < 60.0
                ? Math.Min(comAboveLocalTerrain, altSeaLevel - targetSurfHeight)
                : comAboveLocalTerrain;

            Vector2 localUp = upD.ToVector2;
            Vector2 velF = vel.ToVector2;
            double vV = Double2.Dot(vel, upD);
            double vH = Double2.Dot(vel, rightD);
            double vDown = Math.Max(0.0, -vV);
            double totalSpeed = vel.magnitude;

            Vector2 thrustAxis = GetRocketThrustAxis(rocket);
            float currentPitch = Vector2.SignedAngle(thrustAxis, localUp);

            double lowestOffset = ComputeLowestPointOffset(rocket, localUp);
            double trueAGL = Math.Max(0.0, comAboveRef - lowestOffset);

            float fdt = Mathf.Max(0.002f, Time.fixedDeltaTime);
            if (!landDerivInitialized)
            {
                landPrevVh = vH;
                landFilteredVhDot = 0.0;
                landPrevVertVelErr = 0.0;
                landFilteredVertErrDot = 0.0;
                landVertDerivSeeded = false;
                landDerivInitialized = true;
            }
            else
            {
                double rawVhDot = (vH - landPrevVh) / fdt;
                landFilteredVhDot = landFilteredVhDot * 0.75 + rawVhDot * 0.25;
                landPrevVh = vH;
            }

            // Fisika akselerasi aktual hanya dari engine yang AKTIF (engineOn) & berbahan bakar
            ComputeActiveEnginePhysics(rocket, thrustAxis, out double activeMaxAccel, out int activeEngineCount, out bool hasDisabledEngines);

            // Cutoff 1: Bahan bakar habis total (tidak ada lagi dorongan tersedia)
            if (activeMaxAccel <= 0.01 && !hasDisabledEngines &&
                (activeEngineCount == 0 ? GetRocketFuelPercent(rocket, false) <= 0.05f : GetRocketFuelPercent(rocket, true) <= 0.05f))
            {
                AbortAutoLandCutoff(
                    rocket,
                    "Fuel Empty Cutoff | Thr: 0%",
                    Localization.T("Auto-Land: Bahan bakar habis, mesin dimatikan.", "Auto-Land: Out of fuel, engines cut off."));
                return;
            }

            // Cutoff 2: Proteksi miring / terguling di permukaan (< 10m AGL & miring > 55 deg)
            if (trueAGL < AutoLandTuning.TipOverCutoffAltitude &&
                Mathf.Abs(currentPitch) > AutoLandTuning.TipOverCutoffTiltDeg)
            {
                AbortAutoLandCutoff(
                    rocket,
                    $"Safety Cutoff | Tilt:{Mathf.Abs(currentPitch):0.#}°",
                    Localization.T("Auto-Land: Cutoff darurat (roket miring dekat permukaan).", "Auto-Land: Tip-over safety cutoff near surface."));
                return;
            }

            // Cutoff 3: Mendarat / mencebur ke laut dengan aman (tanpa syarat kecepatan horizontal agar tidak nyangkut di air)
            bool onSurface = IsRocketOnSurface(rocket);
            bool onWater = rocket.floating;
            if (landPhase != LandingPhase.BoostbackBurn || trueAGL < AutoLandTuning.TipOverCutoffAltitude)
            {
                bool cleanTouchdown = trueAGL <= AutoLandTuning.TouchdownAglThreshold &&
                                      Math.Abs(vV) < AutoLandTuning.TouchdownMaxVertSpeed;
                bool groundContact = onSurface && trueAGL <= 6.0 && Math.Abs(vV) <= 4.0;
                bool waterSplashdown = onWater && trueAGL <= 4.0 && Math.Abs(vV) <= 4.0;

                if (cleanTouchdown || groundContact || waterSplashdown)
                {
                    CompleteTouchdown(rocket);
                    return;
                }
            }

            if (activeMaxAccel <= 0.01 && !landWarnedNoThrust)
            {
                landWarnedNoThrust = true;
                MsgDrawer.main.Log(Localization.T(
                    hasDisabledEngines
                        ? "Auto-Land: Tidak ada mesin aktif (nyalakan/stage mesin)!"
                        : "Auto-Land: Tidak ada mesin aktif atau bahan bakar habis!",
                    hasDisabledEngines
                        ? "Auto-Land: No active engine enabled!"
                        : "Auto-Land: No active engine or out of fuel!"));
            }

            double effectiveMaxAccel = activeMaxAccel > 0.01 ? activeMaxAccel : 0.0;
            double twr = effectiveMaxAccel / Math.Max(0.1, g);
            if (effectiveMaxAccel > 0.01 && twr < AutoLandTuning.LowTwrWarningThreshold && !landWarnedLowTwr)
            {
                landWarnedLowTwr = true;
                MsgDrawer.main.Log(Localization.T(
                    $"Auto-Land: TWR rendah ({twr:0.00}), menyalakan mesin lebih awal.",
                    $"Auto-Land: Low TWR ({twr:0.00}), igniting early."));
            }

            float twrBlend = Mathf.Clamp01((float)((twr - 1.10) / 0.50));
            double nominalThrottle = AutoLandTuning.LowTwrMaxNominalThrottle +
                (AutoLandTuning.NominalBurnThrottle - AutoLandTuning.LowTwrMaxNominalThrottle) * twrBlend;

            double cosTilt = Math.Max(0.35, Math.Cos(Math.Abs(currentPitch) * Math.PI / 180.0));
            double accelForPlan = effectiveMaxAccel > 0.01 ? effectiveMaxAccel : Math.Max(g * 1.35, 13.0);
            double maxCurveDecel = Math.Max(g * AutoLandTuning.MaxHoverslamDecelG, 24.0);

            double aNetUpright = Math.Max(0.5, accelForPlan * nominalThrottle - g);
            double aNetTilted = Math.Max(0.5, accelForPlan * nominalThrottle * cosTilt - g);
            double aDesiredCurve = Math.Min(aNetUpright, maxCurveDecel);
            double aBrakePlan = Math.Min(aNetTilted, maxCurveDecel);
            double aRetroPlan = Math.Min(Math.Max(0.5, accelForPlan * nominalThrottle - g * cosTilt), maxCurveDecel);

            double dVert = Math.Max(0.0, vDown * vDown - landTouchdownSpeed * landTouchdownSpeed) / (2.0 * aBrakePlan);
            double dDiag = (vDown * totalSpeed) / (2.0 * aRetroPlan);
            double burnTriggerAlt = Math.Max(dVert, dDiag) * AutoLandTuning.BurnIgnitionSafetyMargin +
                                    vDown * AutoLandTuning.IgnitionResponseSeconds +
                                    AutoLandTuning.IgnitionAltitudeBufferMeters;

            SfsReflectionHelper.GetPlanetAtmosphereInfo(planet, out bool hasAtmo, out double atmoHeight);
            SfsReflectionHelper.ComputeOrbitalElements(pos.x, pos.y, vel.x, vel.y, r, planetRadius, g, out _, out double pe);

            // Prediksi titik jatuh balistik lengkung planet + drag atmosfer
            bool impactHitsSurface = true;
            double impactAngleRad = rocketAngleRad;
            double predictedError = signedDistToTarget;
            if (!landPhaseInitialized || landPhase == LandingPhase.BoostbackBurn || landPhase == LandingPhase.BallisticDescent)
            {
                double liveMass = rocket.mass != null ? rocket.mass.GetMass() : rocket.rb2d.mass;
                if (liveMass <= 0.5) liveMass = Math.Max(0.5, rocket.rb2d.mass);
                double dragAreaEst = Math.Max(1.8, Math.Min(6.5, rocket.GetSizeRadius() * 0.35));

                impactHitsSurface = PredictBallisticImpact(
                    planet, pos, vel, planetRadius, targetSurfHeight,
                    liveMass, dragAreaEst, hasAtmo, atmoHeight,
                    out impactAngleRad, out _);

                predictedError = impactHitsSurface
                    ? SfsReflectionHelper.WrapAngleRadians(impactAngleRad - landTargetAngleRad) * planetRadius
                    : signedDistToTarget;
            }

            if (!landPhaseInitialized)
            {
                landPhaseInitialized = true;
                landBoostbackInitialSign = predictedError >= 0.0 ? 1.0 : -1.0;

                if (trueAGL <= AutoLandTuning.TerminalPhaseAltitude && vV < 1.0)
                {
                    landPhase = LandingPhase.TerminalAlignment;
                }
                else if (trueAGL <= burnTriggerAlt + 20.0 && vV < -1.0)
                {
                    landPhase = LandingPhase.HoverslamBurn;
                }
                else if ((!impactHitsSurface && pe > 2000.0) ||
                         (trueAGL > AutoLandTuning.MinBoostbackAltitude &&
                          trueAGL > burnTriggerAlt * 1.25 &&
                          Math.Abs(predictedError) > 150.0 &&
                          (vV > -150.0 || trueAGL > 6000.0)))
                {
                    landPhase = LandingPhase.BoostbackBurn;
                }
                else
                {
                    landPhase = LandingPhase.BallisticDescent;
                }
            }

            switch (landPhase)
            {
                case LandingPhase.BoostbackBurn:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;

                    // Penjaga Ketinggian Ketat: jangan pernah Boostback di dekat permukaan (< 3000m AGL)
                    bool tooLowForBoostback = trueAGL <= AutoLandTuning.MinBoostbackAltitude ||
                                              (trueAGL <= Math.Max(burnTriggerAlt * 1.25, AutoLandTuning.MinBoostbackAltitude) && vV < -20.0);
                    if (tooLowForBoostback)
                    {
                        SetRocketThrottle(rocket, 0f);
                        landPhase = trueAGL <= burnTriggerAlt ? LandingPhase.HoverslamBurn : LandingPhase.BallisticDescent;
                        nextDetailTextTime = 0f;
                        break;
                    }

                    // Deorbit dari orbit stabil (belum memotong permukaan)
                    if (!impactHitsSurface && pe > 2000.0)
                    {
                        currentSteering = SteeringMode.Retrograde;
                        if (Math.Abs(signedDistToTarget) > planetRadius * 0.25)
                        {
                            SetRocketThrottle(rocket, 0f);
                            if (CanUpdateDetailText())
                                CurrentDetailText = $"Boostback [Orbit] | {landResolvedName}: {SfsReflectionHelper.FormatMeters(Math.Abs(signedDistToTarget))}";
                        }
                        else
                        {
                            float retroDeg = velF.sqrMagnitude > 4f ? Vector2.SignedAngle(-velF.normalized, localUp) : 0f;
                            float retroErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, retroDeg));
                            SetRocketThrottle(rocket, (retroErr <= AutoLandTuning.BoostbackAlignToleranceDeg && effectiveMaxAccel > 0.01) ? 0.65f : 0f);
                            if (CanUpdateDetailText())
                                CurrentDetailText = $"Deorbit Burn | Pe:{SfsReflectionHelper.FormatMeters(pe)} | P:{currentPitch:0.#}°";
                        }
                        break;
                    }

                    bool withinTarget = Math.Abs(predictedError) <= AutoLandTuning.BoostbackStopErrorMeters;
                    bool crossedTarget = landBoostbackStarted && (predictedError * landBoostbackInitialSign <= 0.0);

                    if (withinTarget || crossedTarget)
                    {
                        SetRocketThrottle(rocket, 0f);
                        landPhase = LandingPhase.BallisticDescent;
                        currentSteering = velF.sqrMagnitude > 4f ? SteeringMode.Retrograde : SteeringMode.FixedPitch;
                        if (currentSteering == SteeringMode.FixedPitch) targetFixedPitch = 0f;
                        if (CanUpdateDetailText(true))
                            CurrentDetailText = $"Ballistic Descent | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Burn:{SfsReflectionHelper.FormatMeters(burnTriggerAlt)}";
                        break;
                    }

                    // predictedError < 0 berarti jatuh di TIMUR Space Center -> tembak ke BARAT (pitch negatif)
                    // predictedError > 0 berarti jatuh di BARAT Space Center -> tembak ke TIMUR (pitch positif)
                    double dirSign = predictedError >= 0.0 ? 1.0 : -1.0;
                    float loftBlend = Mathf.Clamp01((float)((20.0 - vV) / 80.0));
                    float corrPitch = (float)(dirSign * Mathf.Lerp(84f, 68f, loftBlend));

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = corrPitch;

                    // Flip sebelum menyalakan mesin: throttle 0% sampai hidung mengarah <= 18 deg dari target
                    float pitchErr = Mathf.Abs(Mathf.DeltaAngle(currentPitch, corrPitch));
                    bool alignedForBurn = pitchErr <= AutoLandTuning.BoostbackAlignToleranceDeg && effectiveMaxAccel > 0.01;
                    if (alignedForBurn)
                    {
                        landBoostbackStarted = true;
                        float corrThrottle = Mathf.Clamp((float)(Math.Abs(predictedError) / 2200.0), 0.12f, 1.0f);
                        if (pitchErr > 10f)
                            corrThrottle *= Mathf.Lerp(1f, 0.45f, (pitchErr - 10f) / 8f);
                        SetRocketThrottle(rocket, corrThrottle);
                    }
                    else
                    {
                        SetRocketThrottle(rocket, 0f);
                    }

                    if (CanUpdateDetailText())
                    {
                        string modeTag = alignedForBurn ? "Burn" : "Flip";
                        CurrentDetailText = $"Boostback [{modeTag}] | Miss:{SfsReflectionHelper.FormatMeters(predictedError)} | P:{currentPitch:0.#}°";
                    }
                    break;
                }

                case LandingPhase.BallisticDescent:
                {
                    autoLandBurnActive = false;
                    autoLandHighAuthSteering = true;
                    landSmoothedThrottle = 0f;
                    SetRocketThrottle(rocket, 0f);

                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, false);

                    if (trueAGL <= AutoLandTuning.TargetChaseDisableAltitude)
                    {
                        // Di bawah 500m jangan mengejar pad; tahan posisi retrograde atau tegak
                        if (velF.sqrMagnitude > 9f && vV < -2.0)
                        {
                            float retroPitch = Mathf.Clamp(Vector2.SignedAngle(-velF.normalized, localUp), -AutoLandTuning.HoverslamMaxTiltDeg, AutoLandTuning.HoverslamMaxTiltDeg);
                            currentSteering = SteeringMode.FixedPitch;
                            targetFixedPitch = retroPitch;
                        }
                        else
                        {
                            currentSteering = SteeringMode.FixedPitch;
                            targetFixedPitch = 0f;
                        }
                    }
                    else if (hasAtmo && altSeaLevel < atmoHeight * 0.85 && vV < -10.0 && velF.sqrMagnitude > 25.0)
                    {
                        float retroPitch = Vector2.SignedAngle(-velF.normalized, localUp);
                        float aeroTrim = Mathf.Clamp((float)(predictedError * 0.004), -5f, 5f);
                        currentSteering = SteeringMode.FixedPitch;
                        targetFixedPitch = Mathf.Clamp(retroPitch + aeroTrim, -45f, 45f);
                    }
                    else if (velF.sqrMagnitude > 4f && !(Math.Abs(vH) < 2.0 && vV > -3.0))
                    {
                        currentSteering = SteeringMode.Retrograde;
                    }
                    else
                    {
                        currentSteering = SteeringMode.FixedPitch;
                        targetFixedPitch = 0f;
                    }

                    bool enteringBurn = (vV < -1.0 && trueAGL <= burnTriggerAlt) || trueAGL <= AutoLandTuning.TerminalPhaseAltitude + 10.0;
                    if (enteringBurn)
                    {
                        landPhase = LandingPhase.HoverslamBurn;
                        landBurnPitchInit = false;
                        landVertDerivSeeded = false;
                        landPrevVertVelErr = 0.0;
                        landFilteredVertErrDot = 0.0;
                        nextDetailTextTime = 0f;
                    }

                    if (CanUpdateDetailText(enteringBurn))
                        CurrentDetailText = $"Ballistic Descent | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | Burn:{SfsReflectionHelper.FormatMeters(burnTriggerAlt)}";
                    break;
                }

                case LandingPhase.HoverslamBurn:
                {
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;
                    MaybeDeployLandingLegs(rocket, trueAGL, vV, vDown, true);

                    // Batas kemiringan ketat: 20 deg (>500m) -> 5 deg (80m) -> 0 deg (<=25m)
                    float maxTilt;
                    if (trueAGL <= AutoLandTuning.StrictVerticalAltitude)
                    {
                        maxTilt = 0f;
                    }
                    else if (trueAGL <= AutoLandTuning.LowAltTiltThreshold)
                    {
                        float band = (float)((trueAGL - AutoLandTuning.StrictVerticalAltitude) /
                                             (AutoLandTuning.LowAltTiltThreshold - AutoLandTuning.StrictVerticalAltitude));
                        maxTilt = Mathf.Lerp(0f, AutoLandTuning.LowAltMaxTiltDeg, Mathf.Clamp01(band));
                    }
                    else if (trueAGL <= AutoLandTuning.TargetChaseDisableAltitude)
                    {
                        float band = (float)((trueAGL - AutoLandTuning.LowAltTiltThreshold) /
                                             (AutoLandTuning.TargetChaseDisableAltitude - AutoLandTuning.LowAltTiltThreshold));
                        maxTilt = Mathf.Lerp(AutoLandTuning.LowAltMaxTiltDeg, AutoLandTuning.HoverslamMaxTiltDeg, Mathf.Clamp01(band));
                    }
                    else
                    {
                        maxTilt = AutoLandTuning.HoverslamMaxTiltDeg;
                    }

                    // Di bawah 500m AGL, matikan pengejaran target — fokus redam kecepatan horizontal & vertikal
                    double vHDes = 0.0;
                    if (trueAGL > AutoLandTuning.TargetChaseDisableAltitude && Math.Abs(signedDistToTarget) < 1200.0)
                    {
                        float biasFactor = Mathf.Clamp01((float)((trueAGL - AutoLandTuning.TargetChaseDisableAltitude) / 200.0));
                        double tGoEst = vDown > 1.0 ? (2.0 * trueAGL) / Math.Max(1.0, vDown + landTouchdownSpeed) : 8.0;
                        double targetVhRaw = (2.0 * signedDistToTarget) / Math.Max(2.0, tGoEst);
                        vHDes = Math.Max(-18.0, Math.Min(18.0, targetVhRaw)) * biasFactor;
                    }

                    double vHErr = vHDes - vH;
                    double horizAccelCmd = AutoLandTuning.HorizVelKp * vHErr - AutoLandTuning.HorizVelKd * landFilteredVhDot;

                    float cmdPitch;
                    if (maxTilt <= 0.1f || (Math.Abs(vHErr) < 0.15 && Math.Abs(landFilteredVhDot) < 0.25 && maxTilt <= 3.0f))
                        cmdPitch = 0f;
                    else
                        cmdPitch = Mathf.Clamp((float)(Math.Atan2(horizAccelCmd, Math.Max(1.0, g + aDesiredCurve)) * (180.0 / Math.PI)), -maxTilt, maxTilt);

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = Mathf.MoveTowards(targetFixedPitch, cmdPitch, AutoLandTuning.PitchSlewDegPerSec * fdt);

                    float appliedThrottle = ComputeClosedLoopBurnThrottle(
                        trueAGL, vV, vDown, currentPitch, cmdPitch,
                        g, effectiveMaxAccel, aDesiredCurve,
                        0.01f, fdt);
                    SetRocketThrottle(rocket, appliedThrottle);

                    bool enteringTerminal = trueAGL <= AutoLandTuning.TerminalPhaseAltitude;
                    if (enteringTerminal)
                    {
                        landPhase = LandingPhase.TerminalAlignment;
                        nextDetailTextTime = 0f;
                    }

                    if (CanUpdateDetailText())
                        CurrentDetailText = $"Hoverslam | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | V:{vV:0.#} H:{vH:0.#} | Thr:{appliedThrottle * 100f:0}%";
                    break;
                }

                case LandingPhase.TerminalAlignment:
                {
                    autoLandBurnActive = true;
                    autoLandHighAuthSteering = true;
                    if (!landLegsDeployed)
                        DeployLandingLegs(rocket);

                    float cmdPitch;
                    if (trueAGL <= AutoLandTuning.StrictVerticalAltitude || Math.Abs(vH) <= 0.20)
                    {
                        cmdPitch = 0f;
                    }
                    else
                    {
                        float upperBand = (float)((trueAGL - AutoLandTuning.StrictVerticalAltitude) /
                                                  Math.Max(1.0, AutoLandTuning.TerminalPhaseAltitude - AutoLandTuning.StrictVerticalAltitude));
                        float maxTilt = Mathf.Lerp(0f, 1.5f, Mathf.Clamp01(upperBand));
                        double horizAccelCmd = -AutoLandTuning.HorizVelKp * vH - AutoLandTuning.HorizVelKd * landFilteredVhDot;
                        cmdPitch = Mathf.Clamp((float)(Math.Atan2(horizAccelCmd, Math.Max(1.0, g)) * (180.0 / Math.PI)), -maxTilt, maxTilt);
                    }

                    if (!landBurnPitchInit)
                    {
                        targetFixedPitch = currentPitch;
                        landBurnPitchInit = true;
                    }

                    currentSteering = SteeringMode.FixedPitch;
                    targetFixedPitch = Mathf.MoveTowards(targetFixedPitch, cmdPitch, AutoLandTuning.PitchSlewDegPerSec * fdt);

                    float appliedThrottle = ComputeClosedLoopBurnThrottle(
                        trueAGL, vV, vDown, currentPitch, cmdPitch,
                        g, effectiveMaxAccel, aDesiredCurve,
                        0.005f, fdt);
                    SetRocketThrottle(rocket, appliedThrottle);

                    if (CanUpdateDetailText())
                    {
                        string legTxt = landHasLegs ? "ON" : "N/A";
                        CurrentDetailText = $"Terminal Align | AGL:{SfsReflectionHelper.FormatMeters(trueAGL)} | V:{vV:0.#} H:{vH:0.#} | Legs:{legTxt}";
                    }
                    break;
                }

                case LandingPhase.TouchdownCutoff:
                default:
                    CompleteTouchdown(rocket);
                    break;
            }
        }

        // Jalankan Auto-Land Falcon 9-Style (sinkron penuh dengan FixedUpdate physics)
        IEnumerator ExecuteAutoLand(string landmarkQuery, float touchdownSpeed)
        {
            ResetAutoLandState();
            yield return StartCoroutine(WaitForActiveRocket(5f));
            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            if (rocket == null) yield break;

            SfsReflectionHelper.TryResolveLandmark(
                rocket,
                landmarkQuery,
                launchpadAngleRad,
                launchPlanetName,
                out landResolvedName,
                out landTargetAngleRad,
                out landTargetTerrainHeight);

            landTouchdownSpeed = touchdownSpeed > 0.1f
                ? Mathf.Clamp(touchdownSpeed, AutoLandTuning.MinTouchdownSpeed, AutoLandTuning.MaxTouchdownSpeed)
                : AutoLandTuning.DefaultTouchdownSpeed;

            RefreshLandingComponentCache(rocket);
            autoLandActive = true;

            MsgDrawer.main.Log(Localization.T(
                $"Auto-Land -> Target: {landResolvedName}",
                $"Auto-Land -> Target: {landResolvedName}"));

            while (autoLandActive)
            {
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    if (rocket == null)
                    {
                        if (!landCompleted)
                            ResetAutoLandState();
                        break;
                    }
                }

                yield return null;
                rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            }
        }

        // Pembaca Fuel Akurat: dukung globalGroups (Total), localGroups (Stage) & ResourceModule langsung
        float GetRocketFuelPercent(Rocket rocket, bool stageTankOnly)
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
                    SFS.Parts.Modules.ResourceModule[] modules = rocket.partHolder.GetModules<SFS.Parts.Modules.ResourceModule>();
                    if (modules != null && modules.Length > 0)
                    {
                        tempDirectResourceModules.Clear();
                        tempSeenResourceModules.Clear();

                        for (int i = 0; i < modules.Length; i++)
                        {
                            var m = modules[i];
                            if (m == null) continue;
                            var target = m.parent != null ? m.parent : m;
                            if (tempSeenResourceModules.Add(target))
                                tempDirectResourceModules.Add(target);
                        }

                        if (TryComputePercentFromModules(tempDirectResourceModules, stageTankOnly, out float directPct))
                        {
                            tempDirectResourceModules.Clear();
                            tempSeenResourceModules.Clear();
                            return directPct;
                        }
                        tempDirectResourceModules.Clear();
                        tempSeenResourceModules.Clear();
                    }
                }
            }
            catch { }

            return 0f;
        }

        bool TryComputePercentFromModules(IList<SFS.Parts.Modules.ResourceModule> modules, bool takeLowestTank, out float percentResult)
        {
            percentResult = 0f;
            if (modules == null || modules.Count == 0) return false;

            double totalAmount = 0;
            double totalCapacity = 0;
            double lowestPercent = 100.0;
            bool foundAny = false;

            for (int i = 0; i < modules.Count; i++)
            {
                var item = modules[i];
                if (item == null) continue;
                if (TryReadResourceModule(item, out double amt, out double cap, out double directPct))
                {
                    foundAny = true;
                    double pct100 = cap > 0.0001 ? (amt / cap) * 100.0 : directPct * 100.0;
                    pct100 = Math.Max(0.0, Math.Min(100.0, pct100));

                    if (cap > 0.0001)
                    {
                        totalAmount += amt;
                        totalCapacity += cap;
                    }
                    else
                    {
                        totalAmount += directPct;
                        totalCapacity += 1.0;
                    }

                    if (pct100 < lowestPercent)
                        lowestPercent = pct100;
                }
            }

            if (!foundAny) return false;

            if (takeLowestTank)
            {
                percentResult = Mathf.Clamp((float)lowestPercent, 0f, 100f);
                return true;
            }

            if (totalCapacity > 0.0001)
            {
                percentResult = Mathf.Clamp((float)((totalAmount / totalCapacity) * 100.0), 0f, 100f);
                return true;
            }

            return false;
        }

        bool TryReadResourceModule(SFS.Parts.Modules.ResourceModule rm, out double amount, out double capacity, out double directPercent01)
        {
            amount = 0;
            capacity = 0;
            directPercent01 = 0;
            if (rm == null) return false;

            bool hasPct = !object.ReferenceEquals(rm.resourcePercent, null);
            if (hasPct) directPercent01 = rm.resourcePercent.Value;

            capacity = rm.TotalResourceCapacity;
            amount = rm.ResourceAmount;
            bool hasCap = !double.IsNaN(capacity) && !double.IsInfinity(capacity) && capacity > 0.0001;
            bool hasAmt = !double.IsNaN(amount) && !double.IsInfinity(amount);

            if (hasCap)
            {
                if (!hasAmt && hasPct)
                    amount = capacity * directPercent01;
                return hasAmt || hasPct;
            }

            bool hasWet = !object.ReferenceEquals(rm.wetMass, null) && rm.wetMass.Value > 0.0001;
            if (hasWet && hasPct)
            {
                double wet = rm.wetMass.Value;
                bool hasDry = !object.ReferenceEquals(rm.dryMassPercent, null);
                double usable = hasDry ? wet * Math.Max(0.01, 1.0 - rm.dryMassPercent.Value) : wet;
                capacity = usable;
                amount = usable * directPercent01;
                return true;
            }

            if (hasPct)
            {
                capacity = 1.0;
                amount = directPercent01;
                return true;
            }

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
                var p = parts[i];
                if (p == null) continue;
                liveParts.Add(p);
                Vector3 pos = p.transform.localPosition;
                if (pos.x < minX) minX = pos.x;
                if (pos.y < minY) minY = pos.y;
            }

            return liveParts;
        }

        void MatchCommandParts(FlightCommand cmd, List<Component> liveParts, float minX, float minY)
        {
            if (cmd == null || cmd.Type != CommandType.ActivateParts || cmd.TargetParts == null) return;

            List<Component> matched = new List<Component>();
            foreach (var sig in cmd.TargetParts)
            {
                Component bestMatch = null;
                float bestDist = 0.6f;

                foreach (var lp in liveParts)
                {
                    if (matched.Contains(lp)) continue;
                    if (lp.name != sig.PartName) continue;

                    Vector3 pos = lp.transform.localPosition;
                    float dx = (pos.x - minX) - sig.RelX;
                    float dy = (pos.y - minY) - sig.RelY;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);

                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestMatch = lp;
                    }
                }

                if (bestMatch != null)
                    matched.Add(bestMatch);
            }

            resolvedPartTargets[cmd] = matched;
        }

        void ResolvePartTargetsOnLaunchpad(Rocket rocket)
        {
            resolvedPartTargets.Clear();
            List<Component> liveParts = GetRocketPartsList(rocket, out float minX, out float minY);
            if (liveParts.Count == 0) return;

            foreach (var grp in ProgramStorage.Groups)
                ResolveCommandListParts(grp.Commands, liveParts, minX, minY);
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
            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                if (rocket == null) yield break;
            }

            SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out double alt, out double ap, out double pe, out double vr);

            if (vr <= 0 && !double.IsInfinity(ap) && (ap - alt) > 150.0)
            {
                while (true)
                {
                    if (rocket == null)
                    {
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                        if (rocket == null) yield break;
                    }

                    SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                    if (CanUpdateDetailText())
                        CurrentDetailText = Localization.T(
                            $"Menunggu naik ke Ap ({SfsReflectionHelper.FormatMeters(ap)})",
                            $"Waiting to climb to Ap ({SfsReflectionHelper.FormatMeters(ap)})");
                    if (vr > 0.5) break;
                    yield return null;
                    rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                }
            }

            while (true)
            {
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    if (rocket == null) yield break;
                }

                SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                if (CanUpdateDetailText())
                    CurrentDetailText = Localization.T(
                        $"Menuju Ap: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(ap)}",
                        $"To Ap: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(ap)}");
                if (vr <= 0.0) break;
                yield return null;
                rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            }
        }

        IEnumerator WaitUntilReachPeriapsis()
        {
            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                if (rocket == null) yield break;
            }

            SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out double alt, out double ap, out double pe, out double vr);

            if (vr >= 0 && (alt - pe) > 150.0)
            {
                while (true)
                {
                    if (rocket == null)
                    {
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                        if (rocket == null) yield break;
                    }

                    SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                    if (CanUpdateDetailText())
                        CurrentDetailText = Localization.T(
                            $"Menunggu turun ke Pe ({SfsReflectionHelper.FormatMeters(pe)})",
                            $"Waiting to descend to Pe ({SfsReflectionHelper.FormatMeters(pe)})");
                    if (vr < -0.5) break;
                    yield return null;
                    rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                }
            }

            while (true)
            {
                if (rocket == null)
                {
                    yield return StartCoroutine(WaitForActiveRocket(5f));
                    rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    if (rocket == null) yield break;
                }

                SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out alt, out ap, out pe, out vr);
                if (CanUpdateDetailText())
                    CurrentDetailText = Localization.T(
                        $"Menuju Pe: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(pe)}",
                        $"To Pe: {SfsReflectionHelper.FormatMeters(alt)} / {SfsReflectionHelper.FormatMeters(pe)}");
                if (vr >= 0.0) break;
                yield return null;
                rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            }
        }

        IEnumerator ExecuteProgram()
        {
            while (PlayerController.main == null || !(PlayerController.main.player.Value is Rocket))
            {
                yield return null;
            }

            Rocket initialRocket = PlayerController.main.player.Value as Rocket;
            ResolvePartTargetsOnLaunchpad(initialRocket);

            if (!launchpadCaptured && initialRocket != null)
            {
                Location startLoc = initialRocket.location.Value;
                launchpadAngleRad = Math.Atan2(startLoc.position.y, startLoc.position.x);
                launchPlanetName = SfsReflectionHelper.GetPlanetName(startLoc.planet);
                launchpadCaptured = true;
            }

            CurrentPhaseName = Localization.T("Persiapan", "Standby");
            CurrentRunningText = Localization.T("Memulai dalam 1 detik...", "Starting in 1 second...");
            BuildUpcomingQueue(0, -1, -1, false);
            FlightMonitorUI.RefreshDisplay();

            yield return new WaitForSeconds(1f);

            StatusState = MonitorStatusState.Running;
            StatusBadge = Localization.T("BERJALAN", "RUNNING");
            MsgDrawer.main.Log(Localization.T("Flight Program Dimulai!", "Flight Program Started!"));

            int groupCount = ProgramStorage.Groups.Count;
            for (int g = 0; g < groupCount; g++)
            {
                if (g >= ProgramStorage.Groups.Count) break;
                var group = ProgramStorage.Groups[g];
                if (group.Commands.Count == 0) continue;

                yield return StartCoroutine(WaitForActiveRocket(5f));
                if (PlayerController.main == null || !(PlayerController.main.player.Value is Rocket))
                {
                    MsgDrawer.main.Log(Localization.T("Roket aktif tidak ditemukan, menghentikan program.", "Active rocket lost, stopping program."));
                    break;
                }

                CurrentPhaseName = group.Name;
                CurrentRunningText = Localization.T($"Memulai Fase: {group.Name}", $"Starting Phase: {group.Name}");
                CurrentDetailText = "";
                BuildUpcomingQueue(g, 0, -1, false);
                FlightMonitorUI.RefreshDisplay();
                MsgDrawer.main.Log(Localization.T($"=== Fase: {group.Name} ===", $"=== Phase: {group.Name} ==="));
                yield return null;

                int cmdCount = group.Commands.Count;
                for (int c = 0; c < cmdCount; c++)
                {
                    if (c >= group.Commands.Count) break;
                    yield return StartCoroutine(ExecuteSingleCommand(g, c, -1, group.Commands[c]));
                }
            }

            Rocket finalRocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            ClearRcsThrustOutput(finalRocket);

            if (currentSteering != SteeringMode.Manual)
            {
                float settleElapsed = 0f;
                while (settleElapsed < 30f)
                {
                    finalRocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    if (finalRocket == null)
                    {
                        yield return StartCoroutine(WaitForActiveRocket(5f));
                        finalRocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                        if (finalRocket == null) break;
                    }

                    if (TryGetAttitudeStatus(finalRocket, out float angleErr, out float pitchRate))
                    {
                        if (CanUpdateDetailText())
                            CurrentDetailText = Localization.T(
                                $"Menstabilkan arah: selisih {angleErr:0.#}°",
                                $"Aligning attitude: err {angleErr:0.#}°");
                        if (Mathf.Abs(angleErr) <= 1.5f && Mathf.Abs(pitchRate) <= 1.5f)
                            break;
                    }
                    else
                    {
                        break;
                    }

                    settleElapsed += Time.deltaTime;
                    yield return null;
                }

                StatusState = MonitorStatusState.Hold;
                StatusBadge = Localization.T("HOLD AUTOPILOT", "AUTOPILOT HOLD");
                CurrentRunningText = Localization.T("Selesai (Autopilot menahan arah)", "Completed (Autopilot holding)");
                CurrentDetailText = "";
                UpcomingQueue.Clear();
                FlightMonitorUI.RefreshDisplay();
                MsgDrawer.main.Log(Localization.T("Flight Program Selesai (Autopilot Hold)!", "Flight Program Completed (Autopilot Hold)!"));
            }
            else
            {
                if (finalRocket != null && finalRocket.arrowkeys != null)
                    finalRocket.arrowkeys.turnAxis.Value = 0f;

                currentTurnOutput = 0f;
                StatusState = MonitorStatusState.Completed;
                StatusBadge = Localization.T("SELESAI", "COMPLETED");
                CurrentRunningText = Localization.T("Semua perintah selesai!", "All commands completed!");
                CurrentDetailText = "";
                UpcomingQueue.Clear();
                FlightMonitorUI.RefreshDisplay();
                MsgDrawer.main.Log(Localization.T("Flight Program Selesai!", "Flight Program Completed!"));
            }
        }

        IEnumerator ExecuteSingleCommand(int gIdx, int cIdx, int sIdx, FlightCommand cmd)
        {
            if (cmd == null) yield break;

            Rocket rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
            if (rocket == null)
            {
                yield return StartCoroutine(WaitForActiveRocket(5f));
                rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                if (rocket == null) yield break;
            }

            CurrentRunningText = cmd.GetDisplayText();
            CurrentDetailText = "";
            nextDetailTextTime = 0f;
            BuildUpcomingQueue(gIdx, cIdx, sIdx, cmd.IsLogicBlock);
            FlightMonitorUI.RefreshDisplay();

            switch (cmd.Type)
            {
                case CommandType.SetThrottle:
                    rocket.throttle.throttlePercent.Value = cmd.Value;
                    rocket.throttle.throttleOn.Value = cmd.Value > 0f;
                    MsgDrawer.main.Log($"Throttle -> {(int)(cmd.Value * 100)}%");
                    break;

                case CommandType.WaitSeconds:
                    float remaining = cmd.Value;
                    while (remaining > 0f)
                    {
                        if (CanUpdateDetailText())
                            CurrentDetailText = Localization.T($"Sisa: {remaining:0.0} dtk", $"Remaining: {remaining:0.0} s");
                        yield return null;
                        remaining -= Time.deltaTime;
                    }
                    break;

                case CommandType.ActivateStage:
                    ActivateNextStage(rocket);
                    yield return new WaitForSeconds(0.25f);
                    break;

                case CommandType.ActivateParts:
                    ActivateTargetedParts(cmd, rocket);
                    yield return new WaitForSeconds(0.25f);
                    break;

                case CommandType.LockPitch:
                    targetFixedPitch = cmd.Value;
                    currentSteering = SteeringMode.FixedPitch;
                    MsgDrawer.main.Log($"Autopilot Pitch -> {cmd.Value:0.#}°");
                    break;

                case CommandType.SmoothPitchByAltitude:
                    yield return StartCoroutine(ExecuteSmoothPitchByAltitude(cmd.Value, cmd.Value2, cmd.Value3, cmd.Value4));
                    break;

                case CommandType.LockPrograde:
                    currentSteering = SteeringMode.Prograde;
                    MsgDrawer.main.Log("Autopilot -> Lock Prograde");
                    break;

                case CommandType.LockRetrograde:
                    currentSteering = SteeringMode.Retrograde;
                    MsgDrawer.main.Log("Autopilot -> Lock Retrograde");
                    break;

                case CommandType.UnlockSteering:
                    currentSteering = SteeringMode.Manual;
                    currentTurnOutput = 0f;
                    rocket.arrowkeys.turnAxis.Value = 0f;
                    MsgDrawer.main.Log("Autopilot Pitch -> Manual");
                    break;

                case CommandType.AutoLandLandmark:
                    float tdSpeed = cmd.Value > 0.1f ? cmd.Value : 2.5f;
                    yield return StartCoroutine(ExecuteAutoLand(cmd.TextParam, tdSpeed));
                    break;

                case CommandType.SetRcsState:
                    if (rocket.arrowkeys != null)
                    {
                        bool turnOn = cmd.Value >= 0.5f;
                        if (turnOn && GetRcsModules(rocket).Length == 0)
                        {
                            MsgDrawer.main.Log(Localization.T("Roket tidak punya RCS!", "Rocket has no RCS!"));
                        }
                        else
                        {
                            if (!turnOn)
                                ClearRcsThrustOutput(rocket);
                            rocket.arrowkeys.rcs.Value = turnOn;
                            MsgDrawer.main.Log(turnOn ? "RCS -> ON" : "RCS -> OFF");
                        }
                    }
                    break;

                case CommandType.RcsThrust:
                    yield return StartCoroutine(ExecuteRcsThrust(cmd.TextParam, cmd.Value));
                    break;

                case CommandType.WaitAltitudeAbove:
                case CommandType.WhenAltitudeAbove:
                    while (true)
                    {
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                            if (rocket == null) break;
                        }
                        if (rocket.location.Value.Height >= cmd.Value) break;
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Alt: {SfsReflectionHelper.FormatMeters(rocket.location.Value.Height)} / {SfsReflectionHelper.FormatMeters(cmd.Value)}";
                        yield return null;
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    }
                    if (rocket != null && cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.WaitAltitudeBelow:
                case CommandType.WhenAltitudeBelow:
                    while (true)
                    {
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                            if (rocket == null) break;
                        }
                        if (rocket.location.Value.Height <= cmd.Value) break;
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Alt: {SfsReflectionHelper.FormatMeters(rocket.location.Value.Height)} -> <= {SfsReflectionHelper.FormatMeters(cmd.Value)}";
                        yield return null;
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    }
                    if (rocket != null && cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.WaitApoapsisAbove:
                case CommandType.WhenApoapsisAbove:
                    while (true)
                    {
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                            if (rocket == null) break;
                        }
                        SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out _, out double ap, out _, out _);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Ap: {SfsReflectionHelper.FormatMeters(ap)} / {SfsReflectionHelper.FormatMeters(cmd.Value)}";
                        if (ap >= cmd.Value) break;
                        yield return null;
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    }
                    if (rocket != null && cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.WaitPeriapsisAbove:
                case CommandType.WhenPeriapsisAbove:
                    while (true)
                    {
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                            if (rocket == null) break;
                        }
                        SfsReflectionHelper.ComputeOrbitalTelemetry(rocket, out _, out _, out double pe, out _);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Pe: {SfsReflectionHelper.FormatMeters(pe)} / {SfsReflectionHelper.FormatMeters(cmd.Value)}";
                        if (pe >= cmd.Value) break;
                        yield return null;
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    }
                    if (rocket != null && cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.WaitReachApoapsis:
                case CommandType.WhenReachApoapsis:
                    yield return StartCoroutine(WaitUntilReachApoapsis());
                    if (cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.WaitReachPeriapsis:
                case CommandType.WhenReachPeriapsis:
                    yield return StartCoroutine(WaitUntilReachPeriapsis());
                    if (cmd.IsLogicBlock)
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    break;

                case CommandType.WhenFuelBelow:
                case CommandType.IfFuelBelow:
                    while (true)
                    {
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                            if (rocket == null) break;
                        }
                        float f = GetRocketFuelPercent(rocket, false);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Total Fuel: {f:0.#}% -> <= {cmd.Value:0.#}%";
                        if (f <= cmd.Value + 0.05f) break;
                        yield return null;
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    }
                    if (rocket != null)
                    {
                        MsgDrawer.main.Log(Localization.T(
                            $"Fuel <= {cmd.Value:0.#}%! Menjalankan {cmd.SubCommands.Count} sub-blok...",
                            $"Fuel <= {cmd.Value:0.#}%! Running {cmd.SubCommands.Count} sub-block(s)..."));
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;

                case CommandType.WhenStageFuelBelow:
                    while (true)
                    {
                        if (rocket == null)
                        {
                            yield return StartCoroutine(WaitForActiveRocket(5f));
                            rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                            if (rocket == null) break;
                        }
                        float f = GetRocketFuelPercent(rocket, true);
                        if (CanUpdateDetailText())
                            CurrentDetailText = $"Stage Fuel: {f:0.#}% -> <= {cmd.Value:0.#}%";
                        if (f <= cmd.Value + 0.05f) break;
                        yield return null;
                        rocket = PlayerController.main != null ? PlayerController.main.player.Value as Rocket : null;
                    }
                    if (rocket != null)
                    {
                        MsgDrawer.main.Log(Localization.T(
                            $"Stage Fuel <= {cmd.Value:0.#}%! Menjalankan {cmd.SubCommands.Count} sub-blok...",
                            $"Stage Fuel <= {cmd.Value:0.#}%! Running {cmd.SubCommands.Count} sub-block(s)..."));
                        yield return StartCoroutine(ExecuteSubCommands(gIdx, cIdx, cmd.SubCommands));
                    }
                    break;
            }
        }

        IEnumerator ExecuteSubCommands(int gIdx, int cIdx, List<FlightCommand> subCommands)
        {
            if (subCommands == null) yield break;
            for (int s = 0; s < subCommands.Count; s++)
            {
                yield return StartCoroutine(ExecuteSingleCommand(gIdx, cIdx, s, subCommands[s]));
            }
        }

        void ActivateTargetedParts(FlightCommand cmd, Rocket rocket)
        {
            List<Component> validTargets = new List<Component>();
            if (resolvedPartTargets.TryGetValue(cmd, out List<Component> targets) && targets != null)
            {
                foreach (var p in targets)
                {
                    if (p != null) validTargets.Add(p);
                }
            }

            if (validTargets.Count == 0 && cmd != null && cmd.TargetParts != null && cmd.TargetParts.Count > 0 && rocket != null)
            {
                ResolveSingleCommandParts(cmd, rocket);
                if (resolvedPartTargets.TryGetValue(cmd, out targets) && targets != null)
                {
                    foreach (var p in targets)
                    {
                        if (p != null) validTargets.Add(p);
                    }
                }
            }

            if (validTargets.Count == 0)
            {
                MsgDrawer.main.Log(Localization.T("Part target tidak ditemukan!", "Target parts not found!"));
                return;
            }

            SFS.Parts.UsePartData.SharedData sharedData = new SFS.Parts.UsePartData.SharedData(true);

            int activated = 0;
            foreach (var part in validTargets)
            {
                if (part == null) continue;
                if (ActivateSinglePart(part, sharedData))
                    activated++;
            }

            try
            {
                sharedData.onPostPartsActivation?.Invoke();
            }
            catch { }

            MsgDrawer.main.Log(Localization.T(
                $"Aktifkan {activated} part terpilih!",
                $"Activated {activated} selected part(s)!"));
        }

        bool ActivateSinglePart(Component part, SFS.Parts.UsePartData.SharedData sharedData)
        {
            try
            {
                if (part is SFS.Parts.Part sfsPart && sfsPart.onPartUsed != null && sharedData != null)
                {
                    SFS.Parts.UsePartData useData = new SFS.Parts.UsePartData(sharedData, null);
                    sfsPart.onPartUsed.Invoke(useData);
                    return true;
                }
            }
            catch { }

            bool anyTriggered = false;
            var engines = part.GetComponentsInChildren<SFS.Parts.Modules.EngineModule>(true);
            for (int i = 0; i < engines.Length; i++)
            {
                if (engines[i] != null)
                {
                    engines[i].ToggleEngine();
                    anyTriggered = true;
                }
            }
            var boosters = part.GetComponentsInChildren<SFS.Parts.Modules.BoosterModule>(true);
            for (int i = 0; i < boosters.Length; i++)
            {
                if (boosters[i] != null)
                {
                    boosters[i].Fire();
                    anyTriggered = true;
                }
            }
            var moves = part.GetComponentsInChildren<SFS.Parts.Modules.MoveModule>(true);
            for (int i = 0; i < moves.Length; i++)
            {
                if (moves[i] != null)
                {
                    moves[i].Toggle();
                    anyTriggered = true;
                }
            }

            return anyTriggered;
        }

        void ActivateNextStage(Rocket rocket)
        {
            if (rocket.staging == null || rocket.staging.stages == null || rocket.staging.stages.Count == 0)
            {
                MsgDrawer.main.Log(Localization.T("Tidak ada Stage tersisa!", "No stages remaining!"));
                return;
            }

            Stage nextStage = rocket.staging.stages[0];

            StagingDrawer drawer = StagingDrawer.main ?? UnityEngine.Object.FindFirstObjectByType<StagingDrawer>();
            if (drawer != null)
            {
                if (stagingDrawerUseStageMethod != null)
                {
                    stagingDrawerUseStageMethod.Invoke(drawer, new object[] { nextStage });
                    MsgDrawer.main.Log(Localization.T("Stage Diaktifkan!", "Stage Activated!"));
                    return;
                }

                if (stagingDrawerUseFirstMethod != null)
                {
                    stagingDrawerUseFirstMethod.Invoke(drawer, null);
                    MsgDrawer.main.Log(Localization.T("Stage Diaktifkan!", "Stage Activated!"));
                    return;
                }
            }

            if (stageDirectUseMethod != null)
            {
                stageDirectUseMethod.Invoke(nextStage, new object[] { rocket });
                MsgDrawer.main.Log(Localization.T("Stage Diaktifkan!", "Stage Activated!"));
                return;
            }

            MsgDrawer.main.Log(Localization.T("Gagal memicu Stage.", "Failed to activate stage."));
        }
    }
}