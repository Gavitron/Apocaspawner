using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace Apocaspawner
{
    // Look and condition of a spawned item, using the same FSMs the game's loot spawner uses.
    // The game creates an item from its prefab and then sends it a "Randomize" event. The item's own root FSMs do the rest:
    //   Texture.MaterialArray / Texture.index  - the materials the item can wear (car seats: weathered, clean, ...)
    //   Condition.Condition                    - 0-100 on engines, radiators and wheels
    // Without that event a clone keeps the prefab's values, which is why a spawned seat always had the same look.
    // The material is assigned as the shared asset: Easy Save stores it by reference, so it survives saving.
    internal static class Conditions
    {
        private const string LookFsm = "Texture", LookArray = "MaterialArray", LookIndex = "index";
        private const string WearFsm = "Condition", WearVar = "Condition", RandomizeFsm = "Randomize";
        internal const float WearMax = 100;

        internal struct Look { internal int Index; internal Material Material; }
        internal sealed class Info
        {
            internal readonly List<Look> Looks = new List<Look>();   // empty unless there are at least two to choose from
            internal int DefaultLook;                                // position in Looks of the prefab's own material
            internal bool HasWear;
            internal float LootMin, LootMax = WearMax;               // the range the game rolls for found parts
        }

        // What to apply to the spawned objects. Look is a position in Info.Looks.
        internal struct Choice { internal int Look; internal bool RandomLook, RandomWear; internal float Wear; }

        private static readonly Dictionary<int, Info> Cache = new Dictionary<int, Info>();
        private static readonly Info None = new Info();

        // The entry's choices, or null when it has none. ApocalypterGarage dresses and sets up its own objects, so its entries are left alone.
        internal static Info Of(Entry e)
        {
            if (e == null || e.Prefab == null || e.IsNpc || e.IsPortableRadio || e.GarageKind != 0) return null;
            int id = e.Prefab.GetInstanceID();
            if (!Cache.TryGetValue(id, out var info)) Cache[id] = info = Read(e) ?? None;
            return info == None ? null : info;
        }

        internal static void Invalidate() => Cache.Clear();

        private static Info Read(Entry e)
        {
            try
            {
                var info = new Info();
                var materials = Find(e.Prefab, LookFsm)?.FsmVariables.FindFsmArray(LookArray)?.Values;
                var renderer = e.Prefab.GetComponent<Renderer>();
                if (materials != null && renderer != null && Find(e.Prefab, LookFsm).FsmVariables.FindFsmInt(LookIndex) != null)
                {
                    for (int i = 0; i < materials.Length; i++)
                    {
                        var material = materials[i] as Material;
                        if (material != null && info.Looks.All(l => l.Material != material)) info.Looks.Add(new Look { Index = i, Material = material });
                    }
                    if (info.Looks.Count < 2) info.Looks.Clear();
                    info.DefaultLook = Mathf.Max(0, info.Looks.FindIndex(l => l.Material == renderer.sharedMaterial));
                }
                if (Find(e.Prefab, WearFsm)?.FsmVariables.FindFsmFloat(WearVar) != null)
                {
                    info.HasWear = true;
                    ReadLootRange(e.Prefab, info);
                }
                return info.Looks.Count > 0 || info.HasWear ? info : null;
            }
            catch (Exception ex) { SpawnerPlugin.Log.LogDebug($"Conditions {e.Key}: {ex.Message}"); return null; }
        }

        // The game's roll: RandomFloat(min, max) -> $condition, then SetFsmFloat Condition.Condition = $condition
        private static void ReadLootRange(GameObject prefab, Info info)
        {
            var randomize = Find(prefab, RandomizeFsm);
            if (randomize == null) return;
            if (!randomize.Fsm.Initialized) randomize.Fsm.InitData();   // serialized action data only; nothing runs
            var actions = (randomize.FsmStates ?? new FsmState[0]).SelectMany(s => s.Actions ?? new FsmStateAction[0]).ToArray();
            string rolled = actions.OfType<SetFsmFloat>().FirstOrDefault(a => a.fsmName?.Value == WearFsm && a.variableName?.Value == WearVar)?.setValue?.Name;
            var roll = string.IsNullOrEmpty(rolled) ? null : actions.OfType<RandomFloat>().FirstOrDefault(a => a.storeResult?.Name == rolled);
            if (roll?.min == null || roll.max == null) return;
            info.LootMin = Mathf.Clamp(roll.min.Value, 0, WearMax); info.LootMax = Mathf.Clamp(roll.max.Value, info.LootMin, WearMax);
        }

        private static PlayMakerFSM Find(GameObject go, string fsm)
        { return go.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f != null && f.Fsm != null && f.FsmName == fsm); }

        // Sets a fresh clone's look and condition. Called while it is still inactive in staging, like Contents.Apply.
        internal static void Apply(GameObject go, Entry e, Choice choice)
        {
            var info = Of(e);
            if (go == null || info == null) return;
            var set = new List<string>();
            if (info.Looks.Count > 0)
            {
                var look = info.Looks[choice.RandomLook ? UnityEngine.Random.Range(0, info.Looks.Count) : Mathf.Clamp(choice.Look, 0, info.Looks.Count - 1)];
                Dress(go, look.Material);
                Find(go, LookFsm).FsmVariables.FindFsmInt(LookIndex).Value = look.Index;
                set.Add($"look {look.Index} {look.Material.name}");
            }
            if (info.HasWear)
            {
                float wear = choice.RandomWear ? UnityEngine.Random.Range(info.LootMin, info.LootMax) : Mathf.Clamp(choice.Wear, 0, WearMax);
                Find(go, WearFsm).FsmVariables.FindFsmFloat(WearVar).Value = wear;
                set.Add($"condition {wear.ToString("0.##", CultureInfo.InvariantCulture)}");
            }
            SpawnerPlugin.Log.LogInfo($"{go.name}: {string.Join(", ", set)}");
        }

        // The game's SetMaterial replaces the first material slot only
        private static void Dress(GameObject go, Material material)
        {
            var renderer = go.GetComponent<Renderer>(); var materials = renderer.sharedMaterials;
            if (materials.Length == 0) materials = new Material[1];
            materials[0] = material; renderer.sharedMaterials = materials;
        }

        // Thumbnail of one look. The preview cache keys on material names, so every look gets its own cached picture.
        internal static Texture2D Preview(Entry e, int look)
        {
            var info = Of(e);
            if (info == null || info.Looks.Count == 0 || look == info.DefaultLook) return PreviewCache.GetOrCreate(Replacements.PreviewModel(e));
            var owned = new List<Material>(); GameObject visual = null;
            try
            {
                visual = Replacements.VisualCopy(e.Prefab, owned);
                Dress(visual, info.Looks[Mathf.Clamp(look, 0, info.Looks.Count - 1)].Material);
                return PreviewCache.GetOrCreate(visual);
            }
            finally
            {
                if (visual != null) UnityEngine.Object.Destroy(visual);
                foreach (var material in owned) if (material != null) UnityEngine.Object.Destroy(material);
            }
        }
    }
}
