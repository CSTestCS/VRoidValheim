using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VRoidValheim
{
    /// <summary>Finds .vrm files and caches loaded avatars (each file is parsed once, then instantiated per player).</summary>
    internal static class AvatarLibrary
    {
        private static readonly Dictionary<string, LoadedAvatar> cache = new Dictionary<string, LoadedAvatar>(StringComparer.OrdinalIgnoreCase);
        public static readonly Dictionary<string, string> Errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static List<string> files = new List<string>();
        private static float lastScan = -100f;

        public static IEnumerable<string> SearchFolders()
        {
            yield return Plugin.AvatarFolder;
            yield return Path.Combine(BepInEx.Paths.GameRootPath, "VRoid");
        }

        public static List<string> Files(bool forceRescan = false)
        {
            if (forceRescan || UnityEngine.Time.realtimeSinceStartup - lastScan > 5f)
            {
                lastScan = UnityEngine.Time.realtimeSinceStartup;
                var found = new List<string>();
                foreach (var dir in SearchFolders())
                {
                    try
                    {
                        if (!Directory.Exists(dir)) continue;
                        foreach (var f in Directory.GetFiles(dir, "*.vrm", SearchOption.AllDirectories))
                        {
                            string name = Path.GetFileName(f);
                            if (!found.Contains(name, StringComparer.OrdinalIgnoreCase)) found.Add(name);
                        }
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogWarning("Cannot scan " + dir + ": " + e.Message);
                    }
                }
                found.Sort(StringComparer.OrdinalIgnoreCase);
                files = found;
            }
            return files;
        }

        public static string FullPath(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            foreach (var dir in SearchFolders())
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    string direct = Path.Combine(dir, fileName);
                    if (File.Exists(direct)) return direct;
                    var match = Directory.GetFiles(dir, "*.vrm", SearchOption.AllDirectories)
                        .FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));
                    if (match != null) return match;
                }
                catch
                {
                    // ignore unreadable folders
                }
            }
            return null;
        }

        public static bool Exists(string fileName)
        {
            return Files().Contains(fileName, StringComparer.OrdinalIgnoreCase);
        }

        public static LoadedAvatar Get(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return null;
            if (cache.TryGetValue(fileName, out var a) && a != null && a.Template) return a;
            if (Errors.ContainsKey(fileName)) return null;

            string path = FullPath(fileName);
            if (path == null)
            {
                Errors[fileName] = "File not found in the avatar folder.";
                return null;
            }
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                a = VrmLoader.Load(path);
                cache[fileName] = a;
                Plugin.Log.LogInfo($"Loaded VRM '{a.Title}' (VRM {(a.VrmVersion == 0 ? "0.x" : "1.0")}, {a.Parts.Count} texture parts, {a.Springs.Count} spring chains) in {sw.ElapsedMilliseconds} ms");
                return a;
            }
            catch (Exception e)
            {
                Errors[fileName] = e.Message;
                Plugin.Log.LogError("Failed to load " + path + ": " + e);
                return null;
            }
        }

        public static IEnumerable<LoadedAvatar> Loaded => cache.Values.Where(v => v != null);

        /// <summary>Drops a cached avatar so it is re-read from disk (and re-applied to players using it).</summary>
        public static void Reload(string fileName)
        {
            Errors.Remove(fileName ?? "");
            var users = AvatarController.All.Where(c => string.Equals(c.CurrentFile, fileName, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var u in users) u.Remove();
            if (fileName != null && cache.TryGetValue(fileName, out var a))
            {
                cache.Remove(fileName);
                a?.Destroy();
            }
            Settings.MarkDirty(); // controllers re-evaluate and re-apply
        }

        public static void ClearErrors() => Errors.Clear();

        /// <summary>Re-reads every loaded avatar (needed after changing rendering options that affect meshes).</summary>
        public static void ReloadAll()
        {
            foreach (var name in cache.Keys.ToList()) Reload(name);
        }
    }
}
