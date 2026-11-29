using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using SFS.Builds;
using UnityEngine;

namespace SFSFlightProgram
{
    internal static class BlueprintLinkPatchState
    {
        [ThreadStatic]
        internal static int LoadBlueprintDepth;

        [ThreadStatic]
        internal static int LoadPersistentDepth;

        internal static Blueprint LastLoadedBlueprintObj;
        internal static string LastLoadedBlueprintFolder;
        internal static float LastLoadedBlueprintTime = -999f;

        static readonly Dictionary<Type, PropertyInfo> pathPropCache = new Dictionary<Type, PropertyInfo>();
        static readonly Dictionary<Type, PropertyInfo> locationPropCache = new Dictionary<Type, PropertyInfo>();
        static bool resolvedBlueprintsRoot = false;
        static string cachedBlueprintsRoot = null;

        internal static string ExtractFolderPath(object folderObj)
        {
            if (folderObj == null) return null;
            try
            {
                if (folderObj is string str)
                    return str;

                Type t = folderObj.GetType();
                if (!pathPropCache.TryGetValue(t, out PropertyInfo pathProp))
                {
                    pathProp = t.GetProperty("Path", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    pathPropCache[t] = pathProp;
                }
                if (pathProp != null)
                {
                    string val = pathProp.GetValue(folderObj, null) as string;
                    if (!string.IsNullOrEmpty(val))
                        return val;
                }

                if (!locationPropCache.TryGetValue(t, out PropertyInfo locProp))
                {
                    locProp = t.GetProperty("Location", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    locationPropCache[t] = locProp;
                }
                if (locProp != null)
                {
                    string val = locProp.GetValue(folderObj, null) as string;
                    if (!string.IsNullOrEmpty(val))
                        return val;
                }

                return folderObj.ToString();
            }
            catch
            {
                return null;
            }
        }

        static string NormalizeFolderPath(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            try
            {
                return Path.GetFullPath(raw.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return raw.Trim()
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }

        static string GetBlueprintsRootPath()
        {
            if (resolvedBlueprintsRoot)
                return cachedBlueprintsRoot;

            resolvedBlueprintsRoot = true;
            try
            {
                Assembly sfsAsm = typeof(Blueprint).Assembly;
                Type fileLocationsType = sfsAsm.GetType("FileLocations");
                if (fileLocationsType != null)
                {
                    PropertyInfo bpProp = fileLocationsType.GetProperty("BlueprintsFolder",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    object bpFolder = bpProp != null ? bpProp.GetValue(null, null) : null;
                    string rawPath = ExtractFolderPath(bpFolder);
                    cachedBlueprintsRoot = NormalizeFolderPath(rawPath);
                }
            }
            catch
            {
                cachedBlueprintsRoot = null;
            }
            return cachedBlueprintsRoot;
        }

        internal static bool IsBlueprintSaveFolder(string folderPath)
        {
            string normFolder = NormalizeFolderPath(folderPath);
            if (string.IsNullOrEmpty(normFolder))
                return false;

            if (normFolder.IndexOf("\\Persistent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normFolder.IndexOf("/Persistent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normFolder.EndsWith("Persistent", StringComparison.OrdinalIgnoreCase) ||
                normFolder.IndexOf("\\Worlds\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normFolder.IndexOf("/Worlds/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normFolder.IndexOf("\\Cache\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normFolder.IndexOf("/Cache/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normFolder.IndexOf("\\Temp\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                normFolder.IndexOf("/Temp/", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            string blueprintsRoot = GetBlueprintsRootPath();
            if (!string.IsNullOrEmpty(blueprintsRoot))
            {
                string prefix = blueprintsRoot + Path.DirectorySeparatorChar;
                string altPrefix = blueprintsRoot + Path.AltDirectorySeparatorChar;
                return normFolder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                       normFolder.StartsWith(altPrefix, StringComparison.OrdinalIgnoreCase);
            }

            return normFolder.IndexOf("\\Blueprints\\", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   normFolder.IndexOf("/Blueprints/", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    [HarmonyPatch(typeof(Blueprint), "Save")]
    public static class BlueprintSaveLinksPatch
    {
        static void Postfix(object path)
        {
            try
            {
                string folderPath = BlueprintLinkPatchState.ExtractFolderPath(path);
                if (!BlueprintLinkPatchState.IsBlueprintSaveFolder(folderPath))
                    return;

                ProbeLinkManager.SaveLinksForBlueprintFolder(folderPath);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BlueprintSaveLinks", "Blueprint.Save links hook error", ex);
            }
        }
    }

    [HarmonyPatch(typeof(Blueprint), "TryLoad")]
    public static class BlueprintTryLoadLinksPatch
    {
        static void Postfix(object path, Blueprint blueprint, bool __result)
        {
            try
            {
                if (!__result || blueprint == null)
                    return;

                string folderPath = BlueprintLinkPatchState.ExtractFolderPath(path);
                if (!BlueprintLinkPatchState.IsBlueprintSaveFolder(folderPath))
                    return;

                BlueprintLinkPatchState.LastLoadedBlueprintObj = blueprint;
                BlueprintLinkPatchState.LastLoadedBlueprintFolder = folderPath;
                BlueprintLinkPatchState.LastLoadedBlueprintTime = Time.unscaledTime;
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BlueprintTryLoadLinks", "Blueprint.TryLoad links hook error", ex);
            }
        }
    }

    [HarmonyPatch(typeof(BuildState), "LoadPersistent")]
    public static class BuildStateLoadPersistentPatch
    {
        static void Prefix()
        {
            BlueprintLinkPatchState.LoadPersistentDepth++;
        }

        static void Finalizer(Exception __exception)
        {
            if (BlueprintLinkPatchState.LoadPersistentDepth > 0)
                BlueprintLinkPatchState.LoadPersistentDepth--;
        }
    }

    [HarmonyPatch(typeof(BuildState), "LoadBlueprint")]
    public static class BuildStateLoadBlueprintPatch
    {
        static void Prefix()
        {
            BlueprintLinkPatchState.LoadBlueprintDepth++;
        }

        static void Postfix(Blueprint blueprint)
        {
            try
            {
                if (BlueprintLinkPatchState.LoadPersistentDepth > 0)
                    return;

                bool matched = blueprint != null &&
                               ReferenceEquals(blueprint, BlueprintLinkPatchState.LastLoadedBlueprintObj) &&
                               (Time.unscaledTime - BlueprintLinkPatchState.LastLoadedBlueprintTime) <= 2.5f &&
                               !string.IsNullOrEmpty(BlueprintLinkPatchState.LastLoadedBlueprintFolder);

                string folderPath = matched ? BlueprintLinkPatchState.LastLoadedBlueprintFolder : null;
                if (matched)
                {
                    BlueprintLinkPatchState.LastLoadedBlueprintObj = null;
                    BlueprintLinkPatchState.LastLoadedBlueprintFolder = null;
                }

                ProbeLinkManager.LoadLinksForBlueprintFolder(folderPath, isImportAdd: false);
                WorkspaceDragController.Instance?.SchedulePostLoadBlueprintRebind(folderPath);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BuildStateLoadBlueprint", "BuildState.LoadBlueprint links hook error", ex);
            }
        }

        static void Finalizer(Exception __exception)
        {
            if (BlueprintLinkPatchState.LoadBlueprintDepth > 0)
                BlueprintLinkPatchState.LoadBlueprintDepth--;
        }
    }

    [HarmonyPatch(typeof(BuildState), "SpawnBlueprint")]
    public static class BuildStateSpawnBlueprintPatch
    {
        static void Postfix(Blueprint blueprint)
        {
            try
            {
                if (BlueprintLinkPatchState.LoadBlueprintDepth > 0 || BlueprintLinkPatchState.LoadPersistentDepth > 0)
                    return;

                ProbeLinkManager.LoadLinksForBlueprintFolder(null, isImportAdd: true);
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BuildStateSpawnBlueprint", "BuildState.SpawnBlueprint import hook error", ex);
            }
        }
    }

    [HarmonyPatch(typeof(BuildState), "Clear")]
    public static class BuildStateClearLinksPatch
    {
        static void Postfix()
        {
            try
            {
                if (BlueprintLinkPatchState.LoadBlueprintDepth > 0 || BlueprintLinkPatchState.LoadPersistentDepth > 0)
                    return;

                ProbeLinkManager.ClearAllLinks();
                ProbeLinkManager.RefreshBuildUiAndHighlighter();
            }
            catch (Exception ex)
            {
                CompatLog.ErrorThrottled("BuildStateClearLinks", "BuildState.Clear links hook error", ex);
            }
        }
    }
}

