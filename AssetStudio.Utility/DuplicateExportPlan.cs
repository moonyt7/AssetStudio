using System;
using System.Collections.Generic;
using System.IO;

namespace AssetStudio
{
    /// <summary>
    /// Decides which export items collide with another item in the same batch.
    ///
    /// A bundle can contain two different assets that share the same type and name (for example two
    /// Spine models both called `ssraboluo`). The copies of different types are NOT listed in the
    /// same order in the serialized file (e.g. the first Texture2D may belong to the second model),
    /// so grouping per type by list order mixes two models into one folder. Instead the copy of
    /// each asset is resolved by following object references (SkeletonDataAsset -> skeleton/atlas
    /// assets -> material -> texture), and each model's copies go into `&lt;modelName&gt;/_1`,
    /// `&lt;modelName&gt;/_2`, ... folders with their original names.
    /// </summary>
    public static class DuplicateExportPlan
    {
        private static readonly string[] ModelSuffixes =
        {
            "_SkeletonDataAsset",
            "_SkeletonData",
            "_Atlas",
            "_Material",
        };

        public sealed class Result
        {
            public int[] CopyIndex;   // 0 = unique, 1..n = copy number for colliding items
            public string[] Folder;   // model folder name for colliding items, null otherwise
        }

        /// <summary>
        /// `exportDirs`, `typeStrings`, `names` and `assets` are parallel arrays describing each
        /// export item. Returns the copy index (1-based for keys that occur more than once, 0 for
        /// unique keys) and, for colliding items, the model folder they belong to.
        /// </summary>
        public static Result Build(IReadOnlyList<string> exportDirs, IReadOnlyList<string> typeStrings, IReadOnlyList<string> names,
            IReadOnlyList<AssetStudio.Object> assets = null)
        {
            var n = exportDirs == null ? 0 : exportDirs.Count;
            var result = new Result { CopyIndex = new int[n], Folder = new string[n] };
            if (n == 0) return result;

            var keys = new string[n];
            var totals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < n; i++)
            {
                var dir = exportDirs[i] ?? string.Empty;
                var type = typeStrings != null && i < typeStrings.Count ? (typeStrings[i] ?? string.Empty) : string.Empty;
                var name = names != null && i < names.Count ? (names[i] ?? string.Empty) : string.Empty;
                keys[i] = dir + "\u0001" + type + "\u0001" + name;
                totals.TryGetValue(keys[i], out var c);
                totals[keys[i]] = c + 1;
            }

            var isDup = new bool[n];
            var groupId = new int[n];
            var groupIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < n; i++)
            {
                isDup[i] = totals[keys[i]] > 1;
                if (!isDup[i]) continue;
                if (!groupIds.TryGetValue(keys[i], out var gid))
                {
                    gid = groupIds.Count;
                    groupIds[keys[i]] = gid;
                }
                groupId[i] = gid;
            }

            var parent = new int[n];
            var groups = new Dictionary<int, HashSet<int>>();
            for (var i = 0; i < n; i++)
            {
                parent[i] = i;
                if (isDup[i])
                {
                    groups[i] = new HashSet<int> { groupId[i] };
                }
            }

            int Find(int x)
            {
                while (parent[x] != x)
                {
                    parent[x] = parent[parent[x]];
                    x = parent[x];
                }
                return x;
            }

            void TryUnion(int a, int b)
            {
                var ra = Find(a);
                var rb = Find(b);
                if (ra == rb) return;
                // A valid model cluster holds at most one copy of each (type + name) group.
                // An edge that would put two copies of the same group together is a shared
                // reference (e.g. a common companion asset), so it must not merge clusters.
                var ga = groups[ra];
                var gb = groups[rb];
                foreach (var g in gb)
                {
                    if (ga.Contains(g)) return;
                }
                if (ga.Count < gb.Count)
                {
                    var t = ra; ra = rb; rb = t;
                    var tg = ga; ga = gb; gb = tg;
                }
                parent[rb] = ra;
                foreach (var g in gb) ga.Add(g);
                groups.Remove(rb);
            }

