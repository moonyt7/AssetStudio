using System;
using System.Collections.Generic;
using System.IO;

namespace AssetStudio
{
    /// <summary>
    /// Decides which export items collide with another item in the same batch.
    ///
    /// A bundle can contain two different assets that share the same type and name (for example two
    /// Spine models both called `ssraboluo`). AssetStudio used to append ` (1)`, ` (2)` ... to the
    /// file names, which makes the second atlas still point at the first texture. Instead the
    /// callers export colliding items into `&lt;modelName&gt;/_1`, `&lt;modelName&gt;/_2`, ... folders with
    /// their original names.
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
        /// `exportDirs`, `typeStrings` and `names` are parallel arrays describing each export item.
        /// Returns the copy index (1-based for keys that occur more than once, in first-seen order,
        /// 0 for unique keys) and, for colliding items, the model folder they belong to.
        /// </summary>
        public static Result Build(IReadOnlyList<string> exportDirs, IReadOnlyList<string> typeStrings, IReadOnlyList<string> names)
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

            // Model-looking folder names that occur among duplicate groups, per export dir.
            var modelFoldersByDir = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var modelLike = new bool[n];
            var candidate = new string[n];
            for (var i = 0; i < n; i++)
            {
                if (totals[keys[i]] <= 1) continue;
                var name = names != null && i < names.Count ? (names[i] ?? string.Empty) : string.Empty;
                candidate[i] = GetModelFolderName(name, out var looksLikeModel);
                modelLike[i] = looksLikeModel;
                if (looksLikeModel)
                {
                    var dir = exportDirs[i] ?? string.Empty;
                    if (!modelFoldersByDir.TryGetValue(dir, out var set))
                    {
                        set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        modelFoldersByDir[dir] = set;
                    }
                    set.Add(candidate[i]);
                }
            }

            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < n; i++)
            {
                if (totals[keys[i]] <= 1) continue;

                seen.TryGetValue(keys[i], out var copy);
                copy++;
                seen[keys[i]] = copy;
                result.CopyIndex[i] = copy;

                if (modelLike[i])
                {
                    result.Folder[i] = candidate[i];
                }
                else
                {
                    // Generic companion asset (e.g. SkeletonGraphic). Attach it to the model folder
                    // when the batch contains exactly one duplicated model in that export dir.
                    var dir = exportDirs[i] ?? string.Empty;
                    if (modelFoldersByDir.TryGetValue(dir, out var set) && set.Count == 1)
                    {
                        foreach (var folder in set)
                        {
                            result.Folder[i] = folder;
                        }
                    }
                    else
                    {
                        result.Folder[i] = candidate[i];
                    }
                }
            }

            return result;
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