            // Follow PPtr references stored in each duplicated object's raw bytes.
            if (assets != null && assets.Count >= n)
            {
                var bySource = new Dictionary<object, Dictionary<long, int>>(ReferenceEqualityComparer.Instance);
                for (var i = 0; i < n; i++)
                {
                    if (!isDup[i]) continue;
                    var obj = assets[i];
                    if (obj == null || obj.assetsFile == null || obj.m_PathID == 0) continue;
                    if (!bySource.TryGetValue(obj.assetsFile, out var map))
                    {
                        map = new Dictionary<long, int>();
                        bySource[obj.assetsFile] = map;
                    }
                    if (!map.ContainsKey(obj.m_PathID)) map[obj.m_PathID] = i;
                }

                for (var i = 0; i < n; i++)
                {
                    if (!isDup[i]) continue;
                    var obj = assets[i];
                    if (obj == null || obj.assetsFile == null) continue;
                    if (!bySource.TryGetValue(obj.assetsFile, out var map) || map.Count <= 1) continue;
                    var bytes = ReadObjectBytes(obj);
                    if (bytes == null || bytes.Length < 8) continue;

                    foreach (var kv in map)
                    {
                        if (kv.Value == i || kv.Key == 0) continue;
                        var pattern = BitConverter.GetBytes(kv.Key);
                        if (bytes.AsSpan().IndexOf(pattern) >= 0)
                        {
                            TryUnion(i, kv.Value);
                        }
                    }
                }
            }

            // Collect clusters (one per model copy) among duplicated items.
            var clusterMembers = new Dictionary<int, List<int>>();
            for (var i = 0; i < n; i++)
            {
                if (!isDup[i]) continue;
                var root = Find(i);
                if (!clusterMembers.TryGetValue(root, out var list))
                {
                    list = new List<int>();
                    clusterMembers[root] = list;
                }
                list.Add(i);
            }

            // Resolve each cluster's model folder name and its ordering key.
            var clusters = new List<Cluster>();
            foreach (var kv in clusterMembers)
            {
                var members = kv.Value;
                members.Sort();
                var folder = PickFolderName(members, names);
                var order = int.MaxValue;
                foreach (var idx in members)
                {
                    if (IsCoreAsset(typeStrings, names, idx))
                    {
                        order = Math.Min(order, idx);
                    }
                }
                if (order == int.MaxValue) order = members[0];
                clusters.Add(new Cluster
                {
                    Members = members,
                    Folder = folder,
                    Dir = exportDirs[members[0]] ?? string.Empty,
                    Order = order,
                });
            }

            // Generic-only clusters (e.g. a SkeletonGraphic not linked by references) join the
            // single model folder of their export dir when there is exactly one.
            var foldersByDir = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in clusters)
            {
                if (c.Folder == null) continue;
                if (!foldersByDir.TryGetValue(c.Dir, out var set))
                {
                    set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foldersByDir[c.Dir] = set;
                }
                set.Add(c.Folder);
            }
            foreach (var c in clusters)
            {
                if (c.Folder != null) continue;
                if (foldersByDir.TryGetValue(c.Dir, out var set) && set.Count == 1)
                {
                    foreach (var folder in set) c.Folder = folder;
                }
                else
                {
                    var nm = names != null && c.Members[0] < names.Count ? names[c.Members[0]] : string.Empty;
                    c.Folder = GetModelFolderName(nm, out _);
                }
            }

            // Number the copies of each (export dir, model folder) by first core-asset order.
            var ordered = new Dictionary<string, List<Cluster>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in clusters)
            {
                var key = c.Dir + "\u0001" + c.Folder;
                if (!ordered.TryGetValue(key, out var list))
                {
                    list = new List<Cluster>();
                    ordered[key] = list;
                }
                list.Add(c);
            }
            foreach (var kv in ordered)
            {
                var list = kv.Value;
                list.Sort((a, b) => a.Order.CompareTo(b.Order));
                for (var k = 0; k < list.Count; k++)
                {
                    var c = list[k];
                    foreach (var idx in c.Members)
                    {
                        result.CopyIndex[idx] = k + 1;
                        result.Folder[idx] = c.Folder;
                    }
                }
            }

            return result;
        }

        private sealed class Cluster
        {
            public List<int> Members;
            public string Folder;
            public string Dir;
            public int Order;
        }

        private static string PickFolderName(List<int> members, IReadOnlyList<string> names)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var firstSeen = new List<string>();
            foreach (var idx in members)
            {
                var nm = names != null && idx < names.Count ? names[idx] : string.Empty;
                var folder = GetModelFolderName(nm, out var looksLikeModel);
                if (!looksLikeModel) continue;
                if (!counts.TryGetValue(folder, out var c))
                {
                    firstSeen.Add(folder);
                }
                counts[folder] = c + 1;
            }
            if (counts.Count == 0) return null;

            string best = firstSeen[0];
            var bestCount = counts[best];
            for (var i = 1; i < firstSeen.Count; i++)
            {
                var f = firstSeen[i];
                if (counts[f] > bestCount)
                {
                    best = f;
                    bestCount = counts[f];
                }
            }
            return best;
        }

        private static bool IsCoreAsset(IReadOnlyList<string> typeStrings, IReadOnlyList<string> names, int idx)
        {
            var type = typeStrings != null && idx < typeStrings.Count ? typeStrings[idx] ?? string.Empty : string.Empty;
            var name = names != null && idx < names.Count ? names[idx] ?? string.Empty : string.Empty;
            if (type == "Texture2D") return true;
            if (type == "TextAsset")
            {
                var ext = Path.GetExtension(name);
                if (ext.Equals(".skel", StringComparison.OrdinalIgnoreCase) ||
                    ext.Equals(".atlas", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        private static byte[] ReadObjectBytes(AssetStudio.Object asset)
        {
            var reader = asset?.reader;
            if (reader == null || reader.byteSize == 0) return null;
            var saved = reader.Position;
            try
            {
                reader.Position = reader.byteStart;
                return reader.ReadBytes((int)Math.Min(reader.byteSize, int.MaxValue));
            }
            catch
            {
                return null;
            }
            finally
            {
                try { reader.Position = saved; } catch { }
            }
        }

        /// <summary>
        /// Derives the model folder name from an asset name: drops a trailing extension
        /// (`ssraboluo.skel`, `ssraboluo.png`) and well-known Spine companion suffixes
        /// (`ssraboluo_SkeletonData`, `ssraboluo_Atlas`, ...). `looksLikeModel` is false when
        /// nothing was stripped (the name is not model-specific, e.g. `SkeletonGraphic`).
        /// </summary>
        public static string GetModelFolderName(string assetName, out bool looksLikeModel)
        {
            var stem = (assetName ?? string.Empty).Trim();
            looksLikeModel = false;
            if (stem.Length == 0)
            {
                return "model";
            }

            var ext = Path.GetExtension(stem);
            if (!string.IsNullOrEmpty(ext) && ext.Length < stem.Length)
            {
                stem = stem.Substring(0, stem.Length - ext.Length);
                looksLikeModel = true;
            }

            foreach (var suffix in ModelSuffixes)
            {
                if (stem.Length > suffix.Length && stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    stem = stem.Substring(0, stem.Length - suffix.Length);
                    looksLikeModel = true;
                    break;
                }
            }

            return SanitizeFolderName(stem);
        }

        private static string SanitizeFolderName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "model";
            var invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }
            var cleaned = new string(chars).Trim().TrimEnd('.');
            return cleaned.Length == 0 ? "model" : cleaned;
        }
    }
}
